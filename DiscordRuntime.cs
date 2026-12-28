using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using MoBro.Plugin.Discord.Auth;
using MoBro.Plugin.Discord.Rpc;
using MoBro.Plugin.Discord.State;
using MoBro.Plugin.SDK.Exceptions;

namespace MoBro.Plugin.Discord;

/// <summary>Keeps the connection to Discord, logs in when needed and brings every event into the state.</summary>
internal sealed class DiscordRuntime(DiscordApp app, DiscordAuth auth, DiscordState state, Action publish, ILogger logger)
{
  private static readonly TimeSpan RefreshBefore = TimeSpan.FromDays(1);
  private static readonly TimeSpan RefreshRetry = TimeSpan.FromMinutes(10);
  private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromMinutes(1);

  private static readonly string[] ChannelEvents =
    ["VOICE_STATE_CREATE", "VOICE_STATE_UPDATE", "VOICE_STATE_DELETE", "SPEAKING_START", "SPEAKING_STOP"];

  private static readonly string[] GeneralEvents =
    ["VOICE_SETTINGS_UPDATE", "VOICE_CHANNEL_SELECT", "VOICE_CONNECTION_STATUS"];

  private readonly Lock _lock = new();

  /// <summary>The connection that actions use, null until it is logged in.</summary>
  private volatile RpcConnection? _rpc;

  private CancellationTokenSource _interrupt = new();
  private TaskCompletionSource? _logout;
  private bool _running;

  /// <summary>Discord asks the user once per start of the plugin and whenever they press the button.</summary>
  private bool _mayAsk = true;

  /// <summary>Discord did not accept the token after it was just renewed.</summary>
  private bool _renewed;

  private TimeSpan _retryDelay;
  private DateTimeOffset _nextRefresh;
  private string? _subscribedChannel;

  /// <summary>How often to look for Discord, and how long to wait after a problem at first.</summary>
  internal TimeSpan SearchInterval { get; init; } = TimeSpan.FromSeconds(2);

  internal TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(5);

  internal TimeSpan UpkeepInterval { get; init; } = TimeSpan.FromMinutes(1);

  public async Task RunAsync(CancellationToken stop)
  {
    _retryDelay = RetryDelay;
    lock (_lock) _running = true;
    try
    {
      while (!stop.IsCancellationRequested) await RunOnceAsync(stop);
    }
    finally
    {
      lock (_lock)
      {
        _running = false;
        _logout?.TrySetCanceled(CancellationToken.None);
      }
    }
  }

  private async Task RunOnceAsync(CancellationToken stop)
  {
    TaskCompletionSource? logout;
    CancellationToken interrupt;
    lock (_lock)
    {
      if (_interrupt.IsCancellationRequested) _interrupt = new CancellationTokenSource();
      interrupt = _interrupt.Token;
      (logout, _logout) = (_logout, null);
    }

    using var both = CancellationTokenSource.CreateLinkedTokenSource(stop, interrupt);
    try
    {
      if (logout != null) await EndLoginAsync(logout);
      else await ConnectAsync(both.Token);
    }
    catch (OperationCanceledException) when (both.IsCancellationRequested)
    {
      // the plugin stops, or an action wants something else
    }
    catch (Exception e)
    {
      _rpc = null;
      await HandleAsync(e, both.Token);
    }
    finally
    {
      _rpc = null;
      _subscribedChannel = null;
    }
  }

  /// <summary>Lets Discord ask the user again.</summary>
  /// <exception cref="PluginException">There is nothing to ask.</exception>
  public void RequestLogin()
  {
    var reason = state.Connection switch
    {
      ConnectionStates.LoginRequired or ConnectionStates.NotAllowed => null,
      ConnectionStates.Connected => "You are already logged in",
      ConnectionStates.Closed => "Discord is not running",
      ConnectionStates.WaitingForUser => "Discord already asks, please answer there",
      _ => "The plugin is still connecting to Discord"
    };
    if (reason != null) throw new PluginException(reason);

    lock (_lock)
    {
      _mayAsk = true;
      _interrupt.Cancel();
    }
  }

  /// <summary>Ends the login at Discord. The plugin does not ask again on its own.</summary>
  public Task LogoutAsync()
  {
    lock (_lock)
    {
      if (!_running) throw new PluginException("The plugin is not running");

      _mayAsk = false;
      var logout = _logout ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      _interrupt.Cancel();
      return logout.Task;
    }
  }

  /// <summary>Sends a command of an action.</summary>
  /// <exception cref="RpcClosedException">There is no connection.</exception>
  public Task<JsonNode?> SendAsync(string command, JsonObject args) =>
    (_rpc ?? throw new RpcClosedException("There is no connection to Discord")).SendAsync(command, args);

  private async Task EndLoginAsync(TaskCompletionSource logout)
  {
    try
    {
      SetConnection(ConnectionStates.LoginRequired);
      await auth.RevokeAsync(CancellationToken.None);
      logout.TrySetResult();
    }
    catch (Exception e)
    {
      logout.TrySetException(e);
    }
  }

