using System.Net;
using System.Text;

namespace TurfTime2.Helpers;

/// <summary>
/// Builds the HTML shown on the Help tab. Plain C# with no MAUI types, so the console tests can
/// include this file and check the content. Wording follows the app: Settings → Team Selection,
/// Settings → Club admin, Details → Location / Kit / Duties / Reports / Club players / Nominations.
/// Icons are inline SVG (see HelpIcons), so the app icon font subset is not involved.
/// </summary>
public static class HelpHtml
{
    public const string ContactEmail = "andrew.esterhuysen00@gmail.com";
    public const string PrivacyPolicyUrl = "https://andrewesterhuysen.github.io/TurfTime2/privacy";

    public static string Build(bool dark, string buildLine)
    {
        var sb = new StringBuilder(64 * 1024);
        sb.Append("<!DOCTYPE html>\n<html>\n<head>\n<meta name='viewport' content='width=device-width, initial-scale=1.0'>\n<style>\n");
        sb.Append(Css);
        sb.Append("\n</style>\n<script>\n");
        sb.Append(Script);
        sb.Append("\n</script>\n</head>\n<body class='").Append(dark ? "dark" : "light").Append("'>\n");

        sb.Append("<div class='build-box'><div class='build-label'>Current Build</div><div class='build-value'>")
          .Append(WebUtility.HtmlEncode(buildLine)).Append("</div></div>\n");

        sb.Append("<h1>").Append(HelpIcons.Title).Append("Turf Timer Help</h1>\n");
        sb.Append("<p class='tagline'>Your sideline companion — Field View by default, fair rotations when you glance at the phone.</p>\n");

        sb.Append("<p class='hint'>Jump to a topic, or scroll and tap a heading to open it.</p>\n");
        sb.Append("<div class='chips'>");
        foreach (var (id, label) in QuickLinks)
            sb.Append("<a class='chip' href='#' onclick=\"openTopic('").Append(id).Append("');return false;\">").Append(label).Append("</a>");
        sb.Append("</div>\n");

        sb.Append("<div class='contact'><div class='contact-title'>").Append(HelpIcons.Contact)
          .Append("Feature requests &amp; bugs</div><p style='margin:8px 0 4px;'>Email <a href='mailto:").Append(ContactEmail).Append("'>")
          .Append(ContactEmail).Append("</a></p><p class='small'>Include device type, the build box above, and steps to reproduce.</p></div>\n");

        Group(sb, "Start here");
        Topic(sb, "quickstart", HelpIcons.Tips, "Quick start", "New here? Five steps from install to kick-off", QuickStart);

        Group(sb, "Playing a game");
        Topic(sb, "fieldview", HelpIcons.FieldView, "Field View", "Default Game screen — pitch, Bench, Goalie, Absent, live subs", FieldView);
        Topic(sb, "tokens", HelpIcons.FieldView, "Player tokens: before &amp; during a game", "Colours, tap, double-tap and drag; choosing who rotates; forcing a rotation", Tokens);
        Topic(sb, "rotations", HelpIcons.Rotations, "Rotations", "Time Based, Sequential, Position Based, Manual — and the Rotate button", Rotations);
        Topic(sb, "rotationview", HelpIcons.RotationView, "Rotation View", "Large glanceable board — who is on / off, scores on the sides", RotationView);
        Topic(sb, "teamview", HelpIcons.TeamView, "Team View (optional)", "Legacy roster list — off by default; enable in Options", TeamView);
        Topic(sb, "buttons", HelpIcons.Buttons, "Buttons, scores &amp; Options", "Start / Pause / View, scoring, goal scorers, Options switches", Buttons);
        Topic(sb, "controller", HelpIcons.Controller, "Single match controller", "One team admin runs the live match; everyone else watches", Controller);

        Group(sb, "Teams, clubs &amp; roles");
        Topic(sb, "teams", HelpIcons.Clubs, "Teams, clubs &amp; invite codes", "Create a team or club, join with an invite, local vs online", Teams);
        Topic(sb, "roles", HelpIcons.Roles, "Roles in plain English", "Club owner · club admin · team admin · team member", Roles);
        Topic(sb, "clubteam", HelpIcons.AdminPanel, "Club admin and team admin on one team", "Who is in charge of a club team, and when it changes", ClubAndTeamAdmin);
        Topic(sb, "adminpanel", HelpIcons.AdminPanel, "Team Admin Panel &amp; Club admin page", "Invite, members, promote, remove, club admins, club teams", AdminTools);
        Topic(sb, "clubplayers", HelpIcons.Groups, "Club players &amp; stats", "One player list for the whole club, assigned to teams", ClubPlayers);
        Topic(sb, "recovery", HelpIcons.Recover, "Recover Owner Access", "New phone or reinstall — which recovery code does what", Recovery);
        Topic(sb, "displayname", HelpIcons.DisplayName, "Display name", "Shown in Chat, push notifications and member lists", DisplayName);

        Group(sb, "Match day &amp; after");
        Topic(sb, "details", HelpIcons.Details, "Details: Location · Kit · Duties", "Match schedule, opponent, kit notes, match-day duties", Details);
        Topic(sb, "reports", HelpIcons.Chart, "Reports", "View or email a match report; full team history on shared teams", Reports);
        Topic(sb, "potm", HelpIcons.Star, "Player of the match", "Parents and coaches vote after each game", PlayerOfTheMatch);
        Topic(sb, "chat", HelpIcons.Camera, "Chat &amp; photos", "Team chat, photos, long-press menu, switching teams", Chat);
        Topic(sb, "reminders", HelpIcons.Reminders, "Reminders &amp; chat push", "Local match reminders vs team chat notifications", Reminders);

        Group(sb, "More");
        Topic(sb, "ai", HelpIcons.Ai, "Connect an AI assistant", "Use ChatGPT, Claude, Grok Bot / Cursor or Copilot with your shared teams", Ai);
        Topic(sb, "crash", HelpIcons.Mail, "If the app closes unexpectedly", "Sending the developer the error details", Crash);
        Topic(sb, "tips", HelpIcons.Tips, "Tips", "Controller device, reinstalls, recovery codes", Tips);
        sb.Append("<p class='privacy'><a href='").Append(PrivacyPolicyUrl).Append("'>Privacy Policy</a></p>\n");

        sb.Append("\n</body>\n</html>");
        return sb.ToString();
    }

