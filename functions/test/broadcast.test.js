'use strict';
// Unit tests for broadcast validation and text (no emulator). Run: node --test test/
const test = require('node:test');
const assert = require('node:assert/strict');
const b = require('../broadcast');

const DAY = 86400000;
const NOW = Date.UTC(2027, 2, 1);
const ok = (extra) => b.validateBroadcast({ title: 'Hello', target: { mode: 'all' }, ...extra }, NOW, 'abcd');
const bad = (extra, re) => assert.throws(() => ok(extra), (e) => e instanceof b.BroadcastError && re.test(e.message));

test('minimal broadcast: defaults to developer, 30-day expiry, notify on, generated id', () => {
  const v = ok({});
  assert.equal(v.senderType, 'developer');
  assert.equal(v.expiresAtMs, NOW + 30 * DAY);
  assert.equal(v.notify, true);
  assert.equal(v.link, '');
  assert.match(v.id, /^b[a-z0-9]+abcd$/);
});

test('title is required and limited; body limited; control characters stripped', () => {
  bad({ title: '  ' }, /title is required/);
  bad({ title: 'x'.repeat(81) }, /title is too long/);
  bad({ body: 'x'.repeat(401) }, /body is too long/);
  assert.equal(ok({ title: 'A\u0000B\r\nC' }).title, 'AB\nC');
});

test('link must be https, no credentials; label needs a link', () => {
  assert.equal(ok({ link: 'https://turftimer.example/a?b=1' }).link, 'https://turftimer.example/a?b=1');
  assert.equal(ok({ link: 'https://x.com', linkLabel: 'Read more' }).linkLabel, 'Read more');
  bad({ link: 'http://x.com' }, /https/);
  bad({ link: 'javascript:alert(1)' }, /https/);
  bad({ link: 'https://user:pw@x.com' }, /user name/);
  bad({ link: 'not a link' }, /https/);
  bad({ linkLabel: 'Go' }, /needs a link/);
});

test('expiry: must be future and at most 180 days', () => {
  assert.equal(ok({ expiresAt: NOW + 2 * DAY }).expiresAtMs, NOW + 2 * DAY);
  assert.equal(ok({ expiresAt: '2027-03-10T00:00:00Z' }).expiresAtMs, Date.UTC(2027, 2, 10));
  bad({ expiresAt: NOW - 1 }, /future/);
  bad({ expiresAt: NOW + 181 * DAY }, /180 days/);
  bad({ expiresAt: 'soon' }, /expiresAt/);
});

test('target modes and id', () => {
  assert.deepEqual(ok({ target: { mode: 'teams', teamIds: ['a', 'a', ' b '] } }).target, { mode: 'teams', teamIds: ['a', 'b'] });
  assert.deepEqual(ok({ target: { mode: 'clubs', clubIds: ['c'] } }).target, { mode: 'clubs', clubIds: ['c'] });
  bad({ target: { mode: 'teams', teamIds: [] } }, /non-empty/);
  bad({ target: { mode: 'teams', teamIds: ['a/b'] } }, /"\/"/);
  bad({ target: { mode: 'everyone' } }, /target.mode/);
  bad({ target: undefined }, /target.mode/);
  bad({ id: 'a b' }, /id must be/);
  assert.equal(ok({ id: 'paywall-2027' }).id, 'paywall-2027');
});

test('only the developer sender type can be sent today', () => {
  bad({ senderType: 'advertiser' }, /not available yet/);
  bad({ senderType: 'club' }, /not available yet/);
  bad({ senderType: 'bogus' }, /Unknown senderType/);
});

test('fallback text for old app versions: title, body and link, within 500 characters', () => {
  const v = ok({ body: 'Body text', link: 'https://x.com/p' });
  assert.equal(b.fallbackText(v), '\u{1F4E3} Hello\nBody text\nhttps://x.com/p');
  const long = ok({ title: 'T'.repeat(80), body: 'b'.repeat(400), link: 'https://x.com/' + 'p'.repeat(100) });
  const t = b.fallbackText(long);
  assert.ok(t.length <= 500);
  assert.ok(t.endsWith(long.link));
});

test('message document carries the card fields and the server-only sender', () => {
  const Timestamp = { fromMillis: (ms) => ({ ms }) };
  const v = ok({ id: 'news1', body: 'B', link: 'https://x.com', notify: false });
  const m = b.messageDoc(v, Timestamp, NOW);
  assert.equal(b.messageId(v), 'bc_news1');
  assert.deepEqual([m.kind, m.senderType, m.broadcastId, m.userId, m.senderName, m.notify, m.sponsored], ['broadcast', 'developer', 'news1', 'turftimer', 'TurfTimer', false, false]);
  assert.deepEqual([m.title, m.body, m.link, m.linkLabel], ['Hello', 'B', 'https://x.com/', 'Open']);
  assert.equal(m.expiresAt.ms, NOW + 30 * DAY);
});

test('isDeveloperUid: claim or listed uid only', () => {
  assert.equal(b.isDeveloperUid('u', { developer: true }, null), true);
  assert.equal(b.isDeveloperUid('u', {}, { uids: ['u'] }), true);
  assert.equal(b.isDeveloperUid('u', {}, { uids: ['x'] }), false);
  assert.equal(b.isDeveloperUid('', { developer: true }, null), false);
  assert.equal(b.isDeveloperUid('u', { developer: 'true' }, { uids: 'u' }), false);
});
