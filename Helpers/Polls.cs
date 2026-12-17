using System.Globalization;
using System.Text;
using System.Text.Json;

namespace TurfTime2.Helpers;

// Polls (specs/polls.md): team-sheet polls (Yes/No/Maybe per player) and general polls (one vote per member).
// Pure models, Firestore REST parse/commit builders and card rules. No MAUI/Firebase types, so tests can include it.

public static class PollKinds
{
    public const string TeamSheet = "teamSheet";
    public const string General = "general";
    /// <summary>Chat pointer message kind (id poll_{pollId}).</summary>
    public const string MessageKind = "poll";
    /// <summary>Chat reminder message kind (id pollrem_{pollId}_{n}).</summary>
    public const string ReminderKind = "poll_reminder";

    public static bool IsPollMessage(string? kind)
        => string.Equals(kind, MessageKind, StringComparison.Ordinal) || string.Equals(kind, ReminderKind, StringComparison.Ordinal);
}

public sealed class PollRosterEntry
{
    public string Key { get; set; } = "";
    public int SlotId { get; set; }
    public string Name { get; set; } = "";
    public string PlayerId { get; set; } = "";
    public bool IsGuest => Key.StartsWith("g", StringComparison.Ordinal);
}

public sealed class PollAnswer
{
    public string Key { get; set; } = "";
    public string Answer { get; set; } = "";
    public string ByUid { get; set; } = "";
    public string ByName { get; set; } = "";
    public DateTimeOffset? At { get; set; }
}

