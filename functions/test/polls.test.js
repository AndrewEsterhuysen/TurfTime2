'use strict';
const { Buffer } = require('buffer');
// Unit tests for polls (log entry, decisions, Cloud Tasks plan / wrapper / OIDC check). No emulator.
// Run: node --test test/
const test = require('node:test');
const assert = require('node:assert/strict');
const p = require('../polls');
const pt = require('../pollTasks');

const H = 3600 * 1000;
const D = 24 * H;
const NOW = Date.UTC(2027, 2, 10, 0, 0, 0);
const ts = (msv) => ({ toMillis: () => msv });

const sheet = (extra = {}) => ({
  kind: 'teamSheet', question: 'Who is attending training?', options: ['yes', 'no', 'maybe'], status: 'open',
  createdByName: 'Coach', createdAt: ts(NOW - D), contextAt: ts(NOW + D),
  roster: [{ key: 's1', name: 'Lily', playerId: 'cp1' }, { key: 's2', name: 'Noah', playerId: '' }, { key: 'g1', name: 'Guest Ava' }],
  answers: { s1: { answer: 'yes', byUid: 'u1', byName: 'Sarah', at: ts(NOW - H) }, s2: { answer: 'no', byUid: 'u2', byName: 'Mike', at: ts(NOW - 2 * H) } },
  ...extra,
});
const general = (extra = {}) => ({
  kind: 'general', question: 'Team lunch after?', options: ['yes', 'no'], status: 'open', createdByName: 'Coach',
  createdAt: ts(NOW - D),
  votes: { u1: { answer: 'yes', name: 'Sarah', at: ts(NOW - H) }, u2: { answer: 'no', name: 'Mike', at: ts(NOW - 3 * H) }, u3: { answer: 'maybe', name: 'X', at: ts(NOW) } },
  ...extra,
});

test('season is the calendar year in Sydney time', () => {
  assert.equal(p.seasonOf(Date.UTC(2026, 11, 31, 12, 0)), '2026'); // 31 Dec 23:00 AEDT
  assert.equal(p.seasonOf(Date.UTC(2026, 11, 31, 14, 0)), '2027'); // 1 Jan 01:00 AEDT
});

test('team-sheet entry: players, none answers, counts', () => {
  const e = p.buildLogEntry('pid', sheet(), { closedReason: 'manual', closedAtMs: NOW });
  assert.equal(e.kind, 'teamSheet');
  assert.deepEqual(e.counts, { yes: 1, no: 1, maybe: 0, none: 1, players: 3 });
  assert.deepEqual(e.players.map((x) => [x.key, x.answer, x.byName]), [['s1', 'yes', 'Sarah'], ['s2', 'no', 'Mike'], ['g1', 'none', '']]);
  assert.equal(e.players[0].atMs, NOW - H);
  assert.equal(e.contextAtMs, NOW + D);
  assert.equal(e.closedAtMs, NOW);
});

test('general entry: only valid options counted, turnout, sorted by time', () => {
  const e = p.buildLogEntry('pid', general(), { closedReason: 'deadline', closedAtMs: NOW, memberCount: 12 });
  assert.deepEqual(e.counts, { yes: 1, no: 1, voters: 2, members: 12 });
  assert.deepEqual(e.votes.map((v) => v.name), ['Mike', 'Sarah']);
  const m = p.buildLogEntry('pid', general({ options: ['yes', 'no', 'maybe'] }), { closedReason: 'manual', closedAtMs: NOW });
  assert.equal(m.counts.maybe, 1);
  assert.equal(m.counts.voters, 3);
});

test('stored entry converts *AtMs to timestamps, nested too', () => {
  const e = p.buildLogEntry('pid', sheet(), { closedReason: 'manual', closedAtMs: NOW });
  const T = { fromMillis: (v) => ({ ts: v }) };
  const s = p.toStored(e, T);
  assert.deepEqual(s.closedAt, { ts: NOW });
  assert.equal(s.closedAtMs, undefined);
  assert.deepEqual(s.players[0].at, { ts: NOW - H });
  assert.equal(s.players[2].at, null);
});

test('log decision: close logs, re-close after reopen logs, delete-open-with-answers logs, others do not', () => {
  const closed = sheet({ status: 'closed', closedReason: 'manual', closedAt: ts(NOW) });
  assert.equal(p.logDecision(sheet(), closed, NOW + 5).closedReason, 'manual');
  assert.equal(p.logDecision(sheet(), closed, NOW + 5).closedAtMs, NOW);
  assert.equal(p.logDecision(sheet(), sheet({ status: 'closed', closedReason: 'deadline', closedAt: ts(NOW) }), NOW).closedReason, 'deadline');
  assert.equal(p.logDecision(closed, closed, NOW), null); // server writes on a closed poll
  assert.equal(p.logDecision(sheet(), sheet(), NOW), null); // answers while open
  assert.equal(p.logDecision(sheet(), null, NOW).closedReason, 'deleted');
  assert.equal(p.logDecision(sheet({ answers: {} }), null, NOW), null);
  assert.equal(p.logDecision(closed, null, NOW), null); // already logged
  assert.equal(p.logDecision(null, sheet(), NOW), null);
});

