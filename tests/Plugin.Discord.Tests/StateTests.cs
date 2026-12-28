using System.Text.Json.Nodes;
using FakeDiscord;
using MoBro.Plugin.Discord.Metrics;
using MoBro.Plugin.Discord.State;

namespace MoBro.Plugin.Discord.Tests;

public class StateTests
{
  private const string Self = FakeDiscordServer.SelfId;

  private static JsonObject Channel(params FakeUser[] users) => new()
  {
    ["id"] = "1", ["name"] = "Lobby", ["voice_states"] = new JsonArray([..users.Select(user => user.ToState())])
  };

  private static DiscordState NewState(UserOrder order = UserOrder.Join, bool includeSelf = true, params FakeUser[] users)
  {
    var state = new DiscordState(order, includeSelf);
    state.SetSelf(new FakeUser(Self, "me").ToUser());
    state.SetChannel(Channel(users), "Server");
    state.SetConnection(ConnectionStates.Connected);
    return state;
  }

  private static FakeUser User(int number, string? name = null) => new($"{1000 + number}", name ?? $"user{number}");
  private static JsonObject Speaker(string id) => new() { ["user_id"] = id };

  private static string[] Names(DiscordState state) => Enumerable.Range(1, Ids.UserSlots)
    .Select(slot => state.GetValues()[Ids.User(slot, "name")]).OfType<string>().ToArray();

  [Fact]
  public void YouAreFirstAndPeopleKeepTheirPlace()
  {
    var state = NewState(users: [User(1), User(2), new FakeUser(Self, "me")]);
    Assert.Equal(["me", "user1", "user2"], Names(state));

    state.SetUser(User(3).ToState());
    state.SetUser(new FakeUser("1001", "user1") { SelfMute = true }.ToState());
    Assert.Equal(["me", "user1", "user2", "user3"], Names(state));
    Assert.Equal(true, state.GetValues()[Ids.User(2, "muted")]);

    state.RemoveUser(User(2).ToState());
    Assert.Equal(["me", "user1", "user3"], Names(state));
    Assert.Null(state.GetValues()[Ids.User(4, "speaking")]);
  }

  [Fact]
  public void AlphabeticalAndWithoutYou()
  {
    var state = NewState(UserOrder.Alphabetical, false, User(1, "zoe"), new FakeUser(Self, "me"), User(2, "Ben"));
    Assert.Equal(["Ben", "zoe"], Names(state));
    Assert.Equal(3d, state.GetValues()["voice_user_count"]);
  }

  [Theory]
  [InlineData(true, 28, 3)]
  [InlineData(false, 28, 2)]
  [InlineData(true, 25, 0)]
  public void WhoeverDoesNotFitIsCounted(bool includeSelf, int people, double overflow)
  {
    FakeUser[] users = [new FakeUser(Self, "me"), ..Enumerable.Range(1, people - 1).Select(number => User(number))];
    Assert.Equal(overflow, NewState(includeSelf: includeSelf, users: users).GetValues()["voice_user_overflow"]);
  }

  [Fact]
  public void SpeakingFollowsThePeople()
  {
    var state = NewState(users: [new FakeUser(Self, "me"), User(1), User(2)]);
    state.SetSpeaking(Speaker("1001"), true);
    state.SetSpeaking(Speaker(Self), true);
    // somebody who is not in the channel
    state.SetSpeaking(Speaker("9999"), true);
    Assert.Equal(2d, state.GetValues()["voice_speaking_count"]);
    Assert.Equal(true, state.GetValues()["self_speaking"]);
    Assert.Equal(true, state.GetValues()[Ids.User(2, "speaking")]);

    state.SetSpeaking(Speaker(Self), false);
    // leaves in the middle of a sentence, Discord sends no stop for that
    state.RemoveUser(User(1).ToState());
    Assert.Equal(0d, state.GetValues()["voice_speaking_count"]);
    Assert.Equal("me", state.GetValues()["voice_last_speaker_name"]);
  }

