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
| `config/paywall` | `{ enforce: bool (default false), trialDays: int (default 365) }` |
| `club_join_codes/{CODE}` | `{ clubId }` join code index |
| `clubs/{c}/private/teamJoin` | Current team join code for the club |

Rules: clients can't create, change or remove the four entitlement fields, and can't read or write the
three server-only paths. `teamOnline(teamId)` blocks reads, creates and updates of roster, details,
messages, sessions, nominations, logs and activeControllers when `accessUntil` has passed. Deletes,
metadata, members and invites are not blocked. With the switch off there's no `accessUntil`, so nothing is blocked.

## Cloud Functions

- `stampTeamEntitlement` (metadata written): stamps onlineSince/trialEndsAt on new teams; keeps accessUntil in step while enforcing. Ordinary edits return without reads.
- `applyPaywallConfig` (config/paywall written): when `enforce` flips, adds or removes accessUntil on every team (one pass; no schedule).
- `getClubJoinCode` (callable): club Owner / Club Admin get or rotate the club's code.
- `joinTeamToClub` (callable): a team Admin of a standalone team previews (`confirm:false`) then moves (`confirm:true`) the team into the club. Members, roster, chat, sessions, stats and the team's own trial/paidUntil stay; the coach stays team Admin and becomes a club member with coachTeamId.
- `cleanupDormantTeams`: a paused team's dormancy clock starts when its access ends, so its data is kept for a year after that.

## App

Entitlement comes from the team metadata read the app already does when a team opens
(`ClubTeamClubSync.BackfillAsync`), cached in Preferences (`TeamOnlineAccessCache`). No polling or extra listeners.
Admins see "Free trial until …" / "Online access until …" and a heads-up 30 days before enforced access ends.
Members see nothing unless the team is paused. A paused team doesn't open chat, roster, schedule or nominations
listeners and works locally. Team Admin Panel has "Move this team into a club"; Club admin has "Team join code".

## AI server

`mcp-server/src/permissions.ts` treats a team with a past `accessUntil` as paused and refuses team tools.

## Scripts (dry run unless --apply)

- `scripts/paywall/backfill-trials.js --project <p> --launch YYYY-MM-DD [--days 365]`
- `scripts/paywall/set-paid-until.js --project <p> --team <id> (--until DATE | --months N | --clear) [--note INV]`
- `scripts/paywall/paywall-config.js --project <p> [--enforce on|off] [--trial-days N]`
