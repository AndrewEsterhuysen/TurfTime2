using System.Text.Json;
using TurfTime2.Helpers;

int fails = 0;
void Check(bool c, string m)
{
    Console.WriteLine((c ? "PASS " : "FAIL ") + m);
    if (!c) fails++;
}

var now = new DateTimeOffset(2027, 3, 6, 0, 0, 0, TimeSpan.Zero);
var tz = TimeZoneInfo.CreateCustomTimeZone("AEST", TimeSpan.FromHours(10), "AEST", "AEST");

// --- REST parse ---
var json = """
{"name":"projects/p/databases/(default)/documents/teams/t1/polls/P1","fields":{
 "schemaVersion":{"integerValue":"1"},"kind":{"stringValue":"teamSheet"},"question":{"stringValue":"Training Tuesday?"},
 "note":{"stringValue":"Bring boots"},"status":{"stringValue":"open"},"createdByUid":{"stringValue":"coach"},"createdByName":{"stringValue":"Coach"},
 "createdAt":{"timestampValue":"2027-03-05T00:00:00Z"},"closesAt":{"timestampValue":"2027-03-07T08:00:00Z"},"closedAt":{"nullValue":null},
 "options":{"arrayValue":{"values":[{"stringValue":"yes"},{"stringValue":"no"},{"stringValue":"maybe"}]}},
 "reminderCount":{"integerValue":"1"},"lastReminderAt":{"timestampValue":"2027-03-05T23:30:00Z"},
 "roster":{"arrayValue":{"values":[
   {"mapValue":{"fields":{"key":{"stringValue":"s1"},"slotId":{"integerValue":"1"},"name":{"stringValue":"Lily"},"playerId":{"stringValue":"p1"}}}},
   {"mapValue":{"fields":{"key":{"stringValue":"s2"},"slotId":{"integerValue":"2"},"name":{"stringValue":"Noah"},"playerId":{"stringValue":""}}}},
   {"mapValue":{"fields":{"key":{"stringValue":"g1"},"slotId":{"integerValue":"0"},"name":{"stringValue":"Sam (friend)"},"playerId":{"stringValue":""}}}}]}},
 "rosterKeys":{"arrayValue":{"values":[{"stringValue":"s1"},{"stringValue":"s2"},{"stringValue":"g1"}]}},
 "answers":{"mapValue":{"fields":{
   "s1":{"mapValue":{"fields":{"answer":{"stringValue":"yes"},"byUid":{"stringValue":"dad"},"byName":{"stringValue":"Dad"},"at":{"timestampValue":"2027-03-05T01:00:00Z"}}}},
   "g1":{"mapValue":{"fields":{"answer":{"stringValue":"maybe"},"byUid":{"stringValue":"mum"},"byName":{"stringValue":"Mum"},"at":{"timestampValue":"2027-03-05T02:00:00Z"}}}}}}},
 "lastAnswerKey":{"stringValue":"g1"}}}
""";
var p = PollRest.ParseJson(json, "t1")!;
Check(p.Id == "P1" && p.TeamId == "t1" && p.IsTeamSheet && p.Question == "Training Tuesday?" && p.Note == "Bring boots", "parse: id, kind, question, note");
Check(p.Roster.Count == 3 && p.Roster[2].IsGuest && p.Roster[0].PlayerId == "p1" && p.Roster[1].SlotId == 2, "parse: roster with a guest");
Check(p.Answers.Count == 2 && p.Answers["s1"].ByName == "Dad" && p.Answers["g1"].Answer == "maybe", "parse: answers with who answered");
Check(p.ClosesAt == new DateTimeOffset(2027, 3, 7, 8, 0, 0, TimeSpan.Zero) && p.ClosedAt is null && p.ReminderCount == 1, "parse: deadline, null closedAt, reminder count");
Check(p.Options.SequenceEqual(new[] { "yes", "no", "maybe" }) && p.HasMaybe, "parse: options");
Check(p.AcceptsAnswers(now) && !p.AcceptsAnswers(new DateTimeOffset(2027, 3, 7, 9, 0, 0, TimeSpan.Zero)), "open until the deadline");

