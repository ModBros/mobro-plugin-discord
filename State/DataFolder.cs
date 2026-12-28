using Microsoft.Extensions.Logging;

namespace MoBro.Plugin.Discord.State;

/// <summary>
/// The folder for the login. MoBro deletes the data of its own persistence manager with every plugin update, which
/// would log everybody out, so the plugin uses a folder of its own.
/// </summary>
internal static class DataFolder
{
  /// <summary>Creates the folder if needed. Null if that fails, the plugin then forgets the login when it stops.</summary>
  public static string? Resolve(string name, ILogger logger)
  {
    var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModBros",
      "MoBro", "plugin-data", name);
    try
    {
      Directory.CreateDirectory(folder);
      return folder;
    }
    catch (Exception e)
    {
      logger.LogError(e, "Cannot use the data folder {Folder}, the login is lost when the plugin stops", folder);
      return null;
    }
  }
}
