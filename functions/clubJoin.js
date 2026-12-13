'use strict';
/**
 * Club team join code (paywall phase 1, Andrew Dec 2026).
 *
 * A standalone (nickname) online team can move into a club with both sides' consent:
 *   1. A club Owner / Club Admin gets the club's join code (getClubJoinCode callable) and shares it.
 *   2. A team Admin of the standalone team enters it (joinTeamToClub, confirm:false = preview of the
 *      club name) and confirms (confirm:true). The server moves the team into the club.
 * Nothing else changes: members, roster, chat, sessions, stats and the team's own trial/paidUntil stay;
 * the coach stays team Admin and becomes a club member with coachTeamId = this team.
 * Only a team Admin of the team can do this, so nobody can pull in someone else's team.
 *
 * Storage (Admin SDK only, rules deny clients):
 *   club_join_codes/{CODE}          { clubId, createdBy, createdAt }
 *   clubs/{clubId}/private/teamJoin { code, createdBy, createdAt }
 */

const CODE_ALPHABET = 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789'; // no 0/O/1/I
const CODE_LEN = 8;

class JoinError extends Error {
    constructor(code, message) {
        super(message);
        this.code = code; // maps to HttpsError codes
    }
}

function normalizeCode(raw) {
    return String(raw || '').toUpperCase().replace(/[^A-Z0-9]/g, '');
}

function formatCode(code) {
    const c = normalizeCode(code);
    return c.length === CODE_LEN ? c.slice(0, 4) + '-' + c.slice(4) : c;
}

function randomCode(rand) {
    const r = rand || ((n) => require('crypto').randomInt(n));
    let s = '';
    for (let i = 0; i < CODE_LEN; i++) s += CODE_ALPHABET[r(CODE_ALPHABET.length)];
    return s;
}

async function clubRole(db, clubId, uid) {
    const meta = await db.doc('clubs/' + clubId + '/metadata/info').get();
    if (!meta.exists) return { exists: false, role: null, clubName: '' };
    const clubName = String(meta.get('clubName') || '');
    if (meta.get('createdBy') === uid) return { exists: true, role: 'owner', clubName };
    const m = await db.doc('clubs/' + clubId + '/members/' + uid).get();
    const role = m.exists ? String(m.get('role') || '').toLowerCase() : null;
    return { exists: true, role, clubName };
}

/** Club Owner / Club Admin: return the club's current join code, creating or rotating it. */
async function getClubJoinCode(db, uid, data, FieldValue) {
    if (!uid) throw new JoinError('unauthenticated', 'Sign in first.');
    const clubId = String((data && data.clubId) || '').trim();
    if (!clubId) throw new JoinError('invalid-argument', 'clubId is required.');
    const rotate = !!(data && data.regenerate);
    const cr = await clubRole(db, clubId, uid);
    if (!cr.exists) throw new JoinError('not-found', 'Club not found.');
    if (cr.role !== 'owner' && cr.role !== 'admin') {
        throw new JoinError('permission-denied', 'Only the club Owner or a Club Admin can see the club join code.');
    }
    const privRef = db.doc('clubs/' + clubId + '/private/teamJoin');
    const priv = await privRef.get();
    const existing = priv.exists ? normalizeCode(priv.get('code')) : '';
    if (existing && !rotate) return { code: formatCode(existing), clubId, clubName: cr.clubName };

    for (let attempt = 0; attempt < 5; attempt++) {
        const code = randomCode();
        const codeRef = db.collection('club_join_codes').doc(code);
        const ok = await db.runTransaction(async (tx) => {
            const snap = await tx.get(codeRef);
            if (snap.exists) return false;
            tx.set(codeRef, { clubId, createdBy: uid, createdAt: FieldValue.serverTimestamp() });
            tx.set(privRef, { code, createdBy: uid, createdAt: FieldValue.serverTimestamp() });
            if (existing) tx.delete(db.collection('club_join_codes').doc(existing));
            return true;
        });
        if (ok) return { code: formatCode(code), clubId, clubName: cr.clubName };
    }
    throw new JoinError('internal', 'Could not create a join code. Try again.');
}

const INVITE_DAYS = 7;

/**
 * Moves a standalone team into a club (shared by the join-code flow and accepting an invite).
 * Keeps members, roster, chat, sessions, stats and the team's own trial/paidUntil. The caller (a team
 * Admin) stays team Admin and becomes a club member with coachTeamId = this team.
 */
