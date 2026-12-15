# Attendance and availability requests (RSVP): design spec

Status: **design only, no app code.** Branch \`feature/attendance-rsvp\`, based on \`fix/report-polish\` (draft PR #40).
Nothing here is built, deployed or merged.

Product decisions from Andrew (15 Dec 2026):

- A team Admin asks for availability for a training session, game, event or anything else. The request shows as a
  pinned card at the top of team Chat, the same as broadcasts, and every request sends a push notification.
- Members answer per player: Yes, No or Maybe. They pick the player(s) from the roster. Nothing is set up first.
- Each answer stores and shows **the name of the person who answered**. If several people (mum, dad, grandparents)
  answer for the same child, the **latest** answer and that person's name are shown.
- There is **no fixed parent-to-player link**. After a user has answered, the card shows "their" player name(s)
  first for one-tap answers. The user can **expand the card to see the whole roster** and change picks or add other
  players (for example a friend's child visiting). The remembered players are a soft per-user preference that
  updates from what the user picks.

## 1. What exists today (names used below)

| Area | Where | Notes for this feature |
|---|---|---|
| Chat page | \`Pages/ChatPage.xaml(.cs)\` | Row 0 holds the broadcast card (\`BroadcastCard\`) then the pinned message. \`OnAppearing\` starts the chat; \`OnDisappearing\` calls \`_subscription.Clear()\`, so the chat listener only runs while Chat is on screen. |
| Broadcast card | \`Helpers/ChatBroadcast.cs\` (\`ChatBroadcasts\`, \`BroadcastState\`), \`Helpers/PreferencesBroadcastStore.cs\`, \`docs/chat-broadcasts.md\` | Card delivered as a chat message (\`kind: "broadcast"\`) through the listener Chat already has. Closed state is remembered per team on the device. No extra reads. |
| Chat service | \`Services/IChatService.cs\`, \`Services/ChatService.cs\` | \`SubscribeAsync\` listens to the latest 100 messages (\`LimitedToLast(100)\`). \`LoadMemberDisplayNamesAsync\` reads the members list. \`SendAsync\` writes plain messages. |
| Push | \`functions/index.js\` \`sendChatNotification\` (on message created) | Reads the team's \`members\`, collects \`fcmTokens\`, skips the sender, sends one FCM multicast. Broadcast with \`notify:false\` sends nothing. Data \`type: 'chat_message'\`; tapping opens that team's Chat. |
| Client push handling | \`Services/FcmService.cs\` | Tokens are stored on \`teams/{teamId}/members/{uid}.fcmTokens\`. |
| Roster | \`teams/{teamId}/roster/data\`, \`Models/RosterSnapshot.cs\` (\`PlayerSnapshot\`: \`SlotId\` 1–16, \`Name\`, \`Inactive\`, \`PlayerId\` for club players, \`Borrowed\`), \`Models/Player.cs\` | Players have no accounts. \`SlotId\` is the stable key in the app today. |
| Availability on game day | \`PlayerPosition.Inactive\` = "Absent"; \`ViewModels/GameViewModel.cs\` (\`InactiveBandPlayers\`, \`ShowFieldViewAbsentZone\`); Team View swipe to Inactive | Admin sets Absent during Setup. Absent players can be moved back to Bench/Field during the match. |
| Nominations | \`Services/NominationService.cs\`, \`Pages/NominationsPage.xaml.cs\`, \`Models/NominationSquad.cs\`, \`docs/nominations-spec.md\` | One vote per member per session. Any current member may vote. Only present players can be nominated. |
| Team settings | \`teams/{teamId}/details/settings\`, \`Helpers/TeamNominationsOptions.cs\` | Admin write, member read. Holds \`nominationsEnabled\`. |
| Schedule | \`teams/{teamId}/details/location\`, \`Models/MatchSchedule.cs\` (\`MatchDate\`, \`MatchTime\`, \`ArriveTime\`, \`LocationName\`, \`Opponent\`) | Can pre-fill a game request. |
| Local reminders | \`Services/MatchReminderService.cs\`, \`Helpers/MatchReminderPlanner.cs\` | Local notifications on the device (Plugin.LocalNotification). No server reads. |
| Entitlement | \`teamOnline()\` in \`firestore.rules\`, \`Helpers/TeamOnlineAccessCache.cs\`, \`docs/paywall-phase1.md\` | A paused team can't read or write cloud data. Local teams (\`local_\` prefix) have no cloud chat. |
| Rules tests | \`firestore-tests/test/*.mjs\` (emulator) | Existing suites for chat, broadcasts, nominations, paywall. |
| Team delete | \`CloudTeamService.DeleteTeamAsOwner\` (explicit cleanup of session subcollections); \`deleteClubTeamTree\` in \`functions/index.js\` | New subcollections must be cleaned up too. |

## 2. User stories

**Team Admin**
1. As an Admin I create a request: title, type (Training, Game, Event, Other), date and time, optional location,
   optional "answer by" deadline, optional note. For a Game I can pre-fill from the next match in Details → Location.
2. As an Admin I want every member to get a push when I send a request.
3. As an Admin I see a summary: Yes / No / Maybe / Not answered counts, each player's latest answer with who answered
   and when, and the list of players with no answer.
4. As an Admin I can send a reminder push to the team, close the request, reopen it, or delete it.
5. As an Admin I can answer for any player myself (for example a parent who phoned).
6. As an Admin, on game day I can apply the game's answers to Field View: players answered "No" go to Absent.

**Member (parent, grandparent, player)**
7. As a member I see the request as a pinned card at the top of team Chat and get a push.
8. As a member I answer for my child by tapping the child on the roster and choosing Yes, No or Maybe.
9. As a member, next time the card shows my child first, so I answer with one tap.
10. As a member I can expand the card to see every player and answer for someone else too (a friend's child visiting).
11. As a member I see who answered for each player and when, so I know if the other parent already replied.
12. As a member I can change an answer until the deadline or until the Admin closes the request.

## 3. UI flow

### 3.1 Pinned card in Chat

The card sits in Chat row 0, **under the broadcast card** and above the pinned message. If several requests are
open, show the one with the nearest start time and a "2 more" link that expands to list them.

**Collapsed, first time (no remembered players):**
\`\`\`
AVAILABILITY · Training
Thursday training · Thu 18 Dec, 5:00 pm
Answer by Wed 17 Dec, 8:00 pm
[ Choose players ▾ ]          ✔ 6   ✖ 2   ? 1   – 4
\`\`\`

**Collapsed, after the user has answered before (remembered players):**
\`\`\`
AVAILABILITY · Game
vs Lakes U10 · Sat 20 Dec, 9:00 am · Speers Point
Lily      [ Yes ✔ ] [ No ] [ Maybe ]     Yes · answered by Sarah, Wed 3:10 pm
Noah      [ Yes ] [ No ✖ ] [ Maybe ]     No · answered by Dad Mike, Thu 9:02 am
[ All players (12) ▾ ]        ✔ 7   ✖ 3   ? 0   – 2
\`\`\`
- Each remembered player gets its own Yes / No / Maybe row. One tap answers.
- The line under each player shows the **latest** answer and the name of the person who gave it.
- Tapping the already-selected answer again does nothing (no write).

**Expanded ("All players" / "Choose players"):**
\`\`\`
Lily        [ Yes ✔ ] [ No ] [ Maybe ]   Yes · Sarah
Noah        [ Yes ] [ No ✖ ] [ Maybe ]   No · Dad Mike
Ava         [ Yes ] [ No ] [ Maybe ✔ ]   Maybe · Gran Jo
Ben         [ Yes ] [ No ] [ Maybe ]     –
… whole roster (active and absent slots, skipping unnamed default "#NN Player" slots)
[ Show fewer ▴ ]
Admin only: [ Summary ] [ Remind ] [ Close ]
\`\`\`
- Remembered players are listed first, then the rest in roster order.
- Answering for a player in the expanded list adds that player to this user's remembered list.
- A small "✕" next to a remembered player in the collapsed view removes it from the remembered list only
  (it doesn't change any answer). So a user can drop a player they answered for by mistake.

**Closed / past deadline:** buttons are disabled, the card says "Closed" or "Answers closed", and answers stay visible.
The card stays until the event start time plus 12 hours (or until the Admin deletes it). A member can swipe it
away on their own device after answering (remembered per team on the device, like broadcast closing).

**Admin controls:** an Admin-only "+" / "New request" button in the Chat header (or in the card area when no request
is open).

### 3.2 Admin: create request (\`Pages/AttendanceRequestPage\`, new)

Fields: Type (Training / Game / Event / Other), Title (required, ≤ 80), Date and time (required), Location
(optional, ≤ 120), Answer by (optional; default none), Note (optional, ≤ 300).
For Type = Game, a "Use next match" button fills date, time, location and opponent from
\`teams/{teamId}/details/location\` (already cached by \`IMatchScheduleService\`).
Send = one write for the event doc plus one write for the chat pointer message (one batch).

### 3.3 Admin: summary (\`Pages/AttendanceSummaryPage\`, new)

- Header: title, date, counts (Yes / No / Maybe / Not answered).
- Grouped list: Yes, No, Maybe, Not answered. Each row: player name, latest answer, "answered by {name}", time.
  Tap a row to see the short history (last 5 changes).
- Buttons: **Remind** (push to everyone, see §6), **Close** / **Reopen**, **Delete**, and for Game type
  **Apply to Field View** (§7).
- The summary reads the event doc once when opened and listens to it only while the page is on screen.

## 4. Firestore data model

### 4.1 Event document: \`teams/{teamId}/attendance/{eventId}\` (one per event, holds all answers)

\`\`\`json
{
  "schemaVersion": 1,
  "type": "game",
  "title": "vs Lakes U10",
  "note": "Bring water bottle",
  "location": "Speers Point",
  "startsAt": "2026-12-19T22:00:00Z",
  "answerBy": "2026-12-18T09:00:00Z",
  "status": "open",
  "createdByUid": "ADM…",
  "createdByName": "Coach Andrew",
  "createdAt": "<server time>",
  "updatedAt": "<server time>",
  "closedAt": null,
  "sessionId": "",
  "messageId": "att_k3Jd…",
  "reminderCount": 0,
  "lastReminderAt": null,
  "answers": {
    "s3": { "slotId": 3, "playerId": "cp_91…", "name": "Lily", "answer": "yes",
            "byUid": "U1…", "byName": "Sarah", "at": "<server time>" },
    "s5": { "slotId": 5, "playerId": "", "name": "Noah", "answer": "no",
            "byUid": "U2…", "byName": "Dad Mike", "at": "<server time>" }
  },
  "history": {
    "s3": [
      { "answer": "maybe", "byUid": "U9…", "byName": "Gran Jo", "at": "<time>" },
      { "answer": "yes",   "byUid": "U1…", "byName": "Sarah",   "at": "<time>" }
    ]
  }
}
\`\`\`

- **Player key:** \`"s" + SlotId\` (for example \`s3\`). \`SlotId\` is the key the roster, sessions and nominations
  already use. \`playerId\` and \`name\` are stored as a snapshot for club teams and for spotting a renamed slot (§10).
- \`answers[key]\` is always the **latest** answer, with the latest responder's uid and display name
  (\`UserDisplayName\`, the same name shown in Chat).
- \`history[key]\` keeps the last 5 entries (optional; phase 2). It is written in the same transaction as the answer.
- \`sessionId\`: set when the Admin applies answers to Field View / when the game ends, to link a Game request to its
  session for nominations (§7).
- Size: 16 players × (answer + 5 history entries) is well under 10 KB.

### 4.2 Chat pointer message: \`teams/{teamId}/messages/att_{eventId}\`

Written by the Admin in the same batch as the event doc. It lets the card reach the app **through the chat listener
Chat already opens**, like broadcasts, so finding open requests costs no new reads.

| Field | Meaning |
|---|---|
| \`kind\` | \`"attendance_request"\` |
| \`eventId\` | the event doc id |
| \`title\`, \`eventType\`, \`startsAt\` | enough to draw the card header if the event doc isn't loaded yet |
| \`userId\` / \`senderName\` | the Admin's uid and name |
| \`timestamp\` | send time |
| \`text\` | fallback for old app versions: \`"📋 Availability: {title} · {date time}. Please reply in the latest Turf Timer."\` |

Old versions show it as a normal chat message from the Admin. New versions hide the bubble and pin the card.

**Reminders** are separate plain-looking messages \`teams/{teamId}/messages/attrem_{eventId}_{n}\` with
\`kind: "attendance_reminder"\`, \`eventId\`, and a fallback \`text\`. They exist only to trigger the push.

### 4.3 Soft remembered players (per user, per team)

Stored **on the device** in Preferences: key \`rsvp_players_{teamId}\` = list of \`{ key, name }\`, newest first, max 6.
Updated whenever the user answers for a player (added or moved to front) and when they tap "✕" on a remembered row.
No Firestore reads or writes. It is per device, which matches how broadcast closing already works.

Optional later: mirror it to \`teams/{teamId}/members/{uid}.rsvpPlayers\` so it follows the user to a new phone
(one write when it changes, no extra read if the member doc is already loaded). Not in phase 1.

### 4.4 Team setting (optional, phase 3)

\`teams/{teamId}/details/settings.nominationVoters\` = \`"all"\` (default) or \`"answeredYes"\` (§7.2).

## 5. Security rules (draft; deploy only with Andrew's OK)

New match block \`teams/{teamId}/attendance/{eventId}\`. Reuse existing helpers: \`isTeamMember\`, \`isTeamAdmin\`,
\`isTeamOwner\`, \`clubFullControl\`, \`canReadTeamData\`, \`teamOnline\`.

\`\`\`
function attendanceAdmin(teamId) {
  return isTeamAdmin(teamId) || clubFullControl(teamId);
}

function eventCreateOk() {
  let d = request.resource.data;
  return d.keys().hasOnly(['schemaVersion','type','title','note','location','startsAt','answerBy','status',
                           'createdByUid','createdByName','createdAt','updatedAt','closedAt','sessionId',
                           'messageId','reminderCount','lastReminderAt','answers','history'])
    && d.schemaVersion == 1
    && d.type in ['training','game','event','other']
    && d.title is string && d.title.size() > 0 && d.title.size() <= 80
    && d.get('note','') is string && d.get('note','').size() <= 300
    && d.get('location','') is string && d.get('location','').size() <= 120
    && d.startsAt is timestamp
    && (!('answerBy' in d) || d.answerBy == null || d.answerBy is timestamp)
    && d.status == 'open'
    && d.createdByUid == request.auth.uid
    && d.createdAt == request.time
    && d.answers is map && d.answers.size() == 0;
}

function eventOpenForAnswers(teamId) {
  return resource.data.status == 'open'
    && (!('answerBy' in resource.data) || resource.data.answerBy == null || request.time <= resource.data.answerBy)
    && teamOnline(teamId);
}

function answerEntryOk(e) {
  return e is map
    && e.keys().hasOnly(['slotId','playerId','name','answer','byUid','byName','at'])
    && e.slotId is int && e.slotId >= 1 && e.slotId <= 16
    && e.answer in ['yes','no','maybe']
    && e.byUid == request.auth.uid            // members can only stamp their own name
    && e.byName is string && e.byName.size() <= 40
    && e.get('name','') is string && e.get('name','').size() <= 80
    && e.get('playerId','') is string && e.get('playerId','').size() <= 64
    && e.at == request.time;                   // server time, so "latest" can't be faked
}

// Every changed key in answers must be a valid entry stamped by the caller.
// Rules have no loops, so check up to 16 changed keys by index (roster has 16 slots).
function changedAnswersOk() {
  let before = resource.data.get('answers', {});
  let after  = request.resource.data.get('answers', {});
  let ch = after.diff(before).affectedKeys().toList();
  return after.diff(before).removedKeys().size() == 0      // members never delete answers
    && ch.size() >= 1 && ch.size() <= 16
    && (ch.size() < 1  || answerEntryOk(after[ch[0]]))
    && (ch.size() < 2  || answerEntryOk(after[ch[1]]))
    // … repeat for indexes 2..15 …
    && (ch.size() < 16 || answerEntryOk(after[ch[15]]));
}

match /teams/{teamId}/attendance/{eventId} {
  allow read: if canReadTeamData(teamId) && teamOnline(teamId);

  allow create: if attendanceAdmin(teamId) && teamOnline(teamId) && eventCreateOk();

  allow update: if teamOnline(teamId) && (
    // Admin: edit details, close / reopen, link session, count reminders
    (attendanceAdmin(teamId)
      && request.resource.data.diff(resource.data).affectedKeys()
           .hasOnly(['type','title','note','location','startsAt','answerBy','status','closedAt',
                     'updatedAt','sessionId','reminderCount','lastReminderAt','answers','history'])
      && request.resource.data.status in ['open','closed'])
    // Member: only answers (and history), only while open and before the deadline
    || (isTeamMember(teamId)
      && eventOpenForAnswers(teamId)
      && request.resource.data.diff(resource.data).affectedKeys().hasOnly(['answers','history'])
      && changedAnswersOk()
      && historyOk())          // same idea: history stays a map, at most 16 keys, lists ≤ 5 entries
  );

  allow delete: if attendanceAdmin(teamId) || isTeamOwner(teamId);
}
\`\`\`

Notes:
- A member can answer for **any** player (that is the point: no fixed link), but only as themselves
  (\`byUid == request.auth.uid\`) and only with server time. They can't edit the request, close it, or remove
  answers. An Admin can overwrite or clear any answer.
- \`diff()\` on the \`answers\` map compares keys, so changing one player's entry marks only that key as affected.
- Chat pointer messages: extend the \`messages\` create rule so a team Admin may create
  \`kind in ['attendance_request','attendance_reminder']\` with a fixed key list (like \`clubAnnouncementOk\`),
  and members still can't. Members keep \`kind == ''\`.
- Paused teams: \`teamOnline\` blocks reads and writes, same as chat.
- Check in the emulator that \`map.diff().affectedKeys().toList()\` ordering is stable enough for index checks; if
  not, fall back to allowing members to change one player key per write (the app then writes one tap at a time).

## 6. Push and reminders

- **New request:** the pointer message triggers the existing \`sendChatNotification\`. Add a branch:
  \`kind == 'attendance_request'\` → title \`"📋 {teamName}"\`, body \`"Availability: {title} · {day time}. Tap to answer."\`,
  data \`type: 'attendance_request'\`, \`teamId\`, \`eventId\`. Tapping opens that team's Chat with the card.
  The sender (the Admin) is skipped, as for chat.
- **Reminder:** the Admin taps **Remind**. The app writes one \`attendance_reminder\` message and increments
  \`reminderCount\` / \`lastReminderAt\` on the event (one batch). The same trigger sends
  \`"Reminder: please answer for {title} · {day time}"\`. Limit: at most one reminder per event per hour (checked in
  the app from \`lastReminderAt\`, and in rules: \`lastReminderAt\` must be older than 1 hour or empty).
- **Who gets the reminder:** all members. Without fixed links we can't reliably tell which account belongs to an
  unanswered player. Targeting only members whose remembered players are unanswered isn't possible server-side
  because that preference is on the device. Optional refinement: skip members who have answered for every player
  they ever answered for on this event. Not in phase 1.
- **Deadline reminder:** not automatic in phase 1 (a scheduled function would scan teams and add reads). A member's
  device can schedule a **local** notification a few hours before \`answerBy\` if they haven't answered, using the
  existing \`MatchReminderService\` / Plugin.LocalNotification approach. No server reads.
- Answers themselves send **no push**.
- Standing rule: every broadcast comes with a push. Requests and reminders follow the same rule.

## 7. Field View and nominations

### 7.1 Field View availability (game day)

- Link: a Game request whose \`startsAt\` is on the same day as the session being set up. If \`sessionId\` is set, use that.
- In Setup / Field View, the Admin sees "Attendance: 7 yes · 2 no · 1 maybe · 2 no answer" with **Apply**.
- **Apply** moves players answered **No** to Absent (\`PlayerPosition.Inactive\`), and moves players answered **Yes**
  who are currently Absent back to Bench. **Maybe** and no answer are left as they are, listed for the Admin.
  Nothing changes without the Admin tapping Apply, and Apply never runs while the clock is running.
- Late changes: if answers change after Apply, show a small "Attendance changed" hint; don't move players automatically.
- Cost: one read of the event doc when Setup opens (the doc may already be cached from Chat on this device).

### 7.2 Nominations voters (optional)

- Default stays as today: any current member may vote (\`docs/nominations-spec.md\` §2).
- New team setting \`nominationVoters = "answeredYes"\`: only members who answered **Yes** for at least one player on
  the linked Game request may vote. The Admin can always vote.
- Enforcement in rules: the nominations create rule checks the linked event doc
  (\`sessions/{sessionId}.attendanceEventId\`, written by the Admin or by Apply) and requires that some
  \`answers[key].byUid == request.auth.uid && answer == 'yes'\`. Because rules can't loop over map keys, store a
  helper map \`yesByUid: { uid: true }\` on the event doc, kept up to date by the answering client in the same
  write. Caveat: a member answered Yes, then someone else later changed that player to No. Then \`yesByUid\` is
  stale. Simpler and honest: compute eligibility on the client for display, and enforce in rules only if we accept
  the helper map maintained in a transaction (remove uid only if no remaining Yes entry has that uid).
- Limitation: a second parent who never answered (because the first parent did) couldn't vote. Say so in the
  setting's description. Open question for Andrew (§13).

## 8. Local (offline, free) mode

- Local teams have no cloud chat, so there are no requests, cards or pushes. The Chat page already says chat is for
  online teams.
- Offline on an online team: the card shows the last loaded answers (Firestore offline cache). Answers tapped
  offline are queued by the Firestore SDK and sent when back online. Show "Will send when online". On sync the
  server time is stamped, so the latest write to reach the server wins.
- A local tick list for coaches (option 3 from the earlier discussion) is out of scope.

## 9. Paywall

- Online teams only, like chat, nominations and broadcasts.
- During the trial every online team can use it. A **paused** team (access ended, enforcement on) can't read or write
  \`attendance\`; rules enforce it with \`teamOnline\`. The card is hidden and the paused-team message applies.
- Local teams stay free and unaffected.

## 10. Reads, writes and cost

Rule: **no polling, no listeners while the app is inactive, listeners only while the relevant screen is visible.**

How the app gets the data:
1. Open requests are found through pointer messages in the chat listener Chat already runs, or the device copy of
   the pointer (saved per team, like \`BroadcastState.Cache\`). **0 extra reads** to discover requests.
2. While Chat is visible, the app listens to each open event doc (usually 1, at most 3). The listener is stopped in
   \`OnDisappearing\`, like the chat subscription. A listener's first snapshot is 1 read, and each later change to
   that doc is 1 read.
3. If the pointer has scrolled out of the latest 100 messages and there is no device copy, do nothing; requests
   older than that are normally past their start time anyway.
4. The summary page listens to one event doc while visible. Field View reads one event doc once.

Estimate per team per event (16 players, 12 member devices):

| Item | Reads | Writes |
|---|---|---|
| Admin creates request (event + pointer) | 0 | 2 |
| Push for the request (members list + team name) | ~2 + members (≈ 14) | 0 |
| Each device opening Chat while the request is open: first listener snapshot | 1 per open | 0 |
| Each answer | 1 per device currently listening (Chat or summary open) | 1 |
| Answers by 12 devices, assuming on average 2 other devices have Chat open | ≈ 24 | 12 |
| Reminder | ≈ 14 | 2 |
| Summary opened by Admin | 1 | 0 |

Total ≈ 70–90 reads and ≈ 16 writes per event per team. Per member device: about 1–3 reads per event.
Inactive or backgrounded apps add **0**, because listeners stop when Chat is left and the app doesn't poll.

## 11. Edge cases

- **Roster changes / renamed slot:** answers keep the \`name\` snapshot. If the roster name for that \`SlotId\`
  differs from the snapshot and from the remembered name, show the current roster name and keep the answer.
- **Player removed (slot becomes "#NN Player"):** hide that player's row; keep the answer in the doc.
- **Player replaced in the same slot:** the old answer would carry over. The summary marks answers whose snapshot
  name differs from the current name with "was {old name}" so the Admin can check. Club teams can compare
  \`playerId\` instead, which is reliable.
- **Visiting friend:** answered from the expanded list. If the visitor is not on the roster, the Admin adds them to
  a free slot first (the borrow slice is reserved, \`PlayerSnapshot.Borrowed\`).
- **Several people answer for one child:** latest server write wins; the card shows that answer and that person's
  name. History keeps the last 5.
- **Concurrent writes:** each answer is a **transaction** (or a field-path update \`answers.s3 = {...}\`,
  \`history.s3 = [...]\`). A field-path update only touches that player's keys, so two parents answering for
  different children never overwrite each other. A transaction is needed when history is trimmed, and it retries
  on conflict. Never write the whole \`answers\` map from a client copy.
- **Same user on two devices:** fine; the remembered list is per device.
- **Multiple teams:** everything is per team (\`teamId\` in the path, remembered players and hidden cards keyed by
  team). The Chat team strip switches teams as today.
- **Deadline passed while offline:** the queued write is rejected by rules; the app tells the user "Answers closed".
- **Request edited after sending:** Admin can change title, time, location, deadline. The card reads these from the
  event doc, so no pointer update is needed.
- **Deleted request:** Admin deletes the event doc and soft-deletes the pointer message.
- **Team deleted:** add \`attendance/*\` to \`CloudTeamService.DeleteTeamAsOwner\` cleanup and to \`deleteClubTeamTree\`.
- **Members who turned off notifications** miss the push but see the card when they open Chat.
- **Admin answering for a parent:** allowed; the entry shows the Admin's name.

## 12. Test plan

**Rules (emulator, new \`firestore-tests/test/attendance.test.mjs\`)**
- Admin can create; member cannot; create with non-empty \`answers\` rejected.
- Member answers for one player: allowed. Answer stamped with another uid, client time, bad value, slot 0 or 17: rejected.
- Member changes two players in one write: allowed. Member changes \`title\`/\`status\` or deletes an answer: rejected.
- Member writes after \`answerBy\` or when \`status == 'closed'\`: rejected. Admin can still write.
- Non-member read/write rejected; paused team rejected; club admin with full control can create and close.
- Messages: Admin can create \`attendance_request\` / \`attendance_reminder\`; member cannot; member plain messages unchanged.

**Functions (\`functions/test\`)**
- \`sendChatNotification\` text and data for request and reminder; \`notify\` behaviour unchanged for broadcasts and chat.

**App unit tests (new \`tests/AttendanceTests\`, pure helpers)**
- Card state: remembered players first, collapsed vs expanded, closed/deadline state, latest answer and responder name.
- Remembered list update, max 6, per team.
- Apply-to-Field-View mapping (No → Absent, Yes from Absent → Bench, Maybe/none unchanged).
- Pointer parsing and old-version fallback text.

**Simulator / device (iPhone 13 iOS 27, iPhone SE iOS 26, one Android)**
- Admin creates each type; push arrives on another device; tapping opens the right team's Chat.
- First answer from expanded list; next request shows the child first; ✕ removes from remembered list.
- Mum answers Yes, dad answers No: dad's answer and name shown on both phones while Chat is open.
- Expand to answer for a visiting friend's child.
- Reminder push, rate limit, close/reopen, deadline.
- Apply to Field View before kick-off; no change while clock running.
- Offline answer then reconnect; paused team hides the card; local team shows nothing.
- Leave Chat and background the app: confirm no listener stays open (Firestore debug logging / usage meter
  \`Services/FirestoreUsageMeter.cs\`).
- Old app version shows the fallback message.

## 13. Phased plan and rough effort

| Phase | Scope | Effort |
|---|---|---|
| 1 | Data model, rules + emulator tests, \`sendChatNotification\` branches, pointer messages, Chat card collapsed/expanded, remembered players on device, answers with responder name, admin create page | 4–6 days |
| 2 | Admin summary, close/reopen/delete, reminder with rate limit, history (last 5), local deadline reminder, team delete cleanup, Help text | 2–3 days |
| 3 | Apply to Field View, link request to session, optional nominations voter setting | 2–3 days |
| 4 | TestFlight build, Andrew tests, then ask before rules/functions deploy and merge | 1 day |

Deploy order when approved: rules → functions → app. Old apps show the fallback text meanwhile.

## 14. Open questions for Andrew

1. Should members be able to hide a request card on their device before answering, or only after?
2. Default deadline: none, or for example the evening before?
3. Should "Maybe" count as available for Field View, or stay as the Admin's call (proposed)?
4. Nominations: keep "any member votes", or add the optional "only members who answered Yes" setting, given a
   second parent who didn't answer themselves couldn't vote?
5. Should an Admin's reminder go to everyone (proposed), even people who already answered?
6. Keep the short answer history (phase 2), or only the latest answer?
7. Should a club admin be able to create requests for a team (proposed: only when they have full control, same as other admin actions)?
