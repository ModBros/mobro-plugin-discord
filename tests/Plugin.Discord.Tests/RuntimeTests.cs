using System.Net;
using FakeDiscord;
using MoBro.Plugin.Discord.Auth;
using MoBro.Plugin.Discord.Rpc;
using MoBro.Plugin.SDK.Exceptions;
using static MoBro.Plugin.Discord.Tests.TestSetup;

namespace MoBro.Plugin.Discord.Tests;

public class RuntimeTests
{
  [Fact]
  public async Task FirstLoginShowsTheChannelAndWhoSpeaks()
  {
    using var folder = new TemporaryFolder();
    await using var setup = new TestSetup(folder);
    setup.Discord.Users.Add(new FakeUser(Alex, "alex") { GlobalName = "Alex" });
    setup.Discord.Join(Channel, Server);
    await setup.ConnectAsync();

    Assert.Equal("Lobby", setup.Value("voice_channel_name"));
    Assert.Equal("Test Server", setup.Value("voice_server_name"));
    Assert.Equal(2d, setup.Value("voice_user_count"));
    Assert.Equal("Alex", setup.Value("voice_user_02_name"));

    setup.Discord.Speak(Alex, true);
    await setup.WaitForAsync("voice_user_02_speaking", true);
    setup.Discord.Speak(Alex, false);
    await setup.WaitForAsync("voice_user_02_speaking", false);

    setup.Discord.Enter(new FakeUser(Sam, "sam"));
    await setup.WaitForAsync("voice_user_03_name", "sam");
    setup.Discord.Update(Sam, user => user.SelfDeaf = true);
    await setup.WaitForAsync("voice_user_03_deafened", true);
    setup.Discord.Leave(Sam);
    await setup.WaitForAsync("voice_user_03_name", null);

    setup.Discord.SetVoice(true, false);
    await setup.WaitForAsync("self_muted", true);
  }

  [Fact]
  public async Task FollowsYouToOtherChannels()
  {
    await using var setup = new TestSetup();
    await setup.ConnectAsync();
    Assert.Equal(false, setup.Value("voice_connected"));
    Assert.Equal(0d, setup.Value("voice_user_count"));

    setup.Discord.Join(Channel, Server);
    await setup.WaitForAsync("voice_connected", true);
    setup.Discord.ChannelName = "Other";
    setup.Discord.Join(OtherChannel);
    await setup.WaitForAsync("voice_channel_name", "Other");
    await setup.WaitForAsync("voice_server_name", null);
    Assert.Equal(5, setup.Discord.Subscriptions.Count(name => name.EndsWith(OtherChannel)));
    Assert.DoesNotContain(setup.Discord.Subscriptions, name => name.EndsWith(Channel));

    // back and forth faster than the plugin can follow
    for (var round = 0; round < 20; round++) setup.Discord.Join(round % 2 == 0 ? Channel : OtherChannel);
    setup.Discord.ChannelName = "Last";
    setup.Discord.Join(Channel);
    await setup.WaitForAsync("voice_channel_name", "Last");
    await WaitForAsync(() => setup.Discord.Subscriptions.Count(name => name.EndsWith(Channel)) == 5 &&
                             setup.Discord.Subscriptions.Length == 8, "only the last channel");

    setup.Discord.Join(null);
    await setup.WaitForAsync("voice_connected", false);
    await setup.WaitForAsync("voice_user_01_name", null);
  }

  [Fact]
  public async Task TheLoginIsStoredEncryptedAndUsedAgain()
  {
    using var folder = new TemporaryFolder();
    await using (var first = new TestSetup(folder))
    {
      await first.ConnectAsync();
      var stored = File.ReadAllBytes(folder.LoginFile);
      Assert.False(stored.AsSpan().IndexOf("access-"u8) >= 0);
      Assert.DoesNotContain("access-", first.Log.Text);
      Assert.DoesNotContain("refresh-", first.Log.Text);
      Assert.DoesNotContain("code-", first.Log.Text);
      Assert.DoesNotContain("access-", first.Store.Load(FakeDiscordServer.ClientId)!.ToString());
    }

    // another app gets nothing
    var store = new TokenStore(folder.Path, new ListLogger());
    Assert.NotNull(store.Load(FakeDiscordServer.ClientId));
    Assert.Null(store.Load("other"));
  }

