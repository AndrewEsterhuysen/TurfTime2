using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace TurfTime2.Helpers;

/// <summary>A closed poll's final results in the season log (teams/{teamId}/pollLog/{season}[_{n}].entries.{pollId}).</summary>
public sealed class PollLogEntry
{
    public string PollId { get; set; } = "";
    public string Kind { get; set; } = PollKinds.General;
    public string Question { get; set; } = "";
    public string CreatedByName { get; set; } = "";
    public DateTimeOffset? CreatedAt { get; set; }
    public DateTimeOffset? ContextAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public string ClosedReason { get; set; } = "";
    public List<string> Options { get; set; } = new();
    public List<PollLogPlayer> Players { get; set; } = new();
    public List<PollLogVote> Votes { get; set; } = new();
    public Dictionary<string, int?> Counts { get; set; } = new(StringComparer.Ordinal);

    public bool IsTeamSheet => Kind == PollKinds.TeamSheet;
    public bool HasMaybe => Options.Contains("maybe");
    public int Count(string key) => Counts.TryGetValue(key, out var v) && v is int n ? n : 0;
    public int? CountOrNull(string key) => Counts.TryGetValue(key, out var v) ? v : null;

    /// <summary>Team sheet: players with no answer. General: members who did not vote (null when unknown).</summary>
    public int? NoAnswer => IsTeamSheet ? Count("none") : (CountOrNull("members") is int m ? Math.Max(0, m - Count("voters")) : null);

    public string ReasonText => ClosedReason switch
    {
        "deadline" => "Closed at the deadline",
        "manual" => "Closed early",
        "deleted" => "Deleted while open",
        "open" => "Still open",
        _ => "Closed"
    };
}

public sealed class PollLogPlayer
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Answer { get; set; } = "none";
    public string ByName { get; set; } = "";
    public DateTimeOffset? At { get; set; }
}

public sealed class PollLogVote
{
    public string Uid { get; set; } = "";
    public string Name { get; set; } = "";
    public string Answer { get; set; } = "";
    public DateTimeOffset? At { get; set; }
}

public sealed class PollSeasonDoc
{
    public string Season { get; set; } = "";
    public int Parts { get; set; } = 1;
    public List<PollLogEntry> Entries { get; set; } = new();
}

public static class PollLogParser
{
    /// <summary>A live poll in the log shape (for emailing current results from the results page).</summary>
    public static PollLogEntry FromPoll(Poll p, int? memberCount = null)
    {
        var t = PollLogic.Tally(p, memberCount);
        var e = new PollLogEntry
        {
            PollId = p.Id, Kind = p.Kind, Question = p.Question, CreatedByName = p.CreatedByName, CreatedAt = p.CreatedAt,
            ContextAt = p.ContextAt, ClosedAt = p.ClosedAt, ClosedReason = p.IsClosed ? p.ClosedReason : "open", Options = p.Options.ToList(),
        };
        e.Counts["yes"] = t.Yes;
        e.Counts["no"] = t.No;
        if (p.HasMaybe) e.Counts["maybe"] = t.Maybe;
        if (p.IsTeamSheet)
        {
            e.Counts["none"] = t.None ?? 0;
            e.Counts["players"] = p.Roster.Count;
            foreach (var r in p.Roster)
            {
                p.Answers.TryGetValue(r.Key, out var a);
                e.Players.Add(new PollLogPlayer { Key = r.Key, Name = r.Name, Answer = a?.Answer ?? "none", ByName = a?.ByName ?? "", At = a?.At });
            }
        }
        else
        {
            e.Counts["voters"] = t.Answered;
            e.Counts["members"] = memberCount;
            foreach (var v in p.Votes.Values.OrderBy(v => v.At ?? DateTimeOffset.MaxValue))
                e.Votes.Add(new PollLogVote { Uid = v.Uid, Name = v.Name, Answer = v.Answer, At = v.At });
        }
        return e;
    }

