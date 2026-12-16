const { onDocumentCreated, onDocumentWritten, onDocumentDeleted } = require('firebase-functions/v2/firestore');
const { onCall, onRequest, HttpsError } = require('firebase-functions/v2/https');
const { onSchedule } = require('firebase-functions/v2/scheduler');
const { initializeApp } = require('firebase-admin/app');
const { setGlobalOptions } = require('firebase-functions/v2');

// Node.js 20 was decommissioned on 2026-10-30; new deploys must use 22.
setGlobalOptions({ runtime: 'nodejs22' });
const { getFirestore, FieldValue, Timestamp } = require('firebase-admin/firestore');
const { getMessaging } = require('firebase-admin/messaging');
const broadcast = require('./broadcast');

initializeApp();

/** Teams with no activity for this many days are hard-deleted (owner left / abandoned). */
const DORMANT_TEAM_DAYS = 365;

/**
 * Single-controller lock: if the controlling Admin's heartbeat is older than this,
 * the scheduled function clears the lock so another Admin can take over.
 * Must be greater than the client heartbeat interval (currently ~45s).
 */
const CONTROLLER_STALE_MS = 90 * 1000;

/**
 * Resolve a human-readable team name for notification titles.
 * App stores metadata at teams/{teamId}/metadata/info.teamName — there is often
 * no root teams/{teamId} document. Never fail notification send on missing name.
 */
async function resolveTeamName(db, teamId) {
    try {
        const metaSnap = await db
            .collection('teams')
            .doc(teamId)
            .collection('metadata')
            .doc('info')
            .get();
        if (metaSnap.exists) {
            const meta = metaSnap.data() || {};
            if (meta.teamName && String(meta.teamName).trim()) {
                return String(meta.teamName).trim();
            }
            if (meta.name && String(meta.name).trim()) {
                return String(meta.name).trim();
            }
        }
    } catch (err) {
        console.warn(`[sendChatNotification] metadata read failed for ${teamId}:`, err.message);
    }

    try {
        const rootSnap = await db.collection('teams').doc(teamId).get();
        if (rootSnap.exists) {
            const data = rootSnap.data() || {};
            if (data.teamName && String(data.teamName).trim()) {
                return String(data.teamName).trim();
            }
            if (data.name && String(data.name).trim()) {
                return String(data.name).trim();
            }
        }
    } catch (err) {
        console.warn(`[sendChatNotification] root team read failed for ${teamId}:`, err.message);
    }

    return 'Your Team';
}

/**
 * Trigger: new chat message under teams/{teamId}/messages/{messageId}
 * Sends FCM push to all other members that have registered device tokens.
 */
