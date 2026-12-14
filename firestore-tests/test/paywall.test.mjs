// Paywall phase 1 (Andrew, Dec 2026). Run via npm test (emulator only).
//   - Entitlement fields on team metadata are server-only (create and update).
//   - config/paywall, club_join_codes and clubs/*/private are server-only.
//   - Switch off (no accessUntil): nothing changes. Switch on: a team whose accessUntil has passed is
//     paused (cloud reads/writes blocked, deletes still allowed), an entitled team works.
//   - Club join code: only club Owner/Admin get a code; only a team Admin of a standalone team can
//     move it in (preview, then confirm); data, roles and entitlement stay; rotated codes stop working.
import { test, before, after, beforeEach } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { initializeTestEnvironment, assertSucceeds, assertFails } from '@firebase/rules-unit-testing';
import { doc, getDoc, setDoc, updateDoc, deleteDoc, addDoc, collection, Timestamp, getDocs } from 'firebase/firestore';

const require = createRequire(new URL('../../functions/package.json', import.meta.url));
const { initializeApp, deleteApp } = require('firebase-admin/app');
const { getFirestore, FieldValue } = require('firebase-admin/firestore');
const clubJoin = require('./clubJoin.js');
const entitlement = require('./entitlement.js');

const PROJECT = 'demo-turftimer-paywall';
let env;
let adminApp;
let adb;
const T = 'tp';      // standalone (nickname) team, coach is admin
const CT = 'tclub';  // club team
const C = 'c1';
const inDays = (d) => Timestamp.fromMillis(Date.now() + d * 86400000);

before(async () => {
  env = await initializeTestEnvironment({
    projectId: PROJECT,
    firestore: { rules: readFileSync(new URL('../../firestore.rules', import.meta.url), 'utf8') },
  });
  adminApp = initializeApp({ projectId: PROJECT }, 'paywall-admin');
  adb = getFirestore(adminApp);
});
after(async () => { await env.cleanup(); await deleteApp(adminApp); });
const seed = (fn) => env.withSecurityRulesDisabled(async (ctx) => fn(ctx.firestore()));
const as = (uid) => env.authenticatedContext(uid).firestore();

beforeEach(async () => {
  await env.clearFirestore();
  await seed(async (db) => {
    await setDoc(doc(db, 'clubs/' + C + '/metadata/info'), { clubName: 'FC', createdBy: 'cowner' });
    await setDoc(doc(db, 'clubs/' + C + '/members/cowner'), { uid: 'cowner', role: 'owner' });
    await setDoc(doc(db, 'clubs/' + C + '/members/cadmin'), { uid: 'cadmin', role: 'admin' });
    await setDoc(doc(db, 'clubs/' + C + '/members/cmember'), { uid: 'cmember', role: 'member' });
    await setDoc(doc(db, 'teams/' + T + '/metadata/info'), {
      teamName: 'Solo', createdBy: 'coach', teamAdminCount: 1, trialEndsAt: inDays(300), onlineSince: inDays(-65),
    });
    await setDoc(doc(db, 'teams/' + T + '/members/coach'), { uid: 'coach', role: 'admin', displayName: 'Coach' });
    await setDoc(doc(db, 'teams/' + T + '/members/parent'), { uid: 'parent', role: 'member' });
    await setDoc(doc(db, 'teams/' + T + '/roster/data'), { version: 2, players: [{ name: 'A' }] });
    await setDoc(doc(db, 'teams/' + T + '/messages/m1'), { userId: 'parent', text: 'hi', timestamp: Timestamp.now() });
    await setDoc(doc(db, 'teams/' + T + '/sessions/s1'), { endTime: inDays(-3) });
    await setDoc(doc(db, 'teams/' + T + '/logs/l1'), { x: 1 });
    await setDoc(doc(db, 'teams/' + T + '/details/kit'), { shirt: 'red' });
    await setDoc(doc(db, 'teams/' + T + '/details/location'), { venue: 'Park' });
    await setDoc(doc(db, 'invite_codes/INV1'), { teamId: T, teamName: 'Solo', createdBy: 'coach' });
    await setDoc(doc(db, 'teams/' + T + '/public/invite'), { teamId: T, createdBy: 'coach' });
    await setDoc(doc(db, 'teams/' + CT + '/metadata/info'), {
      teamName: 'Club team', createdBy: 'cadmin', clubId: C, clubName: 'FC', kind: 'clubbed', teamAdminCount: 1,
    });
    await setDoc(doc(db, 'teams/' + CT + '/members/coach2'), { uid: 'coach2', role: 'admin' });
  });
});

