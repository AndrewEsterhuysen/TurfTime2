using System.Text.Json;
using System.Text.RegularExpressions;
using TurfTime2.Models;

namespace TurfTime2;

/// <summary>
/// Player rows for the match report's Player Statistics table.
/// Pure (no MAUI APIs) so it can be unit-tested.
/// </summary>
/// <remarks>
/// Every team roster has 16 slots. Slots nobody was assigned to keep the default
/// label <see cref="Player.DefaultName"/> ("#11 Player"), and the end-of-match summary
/// stores all 16 slots, so unused slots used to show up in the report as placeholder rows.
/// </remarks>
public static class MatchReportPlayers
{
    /// <summary>App name shown in report and email output.</summary>
    public const string AppName = "Turf Timer";

    /// <summary>Email subject for a match report.</summary>
    public const string EmailSubject = AppName + " Match Report";

    public sealed record Row(string DisplayName, int FieldSeconds, int BenchSeconds, int RotationsIn, int RotationsOut);

    // "#11 Player" (current default), "#1 Player", and the legacy "Player 11" / "Player 01".
    private static readonly Regex DefaultHash = new(@"^#\s*0*(\d{1,2})\s+Player$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex DefaultLegacy = new(@"^Player\s+0*(\d{1,2})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// True when <paramref name="name"/> is empty or a default slot label (no real player name).
    /// When the row carries a slot id, the label must belong to that slot.
    /// </summary>
    public static bool IsUnnamed(string? name, int slotId, out int labelSlot)
    {
        labelSlot = 0;
        var n = (name ?? string.Empty).Trim();
        if (n.Length == 0) { labelSlot = slotId; return true; }
        var m = DefaultHash.Match(n);
        if (!m.Success) m = DefaultLegacy.Match(n);
        if (!m.Success) return false;
        labelSlot = int.Parse(m.Groups[1].Value);
        return slotId <= 0 || labelSlot == slotId;
    }

    /// <summary>Label for an unnamed slot that took part in the match.</summary>
    public static string UnnamedLabel(int slotId) => slotId > 0 ? $"Unnamed player (#{slotId})" : "Unnamed player";

    /// <summary>
    /// Rows to show in Player Statistics, in stored order. Unnamed slots that never played
    /// (no field, bench or goalie time, no rotations, no goals or assists) are left out. An unnamed
    /// slot that did take part is kept and labelled "Unnamed player (#N)". Named players are
    /// always kept, exactly as stored.
    /// </summary>
    public static List<Row> BuildRows(JsonElement root, JsonElement playerStats)
    {
        var rows = new List<Row>();
        if (playerStats.ValueKind != JsonValueKind.Array) return rows;

        HashSet<string>? goalNames = null;

        foreach (var player in playerStats.EnumerateArray())
        {
            if (player.ValueKind != JsonValueKind.Object) continue;
            if (!player.TryGetProperty("PlayerName", out var nameEl) && !player.TryGetProperty("playerName", out nameEl))
                continue;
            var name = nameEl.ValueKind == JsonValueKind.String ? nameEl.GetString() ?? "" : nameEl.ToString();

            var fieldTime = Int(player, "FieldSeconds", "timeOnField");
            var benchTime = Int(player, "BenchSeconds", "timeOnBench");
            var goalieTime = Int(player, "GoalieSeconds", "goalieSeconds");
            var rotIn = Int(player, "RotationsIn", "rotationsIn");
            var rotOut = Int(player, "RotationsOut", "rotationsOut");
            var slotId = Int(player, "SlotId", "slotId");

            var display = name;
            if (IsUnnamed(name, slotId, out var labelSlot))
            {
                goalNames ??= GoalNames(root);
                bool played = fieldTime > 0 || benchTime > 0 || goalieTime > 0 || rotIn > 0 || rotOut > 0
                              || (name.Trim().Length > 0 && goalNames.Contains(name.Trim()));
                if (!played) continue;
                display = UnnamedLabel(slotId > 0 ? slotId : labelSlot);
            }

            rows.Add(new Row(display, fieldTime, benchTime, rotIn, rotOut));
        }
        return rows;
    }

    /// <summary>Names credited with a goal or assist for our team (after score corrections).</summary>
    private static HashSet<string> GoalNames(JsonElement root)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var g in MatchGoalsReport.Build(root).Goals.Where(g => g.IsUs))
            {
                if (!string.IsNullOrWhiteSpace(g.Scorer)) set.Add(g.Scorer.Trim());
                if (!string.IsNullOrWhiteSpace(g.Assist)) set.Add(g.Assist.Trim());
            }
        }
        catch { /* malformed events: treat as no goals */ }
        return set;
    }

    private static int Int(JsonElement el, string pascal, string camel)
    {
        if (!el.TryGetProperty(pascal, out var v) && !el.TryGetProperty(camel, out v)) return 0;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)) return i;
        if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out var j)) return j;
        return 0;
    }
}
