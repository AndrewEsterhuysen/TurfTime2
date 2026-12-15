# Chat broadcasts

A broadcast is a short card pinned at the top of the Chat page. It can come from TurfTimer itself (the developer),
later from a club, and later still from an advertiser. This document is the plan; **phase 1 (developer broadcasts)
is built in this branch**.

## Decisions (Andrew, Dec 2026)

- One broadcast system with three sender types: `developer` (all users, or chosen clubs/teams), `club` (a club
  admin to chosen teams in their club) and `advertiser` (later).
- Display: a card pinned at the top of Chat. It does not scroll with the messages and is not a blocking overlay.
  It stays until the user closes it, taps its link, or it expires. Closing is remembered on the device, **per team**:
  closing it (X or link tap) in one team's Chat hides it only there; it stays in the other team chats until closed
  in each of them (build 96; build 95 closed it in all teams at once).
- **No constant automated Firestore reads.** No polling and no new listeners. A broadcast reaches the app through
  data it already loads: the server writes it into each target team's existing `messages` collection, which the
  open chat listener (or the initial chat load) already delivers.
- Old app versions must show something readable. They do: a plain chat message from "TurfTimer".

## How it works (phase 1)

```
developer -> sendBroadcast (callable, developer only)  or  scripts/broadcast/send.js  or  MCP preview/apply
          -> server (Admin SDK) writes ONE message per target team: teams/{t}/messages/bc_{broadcastId}
          -> push (optional) from the existing sendChatNotification trigger
          -> app: the chat listener delivers the message; Chat pins it as a card
```

### Data

**Chat message** `teams/{teamId}/messages/bc_{broadcastId}` (server-written; the id makes a re-run idempotent):