    private static readonly (string Id, string Label)[] QuickLinks =
    {
        ("quickstart", "Quick start"),
        ("tokens", "Player tokens"),
        ("teams", "Join a team"),
        ("roles", "Roles"),
        ("clubteam", "Club admin vs team admin"),
        ("chat", "Chat &amp; photos"),
        ("recovery", "Recovery codes"),
    };

    private static void Group(StringBuilder sb, string title)
        => sb.Append("\n<h2 class='group'>").Append(title).Append("</h2>\n");

    private static void Topic(StringBuilder sb, string id, string icon, string title, string blurb, string body, bool open = false)
    {
        sb.Append("<details class='topic' id='").Append(id).Append('\'').Append(open ? " open" : "").Append(">\n");
        sb.Append("<summary class='topic-head'><span class='topic-title'>").Append(icon)
          .Append("<span class='label'>").Append(title).Append("</span>").Append(HelpIcons.Chevron).Append("</span>");
        sb.Append("<span class='topic-blurb'>").Append(blurb).Append("</span></summary>\n");
        sb.Append("<div class='topic-body'>\n").Append(body).Append("\n</div>\n</details>\n");
    }

    // ───────────────────────────── Styles and script ─────────────────────────────

    private const string Css = """
        body.light { --bg:#F6F8F7; --surface:#FFFFFF; --outline:#D5DDD9; --text:#111816; --text2:#56635E; --primary:#0B6E4F; --pc:#D7F2E3; --onpc:#0B6E4F; --em:#9A4F00; --chip:#EEF2F0; --warnbg:#FFF1DE; }
        body.dark  { --bg:#0B1210; --surface:#15201C; --outline:#2A3833; --text:#E8EEEB; --text2:#9FB0A9; --primary:#3DDC97; --pc:#0F3B2C; --onpc:#3DDC97; --em:#FFB547; --chip:#1E2B26; --warnbg:#3A2A12; }
        body {
            font-family: -apple-system, BlinkMacSystemFont, 'Inter', Roboto, Arial, sans-serif;
            background: var(--bg);
            color: var(--text);
            padding: 16px 16px 32px;
            margin: 0;
            font-size: 15px;
            line-height: 1.55;
        }
        .ico { width: 22px; height: 22px; fill: var(--primary); flex-shrink: 0; }
        h1 {
            color: var(--text);
            margin: 8px 0 4px;
            font-size: 28px;
            line-height: 1.2;
            display: flex; align-items: center; gap: 8px;
        }
        h1 .ico { width: 32px; height: 32px; }
        h2.group {
            color: var(--text2);
            font-size: 12px;
            font-weight: 600;
            letter-spacing: .6px;
            text-transform: uppercase;
            margin: 24px 4px 8px;
        }
        h3 { color: var(--text); font-size: 15px; font-weight: 600; margin: 16px 0 6px; }
        .tagline { color: var(--text2); font-size: 15px; margin: 0 0 16px; }
        .build-box {
            background: var(--surface);
            border: 1px solid var(--outline);
            padding: 8px 16px;
            border-radius: 16px;
            margin-bottom: 16px;
        }
        .build-label { color: var(--text2); font-size: 11px; font-weight: 600; letter-spacing: .5px; text-transform: uppercase; }
        .build-value { color: var(--text); font-size: 13px; font-family: ui-monospace, Menlo, monospace; word-break: break-all; }
        .chips { display: flex; flex-wrap: wrap; gap: 8px; margin: 0 0 16px; }
        .chip {
            background: var(--pc);
            color: var(--onpc);
            border-radius: 999px;
            padding: 6px 12px;
            font-size: 13px;
            font-weight: 600;
            text-decoration: none;
            -webkit-tap-highlight-color: transparent;
        }
        .contact { background: var(--pc); border-radius: 16px; padding: 16px; margin-bottom: 8px; }
        .contact-title { display: flex; align-items: center; gap: 8px; font-weight: 600; font-size: 17px; }
        .contact a { color: var(--onpc); font-weight: 600; word-break: break-all; }
        .contact .small { margin: 0; color: var(--text2); font-size: 13px; }
        .hint { color: var(--text2); font-size: 13px; margin: 0 0 8px; }
        details.topic {
            background: var(--surface);
            border: 1px solid var(--outline);
            border-radius: 16px;
            margin-bottom: 8px;
            overflow: hidden;
        }
        details.topic[open] { border-color: var(--primary); }
        summary.topic-head {
            list-style: none;
            cursor: pointer;
            padding: 16px;
            display: flex;
            flex-direction: column;
            gap: 4px;
            -webkit-tap-highlight-color: transparent;
        }
        summary.topic-head::-webkit-details-marker { display: none; }
        .topic-title { color: var(--text); font-weight: 600; font-size: 17px; display: flex; align-items: center; gap: 8px; }
        .topic-title .label { flex: 1; }
        .chevron { width: 24px; height: 24px; fill: var(--text2); flex-shrink: 0; transition: transform .15s; }
        details.topic[open] .chevron { transform: rotate(180deg); }
        .topic-blurb { color: var(--text2); font-size: 13px; font-weight: normal; line-height: 1.4; padding-left: 30px; }
        .topic-body { padding: 8px 16px 16px; border-top: 1px solid var(--outline); }
        .topic-body p { margin: 0 0 8px; }
        ul, ol { margin: 8px 0; padding-left: 20px; }
        li { margin-bottom: 8px; }
        strong { color: var(--text); font-weight: 600; }
        em { color: var(--em); font-style: normal; font-weight: 600; }
        code { background: var(--chip); padding: 1px 6px; border-radius: 6px; font-size: 13px; }
        .badge { display: inline-block; padding: 2px 8px; border-radius: 999px; font-size: 13px; font-weight: 600; margin: 0 2px; }
        /* Badge colours mirror the Game tab's position colours (unchanged by ui-refresh). */
        .badge-field    { background-color: #388e3c; color: #fff; }
        .badge-bench    { background-color: #1565c0; color: #fff; }
        .badge-goalie   { background-color: #f57f17; color: #111816; }
        .badge-inactive { background-color: #424242; color: #fff; }
        .key { display: inline-block; background: var(--chip); border: 1px solid var(--outline); border-radius: 999px; padding: 0 8px; font-size: 13px; font-weight: 600; }
        .role { background: var(--chip); border-radius: 12px; padding: 12px 12px 4px; margin: 10px 0; }
        .role-name { color: var(--primary); font-weight: 600; font-size: 16px; }
        .role-sum { color: var(--text2); font-size: 13px; margin: 2px 0 4px; }
        .role ul { margin: 4px 0 8px; padding-left: 18px; }
        .role li { margin-bottom: 4px; }
        .note { background: var(--warnbg); border-radius: 12px; padding: 10px 12px; margin: 10px 0; font-size: 14px; }
        .note strong { color: var(--em); }
        table.grid { width: 100%; border-collapse: collapse; margin: 8px 0; font-size: 13px; }
        table.grid th, table.grid td { border-bottom: 1px solid var(--outline); padding: 8px 6px; text-align: left; vertical-align: top; }
        table.grid th { color: var(--text2); font-weight: 600; font-size: 12px; }
        table.grid td.yes { color: var(--primary); font-weight: 600; }
        table.grid td.no { color: var(--text2); }
        .dot, .ring { display: inline-block; width: 14px; height: 14px; border-radius: 50%; vertical-align: -2px; margin-right: 4px; box-sizing: border-box; }
        .ring { background: transparent; border: 3px solid #999; }
        .legend { list-style: none; padding-left: 0; }
        .legend li { margin-bottom: 6px; }
        .privacy { text-align: center; margin: 16px 4px 0; font-size: 13px; }
        .privacy a { color: var(--primary); font-weight: 600; text-decoration: none; }
        """;