const setAccess = (teamId, ts) => seed((db) => updateDoc(doc(db, 'teams/' + teamId + '/metadata/info'), { accessUntil: ts }));

// ── Server-only fields ───────────────────────────────────────────────────────────────
test('clients cannot create team metadata with entitlement fields', async () => {
  for (const f of ['trialEndsAt', 'paidUntil', 'accessUntil', 'onlineSince', 'paywallAnnounced', 'clubInvite', 'joinedClubAt']) {
    await assertFails(setDoc(doc(as('u1'), 'teams/new' + f + '/metadata/info'),
      { teamName: 'X', createdBy: 'u1', teamAdminCount: 0, [f]: f === 'paywallAnnounced' ? true : inDays(9999) }));
  }
  await assertSucceeds(setDoc(doc(as('u1'), 'teams/newok/metadata/info'), { teamName: 'X', createdBy: 'u1', teamAdminCount: 0 }));
});

test('team admin cannot change, add or remove entitlement fields; other edits still work', async () => {
  const db = as('coach');
  const ref = doc(db, 'teams/' + T + '/metadata/info');
  await assertFails(updateDoc(ref, { trialEndsAt: inDays(9999) }));
  await assertFails(updateDoc(ref, { paidUntil: inDays(9999) }));
  await assertFails(updateDoc(ref, { accessUntil: inDays(9999) }));
  await assertFails(updateDoc(ref, { onlineSince: inDays(1) }));
  await assertFails(updateDoc(ref, { paywallAnnounced: true }));
  await assertFails(updateDoc(ref, { clubInvite: { clubId: C, clubName: 'FC', expiresAt: inDays(7) } }));
  await assertFails(updateDoc(ref, { joinedClubBy: 'coach' }));
  await assertSucceeds(updateDoc(ref, { teamName: 'Renamed' }));
  await setAccess(T, inDays(10));
  await assertFails(setDoc(ref, { teamName: 'Solo', createdBy: 'coach', teamAdminCount: 1 })); // drops fields
});

test('club admin with full control cannot touch entitlement fields either', async () => {
  await seed((db) => updateDoc(doc(db, 'teams/' + CT + '/metadata/info'), { teamAdminCount: 0 }));
  const ref = doc(as('cadmin'), 'teams/' + CT + '/metadata/info');
  await assertFails(updateDoc(ref, { paidUntil: inDays(400) }));
  await assertSucceeds(updateDoc(ref, { teamName: 'Club team 2' }));
});

test('config/paywall, club_join_codes and clubs/*/private are server-only', async () => {
  await seed(async (db) => {
    await setDoc(doc(db, 'config/paywall'), { enforce: false, trialDays: 365 });
    await setDoc(doc(db, 'club_join_codes/ABCDEFGH'), { clubId: C });
    await setDoc(doc(db, 'clubs/' + C + '/private/teamJoin'), { code: 'ABCDEFGH' });
  });
  for (const uid of ['coach', 'cowner', 'cadmin']) {
    const db = as(uid);
    await assertFails(getDoc(doc(db, 'config/paywall')));
    await assertFails(setDoc(doc(db, 'config/paywall'), { enforce: false }));
    await assertFails(getDoc(doc(db, 'club_join_codes/ABCDEFGH')));
    await assertFails(getDocs(collection(db, 'club_join_codes')));
    await assertFails(setDoc(doc(db, 'club_join_codes/ZZZZZZZZ'), { clubId: C }));
    await assertFails(getDoc(doc(db, 'clubs/' + C + '/private/teamJoin')));
    await assertFails(setDoc(doc(db, 'clubs/' + C + '/private/teamJoin'), { code: 'ZZZZZZZZ' }));
  }
});

