using System.Text.Json;
using TurfTime2;
using TurfTime2.Models;

int fails = 0;
void Check(bool c, string m) { Console.WriteLine((c ? "PASS " : "FAIL ") + m); if (!c) fails++; }

// 1. Merge: cloud first, local fills gaps, de-dupe by SessionId, completed only, newest first
var cloud = new List<SessionSummary>
{
    new() { SessionId = "a", StartTime = new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc), EndTime = new DateTime(2026, 11, 1, 11, 0, 0, DateTimeKind.Utc), Location = "", MatchDuration = 0 },
    new() { SessionId = "b", StartTime = new DateTime(2026, 11, 20, 10, 0, 0, DateTimeKind.Utc), EndTime = new DateTime(2026, 11, 20, 11, 30, 0, DateTimeKind.Utc), Location = "Home", MatchDuration = 90 },
};
var local = new List<SessionSummary>
{
    new() { SessionId = "a", StartTime = new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc), EndTime = new DateTime(2026, 11, 1, 11, 0, 0, DateTimeKind.Utc), Location = "Park", MatchDuration = 60 },
    new() { SessionId = "c", StartTime = new DateTime(2026, 11, 15, 9, 0, 0, DateTimeKind.Utc), EndTime = new DateTime(2026, 11, 15, 10, 0, 0, DateTimeKind.Utc), Location = "Away", MatchDuration = 50 },
    new() { SessionId = "open", StartTime = new DateTime(2026, 11, 21, 10, 0, 0, DateTimeKind.Utc), EndTime = null, Location = "Live", MatchDuration = 0 },
};
var merged = SessionListMerger.MergeCompleted(cloud, local);
Check(merged.Select(s => s.SessionId).SequenceEqual(new[] { "b", "c", "a" }), "merge order newest first, skip in-progress: " + string.Join(",", merged.Select(s => s.SessionId)));
Check(merged.First(s => s.SessionId == "a").Location == "Park", "local fills location gap on cloud row");
Check(merged.First(s => s.SessionId == "a").MatchDuration == 60, "local fills duration gap");
Check(merged.First(s => s.SessionId == "b").Location == "Home", "cloud fields kept when present");

// 2. BelongsToTeam: TeamId wins; older entries match on name
var withId = new GameSession { TeamId = "team-1", TeamName = "Other" };
Check(SessionListMerger.BelongsToTeam(withId, "team-1", "ZZ Test"), "TeamId match");
Check(!SessionListMerger.BelongsToTeam(withId, "team-2", "Other"), "TeamId mismatch ignores name");
var legacy = new GameSession { TeamName = "ZZ Test U10" };
Check(SessionListMerger.BelongsToTeam(legacy, "team-1", "zz test u10"), "legacy name match is case-insensitive");
Check(!SessionListMerger.BelongsToTeam(new GameSession(), "team-1", "ZZ Test"), "no id or name -> not this team");

var el = JsonDocument.Parse("""{"TeamId":"team-1","SessionId":"x"}""").RootElement;
Check(SessionListMerger.BelongsToTeamJson(el, "team-1", "Nope"), "BelongsToTeamJson by id");
var elName = JsonDocument.Parse("""{"teamName":"ZZ Test U10","sessionId":"y"}""").RootElement;
Check(SessionListMerger.BelongsToTeamJson(elName, "team-1", "ZZ Test U10"), "BelongsToTeamJson by camelCase name");

// 3. REST list page + field mask documents
var listBody = """
{
  "documents": [
    {
      "name": "projects/turf-timer/databases/(default)/documents/teams/t1/sessions/sess-1",
      "fields": {
        "sessionId": { "stringValue": "sess-1" },
        "startTime": { "timestampValue": "2026-11-20T09:00:00Z" },
        "endTime": { "timestampValue": "2026-11-20T10:20:00Z" },
        "location": { "stringValue": "Oval" },
        "matchDuration": { "integerValue": "4800" }
      }
    },
    {
      "name": "projects/turf-timer/databases/(default)/documents/teams/t1/sessions/sess-2",
      "fields": {}
    }
  ],
  "nextPageToken": "page-2"
}
""";
var (items, next) = SessionListMerger.ParseRestListPage(listBody);
Check(items.Count == 2 && next == "page-2", "REST list page count and token");
Check(items[0].SessionId == "sess-1" && items[0].Location == "Oval" && items[0].MatchDuration == 80, "REST summary fields, duration in minutes");
Check(items[1].SessionId == "sess-2", "REST doc id used when sessionId field missing");