  /// <summary>One connection from start to end.</summary>
  private async Task ConnectAsync(CancellationToken token)
  {
    if (RpcConnection.FindPipes(app.PipeName).Length == 0)
    {
      SetConnection(ConnectionStates.Closed);
      _retryDelay = RetryDelay;
      await Task.Delay(SearchInterval, token);
      return;
    }

    // before connecting: a connection keeps its token, and Discord makes everybody wait who connects again soon
    if (auth.HasTokens) await RenewAsync(false);
    if (!auth.HasTokens && !MayAsk())
    {
      if (state.Connection is not (ConnectionStates.LoginRequired or ConnectionStates.NotAllowed))
      {
        SetConnection(ConnectionStates.LoginRequired);
      }

      await Task.Delay(SearchInterval, token);
      return;
    }

    if (state.Connection != ConnectionStates.Unreachable) SetConnection(ConnectionStates.Connecting);
    var events = Channel.CreateUnbounded<(string Name, JsonObject Data)>();
    await using var rpc = await RpcConnection.ConnectAsync(app, (name, data) => events.Writer.TryWrite((name, data)), token);
    if (!auth.HasTokens && !await LoginAsync(rpc, token)) return;

    JsonObject session;
    try
    {
      session = await auth.AuthenticateAsync(rpc, token);
    }
    catch (RpcException e) when (e.Code is RpcException.InvalidToken or RpcException.OAuthError or RpcException.InvalidPermissions)
    {
      logger.LogInformation("Discord does not accept the token (code {Code})", e.Code);
      if (!_renewed)
      {
        await RenewAsync(true);
        _renewed = true;
        return;
      }

      // the other codes can also mean that Discord has a problem, which must not cost the login
      if (e.Code != RpcException.InvalidToken) throw;
      auth.Forget();
      _renewed = false;
      return;
    }

    _renewed = false;
    using var connection = CancellationTokenSource.CreateLinkedTokenSource(token, rpc.Closed);
    try
    {
      await ServeAsync(rpc, session, events.Reader, connection.Token);
    }
    catch (OperationCanceledException) when (!token.IsCancellationRequested)
    {
      throw rpc.CloseReason ?? new RpcClosedException("The connection to Discord is gone");
    }
  }

  private bool MayAsk()
  {
    lock (_lock) return _mayAsk;
  }

  /// <returns>False if there is no login.</returns>
  private async Task<bool> LoginAsync(RpcConnection rpc, CancellationToken token)
  {
    // once per request, or every reconnect would open the question again
    lock (_lock) _mayAsk = false;
    SetConnection(ConnectionStates.WaitingForUser);
    try
    {
      await auth.LoginAsync(rpc, token);
      return true;
    }
    catch (RpcException e) when (e.Reason.Contains("invalid_scope"))
    {
      logger.LogWarning("This Discord account is no tester of the app");
      SetConnection(ConnectionStates.NotAllowed, "This Discord account is not invited to the test yet");
    }
    catch (Exception e) when (!token.IsCancellationRequested && e is RpcException or TimeoutException or HttpRequestException
                                or OperationCanceledException or LoginRequiredException or DiscordAuthException)
    {
      logger.LogWarning("The Discord login failed: {Reason}", e.Message);
      SetConnection(ConnectionStates.LoginRequired, e.Message);
    }

    catch (RpcClosedException e) when (e.Code == null)
    {
      // Discord was closed before the user could answer
      lock (_lock) _mayAsk = _logout == null;
      throw;
    }

    return false;
  }

  /// <summary>Renews the login a day before it ends, or right now.</summary>
  private async Task RenewAsync(bool now)
  {
    var left = auth.ExpiresAt - DateTimeOffset.UtcNow;
    if (!now && (left > RefreshBefore || (left > TimeSpan.Zero && DateTimeOffset.UtcNow < _nextRefresh))) return;

    _nextRefresh = DateTimeOffset.UtcNow + RefreshRetry;
    try
    {
      await auth.RefreshAsync();
    }
    catch (LoginRequiredException e)
    {
      logger.LogWarning("{Reason}", e.Message);
    }
    catch (Exception e) when (!now && auth.ExpiresAt > DateTimeOffset.UtcNow &&
                              e is HttpRequestException or OperationCanceledException or DiscordAuthException)
    {
      logger.LogInformation("The Discord login could not be renewed yet: {Reason}", e.Message);
    }
  }

  private async Task ServeAsync(RpcConnection rpc, JsonObject session, ChannelReader<(string Name, JsonObject Data)> events,
    CancellationToken token)
  {
    foreach (var name in GeneralEvents) await rpc.SubscribeAsync(name, null, token);
    state.SetSelf(session.Object("user"));
    state.SetVoiceSettings(await rpc.SendAsync("GET_VOICE_SETTINGS", null, token) as JsonObject);
    await LoadChannelAsync(rpc, events, token);

    _rpc = rpc;
    _retryDelay = RetryDelay;
    logger.LogInformation("Connected to Discord");
    SetConnection(ConnectionStates.Connected);

    var upkeep = KeepLoginAsync(token);
    try
    {
      while (true)
      {
        var entry = await events.ReadAsync(token);
        if (entry.Name == "VOICE_CHANNEL_SELECT") await LoadChannelAsync(rpc, events, token);
        else Apply(entry.Name, entry.Data);
        publish();
      }
    }
    finally
    {
      // may be renewing the login, whose answer must not get lost
      await upkeep;
    }
  }

