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
Check(!Regex.IsMatch(light, "<details class='topic'[^>]*\\sopen"), "no topic is open by default (all expanders minimised)");
Check(HelpHtml.CollapseAllScript.Contains("d.open=false") && HelpHtml.CollapseAllScript.Contains("details"), "collapse script closes every <details>");
Check(ids.Contains("tokens"), "topic present: tokens");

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

// ── Player tokens topic: every claim is tied to values in the Field View code ──
var gameXaml = File.ReadAllText(Path.Combine(repo, "Pages/GamePage.xaml"));
var converters = File.ReadAllText(Path.Combine(repo, "Converters/GameConverters.cs"));
var tokensBody = Regex.Match(light, "id='tokens'.*?</details>", RegexOptions.Singleline).Value;
Check(tokensBody.Length > 2000, "tokens topic has content");
foreach (var key in new[] { "Reset Clk", "Rotate how many players?", "Tap to Rotate", "Only club admins and coaches can assign club players", "Change player" })
    Check(all.Contains(key), "app has the screen text used in tokens topic: " + key);
var pal = Regex.Match(converters, "Palette =\\s*\\[(.*?)\\];", RegexOptions.Singleline).Groups[1].Value;
var palHex = Regex.Matches(pal, "#([0-9A-Fa-f]{6})").Select(m => m.Groups[1].Value.ToUpperInvariant()).ToList();
Check(palHex.Count == 8, "rotation pair palette has 8 colours in code");
var ringHex = Regex.Matches(tokensBody, "class='ring' style='border-color:#([0-9A-Fa-f]{6})'").Select(m => m.Groups[1].Value.ToUpperInvariant()).ToList();
var yellow = ringHex.FirstOrDefault();
Check(yellow == "FFEB3B" && gameXaml.Contains("#FFEB3B"), "selection ring colour matches Field View token trigger");
Check(ringHex.Skip(1).SequenceEqual(palHex), "pair colours in Help match RotationPairOutlineConverter order");
foreach (var (name, hex) in new[] { ("FieldColor", "388e3c"), ("BenchColor", "1565c0"), ("GoalieColor", "f57f17"), ("InactiveColor", "424242") })
{
    Check(converters.Contains($"{name}    = Color.FromArgb(\"#{hex}\")") || converters.Contains($"{name}   = Color.FromArgb(\"#{hex}\")") || converters.Contains($"{name} = Color.FromArgb(\"#{hex}\")"), "code colour " + name + " is #" + hex);
    Check(light.Contains("background-color: #" + hex), "Help badge uses #" + hex);
}
Check(Regex.Matches(tokensBody, "2:coral|coral,").Count >= 1 && tokensBody.Contains("violet") , "colour names listed");

// ── Purple text: the Shell default nav title was purple; Help now uses the shared title helper ──
var helpCs = File.ReadAllText(Path.Combine(repo, "Pages/HelpPage.xaml.cs"));
Check(light.Contains(HelpHtml.PrivacyPolicyUrl) && light.Contains(">Privacy Policy</a>"), "Help has a Privacy Policy link to the hosted policy");
Check(helpCs.Contains("DetailsPage.ApplyPageTeamTitle(this, \"Help\", null)"), "Help page uses the standard page-title helper");
Check(helpCs.Contains("Navigating") && helpCs.Contains("Launcher.OpenAsync") && helpCs.Contains("e.Cancel = true"), "Help opens Privacy Policy (and mailto) in the system browser");
Check(helpCs.Contains("HelpHtml.CollapseAllScript") && helpCs.Contains("OnAppearing"), "Help collapses all topics whenever it appears");
var shellCs = File.ReadAllText(Path.Combine(repo, "AppShell.xaml.cs"));
Check(shellCs.Contains("ICollapseOnTabNavigation") && shellCs.Contains("switchedTabs"), "AppShell collapses expanders on tab switches");
Check(File.ReadAllText(Path.Combine(repo, "Pages/GamePage.xaml.cs")).Contains("ICollapseOnTabNavigation"), "Game page collapses its Absent group on tab switch");

static bool IsPurple(string hex)
{
    hex = hex.TrimStart('#'); if (hex.Length == 8) hex = hex[2..];
    var r = Convert.ToInt32(hex[0..2], 16) / 255.0; var g = Convert.ToInt32(hex[2..4], 16) / 255.0; var b = Convert.ToInt32(hex[4..6], 16) / 255.0;
    var max = Math.Max(r, Math.Max(g, b)); var min = Math.Min(r, Math.Min(g, b)); var d = max - min;
    if (d < 0.12) return false;
    double h = max == r ? ((g - b) / d) % 6 : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
    h *= 60; if (h < 0) h += 360;
    return h >= 250 && h <= 320;
}
var helpCss = Regex.Match(light, "<style>(.*?)</style>", RegexOptions.Singleline).Groups[1].Value;
var textHex = Regex.Matches(helpCss, "(?<![-\\w])color:\\s*#([0-9A-Fa-f]{6})").Select(m => m.Groups[1].Value)
    .Concat(Regex.Matches(helpCss, "--(?:text|text2|primary|onpc|em):#([0-9A-Fa-f]{6})").Select(m => m.Groups[1].Value)).ToList();
Check(textHex.Count > 5 && !textHex.Any(IsPurple), "Help text/accent colours contain no purple");
var welcomeText = Regex.Matches(welcome, "(?:TextColor|Value)=\"(#[0-9A-Fa-f]{6,8})\"").Select(m => m.Groups[1].Value).ToList();
Check(welcomeText.Count > 5 && !welcomeText.Any(IsPurple), "Welcome colours contain no purple");

foreach (var phrase in new[] { "Move a team into a club", "Team join code", "Invite a team into this club", "Accept and join club", "Move this team into a club", "Club invite" })
    Check(light.Contains(phrase), "help mentions club join/invite: " + phrase);
Check(!Regex.IsMatch(light, "paywall|free trial|subscription|paid", RegexOptions.IgnoreCase), "Help does not mention the paywall");

Check(light.Contains("News card:") && light.Contains("close it"), "help explains the pinned news card in Chat");

Console.WriteLine(fails == 0 ? "ALL PASS" : $"{fails} FAILED");
return fails;
