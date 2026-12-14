'use strict';
/**
 * Developer / club / advertiser broadcasts (docs/chat-broadcasts.md).
 *
 * One broadcast = one message copied into each target team's existing chat collection
 * (teams/{teamId}/messages/bc_{broadcastId}) by the server (Admin SDK). The app already listens to that
 * collection, so delivery adds NO client reads and no listeners. Clients can't create these messages
 * (firestore.rules), so a card can't be forged. Pure helpers + Admin-SDK fan-out; no firebase-functions
 * import, so tests and scripts/broadcast can use it directly.
 */

const { URL } = require('url');

const KIND = 'broadcast';
const SENDER_NAME = 'TurfTimer';
const SENDER_UID = 'turftimer';
const MAX_TITLE = 80;
const MAX_BODY = 400;
const MAX_LINK = 500;
const MAX_LABEL = 30;
const MAX_TEXT = 500; // same cap the rules put on a chat message, so old app versions show it fine
const MAX_TEAMS = 1000;
const DEFAULT_EXPIRY_DAYS = 30;
const MAX_EXPIRY_DAYS = 180;
const DAY = 86400000;
/** Sender types: only 'developer' is sendable today; 'club' and 'advertiser' are reserved (phases 2 and 3). */
const SENDER_TYPES = ['developer', 'club', 'advertiser'];

class BroadcastError extends Error {
    constructor(message) { super(message); this.name = 'BroadcastError'; }
}

// eslint-disable-next-line no-control-regex
const str = (v) => (typeof v === 'string' ? v.replace(/\r\n/g, '\n').replace(/[\u0000-\u0008\u000b\u000c\u000e-\u001f\u007f]/g, '').trim() : '');

function parseLink(v) {
    const s = str(v);
    if (!s) return '';
    if (s.length > MAX_LINK) throw new BroadcastError('link is too long (max ' + MAX_LINK + ').');
    let u;
    try { u = new URL(s); } catch { throw new BroadcastError('link must be a full https:// address.'); }
    if (u.protocol !== 'https:') throw new BroadcastError('link must start with https://.');
    if (u.username || u.password) throw new BroadcastError('link must not contain a user name or password.');
    return u.toString();
}

function parseExpiry(v, nowMs) {
    if (v === undefined || v === null || v === '') return nowMs + DEFAULT_EXPIRY_DAYS * DAY;
    const ms = typeof v === 'number' ? v : Date.parse(String(v));
    if (!Number.isFinite(ms)) throw new BroadcastError('expiresAt must be a date like 2027-02-01 or 2027-02-01T00:00:00+11:00.');
    if (ms <= nowMs) throw new BroadcastError('expiresAt must be in the future.');
    if (ms > nowMs + MAX_EXPIRY_DAYS * DAY) throw new BroadcastError('expiresAt can be at most ' + MAX_EXPIRY_DAYS + ' days away.');
    return ms;
}

function parseTarget(t) {
    const list = (a, what) => {
        if (!Array.isArray(a) || !a.length) throw new BroadcastError('target.' + what + ' must be a non-empty list.');
        const out = [...new Set(a.map((x) => String(x).trim()).filter(Boolean))];
        if (out.some((x) => x.includes('/'))) throw new BroadcastError('ids must not contain "/".');
        if (out.length > MAX_TEAMS) throw new BroadcastError('At most ' + MAX_TEAMS + ' ' + what + '.');
        return out;
    };
    const mode = t && t.mode;
    if (mode === 'all') return { mode: 'all' };
    if (mode === 'clubs') return { mode: 'clubs', clubIds: list(t.clubIds, 'clubIds') };
    if (mode === 'teams') return { mode: 'teams', teamIds: list(t.teamIds, 'teamIds') };
    throw new BroadcastError('target.mode must be "all", "clubs" or "teams".');
}