// 4. REST GET: sessionJson is used as-is (goals survive)
var inner = JsonSerializer.Serialize(new GameSession
{
    SessionId = "sess-1",
    StartTime = DateTimeOffset.Parse("2026-11-20T09:00:00Z"),
    EndTime = DateTimeOffset.Parse("2026-11-20T10:20:00Z"),
    TeamName = "ZZ Test U10",
    ScoreUs = 2,
    ScoreThem = 1,
    MatchDurationSeconds = 4800,
    ScorerAssistEnabled = true,
    Events =
    {
        new GameEvent("g1", DateTimeOffset.Parse("2026-11-20T09:12:00Z"), GameEventType.ScoreUs, "Goal", null,
            new Dictionary<string, object?> { ["scorer"] = "Sam", ["assist"] = "Lee", ["delta"] = 1, ["half"] = "1st", ["elapsedSeconds"] = 754 })
    },
    Summary = new GameSessionSummary(1, 4800, [new PlayerStats("Sam", 2000, 400, 0, 1, 0, 1, true, "p1")])
});
var restGet = JsonSerializer.Serialize(new
{
    name = "projects/turf-timer/databases/(default)/documents/teams/t1/sessions/sess-1",
    fields = new
    {
        sessionId = new { stringValue = "sess-1" },
        sessionJson = new { stringValue = inner }
    }
});
var raw = SessionListMerger.SessionJsonFromRestDocument(restGet);
Check(!string.IsNullOrEmpty(raw) && raw!.Contains("Sam"), "REST sessionJson extracted");
var goals = MatchGoalsReport.Build(JsonDocument.Parse(raw!).RootElement);
Check(goals.Show && goals.Goals.Count == 1 && goals.Goals[0].Scorer == "Sam" && goals.Goals[0].Assist == "Lee",
    "cloud-only report keeps scorer/assist from sessionJson");
var session = JsonSerializer.Deserialize<GameSession>(raw!, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
Check(session?.Summary?.PlayerStats[0].FieldSeconds == 2000, "player minutes in sessionJson");

// 5. REST GET without sessionJson: synthesize enough for a basic report
var bare = """
{
  "name": "projects/turf-timer/databases/(default)/documents/teams/t1/sessions/sess-bare",
  "fields": {
    "startTime": { "timestampValue": "2026-11-01T08:00:00Z" },
    "endTime": { "timestampValue": "2026-11-01T09:10:00Z" },
    "location": { "stringValue": "Park" },
    "matchDuration": { "integerValue": "4200" },
    "scoreUs": { "integerValue": "3" },
    "scoreThem": { "integerValue": "2" },
    "teamName": { "stringValue": "ZZ Test U10" }
  }
}
""";
var synth = SessionListMerger.SessionJsonFromRestDocument(bare);
Check(synth is not null, "synthesize when sessionJson missing");
using var synthDoc = JsonDocument.Parse(synth!);
var rootEl = synthDoc.RootElement;
Check(rootEl.GetProperty("SessionId").GetString() == "sess-bare", "synthesized id from doc name");
Check(rootEl.GetProperty("ScoreUs").GetInt32() == 3 && rootEl.GetProperty("ScoreThem").GetInt32() == 2, "synthesized score");
Check(rootEl.GetProperty("Location").GetString() == "Park" && rootEl.GetProperty("TeamName").GetString() == "ZZ Test U10", "synthesized location/team");
Check(rootEl.GetProperty("MatchDurationSeconds").GetInt32() == 4200, "synthesized duration seconds");
Check(!rootEl.TryGetProperty("Events", out _) && !rootEl.TryGetProperty("Summary", out _), "synthesized JSON has no invented events or minutes");

// 6. Empty / invalid
Check(SessionListMerger.SessionJsonFromRestDocument("") is null, "empty body -> null");
Check(SessionListMerger.ParseRestListPage("{}").Items.Count == 0 && SessionListMerger.ParseRestListPage("{}").NextPageToken is null, "empty list page");

Console.WriteLine(fails == 0 ? "ALL PASS" : $"{fails} FAILED");
return fails;