public sealed class PollVote
{
    public string Uid { get; set; } = "";
    public string Answer { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTimeOffset? At { get; set; }
}

public sealed class Poll
{
    public string Id { get; set; } = "";
    public string TeamId { get; set; } = "";
    public string Kind { get; set; } = PollKinds.General;
    public string Question { get; set; } = "";
    public string Note { get; set; } = "";
    public List<string> Options { get; set; } = new();
    public string Status { get; set; } = "open";
    public string CreatedByUid { get; set; } = "";
    public string CreatedByName { get; set; } = "";
    public DateTimeOffset? CreatedAt { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public DateTimeOffset? ContextAt { get; set; }
    public DateTimeOffset? ClosesAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public string ClosedReason { get; set; } = "";
    public int ReminderCount { get; set; }
    public DateTimeOffset? LastReminderAt { get; set; }
    public List<PollRosterEntry> Roster { get; set; } = new();
    public Dictionary<string, PollAnswer> Answers { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, PollVote> Votes { get; set; } = new(StringComparer.Ordinal);

    public bool IsTeamSheet => string.Equals(Kind, PollKinds.TeamSheet, StringComparison.Ordinal);
    public bool IsClosed => !string.Equals(Status, "open", StringComparison.Ordinal);
    public bool HasMaybe => Options.Contains("maybe");
    /// <summary>Open and before its deadline (the server closes it at the deadline).</summary>
    public bool AcceptsAnswers(DateTimeOffset now) => !IsClosed && (ClosesAt is null || now <= ClosesAt.Value);
}

public sealed class PollTally
{
    public int Yes { get; set; }
    public int No { get; set; }
    public int Maybe { get; set; }
    /// <summary>Team sheet: players with no answer. General: members who have not voted (null if unknown).</summary>
    public int? None { get; set; }
    public int Answered => Yes + No + Maybe;
}

/// <summary>One line in a results group: "Lily" with "Mum · Tue 3:10 pm" detail.</summary>
public sealed record PollResultLine(string Name, string Detail);

public sealed record PollResultGroup(string Answer, string Label, IReadOnlyList<PollResultLine> Lines);

public static class PollLogic
{
    public const int QuestionMax = 140;
    public const int NoteMax = 300;
    public const int RosterMax = 30;
    public const int GuestMax = 4;
    public const int NameMax = 40;
    public static readonly TimeSpan ClosedCardDays = TimeSpan.FromDays(7);
    public static readonly TimeSpan ReminderGap = TimeSpan.FromHours(1);
    public static readonly string[] SheetOptions = ["yes", "no", "maybe"];

    public static string SlotKey(int slotId) => "s" + slotId.ToString(CultureInfo.InvariantCulture);
    public static string GuestKey(int n) => "g" + n.ToString(CultureInfo.InvariantCulture);
    public static string PointerMessageId(string pollId) => "poll_" + pollId;
    public static string ReminderMessageId(string pollId, int n) => "pollrem_" + pollId + "_" + n.ToString(CultureInfo.InvariantCulture);

    public static string? PollIdFromMessageId(string? messageId)
    {
        if (string.IsNullOrEmpty(messageId) || !messageId.StartsWith("poll_", StringComparison.Ordinal)) return null;
        var id = messageId[5..];
        return id.Length == 0 ? null : id;
    }

    /// <summary>Poll id from a pointer (poll_{id}) or reminder (pollrem_{id}_{n}) message id.</summary>
    public static string? PollIdFromAnyMessageId(string? messageId)
    {
        if (string.IsNullOrEmpty(messageId)) return null;
        if (messageId.StartsWith("pollrem_", StringComparison.Ordinal))
        {
            var last = messageId.LastIndexOf('_');
            return last > 8 ? messageId[8..last] : null;
        }
        return PollIdFromMessageId(messageId);
    }

    public static string AnswerLabel(string? answer) => answer switch
    {
        "yes" => "Yes",
        "no" => "No",
        "maybe" => "Maybe",
        _ => "No answer"
    };

    private static readonly char[] IdChars = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789".ToCharArray();

    public static string NewPollId(Random? rng = null)
    {
        var r = rng ?? Random.Shared;
        var sb = new StringBuilder(20);
        for (var i = 0; i < 20; i++) sb.Append(IdChars[r.Next(IdChars.Length)]);
        return sb.ToString();
    }

    /// <summary>Roster snapshot for a team-sheet poll: named, non-borrowed players by name, then up to 4 guests.</summary>
    public static List<PollRosterEntry> BuildRoster(IEnumerable<(int SlotId, string Name, string PlayerId, bool Borrowed)> players, IEnumerable<string>? guests)
    {
        var list = new List<PollRosterEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in players.Where(p => !p.Borrowed && p.SlotId > 0 && !string.IsNullOrWhiteSpace(p.Name))
                     .OrderBy(p => p.Name.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            var key = SlotKey(p.SlotId);
            if (!seen.Add(key)) continue;
            list.Add(new PollRosterEntry { Key = key, SlotId = p.SlotId, Name = Trunc(p.Name.Trim(), 80), PlayerId = Trunc(p.PlayerId ?? "", 64) });
        }
        var g = 0;
        foreach (var name in guests ?? [])
        {
            if (string.IsNullOrWhiteSpace(name) || g >= GuestMax) continue;
            g++;
            list.Add(new PollRosterEntry { Key = GuestKey(g), Name = Trunc(name.Trim(), 80) });
        }
        return list.Count > RosterMax ? list.Take(RosterMax).ToList() : list;
    }

    /// <summary>Null if the poll can be created, else a short message for the user.</summary>
    public static string? ValidateCreate(string kind, string? question, string? note, DateTimeOffset? closesAt, DateTimeOffset now, int rosterCount)
    {
        var q = (question ?? "").Trim();
        if (q.Length == 0) return "Enter a question.";
        if (q.Length > QuestionMax) return $"Keep the question to {QuestionMax} characters.";
        if ((note ?? "").Trim().Length > NoteMax) return $"Keep the note to {NoteMax} characters.";
        if (closesAt is { } c && c <= now.AddMinutes(1)) return "Pick a deadline in the future.";
        if (kind == PollKinds.TeamSheet)
        {
            if (rosterCount == 0) return "The team sheet has no players.";
            if (rosterCount > RosterMax) return $"A team sheet poll can list up to {RosterMax} players.";
        }
        return null;
    }

    public static PollTally Tally(Poll poll, int? memberCount = null)
    {
        var t = new PollTally();
        if (poll.IsTeamSheet)
        {
            var none = 0;
            foreach (var r in poll.Roster)
            {
                if (poll.Answers.TryGetValue(r.Key, out var a)) Count(t, a.Answer);
                else none++;
            }
            t.None = none;
        }
        else
        {
            foreach (var v in poll.Votes.Values) Count(t, v.Answer);
            t.None = memberCount is int m ? Math.Max(0, m - t.Answered) : null;
        }
        return t;
    }

    private static void Count(PollTally t, string answer)
    {
        switch (answer)
        {
            case "yes": t.Yes++; break;
            case "no": t.No++; break;
            case "maybe": t.Maybe++; break;
        }
    }

    /// <summary>"Yes 5 · No 2 · Maybe 1 · 4 not answered".</summary>
    public static string Summary(Poll poll, PollTally t)
    {
        var parts = new List<string> { $"Yes {t.Yes}", $"No {t.No}" };
        if (poll.HasMaybe) parts.Add($"Maybe {t.Maybe}");
        if (t.None is int n && n > 0) parts.Add(poll.IsTeamSheet ? $"{n} not answered" : $"{n} not voted");
        return string.Join(" · ", parts);
    }

    /// <summary>Results grouped by answer (names shown: live results show names). Team sheet adds "No answer".</summary>
    public static List<PollResultGroup> Groups(Poll poll, TimeZoneInfo? tz = null)
    {
        var groups = new List<PollResultGroup>();
        var answers = poll.HasMaybe || poll.IsTeamSheet ? SheetOptions : new[] { "yes", "no" };
        foreach (var ans in answers)
        {
            List<PollResultLine> lines;
            if (poll.IsTeamSheet)
            {
                lines = poll.Roster
                    .Where(r => poll.Answers.TryGetValue(r.Key, out var a) && a.Answer == ans)
                    .Select(r =>
                    {
                        var a = poll.Answers[r.Key];
                        return new PollResultLine(r.Name, Detail(a.ByName, a.At, tz));
                    })
                    .ToList();
            }
            else
            {
                lines = poll.Votes.Values.Where(v => v.Answer == ans)
                    .OrderBy(v => v.At ?? DateTimeOffset.MaxValue)
                    .Select(v => new PollResultLine(string.IsNullOrWhiteSpace(v.Name) ? "Teammate" : v.Name, Detail("", v.At, tz)))
                    .ToList();
            }
            groups.Add(new PollResultGroup(ans, AnswerLabel(ans), lines));
        }
        if (poll.IsTeamSheet)
        {
            var none = poll.Roster.Where(r => !poll.Answers.ContainsKey(r.Key)).Select(r => new PollResultLine(r.Name, "")).ToList();
            groups.Add(new PollResultGroup("none", "No answer", none));
        }
        return groups;
    }

    private static string Detail(string byName, DateTimeOffset? at, TimeZoneInfo? tz)
    {
        var when = at is { } a ? FormatWhen(a, tz) : "";
        if (string.IsNullOrWhiteSpace(byName)) return when;
        return when.Length == 0 ? byName : byName + " · " + when;
    }

    public static string FormatWhen(DateTimeOffset at, TimeZoneInfo? tz)
    {
        var local = tz is null ? at.ToLocalTime() : TimeZoneInfo.ConvertTime(at, tz);
        return local.ToString("ddd d MMM, h:mm tt", CultureInfo.InvariantCulture).Replace("AM", "am").Replace("PM", "pm");
    }

    /// <summary>"Closes Sat 14 Dec, 3:00 pm", "No deadline", "Closed Sat 14 Dec, 3:00 pm".</summary>
    public static string StatusText(Poll poll, DateTimeOffset now, TimeZoneInfo? tz = null)
    {
        if (poll.IsClosed)
            return poll.ClosedAt is { } c ? "Closed " + FormatWhen(c, tz) : "Closed";
        if (poll.ClosesAt is { } d)
            return d <= now ? "Closing…" : "Closes " + FormatWhen(d, tz);
        return "No deadline";
    }

    /// <summary>Open polls show in Chat; a closed poll card stays for 7 days after it closed.</summary>
    public static bool IsCardVisible(Poll poll, DateTimeOffset now)
    {
        if (!poll.IsClosed) return true;
        var closed = poll.ClosedAt ?? poll.UpdatedAt;
        return closed is { } c && now - c < ClosedCardDays;
    }

    /// <summary>True when the poll should drop out of the device's remembered list (closed for over 7 days).</summary>
    public static bool IsExpired(Poll poll, DateTimeOffset now) => !IsCardVisible(poll, now);

    public static bool HasAnswered(Poll poll, string uid)
    {
        if (string.IsNullOrEmpty(uid)) return false;
        return poll.IsTeamSheet
            ? poll.Answers.Values.Any(a => string.Equals(a.ByUid, uid, StringComparison.Ordinal))
            : poll.Votes.ContainsKey(uid);
    }

    /// <summary>
    /// Any visible poll card can be hidden on this device, even before answering, to read the chat.
    /// Hiding is reversible: the hidden-polls bar at the top of Chat shows it again.
    /// </summary>
    public static bool CanHide(Poll poll, string uid) => poll is not null;

    public static bool CanManage(Poll poll, string uid, bool isPollAdmin)
        => isPollAdmin || (!string.IsNullOrEmpty(uid) && string.Equals(poll.CreatedByUid, uid, StringComparison.Ordinal));

    public static bool CanRemind(Poll poll, DateTimeOffset now)
        => poll.AcceptsAnswers(now) && (poll.LastReminderAt is null || now >= poll.LastReminderAt.Value + ReminderGap);

    /// <summary>The deadline passed but the poll is still open (the Cloud Task has not run): a manager's app closes it.</summary>
    public static bool NeedsFallbackClose(Poll poll, DateTimeOffset now)
        => !poll.IsClosed && poll.ClosesAt is { } d && d <= now;

    /// <summary>Calendar-year season for the season log, in Sydney time (matches functions/polls.js seasonOf).</summary>
    public static string SeasonOf(DateTimeOffset at, TimeZoneInfo? sydney)
    {
        var local = sydney is null ? at.ToOffset(TimeSpan.FromHours(10)) : TimeZoneInfo.ConvertTime(at, sydney);
        return local.Year.ToString(CultureInfo.InvariantCulture);
    }

    public static string Trunc(string s, int max) => s.Length <= max ? s : s[..max];
}

/// <summary>Firestore REST: parse poll documents and build :commit bodies (server time via REQUEST_TIME transforms).</summary>
public static class PollRest
{
    public const string ProjectId = "turf-timer";
    public static string DocumentsRoot(string project = ProjectId) => $"projects/{project}/databases/(default)/documents";
    public static string CommitUrl(string project = ProjectId) => $"https://firestore.googleapis.com/v1/{DocumentsRoot(project)}:commit";
    public static string PollDocUrl(string teamId, string pollId, string project = ProjectId)
        => $"https://firestore.googleapis.com/v1/{DocumentsRoot(project)}/teams/{Uri.EscapeDataString(teamId)}/polls/{Uri.EscapeDataString(pollId)}";
    public static string LogDocUrl(string teamId, string docId, string project = ProjectId)
        => $"https://firestore.googleapis.com/v1/{DocumentsRoot(project)}/teams/{Uri.EscapeDataString(teamId)}/pollLog/{Uri.EscapeDataString(docId)}";

    private static string PollName(string teamId, string pollId, string project) => $"{DocumentsRoot(project)}/teams/{teamId}/polls/{pollId}";
    private static string MessageName(string teamId, string messageId, string project) => $"{DocumentsRoot(project)}/teams/{teamId}/messages/{messageId}";

    // ---- field paths ---------------------------------------------------------------------------------
    private static bool IsSimpleSegment(string s)
    {
        if (s.Length == 0) return false;
        if (!(char.IsAsciiLetter(s[0]) || s[0] == '_')) return false;
        foreach (var ch in s) if (!(char.IsAsciiLetterOrDigit(ch) || ch == '_')) return false;
        return true;
    }

    /// <summary>Quote a segment with backticks when it is not a simple identifier (e.g. uids starting with a digit).</summary>
    public static string Segment(string s) => IsSimpleSegment(s) ? s : "`" + s.Replace("\\", "\\\\").Replace("`", "\\`") + "`";
    public static string FieldPath(params string[] segments) => string.Join(".", segments.Select(Segment));

    // ---- values --------------------------------------------------------------------------------------
    public static object Str(string? v) => new Dictionary<string, object> { ["stringValue"] = v ?? "" };
    public static object Int(int v) => new Dictionary<string, object> { ["integerValue"] = v.ToString(CultureInfo.InvariantCulture) };
    public static object Null() => new Dictionary<string, object?> { ["nullValue"] = null };
    public static object Ts(DateTimeOffset v) => new Dictionary<string, object> { ["timestampValue"] = v.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) };
    public static object TsOrNull(DateTimeOffset? v) => v is { } t ? Ts(t) : Null();
    public static object Map(Dictionary<string, object> fields) => new Dictionary<string, object> { ["mapValue"] = new Dictionary<string, object> { ["fields"] = fields } };
    public static object Arr(IEnumerable<object> values) => new Dictionary<string, object> { ["arrayValue"] = new Dictionary<string, object> { ["values"] = values.ToList() } };

    private static Dictionary<string, object> ServerTime(string fieldPath) => new() { ["fieldPath"] = fieldPath, ["setToServerValue"] = "REQUEST_TIME" };

    private static Dictionary<string, object> Write(string name, Dictionary<string, object> fields, IEnumerable<string>? mask, IEnumerable<string>? serverTimes, bool? exists)
    {
        var w = new Dictionary<string, object> { ["update"] = new Dictionary<string, object> { ["name"] = name, ["fields"] = fields } };
        if (mask is not null) w["updateMask"] = new Dictionary<string, object> { ["fieldPaths"] = mask.ToList() };
        var st = serverTimes?.Select(ServerTime).Cast<object>().ToList();
        if (st is { Count: > 0 }) w["updateTransforms"] = st;
        if (exists is bool e) w["currentDocument"] = new Dictionary<string, object> { ["exists"] = e };
        return w;
    }

    private static string Commit(params Dictionary<string, object>[] writes)
        => JsonSerializer.Serialize(new Dictionary<string, object> { ["writes"] = writes.Cast<object>().ToList() });

    // ---- commits -------------------------------------------------------------------------------------
    /// <summary>Create the poll and its Chat pointer message in one atomic commit.</summary>
    public static string CreateCommit(Poll p, string senderName, DateTimeOffset now, string project = ProjectId)
    {
        var f = new Dictionary<string, object>
        {
            ["schemaVersion"] = Int(1),
            ["kind"] = Str(p.Kind),
            ["question"] = Str(p.Question.Trim()),
            ["note"] = Str((p.Note ?? "").Trim()),
            ["options"] = Arr(p.Options.Select(Str)),
            ["status"] = Str("open"),
            ["createdByUid"] = Str(p.CreatedByUid),
            ["createdByName"] = Str(PollLogic.Trunc(p.CreatedByName ?? "", PollLogic.NameMax)),
            ["closedAt"] = Null(),
            ["messageId"] = Str(PollLogic.PointerMessageId(p.Id)),
            ["reminderCount"] = Int(0),
            ["lastReminderAt"] = Null(),
        };
        if (p.ClosesAt is { } c) f["closesAt"] = Ts(c);
        if (p.ContextAt is { } ctx) f["contextAt"] = Ts(ctx);
        if (p.IsTeamSheet)
        {
            f["roster"] = Arr(p.Roster.Select(r => Map(new Dictionary<string, object>
            {
                ["key"] = Str(r.Key), ["slotId"] = Int(r.SlotId), ["name"] = Str(r.Name), ["playerId"] = Str(r.PlayerId)
            })));
            f["rosterKeys"] = Arr(p.Roster.Select(r => Str(r.Key)));
            f["answers"] = Map(new Dictionary<string, object>());
        }
        else
        {
            f["votes"] = Map(new Dictionary<string, object>());
        }
        var pollWrite = Write(PollName(p.TeamId, p.Id, project), f, null, ["createdAt", "updatedAt"], exists: false);

        var msg = new Dictionary<string, object>
        {
            ["text"] = Str(PollLogic.Trunc("📊 Poll: " + p.Question.Trim(), 300)),
            ["userId"] = Str(p.CreatedByUid),
            ["senderName"] = Str(PollLogic.Trunc(senderName ?? "", PollLogic.NameMax)),
            ["timestamp"] = Ts(now),
            ["kind"] = Str(PollKinds.MessageKind),
            ["pollId"] = Str(p.Id),
            ["pollKind"] = Str(p.Kind),
        };
        var msgWrite = Write(MessageName(p.TeamId, PollLogic.PointerMessageId(p.Id), project), msg, null, null, exists: false);
        return Commit(pollWrite, msgWrite);
    }

    /// <summary>Team sheet: one player per write; byUid/at are checked by the rules (latest answer wins).</summary>
    public static string AnswerCommit(string teamId, string pollId, string key, string answer, string uid, string byName, string project = ProjectId)
    {
        var entry = new Dictionary<string, object> { ["answer"] = Str(answer), ["byUid"] = Str(uid), ["byName"] = Str(PollLogic.Trunc(byName ?? "", PollLogic.NameMax)) };
        var f = new Dictionary<string, object>
        {
            ["answers"] = Map(new Dictionary<string, object> { [key] = Map(entry) }),
            ["lastAnswerKey"] = Str(key),
        };
        var path = FieldPath("answers", key);
        return Commit(Write(PollName(teamId, pollId, project), f, [path, "lastAnswerKey"], [path + ".at"], exists: true));
    }

    /// <summary>General poll: set (or change) the caller's own vote.</summary>
    public static string VoteCommit(string teamId, string pollId, string uid, string answer, string name, string project = ProjectId)
    {
        var f = new Dictionary<string, object>
        {
            ["votes"] = Map(new Dictionary<string, object>
            {
                [uid] = Map(new Dictionary<string, object> { ["answer"] = Str(answer), ["name"] = Str(PollLogic.Trunc(name ?? "", PollLogic.NameMax)) })
            })
        };
        var path = FieldPath("votes", uid);
        return Commit(Write(PollName(teamId, pollId, project), f, [path], [path + ".at"], exists: true));
    }

    /// <summary>General poll: withdraw the caller's own vote (field in the mask, absent from fields = delete).</summary>
    public static string WithdrawVoteCommit(string teamId, string pollId, string uid, string project = ProjectId)
        => Commit(Write(PollName(teamId, pollId, project), new Dictionary<string, object>(), [FieldPath("votes", uid)], null, exists: true));

    public static string CloseCommit(string teamId, string pollId, string reason, string project = ProjectId)
    {
        var f = new Dictionary<string, object> { ["status"] = Str("closed"), ["closedReason"] = Str(reason == "deadline" ? "deadline" : "manual") };
        return Commit(Write(PollName(teamId, pollId, project), f, ["status", "closedReason"], ["closedAt", "updatedAt"], exists: true));
    }

    /// <summary>Reopen; with a new deadline (must be in the future) or none.</summary>
    public static string ReopenCommit(string teamId, string pollId, DateTimeOffset? closesAt, string project = ProjectId)
    {
        var f = new Dictionary<string, object>
        {
            ["status"] = Str("open"), ["closedAt"] = Null(), ["closedReason"] = Null(), ["closesAt"] = TsOrNull(closesAt)
        };
        return Commit(Write(PollName(teamId, pollId, project), f, ["status", "closedAt", "closedReason", "closesAt"], ["updatedAt"], exists: true));
    }

    public static string DeadlineCommit(string teamId, string pollId, DateTimeOffset? closesAt, string project = ProjectId)
    {
        var f = new Dictionary<string, object> { ["closesAt"] = TsOrNull(closesAt) };
        return Commit(Write(PollName(teamId, pollId, project), f, ["closesAt"], ["updatedAt"], exists: true));
    }

    /// <summary>Reminder: bump the poll's count/time and add the reminder chat message (pushes to everyone).</summary>
    public static string ReminderCommit(Poll p, string uid, string senderName, DateTimeOffset now, string project = ProjectId)
    {
        var n = p.ReminderCount + 1;
        var pf = new Dictionary<string, object> { ["reminderCount"] = Int(n) };
        var pollWrite = Write(PollName(p.TeamId, p.Id, project), pf, ["reminderCount"], ["lastReminderAt"], exists: true);
        var msg = new Dictionary<string, object>
        {
            ["text"] = Str(PollLogic.Trunc("📊 Reminder: please answer the poll: " + p.Question, 300)),
            ["userId"] = Str(uid),
            ["senderName"] = Str(PollLogic.Trunc(senderName ?? "", PollLogic.NameMax)),
            ["timestamp"] = Ts(now),
            ["kind"] = Str(PollKinds.ReminderKind),
            ["pollId"] = Str(p.Id),
        };
        var msgWrite = Write(MessageName(p.TeamId, PollLogic.ReminderMessageId(p.Id, n), project), msg, null, null, exists: false);
        return Commit(pollWrite, msgWrite);
    }

    // ---- parsing -------------------------------------------------------------------------------------
    public static Poll? ParseJson(string json, string teamId)
    {
        using var doc = JsonDocument.Parse(json);
        return ParseDocument(doc.RootElement, teamId);
    }

    public static Poll? ParseDocument(JsonElement root, string teamId)
    {
        if (!root.TryGetProperty("fields", out var f) || f.ValueKind != JsonValueKind.Object) return null;
        var name = root.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
        var id = name.Contains('/') ? name[(name.LastIndexOf('/') + 1)..] : name;
        var p = new Poll
        {
            Id = id,
            TeamId = teamId,
            Kind = S(f, "kind") == PollKinds.TeamSheet ? PollKinds.TeamSheet : PollKinds.General,
            Question = S(f, "question"),
            Note = S(f, "note"),
            Status = S(f, "status") is { Length: > 0 } st ? st : "open",
            CreatedByUid = S(f, "createdByUid"),
            CreatedByName = S(f, "createdByName"),
            CreatedAt = T(f, "createdAt"),
            UpdatedAt = T(f, "updatedAt"),
            ContextAt = T(f, "contextAt"),
            ClosesAt = T(f, "closesAt"),
            ClosedAt = T(f, "closedAt"),
            ClosedReason = S(f, "closedReason"),
            ReminderCount = I(f, "reminderCount"),
            LastReminderAt = T(f, "lastReminderAt"),
        };
        if (f.TryGetProperty("options", out var opts))
            foreach (var v in ArrayValues(opts))
                if (v.TryGetProperty("stringValue", out var sv) && sv.GetString() is { } o) p.Options.Add(o);
        if (p.Options.Count == 0) p.Options = p.IsTeamSheet ? [.. PollLogic.SheetOptions] : ["yes", "no"];
        if (f.TryGetProperty("roster", out var roster))
            foreach (var v in ArrayValues(roster))
                if (MapFields(v) is { } rf)
                    p.Roster.Add(new PollRosterEntry { Key = S(rf, "key"), SlotId = I(rf, "slotId"), Name = S(rf, "name"), PlayerId = S(rf, "playerId") });
        if (f.TryGetProperty("answers", out var answers) && MapFields(answers) is { } af)
            foreach (var kv in af.EnumerateObject())
                if (MapFields(kv.Value) is { } e)
                    p.Answers[kv.Name] = new PollAnswer { Key = kv.Name, Answer = S(e, "answer"), ByUid = S(e, "byUid"), ByName = S(e, "byName"), At = T(e, "at") };
        if (f.TryGetProperty("votes", out var votes) && MapFields(votes) is { } vf)
            foreach (var kv in vf.EnumerateObject())
                if (MapFields(kv.Value) is { } e)
                    p.Votes[kv.Name] = new PollVote { Uid = kv.Name, Answer = S(e, "answer"), Name = S(e, "name"), At = T(e, "at") };
        return p;
    }

    internal static IEnumerable<JsonElement> ArrayValues(JsonElement v)
    {
        if (v.TryGetProperty("arrayValue", out var a) && a.TryGetProperty("values", out var vals) && vals.ValueKind == JsonValueKind.Array)
            foreach (var x in vals.EnumerateArray()) yield return x;
    }

    internal static JsonElement? MapFields(JsonElement v)
    {
        if (v.ValueKind == JsonValueKind.Object && v.TryGetProperty("mapValue", out var m))
        {
            if (m.TryGetProperty("fields", out var mf) && mf.ValueKind == JsonValueKind.Object) return mf;
            using var empty = JsonDocument.Parse("{}");
            return empty.RootElement.Clone();
        }
        return null;
    }

    internal static string S(JsonElement f, string name)
        => f.TryGetProperty(name, out var v) && v.TryGetProperty("stringValue", out var s) ? s.GetString() ?? "" : "";

    internal static int I(JsonElement f, string name)
    {
        if (!f.TryGetProperty(name, out var v)) return 0;
        if (v.TryGetProperty("integerValue", out var iv))
        {
            if (iv.ValueKind == JsonValueKind.String && int.TryParse(iv.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var p)) return p;
            if (iv.ValueKind == JsonValueKind.Number && iv.TryGetInt32(out var n)) return n;
        }
        if (v.TryGetProperty("doubleValue", out var dv) && dv.TryGetDouble(out var d)) return (int)d;
        return 0;
    }

    internal static DateTimeOffset? T(JsonElement f, string name)
    {
        if (!f.TryGetProperty(name, out var v) || !v.TryGetProperty("timestampValue", out var tv)) return null;
        return DateTimeOffset.TryParse(tv.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto) ? dto.ToUniversalTime() : null;
    }
}

/// <summary>Device-local poll state (Preferences in the app, a dictionary in tests): remembered players, hidden cards, known polls.</summary>
public sealed class PollDeviceState
{
    public const int MaxRememberedPlayers = 6;
    public const int MaxHidden = 100;
    public const int MaxKnown = 10;
    private readonly IBroadcastStore _store;
    public PollDeviceState(IBroadcastStore store) => _store = store;

