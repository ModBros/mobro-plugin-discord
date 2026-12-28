using System.Diagnostics;
using FakeDiscord;
using Microsoft.Extensions.Logging;
using MoBro.Plugin.Discord.Actions;
using MoBro.Plugin.Discord.Auth;
using MoBro.Plugin.Discord.State;
using MoBro.Plugin.SDK.Services;
using Action = MoBro.Plugin.SDK.Models.Actions.Action;

namespace MoBro.Plugin.Discord.Tests;

/// <summary>The plugin without MoBro, connected to a fake Discord.</summary>
internal sealed class TestSetup : IAsyncDisposable
{
  public const string Channel = "200000000000000001";
  public const string OtherChannel = "200000000000000002";
  public const string Server = "300000000000000001";
  public const string Alex = "100000000000000002";
  public const string Sam = "100000000000000003";

  private readonly CancellationTokenSource _stop = new();
  private readonly HttpClient _http = new();
  private readonly Dictionary<string, Action> _actions;
  private Task _running = Task.CompletedTask;

  public TestSetup(TemporaryFolder? folder = null, DiscordState? state = null, FakeDiscordServer? discord = null)
  {
    Discord = discord ?? new FakeDiscordServer();
    State = state ?? new DiscordState();
    Store = new TokenStore(folder?.Path, Log);
    Auth = new DiscordAuth(DiscordApp.Fake(Discord.ApiUrl, Discord.PipeName), _http, Store, Log);
    Runtime = new DiscordRuntime(DiscordApp.Fake(Discord.ApiUrl, Discord.PipeName), Auth, State, () => { }, Log)
    {
      SearchInterval = TimeSpan.FromMilliseconds(20), RetryDelay = TimeSpan.FromMilliseconds(20),
      UpkeepInterval = TimeSpan.FromMilliseconds(20)
    };
    _actions = new DiscordActions(Runtime, State, () => { }).Items().Cast<Action>().ToDictionary(action => action.Id);
  }

  public FakeDiscordServer Discord { get; }
  public DiscordState State { get; }
  public DiscordAuth Auth { get; }
  public TokenStore Store { get; }
  public DiscordRuntime Runtime { get; }
  public ListLogger Log { get; } = new();

  public void Start() => _running = Task.Run(() => Runtime.RunAsync(_stop.Token));

  public async Task ConnectAsync()
  {
    Start();
    await WaitForAsync("connection_state", "connected");
  }

  public object? Value(string id) => State.GetValues()[id];
  public Task PressAsync(string id) => _actions[id].Handler(new NoSettings()).WaitAsync(TimeSpan.FromSeconds(15));

  public Task WaitForAsync(string id, object? value) =>
    WaitForAsync(() => Equals(Value(id), value), $"{id} = {value ?? "null"}, is {Value(id) ?? "null"}");

  public static async Task WaitForAsync(Func<bool> condition, string what)
  {
    var watch = Stopwatch.StartNew();
    while (!condition())
    {
      if (watch.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException($"Waited too long for: {what}");
      await Task.Delay(10);
    }
  }

  public async ValueTask DisposeAsync()
  {
    await _stop.CancelAsync();
    // MoBro ends the process after 5 seconds, the plugin gives itself 4
    await _running.WaitAsync(TimeSpan.FromSeconds(4));
    await Discord.DisposeAsync();
    _http.Dispose();
  }
}

internal sealed class TemporaryFolder : IDisposable
{
  public string Path { get; } = Directory.CreateTempSubdirectory("mobro-discord-tests").FullName;
  public string LoginFile => System.IO.Path.Combine(Path, TokenStore.FileName);

  public void Dispose() => Directory.Delete(Path, true);
}

internal sealed class NoSettings : IMoBroSettings
{
  public T GetValue<T>(string name) => throw new KeyNotFoundException(name);
  public T GetValue<T>(string name, T defaultValue) => defaultValue;

  public bool TryGetValue<T>(string name, out T value)
  {
    value = default!;
    return false;
  }
}

internal sealed class ListLogger : ILogger
{
  private readonly List<string> _lines = [];

  public string Text
  {
    get
    {
      lock (_lines) return string.Join('\n', _lines);
    }
  }

  public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
  public bool IsEnabled(LogLevel logLevel) => true;

  public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
    Func<TState, Exception?, string> formatter)
  {
    lock (_lines) _lines.Add($"{logLevel} {formatter(state, exception)} {exception}");
  }
}
