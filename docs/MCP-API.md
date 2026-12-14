# TurfTimer MCP API

Goal: let a user's own AI assistant (ChatGPT, Claude, Grok, Copilot, ...) read TurfTimer team data, with **exactly the user's permissions**. Code: `mcp-server/`. Testing guide: [MCP-TESTING.md](MCP-TESTING.md).

## Phases
| Phase | Scope | Status |
|---|---|---|
| 1 | Read-only tools, rate limit, audit-log stub | Done on `feature/mcp-api` |
| 2 | MCP OAuth 2.1 (DCR, PKCE, link-code sign-in, refresh grants, revocation), tightened rules, Cloud Run script, app "Connect AI assistant" page | Done on `feature/mcp-api`; rules live 2026-11-10; server live 2026-11-11 (see Deployment) |
| 3 | Write tools (chat, kit, duties, next match, roster/lineup), scope `turftimer.write` chosen by the user on the consent page | Done on `feature/mcp-api` (see Write tools) |
| 3b | `create_club` and `create_team` (club-first spreadsheet workflow, or a standalone nickname team) | Done on `feature/mcp-create-team` |
| P1 | **Role parity phase 1** (Dec 2026): one permission module (`src/permissions.ts`) mirroring the app's roles; club Owner / Club Admin read and Details edits across club teams; roster edits with club full control; `list_clubs`, `list_club_teams`, `list_team_members`; AI activity log (`mcp_audit`); no "via AI" chat tag (reversed 7 Dec); no team recovery codes for club teams; club-team create cap 60/day | Branch `feature/ai-role-parity-phase1` (see "Role parity" below) |
| 4 | Season fixtures imported from a third-party site; change feed | Later (Andrew: no fixtures list yet) |

## Deployment (live)
- **Service URL:** `https://turftimer-mcp-co6qd7jw6q-ts.a.run.app` (this is `PUBLIC_BASE_URL`/OAuth issuer; use it, not the alias `https://turftimer-mcp-846410659178.australia-southeast1.run.app`, because tokens are bound to the issuer).
- **MCP endpoint:** `https://turftimer-mcp-co6qd7jw6q-ts.a.run.app/mcp`. Discovery: `/.well-known/oauth-authorization-server`, `/.well-known/oauth-protected-resource`. Health: `/health`.
- Cloud Run `turftimer-mcp`, project `turf-timer`, `australia-southeast1`. Min 0 / max 2 instances (scales to zero when idle), CPU only during requests, 1 vCPU, 512Mi, default concurrency (80). Public at the Run level; auth is the server's own OAuth.
- Runtime SA `turftimer-mcp@turf-timer.iam.gserviceaccount.com` (`roles/datastore.user`, Token Creator on itself, Secret Accessor on `mcp-jwt-secret`). Secret `MCP_JWT_SECRET` from Secret Manager `mcp-jwt-secret:latest`.
- Artifact Registry `cloud-run-source-deploy` cleanup policy: keep latest 2 images, delete older than 1 day.
- Budget: AUD 5/month on project `turf-timer` (alerts at 50/90/100% to billing admins), alongside the existing AUD 25 Firebase budget.
- Redeploy: `CONFIRM=deploy FIREBASE_WEB_API_KEY=<web app apiKey> ./deploy/cloudrun.sh` from `mcp-server/`.

## Architecture
```
AI client --(1) discovers /.well-known/oauth-protected-resource, registers (DCR), OAuth code+PKCE-->
   mcp-server /oauth/* (authorization server, same Cloud Run service)
AI client --POST /mcp, Bearer <our access JWT, 15 min>--> mcp-server
   mcp-server: verify JWT -> grant still active? -> uid -> Firebase ID token for that uid (custom token exchange, cached 1h)
   mcp-server --Firestore REST, Bearer <that ID token>--> Firestore (firestore.rules enforce access)
```
Stateless Streamable HTTP (`enableJsonResponse`), fresh MCP server per request; `GET`/`DELETE /mcp` -> 405; `/health` (Cloud Run reserves `/healthz` at its front end; `/healthz` still works locally).

