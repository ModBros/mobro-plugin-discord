using System.IO.Pipes;
using System.Text.Json.Nodes;
using FakeDiscord;
using MoBro.Plugin.Discord.Rpc;

namespace MoBro.Plugin.Discord.Tests;

public class RpcTests
{
  private static DiscordApp App(FakeDiscordServer discord) => DiscordApp.Fake(discord.ApiUrl, discord.PipeName);

  [Fact]
  public async Task FramesSurviveBeingReadInPieces()
  {
    using var stream = new MemoryStream();
    await RpcFrame.WriteAsync(stream, RpcOpcode.Frame, "{\"ä\":1}"u8.ToArray(), CancellationToken.None);
    Assert.Equal([1, 0, 0, 0, 8, 0, 0, 0], stream.ToArray()[..8]);

    using var slow = new OneByteStream(stream.ToArray());
    var frame = await RpcFrame.ReadAsync(slow, CancellationToken.None);
    Assert.Equal("{\"ä\":1}"u8.ToArray(), frame!.Value.Payload);
    Assert.Null(await RpcFrame.ReadAsync(slow, CancellationToken.None));
  }

  [Theory]
  [InlineData(-1)]
  [InlineData(int.MaxValue)]
  public async Task ABrokenLengthIsRefused(int length)
  {
    using var stream = new MemoryStream([1, 0, 0, 0, ..BitConverter.GetBytes(length)]);
    await Assert.ThrowsAsync<InvalidDataException>(() => RpcFrame.ReadAsync(stream, CancellationToken.None));
  }

  [Fact]
  public async Task WithoutDiscordItSaysSo()
  {
    var app = DiscordApp.Fake(new Uri("http://localhost:1/"), $"nobody-{Guid.NewGuid():N}-");
    var e = await Assert.ThrowsAsync<RpcClosedException>(() => RpcConnection.ConnectAsync(app, (_, _) => { }, default));
    Assert.Equal("Discord is not running", e.Message);
  }

  [Fact]
  public async Task AWrongClientIdKeepsTheReasonOfDiscord()
  {
    await using var discord = new FakeDiscordServer();
    var app = App(discord) with { ClientId = "other" };
    var e = await Assert.ThrowsAsync<RpcClosedException>(() => RpcConnection.ConnectAsync(app, (_, _) => { }, default));
    Assert.Equal(RpcClosedException.InvalidClientId, e.Code);
  }

  [Fact]
  public async Task RefusedCommandsCarryTheCode()
  {
    await using var discord = new FakeDiscordServer();
    await using var rpc = await RpcConnection.ConnectAsync(App(discord), (_, _) => { }, default);
    var e = await Assert.ThrowsAsync<RpcException>(() => rpc.SendAsync("GET_VOICE_SETTINGS"));
    Assert.Equal(RpcException.InvalidPermissions, e.Code);
  }

  [Fact]
  public async Task AnEndedConnectionAnswersEverybodyWhoWaits()
  {
    await using var discord = new FakeDiscordServer { Consent = Consent.Ignore };
    await using var rpc = await RpcConnection.ConnectAsync(App(discord), (_, _) => { }, default);
    var waiting = rpc.SendAsync("AUTHORIZE", new JsonObject(), timeout: TimeSpan.FromMinutes(1));
    discord.Disconnect(4002, "Rate limited");

    var e = await Assert.ThrowsAsync<RpcClosedException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(10)));
    Assert.Equal(RpcClosedException.RateLimited, e.Code);
    Assert.True(rpc.Closed.IsCancellationRequested);
    await Assert.ThrowsAsync<RpcClosedException>(() => rpc.SendAsync("GET_VOICE_SETTINGS"));
  }

  private static NamedPipeServerStream OtherProgram(FakeDiscordServer discord, int number) => new(discord.PipeName + number,
    PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

  [Fact]
  public async Task AnotherProgramThatNeverAnswersIsNoProblem()
  {
    await using var discord = new FakeDiscordServer(number: 1);
    // accepts the connection, but never reads
    await using var silent = OtherProgram(discord, 0);
    var accepted = silent.WaitForConnectionAsync();
    await using var rpc = await RpcConnection.ConnectAsync(App(discord), (_, _) => { }, default)
      .WaitAsync(TimeSpan.FromSeconds(4));
    await accepted.WaitAsync(TimeSpan.FromSeconds(4));
    Assert.False(rpc.Closed.IsCancellationRequested);
  }

  [Fact]
  public async Task ConnectingToASilentProgramCanBeStopped()
  {
    await using var discord = new FakeDiscordServer(running: false);
    await using var silent = OtherProgram(discord, 0);
    using var stop = new CancellationTokenSource();
    var connecting = RpcConnection.ConnectAsync(App(discord), (_, _) => { }, stop.Token);
    await silent.WaitForConnectionAsync().WaitAsync(TimeSpan.FromSeconds(4));
    await stop.CancelAsync();
    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connecting.WaitAsync(TimeSpan.FromSeconds(4)));
  }

  [Fact]
  public async Task AProgramThatSendsRubbishLeavesNoConnectionBehind()
  {
    await using var discord = new FakeDiscordServer(number: 1);
    await using var broken = OtherProgram(discord, 0);
    var sent = Task.Run(async () =>
    {
      await broken.WaitForConnectionAsync();
      await broken.WriteAsync(new byte[] { 1, 0, 0, 0, 255, 255, 255, 255 });
    });
    await using (await RpcConnection.ConnectAsync(App(discord), (_, _) => { }, default).WaitAsync(TimeSpan.FromSeconds(4)))
    {
      await sent.WaitAsync(TimeSpan.FromSeconds(4));
    }

    await TestSetup.WaitForAsync(() => discord.ConnectionCount == 0, "no connection");
  }

  private sealed class OneByteStream(byte[] data) : MemoryStream(data)
  {
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) =>
      base.ReadAsync(buffer[..Math.Min(1, buffer.Length)], token);
  }
}