/** Validate and normalise a broadcast request. Throws BroadcastError with a message fit to show. */
function validateBroadcast(input, nowMs, randomSuffix) {
    const d = input || {};
    const senderType = d.senderType === undefined ? 'developer' : String(d.senderType);
    if (!SENDER_TYPES.includes(senderType)) throw new BroadcastError('Unknown senderType.');
    if (senderType !== 'developer') throw new BroadcastError('senderType "' + senderType + '" is not available yet.');
    const title = str(d.title);
    if (!title) throw new BroadcastError('title is required.');
    if (title.length > MAX_TITLE) throw new BroadcastError('title is too long (max ' + MAX_TITLE + ').');
    const body = str(d.body);
    if (body.length > MAX_BODY) throw new BroadcastError('body is too long (max ' + MAX_BODY + ').');
    const link = parseLink(d.link);
    const linkLabel = str(d.linkLabel) || (link ? 'Open' : '');
    if (linkLabel.length > MAX_LABEL) throw new BroadcastError('linkLabel is too long (max ' + MAX_LABEL + ').');
    if (!link && str(d.linkLabel)) throw new BroadcastError('linkLabel needs a link.');
    let id = str(d.id);
    if (id) {
        if (!/^[A-Za-z0-9_-]{3,40}$/.test(id)) throw new BroadcastError('id must be 3-40 letters, digits, - or _.');
    } else {
        id = 'b' + nowMs.toString(36) + (randomSuffix || Math.random().toString(36).slice(2, 6));
    }
    return {
        id, senderType, title, body, link, linkLabel,
        expiresAtMs: parseExpiry(d.expiresAt, nowMs),
        notify: d.notify === undefined ? true : d.notify === true,
        includePaused: d.includePaused === true,
        target: parseTarget(d.target),
    };
}

/** Readable text for old app versions (they show it as an ordinary chat message from TurfTimer). */
function fallbackText(b) {
    const parts = ['\u{1F4E3} ' + b.title];
    if (b.body) parts.push(b.body);
    if (b.link) parts.push(b.link);
    let t = parts.join('\n');
    if (t.length > MAX_TEXT) {
        const tail = b.link ? '\n' + b.link : '';
        const head = parts.slice(0, b.body ? 2 : 1).join('\n');
        t = head.slice(0, MAX_TEXT - tail.length - 1) + '\u2026' + tail;
    }
    return t.slice(0, MAX_TEXT);
}

function messageId(b) { return 'bc_' + b.id; }

/** The chat message written to each team. Keep in sync with firestore.rules (clients may not write these keys). */
function messageDoc(b, Timestamp, nowMs) {
    const m = {
        text: fallbackText(b),
        userId: SENDER_UID,
        senderName: SENDER_NAME,
        timestamp: Timestamp.fromMillis(nowMs),
        kind: KIND,
        senderType: b.senderType,
        broadcastId: b.id,
        title: b.title,
        expiresAt: Timestamp.fromMillis(b.expiresAtMs),
        sponsored: false,
        notify: b.notify,
    };
    if (b.body) m.body = b.body;
    if (b.link) { m.link = b.link; m.linkLabel = b.linkLabel; }
    return m;
}

function isDeveloperUid(uid, token, devDocData) {
    if (!uid) return false;
    if (token && token.developer === true) return true;
    const uids = devDocData && Array.isArray(devDocData.uids) ? devDocData.uids : [];
    return uids.includes(uid);
}

async function isDeveloper(db, auth) {
    if (!auth || !auth.uid) return false;
    if (auth.token && auth.token.developer === true) return true;
    const snap = await db.doc('config/developers').get();
    return isDeveloperUid(auth.uid, auth.token, snap.exists ? snap.data() : null);
}

const tsMs = (v) => (v && typeof v.toMillis === 'function' ? v.toMillis() : (typeof v === 'number' ? v : (typeof v === 'string' ? Date.parse(v) : NaN)));

/**
 * Teams a broadcast goes to. 'teams' = one read per id; 'all'/'clubs' = one scan of team metadata
 * (one read per team, projected to 3 fields). Teams whose trial/payment has lapsed are skipped
 * (they can't read chat) unless includePaused.
 */
