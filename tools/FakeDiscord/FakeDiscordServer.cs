using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FakeDiscord;

/// <summary>How the user answers the question whether the app may connect.</summary>
public enum Consent
{
  Approve,
  Deny,

  /// <summary>The account is no tester of the app.</summary>
  NoTester,

  /// <summary>The question stays open.</summary>
  Ignore
}

/// <summary>Somebody in the voice channel.</summary>
public sealed class FakeUser(string id, string name)
{
  public string Id { get; } = id;
  public string Name { get; } = name;
  public string? Nick { get; set; }
  public string? GlobalName { get; set; }
  public string? Avatar { get; set; }
  public bool SelfMute { get; set; }
  public bool SelfDeaf { get; set; }
  public bool ServerMute { get; set; }
  public bool ServerDeaf { get; set; }

  public JsonObject ToState() => new()
  {
    ["nick"] = Nick ?? GlobalName ?? Name,
    ["mute"] = false,
    ["volume"] = 100,
    ["pan"] = new JsonObject { ["left"] = 1, ["right"] = 1 },
    ["voice_state"] = new JsonObject
    {
      ["mute"] = ServerMute, ["deaf"] = ServerDeaf, ["self_mute"] = SelfMute, ["self_deaf"] = SelfDeaf,
      ["suppress"] = false
    },
    ["user"] = ToUser()
  };

  public JsonObject ToUser() => new()
  {
    ["id"] = Id, ["username"] = Name, ["global_name"] = GlobalName, ["avatar"] = Avatar, ["bot"] = false
  };
}

/// <summary>
/// Stands in for the Discord app (named pipe) and its token endpoint (HTTP on this PC). All people are made up. It follows
/// the documentation; what the real Discord does beyond that is in the results of the spike.
/// </summary>
public sealed class FakeDiscordServer : IAsyncDisposable
{
  public const string ClientId = "fake-client-id";
  public const string SelfId = "100000000000000001";

  private readonly Lock _lock = new();
  private readonly HttpListener _http;
  private readonly CancellationTokenSource _stop = new();
  private readonly ConcurrentDictionary<Client, bool> _clients = new();
  private readonly ConcurrentQueue<(string Command, JsonObject Args, string? Event)> _commands = new();
  private readonly Dictionary<string, string> _challenges = [];
  private readonly HashSet<string> _accessTokens = [];
  private readonly HashSet<string> _refreshTokens = [];
  private readonly Task _servingHttp;
  private readonly int _number;
  private Task _servingPipe = Task.CompletedTask;
  private int _counter;

  /// <param name="running">Whether Discord already runs, otherwise it does after <see cref="Start"/>.</param>
  /// <param name="number">Number of its pipe.</param>
  public FakeDiscordServer(bool running = true, int number = 0)
  {
    _number = number;
    PipeName = $"fake-discord-{Guid.NewGuid():N}-";
    int port;
    for (var attempt = 0;; attempt++)
    {
      // Windows reserves whole ranges, so the next port is no better guess
      port = Random.Shared.Next(20000, 60000);
      // a listener that could not start is of no use anymore
      _http = new HttpListener();
      try
      {
        _http.Prefixes.Add($"http://localhost:{port}/");
        _http.Start();
        break;
      }
      catch (HttpListenerException) when (attempt < 50)
      {
      }
    }

    ApiUrl = new Uri($"http://localhost:{port}/oauth2/");
    Users.Add(new FakeUser(SelfId, "tester"));
    _servingHttp = Task.Run(ServeHttpAsync);
    if (running) Start();
  }

  public void Start() => _servingPipe = ServePipeAsync(NewPipe());

  public Uri ApiUrl { get; }
  public string PipeName { get; }

  public Consent Consent { get; set; } = Consent.Approve;

  /// <summary>People in the voice channel, also the user itself. Only used while <see cref="ChannelId"/> is set.</summary>
  public List<FakeUser> Users { get; } = [];

  public string? ChannelId { get; private set; }
  public string? GuildId { get; private set; }
  public string ChannelName { get; set; } = "Lobby";
  public bool Mute { get; private set; }
  public bool Deaf { get; private set; }

  /// <summary>The documentation says so: changed voice settings go back when the app that changed them disconnects.</summary>
  public bool ResetsSettings { get; set; }

  /// <summary>Another app holds the voice settings.</summary>
  public bool SettingsLocked { get; set; }

  /// <summary>Commands Discord refuses, with the ID of the channel in the text.</summary>
  public HashSet<string> Refused { get; } = [];

