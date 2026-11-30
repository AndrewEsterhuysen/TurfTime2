# Windows setup client (feature/windows-spike)

Setup-only Windows app for club back-office staff: clubs, teams, club players, kit and duties.
Game play, nominations, reports, push, QR scan, local (device-only) teams stay phone-only.
iOS and Android code paths are unchanged (every change is behind `DesktopMode.IsWindows` or `#if WINDOWS`).

## How it works
- `Platforms/Windows/Firebase/` implements `IFirebaseAuthService` and Plugin.Firebase's `IFirebaseFirestore`
  (and the document/collection/query/batch interfaces) over the Identity Toolkit, securetoken and Firestore REST APIs,
  using the signed-in user's ID token, so the Firestore rules apply exactly as on the phone. No admin credentials.
  Every existing service (CloudTeamService, ClubAdminService, ClubPlayerService, ...) runs unchanged on top.
- Registered only on Windows in `MauiProgram.cs`.
- Auth: anonymous sign-up on first use, refresh token afterwards. uid + refresh token are stored DPAPI-encrypted in
  `%LOCALAPPDATA%\User Name\com.andrewestherhuysen.turftime\Data\firebase-auth.bin`. A new anonymous user is only created
  when nothing is stored or the server definitively rejects the stored identity (never on a network blip).
- The API key is the iOS key from `GoogleService-Info.plist`; it works over REST when the request carries
  `X-Ios-Bundle-Identifier: com.andrewestherhuysen.turftime` (the key is restricted to the iOS bundle id).
- Realtime listeners are emulated by 8 s polling. Transactions are not supported (NominationService only, phone-only).
- Errors: failed Firestore calls and unhandled exceptions are appended to `%LOCALAPPDATA%\TurfTimer\windows-errors.log`.

## Identity
A Windows install is a new anonymous user. Ways in: redeem a club admin invite (Settings > Club admin), join a team with
its invite code, create a club/team, or Recover Owner Access with a Team Owner or Club Owner recovery code.
There is no cross-device account linking.

## Known gaps
- Tabs, windows and layout are phone layouts; nothing was redesigned for desktop.
- Local teams, QR import/scan, Game, Nominations, Reports, Timers, Options are hidden or show "Not available on Windows".
- Club Owner recovery: fixed on feature/club-admin (28 Nov): recovery no longer tries to take a team Admin seat. See 2026-11-28-club-recovery-and-player-edit.md.
- Distribution (unsigned dev build only): see 2026-11-27-windows-spike.md.

## Team chat on Windows (30 Nov)
- The shared `ChatPage` and `ChatService` run unchanged on Windows; same paths and schema as phones (`teams/{t}/messages`, reactions map, `isDeleted`, pin fields), so messages sync both ways. Rules unchanged and sufficient.
- The Chat tab shows for online team members (not for a club admin who is not on the team seat; join the team with its invite code first).
- Live updates: the `messages` listener is emulated by a 4 s poll **only while the chat page is open** (the page disposes the subscription in `OnDisappearing`). To keep reads low each tick is a 1-doc probe (newest message); the full 100-message query runs when the probe changed, plus every 5th tick (~20 s) to catch reactions/deletes/pins on older messages. Other listeners still poll at 8 s.
- Tested on the VM against ZZ Test U10: send, receive from another member (REST second uid), react, delete for everyone. Pin/Unpin needs a team Admin role and was not exercised on Windows (same REST code as mobile).
- Not on Windows: push notifications (FCM registration is skipped), unread badge on the Chat tab (it is driven by pushes), message sounds.
- Existing mobile limit kept as is: the listener and initial load fetch the OLDEST 100 messages (timestamp ascending, limit 100), so a team with over 100 messages will stop showing new ones on phones and Windows. Worth fixing separately (latest 100).
- Message actions use pointer press (click = actions sheet, hold ~0.5 s = reaction picker).
