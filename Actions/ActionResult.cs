using MoBro.Plugin.Discord.Rpc;
using MoBro.Plugin.SDK.Exceptions;

namespace MoBro.Plugin.Discord.Actions;

/// <summary>How the last action went, for dashboards: MoBro only writes a failed action to its log.</summary>
/// <param name="Code">One of the codes in docs/metric-contract.md, shared with other ModBros plugins.</param>
/// <param name="ActionId">The action it belongs to.</param>
/// <param name="At">When it started or ended, so two results in a row are never the same.</param>
/// <param name="Error">Why it failed.</param>
internal sealed record ActionResult(string Code, string? ActionId, DateTime? At, string? Error = null)
{
  public static readonly ActionResult Nothing = new("-", null, null);

  public static ActionResult Busy(string actionId) => new("busy", actionId, DateTime.UtcNow);
  public static ActionResult Ok(string actionId) => new("ok", actionId, DateTime.UtcNow);
  public static ActionResult Of(string actionId, Exception e) => new(CodeOf(e), actionId, DateTime.UtcNow, e.Message);

  private static string CodeOf(Exception e) => e switch
  {
    TimeoutException => "no_reaction",
    IOException => "not_connected",
    // the plugin itself saw that it cannot work, for example leaving without a channel
    PluginException => "not_possible",
    _ => "failed"
  };
}