## Who is the user? (impersonation)
TurfTimer users sign in **anonymously** (`FirebaseAuthService.SignInAnonymouslyAsync`). There is no email, Google or Apple account, so a web page cannot "sign in as the app user", and an agent must never be trusted to say which user it is.

Solution: **the app is the identity provider.**
1. In the app, Settings -> **Connect AI assistant** -> *Get code*. The app calls `POST /link/code` with its own Firebase ID token; the server verifies it and stores a one-time code (8 chars, 10 min, hashed, single use) mapped to that uid.
2. The AI client opens our `/oauth/authorize` page. It shows the client's name, the host it returns to and what read-only access means; the user types the code and taps *Allow*.
3. The server maps code -> uid and issues an authorization code to the client's registered redirect URI.

The uid therefore comes only from a verified app session on the user's phone. No tool takes a user name or uid (tested), 5 wrong codes kill the request, codes expire in 10 min, and the user sees which assistant they are approving. A person without the app (or without having joined a team) gets nothing: there is no code to type and no team membership.

Later option: when the app adds account linking (Sign in with Apple/Google via `linkWithCredential`, which keeps the same uid), the authorize page can offer those providers too.

## Design choice: how the server reads data
Options considered:
| Option | Verdict |
|---|---|
| A. Admin SDK reads + explicit membership checks in one module | Rejected: bypasses rules, so rules must be re-implemented and kept in sync by hand; any drift is a leak; the server SA could read every team. |
| B. Keep the user's Firebase refresh token server-side | Impossible/unsafe here: the app is anonymous, so the only refresh token is the app's own session; exporting it would hand the whole app session to the server and the anonymous account cannot be re-created if lost. |
| **C. (chosen) Mint a Firebase ID token for the authorized uid** | Admin `createCustomToken(uid)` -> Identity Toolkit `signInWithCustomToken` -> 1-hour ID token, cached per uid; Firestore REST is then called **as the user**, so `firestore.rules` remain the single source of truth and "their permissions apply to MCP requests" literally. |

Notes on C: the server's SA needs only `roles/datastore.user` (for its own `mcp_*` collections via Admin) and `roles/iam.serviceAccountTokenCreator` on itself (to sign custom tokens). The custom-token sign-in does not touch the app's anonymous session. Tools additionally check `teams/{t}/members/{uid}` (`requireMember`) as defence in depth. `idtoken.ts` is the only place that mints tokens.

## OAuth endpoints (MCP authorization spec 2025-06-18 / 2025-11-25)
| Endpoint | Spec |
|---|---|
| `GET /.well-known/oauth-protected-resource[/mcp]` | RFC 9728; `resource=<base>/mcp`, `authorization_servers=[<base>]` |
| `GET /.well-known/oauth-authorization-server` (+ `openid-configuration` alias) | RFC 8414 |
| `POST /oauth/register` | RFC 7591 DCR. Confidential by default (`client_secret_post`/`basic`; Copilot Studio requires a secret); `token_endpoint_auth_method: "none"` for public clients |
| `GET/POST /oauth/authorize` | Code flow, **PKCE S256 required**, `state`, `iss` in response (RFC 9207), `resource` checked (RFC 8707). Unknown client or redirect -> error page, never a redirect |
| `POST /oauth/token` | `authorization_code`, `refresh_token`. Access token: HS256 JWT, 15 min, `aud=<base>/mcp`, `sub=uid`, `scope`, `gid`. Refresh: opaque `gid.secret`, 30-day sliding, **rotated on every use; reuse of an old one revokes the grant** |
| `POST /oauth/revoke` | RFC 7009; revokes the whole grant; MCP access stops within 30 s |
| `POST /link/code`, `GET /link/grants`, `DELETE /link/grants/{id}` | App-only (Firebase ID token). Used by the app's Connect AI assistant page |

