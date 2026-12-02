using System.Text.Json;

namespace TurfTime2.Helpers;

/// <summary>
/// Formats the opposing team name for match-report headers and list rows.
/// Missing or blank opponent stays hidden (backward compatible).
/// </summary>
public static class MatchOpponentDisplay
{
    public static string? Normalize(string? opponent)
    {
        var t = opponent?.Trim();
        return string.IsNullOrEmpty(t) ? null : t;
    }

    /// <summary>e.g. "vs North United", or null when no opponent is set.</summary>
    public static string? FormatVs(string? opponent)
    {
        var t = Normalize(opponent);
        return t is null ? null : $"vs {t}";
    }

    /// <summary>Reports picker row: date, optional "vs Opponent", optional duration in minutes (SessionSummary.MatchDuration).</summary>
    public static string PickerLabel(DateTime startTime, string? opponent, int matchDurationMinutes)
    {
        var displayText = $"{startTime:MMM dd, yyyy h:mm tt}";
        var vs = FormatVs(opponent);
        if (vs is not null)
            displayText += $" {vs}";
        if (matchDurationMinutes > 0)
            displayText += $" ({matchDurationMinutes} min)";
        return displayText;
    }

    public static string? FromSessionJson(JsonElement root)
    {
        foreach (var name in new[] { "Opponent", "opponent" })
        {
            if (root.TryGetProperty(name, out var el)
                && el.ValueKind is JsonValueKind.String
                && !string.IsNullOrWhiteSpace(el.GetString()))
            {
                return el.GetString();
            }
        }
        return null;
    }
}