    /// <summary>JavaScript that minimises every topic and scrolls to the top (run when Help is navigated to).</summary>
    public const string CollapseAllScript =
        "document.querySelectorAll('details').forEach(function(d){d.open=false;});window.scrollTo(0,0);";

    private const string Script = """
        function openTopic(id) {
            var d = document.getElementById(id);
            if (!d) return;
            d.open = true;
            setTimeout(function () { d.scrollIntoView({ behavior: 'smooth', block: 'start' }); }, 60);
        }
        """;

    // ───────────────────────────── Topic bodies ─────────────────────────────

    private const string QuickStart = """
        <ol>
            <li><strong>Just trying it?</strong> The app opens with a <strong>Demo Team</strong> on the Game tab. It lives on your phone only — place players on Field View and tap <span class='key'>Start</span>.</li>
            <li><strong>Joining a team?</strong> Ask your coach for the invite code (or QR / link). Go to <strong>Settings → Team Selection → Join Team</strong>, enter it with your name, and you join as a <strong>Member</strong>.</li>
            <li><strong>Running a team?</strong> In <strong>Settings → Team Selection</strong> use <strong>Create Team</strong> (a team with just a nickname), or <strong>Create Club</strong> if you look after several teams. Then share the invite code from the same page.</li>
            <li><strong>Set up match day.</strong> On the <strong>Details</strong> tab fill in <strong>Location</strong> (date, time, venue, opponent), <strong>Kit</strong> and <strong>Duties</strong>.</li>
            <li><strong>Play.</strong> On the Game tab name your players, place them on the pitch and tap <span class='key'>Start</span>. After the game, open <strong>Details → Reports</strong>.</li>
        </ol>
        <p>Not sure who can do what? See <strong>Roles in plain English</strong> below.</p>
        """;

    private const string FieldView = """
        <p>Main screen for setup and the match. Watch the pitch; use the phone when placing or rotating.</p>
        <ul>
            <li><strong>4×4 pitch</strong> (cells 1–16): one outfield player per cell. Drag or tap-to-place from Bench / Goalie / Absent.</li>
            <li><strong>Bench</strong> (right): new players start here. Drag or tap onto pitch, Goalie, or Absent. Stays visible during the match.</li>
            <li><strong>Goalie</strong> (over the goal): assign the keeper. A <strong>+</strong> appears on valid drop targets while dragging.</li>
            <li><strong>Absent</strong> (behind goalie): unavailable players. Move-only; stays visible after Start for late arrivals.</li>
            <li><strong>Setup:</strong> tap a token to select it, then tap a destination — or touch and hold, then drag. Double-tap a token to rename it (prefer <em>first + surname</em>, e.g. Andrew Esterhuysen). On a <strong>club team</strong> double-tap opens <strong>Change player</strong> instead, to pick from the club's player list.</li>
            <li><strong>Live:</strong> Field→Bench = sub out; Absent→Bench = late arrival; Bench→Absent = injury; Live Field→Absent is blocked. Selecting the same Bench player twice queues them for the next rotation (depends on Rotation Basis).</li>
            <li>Full colour legend and every tap, double-tap and drag: see <strong>Player tokens</strong> below.</li>
            <li>Tokens show a short label + discreet <strong>MM:SS</strong> (Field / Goalie / Bench). Full names become initials like <strong>A.E</strong>; single words use the first three letters; defaults stay <strong>#01</strong>. Outlines mark next-up / pairs.</li>
            <li>Optional yellow tip: hide under <strong>Settings → Options → Information text</strong>.</li>
        </ul>
        """;

