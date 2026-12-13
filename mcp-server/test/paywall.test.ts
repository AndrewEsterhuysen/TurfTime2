// Paywall phase 1: the AI server applies the same entitlement check as the rules (metadata.accessUntil,
// which the server writes only while config/paywall.enforce is on).
import { test } from "node:test";
import assert from "node:assert/strict";
import { FirestoreError, FsDoc } from "../src/firestore.js";
import { AccessDenied, isPaused, requireChat, requireDetailsEdit, requireRead, requireRosterEdit, resolveAccess } from "../src/permissions.js";
import type { ToolContext } from "../src/tools.js";

const past = new Date(Date.now() - 86400000).toISOString();
const future = new Date(Date.now() + 86400000).toISOString();

function ctxFor(uid: string, docs: Record<string, Record<string, unknown>>): ToolContext {
  const fs = {
    async getDoc(path: string): Promise<FsDoc> {
      const data = docs[path];
      if (!data) throw new FirestoreError(404, "not found");
      return { id: path.split("/").pop()!, path, data };
    },
  };
  return { uid, fs: fs as unknown as ToolContext["fs"] };
}

const base = (accessUntil?: string) => ({
  "teams/T/metadata/info": { teamName: "Hawks", createdBy: "coach", teamAdminCount: 1, ...(accessUntil ? { accessUntil } : {}) },
  "teams/T/members/coach": { uid: "coach", role: "admin" },
  "teams/T/members/parent": { uid: "parent", role: "member" },
});

test("isPaused mirrors the rules: no accessUntil = open; past = paused", () => {
  assert.equal(isPaused(null), false);
  assert.equal(isPaused({}), false);
  assert.equal(isPaused({ accessUntil: future }), false);
  assert.equal(isPaused({ accessUntil: past }), true);
  assert.equal(isPaused({ accessUntil: "garbage" }), false);
});

test("switch off (no accessUntil) and entitled teams keep full AI access", async () => {
  for (const docs of [base(), base(future)]) {
    const a = await requireRosterEdit(ctxFor("coach", docs), "T");
    assert.equal(a.paused, false);
    await requireChat(ctxFor("parent", docs), "T");
  }
});

test("paused team: every team tool refuses with the paywall message", async () => {
  const docs = base(past);
  for (const fn of [requireRead, requireChat, requireDetailsEdit, requireRosterEdit]) {
    await assert.rejects(fn(ctxFor("coach", docs), "T"), (e: unknown) => e instanceof AccessDenied && /paused/.test((e as Error).message));
  }
  await assert.rejects(requireRead(ctxFor("parent", docs), "T"), /paused/);
  const a = await resolveAccess(ctxFor("coach", docs), "T");
  assert.equal(a.canReadTeamData || a.canUseChat || a.canEditDetails || a.canEditRoster, false);
  assert.equal(a.access, "online access paused");
});

test("paused team: strangers still get the plain not-a-member refusal", async () => {
  await assert.rejects(requireRead(ctxFor("stranger", base(past)), "T"), (e: unknown) => !/paused/.test((e as Error).message));
});