async function moveTeamIntoClub(db, { uid, teamId, clubId, clubName, teamName, memberSnap, FieldValue, action }) {
    const metaRef = db.doc('teams/' + teamId + '/metadata/info');
    const invites = await db.collection('invite_codes').where('teamId', '==', teamId).get();
    const clubMemberRef = db.doc('clubs/' + clubId + '/members/' + uid);
    const publicRef = db.doc('teams/' + teamId + '/public/invite');

    await db.runTransaction(async (tx) => {
        const m = await tx.get(metaRef);
        if (!m.exists) throw new JoinError('not-found', 'Team not found.');
        if (String(m.get('clubId') || '')) throw new JoinError('failed-precondition', 'This team is already in a club.');
        const cm = await tx.get(clubMemberRef);
        const pub = await tx.get(publicRef);
        tx.update(metaRef, {
            clubId,
            clubName,
            kind: 'clubbed',
            joinedClubAt: FieldValue.serverTimestamp(),
            joinedClubBy: uid,
            clubInvite: FieldValue.delete(),
        });
        invites.forEach((d) => tx.set(d.ref, { clubId, clubName }, { merge: true }));
        if (pub.exists) tx.set(publicRef, { clubId, clubName }, { merge: true });
        if (!cm.exists) {
            tx.set(clubMemberRef, {
                uid,
                role: 'member',
                coachTeamId: teamId,
                joinedViaTeamId: teamId,
                displayName: String(memberSnap.get('displayName') || ''),
                addedAt: FieldValue.serverTimestamp(),
            });
        } else if (!String(cm.get('coachTeamId') || '')) {
            tx.set(clubMemberRef, { coachTeamId: teamId }, { merge: true });
        }
        tx.set(db.collection('clubs/' + clubId + '/auditLog').doc(), {
            action: action || 'team_joined_club',
            actorUid: uid,
            teamId,
            teamName,
            at: FieldValue.serverTimestamp(),
        });
    });
}

/** A team id, or one of its invite codes, to a team that exists. */
async function resolveTeam(db, ref) {
    const raw = String(ref || '').trim();
    if (!raw) throw new JoinError('invalid-argument', 'Enter the team ID or its invite code.');
    if (!raw.includes('/')) {
        const byId = await db.doc('teams/' + raw + '/metadata/info').get();
        if (byId.exists) return { teamId: raw, meta: byId };
    }
    const upper = raw.toUpperCase();
    for (const key of [upper, normalizeCode(upper)]) {
        if (!key) continue;
        const inv = await db.collection('invite_codes').doc(key).get();
        const teamId = inv.exists ? String(inv.get('teamId') || '') : '';
        if (teamId) {
            const meta = await db.doc('teams/' + teamId + '/metadata/info').get();
            if (meta.exists) return { teamId, meta };
        }
    }
    throw new JoinError('not-found', 'No team found for that ID or invite code.');
}

/**
 * Club Owner / Club Admin: invite a standalone online team into the club. The team's Admin has to
 * accept (respondToClubInvite); nothing moves until then. One pending invite per team (a newer one
 * replaces it); it expires after 7 days.
 */
async function inviteTeamToClub(db, uid, data, FieldValue, nowMs) {
    if (!uid) throw new JoinError('unauthenticated', 'Sign in first.');
    const clubId = String((data && data.clubId) || '').trim();
    if (!clubId) throw new JoinError('invalid-argument', 'clubId is required.');
    const cr = await clubRole(db, clubId, uid);
    if (!cr.exists) throw new JoinError('not-found', 'Club not found.');
    if (cr.role !== 'owner' && cr.role !== 'admin') {
        throw new JoinError('permission-denied', 'Only the club Owner or a Club Admin can invite a team.');
    }
    const { teamId, meta } = await resolveTeam(db, data && data.team);
    if (String(meta.get('clubId') || '')) throw new JoinError('failed-precondition', 'That team is already in a club.');
    const teamName = String(meta.get('teamName') || teamId);
    const { Timestamp } = require('firebase-admin/firestore');
    const now = nowMs || Date.now();
    await meta.ref.update({
        clubInvite: {
            clubId,
            clubName: cr.clubName,
            invitedAt: Timestamp.fromMillis(now),
            expiresAt: Timestamp.fromMillis(now + INVITE_DAYS * 24 * 60 * 60 * 1000),
        },
    });
    await db.collection('clubs/' + clubId + '/auditLog').add({
        action: 'team_invited', actorUid: uid, teamId, teamName, at: FieldValue.serverTimestamp(),
    });
    return { status: 'invited', teamId, teamName, clubId, clubName: cr.clubName };
}

/**
 * Team Admin: accept or decline the pending club invite. Accepting moves the team (same as the
 * join-code flow); declining just clears the invite.
 */