    private const string Tokens = """
        <p>Every player is a round token on <strong>Field View</strong>. Only the team admin running the match can move tokens; members and Watch Only devices just watch.</p>

        <h3>What a token shows</h3>
        <ul class='legend'>
            <li><span class='badge badge-field'>Green</span> on the pitch (cells 1–16).</li>
            <li><span class='badge badge-goalie'>Orange</span> the goalie.</li>
            <li><span class='badge badge-bench'>Blue</span> on the Bench.</li>
            <li><span class='badge badge-inactive'>Grey</span> Absent: not playing, so no timer is shown.</li>
        </ul>
        <p>Each token shows a short name and <strong>MM:SS</strong> time played (the clock counts for Field and Goalie while the match runs, not for Bench).</p>
        <h3>Outlines</h3>
        <ul class='legend'>
            <li>Thin faint white ring — nothing special.</li>
            <li><span class='ring' style='border-color:#FFEB3B'></span><strong>Thick yellow ring</strong> — selected: tap where it should go next.</li>
            <li><strong>Thick coloured ring</strong> — next to rotate. A player coming off and the bench player replacing them share one colour (a pair). Pairs use these colours in order:
                <span class='ring' style='border-color:#FF6B6B'></span>coral,
                <span class='ring' style='border-color:#4ECDC4'></span>teal,
                <span class='ring' style='border-color:#FFE66D'></span>yellow,
                <span class='ring' style='border-color:#95E1A3'></span>mint,
                <span class='ring' style='border-color:#A78BFA'></span>violet,
                <span class='ring' style='border-color:#F9A8D4'></span>pink,
                <span class='ring' style='border-color:#38BDF8'></span>sky,
                <span class='ring' style='border-color:#FBBF24'></span>amber.</li>
        </ul>
        <p class='hint'>Rings also show before kick-off — they are the app's current guess for the first rotation, so they change as you move players.</p>

        <h3>Gestures</h3>
        <ul>
            <li><strong>Tap</strong> — selects a token (yellow ring). Tap the same token again to deselect. With a token selected, tap a destination: an empty pitch cell, another token, or the Bench, Goalie or Absent strip.</li>
            <li><strong>Touch and hold, then drag</strong> — same result as select-then-tap. Drop on a pitch cell, a token, or a strip.</li>
            <li><strong>Double-tap</strong> — before kick-off (and after the game is finished) renames the player, or opens <strong>Change player</strong> on a club team (below). During the match it does nothing except clear any selection.</li>
        </ul>

        <h3>Before the game</h3>
        <ul>
            <li>New players start on the <strong>Bench</strong>. Select a player, then tap a pitch cell, the Goalie strip or the Absent strip; or drag them there.</li>
            <li>Tapping onto another token <strong>swaps</strong> the two (places and roles). Onto an Absent token it just moves the player to Absent.</li>
            <li><strong>Goalie:</strong> there is one. If someone is already in goal, tapping the Goalie strip swaps the two; dragging onto the Goalie strip sends the old keeper to the Bench.</li>
            <li><strong>Change player</strong> (club teams): double-tap a token to pick a player from the club's list — see below.</li>
            <li>Tap <span class='key'>Start</span> once at least one player is on the pitch or in goal.</li>
        </ul>

        <h3>During the game</h3>
        <ul>
            <li><strong>Substitute now:</strong> select a Field or Goalie player, then tap a <em>Bench token</em> — they swap, and the bench player takes the cell (or the goal). Dragging the player onto that Bench token does the same.</li>
            <li><strong>Off with nobody on:</strong> select a Field or Goalie player, then tap the empty part of the Bench strip. The cell is left empty.</li>
            <li><strong>Add a bench player:</strong> select a Bench player, then tap an <em>empty</em> pitch cell.</li>
            <li><strong>Move on the pitch:</strong> select a Field player, then tap an <em>empty</em> cell. Tapping one Field player after another does not swap them during the match; to swap, drag a player onto an occupied pitch cell (two Field players exchange cells; a Bench player dropped on a Field player takes their cell and sends them to the Bench).</li>
            <li><strong>Injury:</strong> select a Bench player, then tap or drop on Absent. <strong>Late arrival:</strong> select an Absent player, then tap or drop on the Bench. A Field or Goalie player cannot go straight to Absent, and an Absent player cannot go straight onto a pitch cell — go via the Bench.</li>
            <li>A tap that is not a valid move either selects the new token or just clears the selection.</li>
        </ul>

        <h3>Choosing who rotates</h3>
        <ul>
            <li>With Time Based, Sequential or Position Based the app picks the pairs and rings them. The <span class='key'>Rotate N</span> button shows how many pairs will swap.</li>
            <li><strong>More or fewer players:</strong> hold <span class='key'>Rotate</span> for about a second (or hold the Next Rotation panel on Rotation View). Choose <strong>1 … the number of players on the Bench</strong>, or <strong>Reset Clk</strong> to restart the countdown without anyone moving. The pairs are re-picked.</li>
            <li><strong>Pick a particular bench player:</strong> select that Bench player, then tap them again. They are added to the next rotation and the app pairs them with the next field player; the count goes up by one. Select and tap them again later to take the pair out. You cannot pick the field player this way — substitute directly instead (above), or use Manual.</li>
            <li><strong>Manual</strong> (Settings → Options → Rotation Basis): nothing is chosen for you — only the pairs you set swap. Select a <strong>Bench</strong> player, then tap the <strong>Field</strong> player they replace — a coloured pair appears. Repeat for each pair (up to the number of players on the Bench). To remove a pair, select its Bench player and tap them again. Rotate swaps only your pairs, then clears them.</li>
            <li>The goalie is never part of a rotation — to change keeper, substitute (select the goalie, then tap a Bench token).</li>
        </ul>

        <h3>Rotate at any time</h3>
        <ul>
            <li>Tap <span class='key'>Rotate</span> (bottom centre), or tap the Next Rotation panel on Rotation View. It swaps the current pairs straight away and restarts the countdown — you don't have to wait for it.</li>
            <li>When the countdown reaches zero the phone vibrates and flashes. It does <strong>not</strong> rotate by itself: you tap Rotate (or hold it and choose <strong>Reset Clk</strong> to skip).</li>
        </ul>

        <h3>Change player: pick from the club list</h3>
        <ul>
            <li><strong>Where:</strong> double-tap any token on Field View — before kick-off, or after the game is finished. Not available during the match.</li>
            <li><strong>Club teams only.</strong> On a nickname or local team the double-tap just renames the player.</li>
            <li><strong>Who:</strong> you must be running the game (team admin, not Watch Only). The club list is only offered to the club owner, club admins and the team's admin (the coach); anyone else sees <em>Only club admins and coaches can assign club players</em>. A club admin who is not on the team as team admin cannot double-tap tokens at all.</li>
            <li>If the team's age group and season are not set yet, you are asked for them first.</li>
            <li>The list can be searched. It shows players old enough for the team (players can play up an age group, never down); archived players are not shown.</li>
            <li>Tap a player to put them in that slot. The token takes their name and the player is assigned to this team. If they are already in another slot on this team you are asked to <strong>Move</strong> them; if they are on three or more teams you get a warning (you can still go ahead).</li>
            <li><strong>Clear</strong> (shown when the slot already has a club player) removes the assignment and the slot goes back to <em>#NN Player</em>. This replaces who the token is — it does not move anyone on the pitch.</li>
        </ul>
        """;

