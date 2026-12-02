using System.Text.RegularExpressions;
using TurfTime2.Helpers;

int fails = 0;
void Check(bool c, string m) { Console.WriteLine((c ? "PASS " : "FAIL ") + m); if (!c) fails++; }

var repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
if (!File.Exists(Path.Combine(repo, "TurfTime2.csproj")))
    repo = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "../.."));
Check(File.Exists(Path.Combine(repo, "TurfTime2.csproj")), "repo root found: " + repo);

var light = HelpHtml.Build(false, "v3.9.1 (Build 91) | abc1234 | now");
var dark = HelpHtml.Build(true, "v3.9.1 (Build 91) | abc1234 | now");
var welcome = File.ReadAllText(Path.Combine(repo, "Pages/WelcomePage.xaml"));

// ── Structure ──
Check(light.Contains("<body class='light'>") && dark.Contains("<body class='dark'>"), "light and dark body classes");
Check(light.Contains("v3.9.1 (Build 91)"), "build line shown");
var ids = Regex.Matches(light, "<details class='topic' id='([a-z]+)'").Select(m => m.Groups[1].Value).ToList();
Check(ids.Count >= 20, $"at least 20 topics ({ids.Count})");
Check(ids.Distinct().Count() == ids.Count, "topic ids are unique");
var chipIds = Regex.Matches(light, "openTopic\\('([a-z]+)'\\)").Select(m => m.Groups[1].Value).ToList();
Check(chipIds.Count > 0 && chipIds.All(ids.Contains), "every quick link points at a real topic: " + string.Join(",", chipIds));
Check(light.Split("<details").Length - 1 == light.Split("</details>").Length - 1, "details tags balanced");
Check(Regex.Matches(light, "<div class='role'>").Count == 5, "five role cards");
foreach (var id in new[] { "quickstart", "roles", "clubteam", "teams", "recovery", "chat", "potm", "reports", "clubplayers", "crash" })
    Check(ids.Contains(id), "topic present: " + id);
Check(Regex.IsMatch(light, "<details class='topic' id='quickstart' open>"), "quick start opens by default");

// ── Roles content ──
foreach (var phrase in new[] { "Club owner", "Club admin", "Team admin", "Team member", "Owner of a nickname team",
                               "No team admin", "Has a team admin", "Make me team admin", "Remove team admin",
                               "Club Owner Recovery Code", "Team Owner Recovery Code" })
    Check(light.Contains(phrase), "roles content mentions: " + phrase);
Check(light.Contains("Run the game clock</td><td class='no'>No</td><td class='no'>No</td>"), "club admin never runs the clock (both columns)");
Check(light.Contains("Read or write chat</td><td class='no'>No</td><td class='no'>No</td>"), "club admin has no chat (both columns)");
Check(light.Contains("Edit Location, Kit and Duties</td><td class='yes'>Yes</td><td class='yes'>Yes</td>"), "club admin edits Location/Kit/Duties in both cases");
Check(light.Contains("Edit roster, members, roles, team settings and invite</td><td class='yes'>Yes</td><td class='no'>No</td>"), "full control only without a team admin");

// ── Stale wording must be gone ──
foreach (var stale in new[] { "Team Details", "Choose <strong>Shared</strong>", "You become Team Admin on the anchor team",
                              "Coming Soon", "You become <em>Club Owner</em> and Team Owner" })
    Check(!light.Contains(stale) && !welcome.Contains(stale), "stale wording absent: " + stale);

// ── Icon font subset: no private-use glyphs in Help or Welcome (Help uses inline SVG, Welcome uses emoji) ──
bool HasPua(string s) => s.Any(ch => ch >= '\uE000' && ch <= '\uF8FF') || Regex.IsMatch(s, "&#x[eEfF][0-9a-fA-F]{3};");
Check(!HasPua(light), "Help HTML has no private-use glyphs");
Check(!HasPua(welcome), "Welcome XAML has no private-use glyphs");
Check(!Regex.IsMatch(welcome, "FontFamily=\"MaterialSymbols\""), "Welcome does not use the icon font");
Check(Regex.Matches(light, "<svg").Count > ids.Count, "Help icons are inline SVG");

// ── Every screen name quoted in Help exists in the app sources ──
var sources = new List<string>();
foreach (var dir in new[] { "Pages", "ViewModels", "Services", "Helpers" })
    foreach (var f in Directory.EnumerateFiles(Path.Combine(repo, dir), "*.*", SearchOption.AllDirectories))
        if (f.EndsWith(".xaml") || f.EndsWith(".cs")) sources.Add(File.ReadAllText(f));
sources.Add(File.ReadAllText(Path.Combine(repo, "AppShell.xaml")));
var all = string.Join("\n", sources).Replace("&amp;", "&");
foreach (var label in new[] {
    "Team Selection", "Club admin", "Join Team", "Create Team", "Create Club (online)", "Recover Owner Access",
    "Restore Owner Access", "Send Recovery Reminder Email", "Share Team (QR)", "Regenerate Invite Code",
    "Promote to Admin", "Remove Member", "Relinquish Match Control", "Transfer Ownership", "View Team Members",
    "Join as Member", "Import / Scan Invite (QR)", "Import Local Team (QR)", "Add team under a club you manage",
    "Team Admin Panel", "Your chat display name", "Age group and season",
    "Redeem invite", "Invite a club admin", "Create a team in this club", "Make me team admin", "Remove team admin",
    "Change player", "Club players", "Show archived", "Nominations", "Close voting now", "Player of the match",
    "Player of the Match nominations", "Enable reporting goal scorer and assist", "Rotation Basis", "Information text",
    "Enable Team View", "Match reminders", "Connect AI assistant", "Watch Only", "Local (this device)", "Online (cloud)",
    "The app closed unexpectedly", "Try again", "Retry", "Delete for everyone", "Demo Team", "Opponent", "Location", "Kit", "Duties", "Reports" })
    Check(all.Contains(label), "app has the screen text: " + label);

Console.WriteLine(fails == 0 ? "ALL PASS" : $"{fails} FAILED");
return fails;
