# Polls: design spec

Status: **design only, no app code.** Branch `feature/attendance-rsvp`, draft PR #41, based on `fix/report-polish` (draft PR #40).
Nothing here is built, deployed or merged. This replaces the earlier attendance/RSVP spec (`specs/attendance-rsvp.md`).

## 0. Product direction (Andrew, 16 Dec 2026)

> "a stand-alone polling feature where the results are displayed only and do not affect the team roster. The question
> for the poll is open and flexible, e.g., who is attending training? Who is available for extra game on Sat? Those
> questions will be accompanied by the team list with Yes/No/Maybe. So the user initiating the poll can attach the
> team sheet with selectable answers to the poll. But then they can also initiate a general poll, e.g., Are we meeting
> for a team lunch after? Y/N Do you want a team water bottle? Y/N., with poll results displayed. So in effect it is a
> separate Poll feature which does not change any of the team data."

Decisions carried over from the attendance discussion (15 Dec 2026), applied to team-sheet polls:

- A poll shows as a pinned card at the top of team Chat, the same as broadcasts, and creating a poll sends a push.
- Team-sheet polls are answered per player: Yes, No or Maybe. Members pick the player(s) from the attached team
  sheet. Nothing is set up first.
- Each player answer stores and shows **the name of the person who answered**. If several people (mum, dad,
  grandparents) answer for the same child, the **latest** answer and that person's name are shown.