Scopes: `turftimer.read` and `turftimer.write` (write implies read; anything else -> `invalid_scope`). 401s carry `WWW-Authenticate: Bearer resource_metadata="<base>/.well-known/oauth-protected-resource", scope="turftimer.read turftimer.write"`.
- **The user decides.** If the client asks for write (or sends no scope), the consent page explains read and write and offers **Allow read-only** (default-looking) or **Allow read and write**. If the client asks only for `turftimer.read`, the page offers read-only and a tampered `allow_write` still yields read-only.
- **Grants never widen.** The granted scope is stored on the grant; refresh can narrow (`scope=turftimer.read`) but asking for more than the grant -> `invalid_scope`. Grants made before write existed are `turftimer.read` and stay read-only. `/mcp` also re-checks that the stored grant carries write before honouring a write token.
- Write tools are listed for every connection; on a read-only connection each one returns an error telling the user to reconnect and choose *Allow read and write*.

**Redirect URIs accepted at registration** (`src/oauth/redirects.ts`): `https://chatgpt.com/connector/oauth/<id>`, `https://chatgpt.com/connector_platform_oauth_redirect`, `https://claude.ai|claude.com/api/mcp/auth_callback`, `https://grok.com/connectors-oauth-exchange-code/`, `https://www.cursor.com/agents/mcp/oauth/callback` (Grok Bot, exact), `https://global.consent.azure-apim.net/redirect[/<id>]`, `https://vscode.dev/redirect`, and loopback `http://127.0.0.1|localhost|[::1]:<any port>/...` (port-agnostic match per RFC 8252). Add more with `MCP_EXTRA_REDIRECTS`. Not implemented: Client ID Metadata Documents (CIMD); all four clients fall back to DCR.

**Storage** (server-only Firestore collections, rules `if false`, TTL field `ttl`): `mcp_clients`, `mcp_auth_requests`, `mcp_auth_codes`, `mcp_link_codes`, `mcp_grants`. Secrets, codes and refresh tokens are stored only as SHA-256 hashes.

**App TODOs:** the Connect AI assistant page (code + connected assistants + Disconnect) is in the app but **hidden until `AiConnectConfig.BaseUrl` is set** (Services/AiConnectService.cs). A fuller Settings "revoke" screen polish is a TODO; the server endpoints exist.

## Firestore rules changes (branch only; not deployed)
| Path | Before | After |
|---|---|---|
| `teams/{t}/messages` read | any signed-in | member **or team owner** |
| `teams/{t}/messages` create / reaction update | any signed-in | member |
| `teams/{t}/sessions` read / create, update | any signed-in | member or owner / member |
| `teams/{t}/roster/data` read, write | any signed-in | member or owner |
| `teams/{t}/logs` | member | member or owner |
| `activeControllers/{t}` read | any signed-in | member |
| `mcp_*` | (default deny) | explicit `if false` |
| Unchanged (needed before joining): `teams/{t}/metadata/info`, `teams/{t}/public/*`, `invite_codes`, `clubs/*/metadata/info` | any signed-in | any signed-in |

Why "or owner": `DeleteTeamAsOwnerAsync` deletes `members/*` first and then lists messages, sessions and logs to delete them; the owner is no longer a member at that point (this already failed for `logs` before).

App-impact trace: join by invite reads `invite_codes`, `public`, `metadata` before the member doc exists (kept open); Select Team uses the collection-group `members` query (`uid == me`, unchanged); create team writes `metadata` -> `members/{uid}` -> `roster/data` (member exists before roster); owner recovery writes `members/{uid}` before anything else; chat/sessions/roster/controller writes all run after joining. The collection-group `public` and `metadata` queries in CloudTeamService are **already denied today** (no `{path=**}` rule) and the app falls back to `invite_codes`; unchanged.

Residual risk: a user on an old build whose member doc is missing would lose chat/roster access. Run `mcp-server/scripts/audit-membership.mjs` (read-only) before deploying the rules. Tests: `firestore-tests/` (emulator, 10 tests).

Membership security (item 10): `create_team` / `create_club` write recovery secrets to `teams/{t}/secrets/info` and `clubs/{c}/secrets/info`, and the join invite also to `teams/{t}/secrets/invite` (member-readable) — never on world-readable metadata. Client joins must include `joinInviteCode` (or `adminCodeHash` for recovery). `invite_codes` is get-by-id only (no list). `clubId` cannot change after create. Rules reject `inviteCode`, `adminCodeHash`, `creatorEmail` and `ownerRecoveryCodeHash` on metadata. The legacy root `/messages` and `rosters/` paths are unchanged.