    /// <summary>Parse one season log doc (REST JSON). Entries newest first.</summary>
    public static PollSeasonDoc Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var result = new PollSeasonDoc();
        if (!root.TryGetProperty("fields", out var f)) return result;
        result.Season = PollRest.S(f, "season");
        result.Parts = Math.Max(1, PollRest.I(f, "parts"));
        if (f.TryGetProperty("entries", out var entries) && PollRest.MapFields(entries) is { } ef)
            foreach (var kv in ef.EnumerateObject())
                if (PollRest.MapFields(kv.Value) is { } e)
                    result.Entries.Add(ParseEntry(kv.Name, e));
        result.Entries = Sort(result.Entries);
        return result;
    }

    public static List<PollLogEntry> Sort(IEnumerable<PollLogEntry> entries)
        => entries.OrderByDescending(e => e.ClosedAt ?? e.CreatedAt ?? DateTimeOffset.MinValue).ThenBy(e => e.PollId, StringComparer.Ordinal).ToList();

    internal static PollLogEntry ParseEntry(string pollId, JsonElement e)
    {
        var entry = new PollLogEntry
        {
            PollId = PollRest.S(e, "pollId") is { Length: > 0 } id ? id : pollId,
            Kind = PollRest.S(e, "kind") == PollKinds.TeamSheet ? PollKinds.TeamSheet : PollKinds.General,
            Question = PollRest.S(e, "question"),
            CreatedByName = PollRest.S(e, "createdByName"),
            CreatedAt = PollRest.T(e, "createdAt"),
            ContextAt = PollRest.T(e, "contextAt"),
            ClosedAt = PollRest.T(e, "closedAt"),
            ClosedReason = PollRest.S(e, "closedReason"),
        };
        if (e.TryGetProperty("options", out var opts))
            foreach (var v in PollRest.ArrayValues(opts))
                if (v.TryGetProperty("stringValue", out var sv) && sv.GetString() is { } o) entry.Options.Add(o);
        if (e.TryGetProperty("players", out var players))
            foreach (var v in PollRest.ArrayValues(players))
                if (PollRest.MapFields(v) is { } pf)
                    entry.Players.Add(new PollLogPlayer { Key = PollRest.S(pf, "key"), Name = PollRest.S(pf, "name"), Answer = PollRest.S(pf, "answer") is { Length: > 0 } a ? a : "none", ByName = PollRest.S(pf, "byName"), At = PollRest.T(pf, "at") });
        if (e.TryGetProperty("votes", out var votes))
            foreach (var v in PollRest.ArrayValues(votes))
                if (PollRest.MapFields(v) is { } vf)
                    entry.Votes.Add(new PollLogVote { Uid = PollRest.S(vf, "uid"), Name = PollRest.S(vf, "name"), Answer = PollRest.S(vf, "answer"), At = PollRest.T(vf, "at") });
        if (e.TryGetProperty("counts", out var counts) && PollRest.MapFields(counts) is { } cf)
            foreach (var kv in cf.EnumerateObject())
                entry.Counts[kv.Name] = kv.Value.TryGetProperty("nullValue", out _) ? null : PollRest.I(cf, kv.Name);
        return entry;
    }
}

/// <summary>Poll reports in the match report's look (same header, cards, tables) for Reports → Polls, email and share.</summary>
public static class PollReportHtml
{
    public const string EmailSubject = "Turf Timer Poll Report";
    public const string AttachmentBody = "Please find the attached poll report. Open the HTML file in any browser to view the report. You can also save it as a PDF using your browser's 'Print to PDF' feature.";

    public static string FileName(DateTime localNow, string id)
        => $"TurfTime_PollReport_{localNow:yyyyMMdd_HHmm}_{Safe(id)}.html";

    private static string Safe(string id)
    {
        var s = new string((id ?? "").Where(char.IsAsciiLetterOrDigit).ToArray());
        return s.Length == 0 ? "poll" : (s.Length > 20 ? s[..20] : s);
    }

    private static string H(string? s) => WebUtility.HtmlEncode(s ?? "");

    private static string When(DateTimeOffset? at, TimeZoneInfo? tz) => at is { } a ? PollLogic.FormatWhen(a, tz) : "";