    private const string Rotations = """
        <ul>
            <li><strong>Settings → Options → Rotation Basis</strong>:
                <ul>
                    <li><strong>Time Based</strong> (default) — most field time off; least on.</li>
                    <li><strong>Sequential</strong> — roster-order FIFO after the last who rotated.</li>
                    <li><strong>Position Based</strong> — cycles occupied Field cells by row; Bench uses least time.</li>
                    <li><strong>Manual</strong> — you seed pairs (Bench then Field); Rotate runs those pairs, then clears.</li>
                </ul>
            </li>
            <li><strong>Rotate</strong> (bottom centre): swap queued pairs and reset the countdown (e.g. <span class='key'>Rotate 2</span>).</li>
            <li><strong>Hold Rotate ~1s:</strong> Reset Clk or pick how many pairs to rotate.</li>
            <li>Matching outline colours link field ↔ bench next-up. Vibration warns before a rotation is due.</li>
            <li>On shared teams, only the match controller can rotate.</li>
        </ul>
        """;

    private const string RotationView = """
        <p>Built so you can watch the game and glance at the phone for who is coming on and off.</p>
        <ul>
            <li>Opens when you <strong>Start</strong>, or via <span class='key'>View</span> → Rotation.</li>
            <li><strong>Centre:</strong> upcoming swaps — bench on (blue), field off (orange). Tap to rotate (controller only when shared).</li>
            <li><strong>Hold ~1s</strong> for Reset Clk / rotation count.</li>
            <li><strong>Green / red strips:</strong> Us / Them — tap +1, double-tap −1 (controller only).</li>
        </ul>
        """;

    private const string TeamView = """
        <p>Enable under <strong>Settings → Options → Enable Team View</strong>. View then cycles Field → Team → Rotation.</p>
        <ul>
            <li>Row colour:
                <span class='badge badge-field'>Field</span>
                <span class='badge badge-bench'>Bench</span>
                <span class='badge badge-goalie'>Goalie</span>
                <span class='badge badge-inactive'>Absent</span>
            </li>
            <li>Setup: tap name to rename (prefer first + surname so Field tokens show A.E-style initials). Live: same Field↔Bench / Bench↔Absent rules as Field View.</li>
            <li>Swipe to cycle positions; long-press drag on ☰ to reorder (Sequential).</li>
        </ul>
        """;

    private const string Buttons = """
        <ul>
            <li><strong>Start / Pause</strong> — match timer. Hold ~1s to restart / reset (releases shared match control).</li>
            <li><strong>View</strong> — Field ↔ Rotation by default. Enable Team View in Options to insert the roster list. View-only devices stay on Field.</li>
            <li><strong>Scores</strong> appear when live (header + Rotation strips). Shared: controller only.</li>
            <li><strong>Goal scorer &amp; assist:</strong> with this option on, scoring for Us asks who scored and who assisted. It feeds the match report and club player stats.</li>
            <li><strong>Settings → Options</strong> holds: Goal scorer &amp; assist, Player of the Match nominations (team admins), Rotation Basis, Information text, Enable Team View and Match reminders.</li>
            <li><strong>Settings → Timers</strong> sets the match, rotation and vibration timers.</li>
        </ul>
        """;

    private const string Controller = """
        <p>Only one team admin at a time may control timers, rotate, scores and roster edits on a shared team.</p>
        <ul>
            <li><strong>Start</strong> on a free admin device claims control.</li>
            <li>Yellow banner (member): view-only. Locked co-admin: request control; the controller taps Accept / Reject.</li>
            <li>Vacant after Relinquish or ~90s offline: admins see “Tap to take control.”</li>
            <li><strong>Watch Only</strong> — voluntary view-only without giving up your admin role. <strong>Relinquish Match Control</strong> (Settings → Team Selection → Team Admin Panel) frees the seat without ending the match.</li>
            <li><strong>Members and club admins</strong> never run the game. A club admin who is not also the team admin sees the Game screen view-only.</li>
        </ul>
        """;

    private const string Teams = """
        <p>Everything lives under <strong>Settings → Team Selection</strong>. Online (cloud) teams share a roster, chat and Details with everyone on the team. <strong>Local</strong> teams stay on this device (no Chat or cloud Details).</p>
        <h3>Create</h3>
        <ul>
            <li><strong>Create Club (online)</strong> — enter a club name and the first team's name. You become the <em>club owner</em> and the team's first <em>team admin</em>. Save the <strong>Club Owner</strong> and <strong>Team Owner Recovery Codes</strong> when they are shown — they are not shown again.</li>
            <li><strong>Create Team → Add team under a club you manage</strong> — pick your club, name the team and set its age group and season. You start as that team's admin. Only club owners and club admins see this.</li>
            <li><strong>Create Team → nickname</strong> — a standalone team with no club. You are its owner.</li>
            <li>Club names are not unique worldwide, and there is <strong>no public club directory</strong> — people reach your club or team only through an invite.</li>
        </ul>
        <h3>Join with an invite code</h3>
        <ul>
            <li>Every online team has an <strong>invite code</strong>. Find it in the Team Admin Panel (everyone on the team can see and share it).</li>
            <li><strong>Settings → Team Selection → Join Team → Online</strong>: tap <span class='key'>Import / Scan Invite (QR)</span> or type the code and your name, then <span class='key'>Join as Member</span>. Opening a <code>turf://v1/join?invite=…</code> link does the same.</li>
            <li>Share with <span class='key'>Share Team (QR)</span> — a QR image plus a tappable link for messages and email.</li>
            <li>New people always join as <strong>Members</strong>. Team admins can <strong>Regenerate Invite Code</strong> to stop an old code working.</li>
            <li>A club admin invite is a different thing — see Roles.</li>
        </ul>
        <h3>Move a team into a club</h3>
        <p>A standalone online team (one made with just a nickname) can join a club later. Players, members, chat, history and stats all stay, and the coach stays team admin. Both sides have to agree, so nobody can pull in someone else's team. It can't be undone. There are two ways:</p>
        <ul>
            <li><strong>The coach starts it:</strong> the club owner or a club admin opens <strong>Settings → Club admin → Team join code</strong> and shares the code. The team's admin opens <strong>Team Admin Panel → Move this team into a club</strong>, types the code and taps <span class='key'>Join club</span>, then confirms the club name.</li>
            <li><strong>The club starts it:</strong> the club owner or a club admin taps <strong>Settings → Club admin → Invite a team into this club</strong> and enters the team's ID or invite code. The team's admin sees <strong>Club invite</strong> in their Team Admin Panel and taps <span class='key'>Accept and join club</span> or <span class='key'>Decline</span>. Invites expire after 7 days.</li>
            <li>Once a team is in a club it stays there. A club owner can make a new join code any time, and the old one stops working.</li>
        </ul>
        <h3>Switching and leaving</h3>
        <ul>
            <li><strong>Select Team</strong> lists your teams. Tap one to make it current for Game, Details and Settings. Swipe right to <em>Leave</em>. Swipe left to <em>Delete</em> — only the person who created the team can delete it for everyone.</li>
            <li><strong>Import Local Team (QR)</strong> copies a full offline roster from another phone.</li>
        </ul>
        """;

