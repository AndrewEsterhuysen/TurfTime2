// Polls (specs/polls.md). Run via npm test (emulator only).
//   Rules: who creates which kind, one-player-per-write team-sheet answers stamped with the caller's uid and
//          server time, one vote per member, deadlines, creator/admin close/reopen/remind, server-only task
//          fields, pointer/reminder messages, the server-only season log, paused teams.
//   Server: functions/polls.js season log (append, idempotent replace, rollover), deadline close, and the
//          onPollWritten core with a fake Cloud Tasks client.
import { test, before, after, beforeEach } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { initializeTestEnvironment, assertSucceeds, assertFails } from '@firebase/rules-unit-testing';
import { doc, getDoc, setDoc, addDoc, updateDoc, deleteDoc, collection, writeBatch, serverTimestamp, deleteField, Timestamp } from 'firebase/firestore';

const require = createRequire(new URL('../../functions/package.json', import.meta.url));
const { initializeApp, deleteApp } = require('firebase-admin/app');
const { getFirestore, FieldValue, Timestamp: AdminTs } = require('firebase-admin/firestore');
const polls = require('./polls.js');

const PROJECT = 'demo-turftimer-polls';
const T = 't1', TP = 'tpaused', TC = 'tclub', C = 'c1';
const H = 3600 * 1000;
const NOW = Date.now();
let env, adminApp, adb;

before(async () => {
  env = await initializeTestEnvironment({ projectId: PROJECT, firestore: { rules: readFileSync(new URL('../../firestore.rules', import.meta.url), 'utf8') } });
  adminApp = initializeApp({ projectId: PROJECT }, 'polls-admin');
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
    for (const t of [T, TP, TC]) {
      const extra = t === TC ? { clubId: C, clubName: 'FC', teamAdminCount: 0 } : { teamAdminCount: 2 };
      const paused = t === TP ? { accessUntil: Timestamp.fromMillis(NOW - 86400000) } : {};
      await setDoc(doc(db, 'teams/' + t + '/metadata/info'), { teamName: 'Team ' + t, createdBy: 'coach', ...extra, ...paused });
      if (t !== TC) {
        await setDoc(doc(db, 'teams/' + t + '/members/coach'), { uid: 'coach', role: 'admin' });
        await setDoc(doc(db, 'teams/' + t + '/members/coach2'), { uid: 'coach2', role: 'admin' });
      }
      for (const m of ['mum', 'dad', 'gran']) await setDoc(doc(db, 'teams/' + t + '/members/' + m), { uid: m, role: 'member' });
    }
  });
});

const roster = [{ key: 's1', slotId: 1, name: 'Lily', playerId: '' }, { key: 's2', slotId: 2, name: 'Noah', playerId: '' }];
function pollData(uid, id, kind, extra = {}) {
  const base = {
    schemaVersion: 1, kind, question: 'Who is attending training?', note: '', status: 'open',
    createdByUid: uid, createdByName: 'Name ' + uid, createdAt: serverTimestamp(), updatedAt: serverTimestamp(),
    messageId: 'poll_' + id, reminderCount: 0, closedAt: null, lastReminderAt: null,
  };
  if (kind === 'teamSheet') Object.assign(base, { options: ['yes', 'no', 'maybe'], roster, rosterKeys: roster.map((r) => r.key), answers: {} });
  else Object.assign(base, { options: ['yes', 'no'], votes: {} });
  return { ...base, ...extra };
}
const pointer = (uid, id, kind) => ({ text: '📊 Poll: x', userId: uid, senderName: 'N', timestamp: Timestamp.now(), kind: 'poll', pollId: id, pollKind: kind });
async function create(uid, id, kind, extra = {}, team = T, withPointer = true) {
  const db = as(uid);
  const b = writeBatch(db);
  b.set(doc(db, 'teams/' + team + '/polls/' + id), pollData(uid, id, kind, extra));
  if (withPointer) b.set(doc(db, 'teams/' + team + '/messages/poll_' + id), pointer(uid, id, kind));
  return b.commit();
}
const pref = (uid, id, team = T) => doc(as(uid), 'teams/' + team + '/polls/' + id);
const answer = (uid, key, value = 'yes', extra = {}) => ({
  ['answers.' + key]: { answer: value, byUid: uid, byName: 'Name ' + uid, at: serverTimestamp(), ...extra },
  lastAnswerKey: key,
});
const vote = (uid, value = 'yes') => ({ ['votes.' + uid]: { answer: value, name: 'Name ' + uid, at: serverTimestamp() } });
async function seedPoll(id, data, team = T) {
  await seed((db) => setDoc(doc(db, 'teams/' + team + '/polls/' + id), data));
}