  /// <summary>Status of every token request, null for a normal answer.</summary>
  public HttpStatusCode? TokenFailure { get; set; }

  public int ConnectionCount => _clients.Count;
  public (string Command, JsonObject Args, string? Event)[] Commands => _commands.ToArray();

  public string[] Subscriptions => _clients.Keys.SelectMany(client => client.Subscriptions.Keys).Order().ToArray();

  public int Count(string command) => _commands.Count(entry => entry.Command == command);

  /// <summary>Moves the user to a channel, or out of it.</summary>
  public void Join(string? channelId, string? guildId = null)
  {
    lock (_lock)
    {
      ChannelId = channelId;
      GuildId = channelId == null ? null : guildId;
    }

    Send("VOICE_CHANNEL_SELECT", new JsonObject { ["channel_id"] = channelId, ["guild_id"] = guildId });
  }

  public void Enter(FakeUser user)
  {
    lock (_lock) Users.Add(user);
    Send("VOICE_STATE_CREATE", user.ToState(), ChannelId);
  }

  public void Leave(string userId)
  {
    FakeUser user;
    lock (_lock)
    {
      user = Users.Single(entry => entry.Id == userId);
      Users.Remove(user);
    }

    Send("VOICE_STATE_DELETE", user.ToState(), ChannelId);
  }

  public void Update(string userId, Action<FakeUser> change)
  {
    FakeUser user;
    lock (_lock)
    {
      user = Users.Single(entry => entry.Id == userId);
      change(user);
    }

    Send("VOICE_STATE_UPDATE", user.ToState(), ChannelId);
  }

  public void Speak(string userId, bool speaking) =>
    Send(speaking ? "SPEAKING_START" : "SPEAKING_STOP", new JsonObject { ["user_id"] = userId }, ChannelId);

  /// <summary>The user clicks mute or deafen in Discord.</summary>
  public void SetVoice(bool mute, bool deaf)
  {
    lock (_lock)
    {
      Mute = mute;
      Deaf = deaf;
    }

    Send("VOICE_SETTINGS_UPDATE", VoiceSettings());
  }

  public void Send(string evt, JsonObject data, string? channelId = null)
  {
    var key = channelId == null ? evt : $"{evt}:{channelId}";
    foreach (var client in _clients.Keys.Where(client => client.Subscriptions.ContainsKey(key)))
    {
      client.Send(1, new JsonObject { ["cmd"] = "DISPATCH", ["evt"] = evt, ["data"] = data.DeepClone() });
    }
  }

  /// <summary>Ends all connections, with a reason if there is a code.</summary>
  public void Disconnect(int? code = null, string message = "")
  {
    foreach (var client in _clients.Keys)
    {
      if (code != null) client.Send(2, new JsonObject { ["code"] = code, ["message"] = message });
      client.Pipe.Dispose();
    }
  }

  public void ExpireAccessTokens()
  {
    lock (_lock) _accessTokens.Clear();
  }

  public void RevokeLogins()
  {
    lock (_lock)
    {
      _accessTokens.Clear();
      _refreshTokens.Clear();
    }
  }

  private JsonObject VoiceSettings() => new()
  {
    ["mute"] = Mute, ["deaf"] = Deaf, ["mode"] = new JsonObject { ["type"] = "VOICE_ACTIVITY" }
  };

  private NamedPipeServerStream NewPipe() => new(PipeName + _number, PipeDirection.InOut,
    NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

  /// <param name="pipe">The first pipe. There is always one that waits, so the plugin can find it.</param>
  private async Task ServePipeAsync(NamedPipeServerStream pipe)
  {
    while (true)
    {
      try
      {
        await pipe.WaitForConnectionAsync(_stop.Token);
      }
      catch (OperationCanceledException)
      {
        await pipe.DisposeAsync();
        return;
      }
      catch (IOException)
      {
        await pipe.DisposeAsync();
        pipe = NewPipe();
        continue;
      }

      var client = new Client(pipe);
      pipe = NewPipe();
      _ = Task.Run(() => ServeClientAsync(client));
    }
  }

  private async Task ServeClientAsync(Client client)
  {
    try
    {
      while (await client.ReadAsync(_stop.Token) is var (opcode, message))
      {
        if (opcode == 0)
        {
          if (message["client_id"]?.GetValue<string>() != ClientId)
          {
            client.Send(2, new JsonObject { ["code"] = 4000, ["message"] = "Invalid Client ID" });
            return;
          }

          _clients[client] = true;
          client.Send(1, new JsonObject
          {
            ["cmd"] = "DISPATCH", ["evt"] = "READY",
            ["data"] = new JsonObject { ["v"] = 1, ["user"] = Users[0].ToUser() }
          });
        }
        else if (opcode == 1)
        {
          Answer(client, message);
        }
      }
    }
    catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException)
    {
      // the plugin or the test went away
    }
    finally
    {
      _clients.TryRemove(client, out _);
      if (ResetsSettings && client.Before is var (mute, deaf)) SetVoice(mute, deaf);
      await client.Pipe.DisposeAsync();
    }
  }

