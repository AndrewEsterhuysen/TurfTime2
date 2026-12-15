using System.Text.Json;
using TurfTime2;
using TurfTime2.Models;

int fails = 0;
void Check(bool c, string m) { Console.WriteLine((c ? "PASS " : "FAIL ") + m); if (!c) fails++; }

string P(string name, int slot, int field, int bench = 0, int goalie = 0, int ri = 0, int ro = 0, bool present = true)
    => JsonSerializer.Serialize(new { PlayerName = name, FieldSeconds = field, BenchSeconds = bench, GoalieSeconds = goalie, RotationsIn = ri, RotationsOut = ro, SlotId = slot, WasPresent = present });
string Ev(GameEventType t, int delta, string? scorer = null, string? assist = null)
{
    var d = new Dictionary<string, object?> { ["delta"] = delta };
    if (scorer != null) d["scorer"] = scorer;
    if (assist != null) d["assist"] = assist;
    return JsonSerializer.Serialize(new { EventType = (int)t, Description = "d", Details = d });
}
(JsonElement root, JsonElement stats) Session(string[] players, string[]? evs = null, string extra = "")
{
    var json = "{" + extra + "\"Events\":[" + string.Join(",", evs ?? []) + "],\"Summary\":{\"PlayerStats\":[" + string.Join(",", players) + "]}}";
    var root = JsonDocument.Parse(json).RootElement;
    return (root, root.GetProperty("Summary").GetProperty("PlayerStats"));
}
List<MatchReportPlayers.Row> Rows(string[] players, string[]? evs = null, string extra = "")
{
    var (root, stats) = Session(players, evs, extra);
    return MatchReportPlayers.BuildRows(root, stats);
}

// Branding
Check(MatchReportPlayers.AppName == "Turf Timer", "app name is Turf Timer");
Check(MatchReportPlayers.EmailSubject == "Turf Timer Match Report", "email subject is Turf Timer Match Report");
var page = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "../../../../../Pages/ReportsPage.xaml.cs"));
Check(!page.Contains("Turf Time ") && !page.Contains("Turf Time<") && !page.Contains("Turf Time\""), "ReportsPage has no user-facing 'Turf Time'");
Check(page.Split("Turf Timer 🥅").Length - 1 == 2, "both report headers say Turf Timer");

// 1. Riverside Lions demo match shape: slots 11-16 default names, never played
var demo = new List<string> { P("Mia Taylor", 1, 3107, 4, 3107) };
for (int i = 2; i <= 10; i++) demo.Add(P($"Player {i} Name", i, 1800, 1200, 0, 1, 1));
for (int i = 11; i <= 16; i++) demo.Add(P($"#{i:D2} Player", i, 0, 0, 0, 0, 0, false));
var r1 = Rows(demo.ToArray());
Check(r1.Count == 10, "demo: 10 rows, placeholders 11-16 hidden (got " + r1.Count + ")");
Check(r1.All(r => !r.DisplayName.StartsWith("#")), "demo: no '#NN Player' rows");
Check(r1[0].DisplayName == "Mia Taylor" && r1[0].FieldSeconds == 3107, "demo: named rows unchanged");

// 2. Named player who never played (absent) is still shown
var r2 = Rows([P("Sam Lee", 1, 600, 300), P("Absent Kid", 2, 0, 0, 0, 0, 0, false), P("#03 Player", 3, 0, 0, 0, 0, 0, false)]);
Check(r2.Count == 2 && r2[1].DisplayName == "Absent Kid", "named absent player kept, unnamed unused hidden");

// 3. Unnamed slot that played is kept and labelled sensibly
var r3 = Rows([P("Sam Lee", 1, 600), P("#11 Player", 11, 540, 60, 0, 1, 0)]);
Check(r3.Count == 2 && r3[1].DisplayName == "Unnamed player (#11)" && r3[1].FieldSeconds == 540, "unnamed slot that played kept as 'Unnamed player (#11)'");

// 4. Unnamed slot on the bench all match (bench time only) is kept
var r4 = Rows([P("#12 Player", 12, 0, 1800)]);
Check(r4.Count == 1 && r4[0].DisplayName == "Unnamed player (#12)" && r4[0].BenchSeconds == 1800, "unnamed bench-only slot kept");

