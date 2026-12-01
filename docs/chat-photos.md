# Chat photos (camera and gallery)

Team chat can attach photos from the camera or the system photo picker. The iOS share-sheet extension is a later phase and is not in this branch.

## Client

- Photos are resized on the device to a 1600 px long edge (JPEG ~80%, target 150–400 KB) plus a 320 px thumbnail. Re-encoding strips EXIF and location.
- Upload uses the Firebase Storage REST API with the signed-in user's ID token (no native Storage SDK).
- Storage paths: `teams/{teamId}/chat/{messageId}/full.jpg` and `thumb.jpg`.
- `messageId` is `{authorUid}_{guid}` so Storage rules can require the uploader to own the path (the file is uploaded before the Firestore message exists).
- The message document stores `imagePath`, `thumbPath`, `imageWidth`, `imageHeight`, and an optional caption in `text` (may be empty).
- The listener still loads only the latest 100 messages.

## Rules (not deployed)

- `storage.rules` and the Firestore create-rule change in `firestore.rules` are in this PR. Do not deploy until Storage is provisioned and Andrew approves.
- `firebase.json` now has a `storage.rules` section.

## Provisioning Storage

Done 1 Dec 2026 (Australia/Sydney). Default bucket `turf-timer.firebasestorage.app` was created in **US-CENTRAL1** (Always Free tier for new default buckets).

Rules deployed the same day (not the stale branch `firestore.rules` as-is):

- Storage: `projects/turf-timer/rulesets/2dba8b52-61e7-42e4-9610-28719f88dc08`
- Firestore: `projects/turf-timer/rulesets/819e4652-2f8e-49d9-be66-fe97efa12198` — live production ruleset `029c0d45-b6eb-45a8-8043-463a414b71a8` plus only the chat-photo create-rule change (the branch was behind production club-admin invites, audit log, and related helpers).