exports.sendChatNotification = onDocumentCreated('teams/{teamId}/messages/{messageId}', async (event) => {
    try {
        const snapshot = event.data;
        if (!snapshot) {
            console.log('[sendChatNotification] No data associated with the event');
            return null;
        }

        const message = snapshot.data() || {};
        const teamId = event.params.teamId;
        const messageId = event.params.messageId;
        const senderId = message.userId || message.senderId || null;
        const senderLabel =
            (message.senderName && String(message.senderName).trim()) ||
            (senderId ? String(senderId).substring(0, 8) : 'Someone');
        const textPreview = (message.text && String(message.text).trim()) || 'New message';
        // Developer broadcast (docs/chat-broadcasts.md): optional push, shown as 'TurfTimer: <title>'.
        const isBroadcast = message.kind === 'broadcast';
        if (isBroadcast && message.notify === false) return null;

        console.log(`[sendChatNotification] New message in team ${teamId} from ${senderLabel} (id=${messageId})`);

        const db = getFirestore();
        const teamName = await resolveTeamName(db, teamId);
        console.log(`[sendChatNotification] Team title: ${teamName}`);

        // All team members' FCM tokens except the sender
        const membersSnapshot = await db
            .collection('teams')
            .doc(teamId)
            .collection('members')
            .get();

        const tokens = [];
        const tokenToMemberMap = {};
        let memberCount = 0;
        let skippedSender = 0;

        membersSnapshot.forEach((docSnap) => {
            memberCount += 1;
            const member = docSnap.data() || {};
            const memberId = docSnap.id;

            // Don't notify the sender (member doc id is the Firebase uid used in chat)
            if (senderId && (memberId === senderId || member.uid === senderId)) {
                skippedSender += 1;
                return;
            }

            if (member.fcmTokens && Array.isArray(member.fcmTokens)) {
                member.fcmTokens.forEach((token) => {
                    if (token && typeof token === 'string' && !tokenToMemberMap[token]) {
                        tokens.push(token);
                        tokenToMemberMap[token] = memberId;
                    }
                });
            } else if (member.fcmToken && typeof member.fcmToken === 'string') {
                // Legacy single-token field
                if (!tokenToMemberMap[member.fcmToken]) {
                    tokens.push(member.fcmToken);
                    tokenToMemberMap[member.fcmToken] = memberId;
                }
            }
        });

        const tokenPreview = tokens.map((t) => String(t).substring(0, 14) + '…').join(', ');
        console.log(
            `[sendChatNotification] Members=${memberCount}, skippedSender=${skippedSender}, ` +
            `tokens=${tokens.length} [${tokenPreview}]`
        );

        if (tokens.length === 0) {
            console.log('[sendChatNotification] No tokens to send to — ensure each device opened Chat once');
            return null;
        }

        // Polls (specs/polls.md): the pointer ('poll') and reminder ('poll_reminder') messages carry the push.
        let pollPush = null;
        if (message.kind === 'poll' || message.kind === 'poll_reminder') {
            let question = '';
            try {
                const pollSnap = await db.collection('teams').doc(teamId).collection('polls')
                    .doc(String(message.pollId || 'none')).get();
                question = pollSnap.exists ? String(pollSnap.get('question') || '') : '';
            } catch (err) {
                console.warn('[sendChatNotification] poll read failed:', err.message);
            }
            pollPush = require('./polls').pushFor(message, teamName, question);
        }

        const title = pollPush ? pollPush.title : (isBroadcast ? '📣 TurfTimer' : `💬 ${teamName}`);
        const body = pollPush ? pollPush.body : (isBroadcast
            ? String(message.title || textPreview)
            : `${senderLabel}: ${textPreview}`).substring(0, 180);
        const pushType = pollPush ? 'poll' : 'chat_message';

        // FCM multicast (max 500 tokens per call).
        //
        // No top-level `notification` block: that would force Android's system tray to
        // render without our full-color LargeIcon. Instead:
        //   - Android: high-priority *data* message → app posts notification with app icon
        //   - iOS:     APNs alert payload (system shows app icon automatically)
        const response = await getMessaging().sendEachForMulticast({
            tokens,
            data: {
                teamId: String(teamId),
                messageId: String(messageId),
                type: pushType,
                pollId: String(message.pollId || ''),
                title: String(title),
                body: String(body)
            },
            android: {
                priority: 'high',
                ttl: 3600 * 1000
                // intentionally no android.notification — client builds it with LargeIcon
            },
            // APNs: pure user-visible alert. Do NOT set content-available/mutable-content
            // unless we have a Notification Service Extension — those flags make iOS prefer
            // Notification Center delivery without a banner on many builds.
            apns: {
                headers: {
                    'apns-priority': '10',
                    'apns-push-type': 'alert'
                },
                payload: {
                    aps: {
                        alert: {
                            title,
                            body
                        },
                        sound: 'default',
                        badge: 1,
                        // iOS 15+: normal banner interruption (not passive/quiet)
                        'interruption-level': 'active'
                    },
                    // Custom keys alongside aps so iOS UserInfo always includes teamId
                    // (needed for Multi-Chat Team Chat Identifier unread flags).
                    teamId: String(teamId),
                    messageId: String(messageId),
                    type: pushType
                }
            }
        });

        console.log(
            `[sendChatNotification] Sent. Success=${response.successCount}, Failure=${response.failureCount}`
        );

        // Clean up invalid / unregistered tokens only (not transient / config errors)
        const failedTokens = [];
        response.responses.forEach((resp, idx) => {
            if (!resp.success) {
                const code = resp.error?.code || 'unknown';
                const msg = resp.error?.message || '';
                console.error('[sendChatNotification] Failure for token', tokens[idx]?.substring(0, 12), code, msg);

                // APNs key/cert missing or invalid in Firebase Console → iOS delivery always fails.
                if (code === 'messaging/third-party-auth-error') {
                    console.error(
                        '[sendChatNotification] APNs auth failed. Upload an APNs Authentication Key (.p8) in ' +
                        'Firebase Console → Project settings → Cloud Messaging → Apple app configuration. ' +
                        'Development builds need a key that covers the App ID com.andrewestherhuysen.turftime.'
                    );
                }

                if (
                    code === 'messaging/invalid-registration-token' ||
                    code === 'messaging/registration-token-not-registered'
                ) {
                    failedTokens.push(tokens[idx]);
                }
            }
        });

        if (failedTokens.length === 0) {
            return null;
        }

        console.log(`[sendChatNotification] Cleaning up ${failedTokens.length} invalid token(s)`);

        const memberTokensToRemove = {};
        failedTokens.forEach((token) => {
            const memberId = tokenToMemberMap[token];
            if (!memberId) return;
            if (!memberTokensToRemove[memberId]) {
                memberTokensToRemove[memberId] = [];
            }
            memberTokensToRemove[memberId].push(token);
        });

        const batch = db.batch();
        for (const [memberId, tokensToRemove] of Object.entries(memberTokensToRemove)) {
            const memberRef = db.collection('teams').doc(teamId).collection('members').doc(memberId);
            const memberDoc = await memberRef.get();
            if (!memberDoc.exists) continue;

            const memberData = memberDoc.data() || {};
            if (memberData.fcmTokens && Array.isArray(memberData.fcmTokens)) {
                const updatedTokens = memberData.fcmTokens.filter((t) => !tokensToRemove.includes(t));
                batch.update(memberRef, { fcmTokens: updatedTokens });
            } else if (memberData.fcmToken && tokensToRemove.includes(memberData.fcmToken)) {
                batch.update(memberRef, { fcmToken: FieldValue.delete() });
            }
        }

        await batch.commit();
        console.log(
            `[sendChatNotification] Cleaned invalid tokens from ${Object.keys(memberTokensToRemove).length} member(s)`
        );

        return null;
    } catch (error) {
        console.error('[sendChatNotification] Error sending notification:', error);
        return null;
    }
});

