using System.Text.Json;
using TurfTime2.Helpers;
using TurfTime2.Models;

int fails = 0;
void Check(bool c, string m) { Console.WriteLine((c ? "PASS " : "FAIL ") + m); if (!c) fails++; }

var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

// 1. GameSession JSON round-trip keeps Opponent and Location
var start = new DateTimeOffset(2026, 6, 13, 9, 0, 0, TimeSpan.FromHours(10));
var original = new GameSession
{
    SessionId = "sess-1",
    StartTime = start,
    EndTime = start.AddHours(1.5),
    Location = "Memorial Park",
    Opponent = "North United",
    MatchDurationSeconds = 5400,
    RotationIntervalSeconds = 600,
    TeamName = "Turf Timer FC",
    TeamId = "team-1",
    ScoreUs = 2,
    ScoreThem = 1
};
var json = JsonSerializer.Serialize(original, opts);
var again = JsonSerializer.Deserialize<GameSession>(json, opts);
Check(again is not null && again.Opponent == "North United" && again.Location == "Memorial Park"
      && again.SessionId == "sess-1" && again.TeamName == "Turf Timer FC",
    "GameSession serialize -> deserialize keeps opponent, location, and ids");

// Cloud-style second hop (serialize the deserialized session again)
var json2 = JsonSerializer.Serialize(again, opts);
var round2 = JsonSerializer.Deserialize<GameSession>(json2, opts);
Check(round2 is not null && round2.Opponent == "North United" && round2.Location == "Memorial Park",
    "second serialize hop still keeps opponent");

// 2. Older session JSON without Opponent deserializes as null (backward compatible)
var legacy = JsonSerializer.Deserialize<GameSession>("""{"SessionId":"old","StartTime":"2026-01-01T00:00:00+00:00","Location":"Park","MatchDurationSeconds":3600,"RotationIntervalSeconds":600}""", opts);
Check(legacy is not null && legacy.Opponent is null && legacy.Location == "Park" && legacy.SessionId == "old",
    "legacy session JSON without Opponent deserializes with null opponent");

// 3. camelCase sessionJson (possible REST/cloud) still binds
var camel = JsonSerializer.Deserialize<GameSession>("""{"sessionId":"c1","opponent":"Rovers","location":"Oval"}""", opts);
Check(camel is not null && camel.Opponent == "Rovers" && camel.Location == "Oval" && camel.SessionId == "c1",
    "camelCase opponent/location bind with case-insensitive options");

// 4. SessionListMerger copies opponent
var summary = SessionListMerger.FromSession(original);
Check(summary.Opponent == "North United" && summary.Location == "Memorial Park",
    "FromSession copies opponent and location");

var restDoc = JsonDocument.Parse("""
{"name":"projects/p/databases/(default)/documents/teams/t/sessions/sess-1","fields":{
  "sessionId":{"stringValue":"sess-1"},
  "startTime":{"timestampValue":"2026-06-13T09:00:00Z"},
  "endTime":{"timestampValue":"2026-06-13T10:30:00Z"},
  "location":{"stringValue":"Memorial Park"},
  "opponent":{"stringValue":"North United"},
  "matchDuration":{"integerValue":"5400"}
}}
""").RootElement;
var fromRest = SessionListMerger.FromRestDocument(restDoc);
Check(fromRest is not null && fromRest.Opponent == "North United" && fromRest.Location == "Memorial Park",
    "FromRestDocument reads opponent field");

var restNoOpp = JsonDocument.Parse("""
{"name":"projects/p/databases/(default)/documents/teams/t/sessions/old","fields":{
  "sessionId":{"stringValue":"old"},
  "startTime":{"timestampValue":"2026-01-01T00:00:00Z"},
  "endTime":{"timestampValue":"2026-01-01T01:00:00Z"},
  "location":{"stringValue":"Park"},
  "matchDuration":{"integerValue":"3600"}
}}
""").RootElement;
var fromRestOld = SessionListMerger.FromRestDocument(restNoOpp);
Check(fromRestOld is not null && fromRestOld.Opponent == "" && fromRestOld.Location == "Park",
    "FromRestDocument missing opponent is empty string");

var merged = SessionListMerger.MergeCompleted(
    [new SessionSummary { SessionId = "sess-1", StartTime = start.UtcDateTime, EndTime = start.AddHours(1).UtcDateTime, Location = "Memorial Park" }],
    [new SessionSummary { SessionId = "sess-1", StartTime = start.UtcDateTime, EndTime = start.AddHours(1).UtcDateTime, Opponent = "North United" }]);
Check(merged.Count == 1 && merged[0].Opponent == "North United" && merged[0].Location == "Memorial Park",
    "MergeCompleted fills opponent from the other source when missing");

// 5. Display: vs line hidden when empty, shown when set
Check(MatchOpponentDisplay.FormatVs(null) is null
      && MatchOpponentDisplay.FormatVs("") is null
      && MatchOpponentDisplay.FormatVs("  ") is null
      && MatchOpponentDisplay.FormatVs("North United") == "vs North United"
      && MatchOpponentDisplay.FormatVs("  Rovers ") == "vs Rovers",
    "FormatVs hides blank and trims");

var label = MatchOpponentDisplay.PickerLabel(new DateTime(2026, 6, 13, 9, 0, 0), "North United", 90);
Check(label.Contains("vs North United", StringComparison.Ordinal) && label.Contains("Jun 13, 2026", StringComparison.Ordinal) && label.Contains("(90 min)", StringComparison.Ordinal),
    "picker label includes vs opponent and minutes: " + label);
var labelNo = MatchOpponentDisplay.PickerLabel(new DateTime(2026, 6, 13, 9, 0, 0), "", 90);
Check(!labelNo.Contains("vs ", StringComparison.Ordinal) && labelNo.Contains("(90 min)", StringComparison.Ordinal),
    "picker label omits vs when opponent empty: " + labelNo);

var reportJson = JsonDocument.Parse(json).RootElement;
Check(MatchOpponentDisplay.FromSessionJson(reportJson) == "North United",
    "FromSessionJson reads PascalCase Opponent");
var reportCamel = JsonDocument.Parse("""{"opponent":"Rovers"}""").RootElement;
Check(MatchOpponentDisplay.FromSessionJson(reportCamel) == "Rovers",
    "FromSessionJson reads camelCase opponent");
var reportMissing = JsonDocument.Parse("""{"Location":"Park"}""").RootElement;
Check(MatchOpponentDisplay.FromSessionJson(reportMissing) is null,
    "FromSessionJson returns null when opponent missing");

// 6. Fixture schedule: opponent is content, missing stays empty
var empty = new MatchSchedule();
Check(!MatchScheduleEvaluator.HasAnyContent(empty), "empty schedule has no content");
Check(MatchScheduleEvaluator.HasAnyContent(new MatchSchedule { Opponent = "North United" }),
    "schedule with only opponent has content");
Check(new MatchSchedule().Opponent == "", "new MatchSchedule.Opponent defaults to empty");

if (fails != 0)
{
    Console.WriteLine($"FAILED {fails} check(s)");
    Environment.Exit(1);
}
Console.WriteLine("All opponent tests passed");
