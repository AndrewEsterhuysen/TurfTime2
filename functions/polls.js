'use strict';
// Polls (specs/polls.md): season results log, push text and the Cloud Tasks deadline plan.
// Pure helpers plus the Firestore writes, shared by index.js and the tests. The app never writes the log.

const LOG_PART_LIMIT = 350; // entries per log document (~2 KB each, well under the 1 MiB limit)
const SEASON_TIME_ZONE = 'Australia/Sydney';
const MAX_TASK_AHEAD_MS = 29 * 24 * 3600 * 1000; // Cloud Tasks schedules at most 30 days ahead: hop after 29

function ms(v) {
  if (v == null) return null;
  if (typeof v === 'number') return v;
  if (typeof v.toMillis === 'function') return v.toMillis();
  if (v instanceof Date) return v.getTime();
  return null;
}

/** Calendar year (team local time, Australia/Sydney) of a close time: the season key. */
function seasonOf(closedAtMs) {
  const y = new Intl.DateTimeFormat('en-AU', { timeZone: SEASON_TIME_ZONE, year: 'numeric' }).format(new Date(closedAtMs));
  return String(y);
}

function hasAnswers(poll) {
  if (!poll) return false;
  if (poll.kind === 'teamSheet') return Object.keys(poll.answers || {}).length > 0;
  return Object.keys(poll.votes || {}).length > 0;
}

function str(v, max) {
  return String(v == null ? '' : v).slice(0, max);
}

/**
 * Final-results entry for the season log. Times are returned as ms; the writer converts them.
 * memberCount: team members at close (general polls, for turnout); null when unknown.
 */
function buildLogEntry(pollId, poll, { closedReason, closedAtMs, memberCount = null }) {
  const options = Array.isArray(poll.options) && poll.options.length ? poll.options.slice(0, 3) : ['yes', 'no'];
  const entry = {
    pollId: String(pollId),
    kind: poll.kind === 'teamSheet' ? 'teamSheet' : 'general',
    question: str(poll.question, 140),
    contextAtMs: ms(poll.contextAt),
    createdByName: str(poll.createdByName, 40),
    createdAtMs: ms(poll.createdAt),
    closedAtMs,
    closedReason,
    options,
  };
  if (entry.kind === 'teamSheet') {
    const answers = poll.answers || {};
    const counts = { yes: 0, no: 0, maybe: 0, none: 0, players: 0 };
    entry.players = (Array.isArray(poll.roster) ? poll.roster : []).map((p) => {
      const key = str(p && p.key, 8);
      const a = answers[key];
      const answer = a && ['yes', 'no', 'maybe'].includes(a.answer) ? a.answer : 'none';
      counts[answer] += 1;
      counts.players += 1;
      return {
        key,
        name: str(p && p.name, 80),
        playerId: str(p && p.playerId, 64),
        answer,
        byName: answer === 'none' ? '' : str(a.byName, 40),
        atMs: answer === 'none' ? null : ms(a.at),
      };
    });
    entry.counts = counts;
  } else {
    const counts = { yes: 0, no: 0, voters: 0, members: memberCount };
    if (options.includes('maybe')) counts.maybe = 0;
    entry.votes = Object.entries(poll.votes || {})
      .filter(([, v]) => v && options.includes(v.answer))
      .map(([uid, v]) => {
        counts[v.answer] += 1;
        counts.voters += 1;
        return { uid: str(uid, 128), name: str(v.name, 40), answer: v.answer, atMs: ms(v.at) };
      })
      .sort((a, b) => (a.atMs || 0) - (b.atMs || 0));
    entry.counts = counts;
  }
  return entry;
}

/** Converts the *Ms fields of an entry to Firestore Timestamps (nested players / votes too). */
function toStored(entry, Timestamp) {
  const conv = (o) => {
    const out = {};
    for (const [k, v] of Object.entries(o)) {
      if (k === 'atMs' || k.endsWith('AtMs')) out[k.slice(0, -2)] = v == null ? null : Timestamp.fromMillis(v);
      else if (Array.isArray(v)) out[k] = v.map((x) => (x && typeof x === 'object' ? conv(x) : x));
      else out[k] = v;
    }
    return out;
  };
  return conv(entry);
}

/**
 * Whether a poll write should be logged. Closing (manual, deadline, or a reopened poll closed again) logs;
 * deleting an OPEN poll that has answers logs it as 'deleted'. A closed poll is already logged, so deleting
 * it changes nothing.
 */
function logDecision(before, after, nowMs) {
  if (!after) {
    if (before && before.status === 'open' && hasAnswers(before)) {
      return { poll: before, closedReason: 'deleted', closedAtMs: nowMs };
    }
    return null;
  }
  if (after.status === 'closed' && (!before || before.status !== 'closed')) {
    const reason = ['manual', 'deadline'].includes(after.closedReason) ? after.closedReason : 'manual';
    return { poll: after, closedReason: reason, closedAtMs: ms(after.closedAt) || nowMs };
  }
  return null;
}

