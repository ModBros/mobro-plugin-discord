using System.Text.Json;

namespace MoBro.Plugin.Discord.Metrics;

/// <summary>
/// Text MoBro shows as it is. MoBro removes HTML tags from text values and drops those that are JSON, so somebody
/// called <c>&lt;3</c> or <c>[1]</c> would lose it.
/// </summary>
internal static class SafeText
{
  /// <summary>Has no width, but the text is no JSON anymore.</summary>
  private const char Invisible = '\u200B';

  public static string Of(string text)
  {
    var safe = text.Replace('<', '\u2039');
    return IsJson(safe) ? Invisible + safe : safe;
  }

  private static bool IsJson(string text)
  {
    if (text.AsSpan().TrimStart() is not ['{' or '[', ..]) return false;

    try
    {
      using var _ = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true });
      return true;
    }
    catch (JsonException)
    {
      return false;
    }
  }
}