// ── Enforcement switch ───────────────────────────────────────────────────────────────
async function expectTeamOpen(open) {
  const check = open ? assertSucceeds : assertFails;
  const member = as('parent');
  const coach = as('coach');
  await check(getDoc(doc(member, 'teams/' + T + '/roster/data')));
  await check(getDoc(doc(member, 'teams/' + T + '/messages/m1')));
  await check(addDoc(collection(member, 'teams/' + T + '/messages'), { userId: 'parent', text: 'yo', timestamp: Timestamp.now() }));
  await check(getDoc(doc(member, 'teams/' + T + '/sessions/s1')));
  await check(getDoc(doc(member, 'teams/' + T + '/logs/l1')));
  await check(getDoc(doc(member, 'teams/' + T + '/details/kit')));
  await check(getDoc(doc(member, 'teams/' + T + '/details/location')));
  await check(setDoc(doc(coach, 'teams/' + T + '/roster/data'), { version: 3, players: [] }, { merge: true }));
  await check(setDoc(doc(coach, 'teams/' + T + '/details/kit'), { shirt: 'blue' }, { merge: true }));
  await check(setDoc(doc(coach, 'teams/' + T + '/sessions/s2'), { a: 1 }));
  await check(setDoc(doc(coach, 'activeControllers/' + T), { a: 1 }));
}

test('switch off (no accessUntil): an expired trial does not block anything', async () => {
  await seed((db) => updateDoc(doc(db, 'teams/' + T + '/metadata/info'), { trialEndsAt: inDays(-30) }));
  await expectTeamOpen(true);
});

test('switch on, entitled (accessUntil in the future): team works', async () => {
  await setAccess(T, inDays(30));
  await expectTeamOpen(true);
});

test('switch on, lapsed (accessUntil passed): cloud reads and writes are paused', async () => {
  await setAccess(T, inDays(-1));
  await expectTeamOpen(false);
});

test('lapsed team: metadata and membership stay readable, deletes and leaving still work', async () => {
  await setAccess(T, inDays(-1));
  await assertSucceeds(getDoc(doc(as('parent'), 'teams/' + T + '/metadata/info')));
  await assertSucceeds(getDoc(doc(as('parent'), 'teams/' + T + '/members/parent')));
  await assertSucceeds(deleteDoc(doc(as('coach'), 'teams/' + T + '/messages/m1')));
  await assertSucceeds(deleteDoc(doc(as('parent'), 'teams/' + T + '/members/parent')));
});

test('lapsed team comes back when the server extends access (paidUntil)', async () => {
  await setAccess(T, inDays(-1));
  await assertFails(getDoc(doc(as('parent'), 'teams/' + T + '/roster/data')));
  await setAccess(T, inDays(365));
  await assertSucceeds(getDoc(doc(as('parent'), 'teams/' + T + '/roster/data')));
});

test('one lapsed team does not affect another team', async () => {
  await setAccess(T, inDays(-1));
  await seed((db) => setDoc(doc(db, 'teams/' + CT + '/roster/data'), { version: 1, players: [] }));
  await assertSucceeds(getDoc(doc(as('coach2'), 'teams/' + CT + '/roster/data')));
});

// ── Club join code (server functions against the emulator) ─────────────────────────────
test('only club Owner / Club Admin get the join code; same code until rotated', async () => {
  const a = await clubJoin.getClubJoinCode(adb, 'cowner', { clubId: C }, FieldValue);
  assert.match(a.code, /^[A-Z2-9]{4}-[A-Z2-9]{4}$/);
  const b = await clubJoin.getClubJoinCode(adb, 'cadmin', { clubId: C }, FieldValue);
  assert.equal(b.code, a.code);
  for (const uid of ['cmember', 'coach', 'stranger']) {
    await assert.rejects(clubJoin.getClubJoinCode(adb, uid, { clubId: C }, FieldValue), (e) => e.code === 'permission-denied');
  }
  await assert.rejects(clubJoin.getClubJoinCode(adb, null, { clubId: C }, FieldValue), (e) => e.code === 'unauthenticated');
  const c = await clubJoin.getClubJoinCode(adb, 'cowner', { clubId: C, regenerate: true }, FieldValue);
  assert.notEqual(c.code, a.code);
  assert.equal((await adb.doc('club_join_codes/' + clubJoin.normalizeCode(a.code)).get()).exists, false);
  await assert.rejects(clubJoin.joinTeamToClub(adb, 'coach', { teamId: T, code: a.code, confirm: true }, FieldValue),
    (e) => e.code === 'not-found');
});