test('push text for poll and reminder', () => {
  assert.deepEqual(p.pushFor({ kind: 'poll' }, 'Rosebuds', 'Lunch?'), { title: '📊 Rosebuds', body: 'Poll: Lunch?', type: 'poll' });
  assert.equal(p.pushFor({ kind: 'poll_reminder' }, 'R', 'Lunch?').body, 'Reminder: please answer the poll: Lunch?');
  assert.equal(p.pushFor({ kind: '' }, 'R', 'x'), null);
  assert.equal(p.pushFor({ kind: 'poll' }, 'R', '').body, 'Poll: New poll');
});

test('task plan: create with/without deadline, server writes, edit, close, reopen, delete, hop', () => {
  const open = (extra) => sheet({ closesAt: ts(NOW + D), ...extra });
  assert.deepEqual(p.taskPlan(null, open(), NOW).enqueue, { closesAtMs: NOW + D, scheduleMs: NOW + D });
  assert.equal(p.taskPlan(null, sheet(), NOW).enqueue, null);
  // the server storing the task name is not a change
  const named = open({ closeTaskName: 'q/tasks/a' });
  assert.deepEqual(p.taskPlan(open(), named, NOW), { deleteName: null, enqueue: null, clear: false });
  // failed enqueue recorded: no loop
  assert.deepEqual(p.taskPlan(open(), open({ closeTaskState: 'failed' }), NOW), { deleteName: null, enqueue: null, clear: false });
  // deadline edited: delete old, enqueue new
  const edited = p.taskPlan(named, open({ closesAt: ts(NOW + 2 * D), closeTaskName: 'q/tasks/a' }), NOW);
  assert.equal(edited.deleteName, 'q/tasks/a');
  assert.equal(edited.enqueue.closesAtMs, NOW + 2 * D);
  // deadline removed
  assert.deepEqual(p.taskPlan(named, open({ closesAt: null, closeTaskName: 'q/tasks/a' }), NOW), { deleteName: 'q/tasks/a', enqueue: null, clear: true });
  // closed early
  assert.deepEqual(p.taskPlan(named, open({ status: 'closed', closeTaskName: 'q/tasks/a' }), NOW), { deleteName: 'q/tasks/a', enqueue: null, clear: true });
  // after clearing (server write): nothing more
  assert.deepEqual(p.taskPlan(open({ status: 'closed', closeTaskName: 'q/tasks/a' }), open({ status: 'closed' }), NOW), { deleteName: null, enqueue: null, clear: false });
  // reopened with a future deadline
  assert.equal(p.taskPlan(open({ status: 'closed' }), open(), NOW).enqueue.closesAtMs, NOW + D);
  // reopened with a past deadline: no task
  assert.equal(p.taskPlan(open({ status: 'closed', closesAt: ts(NOW - H) }), open({ closesAt: ts(NOW - H) }), NOW).enqueue, null);
  // deleted
  assert.deepEqual(p.taskPlan(named, null, NOW), { deleteName: 'q/tasks/a', enqueue: null, clear: false });
  // more than 29 days away: hop
  assert.equal(p.taskPlan(null, open({ closesAt: ts(NOW + 60 * D) }), NOW).enqueue.scheduleMs, NOW + p.MAX_TASK_AHEAD_MS);
});

test('task body validation', () => {
  assert.equal(p.validTaskBody({ teamId: 't1', pollId: 'p_1', closesAtMs: NOW }), true);
  assert.equal(p.validTaskBody({ teamId: '../x', pollId: 'p', closesAtMs: NOW }), false);
  assert.equal(p.validTaskBody({ teamId: 't', pollId: 'p', closesAtMs: 'x' }), false);
  assert.equal(p.validTaskBody(null), false);
});

const cfg = pt.config({ GCLOUD_PROJECT: 'demo' });
test('config defaults: us-central1, poll-deadlines, poll-tasks SA, handler URL', () => {
  assert.equal(cfg.location, 'us-central1');
  assert.equal(cfg.queue, 'poll-deadlines');
  assert.equal(cfg.serviceAccount, 'poll-tasks@demo.iam.gserviceaccount.com');
  assert.equal(cfg.url, 'https://us-central1-demo.cloudfunctions.net/closePollAtDeadline');
  assert.match(pt.taskId('t 1', 'p/2', 5, 6), /^poll-t_1-p_2-5-6$/);
});

function fakeClient(behaviour = {}) {
  const calls = { created: [], deleted: [] };
  return {
    calls,
    queuePath: (pr, loc, q) => 'projects/' + pr + '/locations/' + loc + '/queues/' + q,
    async createTask(req) {
      calls.created.push(req);
      if (behaviour.createError) throw behaviour.createError;
      return [req.task];
    },
    async deleteTask(req) {
      calls.deleted.push(req.name);
      if (behaviour.deleteError) throw behaviour.deleteError;
    },
  };
}