console.log('💬 Chat notification function loaded successfully (2nd Gen)');

/**
 * Callable function: requestAdminRecoveryEmail
 * (renamed from requestAdminCodeEmail to avoid a stuck Cloud Run name collision)
 *
 * Called by a team creator to trigger an email with their admin recovery reminder.
 * The plain-text admin code is NEVER stored in Firestore — only its SHA-256 hash is.
 *
 * Request payload: { teamId: string }
 * Returns: { status: "sent" | "not_found" | "error", teamName?: string }
 */
exports.requestAdminRecoveryEmail = onCall(async (request) => {
    const teamId = request.data?.teamId;

    if (!teamId || typeof teamId !== 'string') {
        throw new HttpsError('invalid-argument', 'teamId is required.');
    }

    try {
        const db = getFirestore();
        const metadataSnap = await db
            .collection('teams')
            .doc(teamId)
            .collection('metadata')
            .doc('info')
            .get();

        if (!metadataSnap.exists) {
            return { status: 'not_found' };
        }

        const metadata = metadataSnap.data();
        const teamName = metadata.teamName || teamId;
        const createdBy = metadata.createdBy || null;
        let creatorEmail = null;
        try {
            const secretsSnap = await db
                .collection('teams')
                .doc(teamId)
                .collection('secrets')
                .doc('info')
                .get();
            if (secretsSnap.exists) {
                creatorEmail = secretsSnap.data().creatorEmail || null;
            }
        } catch (secErr) {
            console.warn(`[requestAdminRecoveryEmail] secrets/info: ${secErr.message}`);
        }

        console.log(`[requestAdminRecoveryEmail] Recovery reminder requested for team ${teamId} (${teamName}) by uid ${createdBy}`);

        if (!creatorEmail) {
            console.log(`[requestAdminRecoveryEmail] No creatorEmail stored for team ${teamId} — skipping email`);
            return { status: 'sent', teamName };
        }

        // Write to the 'mail' collection — requires the Firebase "Trigger Email" extension
        await db.collection('mail').add({
            to: creatorEmail,
            message: {
                subject: `TurfTimer – Admin Recovery Reminder for ${teamName}`,
                text:
                    `Hi,\n\n` +
                    `You requested an Admin Recovery Code reminder for your TurfTimer team.\n\n` +
                    `Team Name: ${teamName}\n` +
                    `Team ID:   ${teamId}\n\n` +
                    `Your Admin Recovery Code was shown once when you created the team.\n` +
                    `For security reasons it is not stored and cannot be retrieved.\n\n` +
                    `If you have permanently lost the code, you will need to create a new team.\n\n` +
                    `– TurfTimer`,
                html:
                    `<p>Hi,</p>` +
                    `<p>You requested an Admin Recovery Code reminder for your TurfTimer team.</p>` +
                    `<table><tr><td><b>Team Name:</b></td><td>${teamName}</td></tr>` +
                    `<tr><td><b>Team ID:</b></td><td><code>${teamId}</code></td></tr></table>` +
                    `<p>Your Admin Recovery Code was shown once when you created the team.<br>` +
                    `For security reasons it is <b>not stored</b> and cannot be retrieved.</p>` +
                    `<p>If you have permanently lost the code, you will need to create a new team.</p>` +
                    `<p>– TurfTimer</p>`
            }
        });

        console.log(`[requestAdminRecoveryEmail] Mail document created for ${creatorEmail}`);
        return { status: 'sent', teamName };
    } catch (error) {
        console.error('[requestAdminRecoveryEmail] Error:', error);
        throw new HttpsError('internal', 'Could not process request.');
    }
});

// ── Dormant team cleanup ─────────────────────────────────────────────────────

/**
 * Best-effort last activity timestamp (ms since epoch) for a team.
 * Uses explicit lastActivityUtc / createdAt when present, else Firestore updateTime
 * on metadata + roster (covers games without extra client fields).
 */