  private void Answer(Client client, JsonObject message)
  {
    var command = message["cmd"]!.GetValue<string>();
    var args = message["args"] as JsonObject ?? new JsonObject();
    var evt = message["evt"]?.GetValue<string>();
    _commands.Enqueue((command, (JsonObject)args.DeepClone(), evt));

    var answer = new JsonObject { ["cmd"] = command, ["nonce"] = message["nonce"]?.DeepClone() };
    try
    {
      if (command != "AUTHORIZE" && command != "AUTHENTICATE" && !client.Authenticated)
      {
        throw new Refusal(4006, "Not authenticated or invalid scope");
      }

      if (command == "AUTHORIZE" && Consent == Consent.Ignore) return;
      answer["data"] = Run(client, command, args, evt);
    }
    catch (Refusal e)
    {
      answer["evt"] = "ERROR";
      answer["data"] = new JsonObject { ["code"] = e.Code, ["message"] = e.Message };
    }

    client.Send(1, answer);
    if (command == "SET_VOICE_SETTINGS" && answer["evt"] == null) Send("VOICE_SETTINGS_UPDATE", VoiceSettings());
    if (command == "SELECT_VOICE_CHANNEL" && answer["evt"] == null) Join(null);
  }

  private JsonNode? Run(Client client, string command, JsonObject args, string? evt)
  {
    lock (_lock)
    {
      if (Refused.Contains(command)) throw new Refusal(4005, $"Invalid channel id: {args["channel_id"] ?? ChannelId}");

      switch (command)
      {
        case "AUTHORIZE":
          if (Consent == Consent.NoTester) throw new Refusal(5000, "OAuth2 Error: invalid_scope");
          if (Consent == Consent.Deny) throw new Refusal(5000, "OAuth2 Error: access_denied");
          if (args["code_challenge_method"]?.GetValue<string>() != "S256") throw new Refusal(5000, "invalid_request");
          var code = $"code-{++_counter}";
          _challenges[code] = args["code_challenge"]!.GetValue<string>();
          return new JsonObject { ["code"] = code };

        case "AUTHENTICATE":
          if (client.Authenticated) throw new Refusal(4002, "Already authenticated");
          if (!_accessTokens.Contains(args["access_token"]!.GetValue<string>())) throw new Refusal(4009, "Invalid access token");
          client.Authenticated = true;
          return new JsonObject
          {
            ["user"] = Users.Find(user => user.Id == SelfId)?.ToUser() ?? new FakeUser(SelfId, "tester").ToUser(),
            ["scopes"] = new JsonArray("rpc", "rpc.voice.read", "rpc.voice.write"),
            ["expires"] = DateTimeOffset.UtcNow.AddDays(7).ToString("O")
          };

        case "GET_SELECTED_VOICE_CHANNEL":
          return ChannelId == null ? null : new JsonObject
          {
            ["id"] = ChannelId, ["name"] = ChannelName, ["guild_id"] = GuildId, ["type"] = GuildId == null ? 3 : 2,
            ["voice_states"] = new JsonArray([..Users.Select(user => user.ToState())])
          };

        case "GET_GUILD":
          return new JsonObject { ["id"] = args["guild_id"]!.GetValue<string>(), ["name"] = "Test Server" };

        case "SELECT_VOICE_CHANNEL":
          if (args["channel_id"] != null) throw new Refusal(4005, "The fake can only leave a channel");
          return null;

        case "GET_VOICE_SETTINGS":
          return VoiceSettings();

        case "SET_VOICE_SETTINGS":
          if (SettingsLocked) throw new Refusal(1000, "Voice settings are locked by another app");
          client.Before ??= (Mute, Deaf);
          Mute = args["mute"]?.GetValue<bool>() ?? Mute;
          Deaf = args["deaf"]?.GetValue<bool>() ?? Deaf;
          return VoiceSettings();

        case "SUBSCRIBE" or "UNSUBSCRIBE":
          var channel = args["channel_id"]?.GetValue<string>();
          var key = channel == null ? evt! : $"{evt}:{channel}";
          if (command == "SUBSCRIBE") client.Subscriptions[key] = true;
          else client.Subscriptions.TryRemove(key, out _);
          return new JsonObject { ["evt"] = evt };

        default:
          throw new Refusal(4002, $"Unknown command {command}");
      }
    }
  }