## Tools and schema mapping
All tools are annotated `readOnlyHint: true`. The server only issues `GET` and `:runQuery`.

| Tool | Input | Firestore source | Notes |
|---|---|---|---|
| `list_teams` | – | collection-group `members` where `uid == me` (the same query as Select Team), then `teams/{t}/metadata/info` | Returns `teamId`, `role`, `displayName`, `teamName`, `clubId`, `clubName`, `kind`, `lastActivityUtc`. `clubs/*/members` hits are skipped. |
| `get_messages_since` | `teamId`, `since` (ISO), `limit` ≤ 100 | `teams/{t}/messages` where `timestamp > since`, ordered by `timestamp` ascending | Fields: `text`, `userId`, `senderName`, `timestamp`, `isDeleted`, `isPinned`, `replyTo*`, `reactions`. Soft-deleted messages come back with `text: null`. |
| `get_kit` | `teamId` | `teams/{t}/details/kit` | `arrive`, `warmUp`, `game`, `departure`, `nonPlaying`, `specialEvent`, `lastModifiedUtc`, `updatedByUid` |
| `get_duties` | `teamId` | `teams/{t}/details/duties` | `officer`, `canteen`, `groundsSetup`, `groundsPackup`, `other`, `lastModifiedUtc`, `updatedByUid` |
| `get_fixtures` | `teamId` | `teams/{t}/details/location` | **There is no fixtures collection.** The app stores only the *next* match (`matchDate`, `matchTime`, `arriveTime`, `locationName`, `latitude`, `longitude`, `mapsLink`). The tool returns 0 or 1 fixtures plus a note saying so. |
| `get_changes_since` | `teamId`, `since` | `lastModifiedUtc` on details/location, kit and duties; `metadata/info.lastActivityUtc`; message count since | A summary, not a diff. There is no change log in the schema. |
| `get_roster` | `teamId`, `includeUnnamed?` | `teams/{t}/roster/data` → `players[]` | Player `name` + `status` (goalie/field/bench/inactive) only. Active players (field/goalie/bench) are always listed, even with the app default name "#NN Player"; only inactive default-named slots are hidden (counted in `unusedSlots`) unless `includeUnnamed`. Online (shared) teams only; Local teams are never in Firestore. |
| `get_lineup` | `teamId` | `teams/{t}/roster/data` (written by the controlling admin, watched by members) | `onField` (name, status, `cell` 1-16 row-major on the 4x4 Field View grid with `row`/`col`, `secondsOnTimer`), `bench` (all bench players, whatever their name; `defaultName: true` marks "#NN Player"), named `inactive` players, `unusedSlots` (count of inactive default-named slots), and `game` (`phase` from `currentHalf`, `timerRunning`, `matchRemainingSeconds`, score us/them, `rotationCount`, `controlledBy` display name, `lastModifiedUtc`). No uids. |

Not exposed: `sessions` (game reports), `logs`, `invite_codes`, `activeControllers` and club admin data. These are candidates for later phases. Sessions are past games, not fixtures.

## Write tools (scope `turftimer.write`)
All writes go to Firestore **as the signed-in user** (their Firebase ID token over REST; single-write `:commit` with an `updateMask` and a `currentDocument` precondition), so the live rules still decide. No Admin SDK / service-account write ever touches team data. The server additionally enforces the app's roles (rules alone let any member write `roster/data`).