    private const string Roles = """
        <p>Turf Timer has two levels: the <strong>club</strong> and the <strong>team</strong>. Your role on each is separate, so you can be a club admin and also a member of a team.</p>

        <div class='role'>
            <div class='role-name'>Club owner</div>
            <div class='role-sum'>Created the club. The one person in charge of it.</div>
            <ul>
                <li>Adds and removes <strong>club admins</strong> (Settings → Club admin).</li>
                <li>Can remove a <strong>team admin</strong> from any of the club's teams, at any time.</li>
                <li>Holds the <strong>Club Owner Recovery Code</strong> — the way back in on a new phone.</li>
                <li>Creates teams under the club, and looks after club teams the same way a club admin does (next card).</li>
            </ul>
        </div>

        <div class='role'>
            <div class='role-name'>Club admin</div>
            <div class='role-sum'>Chosen by the club owner. Looks after the club's teams — not the live game.</div>
            <ul>
                <li>Creates teams under the club and keeps the club's player list (Details → Club players).</li>
                <li>Sees every club team under Settings → Club admin.</li>
                <li>What they can do on a team depends on whether it has a team admin — see <strong>Club admin and team admin on one team</strong>.</li>
                <li><em>Cannot</em> run the game clock (unless also the team admin), read chat (unless also a team member), add or remove other club admins, or remove a team admin.</li>
            </ul>
        </div>

        <div class='role'>
            <div class='role-name'>Team admin</div>
            <div class='role-sum'>Usually the coach or manager of one team.</div>
            <ul>
                <li>Runs the match: Start / Pause, rotations, scores — one team admin at a time.</li>
                <li>Edits Location, Kit, Duties and the roster.</li>
                <li>Shares or regenerates the invite code, promotes members to team admin and removes members.</li>
                <li>Turns Player of the Match voting on or off, closes voting, and pins chat messages.</li>
                <li>Has full access to the team's chat.</li>
            </ul>
        </div>

        <div class='role'>
            <div class='role-name'>Team member</div>
            <div class='role-sum'>A parent, player or helper who joined with the team's invite code.</div>
            <ul>
                <li>Follows the game live — roster, timers and scores (view-only).</li>
                <li>Uses Chat (with photos) and can read Location, Kit, Duties and Reports.</li>
                <li>Votes for Player of the match.</li>
                <li>Can share the team's invite code. Everyone who joins starts as a member.</li>
            </ul>
        </div>

        <div class='role'>
            <div class='role-name'>Owner of a nickname team</div>
            <div class='role-sum'>If you create a team with just a nickname and no club, you are its owner.</div>
            <ul>
                <li>Keeps owner powers: delete the team, remove other team admins and transfer ownership to another admin.</li>
                <li>Holds the <strong>Team Owner Recovery Code</strong>.</li>
                <li>Club teams have no separate team owner — the club owner holds those powers instead.</li>
            </ul>
        </div>
        """;

    private const string ClubAndTeamAdmin = """
        <p>A club team can have a team admin (usually the coach), a club admin looking after the club, or both. What a club admin may do on that team depends on one question: <strong>does the team have a team admin?</strong></p>
        <table class='grid'>
            <tr><th></th><th>No team admin<br>(the club runs it)</th><th>Has a team admin<br>(the coach runs it)</th></tr>
            <tr><td>See games, reports, roster and members</td><td class='yes'>Yes</td><td class='yes'>Yes</td></tr>
            <tr><td>Edit Location, Kit and Duties</td><td class='yes'>Yes</td><td class='yes'>Yes</td></tr>
            <tr><td>Edit roster, members, roles, team settings and invite</td><td class='yes'>Yes</td><td class='no'>No</td></tr>
            <tr><td>Delete the team</td><td class='yes'>Yes</td><td class='no'>No</td></tr>
            <tr><td>Run the game clock</td><td class='no'>No</td><td class='no'>No</td></tr>
            <tr><td>Read or write chat</td><td class='no'>No</td><td class='no'>No</td></tr>
        </table>
        <p class='hint'>A club admin who is also on the team as its team admin has the normal team admin powers. A club admin who joins as a plain member sees chat like any member.</p>
        <ul>
            <li><strong>Handing a team to a coach:</strong> create the team under your club (you start as its team admin), share the invite, promote the coach to team admin, then — if you like — leave the team and stay a club admin. From then on the coach runs it.</li>
            <li><strong>Team admin leaves or is removed:</strong> the team goes back to “no team admin” and the club's full control returns automatically.</li>
            <li><strong>Want to run a game yourself?</strong> Settings → Club admin → tap the team → <em>Make me team admin</em>. That is offered only while the team has no team admin.</li>
            <li><strong>Club owner's safety net:</strong> the club owner can remove a team admin at any time (Settings → Club admin → tap the team → <em>Remove team admin</em>). A record of the removal is kept.</li>
            <li><strong>Only the club owner</strong> adds or removes club admins and holds the recovery code. Club admins cannot do either.</li>
        </ul>
        """;