// --- tally / groups ---
var t = PollLogic.Tally(p);
Check(t.Yes == 1 && t.Maybe == 1 && t.No == 0 && t.None == 1, "tally: team sheet counts and not answered");
Check(PollLogic.Summary(p, t) == "Yes 1 · No 0 · Maybe 1 · 1 not answered", "summary line");
var groups = PollLogic.Groups(p, tz);
Check(groups.Count == 4 && groups[0].Lines.Single().Name == "Lily" && groups[0].Lines[0].Detail.StartsWith("Dad · Fri 5 Mar"), "groups: yes shows the player and who answered");
Check(groups[3].Answer == "none" && groups[3].Lines.Single().Name == "Noah", "groups: no answer lists Noah");

var gen = new Poll { Id = "G", TeamId = "t1", Kind = PollKinds.General, Options = ["yes", "no"], CreatedByUid = "mum" };
gen.Votes["u1"] = new PollVote { Uid = "u1", Answer = "yes", Name = "A", At = now };
gen.Votes["u2"] = new PollVote { Uid = "u2", Answer = "no", Name = "B", At = now };
var gt = PollLogic.Tally(gen, memberCount: 5);
Check(gt.Yes == 1 && gt.No == 1 && gt.None == 3 && PollLogic.Summary(gen, gt) == "Yes 1 · No 1 · 3 not voted", "tally: general with member count");
Check(PollLogic.Tally(gen).None is null && PollLogic.Groups(gen).Count == 2, "general: unknown members, yes/no groups only");

// --- card rules ---
Check(PollLogic.HasAnswered(p, "dad") && !PollLogic.HasAnswered(p, "gran") && PollLogic.CanHide(p, "mum"), "answered by uid (team sheet)");
Check(PollLogic.HasAnswered(gen, "u1") && PollLogic.CanHide(gen, "u3"), "hide allowed before answering (reversible, general)");
Check(PollLogic.CanManage(gen, "mum", false) && PollLogic.CanManage(gen, "x", true) && !PollLogic.CanManage(gen, "x", false), "creator or admin manages");
Check(!PollLogic.CanRemind(p, now) && PollLogic.CanRemind(p, now.AddMinutes(31)), "reminders at most once an hour");
var closed = new Poll { Status = "closed", ClosedAt = now.AddDays(-6.9) };
Check(PollLogic.IsCardVisible(closed, now) && !PollLogic.IsCardVisible(closed, now.AddHours(3)), "closed card stays 7 days");
Check(PollLogic.IsCardVisible(new Poll(), now), "open card visible");
Check(PollLogic.NeedsFallbackClose(p, new DateTimeOffset(2027, 3, 7, 8, 0, 1, TimeSpan.Zero)) && !PollLogic.NeedsFallbackClose(p, now), "fallback close after a missed deadline");
Check(PollLogic.StatusText(p, now, tz) == "Closes Sun 7 Mar, 6:00 pm", "status text: " + PollLogic.StatusText(p, now, tz));
Check(PollLogic.StatusText(new Poll(), now) == "No deadline", "status: no deadline");
Check(PollLogic.SeasonOf(new DateTimeOffset(2026, 12, 31, 14, 0, 0, TimeSpan.Zero), tz) == "2027", "season = Sydney calendar year");

