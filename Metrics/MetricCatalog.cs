using MoBro.Plugin.SDK.Builders;
using MoBro.Plugin.SDK.Enums;
using MoBro.Plugin.SDK.Models;

namespace MoBro.Plugin.Discord.Metrics;

internal sealed record MetricDefinition(string Id, CoreMetricType Type, string Category, string Group);

/// <summary>Every metric with its type and group. The contract is in docs/metric-contract.md.</summary>
internal static class MetricCatalog
{
  public static readonly MetricDefinition[] All =
  [
    new("connection_state", CoreMetricType.Text, Ids.CategoryStatus, Ids.GroupConnection),
    new(Ids.Connected, CoreMetricType.Boolean, Ids.CategoryStatus, Ids.GroupConnection),
    new("connection_error", CoreMetricType.Text, Ids.CategoryStatus, Ids.GroupConnection),

    new(Ids.VoiceConnected, CoreMetricType.Boolean, Ids.CategoryChannel, Ids.GroupChannel),
    new("voice_channel_name", CoreMetricType.Text, Ids.CategoryChannel, Ids.GroupChannel),
    new("voice_server_name", CoreMetricType.Text, Ids.CategoryChannel, Ids.GroupChannel),
    new("voice_user_count", CoreMetricType.Numeric, Ids.CategoryChannel, Ids.GroupChannel),
    new("voice_user_names", CoreMetricType.Text, Ids.CategoryChannel, Ids.GroupChannel),
    new("voice_user_overflow", CoreMetricType.Numeric, Ids.CategoryChannel, Ids.GroupChannel),
    new("voice_speaking_count", CoreMetricType.Numeric, Ids.CategoryChannel, Ids.GroupChannel),
    new("voice_speaking_names", CoreMetricType.Text, Ids.CategoryChannel, Ids.GroupChannel),
    new("voice_last_speaker_name", CoreMetricType.Text, Ids.CategoryChannel, Ids.GroupChannel),
    new("voice_ping", CoreMetricType.Numeric, Ids.CategoryChannel, Ids.GroupChannel),

    new("self_name", CoreMetricType.Text, Ids.CategoryMe, Ids.GroupMe),
    new("self_avatar_url", CoreMetricType.Text, Ids.CategoryMe, Ids.GroupMe),
    new(Ids.SelfMuted, CoreMetricType.Boolean, Ids.CategoryMe, Ids.GroupMe),
    new("self_microphone_on", CoreMetricType.Boolean, Ids.CategoryMe, Ids.GroupMe),
    new(Ids.SelfDeafened, CoreMetricType.Boolean, Ids.CategoryMe, Ids.GroupMe),
    new("self_speaking", CoreMetricType.Boolean, Ids.CategoryMe, Ids.GroupMe),
    new("self_server_muted", CoreMetricType.Boolean, Ids.CategoryMe, Ids.GroupMe),
    new("self_server_deafened", CoreMetricType.Boolean, Ids.CategoryMe, Ids.GroupMe),

    ..Enumerable.Range(1, Ids.UserSlots).SelectMany(slot => new MetricDefinition[]
    {
      new(Ids.User(slot, "name"), CoreMetricType.Text, Ids.CategoryPeople, Ids.GroupUser(slot)),
      new(Ids.User(slot, "avatar_url"), CoreMetricType.Text, Ids.CategoryPeople, Ids.GroupUser(slot)),
      new(Ids.User(slot, "speaking"), CoreMetricType.Boolean, Ids.CategoryPeople, Ids.GroupUser(slot)),
      new(Ids.User(slot, "muted"), CoreMetricType.Boolean, Ids.CategoryPeople, Ids.GroupUser(slot)),
      new(Ids.User(slot, "deafened"), CoreMetricType.Boolean, Ids.CategoryPeople, Ids.GroupUser(slot)),
      new(Ids.User(slot, "is_self"), CoreMetricType.Boolean, Ids.CategoryPeople, Ids.GroupUser(slot))
    }),

    new("last_action", CoreMetricType.Text, Ids.CategoryStatus, Ids.GroupResults),
    new("last_action_id", CoreMetricType.Text, Ids.CategoryStatus, Ids.GroupResults),
    new("last_action_at", CoreMetricType.DateTime, Ids.CategoryStatus, Ids.GroupResults),
    new("last_action_error", CoreMetricType.Text, Ids.CategoryStatus, Ids.GroupResults)
  ];

  public static readonly string[] Categories = [Ids.CategoryMe, Ids.CategoryChannel, Ids.CategoryPeople, Ids.CategoryStatus];

  public static readonly string[] Groups =
  [
    Ids.GroupMe, Ids.GroupChannel, Ids.GroupConnection, Ids.GroupResults,
    ..Enumerable.Range(1, Ids.UserSlots).Select(Ids.GroupUser)
  ];

  public static IEnumerable<IMoBroItem> Items() =>
  [
    ..Categories.Select(id => MoBroItem.CreateCategory().WithId(id)
      .WithLabel($"categories.{id}.title", $"categories.{id}.desc").Build()),
    ..Groups.Select(id => MoBroItem.CreateGroup().WithId(id).WithLabel($"groups.{id}.title", $"groups.{id}.desc").Build()),
    ..All.Select(metric => MoBroItem.CreateMetric().WithId(metric.Id)
      .WithLabel($"metrics.{metric.Id}.title", $"metrics.{metric.Id}.desc").OfType(metric.Type).OfCategory(metric.Category)
      .OfGroup(metric.Group).Build())
  ];
}