| Tool | Who | Args | Firestore write (app shape) |
|---|---|---|---|
| `post_chat_message` | any member | `teamId`, `text` (≤500 after trim), `replyToMessageId?` | POST `teams/{t}/messages` (auto id): `text`, `userId` = token uid, `senderName` = `members/{uid}.displayName` (≤40, "Someone" if blank), `timestamp` (timestampValue) — no `sentVia` field (Andrew, 7 Dec 2026: posts look like the user's own); reply adds `replyToMessageId`, `replyToText` (≤120) and `replyToSenderName` (≤40) copied from the real message. Creates trigger the usual `sendChatNotification` push. |
| `update_kit` | admin | `teamId`, any of `arrive`, `warmUp`, `game`, `departure`, `nonPlaying`, `specialEvent` (≤1000; `""` clears) | `teams/{t}/details/kit`: given fields + `lastModifiedUtc` (timestamp), `updatedByUid`, `editedVia`, `editedViaAtUtc` |
| `update_duties` | admin | `teamId`, any of `officer`, `canteen`, `groundsSetup`, `groundsPackup`, `other` | `teams/{t}/details/duties`: same pattern |
| `update_next_fixture` | admin | `teamId`, any of `matchDate` (YYYY-MM-DD), `matchTime`/`arriveTime` (HH:mm -> stored `HH:mm:ss` like .NET `TimeSpan`), `locationName` (≤120), `latitude`/`longitude` (decimal strings), `mapsLink` (https) | `teams/{t}/details/location`: given fields + `schemaVersion: 1`, `lastModifiedUtc`, `updatedByUid`, `updatedByDisplayName`, `editedVia`, `editedViaAtUtc` (a new doc gets every field, empty strings) |
| `update_roster` | admin | `teamId`, `changes[1..16]` of `{ player (name or slot number / "#4"), newName? (≤40), status? field/goalie/bench/inactive, cell? 1-16 }` | `teams/{t}/roster/data`: whole `players[]` (order and other per-player fields kept), `lastModifiedUtc`, `lastModified`, `editedVia`, `editedViaAtUtc`, and `nextFieldSlotIds`/`nextBenchSlotIds` only when a moved player was queued (set to 0). Never touches timers, scores or controller fields. Also bumps `metadata/info.lastActivityUtc` like the app. On a brand-new team with `players: []`, initialises the app's 16 default bench slots (`#01 Player`…`#16 Player`) and then applies the changes (use slot numbers to name players). |
| `create_club` | any signed-in user (they become club **Owner**) | `clubName` (≤80), `displayName?` (2–40; falls back to a name already on one of their teams) | Same as the app's `CreateClubWithTeamAsync` club half: `clubs/{clubId}/metadata/info` (`clubName`, `createdBy`, `createdAt`, `isActive`), `clubs/{clubId}/secrets/info` (`ownerRecoveryCodeHash`), and `clubs/{clubId}/members/{uid}` (`role: "owner"`, `displayName`, `addedAt`). `clubId` is `club-{slug}-{6 char}` like `GenerateTeamId("club", clubName)`. Returns `clubId` and the plaintext **Club Owner Recovery Code** (save it; it is not stored in the clear and is not shown again). Does not auto-create a first team — use `create_team` with this `clubId`. |
| `create_team` | any signed-in user for a standalone team; club **Owner or Club Admin** when `clubId` is set | `name` (nickname, or team name under a club, ≤80), `clubId?`, `displayName?`, `creatorEmail?`, `players?` (1–16 names) | Same as `CreateNicknameTeamAsync` / `CreateTeamUnderClubAsync`, in the same order: `teams/{id}/metadata/info` (teamName, createdBy, kind, isActive, createdAt, lastActivityUtc; plus clubId/clubName when clubbed — no invite or recovery secrets), `teams/{id}/secrets/info` (inviteCode, adminCodeHash, creatorEmail), `teams/{id}/members/{uid}` (`role: "admin"`, `displayName`, `uid` — this is how Select Team finds it), `teams/{id}/roster/data` (`version: 2`, `players: []`, or a full 16-slot bench roster if `players` is passed), then `invite_codes/{compact}` and `teams/{id}/public/invite` (non-fatal, same payload as the app). Team ids: `{slug}-{6 char}` or `{team}-{club}-{6 char}`. Returns `teamId`, `inviteCode` (members join with this) and the plaintext **Team Owner Recovery Code**. The app can also store `ageGroup`, `season` and `maxAgeOn1Jan` on club teams at create (or later in Team Admin); the MCP `create_team` tool does not set those yet — set them in the app if you will assign club players. |

**Spreadsheet workflow (club manager with many teams):** `create_club` once with the club name, then `create_team` with that `clubId` and each team's name (optionally `players`) for every row of the sheet, then `update_kit` / `update_duties` / `update_next_fixture` as needed. For a standalone team, omit `clubId` and pass `name` as the nickname. The new teams show up under Select Team in the app for the creator as admin (pull to refresh). The app's *managed club* picker discovers clubs from the signed-in user's teams and confirms owner/admin over REST, so a club created here appears there once those teams have synced (pull to refresh on Select Team if needed). Adding further teams from the assistant with `clubId` still works the same way. There is no email of the recovery codes (the app's optional reminder is a Cloud Function we do not call) — the assistant must show them to the user.