async function resolveLastActivityMs(db, teamId, metaSnap) {
    let latest = 0;
    const meta = metaSnap.exists ? (metaSnap.data() || {}) : {};

    const asMs = (v) => {
        if (!v) return 0;
        if (typeof v.toMillis === 'function') return v.toMillis();
        if (v instanceof Date) return v.getTime();
        if (typeof v === 'string') {
            const t = Date.parse(v);
            return Number.isFinite(t) ? t : 0;
        }
        if (typeof v === 'number' && Number.isFinite(v)) return v;
        return 0;
    };

    latest = Math.max(latest, asMs(meta.lastActivityUtc), asMs(meta.lastActivityAt), asMs(meta.createdAt));
    if (metaSnap.exists && metaSnap.updateTime) {
        latest = Math.max(latest, metaSnap.updateTime.toMillis());
    }

    try {
        const rosterSnap = await db
            .collection('teams')
            .doc(teamId)
            .collection('roster')
            .doc('data')
            .get();
        if (rosterSnap.exists) {
            const r = rosterSnap.data() || {};
            latest = Math.max(latest, asMs(r.lastModifiedUtc), asMs(r.lastModified));
            if (rosterSnap.updateTime) {
                latest = Math.max(latest, rosterSnap.updateTime.toMillis());
            }
        }
    } catch (err) {
        console.warn(`[cleanupDormantTeams] roster read ${teamId}:`, err.message);
    }

    // No signal at all → treat as ancient so orphans get cleaned
    return latest > 0 ? latest : 0;
}

/** Delete all docs in a subcollection (batched). */
async function deleteSubcollection(db, teamId, subName) {
    const col = db.collection('teams').doc(teamId).collection(subName);
    let deleted = 0;
    // eslint-disable-next-line no-constant-condition
    while (true) {
        const page = await col.limit(200).get();
        if (page.empty) break;
        const batch = db.batch();
        page.docs.forEach((d) => batch.delete(d.ref));
        await batch.commit();
        deleted += page.size;
        if (page.size < 200) break;
    }
    return deleted;
}

/**
 * Hard-delete a team tree (admin SDK — bypasses client security rules).
 * Mirrors client owner-delete: invite indexes + members/messages/sessions/logs/public/roster/metadata/secrets.
 */
async function hardDeleteTeam(db, teamId, meta) {
    let inviteCode = '';
    try {
        const secretsSnap = await db
            .collection('teams')
            .doc(teamId)
            .collection('secrets')
            .doc('info')
            .get();
        if (secretsSnap.exists) {
            inviteCode = (secretsSnap.data().inviteCode && String(secretsSnap.data().inviteCode).trim().toUpperCase()) || '';
        }
        if (!inviteCode) {
            const inviteSnap = await db.collection('teams').doc(teamId).collection('secrets').doc('invite').get();
            if (inviteSnap.exists) {
                inviteCode = (inviteSnap.data().inviteCode && String(inviteSnap.data().inviteCode).trim().toUpperCase()) || '';
            }
        }
    } catch (secErr) {
        console.warn(`[cleanupDormantTeams] secrets/info ${teamId}:`, secErr.message);
    }
    const compact = inviteCode.replace(/[^A-Z0-9]/g, '');

    for (const code of [compact, inviteCode]) {
        if (!code) continue;
        try {
            await db.collection('invite_codes').doc(code).delete();
        } catch (err) {
            console.warn(`[cleanupDormantTeams] invite_codes/${code}:`, err.message);
        }
    }

    for (const sub of ['members', 'messages', 'sessions', 'logs', 'public', 'roster', 'metadata', 'secrets']) {
        try {
            const n = await deleteSubcollection(db, teamId, sub);
            if (n > 0) {
                console.log(`[cleanupDormantTeams] ${teamId}/${sub}: deleted ${n} docs`);
            }
        } catch (err) {
            console.warn(`[cleanupDormantTeams] ${teamId}/${sub}:`, err.message);
        }
    }

    // Known singleton paths (if any remain)
    for (const path of [
        ['roster', 'data'],
        ['public', 'invite'],
        ['metadata', 'info'],
        ['secrets', 'info'],
        ['secrets', 'invite'],
    ]) {
        try {
            await db.collection('teams').doc(teamId).collection(path[0]).doc(path[1]).delete();
        } catch (_) {
            /* ignore */
        }
    }

    try {
        await db.collection('teams').doc(teamId).delete();
    } catch (_) {
        /* root teams/{id} often does not exist */
    }
}

/**
 * Scheduled: release stale match controllers (multi-admin single-controller lock).
 *
 * Firebase data reads (cost fix): previously this job did collectionGroup('roster').get()
 * every minute (~N reads/min project-wide even with zero apps open → Cloud Run + Firestore
 * charges during testing). Now clients maintain activeControllers/{teamId} on claim/clear;
 * this job lists only that index (≈0 document reads when empty) then GETs those roster docs.
 *
 * Clients write controllerHeartbeatUtc on teams/{id}/roster/data while holding control.
 * Schedule: every 1 minute.
 * Deploy: firebase deploy --only functions:releaseStaleGameControllers --project turf-timer
 */