  [Fact]
  public async Task ReconnectsWithoutAskingAgain()
  {
    await using var setup = new TestSetup();
    await setup.ConnectAsync();
    for (var round = 0; round < 3; round++)
    {
      setup.Discord.Disconnect();
      await setup.WaitForAsync("connected", false);
      await setup.WaitForAsync("connected", true);
    }

    Assert.Equal(1, setup.Discord.Count("AUTHORIZE"));
  }

  [Fact]
  public async Task ARejectedTokenIsRenewedOnce()
  {
    await using var setup = new TestSetup();
    await setup.ConnectAsync();
    setup.Discord.ExpireAccessTokens();
    setup.Discord.Disconnect(4003, "Token revoked");
    await setup.WaitForAsync("connected", false);
    await setup.WaitForAsync("connected", true);
    Assert.Equal(1, setup.Discord.Count("AUTHORIZE"));
  }

  [Fact]
  public async Task ARevokedLoginNeedsTheButton()
  {
    using var folder = new TemporaryFolder();
    await using var setup = new TestSetup(folder);
    await setup.ConnectAsync();
    setup.Discord.RevokeLogins();
    setup.Discord.Disconnect(4003, "Token revoked");
    await setup.WaitForAsync("connection_state", "login_required");
    Assert.False(File.Exists(folder.LoginFile));

    await setup.PressAsync("login");
    await setup.WaitForAsync("connected", true);
    Assert.Equal(2, setup.Discord.Count("AUTHORIZE"));
  }

  [Fact]
  public async Task ALoginThatEndsSoonIsRenewedBeforeConnecting()
  {
    using var folder = new TemporaryFolder();
    await using var setup = new TestSetup(folder);
    await setup.ConnectAsync();
    var old = setup.Store.Load(FakeDiscordServer.ClientId)!;

    // a second start of the plugin, some days later
    setup.Store.Save(old with { ExpiresAt = DateTimeOffset.UtcNow.AddHours(1) });
    await using var again = new TestSetup(folder, discord: setup.Discord);
    await again.ConnectAsync();
    Assert.NotEqual(old.AccessToken, again.Store.Load(FakeDiscordServer.ClientId)!.AccessToken);
    Assert.Equal(1, setup.Discord.Count("AUTHORIZE"));
  }

  [Fact]
  public async Task AProblemWithTheServerKeepsAValidLogin()
  {
    using var folder = new TemporaryFolder();
    await using var setup = new TestSetup(folder);
    await setup.ConnectAsync();
    setup.Store.Save(setup.Store.Load(FakeDiscordServer.ClientId)! with { ExpiresAt = DateTimeOffset.UtcNow.AddHours(1) });
    setup.Discord.TokenFailure = HttpStatusCode.ServiceUnavailable;

    await using var again = new TestSetup(folder, discord: setup.Discord);
    await again.ConnectAsync();
    Assert.True(File.Exists(folder.LoginFile));
  }

  [Theory]
  [InlineData(Consent.Deny, "login_required")]
  [InlineData(Consent.NoTester, "not_allowed")]
  public async Task AfterANoOnlyTheButtonAsksAgain(Consent answer, string expected)
  {
    await using var setup = new TestSetup();
    setup.Discord.Consent = answer;
    setup.Start();
    await setup.WaitForAsync("connection_state", expected);
    Assert.NotNull(setup.Value("connection_error"));

    // several rounds of the plugin
    await Task.Delay(200);
    Assert.Equal(expected, setup.Value("connection_state"));
    Assert.Equal(1, setup.Discord.Count("AUTHORIZE"));

    setup.Discord.Consent = Consent.Approve;
    await setup.PressAsync("login");
    await setup.WaitForAsync("connected", true);
    Assert.Null(setup.Value("connection_error"));
  }

  [Fact]
  public async Task WhileDiscordAsksThePluginWaitsAndStops()
  {
    await using var setup = new TestSetup();
    setup.Discord.Consent = Consent.Ignore;
    setup.Start();
    await setup.WaitForAsync("connection_state", "waiting_for_user");
    await Assert.ThrowsAsync<PluginException>(() => setup.PressAsync("login"));
    // the end of the test checks that the plugin stops at once
  }

