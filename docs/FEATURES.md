# Feature catalog (Turf Time)

Canonical list of user-facing capabilities for freemium planning.  
**Policy today:** all listed features are **free** (`IEntitlementService` / free-all returns true for everything).

When adding a capability that might ever be free vs paid, add a row here in the **same PR**.

See also: [`FREEMIUM_RULES.md`](FREEMIUM_RULES.md).

---

## Status legend

| Status | Meaning |
|--------|---------|
| **Free** | Ships free; intended to stay free |
| **Free (candidate paid)** | Free now; may require entitlement later |
| **Planned paid** | Not monetized yet; design as gateable |
| **Not shipped** | Not in product yet |

---

## Catalog

| Feature id | Description | Status today | Notes |
|------------|-------------|--------------|--------|
| `LocalGame` | Match timer, rotation, on-field play | Free | Never gate |
| `RotationBasis` | Options: Sequential / Time Based / Position Based / Manual (Bench→Field pair seed; Field→Bench = live sub) | Free | Device Preference `game.rotationBasis` (default Time Based); Manual keeps countdown reminder; never gate |
| `InformationText` | Options: show/hide Game-tab instructional tips (yellow rotation-basis line today; more tips later) | Free | Preference `game.informationText` (default on); never gate |
| `EnableTeamView` | Options: include legacy Team (roster list) in View cycle | Free | Preference `game.enableTeamView` (**default off**); Field ↔ Rotation only when off; list UI retained in binary; never gate |
| `FieldView` | Game tab Field View (pitch + right-gutter Bench + Absent strip behind goalie) | Free | **Default** Game View; View cycles Field ↔ Rotation (Team list optional via Enable Team View); view-only stays on Field; Absent stays visible during match; never gate |
| `FieldViewPlacement` | Interactive Field View: 4×4 pitch cells; Setup tap-place/rename; live: Bench taps = rotation queue, Field arm→Bench (token=direct sub, area=FIFO), Absent→Bench for late arrivals (no live Field→Absent) | Free | Tokens show discreet `MM:SS` under initials (Field/Goalie/Bench; Absent name-only); reuses `SetPlayerPosition` / live substitute helpers / `SwapPlayerRoles`; never gate |
| `LocalReports` | Reports from on-device session history | Free | Never gate |
| `LocalTeams` | Create/edit teams stored on device | Free | Never gate |
| `QrTeamShare` | Share/import team via QR (device-to-device) | Free | Offline-friendly; keep free |
| `GoalScorerAssistSelect` | Select scorer/assist for reports | Free | Report (on-screen + email) shows a Goals section (goal list with game time, scorer, assist; per-player goals/assists) when the option was on for that match (`GameSession.ScorerAssistEnabled`, or inferred from scorer data for older sessions) |
| `CloudTeamSync` | Sync roster/team state via Firebase/Firestore | Free (candidate paid) | **UI unlocked 2026-07-16**; gate at create/enable-sync + service write later |
| `CloudSessionArchive` | Cloud-backed session history (full sessionJson incl. scorer/assist) | Free (candidate paid) | **Enabled** for `team_mode=shared` |
| `MultiDeviceAdmin` | Admin role, multi-device team administration | Free (candidate paid) | **UI unlocked** (create/join/rejoin) |
| `PushTeamAlerts` | FCM / push for team events | Free (candidate paid) | Use no-op when disabled |
| `CloudTeamJoin` | Join existing cloud team | Free (candidate paid) | **UI unlocked** |
| `CloudClubs` | First-class clubs with opaque `clubId`; Owner elevates Club Admins; Admins create teams under club; nickname teams stay standalone | Free (candidate paid) | No public club directory; team invite lookup carries club+team; greenfield (wipe old teams) |
| `CloudLocationShare` | Location under Details tab (match venue / GPS) for shared teams | Free (candidate paid) | **Details tab unlocked** for shared mode; Location is a Details submenu |
| `CloudMatchSchedule` | Sync match date/time/arrive/venue for shared teams (`teams/{id}/details/location`) + live watch | Free (candidate paid) | Admin writes; members watch; local Preferences mirror; status/updated UI on Location page |
| `CloudOnlineAccess` | Per-online-team online access: 12-month server trial, paidUntil, paused teams work locally (docs/paywall-phase1.md) | Paid per online team (phase 1: trial only, enforcement off) | Server-controlled switch config/paywall; rules + AI server check accessUntil |
| `CloudClubJoinCode` | Move a standalone online team into a club with the club's team join code, or by a club admin invite that the team admin accepts (both sides consent) | Free | Callables getClubJoinCode / joinTeamToClub |
| `MatchReminders` | Local match reminders (day before / morning / leave before arrive) from Location schedule + Settings → Options | Free | Device-local notifications; reschedule on schedule sync + option changes; not system Clock alarms |
| `TeamChat` | Chat tab for shared teams | Free (candidate paid) | **Tab unlocked** for shared mode. Identity: user-entered **display name** stored on `teams/{{id}}/members/{{uid}}.displayName` + local `user_name`; messages denormalize `senderName` for UI/push |
| `TeamKit` | Kit under Details (arrive / warm-up / game / departure / non-playing / special event) | Free | Admin edit; members view-only; team-scoped Preferences (same pattern as Location) |
| `TeamDuties` | Match-day duties under Details (duty officer, canteen, grounds setup/pack-up, other) | Free | Admin edit; members view-only; team-scoped Preferences |
| `MembershipSecurity` | Joining a team requires a valid invite code on the member write; admin recovery must present a matching hash against `secrets/info` (no metadata fallback); club membership is owner-on-create or via a club-team join; `clubId` is immutable after create; invite/recovery secrets live at `teams/{t}/secrets/info` and `clubs/{c}/secrets/info` (admin/owner only); the join invite is also at `teams/{t}/secrets/invite` so any team member can share it (new joiners always become Members). Team/club metadata must not contain secrets. Member share needs 3.9.1 (77) and the member-readable invite rules. | Free | See docs/membership-security.md. Item 10. |
| `ClubPlayerList` | Club-level player list under Details → Club players: search and add, assign to roster slots, archive/delete (owners/admins), and a Stats view (matches, field time as m:ss, goals, assists, POTM, filterable by season). | Free (candidate paid) | Club teams only; club owners/admins and coaches (Admins of a club team). Part of a future club subscription (docs/club-players-spec.md decision 13). Slice 3: per-match stats from new games only (no backfill). Index and migration to follow. Borrow was dropped. |
| `ClubAdminRole` | Club admin user level (item 8, final rules 25 Nov 2026). Only the club owner grants or removes it (promote a member or a single-use invite up to 7 days). On a club team with no other team admin, club admins have full control (roster, members, roles, settings, invite, delete team). When another team admin exists they read everything except chat and edit only Details (fixtures, location, kit, duties). Never run a game unless also a team admin. Settings → Club admin. | Free (candidate paid) | Owner way back in: the club Owner (not club admins) can remove a club-team Admin at any time (logged to `clubs/{c}/auditLog`). Rules use server-maintained `metadata/info.teamAdminCount` (Function `syncTeamAdminCount`); club team deletes cascade via `deleteClubTeamTree`. Needs build 78. Audit log and MCP club scoping are later steps. |
| `TeamNominations` | Player of the match nominations on shared teams | Not shipped | Spec `docs/nominations-spec.md`. Per-team Admin switch (Settings → Options, default ON) at `teams/{id}/details/settings`. When off: hide the Details Nominations tile only, suppress the post-match reminder, hide the Reports nominations button and POTM report section. Post-match popup is a later-at-home reminder, not a nominate-now prompt. Local teams disabled. |

---

## Adding a feature

1. Choose a stable `FeatureId` (PascalCase, no spaces).  
2. Add a row with status.  
3. If code has a `Feature` enum, add the same id there.  
4. Call sites that perform the capability should eventually go through `IEntitlementService.IsEnabled(...)`.  
5. Cloud entry points should use a single access helper (future paywall).

---

## Monetization intent (not active)

When adoption supports paid tiers, **default plan**:

- Keep pure local play, local reports, and QR share **free**.  
- Consider entitlements for **cloud sync, multi-device admin, push, cloud archives**.  
- Prefer **additive** paid value; do not gut free experience.

Exact pricing and IAP vs subscription are product decisions; architecture only requires feature ids + entitlement checks.