/**
 * Appends (or replaces) entries.{pollId} in teams/{t}/pollLog/{season}, rolling over to {season}_2, _3 ...
 * after LOG_PART_LIMIT entries. Map keyed by pollId, so running twice keeps one entry.
 * Returns { docId, replaced }.
 */
async function writeLogEntry(db, teamId, entry, { Timestamp, FieldValue }) {
  const season = seasonOf(entry.closedAtMs);
  const col = db.collection('teams').doc(teamId).collection('pollLog');
  const baseRef = col.doc(season);
  return db.runTransaction(async (tx) => {
    const base = await tx.get(baseRef);
    const parts = Math.max(1, (base.exists && Number(base.get('parts'))) || 1);
    const refs = [baseRef];
    for (let i = 2; i <= parts; i++) refs.push(col.doc(season + '_' + i));
    const snaps = [base];
    for (let i = 1; i < refs.length; i++) snaps.push(await tx.get(refs[i]));

    let target = -1;
    snaps.forEach((s, i) => {
      if (target < 0 && s.exists && (s.get('entries') || {})[entry.pollId]) target = i;
    });
    const replaced = target >= 0;
    let newParts = parts;
    if (!replaced) {
      target = refs.length - 1;
      const last = snaps[target];
      const count = last.exists ? Object.keys(last.get('entries') || {}).length : 0;
      if (count >= LOG_PART_LIMIT) {
        newParts = parts + 1;
        refs.push(col.doc(season + '_' + newParts));
        target = refs.length - 1;
      }
    }
    const now = FieldValue.serverTimestamp();
    tx.set(refs[target], {
      schemaVersion: 1,
      season,
      part: target + 1,
      updatedAt: now,
      entries: { [entry.pollId]: toStored(entry, Timestamp) },
    }, { merge: true });
    if (newParts !== parts) tx.set(baseRef, { parts: newParts, season, schemaVersion: 1 }, { merge: true });
    else if (!base.exists && target !== 0) tx.set(baseRef, { parts, season, schemaVersion: 1 }, { merge: true });
    return { docId: refs[target].id, replaced };
  });
}

/** Push title/body for poll messages (sendChatNotification). Null for other kinds. */
function pushFor(message, teamName, question) {
  const q = str(question || '', 120).trim();
  if (message.kind === 'poll') {
    return { title: '📊 ' + teamName, body: ('Poll: ' + (q || 'New poll')).slice(0, 180), type: 'poll' };
  }
  if (message.kind === 'poll_reminder') {
    return { title: '📊 ' + teamName, body: ('Reminder: please answer the poll: ' + (q || 'open poll')).slice(0, 180), type: 'poll' };
  }
  return null;
}

/**
 * Cloud Tasks plan for a poll write. Returns { deleteName, enqueue: { closesAtMs, scheduleMs } | null, clear }.
 * A poll needs a task while it is open with a deadline. A new task is made when the poll is created, its
 * deadline changes, or it is reopened. The server's own closeTask* writes change nothing here (no loop).
 */
function taskPlan(before, after, nowMs) {
  const beforeName = before && before.closeTaskName ? before.closeTaskName : null;
  if (!after) return { deleteName: beforeName, enqueue: null, clear: false };
  const closesAtMs = ms(after.closesAt);
  const wasOpen = !!before && before.status === 'open';
  const isOpen = after.status === 'open';
  const deadlineChanged = !before || ms(before.closesAt) !== closesAtMs;
  const currentName = after.closeTaskName || null;

  if (!isOpen) {
    return { deleteName: currentName || (wasOpen ? beforeName : null), enqueue: null, clear: !!currentName };
  }
  if (!closesAtMs) {
    const hadDeadline = !!before && !!ms(before.closesAt);
    return { deleteName: currentName || (hadDeadline ? beforeName : null), enqueue: null, clear: !!currentName };
  }
  if (!before || !wasOpen || deadlineChanged) {
    if (closesAtMs <= nowMs) return { deleteName: currentName, enqueue: null, clear: !!currentName };
    return {
      deleteName: before ? (currentName || beforeName) : null,
      enqueue: { closesAtMs, scheduleMs: Math.min(closesAtMs, nowMs + MAX_TASK_AHEAD_MS) },
      clear: false,
    };
  }
  return { deleteName: null, enqueue: null, clear: false };
}

/**
 * Deadline task handler core. Closes the poll only if it still exists, is open and has the same deadline
 * the task was made for. A deadline still more than a second away means a 30-day hop: returns 'hop'.
 */