  [Fact]
  public async Task LogOutAndInAgain()
  {
    using var folder = new TemporaryFolder();
    await using var setup = new TestSetup(folder);
    await setup.ConnectAsync();
    await setup.PressAsync("logout");
    await setup.WaitForAsync("connection_state", "login_required");
    Assert.False(File.Exists(folder.LoginFile));
    Assert.Null(setup.Value("self_name"));

    await setup.PressAsync("login");
    await setup.WaitForAsync("connected", true);
  }

  [Fact]
  public async Task DiscordStartsLater()
  {
    await using var setup = new TestSetup(discord: new FakeDiscordServer(running: false));
    setup.Start();
    await setup.WaitForAsync("connection_state", "closed");
    setup.Discord.Start();
    await setup.WaitForAsync("connected", true);
  }

  [Fact]
  public async Task DiscordIsClosed()
  {
    await using var setup = new TestSetup();
    setup.Discord.Join(Channel, Server);
    await setup.ConnectAsync();
    await setup.Discord.DisposeAsync();
    await setup.WaitForAsync("connection_state", "closed");
    Assert.Null(setup.Value("voice_channel_name"));
  }

  [Theory]
  [InlineData("UNSUBSCRIBE")]
  [InlineData("SUBSCRIBE", "UNSUBSCRIBE")]
  [InlineData("GET_GUILD")]
  public async Task RefusedDetailsCostNeitherTheConnectionNorPrivacy(params string[] refused)
  {
    await using var setup = new TestSetup();
    setup.Discord.Join(Channel, Server);
    await setup.ConnectAsync();
    setup.Discord.Refused.UnionWith(refused);
    setup.Discord.ChannelName = "Other";
    // as with channels that a bot creates and deletes
    setup.Discord.Join(OtherChannel, Server);
    await setup.WaitForAsync("voice_channel_name", "Other");
    await setup.PressAsync("mute_on");

    Assert.Equal(1, setup.Discord.Count("AUTHENTICATE"));
    AssertPrivate(setup);
  }

  [Fact]
  public async Task WithoutTheChannelTheMicrophoneStillWorks()
  {
    await using var setup = new TestSetup();
    setup.Discord.Join(Channel, Server);
    setup.Discord.Refused.Add("GET_SELECTED_VOICE_CHANNEL");
    await setup.ConnectAsync();
    await setup.PressAsync("mute_on");
    Assert.Equal(true, setup.Value("self_muted"));
    AssertPrivate(setup);
  }

  private static void AssertPrivate(TestSetup setup)
  {
    string[] personal = [Channel, OtherChannel, Server, FakeDiscordServer.SelfId, "Lobby", "Other", "Test Server", "tester"];
    Assert.All(personal, text =>
    {
      Assert.DoesNotContain(text, setup.Log.Text);
      Assert.DoesNotContain(text, $"{setup.Value("connection_error")} {setup.Value("last_action_error")}");
    });
  }

  [Fact]
  public async Task TheLoginIsRenewedNextToARunningConnection()
  {
    using var folder = new TemporaryFolder();
    await using var setup = new TestSetup(folder);
    await setup.ConnectAsync();
    var login = setup.Store.Load(FakeDiscordServer.ClientId)!;
    // valid while connecting, expired soon after, and Discord cannot renew it
    setup.Store.Save(login with { ExpiresAt = DateTimeOffset.UtcNow.AddDays(1).AddSeconds(1) });
    setup.Discord.TokenFailure = HttpStatusCode.ServiceUnavailable;
    await using var again = new TestSetup(folder, discord: setup.Discord);
    await again.ConnectAsync();
    await WaitForAsync(() => again.Log.Text.Contains("could not be renewed"), "a failed renewal");
    await Task.Delay(100);
    Assert.Equal(true, again.Value("connected"));
    Assert.Equal(2, setup.Discord.Count("AUTHENTICATE"));
  }

  [Fact]
  public async Task AnExpiredLoginIsRenewedBeforeEveryAttempt()
  {
    using var folder = new TemporaryFolder();
    await using var setup = new TestSetup(folder);
    await setup.ConnectAsync();
    setup.Store.Save(setup.Store.Load(FakeDiscordServer.ClientId)! with { ExpiresAt = DateTimeOffset.UtcNow.AddHours(-1) });
    setup.Discord.TokenFailure = HttpStatusCode.ServiceUnavailable;
    await using var again = new TestSetup(folder, discord: setup.Discord);
    again.Start();
    await again.WaitForAsync("connection_state", "unreachable");
    await Task.Delay(300);
    // no connection wasted on a token that cannot work
    Assert.Equal(1, setup.Discord.Count("AUTHENTICATE"));

    setup.Discord.TokenFailure = null;
    await again.WaitForAsync("connected", true);
  }