- There is **no fixed parent-to-player link**. After a user has answered, the card shows "their" player(s) first for
  one-tap answers. The user can **expand the card to see the whole team sheet** and change picks or add other players
  (for example a friend's child visiting). The remembered players are a soft per-user preference.

What changed from the attendance spec: **results are display-only.** Polls never change the roster, Field View
availability, nominations or any other team data. The creator writes a free-text question, and there are two kinds of poll.

## 1. What exists today (names used below)

| Area | Where | Notes for Polls |
|---|---|---|
| Chat page | `Pages/ChatPage.xaml(.cs)` | Row 0 holds the broadcast card (`BroadcastCard`) then the pinned message. `OnAppearing` starts the chat; `OnDisappearing` calls `_subscription.Clear()`, so the chat listener only runs while Chat is on screen. |
| Broadcast card | `Helpers/ChatBroadcast.cs` (`ChatBroadcasts`, `BroadcastState`), `Helpers/PreferencesBroadcastStore.cs`, `docs/chat-broadcasts.md` | Card delivered as a chat message (`kind: "broadcast"`) through the listener Chat already has. Closed state is remembered per team on the device. No extra reads. |
| Chat service | `Services/IChatService.cs`, `Services/ChatService.cs` | `SubscribeAsync` listens to the latest 100 messages (`LimitedToLast(100)`). `LoadMemberDisplayNamesAsync` reads the members list. |
| Push | `functions/index.js` `sendChatNotification` (on message created) | Reads the team's `members`, collects `fcmTokens`, skips the sender, sends one FCM multicast. Broadcast with `notify:false` sends nothing. Data `type: 'chat_message'`; tapping opens that team's Chat. |
| Client push handling | `Services/FcmService.cs` | Tokens are stored on `teams/{teamId}/members/{uid}.fcmTokens`. |
| Roster | `teams/{teamId}/roster/data`, `Models/RosterSnapshot.cs` (`PlayerSnapshot`: `SlotId` 1–16, `Name`, `PlayerId` for club players), `Models/Player.cs`, `Services/CloudRosterService.cs` | Players have no accounts. `SlotId` is the key the app uses. Polls only **read** the roster to build the team sheet. |
| Team settings | `teams/{teamId}/details/settings`, `Helpers/TeamNominationsOptions.cs` (`nominationsEnabled`) | Admin write, member read. A natural place for a "members may create polls" setting. |
| Schedule | `teams/{teamId}/details/location`, `Models/MatchSchedule.cs` | Optional source to pre-fill the date/time context. |
| Local reminders | `Services/MatchReminderService.cs`, `Helpers/MatchReminderPlanner.cs` | Local notifications on the device (Plugin.LocalNotification). No server reads. |
| Display name | `Helpers/UserDisplayName.cs`, `members/{uid}.displayName` | The name shown in Chat; reused as the answerer's name. |
| Entitlement | `teamOnline()` in `firestore.rules`, `Helpers/TeamOnlineAccessCache.cs`, `docs/paywall-phase1.md` | A paused team can't read or write cloud data. Local teams (`local_` prefix) have no cloud chat. |
| Reports | `Pages/ReportsPage.xaml(.cs)`, `Helpers/MatchReportPlayers.cs` (`EmailSubject` = "Turf Timer Match Report") | Game picker, View, HTML email, Report attachment; HTML with green header, summary tiles and tables. Polls get the same format (§12.6). |
| Rules tests | `firestore-tests/test/*.mjs` (emulator) | Existing suites for chat, broadcasts, nominations, paywall. |
| Team delete | `CloudTeamService.DeleteTeamAsOwner` (explicit cleanup of session subcollections); `deleteClubTeamTree` in `functions/index.js` | New collections must be cleaned up too. |
| Usage meter | `Services/FirestoreUsageMeter.cs` | Useful to confirm no listeners stay open. |

## 2. Poll kinds

| | (a) Team-sheet poll | (b) General poll |
|---|---|---|
| Question (free text) | e.g. "Who is attending training?", "Who is available for extra game on Sat?" | e.g. "Are we meeting for a team lunch after?", "Do you want a team water bottle?" |
| Attached | The team sheet (roster snapshot) | Nothing |
| Answer | Per player: **Yes / No / Maybe** | Per member: **Yes / No** by default; creator may allow **Maybe** |
| Who answers for whom | Any member may answer for any player; latest answer wins | One vote per member, for themselves |
| Shown per entry | Player, latest answer, answerer's name, time | Counts, and who voted what |

Custom answer options (e.g. "Pizza / Burgers / Salad") are a **later extension only**.

## 3. User stories

**Creator (team Admin by default)**
1. As a creator I write a question, choose "Attach team sheet" or "General poll", optionally add a date/time context,
   a deadline and a note, and send it. Everyone gets a push.
2. As a creator I can see results: counts, a list grouped by answer, who answered, and (team sheet) which players
   have no answer yet.
3. As a creator I can send a reminder push, reopen or delete my poll.
3a. As the creator (or a team admin) I can **close the poll at any time**, for example once I have enough
    answers, even before the deadline. Members then can't answer any more, the result is logged straight away, and the
    deadline task is cancelled.
4. As a creator I can answer on someone's behalf in a team-sheet poll (for example a parent who phoned).

**Member**
5. As a member I see the poll as a pinned card at the top of team Chat and get a push.
6. Team sheet: I answer for my child by expanding the card, tapping the child and choosing Yes, No or Maybe.
7. Team sheet: next time, the card shows my child first, so I answer with one tap.
8. Team sheet: I can expand the card to answer for someone else too (a friend's child visiting).
9. Team sheet: I see who answered for each player, so I know if the other parent already replied.
10. General poll: I tap Yes or No (or Maybe) once; tapping another option changes my vote.
11. As a member I can change my answer until the deadline or until the poll is closed.

## 4. UI flow

### 4.1 Pinned card in Chat

The card sits in Chat row 0, **under the broadcast card** and above the pinned message. If several polls are open,
show the newest open one and a "2 more" link that expands to list them.

**Team-sheet poll, collapsed, first time (no remembered players):**
```
POLL · Team sheet · Coach Andrew
Who is attending training?
Thu 18 Dec, 5:00 pm · Answer by Wed 17 Dec, 8:00 pm
[ Choose players ▾ ]          ✔ 6   ✖ 2   ? 1   – 4
```

**Team-sheet poll, collapsed, with remembered players:**
```
POLL · Team sheet · Coach Andrew
Who is available for extra game on Sat?
Sat 20 Dec, 9:00 am
Lily      [ Yes ✔ ] [ No ] [ Maybe ]     Yes · answered by Sarah, Wed 3:10 pm
Noah      [ Yes ] [ No ✖ ] [ Maybe ]     No · answered by Dad Mike, Thu 9:02 am
[ All players (12) ▾ ]        ✔ 7   ✖ 3   ? 0   – 2
```
- Each remembered player gets its own Yes / No / Maybe row. One tap answers.
- Under each player: the **latest** answer and the name of the person who gave it.
- Tapping the already-selected answer again does nothing (no write).

**Team-sheet poll, expanded ("All players" / "Choose players"):**
```
Lily        [ Yes ✔ ] [ No ] [ Maybe ]   Yes · Sarah
Noah        [ Yes ] [ No ✖ ] [ Maybe ]   No · Dad Mike
Ava         [ Yes ] [ No ] [ Maybe ✔ ]   Maybe · Gran Jo
Ben         [ Yes ] [ No ] [ Maybe ]     –
… whole team sheet (skipping unnamed default "#NN Player" slots)
[ Show fewer ▴ ]     [ Results ]
Creator/Admin: [ Close poll ]
```
- Remembered players are listed first, then the rest in team-sheet order.
- Answering for a player in the expanded list adds that player to this user's remembered list.
- A small "✕" next to a remembered player removes it from the remembered list only (no answer changes).

**General poll:**
```
POLL · Coach Andrew
Are we meeting for a team lunch after?
[ Yes ✔ ]  [ No ]
Yes 8 · No 3          [ Results ]
Creator/Admin: [ Close poll ]
```
- One tap votes; the chosen option is highlighted. Tapping another option changes the vote (one write).
- Counts are visible on the card to everyone (see open question 4 on hiding results until voting).

**Closing early (creator or team admin, any time):** while a poll is open, the creator and team admins see a
**Close poll** button on the card (both kinds, collapsed and expanded) and on the results view. Tapping it asks
"Close this poll now? Members won't be able to answer any more." with **Close** / **Cancel**. On confirm the app sets
`status: 'closed'`, `closedAt` and `closedReason: 'manual'` (one write). The server then logs the final result
straight away (§12.4) and deletes the deadline task (§12.4a). Members see "Closed" on the card; answers stay visible.
The creator or an admin can **Reopen** it later from the results view.

**Closed / past deadline:** buttons are disabled, the card says "Closed", results stay visible. The card stays until
7 days after creation (or after the context date, if later), or until it is deleted. A member can hide it on
their own device, even before answering (remembered per team on the device, like broadcast closing). Hidden
polls appear in a slim "📊 N hidden polls · Show" bar at the top of Chat; Show brings them back (no extra reads).

**Create entry point:** a "New poll" button in the Chat header (or in the card area), shown to whoever may create
polls (§6).

### 4.2 Create poll (`Pages/PollCreatePage`, new)

- Question (required, free text, ≤ 140).
- Kind: **Attach team sheet** or **General poll**.
- General poll only: options **Yes / No** (default) or **Yes / No / Maybe**.
- Optional: date/time context (a "Use next match" shortcut can fill it from Details → Location), deadline, note (≤ 300).
- Team sheet: taken from the roster the app already has loaded (`ICloudRosterService`); preview shown; unnamed
  default slots left out.
- Send = one poll document plus one chat pointer message, in one batch.

### 4.3 Results (`Pages/PollResultsPage`, new)

- Header: question, kind, context date, creator, status, counts.
- **Team sheet:** grouped lists Yes / No / Maybe / No answer. Each row: player, "answered by {name}", time. Tap a
  row to see the short history (last 5 changes, phase 2).
- **General poll:** grouped lists Yes / No (/ Maybe). Each row: member display name, time.
- Creator/admin buttons: **Remind** (§8), **Close poll** (with the confirm above, any time while open), **Reopen**
  (when closed), **Delete**.
- Reads the poll document once when opened and listens to it only while the page is on screen.

## 5. Firestore data model

### 5.1 Poll document: `teams/{teamId}/polls/{pollId}` (one per poll, holds all answers)

Team-sheet poll:
```json
{
  "schemaVersion": 1,
  "kind": "teamSheet",
  "question": "Who is attending training?",
  "note": "Bring boots",
  "contextAt": "2026-12-18T06:00:00Z",
  "closesAt": "2026-12-17T09:00:00Z",
  "options": ["yes", "no", "maybe"],
  "status": "open",
  "createdByUid": "ADM…",
  "createdByName": "Coach Andrew",
  "createdAt": "<server time>",
  "updatedAt": "<server time>",
  "closedAt": null,
  "closedReason": null,
  "closeTaskName": "projects/turf-timer/locations/us-central1/queues/poll-deadlines/tasks/poll-…",
  "closeTaskFor": "2026-12-17T09:00:00Z",
  "closeTaskState": "scheduled",
  "messageId": "poll_k3Jd…",
  "reminderCount": 0,
  "lastReminderAt": null,
  "roster": [
    { "key": "s3", "slotId": 3, "playerId": "cp_91…", "name": "Lily" },
    { "key": "s5", "slotId": 5, "playerId": "",       "name": "Noah" }
  ],
  "answers": {
    "s3": { "answer": "yes", "byUid": "U1…", "byName": "Sarah",    "at": "<server time>" },
    "s5": { "answer": "no",  "byUid": "U2…", "byName": "Dad Mike", "at": "<server time>" }
  },
  "history": {
    "s3": [
      { "answer": "maybe", "byUid": "U9…", "byName": "Gran Jo", "at": "<time>" },
      { "answer": "yes",   "byUid": "U1…", "byName": "Sarah",   "at": "<time>" }
    ]
  }
}
```

General poll:
```json
{
  "schemaVersion": 1,
  "kind": "general",
  "question": "Are we meeting for a team lunch after?",
  "options": ["yes", "no"],
  "status": "open",
  "createdByUid": "ADM…",
  "createdByName": "Coach Andrew",
  "createdAt": "<server time>",
  "updatedAt": "<server time>",
  "messageId": "poll_p8Qa…",
  "reminderCount": 0,
  "votes": {
    "U1…": { "answer": "yes", "name": "Sarah",    "at": "<server time>" },
    "U2…": { "answer": "no",  "name": "Dad Mike", "at": "<server time>" }
  }
}
```

- **Team-sheet player key:** `"s" + SlotId`. `answers[key]` is always the **latest** answer with the latest
  responder. `history[key]` keeps the last 5 entries (phase 2).
- **General poll vote key:** the member's uid, so one vote per member is naturally enforced; a new vote overwrites.
- `closedReason`: `manual` or `deadline`; set when the poll closes (used by the season log, §12).
- `closeTaskName`, `closeTaskFor`, `closeTaskState` (`scheduled` / `failed`): the Cloud Tasks deadline task (§12.4a).
  Written only by the server.
- Size: a team sheet of 16 with answers and history is well under 20 KB.

### 5.2 Team sheet: snapshot at creation (chosen) vs live roster

**Chosen: snapshot** the roster into `roster` on the poll document when the poll is created.

- The poll is a record of a question asked at a moment. Results stay readable and stable after the roster changes.
- **No extra read:** the results and card never need to load `roster/data` to know the player list.
- It fits "does not change any team data": the poll only copies names once and never writes back.
- Downside: a player added to the roster after the poll was created is not on that poll's team sheet. The creator can
  add players to the snapshot while the poll is open (creator-only edit of `roster`), or create a new poll.

### 5.3 Chat pointer message: `teams/{teamId}/messages/poll_{pollId}`

Written by the creator in the same batch as the poll. It lets the card reach the app **through the chat listener
Chat already opens**, like broadcasts, so finding open polls costs no new reads.

| Field | Meaning |
|---|---|
| `kind` | `"poll"` |
| `pollId`, `pollKind` | the poll doc id; `teamSheet` or `general` |
| `text` | the question; also the **fallback for old app versions**: `"📊 Poll: {question}. Open the latest Turf Timer to answer."` |
| `userId` / `senderName` | the creator's uid and name |
| `timestamp` | send time |

Old versions show it as a normal chat message. New versions hide the bubble and pin the card.

**Reminders** are messages `teams/{teamId}/messages/pollrem_{pollId}_{n}` with `kind: "poll_reminder"`, `pollId`,
and fallback text. They exist only to trigger the push.

### 5.4 Soft remembered players (per user, per team)

Stored **on the device** in Preferences: key `poll_players_{teamId}` = list of `{ key, name }`, newest first, max 6.
Updated whenever the user answers for a player and when they tap "✕". No Firestore reads or writes; per device,
like broadcast closing. Optional later: mirror to `members/{uid}` so it follows the user to a new phone.

### 5.5 Team setting (optional)

`teams/{teamId}/details/settings.membersCanCreatePolls` = `"false"` (default) or `"true"`. When true, any member
may create **general** polls only; team-sheet polls stay creator/Admin-only (open question 1).

## 6. Who can create a poll

Proposal: **team Admins by default** (and club admins with full control of the team, as for other admin actions).
Optional team setting to let any member create **general** polls. Flagged as open question 1.

## 7. Security rules (draft; deploy only with Andrew's OK)

New match block `teams/{teamId}/polls/{pollId}`. Reuse existing helpers: `isTeamMember`, `isTeamAdmin`,
`isTeamOwner`, `clubFullControl`, `canReadTeamData`, `teamOnline`.

```
function pollAdmin(teamId) {
  return isTeamAdmin(teamId) || clubFullControl(teamId);
}

function membersMayCreateGeneral(teamId) {
  let p = /databases/$(database)/documents/teams/$(teamId)/details/settings;
  return exists(p) && get(p).data.get('membersCanCreatePolls', 'false') == 'true';
}

function pollCreateOk(teamId) {
  let d = request.resource.data;
  return d.keys().hasOnly(['schemaVersion','kind','question','note','contextAt','closesAt','options','status',
                           'createdByUid','createdByName','createdAt','updatedAt','closedAt','messageId',
                           'reminderCount','lastReminderAt','roster','answers','history','votes'])
    && d.schemaVersion == 1
    && d.kind in ['teamSheet','general']
    && d.question is string && d.question.size() > 0 && d.question.size() <= 140
    && d.get('note','') is string && d.get('note','').size() <= 300
    && (!('closesAt' in d) || d.closesAt == null || d.closesAt is timestamp)
    && d.status == 'open'
    && d.createdByUid == request.auth.uid
    && d.createdAt == request.time
    && d.get('answers', {}).size() == 0 && d.get('votes', {}).size() == 0
    && (d.kind == 'teamSheet'
          ? (pollAdmin(teamId) && d.roster is list && d.roster.size() <= 16
             && d.options == ['yes','no','maybe'])
          : ((pollAdmin(teamId) || (isTeamMember(teamId) && membersMayCreateGeneral(teamId)))
             && !('roster' in d)
             && (d.options == ['yes','no'] || d.options == ['yes','no','maybe'])));
}

function pollOpen(teamId) {
  return resource.data.status == 'open'
    && (!('closesAt' in resource.data) || resource.data.closesAt == null || request.time <= resource.data.closesAt)
    && teamOnline(teamId);
}

function isPollCreator() {
  return resource.data.createdByUid == request.auth.uid;
}

// ---- team sheet answers ----
function sheetAnswerOk(e) {
  return e is map
    && e.keys().hasOnly(['answer','byUid','byName','at'])
    && e.answer in ['yes','no','maybe']
    && e.byUid == request.auth.uid          // members can only stamp their own name
    && e.byName is string && e.byName.size() <= 40
    && e.at == request.time;                // server time, so "latest" can't be faked
}

// Only keys that are on the snapshot team sheet may be answered.
function sheetKeyOk(k) {
  return k.matches('^s([1-9]|1[0-6])$');    // plus: app only offers snapshot players; see note
}

// Every changed key in answers must be a valid entry stamped by the caller. No loops in rules,
// so check up to 16 changed keys by index.
function changedSheetAnswersOk() {
  let after = request.resource.data.get('answers', {});
  let diff  = after.diff(resource.data.get('answers', {}));
  let ch = diff.affectedKeys().toList();
  return diff.removedKeys().size() == 0
    && ch.size() >= 1 && ch.size() <= 16
    && (ch.size() < 1  || (sheetKeyOk(ch[0])  && sheetAnswerOk(after[ch[0]])))
    && (ch.size() < 2  || (sheetKeyOk(ch[1])  && sheetAnswerOk(after[ch[1]])))
    // … repeat for indexes 2..15 …
    && (ch.size() < 16 || (sheetKeyOk(ch[15]) && sheetAnswerOk(after[ch[15]])));
}

// ---- general votes ----
function voteOk(v, options) {
  return v is map
    && v.keys().hasOnly(['answer','name','at'])
    && v.answer in options
    && v.name is string && v.name.size() <= 40
    && v.at == request.time;
}

function ownVoteOnlyOk() {
  let uid = request.auth.uid;
  let after = request.resource.data.get('votes', {});
  let diff = after.diff(resource.data.get('votes', {}));
  return diff.affectedKeys().hasOnly([uid])          // only my own vote key changes
    && (diff.removedKeys().hasOnly([uid]))           // I may withdraw only my own vote
    && (!(uid in after) || voteOk(after[uid], resource.data.options));
}

match /teams/{teamId}/polls/{pollId} {
  allow read: if canReadTeamData(teamId) && teamOnline(teamId);

  allow create: if teamOnline(teamId) && pollCreateOk(teamId);

  allow update: if teamOnline(teamId) && (
    // Creator or admin: edit question/context/deadline/team sheet, close / reopen, count reminders
    ((pollAdmin(teamId) || (isTeamMember(teamId) && isPollCreator()))
      && request.resource.data.diff(resource.data).affectedKeys()
           .hasOnly(['question','note','contextAt','closesAt','status','closedAt','updatedAt',
                     'reminderCount','lastReminderAt','closedReason','roster','answers','history','votes'])
      && request.resource.data.kind == resource.data.kind
      && request.resource.data.options == resource.data.options
      && request.resource.data.status in ['open','closed'])
    // Member, team sheet: only answers (and history), while open
    || (isTeamMember(teamId) && resource.data.kind == 'teamSheet' && pollOpen(teamId)
      && request.resource.data.diff(resource.data).affectedKeys().hasOnly(['answers','history'])
      && changedSheetAnswersOk()
      && historyOk())           // history stays a map, ≤ 16 keys, lists ≤ 5 entries
    // Member, general: only their own vote, while open
    || (isTeamMember(teamId) && resource.data.kind == 'general' && pollOpen(teamId)
      && request.resource.data.diff(resource.data).affectedKeys().hasOnly(['votes'])
      && ownVoteOnlyOk())
  );

  allow delete: if pollAdmin(teamId) || isPollCreator() || isTeamOwner(teamId);
}
```

Notes:
- Team sheet: a member can answer for **any** player (no fixed link), but only as themselves
  (`byUid == request.auth.uid`) and with server time. They can't edit the poll, close it or remove answers.
- General: a member can only add, change or withdraw the vote under **their own uid**.
- Members never write `roster`, `options`, `kind` or `status`. Rules can't check that an answer key is in the
  `roster` list without loops; the slot-range check plus the app only showing snapshot players is enough for phase 1
  (a stray key is simply ignored when displaying).
- Check in the emulator that `map.diff().affectedKeys().toList()` works for index checks; fallback: allow one
  player per write.
- Chat pointer messages: extend the `messages` create rule so whoever may create the poll may create
  `kind in ['poll','poll_reminder']` with a fixed key list (like `clubAnnouncementOk`). Members still can't write
  other kinds.
- Paused teams: `teamOnline` blocks reads and writes, same as chat.

## 8. Push and reminders

- **New poll:** the pointer message triggers the existing `sendChatNotification`. Add a branch: `kind == 'poll'` →
  title `"📊 {teamName}"`, body `"Poll: {question}"`, data `type: 'poll'`, `teamId`, `pollId`. Tapping opens that
  team's Chat with the card. The creator is skipped, as for chat.
- **Reminder:** creator taps **Remind**. The app writes one `poll_reminder` message and increments
  `reminderCount` / `lastReminderAt` (one batch). Push: `"Reminder: please answer the poll: {question}"`.
  At most one reminder per poll per hour.
- **Who gets the reminder:** all members. For team-sheet polls, without fixed links we can't tell which account
  belongs to an unanswered player. For general polls, skipping members who voted is possible server-side (the
  votes map is keyed by uid) — optional later.
- **Deadline reminder:** no server job. A member's device may schedule a local notification before
  `closesAt` if they haven't answered, using the `MatchReminderService` approach. No server reads.
- Answers and votes send **no push**.

## 9. No effect on team data

- Polls only read the roster once, to copy the team sheet at creation. They never write `roster/data`, sessions,
  Field View availability, nominations, settings or any other team document.
- Results are shown on the card, the results page and the Reports Polls view (§12) only. There is no "Apply" action anywhere.
- The season log (§12) is written by the server from poll data only.

## 10. Local (offline, free) mode

- Local teams have no cloud chat, so no polls, cards or pushes. Chat already says it is for online teams.
- Offline on an online team: the card shows the last loaded results (Firestore offline cache). Answers and votes
  tapped offline are queued by the SDK and sent when back online ("Will send when online"). Server time is stamped
  on sync, so the latest write to reach the server wins.

## 11. Paywall

- Online teams only, like chat and broadcasts. During the trial every online team can use it.
- A **paused** team can't read or write `polls`; rules enforce it with `teamOnline`. The card is hidden.
- Local teams stay free and unaffected.

## 12. Poll results log (season log)

Andrew (16 Dec 2026): "Each team needs a poll document to which each poll result is appended to allow us to
retrospectively analyse results. We can view this document in the reports section. It should be in the same format as
the game results report."

### 12.1 What gets logged, and when

A compact final-results entry is appended to the team's season log when a poll:

- is **closed manually** by the creator or an admin,
- reaches its **deadline** (`closesAt`), or
- is **deleted** while it has at least one answer or vote (a deleted poll with no answers is not logged).

Entry fields (both kinds): `pollId`, `kind`, `question`, `contextAt` (date context, if any), `createdByName`,
`createdAt`, `closedAt`, `closedReason` (`manual` / `deadline` / `deleted`), `options`, `counts`.

- Team-sheet poll adds `players`: per player `{ key, name, playerId, answer (yes/no/maybe/none), byName, at }`.
  `counts` = `{ yes, no, maybe, none, players }`.
- General poll adds `votes`: per member `{ uid, name, answer, at }`. `counts` = `{ yes, no, maybe?, voters, members }`
  (`members` = team member count at close, so turnout can be analysed).
- The short answer history is **not** copied; the log keeps final results only.

### 12.2 Where it lives and how it is appended

`teams/{teamId}/pollLog/{season}`, one document per team per season. `season` = the calendar year of `closedAt`
in the team's local time (e.g. `2026`). Club players already carry a `Season` year (`Models/ClubPlayer.cs`); if a
club season ever spans calendar years, the same key can switch to it.

```json
{
  "schemaVersion": 1,
  "season": "2026",
  "part": 1,
  "updatedAt": "<server time>",
  "entries": {
    "k3Jd…": {
      "pollId": "k3Jd…", "kind": "teamSheet", "question": "Who is attending training?",
      "contextAt": "2026-12-18T06:00:00Z", "createdByName": "Coach Andrew",
      "createdAt": "2026-12-15T08:00:00Z", "closedAt": "2026-12-17T09:00:00Z", "closedReason": "deadline",
      "options": ["yes", "no", "maybe"],
      "counts": { "yes": 9, "no": 2, "maybe": 1, "none": 2, "players": 14 },
      "players": [
        { "key": "s3", "name": "Lily", "playerId": "cp_91…", "answer": "yes", "byName": "Sarah",    "at": "2026-12-15T09:10:00Z" },
        { "key": "s5", "name": "Noah", "playerId": "",       "answer": "no",  "byName": "Dad Mike", "at": "2026-12-16T02:02:00Z" },
        { "key": "s7", "name": "Ben",  "playerId": "",       "answer": "none", "byName": "", "at": null }
      ]
    },
    "p8Qa…": {
      "pollId": "p8Qa…", "kind": "general", "question": "Are we meeting for a team lunch after?",
      "createdByName": "Coach Andrew", "createdAt": "2026-12-19T01:00:00Z", "closedAt": "2026-12-20T01:00:00Z",
      "closedReason": "manual", "options": ["yes", "no"],
      "counts": { "yes": 8, "no": 3, "voters": 11, "members": 18 },
      "votes": [
        { "uid": "U1…", "name": "Sarah",    "answer": "yes", "at": "2026-12-19T01:05:00Z" },
        { "uid": "U2…", "name": "Dad Mike", "answer": "no",  "at": "2026-12-19T03:40:00Z" }
      ]
    }
  }
}
```

**Chosen: a map keyed by `pollId`** (`entries.{pollId} = {...}`), not an `arrayUnion` list.

- **Idempotent:** writing the same key twice replaces the entry instead of adding a second one. If the close trigger
  runs twice (Cloud Functions can deliver an event more than once), or a poll is closed, reopened and closed again,
  there is still exactly one entry per poll. `arrayUnion` only skips an element that is byte-for-byte identical, so a
  second close with a different `closedAt` would add a duplicate.
- **Easy to update or correct:** a reopened-and-closed poll updates its own entry (see open question 11).
- Order doesn't matter in storage; Reports sorts entries by `closedAt`.
- Limits that matter: the 1 MiB document size and 40,000 index entries per document; a few hundred entries are far below both.

### 12.3 Size and rollover

Rough stored size per entry (Firestore counts field names and values):

| Entry | Estimate |
|---|---|
| Team-sheet poll, 16 players | header ≈ 350 B + 16 × ≈ 110 B ≈ **2.1 KB** |
| General poll, 20 votes | header ≈ 300 B + 20 × ≈ 90 B ≈ **2.1 KB** |

So about **450 entries per 1 MiB document**. A busy team with 3 polls a week logs about 150 a year, so one document
per season is normally enough.

**Rollover:** the writer keeps `part` and, before appending, checks the entry count. When the current part holds
**350 entries** (≈ 750 KB, a safe margin under 1 MiB), the next entry goes to `pollLog/{season}_2`, then
`{season}_3`. Part 1 keeps `parts: 2` so Reports knows how many documents to read. (Counting entries is cheaper and
simpler than measuring bytes, and the margin covers unusually large entries.)

### 12.4 Who writes the log: server trigger (chosen)

**Chosen: a Cloud Functions trigger**, not the closer's app.

| | Closer's app, same batch as close | Server trigger (chosen) |
|---|---|---|
| Deadline close | Nobody closes it; no app is running at `closesAt`. Would need a scheduled job anyway, or the entry would be missing until someone taps Close. | A Cloud Tasks task for that poll closes it at the deadline; the trigger logs it. |
| Deleted poll | Works only if the deleting app remembers to append in the same batch. | `onDocumentDeleted` logs it. |
| Old app versions / MCP | An older app that can't write the log would close without logging. | Always logged, whatever closed it. |
| Tampering | Clients could write entries; rules would have to re-check every field. | Only the Admin SDK writes; clients can't forge entries. |
| Cost | 1 extra write | 1 trigger run + 1–2 reads + 1 write per close (cents per year for all teams) |

Functions (new `functions/pollLog.js`, pure builder shared with tests):

- `logPollOnWrite` = `onDocumentWritten('teams/{teamId}/polls/{pollId}')`: when `status` changes from `open` to
  `closed`, build the entry from the poll document (after-image, no extra read) and write `entries.{pollId}`.
- `logPollOnDelete` = `onDocumentDeleted('teams/{teamId}/polls/{pollId}')`: if the poll had answers or votes, log it
  with `closedReason: "deleted"`.
- Deadline close: one Cloud Tasks task per poll with a deadline (§12.4a). No scheduled job.
- Write path: read the current part doc (1 read) to check the entry count and rollover, then `set(..., { merge: true })`
  with the field path `entries.{pollId}` so other entries are untouched.
- Re-delivery: if `entries.{pollId}` already exists with the same `closedAt`, do nothing.

### 12.4a Deadline close with Cloud Tasks

One task per poll with a deadline; nothing runs when no deadline is due.

**Flow**

1. **Create:** when a poll with `closesAt` is created, the server trigger `schedulePollClose`
   (`onDocumentCreated('teams/{teamId}/polls/{pollId}')`, in `functions/pollTasks.js`) enqueues one Cloud Tasks task
   scheduled for `closesAt`. It stores the task name in `closeTaskName` and the deadline it was made for in
   `closeTaskFor` on the poll doc (Admin SDK write; clients can't set these fields).
2. **Fire:** at `closesAt`, Cloud Tasks sends an HTTP POST to `closePollAtDeadline` with `{ teamId, pollId, closesAt }`.
   The handler runs a transaction: if the poll is still `open` and its `closesAt` equals the task's `closesAt` and
   `closesAt <= now`, it sets `status: 'closed'`, `closedAt` = `closesAt`, `closedReason: 'deadline'`. The existing
   `logPollOnWrite` trigger then writes the log entry. Otherwise it does nothing and returns 200.
3. **Deadline edited:** the `onDocumentUpdated` part of `schedulePollClose` sees `closesAt` change on an open poll,
   deletes the old task (ignore "not found") and enqueues a new one for the new deadline. If the deadline is removed,
   it only deletes the old task.
4. **Closed early, deleted or reopened:**
   - Closed early by the creator or an admin: the update trigger deletes the task. If the delete fails, the task fires
     later and the handler sees `closed` and does nothing.
   - Deleted: the delete trigger deletes the task; a leftover task finds no poll and does nothing.
   - Reopened: if the poll has a future `closesAt`, a new task is enqueued. If the old deadline has passed, the app
     asks the creator to pick a new deadline (or none) when reopening.
   - Reopened with a deadline still in the future: new task. Answers are accepted again until then.

**Cloud Tasks limit:** a task can be scheduled at most **30 days** ahead. If `closesAt` is more than 30 days away,
the task is scheduled for 29 days later as a "hop": when it fires, the poll is still open and the deadline is in the
future, so the handler enqueues the next hop instead of closing. Poll deadlines are normally days away, so hops are rare.

**Queue setup (project `turf-timer`), one-off, needs Andrew's OK like any deploy:**

```
gcloud services enable cloudtasks.googleapis.com --project turf-timer
gcloud tasks queues create poll-deadlines --location us-central1 --project turf-timer \
  --max-attempts 8 --min-backoff 10s --max-backoff 3600s --max-doublings 5 --max-retry-duration 86400s
```

- **Region `us-central1`**, the same as the existing functions (`sendBroadcast` and the Firestore triggers).
  `turftimer-mcp` runs on Cloud Run in `australia-southeast1`, but it doesn't take part in polls.
- Retry: up to 8 attempts over at most 24 hours, backoff 10 s to 1 hour. After that the task is dropped and the
  fallback below applies.

**Auth**

- A dedicated service account, e.g. `poll-tasks@turf-timer.iam.gserviceaccount.com`, used only for this.
- Each task carries an **OIDC token** for that service account, with the function URL as the audience.
- `closePollAtDeadline` (`onRequest`, `invoker: 'private'` or public with its own check) verifies the token with
  `google-auth-library`: valid signature, audience = its URL, and email = the poll-tasks service account. Anything
  else gets 401/403.
- The functions' runtime service account needs `roles/cloudtasks.enqueuer`, and `roles/iam.serviceAccountUser` on the
  poll-tasks account so it can attach the OIDC token. Cloud Tasks needs permission to call the function.
- The handler also checks that `teamId`/`pollId` are well-formed and that the poll's stored `closeTaskName` matches
  (or is empty after a failed store); a stale task for an old deadline is ignored because `closesAt` won't match.

**Idempotency**

- Closing is a transaction that only changes an `open` poll, so a task delivered twice closes it once.
- The log entry is keyed by `pollId` in the season log map, so logging twice replaces the same entry.
- Enqueue uses a task name derived from team, poll and deadline (e.g. `poll-{teamId}-{pollId}-{closesAtMs}`), so a
  retried enqueue of the same deadline fails with "already exists", which is treated as success.

**If enqueue fails**

- The trigger retries (Firestore triggers with `retry: true`) for a while.
- The poll records `closeTaskState: 'failed'` if it still couldn't enqueue.
- **Fallback:** the poll still stops accepting answers at `closesAt`, because the rules reject writes after the
  deadline. It is then closed (status `closed`, `closedReason: 'deadline'`) and logged when the creator or an admin
  **closes it**, or the next time the creator or an admin **opens the poll or its results**. Their app writes the
  close (allowed by the creator/admin update rule). Until then the card shows "Closed" because the deadline passed.
- The same fallback covers a dropped task after all retries.

**Cost and free tier**

- Cloud Tasks: the first **1 million operations per month are free**. One poll with a deadline uses about 2–4
  operations (enqueue, dispatch, maybe a delete or a re-enqueue). Even 1,000 deadline polls a month is far below the
  free tier.
- Firestore: enqueue stores the task name (1 server write). Firing reads and writes one poll (1 read, 1 write), then
  the log trigger as before. **No periodic reads.**
- Deadline entries appear within seconds to a minute of `closesAt`.

**Where it fits**

- All in `functions/` (Node 22, v2): `pollTasks.js` (enqueue, delete, hops), `closePollAtDeadline` HTTP function, and
  `pollLog.js` (log triggers). Adds `@google-cloud/tasks` and `google-auth-library` to `functions/package.json`.
- No change to `turftimer-mcp` (Cloud Run). If MCP later gets poll tools, the same triggers handle tasks and logging.

### 12.5 Rules for the log

```
match /teams/{teamId}/pollLog/{season} {
  allow read: if canReadTeamData(teamId) && teamOnline(teamId);      // members read
  allow create, update: if false;                                   // server (Admin SDK) only
  allow delete: if isTeamAdmin(teamId) || isTeamOwner(teamId) || clubFullControl(teamId);
}
```

- Members can read; nobody can write from the app, so entries can't be edited or forged.
- Admin "corrections": a team admin may **delete a whole season log** (or the server offers an admin-only remove of
  one entry later). Proposed: admins don't edit entries, to keep the history trustworthy (open question 12).
- **Deleting a poll never removes its log entry:** the delete trigger only adds entries, and no client can write the log.
- Team delete: `deleteClubTeamTree` uses `recursiveDelete` and removes `pollLog`. The app's
  `CloudTeamService.DeleteTeamAsOwner` must delete `pollLog/*` explicitly, like `polls/*`.

### 12.6 Reports: Polls section in the same format as the match report

Today `Pages/ReportsPage.xaml(.cs)` ("Match Reports") has a game picker, **View**, **HTML** (email the report as the
body) and **Report** (email the saved HTML file as an attachment), and shows the report in a `WebView`.
`GenerateHtmlReport` builds the HTML: green "⚽ Turf Timer 🥅" header, team name, "vs" line, a **Match Summary**
section with a `summary-grid` of `summary-item` tiles, and tables with green header rows (Match Timeline, Player
Statistics via `Helpers/MatchReportPlayers.cs`). Both email buttons use subject `MatchReportPlayers.EmailSubject`
= "Turf Timer Match Report"; saved files are named `TurfTime_Report_{yyyyMMdd_HHmmss}_{id}.html`.

Proposed UI:

- A two-way switch at the top of Reports: **Matches | Polls** (Polls only for online teams).
- **Polls list:** season picker (default current season), then closed polls newest first: question, kind, closed date,
  counts ("Yes 9 · No 2 · Maybe 1 · No answer 2"). Tap one, or pick it and press **View**.
- **Poll detail:** same HTML layout and CSS as the match report (reuse the stylesheet from `GenerateHtmlReport`,
  moved into a small shared helper, e.g. `Helpers/ReportHtmlStyle.cs`):
  - Header "⚽ Turf Timer 🥅", team name, and the question where the match report shows the "vs" line.
  - **Poll Summary** section with `summary-grid` tiles: Kind, Date (context date or created date), Created by,
    Created, Closed (and reason), then counts: Yes, No, Maybe, No answer (team sheet) or Yes, No, (Maybe), Voted /
    Members (general).
  - **Answers** table. Team sheet: `Player | Answer | Answered by | Time`. General: `Member | Vote | Time`.
    Grouped by answer (Yes, No, Maybe, No answer), in team-sheet order within a group.
- **Same share options:** **HTML** emails the poll report as the body; **Report** attaches the saved HTML file
  (`TurfTime_PollReport_{yyyyMMdd_HHmm}_{pollId}.html`). Subject: "Turf Timer Poll Report" (new
  `PollReportHtml.EmailSubject`, next to `MatchReportPlayers.EmailSubject`). The attachment email body text matches
  the match report's, with "poll report".
- Season overview (optional, later): one HTML page listing all closed polls of the season with counts, same style.

Reads: the Polls view reads the season log document(s) **once when it is opened** (1 read, or one per rollover part),
keeps it in memory while on the page, and re-reads only on pull-to-refresh or season change. **No listener**, no
polling. Cache the last loaded log per team and season on the device so reopening Reports offline still shows it.

Who sees it: all team members can read the log (rules above). Whether Reports shows Polls to members or only to
admins is open question 13; general-poll voter names are visible to whoever can see it.

### 12.7 Season analysis (later phase, cheap)

Computed on the device from the season log already loaded, so **no extra reads**:

- Team-sheet polls: per player, Yes / No / Maybe counts and **Yes rate** across the season's team-sheet polls
  (players matched by `playerId` when present, else by name).
- General polls: number of polls, average turnout (`voters / members`), Yes share per poll.
- Shown as a "Season totals" section under the Polls list, same table style.

### 12.8 Log edge cases

- **Reopened poll:** the entry stays until the poll is closed again; the next close **updates** the same entry
  (same `pollId` key) with the new final results and `closedAt` (open question 11).
- **Poll closed with no answers:** logged anyway for manual close (shows zero answers); a deleted poll with no
  answers is not logged.
- **Deadline task fails or was never enqueued:** answers are still blocked at `closesAt` by rules; the poll is closed
  and logged when the creator or an admin closes it or next opens it (§12.4a fallback).
- **Closed early:** logged immediately; the deadline task is deleted, or does nothing if it still fires.
- **Trigger failure:** Cloud Functions v2 retries can be enabled (`retry: true`) for the log triggers; idempotent keys
  make retries safe.
- **Paused team:** members can't read the log while paused (same as other team data); the server still logs closes.
- **Season boundary:** a poll created in December and closed in January goes to the January year.
- **Retention:** keep season logs until the team is deleted, unless Andrew wants older seasons removed
  (open question 10).

## 13. Reads, writes and cost

Rule: **no polling, no listeners while the app is inactive, listeners only while the relevant screen is visible.**

1. Open polls are found through pointer messages in the chat listener Chat already runs, or the device copy of the
   pointer (saved per team, like `BroadcastState.Cache`). **0 extra reads** to discover polls.
2. While Chat is visible, the app listens to each open poll document (usually 1–2, at most 3; older ones are not
   listened to, their cached results are shown). The listener stops in `OnDisappearing`. First snapshot = 1 read;
   each later change = 1 read.
3. The results page listens to one poll document while visible.

Estimate per team per poll (12 member devices):

| Item | Reads | Writes |
|---|---|---|
| Create poll (poll + pointer) | 0 (1 if the members-can-create setting is checked by rules) | 2 |
| Push (members list + team name) | ≈ 14 | 0 |
| Each device opening Chat while open: first snapshot | 1 per open | 0 |
| Each answer / vote | 1 per device currently listening | 1 |
| 12 answers, on average 2 other devices have Chat open | ≈ 24 | 12 |
| Reminder | ≈ 14 | 2 |
| Results opened by creator | 1 | 0 |
| **Season log** (§12): close trigger reads current log part, writes entry | 1–2 (server) | 1 (server) |
| Deadline: enqueue task at create (store task name) | 0 | 1 (server) |
| Deadline: task fires, closes the poll | 1 (server) | 1 (server) |
| Deadline: Cloud Tasks operations | ≈ 2–4 per deadline poll (free tier: first 1M a month) | — |
| Delete with answers: delete trigger logs it | 1–2 (server) | 1 (server) |
| Reports → Polls opened | 1 per device (season log; +1 per rollover part) | 0 |

Total ≈ 70–90 reads and ≈ 16 writes per poll while it is open, plus **about 2–3 server reads and 2 server writes**
to close and log it, and **1 read per device** each time Reports → Polls is opened. Inactive or backgrounded apps
add **0**. There are no periodic reads: deadlines are handled by one Cloud Tasks task per poll.

## 14. Edge cases

- **Roster changes after creation:** the snapshot keeps the team sheet as it was. Results show snapshot names.
- **Player added later:** creator can add them to the snapshot while open, or start a new poll.
- **Visiting friend:** answered from the expanded list if they are on the team sheet. If not, the creator can add a
  guest row to the snapshot (key `g1`, name typed by the creator).
- **Several people answer for one child:** latest server write wins; the card shows that answer and name.
- **Concurrent writes:** each team-sheet answer is a field-path update (`answers.s3`, `history.s3`) or a
  transaction; each general vote updates `votes.{uid}`. Two people never overwrite each other's entries. Never
  write the whole `answers` or `votes` map from a client copy.
- **Member leaves the team:** their general vote stays in results with the stored name.
- **Multiple teams:** everything is per team; remembered players and hidden cards are keyed by team.
- **Deadline passed while offline:** the queued write is rejected by rules; the app says "Poll closed".
- **Deleted poll:** delete the poll doc and soft-delete the pointer message. If it had answers or votes, its log entry stays in the season log (§12).
- **Team deleted:** add `polls/*` to `CloudTeamService.DeleteTeamAsOwner` and `pollLog/*` cleanup and to `deleteClubTeamTree`.
- **Notifications off:** the member misses the push but sees the card in Chat.
- **Many polls:** keep at most 3 open polls listened to at once; older closed polls are read only when opened from
  Reports → Polls, which reads the season log once (§12.6).

## 15. Test plan

**Rules (emulator, new `firestore-tests/test/polls.test.mjs`)**
- Admin creates both kinds; member creates general only when the setting is on; member never creates team sheet.
- Create with non-empty answers/votes, bad options, long question: rejected.
- Team sheet: member answers one or two players: allowed. Other uid, client time, bad value, bad key: rejected.
  Member changes question/status/roster or removes an answer: rejected.
- General: member writes own vote: allowed; writes or removes another member's vote: rejected; Maybe rejected when
  options are Yes/No.
- Writes after `closesAt` or when closed: rejected; creator/admin can still edit, close, reopen.
- Non-member and paused team rejected. Messages: only allowed creators can write `poll` / `poll_reminder`.

**Functions (`functions/test`)**
- `sendChatNotification` text and data for poll and reminder; chat and broadcast behaviour unchanged.

**Poll log**
- Functions (`functions/test/pollLog.test.js`): entry built correctly for team-sheet and general polls (fields, counts,
  `none` players, turnout); manual close, deadline close and delete-with-answers each add one entry; delete with no
  answers adds none; running the trigger twice gives one entry; reopen + close updates the same entry; rollover to
  `{season}_2` at 350 entries.
- Cloud Tasks (`functions/test/pollTasks.test.js`, mocked Tasks client): create with deadline enqueues one task and
  stores its name; create without deadline enqueues none; deadline edited deletes the old task and enqueues a new one;
  early close, delete and reopen delete the task; reopen with a future deadline enqueues a new one; deadline more than
  30 days away creates a hop; enqueue failure sets `closeTaskState: 'failed'` and retries.
- `closePollAtDeadline`: rejects missing, invalid or wrong-service-account OIDC tokens; closes an open poll past its
  deadline once; no-op for closed, deleted, reopened or changed-deadline polls; duplicate delivery closes once.
- Rules: member can read `pollLog`; member, creator and admin client writes rejected; admin can delete a season log;
  deleting a poll leaves its entry; paused team can't read; clients can't write `closeTaskName` / `closeTaskFor` /
  `closeTaskState`; creator and team admin can close an open poll at any time.

**App unit tests (new `tests/PollTests`, pure helpers)**
- Card state for both kinds; remembered players first; closed/deadline state; latest answer and responder name.
- Team sheet snapshot building (skip unnamed slots); counts and grouping; remembered list max 6, per team.
- Pointer parsing and old-version fallback text.
- Poll report HTML: header, summary tiles, table columns for both kinds, grouping, HTML escaping of questions and names,
  subject "Turf Timer Poll Report"; season list sorting; season totals (later phase).

**Simulator / device (iPhone 13 iOS 27, iPhone SE iOS 26, one Android)**
- Create each kind; push arrives; tapping opens the right team's Chat.
- Team sheet: first answer from expanded list; next poll shows the child first; ✕ removes from remembered list;
  mum Yes then dad No shows dad's answer and name; answer for a visiting friend's child.
- General: vote, change vote, withdraw; counts update on another phone with Chat open.
- Reminder and rate limit, close/reopen, delete, deadline.
- Creator closes early from the card and from results (confirm shown); members can no longer answer; entry appears in
  Reports → Polls straight away; task gone from the queue. Deadline poll closes within about a minute of its deadline.
- Confirm roster, Field View and nominations are unchanged after polls.
- Offline answer then reconnect; paused team hides the card; local team shows nothing.
- Leave Chat and background the app: no listener stays open (`FirestoreUsageMeter`).
- Old app version shows the fallback message.
- Poll log: close a poll, let one reach its deadline, delete one with answers; each appears once in Reports → Polls;
  delete a logged poll and check its entry remains.
- Reports → Polls: same look as the match report; View, HTML email and Report attachment work; season switch;
  offline shows the cached log; confirm only one read of the log per open (usage meter).

## 16. Phased plan and rough effort

| Phase | Scope | Effort |
|---|---|---|
| 1 | Data model, rules + emulator tests, `sendChatNotification` branches, pointer messages, Chat card for both kinds, team-sheet snapshot, remembered players, create page | 4–6 days |
| 2 | Results page, close/reopen/delete, reminder with rate limit, history (team sheet), local deadline reminder, optional members-create setting, team delete cleanup, Help text | 2–3 days |
| 3 | Season poll log: log triggers, Cloud Tasks deadline close (queue, service account, HTTP handler, fallback), rules, Reports → Polls list and detail in match-report format, email options, tests | 4–5 days |
| 4 | TestFlight build, Andrew tests, then ask before rules/functions deploy and merge | 1 day |
| Later | Season totals and analysis, custom answer options, targeted reminders for general polls, remembered players synced across devices | — |

Total ≈ 11–15 days. Deploy order when approved: rules → Cloud Tasks API, queue and service account → functions → app.
Each needs Andrew's OK. Old apps show the fallback text meanwhile.

## 17. Open questions for Andrew

1. Who can create polls? Proposed: team Admins by default, with an optional team setting to let any member create
   general polls. Should members ever be allowed to create team-sheet polls?
2. Can members hide a poll card on their device before answering, or only after?
3. Default deadline: none, or for example the evening before the context date?
4. General polls: show live counts to everyone while open, or hide results until the member has voted or the poll closes?
5. General polls: should votes show names ("who voted what"), or only counts, for privacy?
6. Should a reminder go to everyone (proposed), even people who already answered or voted?
7. Keep the short answer history on team-sheet polls (phase 2), or only the latest answer?
8. Can a club admin create polls for a team (proposed: only when they have full control, same as other admin actions)?
9. How long should a closed poll's card stay in Chat (proposed: 7 days)?
10. **Retention:** keep every season log until the team is deleted (proposed), or remove logs older than a set time?
11. **Reopened poll:** update the existing log entry when it is closed again (proposed), or add a second entry for
    each close?
12. **Admin corrections:** should team admins be able to remove single log entries, or only delete a whole season log?
13. **Who sees Polls in Reports:** all team members (proposed, same as match reports), or admins only? This matters
    for general-poll voter names.
14. **Season key:** calendar year of the close date (proposed), or the club season if it differs?
15. **Early close:** should team admins be able to close a poll created by a member (if members can create general
    polls), or only the creator? Proposed: creator and team admins.
16. **Queue region:** `us-central1` next to the functions (proposed), or `australia-southeast1` next to `turftimer-mcp`?

## Build notes (feature/polls)

Built to this spec with the approved defaults. Where the build differs from the text above, or made a judgement call:

- **One player per write.** The emulator refuses `affectedKeys().toList()`, so a team-sheet answer writes one player plus `lastAnswerKey` naming it; the rules check that key is on the roster and is the only answer that changed. No answer history map (approved).
- **Guests** (up to 4, keys `g1`–`g4`) are added when the poll is created; the roster can't be edited afterwards. Roster limit is 30 entries (players + guests).
- **Managers** (creator / team admins) can edit the question, note and deadline, close, reopen, remind and delete, but can't change anyone's answers or votes.
- **Season log** is written only by the server (`onPollWritten`); clients can't write or delete it, except the team owner during team delete. Season = calendar year in Australia/Sydney time. A poll deleted while open with answers is logged with reason `deleted`; a poll deleted during team deletion (metadata gone) is not logged.
- **closePollAtDeadline** is an HTTP function deployed with public invoker; the function itself verifies the Cloud Tasks OIDC token (audience = function URL, email = poll-tasks service account). Stale/duplicate tasks are no-ops.
- **onPollWritten** runs with retry on and ignores events older than 1 hour.
- **Push**: poll and reminder pushes read the poll question (one extra read per push). Tapping a poll push opens that team's Chat, where the card is.
- **Chat**: poll and reminder messages are not shown as bubbles; the card is pinned under the news card. Chat listens to at most 3 polls (newest pointers, plus polls remembered on the device). The poll doc listener is a change signal; each change reloads the poll via REST (no SDK map parsing).
- **New poll** is in the **+** menu on the left of the Chat input bar, with Take photo and Choose photos (Chat has no toolbar). The message box is multi-line: it grows from 1 to about 5 lines, then scrolls.
- **Fallback close**: if a creator/admin opens Chat after the deadline and the poll is still open, their app closes it with reason `deadline`.
- **Club admins** with full control may create polls and their Chat pointer (rules); the app has no entry point because club admins without a team seat don't use Chat.
- **Reports → Polls** has a season picker (2026 to the current year) and a poll picker with an "All polls" season report. Email/attachment/view work like match reports (subject "Turf Timer Poll Report").
- **Options → Polls** switch (`membersCanCreatePolls`, default off) is saved together with `nominationsEnabled` so the settings doc is never half-written.