exports.releaseStaleGameControllers = onSchedule(
    {
        schedule: 'every 1 minutes',
        timeZone: 'UTC',
        memory: '256MiB',
        timeoutSeconds: 120,
        retryCount: 0,
    },
    async () => {
        const db = getFirestore();
        const cutoffMs = Date.now() - CONTROLLER_STALE_MS;
        console.log(
            `[releaseStaleGameControllers] Start cutoff=${new Date(cutoffMs).toISOString()} ` +
                `(stale=${CONTROLLER_STALE_MS / 1000}s)`
        );

        const indexSnap = await db.collection('activeControllers').get();
        let indexDocs = indexSnap.size;
        let checked = 0;
        let released = 0;
        let reconciled = 0;
        let errors = 0;

        for (const indexDoc of indexSnap.docs) {
            const teamId = indexDoc.id;
            checked += 1;

            try {
                const rosterRef = db
                    .collection('teams')
                    .doc(teamId)
                    .collection('roster')
                    .doc('data');
                const rosterSnap = await rosterRef.get();

                if (!rosterSnap.exists) {
                    await indexDoc.ref.delete();
                    reconciled += 1;
                    console.log(
                        `[releaseStaleGameControllers] Reconcile missing roster team=${teamId}`
                    );
                    continue;
                }

                const data = rosterSnap.data() || {};
                const controllerUid = String(data.controllerUid || '').trim();
                if (!controllerUid) {
                    await indexDoc.ref.delete();
                    reconciled += 1;
                    console.log(
                        `[releaseStaleGameControllers] Reconcile empty controller team=${teamId}`
                    );
                    continue;
                }

                const hbMs = resolveControllerHeartbeatMs(data);
                if (hbMs > cutoffMs) continue;

                console.log(
                    `[releaseStaleGameControllers] Releasing team=${teamId} ` +
                        `controller=${controllerUid.substring(0, 8)}… ` +
                        `heartbeat=${hbMs ? new Date(hbMs).toISOString() : 'missing'}`
                );

                await rosterRef.update({
                    controllerUid: '',
                    controllerDisplayName: '',
                    controlRequestUid: '',
                    controlRequestDisplayName: '',
                    controlRequestId: '',
                    controllerHeartbeatUtc: Timestamp.fromMillis(0),
                    lastModifiedUtc: FieldValue.serverTimestamp(),
                });
                await indexDoc.ref.delete();
                released += 1;
            } catch (err) {
                errors += 1;
                console.error(
                    `[releaseStaleGameControllers] Failed team=${teamId}:`,
                    err
                );
            }
        }

        console.log(
            `[releaseStaleGameControllers] Done indexDocs=${indexDocs} checked=${checked} ` +
                `released=${released} reconciled=${reconciled} errors=${errors}`
        );
        return null;
    }
);

/**
 * Prefer controllerHeartbeatUtc; fall back to lastModifiedUtc for older clients.
 * @returns {number} epoch ms, or 0 if unknown (treated as stale)
 */
function resolveControllerHeartbeatMs(data) {
    const hb = data.controllerHeartbeatUtc;
    if (hb && typeof hb.toMillis === 'function') {
        const ms = hb.toMillis();
        if (ms > 0) return ms;
    }
    if (hb && typeof hb.seconds === 'number') {
        const ms = hb.seconds * 1000;
        if (ms > 0) return ms;
    }
    const lm = data.lastModifiedUtc;
    if (lm && typeof lm.toMillis === 'function') {
        const ms = lm.toMillis();
        if (ms > 0) return ms;
    }
    if (lm && typeof lm.seconds === 'number') {
        const ms = lm.seconds * 1000;
        if (ms > 0) return ms;
    }
    return 0;
}

/**
 * Scheduled: delete shared teams with no roster/metadata activity for 12 months.
 *
 * Covers the case where the owner left without Delete: orphaned cloud teams
 * are removed after a long dormancy window so Firestore does not grow forever.
 *
 * Schedule: daily 03:15 Australia/Sydney (adjust if needed).
 * Deploy: firebase deploy --only functions:cleanupDormantTeams --project turf-timer
 */
