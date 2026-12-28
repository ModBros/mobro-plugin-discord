using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using MoBro.Plugin.Discord;
using MoBro.Plugin.Discord.Auth;
using MoBro.Plugin.Discord.Rpc;
using MoBro.Plugin.Discord.State;

// Answers the open questions about the real Discord, see tools/README.md. Prints no names, IDs, codes or tokens.
const string AllowChanges = "--allow-changes";
var command = args.FirstOrDefault() ?? "help";
var allowChanges = args.Contains(AllowChanges);

var app = DiscordApp.Current;
if (app.ClientId.Length == 0)
{
  Console.WriteLine("Set MOBRO_DISCORD_CLIENT_ID to the application ID first (debug build only).");
  return 2;
}

var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModBros", "MoBro",
  "plugin-data", app.DataFolderName + "_spike");
Directory.CreateDirectory(folder);
using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
var auth = new DiscordAuth(app, http, new TokenStore(folder, NullLogger.Instance), NullLogger.Instance);
using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(6));
var token = stop.Token;
var events = new ConcurrentDictionary<string, int>();

try
{
  switch (command)
  {
    case "probe": await ProbeAsync(); break;
    case "pace": await PaceAsync(); break;
    case "login": await LoginAsync(); break;
    case "refresh": await RefreshAsync(); break;
    case "read": await ReadAsync(); break;
    case "hold": await HoldAsync(); break;
    case "watch": await WatchAsync(); break;
    case "lock": await LockAsync(); break;
    case "revoke":
      await auth.RevokeAsync(token);
      Print("login ended at Discord and deleted here");
      break;
    default:
      Console.WriteLine("probe | pace [seconds between] | login | refresh | read [seconds] | hold mute|deaf [--observer] | lock | watch [seconds] | revoke");
      break;
  }

  return 0;
}
catch (Exception e)
{
  // types and codes are the result, the messages carry no personal data
  Print($"FAILED {e.GetType().Name}: {e.Message}");
  return 1;
}

async Task ProbeAsync()
{
  Print($"pipes: {string.Join(", ", RpcConnection.FindPipes(app.PipeName))}");
  await using var rpc = await RpcConnection.ConnectAsync(app, Count, token);
  Print("handshake: READY");
}

// How long does Discord take to answer connections that follow each other quickly?
async Task PaceAsync()
{
  var pause = double.TryParse(args.ElementAtOrDefault(1), out var seconds) ? seconds : 0;
  var total = Stopwatch.StartNew();
  for (var number = 1; total.Elapsed < TimeSpan.FromSeconds(50); number++)
  {
    var watch = Stopwatch.StartNew();
    await using (await RpcConnection.ConnectAsync(app, Count, token))
    {
      Print($"connection {number}: READY after {watch.Elapsed.TotalSeconds:0.0} s");
    }

    await Task.Delay(TimeSpan.FromSeconds(pause), token);
  }
}

async Task LoginAsync()
{
  await using var rpc = await RpcConnection.ConnectAsync(app, Count, token);
  Print("asking for permission, please answer in Discord");
  var watch = Stopwatch.StartNew();
  await auth.LoginAsync(rpc, token);
  Print($"code exchanged without a secret after {watch.Elapsed.TotalSeconds:0} s");
  PrintSession(await auth.AuthenticateAsync(rpc, token));
}

async Task RefreshAsync()
{
  var before = auth.ExpiresAt;
  await auth.RefreshAsync();
  Print($"refreshed without a secret, valid until {before:u} -> {auth.ExpiresAt:u}");
  await using (await OpenAsync(true)) Print("connected with the new token");
}

async Task ReadAsync()
{
  await using var rpc = await OpenAsync(true);
  Print($"voice settings: {await SettingsAsync(rpc)}");
  await rpc.SubscribeAsync("VOICE_SETTINGS_UPDATE", null, token);
  await rpc.SubscribeAsync("VOICE_CHANNEL_SELECT", null, token);
  await rpc.SubscribeAsync("VOICE_CONNECTION_STATUS", null, token);

  var channel = await rpc.SendAsync("GET_SELECTED_VOICE_CHANNEL", null, token) as JsonObject;
  Print(channel == null
    ? "no voice channel"
    : $"voice channel with {channel.Objects("voice_states").Count()} people, server: {channel.Text("guild_id") != null}, " +
      $"fields: {string.Join(", ", channel.Select(field => field.Key))}");
  if (channel.Text("id") is { } id)
  {
    var person = channel.Objects("voice_states").FirstOrDefault();
    Print($"fields per person: {string.Join(", ", person?.Select(field => field.Key) ?? [])}");
    Print($"fields per user: {string.Join(", ", person.Object("user")?.Select(field => field.Key) ?? [])}");
    foreach (var evt in new[]
             { "VOICE_STATE_CREATE", "VOICE_STATE_UPDATE", "VOICE_STATE_DELETE", "SPEAKING_START", "SPEAKING_STOP" })
    {
      await rpc.SubscribeAsync(evt, new JsonObject { ["channel_id"] = id }, token);
    }
  }

  var seconds = args.Skip(1).Select(text => int.TryParse(text, out var number) ? number : 0).FirstOrDefault(number => number > 0);
  if (seconds == 0) seconds = 20;
  Print($"counting events for {seconds} s");
  await Task.Delay(TimeSpan.FromSeconds(Math.Min(seconds, 300)), token);
  Print($"events: {string.Join(", ", events.OrderBy(entry => entry.Key).Select(entry => $"{entry.Key} {entry.Value}"))}");
}