  [Fact]
  public void NamesAsOneText()
  {
    var state = NewState(users: [User(1, "Alex"), new FakeUser(Self, "me"), User(2, "Sam")]);
    Assert.Equal("me, Alex, Sam", state.GetValues()["voice_user_names"]);
    Assert.Equal("", state.GetValues()["voice_speaking_names"]);
    state.SetSpeaking(Speaker("1002"), true);
    state.SetSpeaking(Speaker("1001"), true);
    Assert.Equal("Alex, Sam", state.GetValues()["voice_speaking_names"]);

    var full = NewState(users: Enumerable.Range(1, 28).Select(number => User(number)).ToArray());
    Assert.EndsWith("user25 +3", (string)full.GetValues()["voice_user_names"]!);
    full.SetChannel(null, null);
    Assert.Null(full.GetValues()["voice_user_names"]);
    Assert.Null(full.GetValues()["voice_speaking_names"]);
  }

  [Fact]
  public void NameAndPicture()
  {
    var nick = new FakeUser("80351110224678912", "nelly") { GlobalName = "Nelly", Nick = "Captain", Avatar = "a_12" };
    var state = NewState(users: [nick, new FakeUser("80351110224678913", "sam")]);
    var values = state.GetValues();
    Assert.Equal("Captain", values[Ids.User(1, "name")]);
    Assert.Equal("https://cdn.discordapp.com/avatars/80351110224678912/a_12.png?size=128", values[Ids.User(1, "avatar_url")]);
    Assert.Equal("https://cdn.discordapp.com/embed/avatars/5.png", values[Ids.User(2, "avatar_url")]);
    Assert.DoesNotContain(values.Where(value => value.Key.EndsWith("_name")), value => value.Value is string text && text.Contains("8035"));
  }

  [Fact]
  public void DeafenedMeansMuted()
  {
    var state = NewState();
    state.SetVoiceSettings(new JsonObject { ["mute"] = false, ["deaf"] = true });
    Assert.Equal(true, state.GetValues()[Ids.SelfMuted]);
    Assert.Equal(false, state.GetValues()["self_microphone_on"]);
    state.SetVoiceSettings(new JsonObject { ["deaf"] = false });
    Assert.Equal(false, state.GetValues()[Ids.SelfMuted]);
  }

  [Fact]
  public void WithoutAConnectionNothingIsKnown()
  {
    var state = NewState(users: [new FakeUser(Self, "me"), User(1)]);
    state.SetVoiceSettings(new JsonObject { ["mute"] = false, ["deaf"] = false });
    state.SetConnection(ConnectionStates.Closed);
    Assert.Equal(["connected", "connection_state", "last_action"],
      state.GetValues().Where(value => value.Value != null).Select(value => value.Key).Order());
  }

  [Fact]
  public void NothingShowsBeforeTheConnectionIsReady()
  {
    var state = new DiscordState();
    state.SetSelf(new FakeUser(Self, "me").ToUser());
    state.SetVoiceSettings(new JsonObject { ["mute"] = true });
    state.SetChannel(Channel(new FakeUser(Self, "me"), User(1)), "Server");
    Assert.Equal(["connected", "connection_state", "last_action"],
      state.GetValues().Where(value => value.Value != null).Select(value => value.Key).Order());
  }

  [Fact]
  public void OddDataDoesNoHarm()
  {
    var state = NewState(users: [User(1)]);
    foreach (var data in new[] { "{}", """{"user":null}""", """{"user":{"id":5},"user_id":7}""", """{"user":[],"voice_state":"x"}""" })
    {
      var json = JsonNode.Parse(data)!.AsObject();
      state.SetUser(json);
      state.RemoveUser(json);
      state.SetSpeaking(json, true);
      state.SetVoiceSettings(json);
      state.SetConnectionStatus(json);
    }

    Assert.Equal(["user1"], Names(state));
  }

  [Theory]
  [InlineData("<3 cats", "‹3 cats")]
  [InlineData("[1]", "\u200B[1]")]
  [InlineData("[1,]", "\u200B[1,]")]
  [InlineData("[TAG] Max", "[TAG] Max")]
  [InlineData("Max", "Max")]
  public void NamesSurviveMoBro(string name, string shown) => Assert.Equal(shown, SafeText.Of(name));
}
