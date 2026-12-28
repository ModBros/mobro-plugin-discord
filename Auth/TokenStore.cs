using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace MoBro.Plugin.Discord.Auth;

/// <summary>A Discord login. Its text form hides the tokens, so they can't end up in a log.</summary>
internal sealed record Tokens(string ClientId, string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt)
{
  public override string ToString() => nameof(Tokens);
}

/// <summary>
/// Keeps the login in its own file, encrypted for the current Windows user. Without a folder it only lives as long as the
/// plugin runs.
/// </summary>
internal sealed class TokenStore(string? folder, ILogger logger)
{
  public const string FileName = "auth.bin";
  private const int Attempts = 5;
  private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(100);
  private static readonly byte[] Entropy = "modbros_discord"u8.ToArray();

  private readonly string? _path = folder == null ? null : Path.Combine(folder, FileName);

  /// <summary>The stored login, or null if there is none that works with this client ID and Windows user.</summary>
  public Tokens? Load(string clientId)
  {
    if (_path == null || !File.Exists(_path)) return null;

    try
    {
      var tokens = JsonSerializer.Deserialize<Tokens>(Dpapi.Unprotect(Retry(() => File.ReadAllBytes(_path)), Entropy));
      if (tokens?.ClientId == clientId) return tokens;
      logger.LogInformation("The stored Discord login belongs to another app, a new login is needed");
    }
    catch (Exception e)
    {
      logger.LogWarning(e, "Failed to read the stored Discord login, a new login is needed");
    }

    return null;
  }

  /// <returns>Whether the login is stored. If not, the file holds an older one that may be used up.</returns>
  public bool Save(Tokens tokens)
  {
    if (_path == null) return true;

    try
    {
      var data = Dpapi.Protect(JsonSerializer.SerializeToUtf8Bytes(tokens), Entropy);
      Retry(() =>
      {
        var temporary = _path + ".tmp";
        File.WriteAllBytes(temporary, data);
        File.Move(temporary, _path, true);
        return true;
      });
      return true;
    }
    catch (Exception e)
    {
      logger.LogError(e, "Failed to store the Discord login");
      return false;
    }
  }

  public void Delete()
  {
    if (_path == null) return;

    try
    {
      Retry(() =>
      {
        File.Delete(_path);
        // left over if the plugin was ended while it stored a login
        File.Delete(_path + ".tmp");
        return true;
      });
    }
    catch (Exception e)
    {
      logger.LogWarning(e, "Failed to delete the stored Discord login");
    }
  }

  /// <summary>Another program may have the file open for a moment, e.g. a virus scanner.</summary>
  private static T Retry<T>(Func<T> access)
  {
    for (var attempt = 1;; attempt++)
    {
      try
      {
        return access();
      }
      catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < Attempts)
      {
        Thread.Sleep(RetryDelay);
      }
    }
  }
}