exports.cleanupDormantTeams = onSchedule(

    {
        schedule: 'every day 03:15',
        timeZone: 'Australia/Sydney',
        memory: '512MiB',
        timeoutSeconds: 540,
        retryCount: 1,
    },
    async () => {
        const db = getFirestore();
        const cutoffMs = Date.now() - DORMANT_TEAM_DAYS * 24 * 60 * 60 * 1000;
        console.log(
            `[cleanupDormantTeams] Start cutoff=${new Date(cutoffMs).toISOString()} (${DORMANT_TEAM_DAYS} days)`
        );

        // All team metadata/info docs (no root teams/{id} document required)
        const metaGroup = await db.collectionGroup('metadata').get();
        let scanned = 0;
        let dormant = 0;
        let deleted = 0;
        let skipped = 0;
        let errors = 0;

        for (const doc of metaGroup.docs) {
            if (doc.id !== 'info') continue;
            const teamRef = doc.ref.parent.parent;
            if (!teamRef) continue;
            const teamId = teamRef.id;
            scanned += 1;

            try {
                const meta = doc.data() || {};
                if (meta.retainForever === true || meta.skipDormantCleanup === true) {
                    skipped += 1;
                    continue;
                }

                // Paywall: a paused team can't be active, so its dormancy clock starts when its
                // trial / paid access ends (server data is kept for a year after that).
                const activityMs = await resolveLastActivityMs(db, teamId, doc);
                const lastMs = require('./entitlement').dormancyReferenceMs(activityMs, meta);
                if (lastMs > cutoffMs) continue;

                dormant += 1;
                const teamName = meta.teamName || teamId;
                console.log(
                    `[cleanupDormantTeams] Deleting dormant team ${teamId} (${teamName}) ` +
                        `lastActivity=${lastMs ? new Date(lastMs).toISOString() : 'unknown'}`
                );
                await hardDeleteTeam(db, teamId, meta);
                deleted += 1;
            } catch (err) {
                errors += 1;
                console.error(`[cleanupDormantTeams] Failed ${teamId}:`, err);
            }
        }

        console.log(
            `[cleanupDormantTeams] Done scanned=${scanned} dormant=${dormant} ` +
                `deleted=${deleted} skipped=${skipped} errors=${errors}`
        );
        return null;
    }
);


/**
 * Keep teams/{teamId}/members/{uid}.uid equal to the doc id (the member's auth uid) so the
 * Select Team collection-group query (members where uid == me) finds every membership,
 * including docs written by older app builds or by Admins (promote) that never set uid.
 */
exports.stampMemberUid = onDocumentWritten('teams/{teamId}/members/{memberUid}', async (event) => {
    const after = event.data && event.data.after;
    if (!after || !after.exists) return;
    const { memberUid } = event.params;
    if ((after.get('uid') || '') === memberUid) return;
    await after.ref.set({ uid: memberUid }, { merge: true });
});

/**
 * Club Admin role (to-do item 8): keep teams/{teamId}/metadata/info.teamAdminCount equal to the
 * number of members with role 'admin'. Firestore rules read it to decide whether a club team is
 * club-managed (0: club Owner/Admins may edit it) or handed over (>0: club Owner/Admins read only).
 * Clients can't change the field. Recounts from scratch each time, so order of events doesn't matter.
 * Uses update() so it never recreates metadata during a team delete.
 */
exports.syncTeamAdminCount = onDocumentWritten('teams/{teamId}/members/{memberUid}', async (event) => {
    const before = event.data && event.data.before;
    const after = event.data && event.data.after;
    const roleBefore = before && before.exists ? before.get('role') : null;
    const roleAfter = after && after.exists ? after.get('role') : null;
    if (roleBefore === roleAfter) return; // profile/uid stamps don't change the count

    const { teamId } = event.params;
    const db = getFirestore();
    const teamRef = db.collection('teams').doc(teamId);
    const admins = await teamRef.collection('members').where('role', '==', 'admin').count().get();
    const count = admins.data().count;
    const metaRef = teamRef.collection('metadata').doc('info');
    try {
        const meta = await metaRef.get();
        if (!meta.exists || meta.get('teamAdminCount') === count) return;
        await metaRef.update({ teamAdminCount: count });
    } catch (err) {
        // NOT_FOUND: team deleted mid-cascade. Nothing to do.
        if (err && err.code === 5) return;
        throw err;
    }
});

/**
 * Club Admin role (to-do item 8): when a CLUB team's metadata/info is deleted (team Admin or a
 * club admin with full control deleting the team), remove the rest of the team tree, including
 * chat, which club admins may not read or delete themselves, plus its invite_codes entries.
 * Nickname teams keep the existing client-side owner delete.
 */
exports.deleteClubTeamTree = onDocumentDeleted('teams/{teamId}/metadata/info', async (event) => {
    const before = event.data;
    const clubId = before && before.exists !== false ? String(before.get('clubId') || '') : '';
    if (!clubId) return;
    const { teamId } = event.params;
    const db = getFirestore();
    const teamRef = db.collection('teams').doc(teamId);
    const codes = new Set();
    for (const id of ['info', 'invite']) {
        try {
            const snap = await teamRef.collection('secrets').doc(id).get();
            const code = snap.exists ? String(snap.get('inviteCode') || '').trim().toUpperCase() : '';
            if (code) {
                codes.add(code);
                codes.add(code.replace(/[^A-Z0-9]/g, ''));
            }
        } catch (err) {
            console.warn(`[deleteClubTeamTree] secrets/${id} ${teamId}:`, err.message);
        }
    }
    const byTeam = await db.collection('invite_codes').where('teamId', '==', teamId).get();
    byTeam.forEach((d) => codes.add(d.id));
    for (const code of codes) {
        if (!code) continue;
        const ref = db.collection('invite_codes').doc(code);
        const snap = await ref.get();
        if (snap.exists && snap.get('teamId') === teamId) await ref.delete();
    }
    await db.recursiveDelete(teamRef);
    console.log(`[deleteClubTeamTree] deleted club team ${teamId} (club ${clubId})`);
});


