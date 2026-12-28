using MoBro.Plugin.SDK.Builders;
using MoBro.Plugin.SDK.Enums;
using MoBro.Plugin.SDK.Models;

namespace MoBro.Plugin.Discord.Metrics;

internal sealed record MetricDefinition(string Id, CoreMetricType Type, string Group);

/// <summary>Every metric with its type and group. The contract is in docs/metric-contract.md.</summary>
internal static class MetricCatalog
{
  public static readonly MetricDefinition[] All =
  [
    new("connection_state", CoreMetricType.Text, Ids.GroupConnection),
    new(Ids.Connected, CoreMetricType.Boolean, Ids.GroupConnection),
    new("connection_error", CoreMetricType.Text, Ids.GroupConnection),

    new(Ids.VoiceConnected, CoreMetricType.Boolean, Ids.GroupChannel),
    new("voice_channel_name", CoreMetricType.Text, Ids.GroupChannel),
    new("voice_server_name", CoreMetricType.Text, Ids.GroupChannel),
    new("voice_user_count", CoreMetricType.Numeric, Ids.GroupChannel),
    new("voice_user_overflow", CoreMetricType.Numeric, Ids.GroupChannel),
    new("voice_speaking_count", CoreMetricType.Numeric, Ids.GroupChannel),
    new("voice_last_speaker_name", CoreMetricType.Text, Ids.GroupChannel),
    new("voice_ping", CoreMetricType.Numeric, Ids.GroupChannel),

    new("self_name", CoreMetricType.Text, Ids.GroupSelf),
    new("self_avatar_url", CoreMetricType.Text, Ids.GroupSelf),
    new(Ids.SelfMuted, CoreMetricType.Boolean, Ids.GroupSelf),
    new(Ids.SelfDeafened, CoreMetricType.Boolean, Ids.GroupSelf),
    new("self_speaking", CoreMetricType.Boolean, Ids.GroupSelf),
    new("self_server_muted", CoreMetricType.Boolean, Ids.GroupSelf),
    new("self_server_deafened", CoreMetricType.Boolean, Ids.GroupSelf),

    ..Enumerable.Range(1, Ids.UserSlots).SelectMany(slot => new MetricDefinition[]
    {
      new(Ids.User(slot, "name"), CoreMetricType.Text, Ids.GroupUsers),
      new(Ids.User(slot, "avatar_url"), CoreMetricType.Text, Ids.GroupUsers),
      new(Ids.User(slot, "speaking"), CoreMetricType.Boolean, Ids.GroupUsers),
      new(Ids.User(slot, "muted"), CoreMetricType.Boolean, Ids.GroupUsers),
      new(Ids.User(slot, "deafened"), CoreMetricType.Boolean, Ids.GroupUsers),
      new(Ids.User(slot, "is_self"), CoreMetricType.Boolean, Ids.GroupUsers)
    }),

    new("last_action", CoreMetricType.Text, Ids.GroupResults),
    new("last_action_id", CoreMetricType.Text, Ids.GroupResults),
    new("last_action_at", CoreMetricType.DateTime, Ids.GroupResults),
    new("last_action_error", CoreMetricType.Text, Ids.GroupResults)
  ];

  public static readonly string[] Groups =
  [
    Ids.GroupConnection, Ids.GroupChannel, Ids.GroupSelf, Ids.GroupUsers, Ids.GroupResults, Ids.GroupActions
  ];

  public static IEnumerable<IMoBroItem> Items() =>
  [
    MoBroItem.CreateCategory().WithId(Ids.Category)
      .WithLabel($"categories.{Ids.Category}.title", $"categories.{Ids.Category}.desc").Build(),
    ..Groups.Select(id => MoBroItem.CreateGroup().WithId(id).WithLabel($"groups.{id}.title", $"groups.{id}.desc").Build()),
    ..All.Select(metric => MoBroItem.CreateMetric().WithId(metric.Id)
      .WithLabel($"metrics.{metric.Id}.title", $"metrics.{metric.Id}.desc").OfType(metric.Type).OfCategory(Ids.Category)
      .OfGroup(metric.Group).Build())
  ];
}