// ---- create -------------------------------------------------------------------------------------------
test('admin creates a team-sheet poll with its pointer message in one batch', async () => {
  await assertSucceeds(create('coach', 'p1', 'teamSheet'));
  await assertSucceeds(create('coach', 'p2', 'general', { options: ['yes', 'no', 'maybe'] }));
  // a pointer for an existing poll (not in the same batch) is refused
  await assertFails(setDoc(doc(as('coach'), 'teams/' + T + '/messages/poll_p1'), pointer('coach', 'p1', 'teamSheet')));
  // a poll message with no poll is refused; plain messages still work
  await assertFails(setDoc(doc(as('mum'), 'teams/' + T + '/messages/poll_px'), pointer('mum', 'px', 'general')));
  await assertSucceeds(addDoc(collection(as('mum'), 'teams/' + T + '/messages'), { text: 'hi', userId: 'mum', senderName: 'Mum', timestamp: Timestamp.now() }));
});

test('members create general polls only when the team setting allows it; never team-sheet polls', async () => {
  await assertFails(create('mum', 'g1', 'general'));
  await seed((db) => setDoc(doc(db, 'teams/' + T + '/details/settings'), { membersCanCreatePolls: 'true' }));
  await assertSucceeds(create('mum', 'g1', 'general'));
  await assertFails(create('mum', 's1', 'teamSheet'));
  await assertFails(create('stranger', 'g2', 'general'));
});

test('create validation: empty answers, options, question length, server time, future deadline, own uid, no task fields', async () => {
  await assertFails(create('coach', 'a', 'teamSheet', { answers: { s1: { answer: 'yes' } } }));
  await assertFails(create('coach', 'b', 'general', { options: ['yes'] }));
  await assertFails(create('coach', 'c', 'teamSheet', { options: ['yes', 'no'] }));
  await assertFails(create('coach', 'd', 'general', { question: 'x'.repeat(141) }));
  await assertFails(create('coach', 'e', 'general', { question: '' }));
  await assertFails(create('coach', 'f', 'general', { createdAt: Timestamp.fromMillis(NOW) }));
  await assertFails(create('coach', 'g', 'general', { closesAt: Timestamp.fromMillis(NOW - H) }));
  await assertSucceeds(create('coach', 'h', 'general', { closesAt: Timestamp.fromMillis(NOW + 24 * H) }));
  await assertFails(create('coach', 'i', 'general', { createdByUid: 'coach2' }));
  await assertFails(create('coach', 'j', 'general', { closeTaskName: 'x' }));
  await assertFails(create('coach', 'k', 'teamSheet', { roster: [], rosterKeys: [] }));
  await assertFails(create('coach', 'l', 'general', { roster, rosterKeys: ['s1', 's2'] }));
  await assertFails(create('coach', 'm', 'general', { status: 'closed' }));
});

test('paused team: no create, no read; non-members cannot read', async () => {
  await assertFails(create('coach', 'p1', 'general', {}, TP));
  await seedPoll('p9', { kind: 'general', status: 'open', createdByUid: 'coach' }, TP);
  await assertFails(getDoc(pref('mum', 'p9', TP)));
  await seedPoll('p9', { kind: 'general', status: 'open', createdByUid: 'coach' });
  await assertSucceeds(getDoc(pref('mum', 'p9')));
  await assertFails(getDoc(pref('stranger', 'p9')));
});

test('club admin with full control can create a poll on that team, with its pointer', async () => {
  await assertSucceeds(create('cadmin', 'pc', 'general', {}, TC, false));
  await assertSucceeds(create('cadmin', 'pc2', 'teamSheet', {}, TC, true));
  await assertFails(create('mum', 'pd', 'general', {}, TC, false));
});

