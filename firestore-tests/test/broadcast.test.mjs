// Chat broadcasts (docs/chat-broadcasts.md). Run via npm test (emulator only).
//   Rules: members cannot forge a broadcast card (kind or card keys); broadcast records and config/developers
//          are server-only; a broadcast message is read through the normal chat read rule (members only).
//   Server: functions/broadcast.js fans one message out per team with the Admin SDK (all / clubs / teams),
//          dry run writes nothing, re-running an id is idempotent, paused teams are skipped, developer check.
import { test, before, after, beforeEach } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { initializeTestEnvironment, assertSucceeds, assertFails } from '@firebase/rules-unit-testing';
import { doc, getDoc, getDocs, setDoc, addDoc, updateDoc, collection, Timestamp } from 'firebase/firestore';

const require = createRequire(new URL('../../functions/package.json', import.meta.url));
const { initializeApp, deleteApp } = require('firebase-admin/app');
const { getFirestore, FieldValue, Timestamp: AdminTs } = require('firebase-admin/firestore');
const bc = require('./broadcast.js');

const PROJECT = 'demo-turftimer-broadcast';
let env, adminApp, adb;
const C = 'c1';
const T1 = 't1', T2 = 't2', T3 = 'tclub', TP = 'tpaused';
const NOW = Date.now();

before(async () => {
  env = await initializeTestEnvironment({ projectId: PROJECT, firestore: { rules: readFileSync(new URL('../../firestore.rules', import.meta.url), 'utf8') } });
  adminApp = initializeApp({ projectId: PROJECT }, 'broadcast-admin');
  adb = getFirestore(adminApp);
});
after(async () => { await env.cleanup(); await deleteApp(adminApp); });
const seed = (fn) => env.withSecurityRulesDisabled(async (ctx) => fn(ctx.firestore()));
const as = (uid) => env.authenticatedContext(uid).firestore();

beforeEach(async () => {
  await env.clearFirestore();
  await seed(async (db) => {
    await setDoc(doc(db, 'clubs/' + C + '/metadata/info'), { clubName: 'FC', createdBy: 'cowner' });
    await setDoc(doc(db, 'clubs/' + C + '/members/cadmin'), { uid: 'cadmin', role: 'admin' });
    for (const t of [T1, T2, T3, TP]) {
      const extra = t === T3 ? { clubId: C, clubName: 'FC' } : {};
      const paywall = t === TP ? { accessUntil: Timestamp.fromMillis(NOW - 86400000) } : {};
      await setDoc(doc(db, 'teams/' + t + '/metadata/info'), { teamName: 'Team ' + t, createdBy: 'coach-' + t, teamAdminCount: 1, ...extra, ...paywall });
      await setDoc(doc(db, 'teams/' + t + '/members/coach-' + t), { uid: 'coach-' + t, role: 'admin' });
      await setDoc(doc(db, 'teams/' + t + '/members/parent-' + t), { uid: 'parent-' + t, role: 'member' });
    }
  });
});

const card = (extra = {}) => ({
  text: 'x', userId: 'parent-' + T1, senderName: 'Mum', timestamp: Timestamp.now(), ...extra,
});
const msgs = (uid, t = T1) => collection(as(uid), 'teams/' + t + '/messages');
const input = (extra = {}) => ({ title: 'Paywall news', body: 'Details inside', link: 'https://turftimer.example/news', target: { mode: 'all' }, ...extra });
const send = (b, dryRun, extra = {}) => bc.sendBroadcast(adb, bc.validateBroadcast(b, NOW), { Timestamp: AdminTs, FieldValue, dryRun, nowMs: NOW, sentBy: 'dev1', ...extra });
const exists = async (t, id) => (await adb.doc('teams/' + t + '/messages/bc_' + id).get()).exists;

// ---- rules ------------------------------------------------------------------------------------------
test('a plain member message still works (no kind)', async () => {
  await assertSucceeds(addDoc(msgs('parent-' + T1), card()));
});

test('members and team admins cannot forge a broadcast (kind or card keys)', async () => {
  for (const uid of ['parent-' + T1, 'coach-' + T1]) {
    await assertFails(addDoc(msgs(uid), card({ userId: uid, kind: 'broadcast' })));
    await assertFails(addDoc(msgs(uid), card({ userId: uid, kind: 'broadcast', title: 'Free money', link: 'https://evil.example' })));
    await assertFails(addDoc(msgs(uid), card({ userId: uid, title: 'Sneaky' })));
    await assertFails(addDoc(msgs(uid), card({ userId: uid, expiresAt: Timestamp.fromMillis(NOW + 1e9) })));
    await assertFails(addDoc(msgs(uid), card({ userId: uid, broadcastId: 'x', senderType: 'developer' })));
    await assertFails(addDoc(msgs(uid), card({ userId: uid, sponsored: true })));
    await assertFails(addDoc(msgs(uid), card({ userId: uid, kind: 'something_else' })));
  }
});

test('club announcements still work for the club admin and are not forgeable', async () => {
  const ann = { text: 'Wet weather', userId: 'cadmin', senderName: 'Olly', timestamp: Timestamp.now(), kind: 'club_announcement', clubId: C, clubName: 'FC' };
  await assertSucceeds(addDoc(msgs('cadmin', T3), ann));
  await assertFails(addDoc(msgs('cadmin', T3), { ...ann, title: 'extra' }));
  await assertFails(addDoc(msgs('cadmin', T3), { ...ann, kind: 'broadcast' }));
});

test('nobody can create a broadcast message from the client, even a developer uid', async () => {
  await seed(async (db) => { await setDoc(doc(db, 'config/developers'), { uids: ['dev1'] }); });
  await assertFails(addDoc(msgs('dev1'), card({ userId: 'dev1', kind: 'broadcast', title: 't' })));
});