  /// <summary>Renews the login next to the events. A problem does not matter as long as the connection works.</summary>
  private async Task KeepLoginAsync(CancellationToken token)
  {
    try
    {
      while (true)
      {
        await Task.Delay(UpkeepInterval, token);
        if (!auth.HasTokens) return;

        auth.SaveAgain();
        try
        {
          if (auth.ExpiresAt > DateTimeOffset.UtcNow || DateTimeOffset.UtcNow >= _nextRefresh) await RenewAsync(false);
        }
        catch (Exception e)
        {
          logger.LogInformation("The Discord login could not be renewed yet: {Reason}", e.Message);
        }
      }
    }
    catch (OperationCanceledException)
    {
      // the connection ended
    }
  }

  private void Apply(string name, JsonObject data)
  {
    switch (name)
    {
      case "VOICE_SETTINGS_UPDATE":
        state.SetVoiceSettings(data);
        break;
      case "VOICE_CONNECTION_STATUS":
        state.SetConnectionStatus(data);
        break;
      case "VOICE_STATE_CREATE" or "VOICE_STATE_UPDATE":
        state.SetUser(data);
        break;
      case "VOICE_STATE_DELETE":
        state.RemoveUser(data);
        break;
      case "SPEAKING_START" or "SPEAKING_STOP":
        state.SetSpeaking(data, name == "SPEAKING_START");
        break;
    }
  }

  /// <summary>
  /// Follows the user to another channel. The events do not say which channel they belong to, so everything from the old one
  /// has to be gone before the new one starts. People are read after subscribing, so nobody gets lost in between.
  /// </summary>
  private async Task LoadChannelAsync(RpcConnection rpc, ChannelReader<(string Name, JsonObject Data)> events,
    CancellationToken token)
  {
    while (true)
    {
      // null if Discord refuses: mute and deafen still work without the channel
      var channel = await TryAsync(() => rpc.SendAsync("GET_SELECTED_VOICE_CHANNEL", null, token)) as JsonObject;
      var id = channel.Text("id");
      if (id == _subscribedChannel)
      {
        state.SetChannel(channel, await ReadServerNameAsync(rpc, channel.Text("guild_id"), token));
        return;
      }

      if (_subscribedChannel is { } old)
      {
        _subscribedChannel = null;
        foreach (var name in ChannelEvents)
        {
          // fails if the channel does not exist anymore
          await TryAsync(() => rpc.UnsubscribeAsync(name, new JsonObject { ["channel_id"] = old }, token));
        }
      }

      while (events.TryRead(out var entry))
      {
        // a further change of the channel is noticed when it is read again below
        if (!ChannelEvents.Contains(entry.Name)) Apply(entry.Name, entry.Data);
      }

      if (id == null) continue;

      foreach (var name in ChannelEvents)
      {
        // refused for a channel that is already gone, which the next round sees. Otherwise it shows without live changes
        await TryAsync(() => rpc.SubscribeAsync(name, new JsonObject { ["channel_id"] = id }, token));
      }

      _subscribedChannel = id;
    }
  }

  private async Task<string?> ReadServerNameAsync(RpcConnection rpc, string? serverId, CancellationToken token)
  {
    if (serverId == null) return null;

    var server = await TryAsync(() => rpc.SendAsync("GET_GUILD", new JsonObject { ["guild_id"] = serverId }, token));
    return (server as JsonObject).Text("name");
  }

  /// <summary>For commands the plugin can do without.</summary>
  /// <returns>Null if Discord refused or did not answer.</returns>
  private async Task<JsonNode?> TryAsync(Func<Task<JsonNode?>> command)
  {
    try
    {
      return await command();
    }
    catch (Exception e) when (e is RpcException or TimeoutException)
    {
      logger.LogInformation("{Reason}", e.Message);
      return null;
    }
  }

  private async Task HandleAsync(Exception e, CancellationToken token)
  {
    if (e is IOException && RpcConnection.FindPipes(app.PipeName).Length == 0) return;

    // no stack traces for what happens every day, such as Discord updating itself
    if (e is IOException or HttpRequestException or TimeoutException or OperationCanceledException or RpcException) logger.LogInformation("{Reason}", e.Message);
    else logger.LogError(e, "The connection to Discord ended unexpectedly");

    SetConnection(ConnectionStates.Unreachable, e.Message);
    try
    {
      await Task.Delay(_retryDelay, token);
    }
    catch (OperationCanceledException)
    {
      return;
    }

    _retryDelay = _retryDelay * 2 > MaxRetryDelay ? MaxRetryDelay : _retryDelay * 2;
  }

  private void SetConnection(string connection, string? error = null)
  {
    state.SetConnection(connection, error);
    publish();
  }
}