    private static void Head(StringBuilder sb, string teamName, string subtitle)
    {
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html>");
        sb.AppendLine("<head>");
        sb.AppendLine("    <meta charset='utf-8'>");
        sb.AppendLine("    <meta name='viewport' content='width=device-width, initial-scale=1'>");
        sb.AppendLine("    <style>");
        sb.AppendLine("        body { font-family: Arial, sans-serif; margin: 20px; background-color: #f5f5f5; }");
        sb.AppendLine("        .header { text-align: center; font-size: 32px; font-weight: bold; color: #1b5e20; margin-bottom: 30px; }");
        sb.AppendLine("        .section { background-color: white; padding: 20px; margin-bottom: 20px; border-radius: 8px; box-shadow: 0 2px 4px rgba(0,0,0,0.1); }");
        sb.AppendLine("        .section-title { font-size: 20px; font-weight: bold; color: #2e7d32; margin-bottom: 15px; border-bottom: 2px solid #2e7d32; padding-bottom: 5px; }");
        sb.AppendLine("        table { width: 100%; border-collapse: collapse; margin-top: 10px; }");
        sb.AppendLine("        th { background-color: #2e7d32; color: white; padding: 12px; text-align: left; font-weight: bold; }");
        sb.AppendLine("        td { padding: 10px; border-bottom: 1px solid #e0e0e0; }");
        sb.AppendLine("        tr:hover { background-color: #f5f5f5; }");
        sb.AppendLine("        .summary-grid { display: grid; grid-template-columns: 1fr 1fr; gap: 15px; margin-top: 10px; }");
        sb.AppendLine("        .summary-item { padding: 15px; background-color: #e8f5e9; border-radius: 5px; }");
        sb.AppendLine("        .summary-label { font-weight: bold; color: #1b5e20; font-size: 14px; }");
        sb.AppendLine("        .summary-value { font-size: 24px; color: #2e7d32; margin-top: 5px; }");
        sb.AppendLine("        .summary-text { font-size: 18px; color: #2e7d32; margin-top: 5px; }");
        sb.AppendLine("        tr.ans-yes td.ans { color: #1b5e20; font-weight: bold; }");
        sb.AppendLine("        tr.ans-no td.ans { color: #b71c1c; font-weight: bold; }");
        sb.AppendLine("        tr.ans-maybe td.ans { color: #e65100; font-weight: bold; }");
        sb.AppendLine("        tr.ans-none td { color: #757575; }");
        sb.AppendLine("    </style>");
        sb.AppendLine("</head>");
        sb.AppendLine("<body>");
        sb.AppendLine("    <div class='header'>⚽ Turf Timer 🥅</div>");
        if (!string.IsNullOrWhiteSpace(teamName))
            sb.AppendLine($"    <div style='text-align:center; font-size:22px; font-weight:bold; color:#1b5e20; margin-top:-20px; margin-bottom:20px;'>{H(teamName)}</div>");
        sb.AppendLine($"    <div style='text-align:center; font-size:18px; font-weight:bold; color:#2e7d32; margin-top:-12px; margin-bottom:20px;'>{H(subtitle)}</div>");
    }

    private static void Tail(StringBuilder sb)
    {
        sb.AppendLine("</body>");
        sb.AppendLine("</html>");
    }

    private static void Item(StringBuilder sb, string label, string value, bool big = false, bool full = false)
    {
        sb.AppendLine(full ? "        <div class='summary-item' style='grid-column: 1 / -1;'>" : "        <div class='summary-item'>");
        sb.AppendLine($"            <div class='summary-label'>{H(label)}</div>");
        sb.AppendLine($"            <div class='{(big ? "summary-value" : "summary-text")}'>{H(value)}</div>");
        sb.AppendLine("        </div>");
    }

    public static string KindText(PollLogEntry e) => e.IsTeamSheet ? "Team sheet" : "General";

