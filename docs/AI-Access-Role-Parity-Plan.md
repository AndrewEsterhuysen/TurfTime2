# TurfTimer AI connection: role parity plan

Written Sunday 6 December 2026 (Sydney). Analysis and plan only. No code, PRs or deploys were made.
Source read: `mcp-server/` and `firestore.rules` on master (`0f3edde`), `docs/MCP-API.md`, `club-players-spec.md`, `Services/ClubAdminService.cs`, `Services/ClubPlayerService.cs`, and the "Item 8 club admin design" in `TURFTIMER-TODO.md` (Andrew's Mac copy; the repo does not hold that file).

**Goal (Andrew, 6 Dec):** the AI does exactly what the signed-in user can do in the app for their role (club owner, club admin, team admin, member). The main prize is club admins building teams from spreadsheets and updating many teams from club or regional rosters.

## Decisions (Andrew, 6 December 2026)

Andrew approved the 4-phase plan and these defaults:
- **No team recovery codes for club teams.** Club teams created through the AI return no Team Owner Recovery Code; the club Owner can always take a club team back. Standalone teams and clubs keep their codes.
- **Create cap:** about 60 club teams a day for a club's own Owner and Club Admins (clubs plus standalone teams stay at 20 a day).
- **Deletes stay out of the AI** (teams, players, members).
- **"via AI" tag reversed (Andrew, 7 December 2026).** Phase 1 had shown "Name · via AI" on chat messages the AI posted, and the server marked those posts with `sentVia`. Andrew asked for the tag to be removed. Chat posts from the AI now look like the user's own messages: the server no longer writes `sentVia`, and the app has no tag. Provenance stays in the server-only activity log (`mcp_audit`), which was already approved.
- **Dates of birth (answers open question 5):** if a spreadsheet has player names and dates of birth, the AI must enter those DOBs into the club player records when it creates teams. DOBs therefore go through the AI. Phase 2 tools take and store full DOBs (as the app's Add Player does, which needs a DOB), and the privacy policy section 3.4 must say so before phase 2 ships.
- **Answers to open questions (Andrew, 7 December 2026):** Q2 the club admin who creates a club team via the AI stays team admin, the same as the app. Q6 there is one read-and-write choice, with no separate bulk permission. Q8 the AI log stays on the server only, with no in-app list. Q9 there is no extra `via: "mcp"` rule, because the existing rules are enough. Q10 the AI refuses to rename slots linked to a club player and points to the club player record. Q11 the AI work runs in parallel, since the Field View and Help quirks are parked.

Phase 1 was built on branch `feature/ai-role-parity-phase1` (PR #33, merged and deployed 7 Dec 2026, revision `turftimer-mcp-00013-x7m`).

**Phase 2 (built 7 Dec 2026, branch `feature/ai-phase2-club-players`, not merged or deployed).** Andrew refocused it on 7 Dec: club player import with a preview (age group, duplicates, missing DOB, team eligibility) then apply; assign / unassign and roster slots from club players; the same Kit, Duties or next-match change on several teams with preview then apply; club announcements (club Owner / Admins post one labelled message to all or chosen team chats, post-only). Bulk team creation was dropped. His answers applied: refuse AI renames of linked roster slots and point to the club player record; no via-AI tag; no deletes through the AI; one read-and-write permission; audit-log every write, no chat text. The announcement needs a Firestore rules change (in the PR, flagged, not deployed) and the app label. The privacy policy update (club player names and DOBs pass through the chosen AI) is a separate PR so it can go live first. Details: docs/MCP-API.md, "Phase 2".

---

## 1. How the AI connection works today

- Separate Cloud Run service `turftimer-mcp` (code in `mcp-server/`), not a Firebase Function. Max 2 instances, scales to zero.
- The user links with a one-time code from the app (Settings > Connect AI assistant) and picks **read** or **read and write** (`turftimer.read` / `turftimer.write`). One write scope covers everything. It is not limited to a club or team.
- For every request the server gets a Firebase ID token **for that user's own uid** (custom-token exchange) and calls Firestore REST with it. It does **not** use the Admin SDK for team data. `firestore.rules` therefore apply to the AI exactly as they do to the app. The Admin SDK is used only for the server's own OAuth records (`mcp_*`).
- On top of the rules, the MCP code adds its own checks, and these are the only place "AI is narrower than the rules" lives:
  - Every team tool first reads `teams/{t}/members/{uid}`. If the user is not a **team member**, it refuses ("Not a member of team").
  - Kit, duties, next match and roster tools also need `role == "admin"` on that member doc.
  - `update_roster` refuses while a game controller is set or the clock runs.
  - `create_team` with a clubId checks club owner/admin explicitly.
- Provenance: chat gets `sentVia`, other docs get `editedVia` / `editedViaAtUtc`.
- Limits: 60 calls burst then 1/s per user; writes 20 burst then 1 per 5 s; chat 5 then 1 per 30 s; clubs plus teams created 20 per UTC day. All counters are **in memory per instance**.
- Audit: one JSON line per call to Cloud Logging (uid, tool, team, ok, ms). No before/after values, not visible in the app.

## 2. Findings (plain words, most important first)

### Security / over-permission

I verified these by reading the code and by running a throwaway probe against the Firestore emulator with the real `firestore.rules` (probe not kept; repo untouched).

1. **No case found where the AI can do more than the app allows.** Every write goes through the user's own token, so the rules apply, and the MCP layer is stricter than the rules. The AI cannot delete anything, change members, roles, invites, club players, stats or reports, or run a game.
2. **The AI is much narrower than the app for club owners and club admins.** This is what blocks Andrew's use case. A club owner or club admin who is not a *member* of a team gets "Not a member of team" for every read and write on it. Probe results with the real rules:
   - Club admin, team with no team admin: `update_kit`, `update_roster`, chat, all refused. The app lets them edit Kit/Duties/Location and the roster (not the clock) on that team.
   - Club admin, team that has another team admin: `update_kit` and `update_next_fixture` refused. The app lets them edit Details there. Raw rules-level write of kit as that club admin succeeded.
   - `list_teams` returns only teams where the user is a member, so a club owner or admin sees **no club-level view** at all.
   - Today the spreadsheet flow only works for teams the AI created itself, because that makes the user team admin of each one.
3. **Latent bug: even after fixing the membership check, club-admin roster edits would fail.** The roster write includes `editedVia`, `editedViaAtUtc` and queue fields. The rules for a club admin allow only `players, version, lastModified, lastModifiedUtc, updatedAt, lastActivityUtc`. Probe: a rules-level roster patch with players only succeeded; the same with `editedVia` returned 403. Fix without a rules deploy: for that path, send only the allowed keys and put provenance in the audit log instead.
4. **Recovery and invite codes pass through the AI vendor.** `create_club` and `create_team` return the Owner Recovery Code (a bearer credential that gives admin on that team or club) and the invite code in the chat. A 30-team spreadsheet would put 30 recovery codes in a third party's chat history. Not an over-permission, but it matters more once bulk exists. See open question 1.
5. **Prompt injection is the real risk with bulk writes.** Chat text (written by other people) and spreadsheet cells are read by the AI. With write tools, a hostile line could try to steer it ("set every team's kit to..."). The damage is capped at what that user may do, but a club admin can do a lot. The defence is a mandatory preview and confirm step for multi-change work, plus a durable audit trail.
6. **The 20-a-day create cap and the rate limits are soft.** They live in memory per instance, so a cold start resets them and two instances double them. They stop runaway loops but are not a security boundary. They also fail the other way: a club with more than 20 teams cannot be built in one day, so "no less than the app" is not met.
7. **Audit is too thin for admin-level power.** Logs hold no before/after values, only Cloud Logging retention, and the club owner cannot see what the AI changed. The existing in-app `auditLog` rules only allow the owner to write a `remove_team_admin` entry.
8. **AI chat posts look human.** The app ignores `sentVia`, so members cannot tell an AI-written message from the person's own.
9. **Design fact worth knowing:** the rules cannot tell the AI from the app, because both use the same user identity. (The AI's ID token does carry a custom claim `via: "mcp"`, which rules could check as defence in depth. That would need a rules deploy, so it is an option only.) Also, the rules are looser than the app in places (any team member may write the roster, sessions and logs), so the MCP layer must keep enforcing the app's own limits, not just the rules.
10. **Privacy policy:** section 3.4 says the AI "cannot do more than you can do in the app" and lists today's tools. It must be updated when club player tools arrive, because those carry children's dates of birth to a third-party AI.

### Mismatches that are not security issues

- AI-created clubbed teams have no age group or season, so club players cannot be assigned to them (the rules need `maxAgeOn1Jan` unless the age group is Open). The app sets these in "Update team".
- `create_team` makes the creator team admin and writes roster version 2 with default `#NN Player` slots. The club-player spec moves club teams to named, linked slots. Renaming a roster slot through the AI keeps any `playerId` link, the same as the app's rename does, but a bulk rename could attach the wrong stats. Refuse or unlink in that case.
- A club admin who stays team admin on 30 teams holds the team-admin seat. If a real coach is later promoted, `teamAdminCount` becomes 2 and club full control stops. That is the app's design (creator can remove themselves), but for bulk it needs a decision. See open question 2.

## 3. Role by tool matrix

Key: **A** = allowed, **-** = not allowed, **(c)** = chat only if also a team member, **team** = only if also the team admin. "Club admin (full)" = no other team admin on the team (`clubFullControl`). "Club admin (details)" = another team admin exists. Club Owner behaves as a club admin on all club teams, plus the owner-only items.

### 3a. What the app lets each role do (from rules plus the item 8 design)

| Capability | Owner | Club admin (full) | Club admin (details) | Team admin | Member | Coach (admin of one team) |
|---|---|---|---|---|---|---|
| Read roster, lineup, kit, duties, next match, members | A | A | A | A | A | A (own team) |
| Read chat | (c) | (c) | (c) | A | A | A (own team) |
| Post chat | (c) | (c) | (c) | A | A | A |
| Edit Kit / Duties / Location | A | A | A | A | - | A (own team) |
| Edit roster names and lineup (clock not running) | A | A | - | A | - | A (own team) |
| Run game, clock, rotations | team | team | team | A | - | A |
| Team settings (name, age group, season, nominations) | A | A | - | A | - | A (own team) |
| Members and roles (promote, demote, remove) | A | A | - | A | - | A (own team) |
| Invite: read | A | A | A | A | A | A |
| Invite: regenerate or revoke | A | A | - | A | - | A |
| Delete team | A | A | - | A | - | A (own team) |
| Create team under a club | A | A | - | - | - | - |
| Create club | any user | any user | any user | any user | any user | any user |
| Club players: read list | A | A | A | - | - | A |
| Club players: add | A | A | A | - | - | A |
| Club players: edit DOB, archive, delete | A | A | A | - | - | name only |
| Club players: assign to team | A (full) | A (full) | - | A | - | A (own team) |
| Match reports (sessions): read | A | A | A | A | A | A |
| Club player match stats: read | A | A | A | - | - | A |
| Club members and club admin invites | A | - | - | - | - | - |
| Remove a team admin (way back in) | A | - | - | - | - | - |
| Club audit log: read | A | - | - | - | - | - |
| Chat moderation (pin, delete others) | - | - | - | A | - | A |
| Nominations: vote | - | - | - | A | A | A |
| Nominations: view live tally, close | - | A (full) | - | A | - | A |

### 3b. What the AI can do today (15 tools)

| Capability | Owner / club admin, not a team member | Owner / club admin who is team admin | Team admin | Member | Coach |
|---|---|---|---|---|---|
| List clubs and club teams | - (no tool) | - | - | - | - |
| List my teams | only teams they belong to | same | A | A | A |
| Read roster, lineup, kit, duties, fixture, changes | **- (gap)** | A | A | A | A |
| Read chat, post chat | - | A | A | A | A |
| Edit kit, duties, next match | **- (gap)** | A | A | - | A |
| Edit roster (name, status, cell) | **- (gap, plus the extra-keys bug)** | A | A (not while a game runs) | - | A |
| Run game | - (correct) | - (correct) | - (correct, keep app-only) | - | - |
| Team settings, age group, season | - (gap) | - | - | - | - |
| Members, roles, invite read or regenerate | - (gap) | - | - | - | - |
| Delete team | - | - | - | - | - |
| Create club | A | A | A | A | A |
| Create team under club | A | A | n/a | n/a | n/a |
| Club players (all actions) | - (gap) | - | - | - | - |
| Match reports, stats | - (gap) | - | - | - | - |
| Club members, admin invites, remove team admin, audit log | - | - | - | - | - |
| Bulk, multiple teams in one go | - (gap) | - | - | - | - |

### 3c. Gaps in short

- **Club owner / club admin (the main target):** cannot read or edit any existing club team unless also a member; no club or team list for the club; no club players; no team settings; no bulk; create cap too low.
- **Team admin:** no team settings, members, roles, invite regenerate, chat moderation, team delete, reports. Core day-to-day edits already work.
- **Member:** at parity for the app's member features (read plus chat). Reports and invite reading are missing.
- **Coach:** same as team admin on their own team, plus club players (missing).
- **Over-permission:** none found (finding 1).

### 3d. Stay app-only, even with full parity

| Item | Why |
|---|---|
| Running a game (start, clock, rotations, scores, taking control) | The app saves the live game every ~2 s; the AI would fight it. Club admins cannot do it either. |
| Club admin promotion, club admin invites, removing a team admin, ownership recovery, delete club | Hand out or take away authority. Owner-only, and the invite links are bearer credentials. |
| Chat photos, pin/delete others' messages, nominations voting | Personal or social acts; the AI adds little. |
| Team and club recovery codes after creation | Stored only as hashes. |
| Deleting a team, player or member | Excluded at first; maybe later behind a preview and typed confirmation (phase 4). |

## 4. Proposed phases

Effort is working days of Dev time, including tests, excluding Andrew's validation. Rough, plus or minus 30%.

### Phase 1: one shared permission check, club-level read, durable audit (4 to 5 days)
- New `mcp-server/src/permissions.ts` mirroring the app (and the rules): resolve the caller's team role, club role, owner flag, `teamAdminCount` and coach seat for a team, then expose `canReadTeamData`, `canReadChat`, `canEditDetails`, `canEditRoster`, `canEditSettings`, `canManageMembers`, `canCreateTeamUnder`, `canManageClubPlayers`, `canAssignToTeam`. Every tool calls it instead of `requireMember`/`requireAdmin`.
- Fix the six existing read tools and `update_kit`, `update_duties`, `update_next_fixture`, `update_roster` for club owner/admin per section 3a. `update_roster` on the club path sends only the allowed keys. Chat stays member-only.
- New read tools: `list_clubs` (my clubs plus role), `list_club_teams` (name, age group, season, has a team admin, member count), `list_team_members` (club admin, team admin). `list_teams` also reports club role and `teamAdminCount`.
- Durable audit: the server writes one document per write call with the Admin SDK to a server-only collection (for example `mcp_audit`): uid, acting role, club, team, tool, changed fields before and after (no chat text, no DOBs), plan id, client name, result. No rules deploy is needed, because the Admin SDK bypasses rules and the existing `mcp_*` pattern already does this. Add a TTL setting (about 12 months) to `firestore.indexes.json`. Careful: production also has four TTL overrides that are not in that file yet, and a full index deploy would remove them, so add them in the same change.
- Optional 1b (needs rules deploy, ask first): mirror the audit to `clubs/{c}/aiAudit` so the club owner can read it in the app. Optional defence-in-depth rule on the `via: "mcp"` claim for the most sensitive paths.
- ~~Small app change: show a small "via AI" tag on chat messages with `sentVia`.~~ Reversed 7 Dec: no tag; chat posts look like the user's own; provenance is the server-only activity log only.
- Update privacy policy 3.4 and `docs/MCP-API.md`. Update `list_teams` and tool descriptions.
- **Exit test:** role matrix passes (section 5); no rules changes.

### Phase 2: club players, team settings, bulk with preview (8 to 10 days)
- Team settings: `update_team_settings` (name, age group, season; derives `maxAgeOn1Jan` with a TypeScript copy of `ClubAgeGroups`, checked against the C# table by a shared fixture). `create_team` gains `ageGroup` and `season`.
- Club players (owner, admin, coach per the rules): `list_club_players` (filters; see open question 5 about DOB), `add_club_players` (batch up to 50, DOB required, `nameKey` near-duplicate guard ported from `ClubPlayerNames`), `update_club_player`, `archive_club_player` / `restore`, `assign_players_to_team` / `unassign` (play-up eligibility, one team per write, `dobYear/Month/Day` set, as the rules require), `set_team_roster_from_club_players` (fills slots and `playerId` links, as the spec's "pick players" step).
- **Bulk with preview, two tools:**
  1. `preview_changes(operations[])` takes up to 100 typed operations (`create_team`, `update_team_settings`, `update_kit`, `update_duties`, `update_next_fixture`, `set_roster`, `add_club_player`, `assign_player`). Nothing is written. For each operation it returns allowed or not (from the permission module), a before/after diff, and warnings: duplicate player, ineligible age, game running, another team admin present, team not found, name clash. It returns a `planId` and the totals ("12 teams to create, 3 to change, 2 refused").
  2. `apply_changes(planId)` re-reads each target and refuses any operation whose document changed since the preview (it uses the same `updateTime` precondition the writers already use). It runs the operations in order, returns a result per operation, and by default continues past a failed row. The plan is stored in Firestore (`mcp_plans`, Admin SDK, about 24 h TTL) and bound to the user. A retry cannot create teams twice (idempotent: already-applied operations return their earlier result).
  - The tool descriptions tell the AI to show the preview to the user and wait for a yes. The server enforces that any request touching more than 3 documents must go through preview and apply, so single small edits stay quick.
- Limits: the single-tool limiter does not apply inside `apply_changes`; instead a plan has at most 100 operations, at most 5 applies per hour and 400 write operations per day per user, stored in Firestore (not in memory). Raise the create cap to about 60 teams a day for an owner or admin creating under a club they administer; keep 20 a day for standalone teams and clubs. Cost is small: about 10 writes per team created.
- A new consent choice on the connect screen: "Allow club-wide bulk changes" as a separate scope (`turftimer.bulk`), off by default, so ordinary read and write users do not get bulk. (Changes the consent page on the server and the app's text.)
- **Spreadsheets:** the user's AI client (ChatGPT, Claude and so on) reads the Excel files and notes and sends structured rows. The server only validates strictly and reports errors per row. No file upload goes to TurfTimer (consistent with the earlier decision of no CSV import or export in the app).
- **Exit test:** a 12-team club built from a sample sheet end to end (preview, apply, retry, partial failure), then checked on a phone.

### Phase 3: reports and stats, read only (3 to 4 days)
- `list_sessions` / `get_session` (match report: opponent, score, scorers, minutes), `get_club_player_stats` (club managers and coaches), `team_season_summary`. Rules already allow these reads; the work is shaping the output and paging.
- No new rules. Same privacy caveat as phase 2.

### Phase 4: members, roles, invites, optional (4 to 6 days)
- Recommended subset: `get_invite_code` (members can already share it), `regenerate_invite` (admin), `set_team_member_role`, `remove_team_member` (team admin or club full control). Add `delete_team` only with a preview plus a typed confirmation, if Andrew wants it at all.
- Remains app-only: club admins and invites, removing a team admin, recovery, and so on (section 3d).

**Total about 19 to 25 working days.** Phase 1 alone gives club admins read and edit across their club's teams and a safe audit trail. Phase 2 is the bulk spreadsheet goal. Phases 3 and 4 are separable.

## 5. Testing approach

Baseline today (run on the box, 6 Dec): `mcp-server` unit suite 61 tests (54 pass, 7 emulator tests skipped without an emulator), and `firestore-tests` rules suite 133 of 133 pass. The existing emulator tests cover only team admin and member writes plus club-admin team *creation*. Nothing tests a club admin editing an existing team, which is how the gap went unnoticed.

New tests:
1. **Role world fixture** on the Firestore emulator with the real `firestore.rules`: one club; owner; club admin; club admin who is also a team admin; team with `teamAdminCount` 0, 1 (other admin) and 2; team admin; member; coach with `coachTeamId`; outsider; a nickname team creator.
2. **Table-driven matrix test:** every tool x every role, expecting allow or deny and the denial message. About 6 roles x 35 tools.
3. **Parity oracle against the rules:** for each write the permission module allows, perform the same raw write as that user and assert the rules allow it. For each case in section 3a where the app allows an action and the AI should offer it, assert the tool allows it. Any difference fails the build. A separate explicit list covers things the app restricts more than the rules do (for example members cannot edit the lineup although the rules would let them).
4. **Preview and apply tests:** stale document, tampered or foreign `planId`, expired plan, partial failure, idempotent retry, game running, duplicate players, ineligible age, the 100-operation cap and the daily caps (persisted, not reset by restart).
5. **Audit tests:** one entry per write, no secrets or message text, before/after correct.
6. **C# / TypeScript fixture checks** for age groups and name keys.
7. **CI:** there is no CI on the repo. Add a small GitHub Action that runs both suites on PRs (about half a day).
8. **Manual:** Andrew runs one real session per phase on his phone (build a club from a sheet; a club admin edits another coach's team Details; a member confirms they cannot).

No rules change is needed for phases 1 to 4 if audit and plans use the Admin SDK. If Andrew wants the owner-visible audit mirror or the `via` claim rule, those are rules deploys and I will ask first.

## 6. Open questions for Andrew

1. **Codes through the AI.** Should `create_team` keep returning the Team Owner Recovery Code and invite to the AI chat? Options: (a) as now; (b) for club teams skip the team recovery code, since the club owner's way back in already exists, and only return invite codes; (c) store the codes for the club owner to reveal in the app. I suggest (b).
2. ~~**Who holds the team-admin seat on AI-created club teams?**~~ Decided 7 Dec: the creating club admin stays team admin, the same as the app.
3. **Create cap.** Is about 60 teams a day for an owner or admin creating under their own club right, or should it be higher?
4. **Deletes.** Keep all deletes (team, player, member) out of the AI, or allow later with preview plus typed confirmation?
5. ~~**Children's dates of birth.**~~ Decided 6 Dec: DOBs from spreadsheets go through the AI into club player records (see Decisions). Club player tools would send DOBs to the user's AI provider. Acceptable with a privacy policy update, or should the AI see age band and age-group eligibility only, with DOB typed only in the app?
6. ~~**Separate bulk consent.**~~ Decided 7 Dec: one read-and-write choice, no separate bulk permission.
7. ~~**AI chat posts.** Add a visible "via AI" tag in chat?~~ Approved 6 Dec, reversed 7 Dec: no tag. Provenance stays in the server-only activity log.
8. ~~**Audit visibility.**~~ Decided 7 Dec: the AI log stays on the server only, with no in-app list.
9. ~~**Defence-in-depth rule** on the `via: "mcp"` claim.~~ Decided 7 Dec: no extra AI rule; the existing rules are enough.
10. ~~**Roster rename of linked players.**~~ Decided 7 Dec: the AI refuses to rename slots linked to a club player and points to the club player record.
11. ~~**Order.**~~ Decided 7 Dec: the AI work runs in parallel, since the Field View and Help quirks are parked.