// Does a change survive that the app disconnects? Always ends with the value it started with. Discord answers only about
// two connections per minute, so everything happens with two.
async Task HoldAsync()
{
  var field = args.ElementAtOrDefault(1);
  if (field is not ("mute" or "deaf")) throw new ArgumentException("hold needs mute or deaf");
  if (!allowChanges) throw new InvalidOperationException($"This changes {field} in Discord. Add {AllowChanges}");

  // a second connection of the same app that watches. Discord may treat both as one, so the test runs with and without
  RpcConnection? second = args.Contains("--observer") ? await OpenAsync(false) : null;
  bool? before = null;
  try
  {
    await using (var writer = await OpenAsync(false))
    {
      before = await FieldAsync(writer, field);
      Print($"{field} before: {before}");
      await SetAsync(writer, field, !before.Value);
      Print($"{field} set to {!before}, Discord says {await FieldAsync(writer, field)}");
      await Task.Delay(TimeSpan.FromSeconds(3), token);
    }

    Print("DISCONNECTED. Look at Discord now: did it change back?");
    for (var elapsed = 1; second != null && elapsed <= 6; elapsed++)
    {
      await Task.Delay(TimeSpan.FromSeconds(1), token);
      Print($"  observer after {elapsed} s: {await FieldAsync(second, field)}");
    }

    if (second == null)
    {
      second = await OpenAsync(false);
      // just connecting may already bring the change back
      Print($"{field} after connecting again: {await FieldAsync(second, field)}");
      await Task.Delay(TimeSpan.FromSeconds(2), token);
      Print($"{field} two seconds later: {await FieldAsync(second, field)}");
    }
  }
  finally
  {
    if (before is { } value)
    {
      second ??= await OpenAsync(false);
      if (await FieldAsync(second, field) != value) await SetAsync(second, field, value);
      Print($"{field} at the end: {await FieldAsync(second, field)} (before: {value})");
    }

    if (second != null) await second.DisposeAsync();
  }
}

// What happens if another app, e.g. Stream Deck, changed the settings before? Sets mute to the value it already has.
async Task LockAsync()
{
  if (!allowChanges) throw new InvalidOperationException($"This sets mute to its current value. Add {AllowChanges}");
  await using var rpc = await OpenAsync(true);
  var mute = await FieldAsync(rpc, "mute");
  try
  {
    await SetAsync(rpc, "mute", mute);
    Print("not refused");
  }
  catch (RpcException e)
  {
    Print($"refused with code {e.Code}: {e.Reason}"); // no IDs in this one, and the text is the question
  }

  Print($"mute before {mute}, after {await FieldAsync(rpc, "mute")}");
}

// Runs the plugin without MoBro and prints which values change. Names and pictures only show up as "set".
async Task WatchAsync()
{
  var state = new DiscordState();
  var last = new Dictionary<string, object?>();
  var publishLock = new Lock();
  var runtime = new DiscordRuntime(app, auth, state, () =>
  {
    lock (publishLock)
    {
      foreach (var (id, value) in state.GetValues())
      {
        if (last.TryGetValue(id, out var before) && Equals(before, value)) continue;
        var known = last.ContainsKey(id) || value != null;
        last[id] = value;
        if (known) Print($"  {id} = {(id.EndsWith("name") || id.EndsWith("url") ? value == null ? "null" : "set" : value ?? "null")}");
      }
    }
  }, NullLogger.Instance);
  using var end = CancellationTokenSource.CreateLinkedTokenSource(token);
  end.CancelAfter(TimeSpan.FromSeconds(int.TryParse(args.ElementAtOrDefault(1), out var seconds) ? seconds : 60));
  await runtime.RunAsync(end.Token);
}

async Task<RpcConnection> OpenAsync(bool print)
{
  var rpc = await RpcConnection.ConnectAsync(app, Count, token);
  try
  {
    var session = await auth.AuthenticateAsync(rpc, token);
    if (print) PrintSession(session);
    return rpc;
  }
  catch
  {
    await rpc.DisposeAsync();
    throw;
  }
}

Task SetAsync(RpcConnection rpc, string field, bool value) =>
  rpc.SendAsync("SET_VOICE_SETTINGS", new JsonObject { [field] = value }, token);

async Task<JsonObject?> GetSettingsAsync(RpcConnection rpc) =>
  await rpc.SendAsync("GET_VOICE_SETTINGS", null, token) as JsonObject;

async Task<bool> FieldAsync(RpcConnection rpc, string field) =>
  (await GetSettingsAsync(rpc)).Flag(field) ?? throw new InvalidDataException($"Discord sent no {field}");

async Task<string> SettingsAsync(RpcConnection rpc)
{
  var settings = await GetSettingsAsync(rpc);
  return $"mute {settings.Flag("mute")}, deaf {settings.Flag("deaf")}, mode {settings.Object("mode").Text("type")}";
}

void PrintSession(JsonObject session) => Print(
  $"authenticated, scopes: {string.Join(" ", session["scopes"] as JsonArray ?? [])}, expires: {session["expires"]}, " +
  $"fields per user: {string.Join(", ", session.Object("user")?.Select(field => field.Key) ?? [])}");

void Count(string evt, JsonObject data)
{
  events.AddOrUpdate(evt, 1, (_, count) => count + 1);
  // connection states are fixed words, everything else could be personal
  if (evt == "VOICE_CONNECTION_STATUS") Print($"  connection: {data.Text("state")}");
}

static void Print(string text) => Console.WriteLine($"{DateTime.Now:HH:mm:ss} {text}");
