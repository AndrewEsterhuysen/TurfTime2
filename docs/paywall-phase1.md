# Paywall phase 1: trial, online access and club join code

Product decisions (Andrew, Dec 2026): local teams are always free. Online access is paid per online team
(about A$10/year, no club fee, no refunds). Every online team gets a server-granted 12-month free trial with
no card. Payments (Stripe web checkout) are phase 2, after 1 March 2027.

## Data (server-only, Admin SDK)

| Path / field | Meaning |
|---|---|
| `teams/{t}/metadata/info.onlineSince` | When the team first went online |
| `.trialEndsAt` | Free trial end (onlineSince + trialDays; launch backfill: launch + 365 days) |
| `.paidUntil` | Paid online access (phase 2 webhook, or `scripts/paywall/set-paid-until.js`) |
| `.accessUntil` | max(trialEndsAt, paidUntil). **Present only while enforcement is on.** |
| `.paywallAnnounced` | true on every team while `config/paywall.announced` is on. The app shows the trial note and 30-day heads-up only then |
| `.clubInvite` | Pending club invite `{clubId, clubName, invitedAt, expiresAt}` (one at a time, 7 days) |
| `config/paywall` | `{ enforce: bool (default false), announced: bool (default false), trialDays: int (default 365) }` |
| `club_join_codes/{CODE}` | `{ clubId }` join code index |
| `clubs/{c}/private/teamJoin` | Current team join code for the club |

Rules: clients can't create, change or remove the four entitlement fields, and can't read or write the
three server-only paths. `teamOnline(teamId)` blocks reads, creates and updates of roster, details,
messages, sessions, nominations, logs and activeControllers when `accessUntil` has passed. Deletes,
metadata, members and invites are not blocked. With the switch off there's no `accessUntil`, so nothing is blocked.

## Cloud Functions

- `stampTeamEntitlement` (metadata written): stamps onlineSince/trialEndsAt on new teams; keeps accessUntil in step while enforcing. Ordinary edits return without reads.
- `applyPaywallConfig` (config/paywall written): when `enforce` or `announced` flips, adds or removes accessUntil / paywallAnnounced on every team (one pass; no schedule).
- `getClubJoinCode` (callable): club Owner / Club Admin get or rotate the club's code.
- `joinTeamToClub` (callable): a team Admin of a standalone team previews (`confirm:false`) then moves (`confirm:true`) the team into the club. Members, roster, chat, sessions, stats and the team's own trial/paidUntil stay; the coach stays team Admin and becomes a club member with coachTeamId.
- `inviteTeamToClub` (callable): a club Owner / Club Admin invites a standalone team by team ID or invite code. Nothing moves yet.
- `respondToClubInvite` (callable): a team Admin accepts (same move as the join code) or declines. Invites expire after 7 days.
- `cleanupDormantTeams`: dormancy is 365 days counted from the later of last activity and the end of access (max of trialEndsAt, paidUntil), so a lapsed team's data is kept 12 months after access ends.

## App

Entitlement comes from the team metadata read the app already does when a team opens
(`ClubTeamClubSync.BackfillAsync`), cached in Preferences (`TeamOnlineAccessCache`). No polling or extra listeners.
Admins see "Free trial until …" / "Online access until …" and a heads-up 30 days before enforced access ends,
but only once `config/paywall.announced` is on (server flag, copied to team metadata; no app update).
Members see nothing unless the team is paused (the paused message shows whenever a team is really blocked).
Team Admin Panel shows a pending **Club invite** with Accept / Decline. A paused team doesn't open chat, roster, schedule or nominations
listeners and works locally. Team Admin Panel has "Move this team into a club"; Club admin has "Team join code".

## AI server

`mcp-server/src/permissions.ts` treats a team with a past `accessUntil` as paused and refuses team tools.

## Scripts (dry run unless --apply)

- `scripts/paywall/backfill-trials.js --project <p> --launch YYYY-MM-DD [--days 365]` — use the date the paywall is **announced**; existing teams get 12 months from it
- `scripts/paywall/set-paid-until.js --project <p> --team <id> (--until DATE | --months N | --clear) [--note INV]`
- `scripts/paywall/paywall-config.js --project <p> [--announced on|off] [--enforce on|off] [--trial-days N]`