test('only a team Admin of the team can move it; preview changes nothing', async () => {
  const { code } = await clubJoin.getClubJoinCode(adb, 'cowner', { clubId: C }, FieldValue);
  for (const uid of ['parent', 'cowner', 'cadmin', 'stranger']) {
    await assert.rejects(clubJoin.joinTeamToClub(adb, uid, { teamId: T, code, confirm: true }, FieldValue),
      (e) => e.code === 'permission-denied');
  }
  await assert.rejects(clubJoin.joinTeamToClub(adb, 'coach', { teamId: T, code: 'WRONGCOD', confirm: true }, FieldValue),
    (e) => e.code === 'not-found');
  const p = await clubJoin.joinTeamToClub(adb, 'coach', { teamId: T, code: code.toLowerCase(), confirm: false }, FieldValue);
  assert.equal(p.status, 'preview');
  assert.equal(p.clubName, 'FC');
  assert.equal((await adb.doc('teams/' + T + '/metadata/info').get()).get('clubId'), undefined);
});

test('confirmed move: team joins the club, keeps data/roles/trial, club admins gain access', async () => {
  const { code } = await clubJoin.getClubJoinCode(adb, 'cadmin', { clubId: C }, FieldValue);
  // Before: club admin cannot read the standalone team's roster.
  await assertFails(getDoc(doc(as('cadmin'), 'teams/' + T + '/roster/data')));
  const r = await clubJoin.joinTeamToClub(adb, 'coach', { teamId: T, code, confirm: true }, FieldValue);
  assert.equal(r.status, 'success');
  const meta = (await adb.doc('teams/' + T + '/metadata/info').get()).data();
  assert.equal(meta.clubId, C);
  assert.equal(meta.clubName, 'FC');
  assert.equal(meta.kind, 'clubbed');
  assert.ok(meta.trialEndsAt, 'trial kept');
  assert.equal((await adb.doc('teams/' + T + '/members/coach').get()).get('role'), 'admin');
  assert.equal((await adb.doc('teams/' + T + '/members/parent').get()).get('role'), 'member');
  assert.equal((await adb.doc('teams/' + T + '/roster/data').get()).get('players').length, 1);
  assert.equal((await adb.doc('teams/' + T + '/messages/m1').get()).exists, true);
  assert.equal((await adb.doc('invite_codes/INV1').get()).get('clubId'), C);
  assert.equal((await adb.doc('teams/' + T + '/public/invite').get()).get('clubId'), C);
  const cm = (await adb.doc('clubs/' + C + '/members/coach').get()).data();
  assert.equal(cm.role, 'member');
  assert.equal(cm.coachTeamId, T);
  // After: rules see a club team with another team Admin -> club admin reads data but not chat.
  await assertSucceeds(getDoc(doc(as('cadmin'), 'teams/' + T + '/roster/data')));
  await assertFails(getDoc(doc(as('cadmin'), 'teams/' + T + '/messages/m1')));
  await assertSucceeds(getDoc(doc(as('coach'), 'teams/' + T + '/messages/m1')));
  await assertSucceeds(updateDoc(doc(as('coach'), 'teams/' + T + '/metadata/info'), { teamName: 'Solo FC' }));
  // Coach is now a club coach: can read the club player list.
  await assertSucceeds(getDocs(collection(as('coach'), 'clubs/' + C + '/players')));
  // Can't move again, or into another club.
  await assert.rejects(clubJoin.joinTeamToClub(adb, 'coach', { teamId: T, code, confirm: true }, FieldValue),
    (e) => e.code === 'failed-precondition');
});