    private List<string> GetList(string key)
    {
        var raw = _store.Get(key);
        if (string.IsNullOrWhiteSpace(raw)) return new List<string>();
        try { return JsonSerializer.Deserialize<List<string>>(raw) ?? new List<string>(); }
        catch (JsonException) { return new List<string>(); }
    }

    private void SetList(string key, List<string> list) => _store.Set(key, JsonSerializer.Serialize(list));

    /// <summary>Players this device answers for (newest first), by roster key (s{SlotId}).</summary>
    public IReadOnlyList<string> RememberedPlayers(string teamId) => string.IsNullOrEmpty(teamId) ? [] : GetList("poll_players_" + teamId);

    public void RememberPlayer(string teamId, string key)
    {
        if (string.IsNullOrEmpty(teamId) || string.IsNullOrEmpty(key) || !key.StartsWith("s", StringComparison.Ordinal)) return; // guests are per poll
        var list = GetList("poll_players_" + teamId);
        list.Remove(key);
        list.Insert(0, key);
        if (list.Count > MaxRememberedPlayers) list.RemoveRange(MaxRememberedPlayers, list.Count - MaxRememberedPlayers);
        SetList("poll_players_" + teamId, list);
    }

    public void ForgetPlayer(string teamId, string key)
    {
        var list = GetList("poll_players_" + teamId);
        if (list.Remove(key)) SetList("poll_players_" + teamId, list);
    }