async function closeAtDeadline(db, { teamId, pollId, closesAtMs }, nowMs, { Timestamp, FieldValue }) {
  const ref = db.collection('teams').doc(teamId).collection('polls').doc(pollId);
  return db.runTransaction(async (tx) => {
    const snap = await tx.get(ref);
    if (!snap.exists) return 'gone';
    const p = snap.data();
    if (p.status !== 'open') return 'already-closed';
    if (ms(p.closesAt) !== closesAtMs) return 'stale';
    if (closesAtMs > nowMs + 1000) return 'hop';
    tx.update(ref, {
      status: 'closed',
      closedAt: Timestamp.fromMillis(closesAtMs),
      closedReason: 'deadline',
      updatedAt: FieldValue.serverTimestamp(),
    });
    return 'closed';
  });
}

const ID_RE = /^[A-Za-z0-9_-]{1,128}$/;
function validTaskBody(b) {
  return !!b && typeof b === 'object'
    && typeof b.teamId === 'string' && ID_RE.test(b.teamId)
    && typeof b.pollId === 'string' && ID_RE.test(b.pollId)
    && Number.isFinite(b.closesAtMs) && b.closesAtMs > 0;
}

async function teamMemberCount(db, teamId) {
  try {
    const agg = await db.collection('teams').doc(teamId).collection('members').count().get();
    return agg.data().count;
  } catch (err) {
    console.warn('[polls] member count failed', teamId, err.message);
    return null;
  }
}

async function storeTaskState(ref, update) {
  try {
    await ref.update(update);
  } catch (err) {
    // Poll deleted meanwhile: nothing to store.
    console.warn('[polls] task state not stored:', err.message);
  }
}

async function applyTaskPlan(ref, teamId, pollId, plan, { api, Timestamp, FieldValue }) {
  if (plan.deleteName) {
    try {
      await api.remove(plan.deleteName);
    } catch (err) {
      // A leftover task fires later and does nothing (the poll is closed, gone or has a new deadline).
      console.warn('[polls] task delete failed', plan.deleteName, err.message);
    }
  }
  if (plan.enqueue) {
    try {
      const name = await api.enqueue({ teamId, pollId, ...plan.enqueue });
      await storeTaskState(ref, {
        closeTaskName: name,
        closeTaskFor: Timestamp.fromMillis(plan.enqueue.closesAtMs),
        closeTaskState: 'scheduled',
      });
    } catch (err) {
      console.error('[polls] enqueue failed', teamId, pollId, err.message);
      // Fallback: rules stop answers at closesAt; the creator / an admin closes it (or the app closes
      // it with reason 'deadline' when they next open the poll), and the log trigger records it.
      await storeTaskState(ref, { closeTaskName: FieldValue.delete(), closeTaskState: 'failed' });
      throw err; // let the trigger retry
    }
  } else if (plan.clear) {
    await storeTaskState(ref, { closeTaskName: FieldValue.delete(), closeTaskState: FieldValue.delete() });
  }
}

/** onPollWritten core: log on close, keep the deadline task in step. deps = { api, Timestamp, FieldValue }. */
async function handlePollWrite(db, teamId, pollId, before, after, nowMs, deps) {
  const { Timestamp, FieldValue } = deps;
  const decision = logDecision(before, after, nowMs);
  let logged = null;
  let skipped = null;
  if (decision && !after) {
    // Team being deleted (owner cleanup deletes polls, then pollLog, then metadata): don't recreate the log.
    const meta = await db.doc('teams/' + teamId + '/metadata/info').get();
    if (!meta.exists) skipped = 'team-deleted';
  }
  if (decision && !skipped) {
    const memberCount = decision.poll.kind === 'general' ? await teamMemberCount(db, teamId) : null;
    const entry = buildLogEntry(pollId, decision.poll, {
      closedReason: decision.closedReason,
      closedAtMs: decision.closedAtMs,
      memberCount,
    });
    logged = await writeLogEntry(db, teamId, entry, { Timestamp, FieldValue });
    console.log('[polls] logged', teamId, pollId, decision.closedReason, logged.docId, logged.replaced ? '(replaced)' : '');
  }
  const plan = taskPlan(before, after, nowMs);
  if (plan.deleteName || plan.enqueue || plan.clear) {
    const ref = db.collection('teams').doc(teamId).collection('polls').doc(pollId);
    await applyTaskPlan(ref, teamId, pollId, plan, deps);
  }
  return { logged, plan, skipped };
}

module.exports = {
  teamMemberCount, storeTaskState, applyTaskPlan, handlePollWrite,
  LOG_PART_LIMIT, SEASON_TIME_ZONE, MAX_TASK_AHEAD_MS,
  seasonOf, hasAnswers, buildLogEntry, toStored, logDecision, writeLogEntry, pushFor, taskPlan,
  closeAtDeadline, validTaskBody, ms,
};