test('a team already in a club cannot be moved; clients still cannot set clubId themselves', async () => {
  const { code } = await clubJoin.getClubJoinCode(adb, 'cowner', { clubId: C }, FieldValue);
  await assert.rejects(clubJoin.joinTeamToClub(adb, 'coach2', { teamId: CT, code, confirm: true }, FieldValue),
    (e) => e.code === 'failed-precondition');
  await assertFails(updateDoc(doc(as('coach'), 'teams/' + T + '/metadata/info'), { clubId: C, clubName: 'FC' }));
});

// ── Entitlement planning against real Timestamps ──────────────────────────────────────
test('planEntitlement stamps a trial on new teams and accessUntil only when enforced', () => {
  const now = Date.UTC(2027, 0, 1);
  const off = entitlement.planEntitlement({}, { enforce: false }, now, now);
  assert.equal(off.set.trialEndsAt, now + 365 * 86400000);
  assert.equal(off.set.accessUntil, undefined);
  const on = entitlement.planEntitlement({ trialEndsAt: Timestamp.fromMillis(now + 10) }, { enforce: true }, now, now);
  assert.equal(on.set.accessUntil, now + 10);
  const cleared = entitlement.planEntitlement({ trialEndsAt: Timestamp.fromMillis(now), accessUntil: Timestamp.fromMillis(now) }, {}, now, now);
  assert.deepEqual(cleared.clear, ['accessUntil']);
});

// ── Announced flag (server-written paywallAnnounced) ────────────────────────────────────
test('announce flag: planEntitlement sets / clears paywallAnnounced; entitlementChanged sees it', () => {
  const now = Date.UTC(2027, 0, 1);
  const on = entitlement.planEntitlement({ trialEndsAt: Timestamp.fromMillis(now + 1) }, { announced: true }, now, now);
  assert.deepEqual(on.flags, { paywallAnnounced: true });
  const same = entitlement.planEntitlement({ trialEndsAt: Timestamp.fromMillis(now + 1), paywallAnnounced: true }, { announced: true }, now, now);
  assert.deepEqual(same.flags, {});
  const off = entitlement.planEntitlement({ trialEndsAt: Timestamp.fromMillis(now + 1), paywallAnnounced: true }, {}, now, now);
  assert.deepEqual(off.clear, ['paywallAnnounced']);
  assert.equal(entitlement.entitlementChanged({ paywallAnnounced: true }, {}), true);
});

test('dormancy: a lapsed team is kept 12 months from when its access ended', () => {
  const DAY = 86400000;
  const now = Date.UTC(2028, 0, 1);
  const trialEnd = now - 100 * DAY;
  const ref = entitlement.dormancyReferenceMs(now - 400 * DAY, { trialEndsAt: Timestamp.fromMillis(trialEnd) });
  assert.equal(ref, trialEnd);
  assert.ok(ref > now - 365 * DAY, 'not yet past the 365-day cutoff 100 days after access ended');
  assert.ok(trialEnd + 365 * DAY > now);
  const later = Date.UTC(2029, 0, 1);
  assert.ok(entitlement.dormancyReferenceMs(0, { paidUntil: Timestamp.fromMillis(trialEnd) }) < later - 365 * DAY, 'deletable once 365 days have passed');
  assert.equal(entitlement.dormancyReferenceMs(5, {}), 5);
});

// ── Club admin invites a team; team admin accepts or declines ───────────────────────────
const readMeta = async (t) => (await adb.doc('teams/' + t + '/metadata/info').get()).data();

test('invite: only club Owner / Club Admin can invite; accepts team id or invite code; one team at a time', async () => {
  for (const uid of ['cmember', 'coach', 'stranger']) {
    await assert.rejects(clubJoin.inviteTeamToClub(adb, uid, { clubId: C, team: T }, FieldValue), (e) => e.code === 'permission-denied');
  }
  await assert.rejects(clubJoin.inviteTeamToClub(adb, 'cadmin', { clubId: C, team: 'nope' }, FieldValue), (e) => e.code === 'not-found');
  await assert.rejects(clubJoin.inviteTeamToClub(adb, 'cadmin', { clubId: C, team: CT }, FieldValue), (e) => e.code === 'failed-precondition');
  const byId = await clubJoin.inviteTeamToClub(adb, 'cadmin', { clubId: C, team: T }, FieldValue);
  assert.equal(byId.status, 'invited');
  assert.equal((await readMeta(T)).clubInvite.clubId, C);
  assert.equal((await readMeta(T)).clubId, undefined, 'nothing moves until the team accepts');
  await adb.doc('teams/' + T + '/metadata/info').update({ clubInvite: FieldValue.delete() });
  const byCode = await clubJoin.inviteTeamToClub(adb, 'cowner', { clubId: C, team: 'inv1' }, FieldValue);
  assert.equal(byCode.teamId, T);
});

