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

1. In the Firebase console for **turf-timer** (Blaze), enable **Storage**.
2. Location trade-off:
   - **United States (e.g. us-central1):** stays on the free egress allowance for most of the early traffic.
   - **australia-southeast1 (Sydney):** closer for Australian users, but egress is billed at about **$0.12 / GB**. A typical 200–400 KB photo is a fraction of a cent.
3. Deploy rules only after Andrew says so:

```
firebase deploy --only storage,firestore:rules --project turf-timer
```

Until Storage is enabled, the app shows a failed send with Retry. The default bucket name in the app config is `turf-timer.firebasestorage.app`.