  [Fact]
  public async Task AFailedLogoutSaysSoAndCanBeRepeated()
  {
    using var folder = new TemporaryFolder();
    await using var setup = new TestSetup(folder);
    await setup.ConnectAsync();
    setup.Discord.TokenFailure = HttpStatusCode.ServiceUnavailable;
    await Assert.ThrowsAsync<DiscordAuthException>(() => setup.PressAsync("logout"));
    Assert.Equal("login_required", setup.Value("connection_state"));
    Assert.False(File.Exists(folder.LoginFile));
    await Assert.ThrowsAsync<DiscordAuthException>(() => setup.PressAsync("logout"));

    setup.Discord.TokenFailure = null;
    await setup.PressAsync("logout");
    Assert.Equal("ok", setup.Value("last_action"));
  }

  [Fact]
  public async Task WithoutARunningPluginLogoutFailsAtOnce()
  {
    await using var setup = new TestSetup();
    await Assert.ThrowsAsync<PluginException>(() => setup.PressAsync("logout"));
  }

  [Fact]
  public async Task ALoginThatDiscordCannotFinishSaysWhy()
  {
    await using var setup = new TestSetup();
    setup.Discord.TokenFailure = HttpStatusCode.ServiceUnavailable;
    setup.Start();
    await setup.WaitForAsync("connection_state", "login_required");
    Assert.NotNull(setup.Value("connection_error"));
  }

  [Fact]
  public async Task MuteAndDeafen()
  {
    await using var setup = new TestSetup();
    await setup.ConnectAsync();
    await setup.PressAsync("mute_toggle");
    Assert.True(setup.Discord.Mute);
    Assert.Equal(true, setup.Value("self_muted"));
    Assert.Equal("ok", setup.Value("last_action"));
    Assert.Equal("mute_toggle", setup.Value("last_action_id"));

    // two at once are one after the other
    await Task.WhenAll(setup.PressAsync("mute_toggle"), setup.PressAsync("mute_toggle"));
    Assert.True(setup.Discord.Mute);
    await setup.PressAsync("mute_off");
    Assert.False(setup.Discord.Mute);

    await setup.PressAsync("deafen_toggle");
    Assert.True(setup.Discord.Deaf);
    Assert.Equal(true, setup.Value("self_muted"));
    // whoever turns on the microphone wants to hear, too
    await setup.PressAsync("mute_toggle");
    Assert.False(setup.Discord.Deaf);
    Assert.Equal(false, setup.Value("self_muted"));
  }

  [Fact]
  public async Task OnlyTheChangedFieldIsSent()
  {
    await using var setup = new TestSetup();
    await setup.ConnectAsync();
    await setup.PressAsync("mute_on");
    var sent = setup.Discord.Commands.Single(entry => entry.Command == "SET_VOICE_SETTINGS");
    Assert.Equal("""{"mute":true}""", sent.Args.ToJsonString());
  }

  [Fact]
  public async Task LeaveTheChannel()
  {
    await using var setup = new TestSetup();
    await setup.ConnectAsync();
    await Assert.ThrowsAsync<PluginException>(() => setup.PressAsync("channel_leave"));
    Assert.Equal("not_possible", setup.Value("last_action"));

    setup.Discord.Join(Channel, Server);
    await setup.WaitForAsync("voice_connected", true);
    await setup.PressAsync("channel_leave");
    await setup.WaitForAsync("voice_connected", false);
  }

  [Fact]
  public async Task FailedActionsSayWhy()
  {
    await using var setup = new TestSetup();
    await Assert.ThrowsAsync<RpcClosedException>(() => setup.PressAsync("mute_toggle"));
    Assert.Equal("not_connected", setup.Value("last_action"));

    await setup.ConnectAsync();
    setup.Discord.SettingsLocked = true;
    await Assert.ThrowsAsync<RpcException>(() => setup.PressAsync("mute_toggle"));
    Assert.Equal("failed", setup.Value("last_action"));
    Assert.NotNull(setup.Value("last_action_error"));
  }
}