// --- validation / roster ---
Check(PollLogic.ValidateCreate("general", " ", "", null, now, 0) is not null, "validate: empty question");
Check(PollLogic.ValidateCreate("general", new string('x', 141), "", null, now, 0) is not null, "validate: long question");
Check(PollLogic.ValidateCreate("general", "Q", "", now.AddMinutes(-5), now, 0) is not null, "validate: past deadline");
Check(PollLogic.ValidateCreate("teamSheet", "Q", "", null, now, 0) is not null, "validate: team sheet needs players");
Check(PollLogic.ValidateCreate("teamSheet", "Q", "n", now.AddDays(1), now, 12) is null, "validate: ok");
var roster = PollLogic.BuildRoster(new[] { (3, "zed", "", false), (1, "Amy", "p", false), (2, "Bor", "", true), (4, " ", "", false) }, new[] { "Guest A", "", "Guest B", "c", "d", "e" });
Check(roster.Select(r => r.Key).SequenceEqual(new[] { "s1", "s3", "g1", "g2", "g3", "g4" }), "roster: sorted, no borrowed/blank, max 4 guests: " + string.Join(",", roster.Select(r => r.Key)));
Check(PollLogic.PollIdFromMessageId("poll_abc") == "abc" && PollLogic.PollIdFromMessageId("pollrem_abc_1") is null && PollLogic.ReminderMessageId("abc", 2) == "pollrem_abc_2", "message ids");
Check(PollLogic.NewPollId(new Random(1)).Length == 20, "poll id length");
Check(PollLogic.PollIdFromAnyMessageId("pollrem_abc_12") == "abc" && PollLogic.PollIdFromAnyMessageId("poll_xyz") == "xyz" && PollLogic.PollIdFromAnyMessageId("pollrem_") is null && PollLogic.PollIdFromAnyMessageId("m1") is null, "poll id from pointer or reminder id");

// --- commit bodies ---
JsonElement Writes(string body) => JsonDocument.Parse(body).RootElement.GetProperty("writes");
var np = new Poll { Id = "N1", TeamId = "t1", Kind = PollKinds.TeamSheet, Question = " Who? ", Options = [.. PollLogic.SheetOptions], CreatedByUid = "coach", CreatedByName = "Coach", Roster = roster, ClosesAt = now.AddDays(1) };
var cw = Writes(PollRest.CreateCommit(np, "Coach", now));
var pw = cw[0];
Check(cw.GetArrayLength() == 2, "create: poll + pointer in one commit");
Check(pw.GetProperty("update").GetProperty("name").GetString() == "projects/turf-timer/databases/(default)/documents/teams/t1/polls/N1", "create: poll path");
Check(pw.GetProperty("currentDocument").GetProperty("exists").GetBoolean() == false && !pw.TryGetProperty("updateMask", out _), "create: must not exist, full set");
var tr = pw.GetProperty("updateTransforms").EnumerateArray().Select(x => x.GetProperty("fieldPath").GetString() + "=" + x.GetProperty("setToServerValue").GetString()).ToList();
Check(tr.SequenceEqual(new[] { "createdAt=REQUEST_TIME", "updatedAt=REQUEST_TIME" }), "create: server time transforms");
var pf = pw.GetProperty("update").GetProperty("fields");
Check(pf.GetProperty("question").GetProperty("stringValue").GetString() == "Who?" && pf.GetProperty("messageId").GetProperty("stringValue").GetString() == "poll_N1", "create: trimmed question, message id");
Check(pf.GetProperty("rosterKeys").GetProperty("arrayValue").GetProperty("values").GetArrayLength() == roster.Count && pf.TryGetProperty("answers", out _) && !pf.TryGetProperty("votes", out _), "create: roster keys, empty answers");
Check(pf.GetProperty("closedAt").TryGetProperty("nullValue", out _) && !pf.TryGetProperty("createdAt", out _), "create: closedAt null, createdAt by transform only");
var mw = cw[1].GetProperty("update");
Check(mw.GetProperty("name").GetString()!.EndsWith("/teams/t1/messages/poll_N1") && mw.GetProperty("fields").GetProperty("kind").GetProperty("stringValue").GetString() == "poll"
    && mw.GetProperty("fields").GetProperty("pollKind").GetProperty("stringValue").GetString() == "teamSheet", "create: pointer message");
var rt = PollRest.ParseDocument(JsonDocument.Parse(JsonSerializer.Serialize(new { name = "x/N1", fields = pf })).RootElement, "t1")!;
Check(rt.Roster.Count == roster.Count && rt.ClosesAt == now.AddDays(1) && rt.IsTeamSheet, "create fields parse back");