async function resolveTargets(db, b, nowMs) {
    const rows = [];
    const push = (teamId, d) => rows.push({ teamId, teamName: String((d && d.teamName) || ''), clubId: String((d && d.clubId) || ''), paused: tsMs(d && d.accessUntil) <= nowMs });
    if (b.target.mode === 'teams') {
        const refs = b.target.teamIds.map((t) => db.doc('teams/' + t + '/metadata/info'));
        const snaps = refs.length ? await db.getAll(...refs) : [];
        snaps.forEach((s, i) => { if (s.exists) push(b.target.teamIds[i], s.data()); });
    } else {
        const q = await db.collectionGroup('metadata').select('teamName', 'clubId', 'accessUntil').get();
        for (const s of q.docs) {
            const p = s.ref.path.split('/');
            if (p.length !== 4 || p[0] !== 'teams' || p[2] !== 'metadata' || p[3] !== 'info') continue;
            const d = s.data();
            if (b.target.mode === 'clubs' && !b.target.clubIds.includes(String(d.clubId || ''))) continue;
            push(p[1], d);
        }
    }
    const unique = new Map(rows.map((r) => [r.teamId, r]));
    const all = [...unique.values()].sort((a, c) => a.teamId.localeCompare(c.teamId));
    const skippedPaused = b.includePaused ? [] : all.filter((r) => r.paused);
    const teams = b.includePaused ? all : all.filter((r) => !r.paused);
    if (teams.length > MAX_TEAMS) throw new BroadcastError('That would reach ' + teams.length + ' teams; the limit is ' + MAX_TEAMS + ' per broadcast.');
    return { teams, skippedPaused: skippedPaused.length };
}

/**
 * Send (or dry-run) a validated broadcast. Idempotent: a team that already has the message is skipped, so
 * re-running the same id retries only what failed. The same id with different content is refused.
 */
async function sendBroadcast(db, b, opts) {
    const { Timestamp, FieldValue } = opts;
    const nowMs = opts.nowMs || Date.now();
    const dryRun = opts.dryRun !== false;
    const { teams, skippedPaused } = await resolveTargets(db, b, nowMs);
    const summary = {
        broadcastId: b.id, dryRun, title: b.title, body: b.body, link: b.link, expiresAt: new Date(b.expiresAtMs).toISOString(),
        notify: b.notify, target: b.target, teamsTargeted: teams.length, skippedPaused,
        sampleTeams: teams.slice(0, 10).map((t) => t.teamName || t.teamId),
        fallbackText: fallbackText(b),
    };
    if (dryRun) return summary;
    if (!teams.length) throw new BroadcastError('No teams to send to.');

    const masterRef = db.doc('broadcasts/' + b.id);
    const sig = { title: b.title, body: b.body, link: b.link, expiresAtMs: b.expiresAtMs, notify: b.notify };
    const prev = await masterRef.get();
    if (prev.exists) {
        const p = prev.data();
        const same = p.title === sig.title && (p.body || '') === sig.body && (p.link || '') === sig.link && p.expiresAtMs === sig.expiresAtMs && p.notify === sig.notify;
        if (!same) throw new BroadcastError('A broadcast with id "' + b.id + '" was already sent with different content. Use a new id.');
    }
    const startMs = prev.exists ? (prev.data().createdAtMs || nowMs) : nowMs;
    await masterRef.set({
        ...sig, senderType: b.senderType, target: b.target, createdAtMs: startMs, createdBy: opts.sentBy || 'script',
        createdAt: Timestamp.fromMillis(startMs), status: 'sending',
    }, { merge: true });

    const doc = messageDoc(b, Timestamp, startMs);
    const results = { written: 0, alreadyThere: 0, failed: 0 };
    const failures = [];
    const writeOne = (t) => db.doc('teams/' + t.teamId + '/messages/' + messageId(b)).create(doc).then(
        () => { results.written += 1; },
        (e) => {
            if (e && (e.code === 6 || /already exists/i.test(String(e.message)))) results.alreadyThere += 1;
            else { results.failed += 1; failures.push(t.teamId); }
        }
    );
    // Individual creates (not one batch) so one failing or already-sent team doesn't affect the others.
    for (let k = 0; k < teams.length; k += 25) await Promise.all(teams.slice(k, k + 25).map(writeOne));
    await masterRef.set({
        status: results.failed ? 'partial' : 'sent', teamsTargeted: teams.length, written: results.written,
        alreadyThere: results.alreadyThere, failed: results.failed, finishedAt: FieldValue.serverTimestamp(),
    }, { merge: true });
    return { ...summary, dryRun: false, ...results, failedTeams: failures.slice(0, 20) };
}

module.exports = {
    KIND, SENDER_NAME, SENDER_UID, MAX_TITLE, MAX_BODY, MAX_TEXT, MAX_TEAMS, DEFAULT_EXPIRY_DAYS, MAX_EXPIRY_DAYS, SENDER_TYPES,
    BroadcastError, validateBroadcast, fallbackText, messageId, messageDoc, isDeveloperUid, isDeveloper, resolveTargets, sendBroadcast,
};