    private const string AdminTools = """
        <h3>Settings → Team Selection → Team Admin Panel</h3>
        <ul>
            <li><strong>View Team Members</strong> — everyone on an online team can open it. Shows who is Owner, Admin or Member so you know who to ask.</li>
            <li><strong>Invite Code</strong> — shown to everyone on the team; <strong>Regenerate Invite Code</strong> (team admins) cancels the old one.</li>
            <li><strong>Promote to Admin</strong> — makes a member a team admin. If you are the club owner you are also asked whether to make them a club admin.</li>
            <li><strong>Remove Member</strong> — team admins remove members. To remove a team admin: the team owner on a nickname team, or the club owner on a club team. Use <strong>Leave Team</strong> to remove yourself.</li>
            <li><strong>Relinquish Match Control</strong> — frees the live-match seat so another team admin can take over.</li>
            <li><strong>Transfer Ownership</strong> — nickname teams only. Passes ownership to another team admin.</li>
            <li><strong>Age group and season</strong> — club teams only; used when assigning club players.</li>
            <li><strong>Move this team into a club</strong> — standalone online teams, team admins only. Enter the club's team join code. See <em>Teams, clubs &amp; invite codes</em>.</li>
            <li><strong>Club invite</strong> — appears for team admins when a club has invited the team. Accept to join the club, or decline.</li>
        </ul>
        <h3>Settings → Club admin</h3>
        <ul>
            <li><strong>Your clubs</strong> — pick a club you own or administer. It lists the club's teams and whether each has a team admin. Tap a team for what you can do there.</li>
            <li><strong>Invite a club admin</strong> (club owner) — makes a single-use invite that works for 7 days. Send it to the person; they open Settings → Club admin and use <em>Redeem invite</em>. You can also change a club member's role by tapping them.</li>
            <li><strong>Create a team in this club</strong> — takes you to Team Selection with your club ready to pick.</li>
            <li><strong>Team join code</strong> — the code a coach enters to move their existing team into your club. Share it, copy it, or make a new one (the old one stops working).</li>
            <li><strong>Invite a team into this club</strong> — enter a standalone team's ID or invite code. Nothing moves until that team's admin accepts in their Team Admin Panel.</li>
        </ul>
        """;

    private const string ClubPlayers = """
        <p>Club teams keep <strong>one player list for the whole club</strong>. Add a player once, then assign them to one or more teams. It appears under <strong>Details → Club players</strong> for club owners, club admins and team admins of a club team.</p>
        <ul>
            <li><strong>Add player</strong> — name, optional preferred name and date of birth. Search narrows the list as you type; <em>Show archived</em> brings back archived players.</li>
            <li>Tap a player: club owners and club admins can <strong>Edit</strong>, view <strong>Stats</strong>, <strong>Archive / Restore</strong> or <strong>Delete</strong>. Team admins can browse the list and open Stats.</li>
            <li><strong>Assign to a team</strong> — set the team's age group and season first. Then in Game setup, double-tap a player on Field View and choose from the club list (<strong>Change player</strong> — details under <em>Player tokens</em>). Players can play <em>up</em> an age group, never <em>down</em> (age is counted on 1 January). You get a warning when a player is on three or more teams.</li>
            <li><strong>Stats</strong> — matches, field time, goals, assists and player-of-the-match wins, filtered by season. Stats start with games played after this feature arrived; older matches are not added.</li>
        </ul>
        """;

    private const string Recovery = """
        <p>Found at <strong>Settings → Team Selection → Recover Owner Access</strong> (new phone, reinstall, lost phone). Which code you enter decides what you get back.</p>
        <ul>
            <li>Enter any <strong>Team ID</strong> from your club (it is only used to find the club), your recovery code and your name, then <span class='key'>Restore Owner Access</span>.</li>
            <li><strong>Team Owner Recovery Code</strong> — gives you back your team admin seat on that team (and ownership of a nickname team).</li>
            <li><strong>Club Owner Recovery Code</strong> — gives you back the club owner role only. You are <em>not</em> put on any team. Open <strong>Settings → Club admin</strong> to see the club's teams; if a team already has a team admin, remove them there first if you need to take over.</li>
            <li><strong>Forgot the team code?</strong> <span class='key'>Send Recovery Reminder Email</span> resends a reminder of the <em>team</em> code to the email used when the team was created. Club codes are not emailed — save them somewhere safe (a password manager) when the club is created.</li>
        </ul>
        """;

    private const string DisplayName = """
        <ul>
            <li>Asked on first launch (or when unset). Required to create or join an online team.</li>
            <li>Change it under <strong>Settings → Team Selection → Team Admin Panel → Your chat display name</strong>.</li>
        </ul>
        """;

    private const string Details = """
        <ul>
            <li><strong>Location</strong> — date, time, arrive time, venue and map links. Syncs on shared teams and drives match reminders.</li>
            <li><strong>Opponent</strong> — on the same Location page: the team you are playing next. It is saved with the game and shows in Reports as “vs …”.</li>
            <li><strong>Kit</strong> — arrive, warm-up, game and departure kit, plus non-playing attendance and special events.</li>
            <li><strong>Duties</strong> — duty officer, canteen, grounds set-up and pack-up, other.</li>
            <li>Team admins edit; members see them view-only. Club admins can edit Details on their club's teams too (see Club admin and team admin on one team).</li>
        </ul>
        """;

    private const string Reports = """
        <ul>
            <li><strong>Details → Reports</strong> — pick a game from the list (date, time, “vs opponent” and length).</li>
            <li><span class='key'>View</span> shows the report on screen. <span class='key'>HTML</span> opens an email with the report in the body. <span class='key'>Report</span> attaches it as a file.</li>
            <li>On a <strong>shared team</strong>, the list loads the team's full history from the cloud — including games run on another admin's phone — merged with games saved on this phone.</li>
            <li>If the cloud can't be reached you still see this phone's games, with a note and <span class='key'>Try again</span>.</li>
            <li>With Goal scorer &amp; assist on, the report includes a Goals section. Once voting closes it also shows the Player of the Match.</li>
        </ul>
        """;

