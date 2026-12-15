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
3. As a creator I can send a reminder push, close, reopen or delete my poll.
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
Creator: [ Close ]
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
```
- One tap votes; the chosen option is highlighted. Tapping another option changes the vote (one write).
- Counts are visible on the card to everyone (see open question 4 on hiding results until voting).

**Closed / past deadline:** buttons are disabled, the card says "Closed", results stay visible. The card stays until
7 days after creation (or after the context date, if later), or until it is deleted. A member can swipe it away on
their own device after answering (remembered per team on the device, like broadcast closing).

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
- Creator buttons: **Remind** (§8), **Close** / **Reopen**, **Delete**.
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
                     'reminderCount','lastReminderAt','roster','answers','history','votes'])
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
- **Deadline reminder:** no scheduled server job. A member's device may schedule a local notification before
  `closesAt` if they haven't answered, using the `MatchReminderService` approach. No server reads.
- Answers and votes send **no push**.

## 9. No effect on team data

- Polls only read the roster once, to copy the team sheet at creation. They never write `roster/data`, sessions,
  Field View availability, nominations, settings or any other team document.
- Results are shown on the card and the results page only. There is no "Apply" action anywhere.

## 10. Local (offline, free) mode

- Local teams have no cloud chat, so no polls, cards or pushes. Chat already says it is for online teams.
- Offline on an online team: the card shows the last loaded results (Firestore offline cache). Answers and votes
  tapped offline are queued by the SDK and sent when back online ("Will send when online"). Server time is stamped
  on sync, so the latest write to reach the server wins.

## 11. Paywall

- Online teams only, like chat and broadcasts. During the trial every online team can use it.
- A **paused** team can't read or write `polls`; rules enforce it with `teamOnline`. The card is hidden.
- Local teams stay free and unaffected.

## 12. Reads, writes and cost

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

Total ≈ 70–90 reads and ≈ 16 writes per poll. Inactive or backgrounded apps add **0**.

## 13. Edge cases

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
- **Deleted poll:** delete the poll doc and soft-delete the pointer message.
- **Team deleted:** add `polls/*` to `CloudTeamService.DeleteTeamAsOwner` cleanup and to `deleteClubTeamTree`.
- **Notifications off:** the member misses the push but sees the card in Chat.
- **Many polls:** keep at most 3 open polls listened to at once; older closed polls are read only when opened from
  a "Past polls" list (one read per poll, on demand).

## 14. Test plan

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

**App unit tests (new `tests/PollTests`, pure helpers)**
- Card state for both kinds; remembered players first; closed/deadline state; latest answer and responder name.
- Team sheet snapshot building (skip unnamed slots); counts and grouping; remembered list max 6, per team.
- Pointer parsing and old-version fallback text.

**Simulator / device (iPhone 13 iOS 27, iPhone SE iOS 26, one Android)**
- Create each kind; push arrives; tapping opens the right team's Chat.
- Team sheet: first answer from expanded list; next poll shows the child first; ✕ removes from remembered list;
  mum Yes then dad No shows dad's answer and name; answer for a visiting friend's child.
- General: vote, change vote, withdraw; counts update on another phone with Chat open.
- Reminder and rate limit, close/reopen, delete, deadline.
- Confirm roster, Field View and nominations are unchanged after polls.
- Offline answer then reconnect; paused team hides the card; local team shows nothing.
- Leave Chat and background the app: no listener stays open (`FirestoreUsageMeter`).
- Old app version shows the fallback message.

## 15. Phased plan and rough effort

| Phase | Scope | Effort |
|---|---|---|
| 1 | Data model, rules + emulator tests, `sendChatNotification` branches, pointer messages, Chat card for both kinds, team-sheet snapshot, remembered players, create page | 4–6 days |
| 2 | Results page, close/reopen/delete, reminder with rate limit, history (team sheet), local deadline reminder, optional members-create setting, team delete cleanup, Help text | 2–3 days |
| 3 | TestFlight build, Andrew tests, then ask before rules/functions deploy and merge | 1 day |
| Later | Custom answer options, targeted reminders for general polls, remembered players synced across devices, "Past polls" list | — |

Deploy order when approved: rules → functions → app. Old apps show the fallback text meanwhile.

## 16. Open questions for Andrew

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