// ---- team-sheet answers --------------------------------------------------------------------------------
test('team sheet: one player per write, own uid and server time; latest answer wins', async () => {
  await create('coach', 'p1', 'teamSheet');
  await assertSucceeds(updateDoc(pref('mum', 'p1'), answer('mum', 's1', 'yes')));
  await assertSucceeds(updateDoc(pref('dad', 'p1'), answer('dad', 's1', 'no'))); // dad overrides mum
  await assertSucceeds(updateDoc(pref('gran', 'p1'), answer('gran', 's2', 'maybe')));
  await assertSucceeds(updateDoc(pref('coach', 'p1'), answer('coach', 's2', 'yes'))); // admins answer like anyone
  const d = (await getDoc(pref('mum', 'p1'))).data();
  assert.equal(d.answers.s1.answer, 'no');
  assert.equal(d.answers.s1.byName, 'Name dad');
  assert.equal(d.answers.s2.byUid, 'coach');
});

test('team sheet: forged name, client time, bad value, unknown player, two players, other fields, removal', async () => {
  await create('coach', 'p1', 'teamSheet');
  await updateDoc(pref('mum', 'p1'), answer('mum', 's1'));
  await assertFails(updateDoc(pref('mum', 'p1'), answer('mum', 's2', 'yes', { byUid: 'dad' })));
  await assertFails(updateDoc(pref('mum', 'p1'), answer('mum', 's2', 'yes', { at: Timestamp.fromMillis(NOW) })));
  await assertFails(updateDoc(pref('mum', 'p1'), answer('mum', 's2', 'perhaps')));
  await assertFails(updateDoc(pref('mum', 'p1'), answer('mum', 's9')));
  await assertFails(updateDoc(pref('mum', 'p1'), { ...answer('mum', 's2'), lastAnswerKey: 's1' })); // pointer must name the change
  await assertFails(updateDoc(pref('mum', 'p1'), { ...answer('mum', 's2'), 'answers.s1': { answer: 'no', byUid: 'mum', byName: 'M', at: serverTimestamp() } }));
  await assertFails(updateDoc(pref('mum', 'p1'), { ...answer('mum', 's2'), question: 'changed' }));
  await assertFails(updateDoc(pref('mum', 'p1'), { 'answers.s1': deleteField(), lastAnswerKey: 's1' }));
  await assertFails(updateDoc(pref('stranger', 'p1'), answer('stranger', 's2')));
  await assertFails(updateDoc(pref('mum', 'p1'), vote('mum'))); // votes don't belong on a team sheet
});

// ---- general votes -------------------------------------------------------------------------------------
test('general: own vote only, options enforced, can change or withdraw own vote', async () => {
  await create('coach', 'g1', 'general');
  await assertSucceeds(updateDoc(pref('mum', 'g1'), vote('mum', 'yes')));
  await assertSucceeds(updateDoc(pref('mum', 'g1'), vote('mum', 'no')));
  await assertFails(updateDoc(pref('mum', 'g1'), vote('mum', 'maybe')));
  await assertFails(updateDoc(pref('mum', 'g1'), { 'votes.dad': { answer: 'yes', name: 'Dad', at: serverTimestamp() } }));
  await assertFails(updateDoc(pref('mum', 'g1'), { 'votes.mum': { answer: 'yes', name: 'Mum', at: Timestamp.fromMillis(NOW) } }));
  await updateDoc(pref('dad', 'g1'), vote('dad', 'yes'));
  await assertFails(updateDoc(pref('mum', 'g1'), { 'votes.dad': deleteField() }));
  await assertSucceeds(updateDoc(pref('mum', 'g1'), { 'votes.mum': deleteField() }));
  await assertFails(updateDoc(pref('mum', 'g1'), answer('mum', 's1')));
});

test('no answers after the deadline or once closed', async () => {
  await seedPoll('late', { ...pollData('coach', 'late', 'general'), createdAt: Timestamp.fromMillis(NOW - 2 * H), updatedAt: Timestamp.fromMillis(NOW), closesAt: Timestamp.fromMillis(NOW - H) });
  await assertFails(updateDoc(pref('mum', 'late'), vote('mum')));
  await create('coach', 'g1', 'general');
  await updateDoc(pref('coach', 'g1'), { status: 'closed', closedAt: serverTimestamp(), closedReason: 'manual' });
  await assertFails(updateDoc(pref('mum', 'g1'), vote('mum')));
});