    private const string PlayerOfTheMatch = """
        <ul>
            <li>Shared teams only. When a team admin ends a game, that phone reminds them that voting is open for <strong>24 hours</strong>.</li>
            <li>Each person on the team gets <strong>one vote per game</strong>: <strong>Details → Nominations</strong> (or <span class='key'>Player of the match</span> on a game in Reports). Tap a player who played; tap another to change your vote until voting closes.</li>
            <li>Votes are private. While voting is open, members see only their own vote; team admins also see a live tally. Voting closes after 24 hours or when a team admin taps <span class='key'>Close voting now</span>.</li>
            <li>Then everyone sees the result. Ties are shared (joint winners). The winner is added to the report and to club player stats.</li>
            <li>Team admins can turn it off for the team under <strong>Settings → Options → Player of the Match nominations</strong>.</li>
        </ul>
        """;

    private const string Chat = """
        <ul>
            <li>The <strong>Chat</strong> tab is for members of online teams. Club admins who are not on a team don't see its chat.</li>
            <li><strong>Switch teams</strong> with the team strip along the bottom. A marker shows which teams have unread messages.</li>
            <li><strong>Long-press a message</strong> (hold about half a second) for the menu: <em>React</em>, <em>Reply</em>, <em>Pin / Unpin</em> (team admins) and <em>Delete for everyone</em> (your own messages, or any message if you are a team admin). Tap a reaction to see who reacted.</li>
            <li><strong>Photos:</strong> tap the <strong>+</strong> button beside the message box, then <strong>Take photo</strong> or <strong>Choose photos</strong>. Choose up to 10 at once; whatever you have typed goes with the first photo as its caption.</li>
            <li>Photos are shrunk on your phone before sending and location data is removed. Tap a photo to open it full screen. If a send fails, tap <span class='key'>Retry</span>.</li>
            <li><strong>News card:</strong> TurfTimer can pin a short news card at the top of Chat. Tap <span class='key'>&#x2715;</span> to close it, or tap its link to read more (that closes it too). Closing it hides it only in that team's chat; it stays in your other team chats until you close it there. It also goes away on its own when it expires.</li>
            <li><strong>Polls:</strong> tap the <strong>+</strong> button beside the message box, then <strong>New poll</strong>, to ask a question. A <em>team sheet</em> poll (team admins) lists every player with Yes / No / Maybe, so a parent can answer for their child (the latest answer counts and shows who gave it); expand the card to answer for any player, such as a friend who is visiting. A <em>Yes / No</em> poll gets one vote per person (members can create these if a team admin turns it on in <strong>Settings → Options → Polls</strong>). Results show names as people answer. The person who asked, and team admins, can remind everyone (once an hour) or close the poll any time; it also closes at its deadline if one was set. You can hide a poll card to read the chat, and tap <strong>Show</strong> on the hidden polls bar at the top of Chat to bring it back. Closed polls stay in Chat for 7 days and are saved for the season in <strong>Reports → Polls</strong>. Polls never change the roster or team data.</li>
            <li>The chat loads the latest 100 messages.</li>
        </ul>
        """;

    private const string Reminders = """
        <ul>
            <li><strong>Match reminders</strong> (Settings → Options): day before, morning of, and time-to-leave, taken from Details → Location. They live on your phone — they are not system Clock alarms.</li>
            <li><strong>Chat push</strong> on shared teams when the app is in the background. Separate from match reminders; needs notification permission.</li>
        </ul>
        """;

    private const string Ai = """
        <p>Assistants can read your teams, next match, kit, duties, roster, lineup and chat. With <strong>Allow read and write</strong> they can also post chat as you and do what your role allows in the app: team admins and club admins update Kit, Duties and the next match; team admins, and club admins on teams with no other team admin, update the roster / lineup; club admins can create club teams. Club admins and coaches can import players into the club player list (from a spreadsheet, notes or a photo; full date of birth required), assign them to teams and fill roster slots, always with a preview first. Club admins can make the same Kit, Duties or next-match change on several teams at once, and post one <strong>club announcement</strong> to their teams' chats (shown with a Club announcement label; they still can't read those chats). Assistants never run a game and never delete anything. Player names and dates of birth you use this way pass through your assistant. Shared teams only — Local teams are not reachable.</p>
        <ul>
            <li>In your assistant, add a <strong>custom MCP connector</strong> with URL <code>https://turftimer-mcp-co6qd7jw6q-ts.a.run.app/mcp</code> (no API key needed).</li>
            <li>Connect it. A <strong>Connect TurfTimer</strong> page opens and asks for a code.</li>
            <li>In TurfTimer, go to <strong>Settings → Connect AI assistant</strong> and tap <span class='key'>Get code</span>.</li>
            <li>Enter the code on the Connect TurfTimer page. Codes work once and expire after 10 minutes.</li>
            <li>Choose <strong>Allow read-only</strong> or <strong>Allow read and write</strong>. To change later, disconnect and connect again.</li>
            <li><strong>Revoke:</strong> Settings → Connect AI assistant → <em>Connected assistants</em> → <span class='key'>Disconnect</span>.</li>
        </ul>
        """;

    private const string Crash = """
        <ul>
            <li>If Turf Timer closes by itself, the next time you open it you'll see <strong>“The app closed unexpectedly”</strong> with a one-line summary of the error.</li>
            <li>Tap <span class='key'>Share</span>, then pick email or messages in the share sheet to send the saved details (when it happened, app version and the error text) to the developer — the address is at the top of this page. Tap <span class='key'>Not now</span> to skip. It is shown only once.</li>
            <li>It helps to add what you were doing just before it closed.</li>
        </ul>
        """;

    private const string Tips = """
        <ul>
            <li>Keep the <strong>Game</strong> tab open on the controller's device when another team admin requests control.</li>
            <li>A reinstall may give your phone a new identity — use <strong>Recover Owner Access</strong> with your saved Team or Club recovery code.</li>
            <li>Store recovery codes outside the phone (password manager) when you create a club or team.</li>
        </ul>
        """;
}
