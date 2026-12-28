namespace MoBro.Plugin.Discord.Rpc;

/// <summary>
/// Discord answered a command with an error. The message has no text of Discord, which may contain IDs: it ends up in the log
/// and on dashboards.
/// </summary>
internal sealed class RpcException(string command, int code, string reason)
  : Exception($"Discord refused {command} (code {code})")
{
  public const int InvalidCommand = 4002;
  public const int InvalidPermissions = 4006;
  public const int InvalidToken = 4009;
  public const int OAuthError = 5000;

  public int Code { get; } = code;

  /// <summary>Text of Discord. Never log or publish it.</summary>
  public string Reason { get; } = reason;
}

/// <summary>There is no connection to Discord, or it ended.</summary>
internal sealed class RpcClosedException(string message, int? code = null) : IOException(message)
{
  public const int InvalidClientId = 4000;
  public const int RateLimited = 4002;
  public const int TokenRevoked = 4003;

  /// <summary>Why Discord closed the connection, null if it did not say.</summary>
  public int? Code { get; } = code;
}