var aw = Writes(PollRest.AnswerCommit("t1", "P1", "s2", "no", "gran", "Gran"))[0];
var mask = aw.GetProperty("updateMask").GetProperty("fieldPaths").EnumerateArray().Select(x => x.GetString()).ToList();
Check(mask.SequenceEqual(new[] { "answers.s2", "lastAnswerKey" }), "answer: one player + pointer in the mask");
Check(aw.GetProperty("updateTransforms")[0].GetProperty("fieldPath").GetString() == "answers.s2.at", "answer: server time on the entry");
var entry = aw.GetProperty("update").GetProperty("fields").GetProperty("answers").GetProperty("mapValue").GetProperty("fields").GetProperty("s2").GetProperty("mapValue").GetProperty("fields");
Check(entry.GetProperty("byUid").GetProperty("stringValue").GetString() == "gran" && !entry.TryGetProperty("at", out _), "answer: byUid set, at by transform");

var vw = Writes(PollRest.VoteCommit("t1", "G", "9abc-def", "yes", "Ann"))[0];
Check(vw.GetProperty("updateMask").GetProperty("fieldPaths")[0].GetString() == "votes.`9abc-def`", "vote: uid quoted in the field path");
Check(vw.GetProperty("updateTransforms")[0].GetProperty("fieldPath").GetString() == "votes.`9abc-def`.at", "vote: server time");
Check(PollRest.FieldPath("votes", "Abc123") == "votes.Abc123", "simple uid not quoted");
var ww = Writes(PollRest.WithdrawVoteCommit("t1", "G", "Abc"))[0];
Check(ww.GetProperty("update").GetProperty("fields").EnumerateObject().Count() == 0 && ww.GetProperty("updateMask").GetProperty("fieldPaths")[0].GetString() == "votes.Abc", "withdraw: delete via mask");
var clw = Writes(PollRest.CloseCommit("t1", "P1", "manual"))[0];
Check(clw.GetProperty("update").GetProperty("fields").GetProperty("closedReason").GetProperty("stringValue").GetString() == "manual"
    && clw.GetProperty("updateTransforms").EnumerateArray().Select(x => x.GetProperty("fieldPath").GetString()).SequenceEqual(new[] { "closedAt", "updatedAt" }), "close: reason + server times");
Check(Writes(PollRest.CloseCommit("t1", "P1", "bogus"))[0].GetProperty("update").GetProperty("fields").GetProperty("closedReason").GetProperty("stringValue").GetString() == "manual", "close: unknown reason -> manual");
var ro = Writes(PollRest.ReopenCommit("t1", "P1", null))[0];
Check(ro.GetProperty("update").GetProperty("fields").GetProperty("closesAt").TryGetProperty("nullValue", out _) && ro.GetProperty("updateMask").GetProperty("fieldPaths").GetArrayLength() == 4, "reopen: clears deadline");
var rem = Writes(PollRest.ReminderCommit(p, "coach", "Coach", now));
Check(rem.GetArrayLength() == 2 && rem[0].GetProperty("update").GetProperty("fields").GetProperty("reminderCount").GetProperty("integerValue").GetString() == "2"
    && rem[1].GetProperty("update").GetProperty("name").GetString()!.EndsWith("/messages/pollrem_P1_2")
    && rem[1].GetProperty("update").GetProperty("fields").GetProperty("kind").GetProperty("stringValue").GetString() == "poll_reminder", "reminder: count+1 and pollrem message");

