// Chat photo Firestore rules: empty caption allowed only with valid image fields.
import { test, before, after, beforeEach } from 'node:test';
import { readFileSync } from 'node:fs';
import { initializeTestEnvironment, assertSucceeds, assertFails } from '@firebase/rules-unit-testing';
import { doc, setDoc } from 'firebase/firestore';

let env;
const T = 'team1';
before(async () => {
  env = await initializeTestEnvironment({
    projectId: 'demo-turftimer',
    firestore: { rules: readFileSync(new URL('../../firestore.rules', import.meta.url), 'utf8') },
  });
});
after(async () => { await env.cleanup(); });
beforeEach(async () => {
  await env.clearFirestore();
  await env.withSecurityRulesDisabled(async (ctx) => {
    const db = ctx.firestore();
    await setDoc(doc(db, `teams/${T}/metadata/info`), { teamName: 'U10', createdBy: 'owner' });
    await setDoc(doc(db, `teams/${T}/members/owner`), { uid: 'owner', role: 'admin', displayName: 'O' });
    await setDoc(doc(db, `teams/${T}/members/mem`), { uid: 'mem', role: 'member', displayName: 'M' });
  });
});
const as = (uid) => env.authenticatedContext(uid).firestore();

const img = (uid, name = 'p1') => ({
  imagePath: `teams/${T}/chat/${uid}_${name}/full.jpg`,
  thumbPath: `teams/${T}/chat/${uid}_${name}/thumb.jpg`,
  imageWidth: 1600,
  imageHeight: 900,
});

test('chat photos: member can post an image with an empty caption', async () => {
  await assertSucceeds(setDoc(doc(as('mem'), `teams/${T}/messages/mem_p1`), {
    text: '', userId: 'mem', senderName: 'M', timestamp: 1, ...img('mem'),
  }));
});

test('chat photos: member can post an image with a caption', async () => {
  await assertSucceeds(setDoc(doc(as('mem'), `teams/${T}/messages/mem_p2`), {
    text: 'Nice goal', userId: 'mem', senderName: 'M', timestamp: 1, ...img('mem', 'p2'),
  }));
});

test('chat photos: empty text without an image is rejected', async () => {
  await assertFails(setDoc(doc(as('mem'), `teams/${T}/messages/mem_empty`), {
    text: '', userId: 'mem', senderName: 'M', timestamp: 1,
  }));
});

test('chat photos: caption over 500 is still rejected', async () => {
  await assertFails(setDoc(doc(as('mem'), `teams/${T}/messages/mem_long`), {
    text: 'x'.repeat(501), userId: 'mem', senderName: 'M', timestamp: 1, ...img('mem', 'long'),
  }));
});

test('chat photos: cannot spoof another member uid', async () => {
  await assertFails(setDoc(doc(as('mem'), `teams/${T}/messages/owner_p1`), {
    text: '', userId: 'owner', senderName: 'O', timestamp: 1, ...img('owner'),
  }));
});

test('chat photos: imagePath must be under the sender uid prefix', async () => {
  await assertFails(setDoc(doc(as('mem'), `teams/${T}/messages/mem_badpath`), {
    text: '', userId: 'mem', senderName: 'M', timestamp: 1,
    imagePath: `teams/${T}/chat/owner_p1/full.jpg`,
    thumbPath: `teams/${T}/chat/owner_p1/thumb.jpg`,
    imageWidth: 100,
    imageHeight: 100,
  }));
});

test('chat photos: non-member cannot post an image', async () => {
  await assertFails(setDoc(doc(as('stranger'), `teams/${T}/messages/stranger_p1`), {
    text: '', userId: 'stranger', senderName: 'S', timestamp: 1, ...img('stranger'),
  }));
});