    public bool IsHidden(string teamId, string pollId) => GetList("poll_hidden_" + teamId).Contains(pollId, StringComparer.Ordinal);

    /// <summary>Poll ids this device hid for the team (oldest first). Reads only the local store.</summary>
    public IReadOnlyList<string> HiddenPolls(string teamId) => string.IsNullOrEmpty(teamId) ? [] : GetList("poll_hidden_" + teamId);

    /// <summary>Hidden polls that are still in Chat: hidden ids among <paramref name="chatPollIds"/> (the loaded poll pointers), newest first.</summary>
    public List<string> HiddenPollsInChat(string teamId, IEnumerable<string> chatPollIds)
    {
        var hidden = HiddenPolls(teamId);
        var result = new List<string>();
        foreach (var id in chatPollIds)
            if (!string.IsNullOrEmpty(id) && hidden.Contains(id, StringComparer.Ordinal) && !result.Contains(id, StringComparer.Ordinal))
                result.Add(id);
        return result;
    }

    public void Unhide(string teamId, string pollId) => UnhideAll(teamId, [pollId]);

    /// <summary>Show hidden poll cards again on this device.</summary>
    public void UnhideAll(string teamId, IEnumerable<string> pollIds)
    {
        if (string.IsNullOrEmpty(teamId)) return;
        var ids = pollIds.ToHashSet(StringComparer.Ordinal);
        var list = GetList("poll_hidden_" + teamId);
        if (list.RemoveAll(ids.Contains) > 0) SetList("poll_hidden_" + teamId, list);
    }

