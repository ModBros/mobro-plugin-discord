namespace MoBro.Plugin.Discord.State;

/// <summary>Values of the metric <c>connection_state</c>.</summary>
internal static class ConnectionStates
{
  /// <summary>Discord does not run on this PC.</summary>
  public const string Closed = "closed";

  public const string Connecting = "connecting";

  /// <summary>Discord runs but does not answer, or its server is not reachable.</summary>
  public const string Unreachable = "unreachable";

  /// <summary>Discord shows the question whether MoBro may connect.</summary>
  public const string WaitingForUser = "waiting_for_user";

  /// <summary>The user said no or logged out. Only the action asks again.</summary>
  public const string LoginRequired = "login_required";

  /// <summary>Discord does not allow this account to use the app: it is no tester.</summary>
  public const string NotAllowed = "not_allowed";

  public const string Connected = "connected";
}
