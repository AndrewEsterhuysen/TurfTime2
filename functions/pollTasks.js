'use strict';
// Cloud Tasks for poll deadlines (specs/polls.md §12.4a). One task per open poll with a deadline, queue
// poll-deadlines in us-central1. Each task calls closePollAtDeadline with an OIDC token for the
// poll-tasks service account; the handler accepts only that token. Clients are injectable for tests.

const { Buffer } = require('buffer');

function config(env = process.env) {
  const project = env.GCLOUD_PROJECT || env.GCP_PROJECT || 'turf-timer';
  return {
    project,
    location: env.POLL_TASKS_LOCATION || 'us-central1',
    queue: env.POLL_TASKS_QUEUE || 'poll-deadlines',
    serviceAccount: env.POLL_TASKS_SA || ('poll-tasks@' + project + '.iam.gserviceaccount.com'),
    url: env.POLL_TASKS_URL || ('https://us-central1-' + project + '.cloudfunctions.net/closePollAtDeadline'),
  };
}

function safe(s) {
  return String(s).replace(/[^A-Za-z0-9_-]/g, '_').slice(0, 120);
}

/** Deterministic task id, so a retried enqueue for the same deadline/hop is "already exists" (success). */
function taskId(teamId, pollId, closesAtMs, scheduleMs) {
  return ['poll', safe(teamId), safe(pollId), String(closesAtMs), String(scheduleMs)].join('-');
}

function makeTasksApi(client, cfg = config()) {
  const parent = client.queuePath(cfg.project, cfg.location, cfg.queue);
  return {
    parent,
    async enqueue({ teamId, pollId, closesAtMs, scheduleMs }) {
      const name = parent + '/tasks/' + taskId(teamId, pollId, closesAtMs, scheduleMs);
      const task = {
        name,
        scheduleTime: { seconds: Math.floor(scheduleMs / 1000), nanos: (scheduleMs % 1000) * 1e6 },
        httpRequest: {
          httpMethod: 'POST',
          url: cfg.url,
          headers: { 'Content-Type': 'application/json' },
          body: Buffer.from(JSON.stringify({ teamId, pollId, closesAtMs })).toString('base64'),
          oidcToken: { serviceAccountEmail: cfg.serviceAccount, audience: cfg.url },
        },
      };
      try {
        await client.createTask({ parent, task });
      } catch (err) {
        if (err && err.code === 6) return name; // ALREADY_EXISTS: same deadline already queued
        throw err;
      }
      return name;
    },
    async remove(name) {
      if (!name) return false;
      try {
        await client.deleteTask({ name });
        return true;
      } catch (err) {
        if (err && (err.code === 5 || err.code === 9)) return false; // NOT_FOUND / already dispatched
        throw err;
      }
    },
  };
}

let defaultApi = null;
function tasksApi() {
  if (!defaultApi) {
    const { CloudTasksClient } = require('@google-cloud/tasks');
    defaultApi = makeTasksApi(new CloudTasksClient());
  }
  return defaultApi;
}

/**
 * True only for a request carrying a valid Google OIDC token minted for the poll-tasks service account,
 * with our handler URL as the audience.
 */
async function verifyTaskRequest(req, { verifier, cfg = config() } = {}) {
  const header = (req.get ? req.get('authorization') : (req.headers || {}).authorization) || '';
  const m = /^Bearer\s+(.+)$/i.exec(header);
  if (!m) return false;
  try {
    let v = verifier;
    if (!v) {
      const { OAuth2Client } = require('google-auth-library');
      v = new OAuth2Client();
    }
    const ticket = await v.verifyIdToken({ idToken: m[1], audience: cfg.url });
    const p = ticket.getPayload() || {};
    return p.email === cfg.serviceAccount && p.email_verified === true;
  } catch {
    return false;
  }
}

module.exports = { config, taskId, makeTasksApi, tasksApi, verifyTaskRequest };