test('invite: only a team Admin of the invited team can accept or decline', async () => {
  await clubJoin.inviteTeamToClub(adb, 'cadmin', { clubId: C, team: T }, FieldValue);
  for (const uid of ['parent', 'cowner', 'cadmin', 'stranger']) {
    await assert.rejects(clubJoin.respondToClubInvite(adb, uid, { teamId: T, accept: true }, FieldValue), (e) => e.code === 'permission-denied');
  }
  assert.ok((await readMeta(T)).clubInvite, 'still pending');
});

test('invite accepted: team moves into the club like the join-code flow; invite cleared', async () => {
  await clubJoin.inviteTeamToClub(adb, 'cadmin', { clubId: C, team: T }, FieldValue);
  const r = await clubJoin.respondToClubInvite(adb, 'coach', { teamId: T, accept: true }, FieldValue);
  assert.equal(r.status, 'success');
  const meta = await readMeta(T);
  assert.equal(meta.clubId, C);
  assert.equal(meta.kind, 'clubbed');
  assert.equal(meta.clubInvite, undefined);
  assert.ok(meta.trialEndsAt, 'trial kept');
  assert.equal((await adb.doc('teams/' + T + '/members/coach').get()).get('role'), 'admin');
  assert.equal((await adb.doc('clubs/' + C + '/members/coach').get()).get('coachTeamId'), T);
  await assertSucceeds(getDoc(doc(as('cadmin'), 'teams/' + T + '/roster/data')));
  await assertFails(getDoc(doc(as('cadmin'), 'teams/' + T + '/messages/m1')));
  await assert.rejects(clubJoin.respondToClubInvite(adb, 'coach', { teamId: T, accept: true }, FieldValue), (e) => e.code === 'failed-precondition');
});

test('invite declined: nothing changes and the invite is gone', async () => {
  await clubJoin.inviteTeamToClub(adb, 'cadmin', { clubId: C, team: T }, FieldValue);
  const r = await clubJoin.respondToClubInvite(adb, 'coach', { teamId: T, accept: false }, FieldValue);
  assert.equal(r.status, 'declined');
  const meta = await readMeta(T);
  assert.equal(meta.clubInvite, undefined);
  assert.equal(meta.clubId, undefined);
  await assert.rejects(clubJoin.respondToClubInvite(adb, 'coach', { teamId: T, accept: true }, FieldValue), (e) => e.code === 'failed-precondition');
});

test('invite expires after 7 days', async () => {
  const t0 = Date.now() - 8 * 86400000;
  await clubJoin.inviteTeamToClub(adb, 'cadmin', { clubId: C, team: T }, FieldValue, t0);
  await assert.rejects(clubJoin.respondToClubInvite(adb, 'coach', { teamId: T, accept: true }, FieldValue),
    (e) => e.code === 'failed-precondition' && /expired/.test(e.message));
  assert.equal((await readMeta(T)).clubId, undefined);
});

test('join code move also clears a pending invite; clients cannot answer an invite by writing metadata', async () => {
  await clubJoin.inviteTeamToClub(adb, 'cadmin', { clubId: C, team: T }, FieldValue);
  await assertFails(updateDoc(doc(as('coach'), 'teams/' + T + '/metadata/info'), { clubInvite: null }));
  const { code } = await clubJoin.getClubJoinCode(adb, 'cowner', { clubId: C }, FieldValue);
  await clubJoin.joinTeamToClub(adb, 'coach', { teamId: T, code, confirm: true }, FieldValue);
  assert.equal((await readMeta(T)).clubInvite, undefined);
});