// 5. Unnamed slot with a goal or assist is kept even with zero time
var r5 = Rows([P("#13 Player", 13, 0), P("#14 Player", 14, 0)], [Ev(GameEventType.ScoreUs, 1, "#13 Player", "#14 Player")]);
Check(r5.Count == 2, "unnamed scorer and assister kept (got " + r5.Count + ")");
// ...but not if that goal was removed by a score correction
var r5b = Rows([P("#13 Player", 13, 0)], [Ev(GameEventType.ScoreUs, 1, "#13 Player"), Ev(GameEventType.ScoreUs, -1)]);
Check(r5b.Count == 0, "goal removed by correction does not count");

// 6. Empty name, never played -> hidden; empty name, played -> 'Unnamed player (#N)'
var r6 = Rows([P("", 5, 0), P("", 6, 120)]);
Check(r6.Count == 1 && r6[0].DisplayName == "Unnamed player (#6)", "empty names handled");

// 7. Legacy default 'Player 11' hidden when unused
var r7 = Rows([P("Player 11", 11, 0), P("Player 12", 0, 0)]);
Check(r7.Count == 0, "legacy 'Player N' unused slots hidden");

// 8. A real player actually named like a default but for another slot is not treated as unnamed
var r8 = Rows([P("#11 Player", 4, 0)]);
Check(r8.Count == 1 && r8[0].DisplayName == "#11 Player", "name/slot mismatch treated as a real name");

// 9. Old session JSON: camelCase keys, no SlotId, legacy timeOnField
var oldJson = "{\"summary\":{\"playerStats\":[{\"playerName\":\"Old One\",\"timeOnField\":300,\"timeOnBench\":100,\"rotationsIn\":1,\"rotationsOut\":0},{\"playerName\":\"#15 Player\",\"timeOnField\":0,\"timeOnBench\":0},{\"playerName\":\"#16 Player\",\"timeOnField\":50,\"timeOnBench\":0}]}}";
var oldRoot = JsonDocument.Parse(oldJson).RootElement;
var r9 = MatchReportPlayers.BuildRows(oldRoot, oldRoot.GetProperty("summary").GetProperty("playerStats"));
Check(r9.Count == 2 && r9[0].DisplayName == "Old One" && r9[0].FieldSeconds == 300 && r9[0].BenchSeconds == 100 && r9[0].RotationsIn == 1, "old camelCase session renders named rows");
Check(r9.Count == 2 && r9[1].DisplayName == "Unnamed player (#16)", "old session: unused #15 hidden, played #16 labelled from its name");

// 10. Names that merely start with # are real names
var r10 = Rows([P("#7 Hero", 7, 0)]);
Check(r10.Count == 1 && r10[0].DisplayName == "#7 Hero", "'#7 Hero' is a real name");


// App-wide: no user-facing "Turf Time" left in app sources, manifests or public web pages.
{
    var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
    var files = new List<string>();
    foreach (var d in new[] { "Pages", "Helpers", "Services", "ViewModels", "Models", "Platforms", "docs" })
        if (Directory.Exists(Path.Combine(root, d)))
            files.AddRange(Directory.EnumerateFiles(Path.Combine(root, d), "*.*", SearchOption.AllDirectories)
                .Where(f => !f.Contains("/bin/") && !f.Contains("/obj/") && !f.Contains("/docs/guides/"))
                .Where(f => new[] { ".cs", ".xaml", ".plist", ".xml", ".html" }.Contains(Path.GetExtension(f))));
    files.AddRange(new[] { "App.xaml", "App.xaml.cs", "AppShell.xaml", "AppShell.xaml.cs", "TurfTime2.csproj" }.Select(f => Path.Combine(root, f)).Where(File.Exists));
    var hits = new List<string>();
    foreach (var f in files)
    {
        var lines = File.ReadAllLines(f);
        for (int i = 0; i < lines.Length; i++)
        {
            var t = lines[i].TrimStart();
            if (t.StartsWith("//") || t.StartsWith("///") || t.StartsWith("<!--")) continue; // comments are not user-facing
            if (System.Text.RegularExpressions.Regex.IsMatch(lines[i], @"Turf Time(?!r)")) hits.Add($"{Path.GetRelativePath(root, f)}:{i + 1}");
        }
    }
    Check(files.Count > 50 && hits.Count == 0, $"no user-facing 'Turf Time' in app sources ({files.Count} files scanned)" + (hits.Count > 0 ? ": " + string.Join(", ", hits) : ""));
}

Console.WriteLine(fails == 0 ? "ALL PASS" : fails + " FAILED");
return fails == 0 ? 0 : 1;