    private static void PollSections(StringBuilder sb, PollLogEntry e, TimeZoneInfo? tz)
    {
        sb.AppendLine("    <div class='section'>");
        sb.AppendLine("        <div class='section-title'>Poll Summary</div>");
        sb.AppendLine("        <div class='summary-grid'>");
        Item(sb, "Question", e.Question, full: true);
        Item(sb, "Type", KindText(e));
        Item(sb, "Asked by", string.IsNullOrWhiteSpace(e.CreatedByName) ? "-" : e.CreatedByName);
        Item(sb, "Asked", When(e.CreatedAt, tz) is { Length: > 0 } c ? c : "-");
        Item(sb, e.ReasonText, When(e.ClosedAt, tz) is { Length: > 0 } cl ? cl : "-");
        Item(sb, "Yes", e.Count("yes").ToString(CultureInfo.InvariantCulture), big: true);
        Item(sb, "No", e.Count("no").ToString(CultureInfo.InvariantCulture), big: true);
        if (e.HasMaybe) Item(sb, "Maybe", e.Count("maybe").ToString(CultureInfo.InvariantCulture), big: true);
        if (e.NoAnswer is int none) Item(sb, e.IsTeamSheet ? "No answer" : "Did not vote", none.ToString(CultureInfo.InvariantCulture), big: true);
        sb.AppendLine("        </div>");
        sb.AppendLine("    </div>");

        sb.AppendLine("    <div class='section'>");
        sb.AppendLine($"        <div class='section-title'>{(e.IsTeamSheet ? "Team Sheet" : "Votes")}</div>");
        sb.AppendLine("        <table>");
        if (e.IsTeamSheet)
        {
            sb.AppendLine("            <tr><th>Player</th><th>Answer</th><th>Answered by</th><th>When</th></tr>");
            foreach (var p in e.Players.OrderBy(p => Order(p.Answer)).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
                sb.AppendLine($"            <tr class='ans-{H(p.Answer)}'><td>{H(p.Name)}</td><td class='ans'>{H(PollLogic.AnswerLabel(p.Answer))}</td><td>{H(p.ByName)}</td><td>{H(When(p.At, tz))}</td></tr>");
        }
        else
        {
            sb.AppendLine("            <tr><th>Name</th><th>Answer</th><th>When</th></tr>");
            foreach (var v in e.Votes.OrderBy(v => Order(v.Answer)).ThenBy(v => v.At ?? DateTimeOffset.MaxValue))
                sb.AppendLine($"            <tr class='ans-{H(v.Answer)}'><td>{H(string.IsNullOrWhiteSpace(v.Name) ? "Teammate" : v.Name)}</td><td class='ans'>{H(PollLogic.AnswerLabel(v.Answer))}</td><td>{H(When(v.At, tz))}</td></tr>");
            if (e.Votes.Count == 0)
                sb.AppendLine("            <tr class='ans-none'><td colspan='3'>No votes</td></tr>");
        }
        sb.AppendLine("        </table>");
        sb.AppendLine("    </div>");
    }

    private static int Order(string a) => a switch { "yes" => 0, "maybe" => 1, "no" => 2, _ => 3 };

    /// <summary>One poll's final results.</summary>
    public static string ForPoll(PollLogEntry e, string teamName, TimeZoneInfo? tz = null)
    {
        var sb = new StringBuilder();
        Head(sb, teamName, "Poll Report");
        PollSections(sb, e, tz);
        Tail(sb);
        return sb.ToString();
    }

    /// <summary>A season: overview table, then each poll's results (newest first).</summary>
    public static string ForSeason(string season, IReadOnlyList<PollLogEntry> entries, string teamName, TimeZoneInfo? tz = null)
    {
        var sb = new StringBuilder();
        Head(sb, teamName, $"Poll Report · Season {season}");
        sb.AppendLine("    <div class='section'>");
        sb.AppendLine($"        <div class='section-title'>Season {H(season)} Summary</div>");
        sb.AppendLine("        <div class='summary-grid'>");
        Item(sb, "Polls", entries.Count.ToString(CultureInfo.InvariantCulture), big: true);
        Item(sb, "Team sheet polls", entries.Count(x => x.IsTeamSheet).ToString(CultureInfo.InvariantCulture), big: true);
        sb.AppendLine("        </div>");
        sb.AppendLine("        <table>");
        sb.AppendLine("            <tr><th>Closed</th><th>Question</th><th>Type</th><th>Yes</th><th>No</th><th>Maybe</th><th>No answer</th></tr>");
        foreach (var e in entries)
            sb.AppendLine($"            <tr><td>{H(When(e.ClosedAt, tz))}</td><td>{H(e.Question)}</td><td>{H(KindText(e))}</td><td>{e.Count("yes")}</td><td>{e.Count("no")}</td><td>{(e.HasMaybe ? e.Count("maybe").ToString(CultureInfo.InvariantCulture) : "-")}</td><td>{(e.NoAnswer is int n ? n.ToString(CultureInfo.InvariantCulture) : "-")}</td></tr>");
        if (entries.Count == 0)
            sb.AppendLine("            <tr><td colspan='7'>No closed polls this season yet.</td></tr>");
        sb.AppendLine("        </table>");
        sb.AppendLine("    </div>");
        foreach (var e in entries) PollSections(sb, e, tz);
        Tail(sb);
        return sb.ToString();
    }

    public static string Empty(string teamName, string message)
    {
        var sb = new StringBuilder();
        Head(sb, teamName, "Poll Report");
        sb.AppendLine($"    <div class='section'><div style='text-align:center; color:#555;'>{H(message)}</div></div>");
        Tail(sb);
        return sb.ToString();
    }
}