test('enqueue builds an OIDC HTTP task at the scheduled time; already-exists is success', async () => {
  const c = fakeClient();
  const api = pt.makeTasksApi(c, cfg);
  const name = await api.enqueue({ teamId: 't1', pollId: 'p1', closesAtMs: NOW + D, scheduleMs: NOW + D });
  assert.equal(name, 'projects/demo/locations/us-central1/queues/poll-deadlines/tasks/poll-t1-p1-' + (NOW + D) + '-' + (NOW + D));
  const task = c.calls.created[0].task;
  assert.equal(task.scheduleTime.seconds, Math.floor((NOW + D) / 1000));
  assert.deepEqual(task.httpRequest.oidcToken, { serviceAccountEmail: cfg.serviceAccount, audience: cfg.url });
  assert.deepEqual(JSON.parse(Buffer.from(task.httpRequest.body, 'base64').toString()), { teamId: 't1', pollId: 'p1', closesAtMs: NOW + D });
  const dup = pt.makeTasksApi(fakeClient({ createError: Object.assign(new Error('exists'), { code: 6 }) }), cfg);
  assert.match(await dup.enqueue({ teamId: 't1', pollId: 'p1', closesAtMs: 1, scheduleMs: 1 }), /poll-t1-p1-1-1$/);
  const bad = pt.makeTasksApi(fakeClient({ createError: Object.assign(new Error('perm'), { code: 7 }) }), cfg);
  await assert.rejects(bad.enqueue({ teamId: 't1', pollId: 'p1', closesAtMs: 1, scheduleMs: 1 }));
});

test('delete ignores not-found; other errors throw', async () => {
  assert.equal(await pt.makeTasksApi(fakeClient(), cfg).remove('n'), true);
  assert.equal(await pt.makeTasksApi(fakeClient({ deleteError: Object.assign(new Error('nf'), { code: 5 }) }), cfg).remove('n'), false);
  await assert.rejects(pt.makeTasksApi(fakeClient({ deleteError: Object.assign(new Error('x'), { code: 13 }) }), cfg).remove('n'));
  assert.equal(await pt.makeTasksApi(fakeClient(), cfg).remove(''), false);
});

test('OIDC check accepts only the poll-tasks service account for our URL', async () => {
  const verifier = (payload, fail) => ({
    async verifyIdToken({ idToken, audience }) {
      if (fail || idToken !== 'good' || audience !== cfg.url) throw new Error('invalid');
      return { getPayload: () => payload };
    },
  });
  const req = (h) => ({ headers: h ? { authorization: h } : {} });
  const okPayload = { email: cfg.serviceAccount, email_verified: true };
  assert.equal(await pt.verifyTaskRequest(req('Bearer good'), { verifier: verifier(okPayload), cfg }), true);
  assert.equal(await pt.verifyTaskRequest(req(''), { verifier: verifier(okPayload), cfg }), false);
  assert.equal(await pt.verifyTaskRequest(req('Bearer bad'), { verifier: verifier(okPayload), cfg }), false);
  assert.equal(await pt.verifyTaskRequest(req('Bearer good'), { verifier: verifier({ email: 'other@x.iam.gserviceaccount.com', email_verified: true }), cfg }), false);
  assert.equal(await pt.verifyTaskRequest(req('Bearer good'), { verifier: verifier({ email: cfg.serviceAccount, email_verified: false }), cfg }), false);
});

test('applyTaskPlan stores the task name, records failure and rethrows', async () => {
  const updates = [];
  const ref = { update: async (u) => updates.push(u) };
  const T = { fromMillis: (v) => ({ ts: v }) };
  const FV = { delete: () => '<del>' };
  const api = { enqueue: async () => 'task-1', remove: async () => true };
  await p.applyTaskPlan(ref, 't', 'p', { deleteName: null, enqueue: { closesAtMs: 5, scheduleMs: 5 }, clear: false }, { api, Timestamp: T, FieldValue: FV });
  assert.deepEqual(updates[0], { closeTaskName: 'task-1', closeTaskFor: { ts: 5 }, closeTaskState: 'scheduled' });
  const failing = { enqueue: async () => { throw new Error('down'); }, remove: async () => true };
  await assert.rejects(p.applyTaskPlan(ref, 't', 'p', { deleteName: null, enqueue: { closesAtMs: 5, scheduleMs: 5 }, clear: false }, { api: failing, Timestamp: T, FieldValue: FV }));
  assert.deepEqual(updates[1], { closeTaskName: '<del>', closeTaskState: 'failed' });
  // delete failure does not throw
  const delFail = { enqueue: async () => 'x', remove: async () => { throw new Error('x'); } };
  await p.applyTaskPlan(ref, 't', 'p', { deleteName: 'old', enqueue: null, clear: true }, { api: delFail, Timestamp: T, FieldValue: FV });
  assert.deepEqual(updates[2], { closeTaskName: '<del>', closeTaskState: '<del>' });
});
