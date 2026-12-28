using Microsoft.Extensions.Logging;
using MoBro.Plugin.Discord.Actions;
using MoBro.Plugin.Discord.Auth;
using MoBro.Plugin.Discord.Metrics;
using MoBro.Plugin.Discord.State;
using MoBro.Plugin.SDK;
using MoBro.Plugin.SDK.Enums;
using MoBro.Plugin.SDK.Services;

namespace MoBro.Plugin.Discord;

public sealed class Plugin(IMoBroService mobro, IMoBroSettings settings, ILogger logger) : IMoBroPlugin, IDisposable
{
  internal const string SettingOrder = "user_order";
  internal const string SettingIncludeSelf = "include_self";
  private const string OrderAlphabetical = "alphabetical";
  private const string DependencyDiscord = "discord";
  private const string DependencyAccount = "discord_account";

  /// <summary>MoBro waits 5 seconds before it ends the process.</summary>
  private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(4);

  private readonly CancellationTokenSource _stop = new();
  private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };
  private readonly Lock _statusLock = new();
  private DiscordState _state = null!;
  private MetricPublisher? _publisher;
  private Task _running = Task.CompletedTask;
  private (DependencyStatus Discord, DependencyStatus Account) _status = (DependencyStatus.Unknown, DependencyStatus.Unknown);

  /// <summary>Tests connect to a fake Discord, with a folder of their own.</summary>
  internal DiscordApp App { get; init; } = DiscordApp.Current;

  internal string? Folder { get; init; }

  public void Init()
  {
    _state = new DiscordState(
      settings.GetValue(SettingOrder, "join") == OrderAlphabetical ? UserOrder.Alphabetical : UserOrder.Join,
      settings.GetValue(SettingIncludeSelf, true));
    _publisher = new MetricPublisher(mobro, _state, logger);

    var store = new TokenStore(Folder ?? DataFolder.Resolve(App.DataFolderName, logger), logger);
    var runtime = new DiscordRuntime(App, new DiscordAuth(App, _http, store, logger), _state, Publish, logger);
    mobro.Register(MetricCatalog.Items());
    mobro.Register(new DiscordActions(runtime, _state, Publish).Items());
    Publish();

    // RunAsync handles every problem itself, so this should never end early
    if (App.ClientId.Length == 0) logger.LogError("This build has no Discord client ID, see tools/README.md");
    else _running = Task.Run(() => runtime.RunAsync(_stop.Token));
  }

  private void Publish()
  {
    _publisher!.Publish();
    lock (_statusLock)
    {
      var status = Status(_state.Connection);
      // unknown means no news, for example while connecting
      if (status.Discord != DependencyStatus.Unknown && status.Discord != _status.Discord)
      {
        mobro.SetDependencyStatus(DependencyDiscord, status.Discord);
        _status.Discord = status.Discord;
      }

      if (status.Account != DependencyStatus.Unknown && status.Account != _status.Account)
      {
        mobro.SetDependencyStatus(DependencyAccount, status.Account);
        _status.Account = status.Account;
      }
    }
  }

  private static (DependencyStatus Discord, DependencyStatus Account) Status(string connection) => connection switch
  {
    ConnectionStates.Closed => (DependencyStatus.Missing, DependencyStatus.Unknown),
    ConnectionStates.Connected => (DependencyStatus.Ok, DependencyStatus.Ok),
    ConnectionStates.LoginRequired or ConnectionStates.NotAllowed or ConnectionStates.WaitingForUser =>
      (DependencyStatus.Ok, DependencyStatus.Missing),
    _ => (DependencyStatus.Unknown, DependencyStatus.Unknown)
  };

  public void Dispose()
  {
    if (_stop.IsCancellationRequested) return;

    _stop.Cancel();
    try
    {
      // a token request may still be running. Its answer must not get lost: the old refresh token is used up
      _running.Wait(ShutdownTimeout);
    }
    catch (AggregateException e)
    {
      logger.LogDebug(e, "The Discord connection ended with an error");
    }

    _publisher?.Stop();
    _running.ContinueWith(_ => _http.Dispose(), TaskScheduler.Default);
  }
}
