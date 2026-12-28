using System.Text.Json.Nodes;
using MoBro.Plugin.Discord.Rpc;

namespace MoBro.Plugin.Discord.State;

/// <summary>Somebody in the voice channel. The ID stays inside of the plugin.</summary>
internal sealed record VoiceUser(string Id, string Name, string AvatarUrl, bool Muted, bool Deafened, bool ServerMuted,
  bool ServerDeafened)
{
  private const string Cdn = "https://cdn.discordapp.com";
  private const int DefaultAvatars = 6;

  /// <summary>Reads one entry of <c>voice_states</c> or the data of a <c>VOICE_STATE</c> event.</summary>
  public static VoiceUser? Read(JsonObject data)
  {
    var user = data.Object("user");
    if (user.Text("id") is not { } id) return null;

    var state = data.Object("voice_state");
    var serverMuted = state.Flag("mute") ?? false;
    var serverDeafened = state.Flag("deaf") ?? false;
    return new VoiceUser(id, Filled(data.Text("nick")) ?? NameOf(user) ?? "?", AvatarOf(user) ?? "",
      serverMuted || (state.Flag("self_mute") ?? false), serverDeafened || (state.Flag("self_deaf") ?? false),
      serverMuted, serverDeafened);
  }

  public static string? NameOf(JsonObject? user) => Filled(user.Text("global_name")) ?? Filled(user.Text("username"));

  public static string? AvatarOf(JsonObject? user)
  {
    if (user.Text("id") is not { } id || !ulong.TryParse(id, out var number)) return null;

    return user.Text("avatar") is { Length: > 0 } avatar
      ? $"{Cdn}/avatars/{number}/{Uri.EscapeDataString(avatar)}.png?size=128"
      : $"{Cdn}/embed/avatars/{(number >> 22) % DefaultAvatars}.png";
  }

  private static string? Filled(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;
}