// ── Paywall phase 1 (Andrew, Dec 2026) ─────────────────────────────────────────────────
// See functions/entitlement.js. Ships with config/paywall.enforce OFF (missing doc = off).

const entitlement = require('./entitlement');
const clubJoin = require('./clubJoin');

let paywallConfigCache = null;
let paywallConfigCacheMs = 0;
async function readPaywallConfig(db) {
    // Small in-memory cache so busy metadata writes don't each read the config doc.
    if (paywallConfigCache && Date.now() - paywallConfigCacheMs < 60 * 1000) return paywallConfigCache;
    const snap = await db.doc('config/paywall').get();
    paywallConfigCache = entitlement.normalizeConfig(snap.exists ? snap.data() : null);
    paywallConfigCacheMs = Date.now();
    return paywallConfigCache;
}

function toTimestampUpdate(plan) {
    const update = {};
    for (const [k, ms] of Object.entries(plan.set)) update[k] = Timestamp.fromMillis(ms);
    for (const [k, v] of Object.entries(plan.flags || {})) update[k] = v;
    for (const k of plan.clear) update[k] = FieldValue.delete();
    return update;
}

/**
 * Stamp the free trial when a team first goes online (metadata created), and keep accessUntil in
 * step with trialEndsAt / paidUntil while enforcement is on. Ordinary metadata edits that don't touch
 * entitlement fields return without any extra read.
 */
exports.stampTeamEntitlement = onDocumentWritten('teams/{teamId}/metadata/info', async (event) => {
    const after = event.data && event.data.after;
    if (!after || !after.exists) return;
    const before = event.data.before;
    const a = after.data() || {};
    const b = before && before.exists ? before.data() || {} : null;
    if (b && a.trialEndsAt !== undefined && !entitlement.entitlementChanged(b, a)) return;

    const db = getFirestore();
    const config = await readPaywallConfig(db);
    const createdMs = after.createTime ? after.createTime.toMillis() : Date.now();
    const plan = entitlement.planEntitlement(a, config, Date.now(), createdMs);
    if (Object.keys(plan.set).length === 0 && Object.keys(plan.flags).length === 0 && plan.clear.length === 0) return;
    try {
        await after.ref.update(toTimestampUpdate(plan));
    } catch (err) {
        if (err && err.code === 5) return; // deleted meanwhile
        throw err;
    }
});

/**
 * config/paywall written (Admin SDK / console only): when enforce or trialDays changes, add or remove
 * accessUntil on every online team so the rules start / stop pausing lapsed teams. One pass over team
 * metadata per switch flip; nothing runs on a schedule.
 */
exports.applyPaywallConfig = onDocumentWritten(
    { document: 'config/paywall', timeoutSeconds: 540, memory: '512MiB' },
    async (event) => {
        const b = event.data && event.data.before && event.data.before.exists ? event.data.before.data() : null;
        const a = event.data && event.data.after && event.data.after.exists ? event.data.after.data() : null;
        const cb = entitlement.normalizeConfig(b);
        const ca = entitlement.normalizeConfig(a);
        paywallConfigCache = ca;
        paywallConfigCacheMs = Date.now();
        if (cb.enforce === ca.enforce && cb.announced === ca.announced) return;
        const db = getFirestore();
        const metas = await db.collectionGroup('metadata').get();
        let writer = db.bulkWriter();
        let changed = 0;
        const now = Date.now();
        for (const doc of metas.docs) {
            if (doc.id !== 'info') continue;
            const teamRef = doc.ref.parent.parent;
            if (!teamRef || teamRef.parent.id !== 'teams') continue;
            const createdMs = doc.createTime ? doc.createTime.toMillis() : now;
            // Teams that predate the trial stamp get a full trial from now (nobody is cut off by surprise).
            const plan = entitlement.planEntitlement(doc.data(), ca, now, doc.get('trialEndsAt') ? createdMs : now);
            if (Object.keys(plan.set).length === 0 && Object.keys(plan.flags).length === 0 && plan.clear.length === 0) continue;
            writer.update(doc.ref, toTimestampUpdate(plan));
            changed += 1;
        }
        await writer.close();
        console.log('[applyPaywallConfig] enforce=' + ca.enforce + ' announced=' + ca.announced + ' trialDays=' + ca.trialDays + ' teamsUpdated=' + changed);
    }
);

function joinErrorToHttps(err) {
    if (err instanceof clubJoin.JoinError) return new HttpsError(err.code, err.message);
    console.error('[clubJoin]', err);
    return new HttpsError('internal', 'Something went wrong. Try again.');
}

/** Club Owner / Club Admin: get (or rotate with regenerate:true) the club's team join code. */
exports.getClubJoinCode = onCall(async (request) => {
    try {
        return await clubJoin.getClubJoinCode(getFirestore(), request.auth && request.auth.uid, request.data, FieldValue);
    } catch (err) {
        throw joinErrorToHttps(err);
    }
});