| Field | Meaning |
|---|---|
| `kind` | `"broadcast"` |
| `senderType` | `developer` now; `club` and `advertiser` reserved |
| `broadcastId` | id (3-40 chars) |
| `title` (≤ 80), `body` (≤ 400, optional) | card text |
| `link` (https only, optional), `linkLabel` (≤ 30) | the card's button |
| `expiresAt` | timestamp; default 30 days, max 180 |
| `sponsored` | `false` now. `true` shows a "Sponsored" label (ads) |
| `notify` | whether the push was wanted (read by `sendChatNotification`) |
| `text` | **fallback for old versions**: `"📣 title" + body + link`, ≤ 500 chars |
| `userId` / `senderName` | `turftimer` / `TurfTimer` (not a member, so nobody's own message) |
| `timestamp` | send time |

**Broadcast record** `broadcasts/{broadcastId}` (server-only; rules deny clients): title, body, link, expiry, target,
`createdBy`, `status` (sending, sent, partial), `teamsTargeted`, `written`, `alreadyThere`, `failed`.

**Developer list** `config/developers` = `{ uids: [...] }` (server-only), or the custom claim `developer: true`.

### Rules

- Members and team admins can only create plain messages: `kind` must be empty and none of the card keys
  (`senderType, broadcastId, title, body, link, linkLabel, expiresAt, sponsored, notify`) may be present.
  So a broadcast can't be forged, and the old member rule (`kind != club_announcement`) is tightened to `kind == ''`.
- Club announcements keep their own rule (`clubAnnouncementOk`) with fixed keys; unchanged.
- Reading a broadcast uses the normal chat read rule (members of an online team that isn't paused).
- A team admin can soft-delete (hide) a broadcast on their team like any message; nobody can edit its text.
- `broadcasts/*` and `config/*` are server-only.

### Server

- `functions/broadcast.js`: validation, targets, fan-out (pure, shared by the function, the script and the tests).
- `sendBroadcast` callable (us-central1): requires sign-in and the developer check. **Defaults to a dry run**;
  `dryRun:false` sends. Target: `all`, `clubs` (ids) or `teams` (ids).
- `sendChatNotification` (existing): a `broadcast` message with `notify:false` sends no push; otherwise the push reads
  "📣 TurfTimer: {title}". Everything else is unchanged.
- `scripts/broadcast/send.js` (dry run unless `--apply`) and `developers.js` (list/add/remove the developer uids).
- MCP: `preview_developer_broadcast` (the function's dry run, saves a plan) and `apply_developer_broadcast`
  (the real send, same id, once per token). The tools call the function with the caller's own ID token, so the
  developer check is server-side.

### App

- `ChatMessage` gains the card fields; both parsers (SDK snapshot and REST) read them.
- `ChatBroadcasts` / `BroadcastState` (Helpers/ChatBroadcast.cs): pick the newest active, not-closed card from the
  loaded messages; remember it per team on the device so it still shows if it scrolls out of the latest 100
  or appears before the chat loads; remember closed ids per team (newest 100 per team, Preferences key
  `chat_broadcast_closed_team_{teamId}`).
- Chat: the card sits above the pinned-message bar (row 0), with a ✕ close button and the link button.
  Tapping the link opens it in the browser (https only) and also closes the card. Broadcast messages are not
  shown as chat bubbles in the new app.
- Help (Chat topic) has one bullet about the news card. It doesn't mention payments.

## Read/write cost per broadcast

| Item | Cost |
|---|---|
| Client reads added | **0**. No new listener, no polling. The card rides the existing chat listener / initial load |
| Dry run or send to `teams` | 1 read per listed team |
| Send to `all` or `clubs` | 1 scan of team metadata: 1 read per team (projected to 3 fields), plus the 1 read of the master record |
| Writes | 1 message per team + 2 writes on the master record |
| Push | the existing trigger: 1 read of the team's members (+ its name) per team, 1 FCM multicast. `notify:false` skips all of it |
| Per client afterwards | Each device already reading the chat gets the one new document in its listener: 1 document read per active listener, same as one chat message |

Example: 40 online teams, `all`, push on = about 41 reads and 42 writes for the send, and about 80 reads for the pushes.

### Who sees it, and when

- Teams with an open Chat listener: within a second or two.
- Others: the next time they open Chat (initial load of the latest 100 messages).
- Members of a **paused** team (trial lapsed) can't read chat, so they don't get it; those teams are skipped by default.
- **Local-only teams and people with no online team can't be reached.** They have no cloud chat. Reaching them would
  need a different channel (an FCM topic, or a check at app start) and a deliberate read; not in this phase.
- If a team gets more than 100 chat messages after the broadcast, it drops out of the loaded window. The device
  copy keeps showing the card until it is closed or expires, as long as the device saw it once.

## Old app versions

An app without this change doesn't know the `broadcast` kind. It shows the message as an ordinary chat message from
"TurfTimer" with the fallback text (title, body and link as plain text); it can react to it like any message. The
push says "📣 TurfTimer: {title}" for every version. There's no card and no close button for old versions. It's an
ordinary message that scrolls away.

## Phases

1. **Developer broadcasts (this branch):** function, script, MCP tools, rules, app card, tests, Help.
2. **Club broadcasts:** reuse the club announcement path. The club admin (MCP tool or an app screen) writes
   `kind: "club_announcement"` messages that already exist; extend `clubAnnouncementOk` (fixed key list) to allow
   the same optional card keys (`broadcastId, title, body, link, linkLabel, expiresAt`, `senderType: "club"`) so the
   same pinned card shows, labelled "Club announcement · {club}". No new message kind and no new function: the club
   admin already writes with their own token. Old versions already show the labelled bubble.
3. **Advertiser ads:** web portal + Stripe upfront payment, club approval, image and link, contextual only,
   labelled "Sponsored". The same message shape with `senderType: "advertiser"`, `sponsored: true`, plus
   `imageUrl` and a sponsor name. A server function writes the card to the approving club's teams after payment and
   approval. Counters (seen, closed, link taps) are the one thing that needs new client writes: a small callable
   (or a rules-limited write) that increments server-only counters `broadcasts/{id}/stats`, batched so a device
   sends at most one write per card per event. That is a write, not a read, and only for ads. Not built here.

## Not in this phase

- Editing or recalling a sent broadcast (a team admin can hide it on their team).
- Closing a card on all of a user's devices (it is closed per device and per team; syncing would need a write to the user's own doc).
- Migration from build 95: its device-wide dismissal list (`chat_broadcast_closed`) is ignored, so a card closed in
  build 95 shows again in every team until it is closed there or expires. Fine for the test broadcasts.
- Targeting by role (admins only) or by age group.

## Deploy (needs Andrew's OK)

1. `firebase deploy --only firestore:rules --project turf-timer`
2. `firebase deploy --only functions:sendBroadcast,functions:sendChatNotification --project turf-timer`
3. Add the developer uid(s): `node scripts/broadcast/developers.js --project turf-timer add <uid> --apply`
4. Redeploy `turftimer-mcp` (`CONFIRM=deploy ./deploy/cloudrun.sh`) for the MCP tools.
5. App build 95+ to TestFlight / App Store (old versions fall back to the plain message).

Rules and the function must be live before the first send. Send only after a dry run
(`node scripts/broadcast/send.js --project turf-timer --title ... --target all`).
