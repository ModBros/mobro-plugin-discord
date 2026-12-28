using System.Reflection;

namespace MoBro.Plugin.Discord;

/// <summary>The Discord app the plugin logs in with, and where it finds Discord.</summary>
/// <param name="ClientId">Application ID from the Discord developer portal. Not a secret.</param>
/// <param name="RedirectUri">
/// Must be registered for the app. Nobody listens there: over RPC the code comes back through the pipe, the address is only
/// compared when the code is exchanged.
/// </param>
/// <param name="ApiUrl">Base address of the OAuth endpoints, with a slash at the end.</param>
/// <param name="PipeName">Name of the pipes without their number.</param>
internal sealed record DiscordApp(string ClientId, string RedirectUri, Uri ApiUrl, string PipeName)
{
  /// <summary>
  /// Application ID this build was made with, see "Release" in the README. Empty unless it was set for the build: Discord does
  /// not allow it in the code of open source projects. There is no client secret, the app is a public client.
  /// </summary>
  internal static readonly string BuildClientId = typeof(DiscordApp).Assembly
    .GetCustomAttributes<AssemblyMetadataAttribute>()
    .FirstOrDefault(attribute => attribute.Key == "DiscordClientId")?.Value ?? "";

  private const string DefaultRedirectUri = "http://127.0.0.1:8765/callback";

  /// <summary>Discord only grants these to testers of the app until it approves the app.</summary>
  public static readonly string[] Scopes = ["rpc", "rpc.voice.read", "rpc.voice.write"];

  /// <summary>Folder for the login. Another app gets its own, so it never touches the login of the installed plugin.</summary>
  public string DataFolderName { get; init; } = "modbros_discord";

  public static DiscordApp WithClientId(string clientId) =>
    new(clientId, DefaultRedirectUri, new Uri("https://discord.com/api/oauth2/"), "discord-ipc-");

  /// <summary>An app that talks to <c>tools/FakeDiscord</c> on this PC.</summary>
  public static DiscordApp Fake(Uri apiUrl, string pipeName) =>
    new("fake-client-id", DefaultRedirectUri, apiUrl, pipeName) { DataFolderName = "modbros_discord_fake" };

  /// <summary>
  /// The app to use. Debug builds can use another client ID (<c>MOBRO_DISCORD_CLIENT_ID</c>) or the fake Discord
  /// (<c>MOBRO_DISCORD_FAKE</c>, the line it prints). Without one they connect to nothing. Release
  /// builds ignore both, so tokens only go to Discord.
  /// </summary>
  public static DiscordApp Current
  {
    get
    {
#if DEBUG
      if (Environment.GetEnvironmentVariable("MOBRO_DISCORD_FAKE")?.Split('|') is [var url, var pipe])
      {
        return Fake(new Uri(url), pipe);
      }

      if (Environment.GetEnvironmentVariable("MOBRO_DISCORD_CLIENT_ID") is { Length: > 0 } clientId)
      {
        return WithClientId(clientId) with { DataFolderName = "modbros_discord_dev" };
      }

      return WithClientId("");
#else
      return WithClientId(BuildClientId);
#endif
    }
  }
}