- **Lineup rules = the app's** (`GameViewModel.SetPlayerPosition` / `PlaceOrSwapOnFieldCell`): one goalie (the old goalie goes to the bench); leaving Field clears the cell; field->occupied cell swaps cells; bench/goalie->occupied cell sends the occupant to the bench; `field` without a cell keeps the current cell or takes the first free one.
- **Game guard:** `update_roster` is refused while `controllerUid` is set (an admin's phone is running the game and saves every ~2 s) or `timerRunning` is true. The app's free co-admins and members apply the newer snapshot (newer `lastModifiedUtc`).
- **Lost updates:** every write carries the `updateTime` it read (or `exists:false` for a new doc); if the app saved in between, Firestore rejects it and the tool says "changed at the same moment ... retry".
- **Provenance:** `editedVia` stays after a later app save (the app's updateMask doesn't touch it), so "last edit was by an assistant" = `editedViaAtUtc == lastModifiedUtc`.
- **Limits:** per uid per instance: writes 20 burst / 1 per 5 s; chat 5 burst / 1 per 30 s (`WRITE_RATE_*`, `CHAT_RATE_*`); **create_club + standalone create_team: 20 per UTC day** (`CREATE_DAILY_CAP`); **teams created under a club you Own or Admin: 60 per UTC day** (`CLUB_TEAM_DAILY_CAP`). All in-memory per instance, same as the other write limits. Audit lines carry `write: true`, never message text or recovery codes.
- **App caveats:** chat shows assistant posts as normal messages from the user (no "via AI" tag; provenance is the server-only activity log). Members' phones that are already showing a live mirror don't redraw for a cell-only move (the app's `RosterLayoutChanged` ignores `fieldCell`) until the next real change or reopening the Game screen.

## Role parity (phase 1, Dec 2026)

The AI does what the signed-in user can do in the app, by role (to-do item 8 club admin design). Every tool asks `src/permissions.ts` (`resolveAccess`), which reads the caller's team member doc, the team metadata (`clubId`, `teamAdminCount`) and their club role (owner = club `metadata.createdBy`, else `clubs/{c}/members/{uid}.role`). The rules still decide every request (user's own ID token); this layer refuses what the app refuses even where the rules are looser.

| Tool | Team member | Team admin (incl. coach) | Club Owner / Club Admin, full control (no other team admin) | Club Owner / Club Admin, team has another team admin |
|---|---|---|---|---|
| get_kit, get_duties, get_fixtures, get_roster, get_lineup, get_changes_since, list_team_members | yes | yes | yes | yes |
| get_messages_since, post_chat_message | yes | yes | only if a team member | only if a team member |
| update_kit, update_duties, update_next_fixture | no | yes | yes | yes |
| update_roster (never while a game controller / clock runs) | no | yes | yes (players/version/lastModified keys only, as rules `rosterKeysNoGame`) | no |
| list_club_teams | — | — | yes | yes |
| create_team with clubId | — | — | yes (60/day) | yes (60/day) |

`list_clubs` and `list_teams` work for everyone (own clubs / teams). Running a game, club admin invites, removing a team admin, deletes, member/role changes, club players, stats and reports stay out of the AI in phase 1. A nickname-team creator who is no longer a member gets nothing (the rules don't let them read Details either).

Club teams created through the AI get **no Team Owner Recovery Code** (none returned, no `adminCodeHash` stored): the club Owner can always take a club team back in the app. Standalone teams and clubs still return their recovery code. Club member docs written by `create_club` now carry `uid` so `list_clubs` finds the club.

**Activity log:** every write tool call (allowed or refused; not read-only-scope refusals) writes one document to `mcp_audit` with the Admin SDK (server-only, like the other `mcp_*` collections; no rules change): `at, uid, tool, client, ok, error, teamId, clubId, access` (the role used, e.g. "club admin, Details only (team has a team admin)"), `summary` lines, `changes` before/after for Details, `ids` of created things, `expiresAt` + `ttl` (400 days, `ACTIVITY_RETENTION_DAYS`). Never chat text, tokens, recovery or invite codes. Needs a Firestore TTL policy on `mcp_audit.ttl` (see deploy).

**App:** chat posts from the AI look like the user's own messages. Andrew reversed the "via AI" tag on 7 December 2026. Provenance is the server-only activity log only.

## Phase 2: club players, multi-team updates, club announcements (Dec 2026)

Andrew refocused phase 2 on 7 December 2026. Bulk team creation was dropped (`create_team` stays one at a time). New tools (server 0.5.0):

| Tool | club Owner / Club Admin | coach (team admin of a club team) | others |
|---|---|---|---|
| list_club_players (name, preferred name, full DOB, age group, status, teams) | yes | yes | no |
| preview_club_player_import → apply_club_player_import (≤ 50 rows per batch) | yes | yes | no |
| assign_club_players / unassign_club_players | teams with no other team admin | their own team(s) | no |
| update_club_player: name, preferred name | yes | yes | no |
| update_club_player: date of birth | yes | no | no |
| set_team_roster_from_club_players (link / clear slots by playerId) | full control teams, never while a game runs | their team, never while a game runs | no |
| update_team_settings (age group, season, team name; club teams) | teams with no other team admin | their team | no |
| preview_multi_team_update → apply_multi_team_update (Kit, Duties or next match) | any club team (Details) | their team | team admins: their teams |
| preview_club_announcement → apply_club_announcement | yes | no | no |
| preview_developer_broadcast → apply_developer_broadcast | yes (developer only) | no | no |

Rules followed (PR #15 answers, `ClubPlayerService`, `ChangePlayerPage`): coaches add players and assign them to their own team; only club admins change dates of birth; archive, merge and delete stay in the app (no deletes through the AI). A full date of birth (YYYY-MM-DD) is required for every new player; preferred name, never jersey number. Age group = `U{age on 1 January + 1}`, born on 1 January counts as already that age; players may play up, never down; Open has no limit; a team needs an age group and season before players can be assigned. Coach access is recorded on the club membership (`coachTeamId`, plus `joinedViaTeamId` if the membership is new) exactly as the app's `GetAccessAsync` does; a read-only connection never writes it.

**Import preview** (dry run) returns, per row: the computed age group, errors (missing / invalid / future DOB, same name and DOB twice in the batch), likely duplicates (the app's exact name guard from `ClubPlayerNames`, plus close spellings, swapped names, or a similar first name with the same surname and birth year ±1), and whether the row's team assignment is allowed (eligibility and who may assign). Default actions: `create`, `use_existing` (one exact match with the same DOB), `needs_decision` (any other match) or `error`. Apply takes the `previewToken` once, re-checks access, re-checks the exact-duplicate guard, and accepts per-row `decisions` (`create`, `use_existing` with a `playerId` from that row's candidates, `skip`). Up to 500 new players per user per day (`CLUB_PLAYER_DAILY_CAP`).

**Preview tokens:** stored in `mcp_plans` (Admin SDK, server-only, deny-all in rules like every `mcp_*` collection), bound to the user and the preview kind, valid 30 minutes (`PLAN_TTL_MINUTES`), taken atomically on apply. The applied result is kept under `{token}_done` for the same time, so a retry returns it and writes nothing. Needs a Firestore TTL policy on `mcp_plans.ttl` (added to `deploy/cloudrun.sh`). An announcement preview holds the message text for up to 30 minutes; the activity log never does.

**Multi-team updates:** choose teams with exactly one of `teamIds`, `clubId` (every team in a club you Own or Admin) or `allMyTeams`. Each team is checked with `permissions.ts` (`canEditDetails`). Apply writes a team only if its doc's `updateTime` still matches the preview, so a coach's later edit is never overwritten (listed as skipped).

**Developer broadcasts:** a pinned card at the top of Chat for all teams, chosen clubs or chosen teams, from TurfTimer itself. Only the TurfTimer developer (custom claim, or uid in `config/developers`) can send; the tools call the `sendBroadcast` Cloud Function with the caller's own ID token and that function re-checks. Preview = the function's dry run (nothing written; returns the team count and the plain text old app versions will show); apply = the real send with the same broadcast id (one token, one send). Needs a read-and-write connection. See docs/chat-broadcasts.md.

**Club announcements:** one text message (≤ 500 characters) to all or chosen team chats in the club, written as the club admin (`userId` = them, `senderName` = their club display name) with `kind: "club_announcement"`, `clubId`, `clubName`. The app shows a "Club announcement · {club}" label and a coloured outline. Post-only: club admins still can't read those chats, and can't edit or delete the message afterwards (a team admin can hide it). Members get the usual chat push (`sendChatNotification` is unchanged).

**Linked roster slots:** `update_roster` refuses to rename a slot with a `playerId` and points to `update_club_player` (Andrew, Q10). Status and pitch moves still work. `set_team_roster_from_club_players` writes the club player's display name ("Name (Preferred)") into the slot, as `GameViewModel.LinkClubPlayer` does; `clear` unassigns the player from the team and resets the slot to "#NN Player", as the app's Clear button does.

### Firestore rules change (in the PR, NOT deployed)

`teams/{teamId}/messages` create gains a second path, `clubAnnouncementOk(teamId)`: the caller is Owner / Club Admin of the team's club (`isClubAdminOfTeam`), keys only `text, userId, senderName, timestamp, kind, clubId, clubName`, `kind == 'club_announcement'`, own uid, text 1–500, `clubId` equal to the team's club, `clubName` ≤ 80, `senderName` ≤ 40, `timestamp` a timestamp. The member path now refuses `kind == 'club_announcement'`, so members can't forge the label. Read, update and delete rules are unchanged. Tests: `firestore-tests/test/club-announcements.test.mjs` (8) and the MCP emulator matrix (`test/phase2.emulator.test.ts`). Until these rules are deployed, `apply_club_announcement` reports "Permission denied by TurfTimer rules" per team and posts nothing.

## Safety
- **Rate limits:** per uid on `/mcp` (60 burst, 1/s), per IP on `/mcp` and on OAuth endpoints (30 burst), per uid on `/link/code`. In-memory per instance (max 2 instances).
- **Audit stub:** one JSON line per tool call (`kind: mcp_audit`, uid, tool, teamId, ok, count, ms); never tokens or message text.
- **Input validation:** `teamId` cannot contain `/`; `since` must be ISO-8601.
- **Authorize page:** `X-Frame-Options: DENY`, CSP `frame-ancestors 'none'`, `no-store`, HTML-escaped client names.
- Raw Firebase ID tokens are rejected on `/mcp` unless `ALLOW_FIREBASE_ID_TOKENS=1` (local dev only).

## Run and test
```
cd mcp-server && npm ci && npm test       # unit tests: read + write tools (including create_club/create_team), scopes, full OAuth flow against fake Firestore
npm run test:emulator                     # write + create tests, the phase 1 role matrix (test/roles.emulator.test.ts) and the phase 2 matrix (test/phase2.emulator.test.ts) on the Firestore emulator with the real firestore.rules (Java 21+, firestore-tests deps installed)
cd firestore-tests && npm ci && npm test  # 28 rules + app-flow tests on the Firestore emulator (Java 21+)
cp deploy/env.example deploy/env.local    # fill in, then: set -a; . deploy/env.local; set +a; npm run build && npm start
```
Deploy: `CONFIRM=deploy FIREBASE_WEB_API_KEY=... ./deploy/cloudrun.sh` (needs approval; see MCP-TESTING.md).