/** Club Owner / Club Admin: invite a standalone team (by team id or its invite code) into the club. */
exports.inviteTeamToClub = onCall(async (request) => {
    try {
        return await clubJoin.inviteTeamToClub(getFirestore(), request.auth && request.auth.uid, request.data, FieldValue);
    } catch (err) {
        throw joinErrorToHttps(err);
    }
});

/** Team Admin: accept (moves the team into the club) or decline a pending club invite. */
exports.respondToClubInvite = onCall(async (request) => {
    try {
        return await clubJoin.respondToClubInvite(getFirestore(), request.auth && request.auth.uid, request.data, FieldValue);
    } catch (err) {
        throw joinErrorToHttps(err);
    }
});

/** Team Admin: preview (confirm:false) or move (confirm:true) their standalone team into a club. */
exports.joinTeamToClub = onCall(async (request) => {
    try {
        return await clubJoin.joinTeamToClub(getFirestore(), request.auth && request.auth.uid, request.data, FieldValue);
    } catch (err) {
        throw joinErrorToHttps(err);
    }
});


/**
 * Developer-only: send (or dry-run) a broadcast to all, chosen clubs or chosen teams (docs/chat-broadcasts.md).
 * Allowed: custom claim developer=true, or the caller's uid listed in config/developers.uids (server-only doc).
 * Defaults to a DRY RUN; pass dryRun:false to send. Writes one chat message per team (Admin SDK); clients cannot.
 */
exports.sendBroadcast = onCall({ timeoutSeconds: 300 }, async (request) => {
    const db = getFirestore();
    if (!request.auth) throw new HttpsError('unauthenticated', 'Sign in first.');
    if (!(await broadcast.isDeveloper(db, request.auth))) {
        throw new HttpsError('permission-denied', 'Only the TurfTimer developer can send broadcasts.');
    }
    try {
        const b = broadcast.validateBroadcast(request.data, Date.now());
        return await broadcast.sendBroadcast(db, b, {
            Timestamp, FieldValue, dryRun: request.data?.dryRun !== false, sentBy: request.auth.uid,
        });
    } catch (err) {
        if (err instanceof broadcast.BroadcastError) throw new HttpsError('invalid-argument', err.message);
        console.error('[sendBroadcast]', err);
        throw new HttpsError('internal', 'Broadcast failed.');
    }
});


// ── Polls (specs/polls.md) ──────────────────────────────────────────────────────────────────────
// onPollWritten: logs a poll's final results into teams/{t}/pollLog/{season} when it closes (or is deleted
// while open with answers), and keeps its Cloud Tasks deadline task in step (create / edit / close /
// reopen / delete). closePollAtDeadline: the task target; closes that one poll if it is still open.

const polls = require('./polls');
const pollTasks = require('./pollTasks');

exports.onPollWritten = onDocumentWritten(
    { document: 'teams/{teamId}/polls/{pollId}', retry: true },
    async (event) => {
        // Don't retry forever: give up on events older than an hour.
        if (event.time && Date.now() - Date.parse(event.time) > 3600 * 1000) {
            console.warn('[polls] dropping stale event', event.id);
            return;
        }
        const { teamId, pollId } = event.params;
        const before = event.data && event.data.before && event.data.before.exists ? event.data.before.data() : null;
        const after = event.data && event.data.after && event.data.after.exists ? event.data.after.data() : null;
        await polls.handlePollWrite(getFirestore(), teamId, pollId, before, after, Date.now(),
            { api: pollTasks.tasksApi(), Timestamp, FieldValue });
    }
);

exports.closePollAtDeadline = onRequest({ invoker: 'public' }, async (req, res) => {
    if (req.method !== 'POST') {
        res.status(405).send('POST only');
        return;
    }
    if (!(await pollTasks.verifyTaskRequest(req))) {
        res.status(403).send('forbidden');
        return;
    }
    const body = typeof req.body === 'object' && req.body ? req.body : {};
    if (!polls.validTaskBody(body)) {
        res.status(400).send('bad request');
        return;
    }
    const db = getFirestore();
    const outcome = await polls.closeAtDeadline(db, body, Date.now(), { Timestamp, FieldValue });
    if (outcome === 'hop') {
        // Deadline more than 30 days out: queue the next hop and remember it.
        const scheduleMs = Math.min(body.closesAtMs, Date.now() + polls.MAX_TASK_AHEAD_MS);
        const name = await pollTasks.tasksApi().enqueue({ ...body, scheduleMs });
        const ref = db.collection('teams').doc(body.teamId).collection('polls').doc(body.pollId);
        await polls.storeTaskState(ref, { closeTaskName: name, closeTaskState: 'scheduled' });
    }
    console.log('[closePollAtDeadline]', body.teamId, body.pollId, outcome);
    res.status(200).json({ outcome });
});