// ---- close / reopen / remind / delete ------------------------------------------------------------------
test('creator and team admins close any time; others cannot; reasons and reopen rules', async () => {
  await seed((db) => setDoc(doc(db, 'teams/' + T + '/details/settings'), { membersCanCreatePolls: 'true' }));
  await create('mum', 'g1', 'general', { closesAt: Timestamp.fromMillis(NOW + 48 * H) });
  const close = (reason = 'manual') => ({ status: 'closed', closedAt: serverTimestamp(), closedReason: reason, updatedAt: serverTimestamp() });
  await assertFails(updateDoc(pref('dad', 'g1'), close()));
  await assertFails(updateDoc(pref('mum', 'g1'), close('deleted')));
  await assertFails(updateDoc(pref('mum', 'g1'), { status: 'closed', closedAt: Timestamp.fromMillis(NOW), closedReason: 'manual' }));
  await assertSucceeds(updateDoc(pref('mum', 'g1'), close())); // creator closes early
  await assertSucceeds(updateDoc(pref('mum', 'g1'), { status: 'open', closedAt: null, closedReason: null, updatedAt: serverTimestamp() }));
  await assertSucceeds(updateDoc(pref('coach2', 'g1'), close('manual'))); // another admin
  await assertFails(updateDoc(pref('mum', 'g1'), { status: 'open', closedAt: null, closesAt: Timestamp.fromMillis(NOW - H) }));
  await assertSucceeds(updateDoc(pref('mum', 'g1'), { status: 'open', closedAt: null, closesAt: null }));
  // creator fallback close after a missed deadline task
  await seedPoll('late', { ...pollData('coach', 'late', 'general'), createdAt: Timestamp.fromMillis(NOW - 2 * H), closesAt: Timestamp.fromMillis(NOW - H) });
  await assertSucceeds(updateDoc(pref('coach', 'late'), close('deadline')));
});

test('server-only task fields; managers cannot edit answers or votes', async () => {
  await create('coach', 'p1', 'teamSheet', { closesAt: Timestamp.fromMillis(NOW + 48 * H) });
  await assertFails(updateDoc(pref('coach', 'p1'), { closeTaskName: 'x' }));
  await assertFails(updateDoc(pref('coach', 'p1'), { closeTaskState: 'scheduled' }));
  await assertFails(updateDoc(pref('coach', 'p1'), { 'answers.s1': { answer: 'yes', byUid: 'dad', byName: 'Dad', at: serverTimestamp() } }));
  await assertFails(updateDoc(pref('coach', 'p1'), { roster: [] }));
  await assertSucceeds(updateDoc(pref('coach', 'p1'), { closesAt: Timestamp.fromMillis(NOW + 72 * H), question: 'Updated?' }));
  await assertFails(updateDoc(pref('coach', 'p1'), { closesAt: Timestamp.fromMillis(NOW - H) }));
});

function remind(uid, id, n) {
  const db = as(uid);
  const b = writeBatch(db);
  b.update(doc(db, 'teams/' + T + '/polls/' + id), { reminderCount: n, lastReminderAt: serverTimestamp() });
  b.set(doc(db, 'teams/' + T + '/messages/pollrem_' + id + '_' + n), { text: '📊 Reminder', userId: uid, senderName: 'N', timestamp: Timestamp.now(), kind: 'poll_reminder', pollId: id });
  return b.commit();
}

test('reminders: creator/admin, paired with the poll update, at most one per hour', async () => {
  await create('coach', 'p1', 'teamSheet');
  await assertFails(remind('mum', 'p1', 1));
  await assertSucceeds(remind('coach2', 'p1', 1));
  await assertFails(remind('coach', 'p1', 2)); // within the hour
  // message without the poll update
  await assertFails(setDoc(doc(as('coach'), 'teams/' + T + '/messages/pollrem_p1_2'), { text: 'x', userId: 'coach', senderName: 'N', timestamp: Timestamp.now(), kind: 'poll_reminder', pollId: 'p1' }));
  await seedPoll('p2', { ...pollData('coach', 'p2', 'general'), createdAt: Timestamp.fromMillis(NOW - 3 * H), reminderCount: 1, lastReminderAt: Timestamp.fromMillis(NOW - 2 * H) });
  await assertSucceeds(remind('coach', 'p2', 2));
});

