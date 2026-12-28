using Microsoft.Extensions.Logging;
using MoBro.Plugin.Discord.State;
using MoBro.Plugin.SDK.Models.Metrics;
using MoBro.Plugin.SDK.Services;

namespace MoBro.Plugin.Discord.Metrics;

/// <summary>Sends the metric values that changed to MoBro.</summary>
internal sealed class MetricPublisher(IMoBroService service, DiscordState state, ILogger logger)
{
  private readonly Lock _lock = new();
  private readonly Dictionary<string, object?> _published = [];
  private bool _stopped;

  public void Publish()
  {
    lock (_lock)
    {
      if (_stopped) return;

      var now = DateTimeOffset.UtcNow;
      var changed = state.GetValues()
        .Where(entry => !_published.TryGetValue(entry.Key, out var last) || !Equals(last, entry.Value))
        .ToArray();
      if (changed.Length == 0) return;

      var values = changed
        .Select(entry => new MetricValue(entry.Key, now, entry.Value is string text ? SafeText.Of(text) : entry.Value))
        .ToArray();
      try
      {
        service.UpdateMetricValues(values);
      }
      catch (Exception)
      {
        // one bad value must cost neither the others nor the plugin
        foreach (var value in values) PublishSingle(value);
      }

      foreach (var (id, value) in changed) _published[id] = value;
    }
  }

  /// <summary>
  /// Sends nothing from now on. Something that is still running must not overwrite the values of the next instance of the
  /// plugin, which starts right after a settings change.
  /// </summary>
  public void Stop()
  {
    lock (_lock) _stopped = true;
  }

  private void PublishSingle(MetricValue value)
  {
    try
    {
      service.UpdateMetricValue(value);
    }
    catch (Exception e)
    {
      logger.LogError(e, "MoBro rejected the value of {Metric}", value.Id);
    }
  }
}
