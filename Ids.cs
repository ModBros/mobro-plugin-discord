namespace MoBro.Plugin.Discord;

internal static class Ids
{
  // the builder filters by category, groups are only headings. "Me" sorts before "People" on purpose
  public const string CategoryMe = "category_me";
  public const string CategoryChannel = "category_channel";
  public const string CategoryPeople = "category_people";
  public const string CategoryStatus = "category_status";

  public const string GroupMe = "group_me";
  public const string GroupChannel = "group_channel";
  public const string GroupConnection = "group_connection";
  public const string GroupResults = "group_results";

  // metrics that actions refer to
  public const string Connected = "connected";
  public const string VoiceConnected = "voice_connected";
  public const string SelfMuted = "self_muted";
  public const string SelfDeafened = "self_deafened";

  /// <summary>How many people of the channel have metrics of their own.</summary>
  public const int UserSlots = 25;

  public static string GroupUser(int slot) => $"group_user_{slot:00}";
  public static string User(int slot, string field) => $"voice_user_{slot:00}_{field}";
}