// --- device state ---
var store = new MemStore();
var ds = new PollDeviceState(store);
foreach (var k in new[] { "s1", "s2", "s3", "s4", "s5", "s6", "s7", "s2", "g1" }) ds.RememberPlayer("t1", k);
Check(ds.RememberedPlayers("t1").SequenceEqual(new[] { "s2", "s7", "s6", "s5", "s4", "s3" }), "remembered players: newest first, max 6, no guests");
Check(ds.RememberedPlayers("t2").Count == 0, "remembered players are per team");
ds.Hide("t1", "P1");
Check(ds.IsHidden("t1", "P1") && !ds.IsHidden("t2", "P1"), "hidden per team");
var watch = ds.PollsToWatch("t1", new[] { ("A", (DateTimeOffset?)now.AddHours(-3)), ("P1", (DateTimeOffset?)now.AddHours(-1)), ("B", (DateTimeOffset?)now.AddHours(-2)) });
Check(watch.SequenceEqual(new[] { "B", "A" }), "watch: newest first, skips hidden: " + string.Join(",", watch));
Check(ds.PollsToWatch("t1", Array.Empty<(string, DateTimeOffset?)>()).SequenceEqual(new[] { "B", "A" }), "watch: known polls remembered after pointers scroll out");
ds.Forget("t1", "B");
Check(ds.PollsToWatch("t1", Array.Empty<(string, DateTimeOffset?)>()).SequenceEqual(new[] { "A" }), "forget drops a poll");

// --- hidden polls bar: list + unhide (build 101) ---
ds.Hide("t1", "A");
ds.Hide("t2", "B");
Check(ds.HiddenPolls("t1").SequenceEqual(new[] { "P1", "A" }) && ds.HiddenPolls("t2").SequenceEqual(new[] { "B" }), "hidden list per team");
Check(ds.HiddenPollsInChat("t1", new[] { "B", "A", "P1", "A", "" }).SequenceEqual(new[] { "A", "P1" }), "hidden in chat: hidden ids among loaded pointers, newest first, distinct");
Check(ds.HiddenPollsInChat("t1", new[] { "Z" }).Count == 0, "hidden poll no longer in chat is not listed");
ds.Unhide("t1", "A");
Check(!ds.IsHidden("t1", "A") && ds.IsHidden("t1", "P1"), "unhide one poll only");
ds.Unhide("t1", "not-hidden");
Check(ds.IsHidden("t1", "P1"), "unhide of a visible poll changes nothing");
ds.Hide("t1", "C");
ds.UnhideAll("t1", new[] { "P1", "C", "B" });
Check(ds.HiddenPolls("t1").Count == 0 && ds.IsHidden("t2", "B"), "unhide all clears this team only");
var reopened = new PollDeviceState(store);
Check(!reopened.IsHidden("t1", "P1"), "unhide is persisted");
var legacy = new MemStore();
legacy.Set("poll_hidden_t9", "[\"L1\"]");
var lds = new PollDeviceState(legacy);
Check(lds.HiddenPollsInChat("t9", new[] { "L1" }).SequenceEqual(new[] { "L1" }), "polls hidden by build 100 are listed");
lds.UnhideAll("t9", lds.HiddenPollsInChat("t9", new[] { "L1" }));
Check(!lds.IsHidden("t9", "L1"), "polls hidden by build 100 can be shown again");
Check(ds.PollsToWatch("t1", new[] { ("P1", (DateTimeOffset?)now) }).Contains("P1"), "unhidden poll is watched again");

