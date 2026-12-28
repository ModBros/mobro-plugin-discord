using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MoBro.Plugin.Discord.Rpc;

/// <summary>
/// One connection to the Discord app on this PC, through the pipe Discord offers for that. Ends for good when the pipe
/// closes; for a new attempt connect again.
/// </summary>
internal sealed class RpcConnection : IAsyncDisposable
{
  private const int PipeCount = 10;

  /// <summary>
  /// Discord accepts about two connections per minute and app and answers further ones up to 30 seconds late. Giving up
  /// early and trying again only makes the wait longer.
  /// </summary>
  private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(70);

  private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(10);

  private readonly Stream _stream;
  private readonly Action<string, JsonObject> _onEvent;
  private readonly SemaphoreSlim _writeLock = new(1, 1);
  private readonly CancellationTokenSource _closed = new();
  private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonNode?>> _pending = new();
  private readonly TaskCompletionSource<JsonObject> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
  private volatile RpcClosedException? _closeReason;
  private Task _reading = Task.CompletedTask;
  private long _nonce;

  private RpcConnection(Stream stream, Action<string, JsonObject> onEvent)
  {
    _stream = stream;
    _onEvent = onEvent;
    Closed = _closed.Token;
  }

  /// <summary>Cancelled as soon as the connection is gone.</summary>
  public CancellationToken Closed { get; }

  /// <summary>Why the connection ended, null while it is open.</summary>
  public RpcClosedException? CloseReason => _closeReason;

