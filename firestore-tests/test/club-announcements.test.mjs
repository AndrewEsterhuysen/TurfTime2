// Club announcements (AI phase 2, Andrew 7 Dec 2026). Run via npm test (emulator only).
// The club Owner / a Club Admin of the team's club may CREATE one labelled text message
// (kind 'club_announcement') in a club team's chat. Post-only: they still can't read the chat.
// Members can't forge the label; other clubs' admins and plain club members can't post.
import { test, before, after, beforeEach } from 'node:test';
import { readFileSync } from 'node:fs';
import { initializeTestEnvironment, assertSucceeds, assertFails } from '@firebase/rules-unit-testing';
import { doc, getDoc, getDocs, setDoc, addDoc, updateDoc, collection, Timestamp } from 'firebase/firestore';

let env;
const C = 'c1', C2 = 'c2';
const T = 'tclub';     // club team with a team Admin (coach) and a parent
const NICK = 'tnick';  // standalone team
before(async () => {
  env = await initializeTestEnvironment({
    projectId: 'demo-turftimer-announce',
    firestore: { rules: readFileSync(new URL('../../firestore.rules', import.meta.url), 'utf8') },
  });
});
after(async () => { await env.cleanup(); });
const seed = (fn) => env.withSecurityRulesDisabled(async (ctx) => fn(ctx.firestore()));
const as = (uid) => env.authenticatedContext(uid).firestore();

beforeEach(async () => {
  await env.clearFirestore();
  await seed(async (db) => {
    await setDoc(doc(db, `clubs/${C}/metadata/info`), { clubName: 'FC', createdBy: 'cowner' });
    await setDoc(doc(db, `clubs/${C}/members/cowner`), { uid: 'cowner', role: 'owner' });
    await setDoc(doc(db, `clubs/${C}/members/cadmin`), { uid: 'cadmin', role: 'admin' });
    await setDoc(doc(db, `clubs/${C}/members/cmember`), { uid: 'cmember', role: 'member' });
    await setDoc(doc(db, `clubs/${C2}/metadata/info`), { clubName: 'Other', createdBy: 'o2' });
    await setDoc(doc(db, `clubs/${C2}/members/admin2`), { uid: 'admin2', role: 'admin' });
    await setDoc(doc(db, `teams/${T}/metadata/info`), { teamName: 'U10', createdBy: 'cadmin', clubId: C, clubName: 'FC', kind: 'clubbed', teamAdminCount: 1 });
    await setDoc(doc(db, `teams/${T}/members/coach`), { uid: 'coach', role: 'admin' });
    await setDoc(doc(db, `teams/${T}/members/parent`), { uid: 'parent', role: 'member' });
    await setDoc(doc(db, `teams/${T}/messages/m1`), { userId: 'parent', text: 'hi', timestamp: Timestamp.now() });
    await setDoc(doc(db, `teams/${NICK}/metadata/info`), { teamName: 'Hunters', createdBy: 'nick', kind: 'nickname', teamAdminCount: 1 });
    await setDoc(doc(db, `teams/${NICK}/members/nick`), { uid: 'nick', role: 'admin' });
  });
});

const ann = (uid, extra = {}) => ({
  text: 'No games this weekend (wet weather).', userId: uid, senderName: 'Olly', timestamp: Timestamp.now(),
  kind: 'club_announcement', clubId: C, clubName: 'FC', ...extra,
});
const msgs = (uid, t = T) => collection(as(uid), `teams/${t}/messages`);

test('club Owner and Club Admin can post a club announcement to a club team they have not joined', async () => {
  await assertSucceeds(addDoc(msgs('cowner'), ann('cowner')));
  await assertSucceeds(addDoc(msgs('cadmin'), ann('cadmin')));
});

test('announcement is post-only: the club admin still cannot read the chat', async () => {
  await assertSucceeds(addDoc(msgs('cadmin'), ann('cadmin')));
  await assertFails(getDocs(collection(as('cadmin'), `teams/${T}/messages`)));
  await assertFails(getDoc(doc(as('cadmin'), `teams/${T}/messages/m1`)));
});

test('plain club member, another club\'s admin and strangers cannot post an announcement', async () => {
  await assertFails(addDoc(msgs('cmember'), ann('cmember')));
  await assertFails(addDoc(msgs('admin2'), ann('admin2')));
  await assertFails(addDoc(msgs('stranger'), ann('stranger')));
  await assertFails(addDoc(msgs('admin2'), ann('admin2', { clubId: C2, clubName: 'Other' })));
});

test('team members (even the team Admin) cannot forge the club announcement label', async () => {
  await assertFails(addDoc(msgs('parent'), ann('parent')));
  await assertFails(addDoc(msgs('coach'), ann('coach')));
  // Normal chat still works for members.
  await assertSucceeds(addDoc(msgs('parent'), { text: 'see you there', userId: 'parent', senderName: 'P', timestamp: Timestamp.now() }));
});

test('announcement shape is fixed: right club, own uid, text 1-500, no photo / reply / extra keys', async () => {
  await assertFails(addDoc(msgs('cadmin'), ann('cadmin', { clubId: C2 })));
  await assertFails(addDoc(msgs('cadmin'), ann('cowner')));
  await assertFails(addDoc(msgs('cadmin'), ann('cadmin', { text: '' })));
  await assertFails(addDoc(msgs('cadmin'), ann('cadmin', { text: 'x'.repeat(501) })));
  await assertFails(addDoc(msgs('cadmin'), ann('cadmin', { imagePath: `teams/${T}/chat/cadmin_1/full.jpg`, thumbPath: `teams/${T}/chat/cadmin_1/thumb.jpg` })));
  await assertFails(addDoc(msgs('cadmin'), ann('cadmin', { replyToMessageId: 'm1' })));
  await assertFails(addDoc(msgs('cadmin'), ann('cadmin', { isPinned: true })));
  await assertFails(addDoc(msgs('cadmin'), ann('cadmin', { senderName: 'x'.repeat(41) })));
  await assertFails(addDoc(msgs('cadmin'), ann('cadmin', { timestamp: 5 })));
  await assertFails(addDoc(msgs('cadmin'), ann('cadmin', { kind: 'other' })));
  await assertSucceeds(addDoc(msgs('cadmin'), ann('cadmin', { text: 'x'.repeat(500) })));
});

test('a club admin without the label is still refused (no plain chat without membership)', async () => {
  await assertFails(addDoc(msgs('cadmin'), { text: 'hello', userId: 'cadmin', senderName: 'C', timestamp: Timestamp.now() }));
});

test('standalone (nickname) teams have no club, so no announcements', async () => {
  await assertFails(addDoc(msgs('cowner', NICK), ann('cowner')));
});

test('club admin cannot edit or delete an announcement afterwards; members can react but not relabel it', async () => {
  await seed(async (db) => { await setDoc(doc(db, `teams/${T}/messages/a1`), ann('cadmin')); });
  await assertFails(updateDoc(doc(as('cadmin'), `teams/${T}/messages/a1`), { text: 'changed' }));
  await assertFails(updateDoc(doc(as('cadmin'), `teams/${T}/messages/a1`), { isDeleted: true }));
  await assertFails(updateDoc(doc(as('parent'), `teams/${T}/messages/a1`), { kind: 'chat' }));
  await assertSucceeds(updateDoc(doc(as('parent'), `teams/${T}/messages/a1`), { reactions: { '👍': ['parent'] } }));
});