  private async Task ServeHttpAsync()
  {
    while (true)
    {
      try
      {
        var context = await _http.GetContextAsync();
        using var reader = new StreamReader(context.Request.InputStream);
        var form = (await reader.ReadToEndAsync()).Split('&').Select(pair => pair.Split('='))
          .ToDictionary(pair => pair[0], pair => WebUtility.UrlDecode(pair[1]));
        var (status, body) = context.Request.Url!.AbsolutePath switch
        {
          "/oauth2/token" => TokenFailure is { } failure ? ((int)failure, []) : Token(form),
          "/oauth2/token/revoke" => TokenFailure is { } failure ? ((int)failure, []) : Revoke(),
          _ => (404, new JsonObject())
        };
        context.Response.StatusCode = status;
        await context.Response.OutputStream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(body));
        context.Response.Close();
      }
      catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
      {
        if (!_http.IsListening) return;
      }
    }
  }

  private (int, JsonObject) Revoke()
  {
    RevokeLogins();
    return (200, new JsonObject());
  }

  private (int, JsonObject) Token(Dictionary<string, string> form)
  {
    lock (_lock)
    {
      // a public client has none, the plugin must never send one
      if (form.ContainsKey("client_secret") || form.GetValueOrDefault("client_id") != ClientId)
      {
        return (401, new JsonObject { ["error"] = "invalid_client" });
      }

      var valid = form.GetValueOrDefault("grant_type") switch
      {
        "authorization_code" => _challenges.Remove(form["code"], out var challenge) &&
                                challenge == Challenge(form["code_verifier"]) && form.ContainsKey("redirect_uri"),
        "refresh_token" => _refreshTokens.Remove(form["refresh_token"]),
        _ => false
      };
      if (!valid) return (400, new JsonObject { ["error"] = "invalid_grant" });

      var number = ++_counter;
      _accessTokens.Add($"access-{number}");
      _refreshTokens.Add($"refresh-{number}");
      return (200, new JsonObject
      {
        ["access_token"] = $"access-{number}", ["refresh_token"] = $"refresh-{number}", ["expires_in"] = 604800,
        ["token_type"] = "Bearer", ["scope"] = "rpc rpc.voice.read rpc.voice.write"
      });
    }
  }

  private static string Challenge(string verifier) =>
    System.Buffers.Text.Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

  public async ValueTask DisposeAsync()
  {
    await _stop.CancelAsync();
    Disconnect();
    _http.Close();
    await Task.WhenAll(_servingHttp, _servingPipe);
  }

  private sealed class Refusal(int code, string message) : Exception(message)
  {
    public int Code { get; } = code;
  }

  private sealed class Client(NamedPipeServerStream pipe)
  {
    private readonly Lock _writeLock = new();

    public NamedPipeServerStream Pipe { get; } = pipe;
    public ConcurrentDictionary<string, bool> Subscriptions { get; } = new();
    public bool Authenticated { get; set; }

    /// <summary>Mute and deafen before this client changed them first.</summary>
    public (bool Mute, bool Deaf)? Before { get; set; }

    public void Send(int opcode, JsonObject message)
    {
      var payload = JsonSerializer.SerializeToUtf8Bytes(message);
      var frame = new byte[8 + payload.Length];
      BinaryPrimitives.WriteInt32LittleEndian(frame, opcode);
      BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), payload.Length);
      payload.CopyTo(frame, 8);
      try
      {
        lock (_writeLock) Pipe.Write(frame);
      }
      catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
      {
        // already gone
      }
    }

    public async Task<(int, JsonObject)?> ReadAsync(CancellationToken token)
    {
      var header = new byte[8];
      if (await Pipe.ReadAtLeastAsync(header, 8, false, token) < 8) return null;
      var payload = new byte[BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4))];
      await Pipe.ReadExactlyAsync(payload, token);
      return (BinaryPrimitives.ReadInt32LittleEndian(header), (JsonObject)JsonNode.Parse(payload)!);
    }
  }
}