test('broadcast records and config/developers are server-only', async () => {
  await seed(async (db) => { await setDoc(doc(db, 'broadcasts/b1'), { title: 't' }); await setDoc(doc(db, 'config/developers'), { uids: ['dev1'] }); });
  for (const uid of ['dev1', 'coach-' + T1, 'cadmin']) {
    await assertFails(getDoc(doc(as(uid), 'broadcasts/b1')));
    await assertFails(setDoc(doc(as(uid), 'broadcasts/b2'), { title: 'x' }));
    await assertFails(getDoc(doc(as(uid), 'config/developers')));
    await assertFails(setDoc(doc(as(uid), 'config/developers'), { uids: [uid] }));
  }
});

test('a delivered broadcast is readable by members only; reactions work; team admin can hide it; text/title cannot be edited', async () => {
  const r = await send(input({ id: 'news1', target: { mode: 'teams', teamIds: [T1] } }), false);
  assert.equal(r.written, 1);
  const path = 'teams/' + T1 + '/messages/bc_news1';
  const snap = await assertSucceeds(getDoc(doc(as('parent-' + T1), path)));
  assert.equal(snap.data().kind, 'broadcast');
  await assertFails(getDoc(doc(as('stranger'), path)));
  await assertFails(getDoc(doc(as('cadmin'), path)));
  await assertSucceeds(updateDoc(doc(as('parent-' + T1), path), { reactions: { '\u{1F44D}': ['parent-' + T1] } }));
  await assertFails(updateDoc(doc(as('parent-' + T1), path), { title: 'Hacked' }));
  await assertFails(updateDoc(doc(as('coach-' + T1), path), { link: 'https://evil.example' }));
  await assertFails(updateDoc(doc(as('parent-' + T1), path), { isDeleted: true, deletedAt: Timestamp.now() }));
  await assertSucceeds(updateDoc(doc(as('coach-' + T1), path), { isDeleted: true, deletedAt: Timestamp.now() }));
});

// ---- server fan-out ---------------------------------------------------------------------------------
test('dry run reports the teams and writes nothing', async () => {
  const r = await send(input({ id: 'dry1' }), true);
  assert.equal(r.dryRun, true);
  assert.equal(r.teamsTargeted, 3);
  assert.equal(r.skippedPaused, 1);
  assert.match(r.fallbackText, /Paywall news/);
  for (const t of [T1, T2, T3, TP]) assert.equal(await exists(t, 'dry1'), false);
  assert.equal((await adb.doc('broadcasts/dry1').get()).exists, false);
});

test('all: one message per online team (club metadata ignored), paused team skipped, record written', async () => {
  const r = await send(input({ id: 'all1' }), false);
  assert.deepEqual([r.teamsTargeted, r.written, r.alreadyThere, r.failed], [3, 3, 0, 0]);
  for (const t of [T1, T2, T3]) assert.equal(await exists(t, 'all1'), true);
  assert.equal(await exists(TP, 'all1'), false);
  const m = (await adb.doc('teams/' + T1 + '/messages/bc_all1').get()).data();
  assert.equal(m.kind, 'broadcast');
  assert.equal(m.userId, 'turftimer');
  assert.equal(m.senderName, 'TurfTimer');
  assert.equal(m.title, 'Paywall news');
  assert.equal(m.link, 'https://turftimer.example/news');
  assert.equal(m.notify, true);
  assert.ok(m.expiresAt.toMillis() > NOW);
  assert.ok(m.text.length > 0 && m.text.length <= 500);
  const rec = (await adb.doc('broadcasts/all1').get()).data();
  assert.equal(rec.status, 'sent');
  assert.equal(rec.written, 3);
  assert.equal(rec.createdBy, 'dev1');
});

test('includePaused also writes to a lapsed team', async () => {
  const r = await send(input({ id: 'inc1', includePaused: true }), false);
  assert.equal(r.written, 4);
  assert.equal(await exists(TP, 'inc1'), true);
});

test('clubs and teams targeting', async () => {
  const c = await send(input({ id: 'club1', target: { mode: 'clubs', clubIds: [C] } }), false);
  assert.equal(c.written, 1);
  assert.equal(await exists(T3, 'club1'), true);
  assert.equal(await exists(T1, 'club1'), false);
  const t = await send(input({ id: 'team1', target: { mode: 'teams', teamIds: [T1, 'nope'] } }), false);
  assert.equal(t.written, 1);
  assert.equal(await exists(T1, 'team1'), true);
  assert.equal(await exists(T2, 'team1'), false);
});

test('re-running an id is idempotent; new content under the same id is refused', async () => {
  await send(input({ id: 'rerun', expiresAt: NOW + 5 * 86400000 }), false);
  const again = await send(input({ id: 'rerun', expiresAt: NOW + 5 * 86400000 }), false);
  assert.deepEqual([again.written, again.alreadyThere], [0, 3]);
  await assert.rejects(send(input({ id: 'rerun', title: 'Different', expiresAt: NOW + 5 * 86400000 }), false), /different content/);
});

test('developer check: custom claim or config/developers uid', async () => {
  assert.equal(await bc.isDeveloper(adb, null), false);
  assert.equal(await bc.isDeveloper(adb, { uid: 'dev1', token: {} }), false);
  assert.equal(await bc.isDeveloper(adb, { uid: 'dev1', token: { developer: true } }), true);
  assert.equal(await bc.isDeveloper(adb, { uid: 'dev1', token: { developer: 'yes' } }), false);
  await adb.doc('config/developers').set({ uids: ['dev1'] });
  assert.equal(await bc.isDeveloper(adb, { uid: 'dev1', token: {} }), true);
  assert.equal(await bc.isDeveloper(adb, { uid: 'other', token: {} }), false);
});