async function respondToClubInvite(db, uid, data, FieldValue, nowMs) {
    if (!uid) throw new JoinError('unauthenticated', 'Sign in first.');
    const teamId = String((data && data.teamId) || '').trim();
    if (!teamId) throw new JoinError('invalid-argument', 'teamId is required.');
    const memberSnap = await db.doc('teams/' + teamId + '/members/' + uid).get();
    if (!memberSnap.exists || String(memberSnap.get('role') || '').toLowerCase() !== 'admin') {
        throw new JoinError('permission-denied', 'Only a team Admin of this team can answer a club invite.');
    }
    const metaRef = db.doc('teams/' + teamId + '/metadata/info');
    const meta = await metaRef.get();
    if (!meta.exists) throw new JoinError('not-found', 'Team not found.');
    const invite = meta.get('clubInvite');
    if (!invite || !invite.clubId) throw new JoinError('failed-precondition', 'There is no club invite for this team.');
    if (!(data && data.accept === true)) {
        await metaRef.update({ clubInvite: FieldValue.delete() });
        return { status: 'declined', teamId, teamName: String(meta.get('teamName') || teamId), clubId: invite.clubId, clubName: String(invite.clubName || '') };
    }
    if (String(meta.get('clubId') || '')) {
        await metaRef.update({ clubInvite: FieldValue.delete() });
        throw new JoinError('failed-precondition', 'This team is already in a club.');
    }
    const expiresMs = invite.expiresAt && invite.expiresAt.toMillis ? invite.expiresAt.toMillis() : 0;
    if (expiresMs <= (nowMs || Date.now())) {
        await metaRef.update({ clubInvite: FieldValue.delete() });
        throw new JoinError('failed-precondition', 'That invite has expired. Ask the club to send a new one.');
    }
    const clubMeta = await db.doc('clubs/' + invite.clubId + '/metadata/info').get();
    if (!clubMeta.exists) {
        await metaRef.update({ clubInvite: FieldValue.delete() });
        throw new JoinError('not-found', 'That club no longer exists.');
    }
    const clubName = String(clubMeta.get('clubName') || '');
    const teamName = String(meta.get('teamName') || teamId);
    await moveTeamIntoClub(db, { uid, teamId, clubId: invite.clubId, clubName, teamName, memberSnap, FieldValue, action: 'team_joined_club_by_invite' });
    return { status: 'success', teamId, teamName, clubId: invite.clubId, clubName };
}

/**
 * Team Admin: preview (confirm false) or move (confirm true) their standalone team into the club
 * named by a join code.
 */
async function joinTeamToClub(db, uid, data, FieldValue) {
    if (!uid) throw new JoinError('unauthenticated', 'Sign in first.');
    const teamId = String((data && data.teamId) || '').trim();
    const code = normalizeCode(data && data.code);
    if (!teamId || !code) throw new JoinError('invalid-argument', 'teamId and code are required.');

    const memberSnap = await db.doc('teams/' + teamId + '/members/' + uid).get();
    if (!memberSnap.exists || String(memberSnap.get('role') || '').toLowerCase() !== 'admin') {
        throw new JoinError('permission-denied', 'Only a team Admin of this team can move it into a club.');
    }
    const metaRef = db.doc('teams/' + teamId + '/metadata/info');
    const meta = await metaRef.get();
    if (!meta.exists) throw new JoinError('not-found', 'Team not found.');
    if (String(meta.get('clubId') || '')) {
        throw new JoinError('failed-precondition', 'This team is already in a club.');
    }
    const codeSnap = await db.collection('club_join_codes').doc(code).get();
    if (!codeSnap.exists) throw new JoinError('not-found', 'That club code is not valid. Ask the club for a new one.');
    const clubId = String(codeSnap.get('clubId') || '');
    const clubMeta = await db.doc('clubs/' + clubId + '/metadata/info').get();
    if (!clubId || !clubMeta.exists) throw new JoinError('not-found', 'That club no longer exists.');
    // A rotated code is no longer valid even if its index doc somehow survived.
    const priv = await db.doc('clubs/' + clubId + '/private/teamJoin').get();
    if (!priv.exists || normalizeCode(priv.get('code')) !== code) {
        throw new JoinError('not-found', 'That club code is not valid. Ask the club for a new one.');
    }
    const clubName = String(clubMeta.get('clubName') || '');
    const teamName = String(meta.get('teamName') || teamId);
    if (!(data && data.confirm === true)) {
        return { status: 'preview', teamId, teamName, clubId, clubName };
    }

    await moveTeamIntoClub(db, { uid, teamId, clubId, clubName, teamName, memberSnap, FieldValue, action: 'team_joined_club' });
    return { status: 'success', teamId, teamName, clubId, clubName };
}

module.exports = { JoinError, normalizeCode, formatCode, randomCode, getClubJoinCode, joinTeamToClub,
    inviteTeamToClub, respondToClubInvite, INVITE_DAYS, CODE_LEN };
