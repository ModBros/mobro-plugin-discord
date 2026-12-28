using System.Text.Json;
using System.Text.Json.Nodes;

namespace MoBro.Plugin.Discord.Rpc;

/// <summary>Reads fields that may be missing, null or of another type than expected.</summary>
internal static class JsonExtensions
{
  public static string? Text(this JsonObject? json, string name) => Value<string>(json, name, JsonValueKind.String);

  public static double? Number(this JsonObject? json, string name) =>
    json?[name] is JsonValue value && value.GetValueKind() == JsonValueKind.Number && value.TryGetValue<double>(out var number)
      ? number
      : null;

  public static bool? Flag(this JsonObject? json, string name) =>
    json?[name] is JsonValue value ? value.GetValueKind() switch
    {
      JsonValueKind.True => true,
      JsonValueKind.False => false,
      _ => null
    } : null;

  public static JsonObject? Object(this JsonObject? json, string name) => json?[name] as JsonObject;

  public static IEnumerable<JsonObject> Objects(this JsonObject? json, string name) =>
    (json?[name] as JsonArray)?.OfType<JsonObject>() ?? [];

  private static T? Value<T>(JsonObject? json, string name, JsonValueKind kind) where T : class =>
    json?[name] is JsonValue value && value.GetValueKind() == kind && value.TryGetValue<T>(out var result) ? result : null;
}
