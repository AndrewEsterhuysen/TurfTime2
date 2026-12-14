// Developer broadcasts through the AI connection: preview = dry run, apply = real send, developer-only.
import { test } from "node:test";
import assert from "node:assert/strict";
import { CallableError, FirestoreUserClient } from "../src/firestore.js";
import { previewDeveloperBroadcast, applyDeveloperBroadcast } from "../src/broadcast.js";
import { MemoryStore } from "../src/oauth/store.js";
import { ToolRefused } from "../src/tools.js";
import { WriteContext, WriteRefused } from "../src/writes.js";

type Call = { name: string; data: any };
function ctxWith(opts: { uid?: string; canWrite?: boolean; fail?: CallableError } = {}) {
  const calls: Call[] = [];
  const fs = {
    async callFunction(name: string, data: any) {
      calls.push({ name, data });
      if (opts.fail) throw opts.fail;
      return data.dryRun
        ? { broadcastId: data.id, dryRun: true, title: data.title, body: data.body ?? "", link: data.link ?? "", expiresAt: "2027-02-01T00:00:00.000Z", notify: data.notify !== false, teamsTargeted: 12, skippedPaused: 2, sampleTeams: ["A", "B"], fallbackText: "\u{1F4E3} " + data.title }
        : { broadcastId: data.id, dryRun: false, teamsTargeted: 12, written: 12, alreadyThere: 0, failed: 0, failedTeams: [] };
    },
  };
  const ctx = { uid: opts.uid ?? "dev1", fs: fs as unknown as WriteContext["fs"], canWrite: opts.canWrite ?? true, store: new MemoryStore() } as WriteContext;
  return { ctx, calls };
}
const args = { title: "Free trial for every online team", body: "Details inside", link: "https://turftimer.example/news", target: { mode: "all" as const } };

test("preview is a dry run: nothing sent, token returned, old-version text shown", async () => {
  const { ctx, calls } = ctxWith();
  const p: any = await previewDeveloperBroadcast(ctx, args);
  assert.equal(calls.length, 1);
  assert.equal(calls[0].name, "sendBroadcast");
  assert.equal(calls[0].data.dryRun, true);
  assert.match(p.broadcastId, /^b[a-z0-9]+$/);
  assert.equal(p.teamsTargeted, 12);
  assert.equal(p.skippedPaused, 2);
  assert.match(p.oldVersionsSee, /Free trial/);
  assert.ok(p.previewToken);
  assert.match(p.next, /Nothing is sent yet/);
});

test("apply sends with the previewed id exactly once; a retry returns the first result and does not call again", async () => {
  const { ctx, calls } = ctxWith();
  const p: any = await previewDeveloperBroadcast(ctx, args);
  const r: any = await applyDeveloperBroadcast(ctx, { previewToken: p.previewToken });
  assert.equal(calls.length, 2);
  assert.equal(calls[1].data.dryRun, false);
  assert.equal(calls[1].data.id, p.broadcastId);
  assert.equal(calls[1].data.title, args.title);
  assert.deepEqual([r.written, r.failed], [12, 0]);
  const again: any = await applyDeveloperBroadcast(ctx, { previewToken: p.previewToken });
  assert.equal(calls.length, 2);
  assert.equal(again.alreadyApplied, true);
});

test("a token from another account, or an unknown token, is refused", async () => {
  const a = ctxWith({ uid: "dev1" });
  const p: any = await previewDeveloperBroadcast(a.ctx, args);
  const b = ctxWith({ uid: "someone" });
  (b.ctx as any).store = a.ctx.store;
  await assert.rejects(applyDeveloperBroadcast(b.ctx, { previewToken: p.previewToken }), ToolRefused);
  await assert.rejects(applyDeveloperBroadcast(a.ctx, { previewToken: "nope" }), ToolRefused);
  assert.equal(b.calls.length, 0);
});

test("read-only connection is refused before anything is called", async () => {
  const { ctx, calls } = ctxWith({ canWrite: false });
  await assert.rejects(previewDeveloperBroadcast(ctx, args), WriteRefused);
  assert.equal(calls.length, 0);
});

test("not the developer: the function refuses and the tool says so", async () => {
  const { ctx } = ctxWith({ fail: new CallableError("PERMISSION_DENIED", "Only the TurfTimer developer can send broadcasts.") });
  await assert.rejects(previewDeveloperBroadcast(ctx, args), (e: any) => e instanceof ToolRefused && /Only the TurfTimer developer/.test(e.message));
});

test("function validation errors reach the assistant; other failures say nothing was sent", async () => {
  await assert.rejects(previewDeveloperBroadcast(ctxWith({ fail: new CallableError("INVALID_ARGUMENT", "link must start with https://.") }).ctx, args), (e: any) => e instanceof WriteRefused && /https/.test(e.message));
  await assert.rejects(previewDeveloperBroadcast(ctxWith({ fail: new CallableError("503", "down") }).ctx, args), (e: any) => /Nothing was sent/.test(e.message));
});

test("callFunction posts {data} with the user's token to the callable URL and unwraps result / error", async () => {
  const seen: any[] = [];
  const fetchImpl = (async (url: string, init: any) => {
    seen.push({ url, init });
    return JSON.parse(init.body).data.bad
      ? { ok: false, status: 403, json: async () => ({ error: { status: "PERMISSION_DENIED", message: "nope" } }) }
      : { ok: true, status: 200, json: async () => ({ result: { ok: 1 } }) };
  }) as any;
  const c = new FirestoreUserClient("tok", "turf-timer", fetchImpl);
  assert.deepEqual(await c.callFunction("sendBroadcast", { a: 1 }), { ok: 1 });
  assert.equal(seen[0].url, "https://us-central1-turf-timer.cloudfunctions.net/sendBroadcast");
  assert.equal(seen[0].init.headers.Authorization, "Bearer tok");
  assert.deepEqual(JSON.parse(seen[0].init.body), { data: { a: 1 } });
  await assert.rejects(c.callFunction("sendBroadcast", { bad: 1 }), (e: any) => e instanceof CallableError && e.code === "PERMISSION_DENIED" && e.message === "nope");
});