test('delete: creator, admins, owner; not other members', async () => {
  await seed((db) => setDoc(doc(db, 'teams/' + T + '/details/settings'), { membersCanCreatePolls: 'true' }));
  await create('mum', 'g1', 'general');
  await create('mum', 'g2', 'general');
  await assertFails(deleteDoc(pref('dad', 'g1')));
  await assertSucceeds(deleteDoc(pref('mum', 'g1')));
  await assertSucceeds(deleteDoc(pref('coach2', 'g2')));
});

test('season log: members read; no client writes; only the team owner deletes (team delete cascade)', async () => {
  await seed((db) => setDoc(doc(db, 'teams/' + T + '/pollLog/2027'), { season: '2027', entries: {} }));
  const ref = (uid) => doc(as(uid), 'teams/' + T + '/pollLog/2027');
  await assertSucceeds(getDoc(ref('mum')));
  await assertFails(getDoc(ref('stranger')));
  await assertFails(setDoc(ref('coach'), { entries: {} }));
  await assertFails(updateDoc(ref('coach2'), { 'entries.x': { pollId: 'x' } }));
  await assertFails(setDoc(doc(as('mum'), 'teams/' + T + '/pollLog/2028'), { entries: {} }));
  await assertFails(deleteDoc(ref('coach2')));
  await assertSucceeds(deleteDoc(ref('coach'))); // team creator (metadata.createdBy)
});

// ---- server --------------------------------------------------------------------------------------------
const deps = (api) => ({ api, Timestamp: AdminTs, FieldValue });
const fakeApi = () => {
  const calls = { enqueued: [], removed: [] };
  return { calls, enqueue: async (x) => { calls.enqueued.push(x); return 'q/tasks/' + x.pollId + '-' + x.closesAtMs; }, remove: async (n) => { calls.removed.push(n); return true; } };
};
const entryFor = (id, closedAtMs = Date.UTC(2027, 4, 1)) => polls.buildLogEntry(id, {
  kind: 'general', question: 'Lunch?', options: ['yes', 'no'], votes: { u1: { answer: 'yes', name: 'S', at: AdminTs.fromMillis(closedAtMs - H) } }, createdByName: 'C',
}, { closedReason: 'manual', closedAtMs, memberCount: 5 });

test('season log: append, idempotent replace, rollover to the next part', async () => {
  const r1 = await polls.writeLogEntry(adb, T, entryFor('a'), { Timestamp: AdminTs, FieldValue });
  const r2 = await polls.writeLogEntry(adb, T, entryFor('a'), { Timestamp: AdminTs, FieldValue });
  assert.equal(r1.docId, '2027');
  assert.equal(r2.replaced, true);
  let d = (await adb.doc('teams/' + T + '/pollLog/2027').get()).data();
  assert.equal(Object.keys(d.entries).length, 1);
  assert.equal(d.entries.a.counts.members, 5);
  assert.ok(d.entries.a.closedAt instanceof AdminTs);
  // fill part 1 to the limit, the next entry rolls over
  const filler = {};
  for (let i = 0; i < polls.LOG_PART_LIMIT - 1; i++) filler['f' + i] = { pollId: 'f' + i };
  await adb.doc('teams/' + T + '/pollLog/2027').set({ entries: filler }, { merge: true });
  const r3 = await polls.writeLogEntry(adb, T, entryFor('b'), { Timestamp: AdminTs, FieldValue });
  assert.equal(r3.docId, '2027_2');
  d = (await adb.doc('teams/' + T + '/pollLog/2027').get()).data();
  assert.equal(d.parts, 2);
  const r4 = await polls.writeLogEntry(adb, T, entryFor('a'), { Timestamp: AdminTs, FieldValue }); // still in part 1
  assert.equal(r4.docId, '2027');
  assert.equal(r4.replaced, true);
  const r5 = await polls.writeLogEntry(adb, T, entryFor('b'), { Timestamp: AdminTs, FieldValue });
  assert.equal(r5.docId, '2027_2');
  assert.equal(r5.replaced, true);
});

