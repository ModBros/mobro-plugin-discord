using System.Text.Json.Nodes;
using MoBro.Plugin.Discord.State;
using MoBro.Plugin.SDK.Builders;
using MoBro.Plugin.SDK.Exceptions;
using MoBro.Plugin.SDK.Models;

namespace MoBro.Plugin.Discord.Actions;

/// <summary>Every action of the plugin. A failing action throws, so MoBro logs it with the reason.</summary>
internal sealed class DiscordActions(DiscordRuntime runtime, DiscordState state, Action publish)
{
  // one after the other: a second toggle has to see what the first one did
  private readonly SemaphoreSlim _voiceLock = new(1, 1);

  public IEnumerable<IMoBroItem> Items() =>
  [
    Action("mute_toggle", Ids.CategoryMe, Ids.GroupMe, Ids.SelfMuted, () => SetMutedAsync(null)),
    Action("mute_on", Ids.CategoryMe, Ids.GroupMe, Ids.SelfMuted, () => SetMutedAsync(true)),
    Action("mute_off", Ids.CategoryMe, Ids.GroupMe, Ids.SelfMuted, () => SetMutedAsync(false)),
    Action("deafen_toggle", Ids.CategoryMe, Ids.GroupMe, Ids.SelfDeafened, () => SetDeafenedAsync(null)),
    Action("deafen_on", Ids.CategoryMe, Ids.GroupMe, Ids.SelfDeafened, () => SetDeafenedAsync(true)),
    Action("deafen_off", Ids.CategoryMe, Ids.GroupMe, Ids.SelfDeafened, () => SetDeafenedAsync(false)),
    Action("channel_leave", Ids.CategoryChannel, Ids.GroupChannel, Ids.VoiceConnected, LeaveAsync),
    Action("login", Ids.CategoryStatus, Ids.GroupConnection, Ids.Connected, () =>
    {
      runtime.RequestLogin();
      return Task.CompletedTask;
    }),
    Action("logout", Ids.CategoryStatus, Ids.GroupConnection, Ids.Connected, () => runtime.LogoutAsync())
  ];

  /// <param name="muted">Null for the opposite of now.</param>
  private Task SetMutedAsync(bool? muted) => InTurnAsync(async () =>
  {
    var wanted = muted ?? !(state.Muted ?? true);
    // as in Discord: whoever wants to talk also wants to hear
    var change = wanted || state.Deafened != true
      ? new JsonObject { ["mute"] = wanted }
      : new JsonObject { ["mute"] = false, ["deaf"] = false };
    await ChangeAsync(change);
    Check(state.Muted, wanted);
  });

  private Task SetDeafenedAsync(bool? deafened) => InTurnAsync(async () =>
  {
    var wanted = deafened ?? !(state.Deafened ?? true);
    await ChangeAsync(new JsonObject { ["deaf"] = wanted });
    Check(state.Deafened, wanted);
  });

  private async Task ChangeAsync(JsonObject change)
  {
    var settings = await runtime.SendAsync("SET_VOICE_SETTINGS", change);
    state.SetVoiceSettings(settings as JsonObject);
    publish();
  }

  private static void Check(bool? value, bool wanted)
  {
    if (value != wanted)
    {
      throw new PluginException("Discord did not change it. Another program, such as Stream Deck, may control the voice settings");
    }
  }

  private async Task LeaveAsync()
  {
    if (state.Connection == ConnectionStates.Connected && !state.InChannel)
    {
      throw new PluginException("You are in no voice channel");
    }

    await runtime.SendAsync("SELECT_VOICE_CHANNEL", new JsonObject { ["channel_id"] = null });
  }

  private async Task InTurnAsync(Func<Task> work)
  {
    await _voiceLock.WaitAsync();
    try
    {
      await work();
    }
    finally
    {
      _voiceLock.Release();
    }
  }

  private IMoBroItem Action(string id, string category, string group, string metric, Func<Task> work) => MoBroItem.CreateAction()
    .WithId(id)
    .WithLabel($"actions.{id}.title", $"actions.{id}.desc")
    .OfCategory(category)
    .OfGroup(group)
    .WithMetric(metric)
    .WithAsyncHandler(_ => RunAsync(id, work))
    .Build();

  /// <summary>Async, so a problem always ends in a failed task: MoBro logs that, but stops the plugin for a thrown one.</summary>
  private async Task RunAsync(string id, Func<Task> work)
  {
    Report(ActionResult.Busy(id));
    try
    {
      await work();
      Report(ActionResult.Ok(id));
    }
    catch (Exception e)
    {
      Report(ActionResult.Of(id, e));
      throw;
    }
  }

  private void Report(ActionResult result)
  {
    state.SetLastAction(result);
    publish();
  }
}
