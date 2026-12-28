namespace MoBro.Plugin.Discord;

internal static class Ids
{
  public const string Category = "category_discord";

  public const string GroupConnection = "group_connection";
  public const string GroupChannel = "group_channel";
  public const string GroupSelf = "group_self";
  public const string GroupUsers = "group_users";
  public const string GroupResults = "group_results";
  public const string GroupActions = "group_actions";

  // metrics that actions refer to
  public const string Connected = "connected";
  public const string VoiceConnected = "voice_connected";
  public const string SelfMuted = "self_muted";
  public const string SelfDeafened = "self_deafened";

  /// <summary>How many people of the channel have metrics of their own.</summary>
  public const int UserSlots = 25;

  public static string User(int slot, string field) => $"voice_user_{slot:00}_{field}";
}