    public void Hide(string teamId, string pollId)
    {
        if (string.IsNullOrEmpty(teamId) || string.IsNullOrEmpty(pollId)) return;
        var list = GetList("poll_hidden_" + teamId);
        if (list.Contains(pollId, StringComparer.Ordinal)) return;
        list.Add(pollId);
        if (list.Count > MaxHidden) list.RemoveRange(0, list.Count - MaxHidden);
        SetList("poll_hidden_" + teamId, list);
    }

    /// <summary>Polls seen in this team's chat (newest first) so a card stays after its pointer scrolls out of the loaded messages.</summary>
    public IReadOnlyList<string> KnownPolls(string teamId) => string.IsNullOrEmpty(teamId) ? [] : GetList("poll_known_" + teamId);

    public void Track(string teamId, string pollId)
    {
        if (string.IsNullOrEmpty(teamId) || string.IsNullOrEmpty(pollId)) return;
        var list = GetList("poll_known_" + teamId);
        if (list.Count > 0 && list[0] == pollId) return;
        list.Remove(pollId);
        list.Insert(0, pollId);
        if (list.Count > MaxKnown) list.RemoveRange(MaxKnown, list.Count - MaxKnown);
        SetList("poll_known_" + teamId, list);
    }

    public void Forget(string teamId, string pollId)
    {
        var list = GetList("poll_known_" + teamId);
        if (list.Remove(pollId)) SetList("poll_known_" + teamId, list);
    }

    /// <summary>
    /// Which polls Chat listens to: poll pointer ids from the loaded messages (newest first) merged with the known list,
    /// skipping hidden ones, at most <paramref name="max"/>.
    /// </summary>
    public List<string> PollsToWatch(string teamId, IEnumerable<(string PollId, DateTimeOffset? At)> pointers, int max = 3)
    {
        var ids = pointers.Where(p => !string.IsNullOrEmpty(p.PollId))
            .OrderByDescending(p => p.At ?? DateTimeOffset.MinValue)
            .Select(p => p.PollId).ToList();
        foreach (var id in ids.AsEnumerable().Reverse()) Track(teamId, id);
        var merged = new List<string>();
        foreach (var id in ids.Concat(KnownPolls(teamId)))
        {
            if (merged.Contains(id, StringComparer.Ordinal) || IsHidden(teamId, id)) continue;
            merged.Add(id);
            if (merged.Count >= max) break;
        }
        return merged;
    }
}