test('deadline close: open and due closes once; stale, closed, missing and far-off deadlines do nothing', async () => {
  const due = NOW - 1000;
  await adb.doc('teams/' + T + '/polls/d1').set({ kind: 'general', status: 'open', closesAt: AdminTs.fromMillis(due) });
  const run = (pollId, closesAtMs) => polls.closeAtDeadline(adb, { teamId: T, pollId, closesAtMs }, NOW, { Timestamp: AdminTs, FieldValue });
  assert.equal(await run('d1', due + 5), 'stale');
  assert.equal(await run('d1', due), 'closed');
  const d = (await adb.doc('teams/' + T + '/polls/d1').get()).data();
  assert.equal(d.status, 'closed');
  assert.equal(d.closedReason, 'deadline');
  assert.equal(d.closedAt.toMillis(), due);
  assert.equal(await run('d1', due), 'already-closed');
  assert.equal(await run('nope', due), 'gone');
  await adb.doc('teams/' + T + '/polls/d2').set({ kind: 'general', status: 'open', closesAt: AdminTs.fromMillis(NOW + 40 * 24 * H) });
  assert.equal(await run('d2', NOW + 40 * 24 * H), 'hop');
});

test('onPollWritten core: task on create, log + task delete on close, delete with answers keeps its entry', async () => {
  const api = fakeApi();
  const ref = adb.doc('teams/' + T + '/polls/w1');
  const open = { kind: 'general', question: 'Lunch?', options: ['yes', 'no'], status: 'open', createdByName: 'C', createdAt: AdminTs.fromMillis(NOW - H), closesAt: AdminTs.fromMillis(NOW + 24 * H), votes: {} };
  await ref.set(open);
  await polls.handlePollWrite(adb, T, 'w1', null, open, NOW, deps(api));
  assert.equal(api.calls.enqueued.length, 1);
  let d = (await ref.get()).data();
  assert.equal(d.closeTaskName, 'q/tasks/w1-' + (NOW + 24 * H));
  assert.equal(d.closeTaskState, 'scheduled');
  // the server's own write is not a change
  await polls.handlePollWrite(adb, T, 'w1', open, d, NOW, deps(api));
  assert.equal(api.calls.enqueued.length, 1);
  // creator closes early
  const closed = { ...d, status: 'closed', closedReason: 'manual', closedAt: AdminTs.fromMillis(NOW), votes: { mum: { answer: 'yes', name: 'Mum', at: AdminTs.fromMillis(NOW - 1) } } };
  await ref.set(closed);
  const res = await polls.handlePollWrite(adb, T, 'w1', d, closed, NOW, deps(api));
  assert.equal(res.logged.docId, polls.seasonOf(NOW));
  assert.deepEqual(api.calls.removed, [d.closeTaskName]);
  d = (await ref.get()).data();
  assert.equal(d.closeTaskName, undefined);
  const log = (await adb.doc('teams/' + T + '/pollLog/' + polls.seasonOf(NOW)).get()).data();
  assert.equal(log.entries.w1.counts.yes, 1);
  assert.equal(log.entries.w1.counts.members, 5); // coach, coach2, mum, dad, gran
  // an open poll with answers is deleted: logged as deleted, and the entry stays
  const open2 = { ...open, votes: { dad: { answer: 'no', name: 'Dad', at: AdminTs.fromMillis(NOW) } } };
  await polls.handlePollWrite(adb, T, 'w2', open2, null, NOW, deps(api));
  const log2 = (await adb.doc('teams/' + T + '/pollLog/' + polls.seasonOf(NOW)).get()).data();
  assert.equal(log2.entries.w2.closedReason, 'deleted');
  assert.ok(log2.entries.w1);
});

test('onPollWritten core: a poll deleted during team deletion does not recreate the season log', async () => {
  const api = fakeApi();
  const open = { kind: 'general', question: 'Q', options: ['yes', 'no'], status: 'open', createdAt: AdminTs.fromMillis(NOW - H), votes: { dad: { answer: 'no', name: 'Dad', at: AdminTs.fromMillis(NOW) } } };
  await adb.doc('teams/' + T + '/metadata/info').delete();
  const res = await polls.handlePollWrite(adb, T, 'gone1', open, null, NOW, deps(api));
  assert.equal(res.skipped, 'team-deleted');
  assert.equal(res.logged, null);
  assert.equal((await adb.doc('teams/' + T + '/pollLog/' + polls.seasonOf(NOW)).get()).exists, false);
});