  /// <summary>Numbers of the pipes that exist, without touching them.</summary>
  public static int[] FindPipes(string pipeName)
  {
    try
    {
      var names = Directory.EnumerateFiles(@"\\.\pipe\", pipeName + "*").Select(Path.GetFileName).ToHashSet();
      return Enumerable.Range(0, PipeCount).Where(number => names.Contains(pipeName + number)).ToArray();
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
    {
      return [];
    }
  }

  /// <summary>
  /// Connects to the Discord that answers first. Several can run at once (stable, PTB, Canary), and other programs offer
  /// the same pipe, some without ever answering.
  /// </summary>
  /// <param name="app">The app to connect as.</param>
  /// <param name="onEvent">
  /// Gets name and data of every event, one after the other on the receive loop. It must not wait for a command.
  /// </param>
  /// <param name="token">Gives up.</param>
  /// <exception cref="RpcClosedException">Discord does not run, does not answer or refused the connection.</exception>
  public static async Task<RpcConnection> ConnectAsync(DiscordApp app, Action<string, JsonObject> onEvent,
    CancellationToken token)
  {
    var pipes = FindPipes(app.PipeName);
    if (pipes.Length == 0) throw new RpcClosedException("Discord is not running");

    var giveUp = CancellationTokenSource.CreateLinkedTokenSource(token);
    var attempts = pipes.Select(number => OpenAsync(app, number, onEvent, giveUp.Token)).ToList();
    RpcClosedException? refused = null;
    try
    {
      while (attempts.Count > 0)
      {
        var attempt = await Task.WhenAny(attempts);
        attempts.Remove(attempt);
        try
        {
          return await attempt;
        }
        catch (RpcClosedException e)
        {
          // a reason from Discord says more than silence
          if (refused?.Code == null) refused = e;
        }
      }
    }
    finally
    {
      _ = GiveUpAsync(giveUp, attempts);
    }

    throw refused!;
  }

  private static async Task GiveUpAsync(CancellationTokenSource giveUp, List<Task<RpcConnection>> attempts)
  {
    await giveUp.CancelAsync();
    foreach (var attempt in attempts)
    {
      try
      {
        await (await attempt).DisposeAsync();
      }
      catch (Exception e) when (e is RpcClosedException or OperationCanceledException)
      {
        // nothing to clean up
      }
    }

    giveUp.Dispose();
  }

  private static async Task<RpcConnection> OpenAsync(DiscordApp app, int number, Action<string, JsonObject> onEvent,
    CancellationToken token)
  {
    var pipe = new NamedPipeClientStream(".", app.PipeName + number, PipeDirection.InOut, PipeOptions.Asynchronous);
    var connection = new RpcConnection(pipe, onEvent);
    try
    {
      await pipe.ConnectAsync(TimeSpan.FromSeconds(2), token);
      // a pipe nobody reads from blocks even the first message, only closing it helps
      await using var abort = token.Register(() => connection.Close(new RpcClosedException("Given up")));
      await connection.HandshakeAsync(app.ClientId, token);
      token.ThrowIfCancellationRequested();
      return connection;
    }
    catch (Exception e)
    {
      await connection.DisposeAsync();
      token.ThrowIfCancellationRequested();
      if (e is RpcClosedException) throw;
      throw new RpcClosedException($"Discord does not answer ({e.GetType().Name})");
    }
  }

  private async Task HandshakeAsync(string clientId, CancellationToken token)
  {
    _reading = Task.Run(ReadAsync, CancellationToken.None);
    var hello = new JsonObject { ["v"] = 1, ["client_id"] = clientId };
    await WriteAsync(RpcOpcode.Handshake, hello, token);
    await _ready.Task.WaitAsync(HandshakeTimeout, token);
  }

  /// <summary>Sends a command and returns the data of its answer.</summary>
  /// <param name="command">Name of the command.</param>
  /// <param name="args">Its arguments.</param>
  /// <param name="token">Stops waiting. The command may still be carried out.</param>
  /// <param name="evt">The event to subscribe to or unsubscribe from.</param>
  /// <param name="timeout">How long to wait, for commands where Discord asks the user first.</param>
  /// <exception cref="RpcException">Discord refused the command.</exception>
  /// <exception cref="RpcClosedException">The connection is gone.</exception>
  /// <exception cref="TimeoutException">Discord did not answer.</exception>
  public async Task<JsonNode?> SendAsync(string command, JsonObject? args = null, CancellationToken token = default,
    string? evt = null, TimeSpan? timeout = null)
  {
    var nonce = Interlocked.Increment(ref _nonce).ToString();
    var answer = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
    _pending[nonce] = answer;
    try
    {
      // checked after adding, so an answer is never awaited that the ended receive loop no longer cancels
      if (_closeReason is { } reason) throw reason;

      var message = new JsonObject { ["cmd"] = command, ["args"] = args ?? new JsonObject(), ["nonce"] = nonce };
      if (evt != null) message["evt"] = evt;
      await WriteAsync(RpcOpcode.Frame, message, token);
      return await answer.Task.WaitAsync(timeout ?? CommandTimeout, token);
    }
    finally
    {
      _pending.TryRemove(nonce, out _);
    }
  }

  public Task<JsonNode?> SubscribeAsync(string evt, JsonObject? args, CancellationToken token) =>
    SendAsync("SUBSCRIBE", args, token, evt);

  public Task<JsonNode?> UnsubscribeAsync(string evt, JsonObject? args, CancellationToken token) =>
    SendAsync("UNSUBSCRIBE", args, token, evt);

  private Task WriteAsync(RpcOpcode opcode, JsonObject message, CancellationToken token) =>
    WriteAsync(opcode, JsonSerializer.SerializeToUtf8Bytes(message), token);

  private async Task WriteAsync(RpcOpcode opcode, byte[] payload, CancellationToken token)
  {
    await _writeLock.WaitAsync(token);
    try
    {
      // only the end of the connection stops a write: half a message would break everything after it
      await RpcFrame.WriteAsync(_stream, opcode, payload, Closed).WaitAsync(CommandTimeout);
    }
    catch (TimeoutException)
    {
      Close(new RpcClosedException("Discord does not read what the plugin sends"));
      throw _closeReason!;
    }
    catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
    {
      throw _closeReason ?? new RpcClosedException("The connection to Discord is gone");
    }
    finally
    {
      _writeLock.Release();
    }
  }

  private async Task ReadAsync()
  {
    var reason = new RpcClosedException("Discord ended the connection");
    try
    {
      while (await RpcFrame.ReadAsync(_stream, Closed) is { } frame)
      {
        switch (frame.Opcode)
        {
          case RpcOpcode.Frame:
            Handle(JsonNode.Parse(frame.Payload) as JsonObject);
            break;
          case RpcOpcode.Ping:
            await WriteAsync(RpcOpcode.Pong, frame.Payload, Closed);
            break;
          case RpcOpcode.Close:
            var close = JsonNode.Parse(frame.Payload) as JsonObject;
            var code = (int?)close.Number("code");
            reason = new RpcClosedException($"Discord closed the connection (code {code})", code);
            return;
        }
      }
    }
    catch (Exception e)
    {
      // also for broken messages: whatever happens, the connection has to end properly
      reason = new RpcClosedException($"The connection to Discord failed ({e.GetType().Name})");
    }
    finally
    {
      Close(reason);
    }
  }

  private void Handle(JsonObject? message)
  {
    var evt = message.Text("evt");
    if (message.Text("nonce") is { } nonce)
    {
      if (!_pending.TryRemove(nonce, out var answer)) return;
      if (evt == "ERROR")
      {
        var error = message.Object("data");
        answer.TrySetException(new RpcException(message.Text("cmd") ?? "?", (int)(error.Number("code") ?? 0),
          error.Text("message") ?? "no reason given"));
      }
      else
      {
        answer.TrySetResult(message!["data"]);
      }

      return;
    }

    var data = message.Object("data") ?? new JsonObject();
    if (evt == "READY") _ready.TrySetResult(data);
    else if (evt != null) _onEvent(evt, data);
  }

  private void Close(RpcClosedException reason)
  {
    _closeReason ??= reason;
    _closed.Cancel();
    _stream.Dispose();
    _ready.TrySetException(_closeReason);
    // nobody may be waiting for it anymore
    _ = _ready.Task.Exception;
    foreach (var nonce in _pending.Keys)
    {
      if (_pending.TryRemove(nonce, out var answer)) answer.TrySetException(_closeReason);
    }
  }

  public async ValueTask DisposeAsync()
  {
    Close(new RpcClosedException("Disconnected"));
    await _reading;
  }
}