// --- season log + report ---
var log = """
{"name":"x/pollLog/2027","fields":{"season":{"stringValue":"2027"},"parts":{"integerValue":"2"},"entries":{"mapValue":{"fields":{
 "a":{"mapValue":{"fields":{"pollId":{"stringValue":"a"},"kind":{"stringValue":"teamSheet"},"question":{"stringValue":"Training <Tue>?"},
   "closedAt":{"timestampValue":"2027-03-01T00:00:00Z"},"closedReason":{"stringValue":"deadline"},
   "options":{"arrayValue":{"values":[{"stringValue":"yes"},{"stringValue":"no"},{"stringValue":"maybe"}]}},
   "players":{"arrayValue":{"values":[{"mapValue":{"fields":{"key":{"stringValue":"s1"},"name":{"stringValue":"Lily"},"answer":{"stringValue":"yes"},"byName":{"stringValue":"Dad"},"at":{"timestampValue":"2027-02-28T00:00:00Z"}}}},
                                     {"mapValue":{"fields":{"key":{"stringValue":"s2"},"name":{"stringValue":"Noah"},"answer":{"stringValue":"none"},"byName":{"stringValue":""},"at":{"nullValue":null}}}}]}},
   "counts":{"mapValue":{"fields":{"yes":{"integerValue":"1"},"no":{"integerValue":"0"},"maybe":{"integerValue":"0"},"none":{"integerValue":"1"},"players":{"integerValue":"2"}}}}}}},
 "b":{"mapValue":{"fields":{"pollId":{"stringValue":"b"},"kind":{"stringValue":"general"},"question":{"stringValue":"Lunch?"},
   "closedAt":{"timestampValue":"2027-03-04T00:00:00Z"},"closedReason":{"stringValue":"manual"},
   "options":{"arrayValue":{"values":[{"stringValue":"yes"},{"stringValue":"no"}]}},
   "votes":{"arrayValue":{"values":[{"mapValue":{"fields":{"uid":{"stringValue":"u1"},"name":{"stringValue":"Ann"},"answer":{"stringValue":"no"}}}}]}},
   "counts":{"mapValue":{"fields":{"yes":{"integerValue":"0"},"no":{"integerValue":"1"},"voters":{"integerValue":"1"},"members":{"nullValue":null}}}}}}}}}}}}
""";
var season = PollLogParser.Parse(log);
Check(season.Season == "2027" && season.Parts == 2 && season.Entries.Select(e => e.PollId).SequenceEqual(new[] { "b", "a" }), "log: parsed, newest first");
var ea = season.Entries[1];
Check(ea.IsTeamSheet && ea.Players.Count == 2 && ea.Count("yes") == 1 && ea.NoAnswer == 1 && ea.ReasonText == "Closed at the deadline", "log: team sheet entry");
Check(season.Entries[0].NoAnswer is null && season.Entries[0].Votes[0].Name == "Ann", "log: general entry with unknown member count");
var html = PollReportHtml.ForPoll(ea, "Cape <Crusaders>", tz);
Check(html.Contains("⚽ Turf Timer 🥅") && html.Contains("Poll Summary") && html.Contains("Training &lt;Tue&gt;?") && html.Contains("Cape &lt;Crusaders&gt;") && !html.Contains("<Tue>"), "report: match-report header, escaped text");
Check(html.Contains("<td>Lily</td><td class='ans'>Yes</td><td>Dad</td>") && html.Contains("<td>Noah</td><td class='ans'>No answer</td>"), "report: team sheet rows");
var sh = PollReportHtml.ForSeason("2027", season.Entries, "Team", tz);
Check(sh.Contains("Season 2027 Summary") && sh.Contains("Lunch?") && sh.Split("class='section-title'>Poll Summary").Length == 3, "season report: overview + each poll");
Check(PollReportHtml.FileName(new DateTime(2027, 3, 6, 14, 5, 0), "a/b c") == "TurfTime_PollReport_20270306_1405_abc.html", "report file name");

var live = PollLogParser.FromPoll(p);
Check(live.IsTeamSheet && live.Count("yes") == 1 && live.NoAnswer == 1 && live.Players.Count == 3 && live.ReasonText == "Still open" && live.Players.Single(x => x.Key == "s1").ByName == "Dad", "live poll -> log entry (email from results)");
var liveG = PollLogParser.FromPoll(gen, 5);
Check(liveG.NoAnswer == 3 && liveG.Votes.Count == 2, "live general -> log entry with member count");

Console.WriteLine(fails == 0 ? "ALL PASS" : $"{fails} FAILED");
return fails == 0 ? 0 : 1;

class MemStore : IBroadcastStore
{
    public Dictionary<string, string> D = new();
    public string? Get(string key) => D.TryGetValue(key, out var v) ? v : null;
    public void Set(string key, string value) => D[key] = value;
}
