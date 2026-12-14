'use strict';
// Unit tests for the paywall entitlement helpers (no emulator). Run: node --test test/
const test = require('node:test');
const assert = require('node:assert/strict');
const e = require('../entitlement');
const { normalizeCode, formatCode, randomCode, CODE_LEN } = require('../clubJoin');

const DAY = 86400000;
const NOW = Date.UTC(2027, 2, 1);

test('normalizeConfig defaults: switch off, 365-day trial; rejects bad trialDays', () => {
  assert.deepEqual(e.normalizeConfig(null), { enforce: false, announced: false, trialDays: 365 });
  assert.deepEqual(e.normalizeConfig({ enforce: 'true', trialDays: 30 }), { enforce: false, announced: false, trialDays: 30 });
  assert.deepEqual(e.normalizeConfig({ enforce: true, announced: true, trialDays: -1 }), { enforce: true, announced: true, trialDays: 365 });
  assert.deepEqual(e.normalizeConfig({ enforce: true, trialDays: 1.5 }), { enforce: true, announced: false, trialDays: 365 });
});

test('new team gets onlineSince = created time and a trial of trialDays', () => {
  const p = e.planEntitlement({}, { trialDays: 30 }, NOW, NOW - DAY);
  assert.equal(p.set.onlineSince, NOW - DAY);
  assert.equal(p.set.trialEndsAt, NOW + 29 * DAY);
  assert.deepEqual(p.clear, []);
});

test('existing trial is never shortened or re-stamped', () => {
  const p = e.planEntitlement({ trialEndsAt: NOW + 5 * DAY, onlineSince: NOW - DAY }, { trialDays: 1 }, NOW, NOW);
  assert.deepEqual(p.set, {});
});

test('enforced: accessUntil = max(trialEndsAt, paidUntil)', () => {
  assert.equal(e.planEntitlement({ trialEndsAt: NOW + DAY, paidUntil: NOW + 9 * DAY }, { enforce: true }, NOW).set.accessUntil, NOW + 9 * DAY);
  assert.equal(e.planEntitlement({ trialEndsAt: NOW + 9 * DAY, paidUntil: NOW - DAY }, { enforce: true }, NOW).set.accessUntil, NOW + 9 * DAY);
  assert.deepEqual(e.planEntitlement({ trialEndsAt: NOW + DAY, accessUntil: NOW + DAY }, { enforce: true }, NOW).set, {});
});

test('not enforced: accessUntil removed, trial kept', () => {
  const p = e.planEntitlement({ trialEndsAt: NOW - DAY, accessUntil: NOW - DAY }, { enforce: false }, NOW);
  assert.deepEqual(p.set, {});
  assert.deepEqual(p.clear, ['accessUntil']);
});

test('entitlementChanged ignores other fields', () => {
  assert.equal(e.entitlementChanged({ teamName: 'a', trialEndsAt: 1 }, { teamName: 'b', trialEndsAt: 1 }), false);
  assert.equal(e.entitlementChanged({ trialEndsAt: 1 }, { trialEndsAt: 1, paidUntil: 2 }), true);
});

test('accessStatus', () => {
  assert.equal(e.accessStatus({ accessUntil: NOW - 1 }, NOW), 'paused');
  assert.equal(e.accessStatus({ paidUntil: NOW + DAY }, NOW), 'paid');
  assert.equal(e.accessStatus({ trialEndsAt: NOW + DAY }, NOW), 'trial');
  assert.equal(e.accessStatus({ trialEndsAt: NOW - DAY }, NOW), 'expired_not_enforced');
  assert.equal(e.accessStatus({}, NOW), 'unknown');
});

test('toMs handles Timestamp-like, Date, ISO and admin JSON shapes', () => {
  assert.equal(e.toMs({ toMillis: () => 5 }), 5);
  assert.equal(e.toMs(new Date(7)), 7);
  assert.equal(e.toMs('1970-01-01T00:00:00.010Z'), 10);
  assert.equal(e.toMs({ _seconds: 2, _nanoseconds: 5e6 }), 2005);
  assert.equal(e.toMs('nope'), null);
});

test('join codes: unambiguous alphabet, normalised and formatted', () => {
  const c = randomCode();
  assert.equal(c.length, CODE_LEN);
  assert.match(c, /^[A-HJ-NP-Z2-9]+$/);
  assert.equal(normalizeCode(' abcd-efgh '), 'ABCDEFGH');
  assert.equal(formatCode('abcdefgh'), 'ABCD-EFGH');
});
