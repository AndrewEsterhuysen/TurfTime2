/**
 * Role parity matrix (AI access phase 1) on the Firestore EMULATOR with the real ../../firestore.rules.
 * Every tool x every role, allowed and denied, against the app's role rules (TURFTIMER-TODO item 8):
 *   owner  club Owner (clubs/C1 metadata.createdBy)      cadm  Club Admin of C1
 *   cmem   club member only                               coach team admin of TB (club coach seat)
 *   tadm   team admin of the nickname team TN             mem   member of TA, TB and TN
 *   nick   created TN but is no longer a member           out   nobody
 * Teams: TA club team, no team admin (club full control) · TB club team, coach is team admin ·
 *        TS club team, cadm is its team admin · TN nickname team · TG club team, no team admin, clock running.
 * Skipped unless FIRESTORE_EMULATOR_HOST is set. Run: npm run test:emulator
 */
import { test, before, beforeEach } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { FirestoreUserClient, encodeFields, ts } from "../src/firestore.js";
import { postChatMessage, updateKit, updateDuties, updateNextFixture, updateRoster, setWriteLimiters, WriteContext } from "../src/writes.js";
import { createClub, createTeam, setCreateCap } from "../src/creates.js";
import { getChangesSince, getDuties, getFixtures, getKit, getLineup, getMessagesSince, getRoster, listTeams, listClubs, listClubTeams, listTeamMembers, makeWrap, ToolRefused } from "../src/tools.js";
import { AccessDenied } from "../src/permissions.js";
import { MemoryActivitySink } from "../src/activity.js";
import { RateLimiter, DailyCap } from "../src/ratelimit.js";

const HOST = process.env.FIRESTORE_EMULATOR_HOST;
const skip = !HOST && "FIRESTORE_EMULATOR_HOST not set (run npm run test:emulator)";
const PROJECT = "demo-turftimer-mcp";
const DB = `http://${HOST}/v1/projects/${PROJECT}/databases/(default)/documents`;
const b64 = (o: unknown) => Buffer.from(JSON.stringify(o)).toString("base64url");
const idToken = (uid: string) => {
  const now = Math.floor(Date.now() / 1000);
  return `${b64({ alg: "none", typ: "JWT" })}.${b64({ iss: `https://securetoken.google.com/${PROJECT}`, aud: PROJECT, sub: uid, user_id: uid, iat: now, exp: now + 3600, auth_time: now, firebase: { identities: {}, sign_in_provider: "anonymous" } })}.`;
};
const ctx = (uid: string): WriteContext => ({ uid, fs: new FirestoreUserClient(idToken(uid), PROJECT, fetch as any, `http://${HOST}/v1`), canWrite: true, clientName: "Grok" });
const owner = { Authorization: "Bearer owner", "Content-Type": "application/json" };
const put = (p: string, data: Record<string, unknown>) => fetch(`${DB}/${p}`, { method: "PATCH", headers: owner, body: JSON.stringify({ fields: encodeFields(data) }) });
const get = async (p: string) => { const r: any = await (await fetch(`${DB}/${p}`, { headers: owner })).json(); return r.fields ?? null; };
const P = (slotId: number, name: string, s: string, fieldCell = 0) => ({ slotId, name, field: s === "field", bench: s === "bench", goalie: s === "goalie", inactive: s === "inactive", counterSeconds: 0, fieldCell });

const USERS = ["owner", "cadm", "cmem", "coach", "tadm", "mem", "nick", "out"] as const;
type U = typeof USERS[number];

async function seed() {
  await fetch(`http://${HOST}/emulator/v1/projects/${PROJECT}/databases/(default)/documents`, { method: "DELETE" });
  await put("clubs/C1/metadata/info", { clubName: "Cape Crusaders", createdBy: "owner", isActive: true });
  await put("clubs/C1/members/owner", { uid: "owner", role: "owner", displayName: "Olly Owner" });
  await put("clubs/C1/members/cadm", { uid: "cadm", role: "admin", displayName: "Cass Admin" });
  await put("clubs/C1/members/cmem", { uid: "cmem", role: "member", displayName: "Cam Member" });
  await put("clubs/C1/members/coach", { uid: "coach", role: "member", displayName: "Coach Kim", coachTeamId: "TB" });
  const club = (name: string, count: number) => ({ teamName: name, createdBy: "cadm", clubId: "C1", clubName: "Cape Crusaders", kind: "clubbed", teamAdminCount: count, lastActivityUtc: ts("2026-01-01T00:00:00Z") });
  await put("teams/TA/metadata/info", club("U10 Red", 0));
  await put("teams/TB/metadata/info", club("U12 Blue", 1));
  await put("teams/TS/metadata/info", club("U14 Gold", 1));
  await put("teams/TG/metadata/info", club("U16 Green", 0));
  await put("teams/TN/metadata/info", { teamName: "Hunters", createdBy: "nick", kind: "nickname", teamAdminCount: 1, lastActivityUtc: ts("2026-01-01T00:00:00Z") });
  const mem = (uid: string, role: string, displayName: string) => ({ uid, role, displayName });
  await put("teams/TA/members/mem", mem("mem", "member", "Mem"));
  await put("teams/TB/members/coach", mem("coach", "admin", "Coach Kim"));
  await put("teams/TB/members/mem", mem("mem", "member", "Mem"));
  await put("teams/TS/members/cadm", mem("cadm", "admin", "Cass Admin"));
  await put("teams/TN/members/tadm", mem("tadm", "admin", "Tia Admin"));
  await put("teams/TN/members/mem", mem("mem", "member", "Mem"));
  for (const t of ["TA", "TB", "TS", "TN", "TG"]) {
    await put(`teams/${t}/details/kit`, { arrive: "Blue", lastModifiedUtc: ts("2026-11-01T10:00:00Z"), updatedByUid: "x" });
    await put(`teams/${t}/details/duties`, { canteen: "Smiths", lastModifiedUtc: ts("2026-11-01T10:00:00Z"), updatedByUid: "x" });
    await put(`teams/${t}/details/location`, { matchDate: "2026-12-12", matchTime: "09:00:00", locationName: "Field 1", lastModifiedUtc: ts("2026-11-01T10:00:00Z") });
    await put(`teams/${t}/messages/m1`, { text: "Training at 5", userId: "x", senderName: "X", timestamp: ts("2026-11-02T09:00:00Z") });
    await put(`teams/${t}/roster/data`, { version: 3, currentHalf: t === "TG" ? "firsthalf" : "setup", timerRunning: t === "TG", controllerUid: "", lastModifiedUtc: ts("2026-11-11T07:00:00Z"),
      nextFieldSlotIds: [2], nextBenchSlotIds: [0], players: [P(1, "Ava", "goalie"), P(2, "Bo", "field", 1), P(3, "Cy", "bench")] });
  }
}

before(async () => {
  if (skip) return;
  const rules = readFileSync(new URL("../../../firestore.rules", import.meta.url), "utf8");
  const r = await fetch(`http://${HOST}/emulator/v1/projects/${PROJECT}:securityRules`, { method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ rules: { files: [{ name: "firestore.rules", content: rules }] } }) });
  assert.equal(r.status, 200, await r.text());
});
beforeEach(() => {
  setWriteLimiters(new RateLimiter(100000, 0), new RateLimiter(100000, 0));
  setCreateCap(new DailyCap(1000), new DailyCap(1000));
});

/** "ok", or the refusal message. Anything other than our own refusal (e.g. a rules 403) fails the test. */
async function attempt(p: () => Promise<unknown>): Promise<string> {
  try { await p(); return "ok"; }
  catch (e: any) {
    if (e instanceof AccessDenied || e instanceof ToolRefused) return `refused: ${e.message}`;
    throw new Error(`unexpected error (not an AI-layer refusal): ${e?.status ?? ""} ${e?.message ?? e}`);
  }
}

// ---- Expected access per the app's rules (written out by hand, NOT computed from permissions.ts) -----
const READ: Record<string, U[]> = {        // team data: roster, lineup, kit, duties, next match, changes, members
  TA: ["owner", "cadm", "mem"], TB: ["owner", "cadm", "coach", "mem"], TS: ["owner", "cadm"], TN: ["tadm", "mem"], TG: ["owner", "cadm"],
};
const CHAT: Record<string, U[]> = {        // read + post chat: team members only
  TA: ["mem"], TB: ["coach", "mem"], TS: ["cadm"], TN: ["tadm", "mem"], TG: [],
};
const DETAILS: Record<string, U[]> = {     // kit, duties, next match: team admin, or any club Owner / Club Admin
  TA: ["owner", "cadm"], TB: ["owner", "cadm", "coach"], TS: ["owner", "cadm"], TN: ["tadm"], TG: ["owner", "cadm"],
};
const ROSTER: Record<string, U[]> = {      // roster/lineup: team admin, or club admin with full control; never while the clock runs
  TA: ["owner", "cadm"], TB: ["coach"], TS: ["cadm"], TN: ["tadm"], TG: [],
};
const TEAMS = ["TA", "TB", "TS", "TN", "TG"] as const;

type Case = { tool: string; table: Record<string, U[]>; run: (u: U, t: string) => Promise<unknown> };
const CASES: Case[] = [
  { tool: "get_kit", table: READ, run: (u, t) => getKit(ctx(u), t) },
  { tool: "get_duties", table: READ, run: (u, t) => getDuties(ctx(u), t) },
  { tool: "get_fixtures", table: READ, run: (u, t) => getFixtures(ctx(u), t) },
  { tool: "get_roster", table: READ, run: (u, t) => getRoster(ctx(u), t) },
  { tool: "get_lineup", table: READ, run: (u, t) => getLineup(ctx(u), t) },
  { tool: "get_changes_since", table: READ, run: (u, t) => getChangesSince(ctx(u), t, "2026-01-01T00:00:00Z") },
  { tool: "list_team_members", table: READ, run: (u, t) => listTeamMembers(ctx(u), t) },
  { tool: "get_messages_since", table: CHAT, run: (u, t) => getMessagesSince(ctx(u), t, "2026-01-01T00:00:00Z") },
  { tool: "post_chat_message", table: CHAT, run: (u, t) => postChatMessage(ctx(u), t, "hello") },
  { tool: "update_kit", table: DETAILS, run: (u, t) => updateKit(ctx(u), t, { game: "Red socks" }) },
  { tool: "update_duties", table: DETAILS, run: (u, t) => updateDuties(ctx(u), t, { canteen: "Joneses" }) },
  { tool: "update_next_fixture", table: DETAILS, run: (u, t) => updateNextFixture(ctx(u), t, { locationName: "Field 3", matchTime: "10:30" }) },
  { tool: "update_roster", table: ROSTER, run: (u, t) => updateRoster(ctx(u), t, [{ player: 3, newName: "Cyrus" }, { player: 3, status: "field", cell: 6 }]) },
];

for (const c of CASES) for (const t of TEAMS) {
  test(`matrix ${c.tool} on ${t}: allowed for [${c.table[t].join(", ")}], refused for everyone else`, { skip }, async () => {
    await seed();
    for (const u of USERS) {
      const r = await attempt(() => c.run(u, t));
      const want = c.table[t].includes(u);
      assert.equal(r === "ok", want, `${c.tool} ${t} as ${u}: expected ${want ? "allowed" : "refused"}, got ${r}`);
    }
  });
}

test("matrix list_club_teams: club Owner and Club Admins only; shows each team and what they can do", { skip }, async () => {
  await seed();
  for (const u of USERS) {
    const r = await attempt(() => listClubTeams(ctx(u), "C1"));
    assert.equal(r === "ok", u === "owner" || u === "cadm", `${u}: ${r}`);
  }
  const { teams } = await listClubTeams(ctx("cadm"), "C1");
  assert.deepEqual(teams.map((x: any) => x.teamId).sort(), ["TA", "TB", "TG", "TS"]);
  const by = Object.fromEntries(teams.map((x: any) => [x.teamId, x]));
  assert.equal(by.TA.canEditRoster, true); assert.equal(by.TA.canReadChat, false); assert.match(by.TA.access, /full control/);
  assert.equal(by.TB.canEditRoster, false); assert.equal(by.TB.canEditDetails, true); assert.match(by.TB.access, /Details only/);
  assert.equal(by.TS.myTeamRole, "admin"); assert.equal(by.TS.canReadChat, true);
  const o = await listClubTeams(ctx("owner"), "C1");
  assert.equal(o.myClubRole, "owner");
  assert.equal(o.teams.find((x: any) => x.teamId === "TS")!.canEditRoster, false, "TS has another team admin (cadm) for the owner");
});

test("matrix list_clubs and list_teams: each user sees their own clubs, teams and roles", { skip }, async () => {
  await seed();
  const clubs = async (u: U) => (await listClubs(ctx(u))).clubs.map((c: any) => `${c.clubId}:${c.role}`);
  assert.deepEqual(await clubs("owner"), ["C1:owner"]);
  assert.deepEqual(await clubs("cadm"), ["C1:admin"]);
  assert.deepEqual(await clubs("cmem"), ["C1:member"]);
  assert.deepEqual(await clubs("coach"), ["C1:member"]);
  assert.deepEqual(await clubs("mem"), [], "a team member who never joined the club itself has no club role");
  assert.deepEqual(await clubs("out"), []);
  const teams = async (u: U) => (await listTeams(ctx(u))).teams.map((x: any) => `${x.teamId}:${x.role}${x.clubRole ? ":" + x.clubRole : ""}`).sort();
  assert.deepEqual(await teams("cadm"), ["TS:admin:admin"]);
  assert.deepEqual(await teams("mem"), ["TA:member", "TB:member", "TN:member"]);
  assert.deepEqual(await teams("owner"), [], "owner has joined no team; list_club_teams shows them all");
  assert.deepEqual(await teams("out"), []);
});

test("matrix create_team under the club: Owner and Club Admins only; create_club: anyone", { skip }, async () => {
  await seed();
  for (const u of USERS) {
    const r = await attempt(() => createTeam(ctx(u), { name: `Team ${u}`, clubId: "C1", displayName: "Test Person" }));
    assert.equal(r === "ok", u === "owner" || u === "cadm", `${u}: ${r}`);
  }
  assert.equal(await attempt(() => createClub(ctx("out"), { clubName: "New Club", displayName: "Out Sider" })), "ok");
});

test("club team created through the AI: no Team Owner Recovery Code returned or stored; standalone team still gets one", { skip }, async () => {
  await seed();
  const ct: any = await createTeam(ctx("cadm"), { name: "U9 White", clubId: "C1", displayName: "Cass Admin" });
  assert.equal("ownerRecoveryCode" in ct, false);
  assert.equal(ct.isOwner, false);
  assert.ok(ct.inviteCode);
  const sec = await get(`teams/${ct.teamId}/secrets/info`);
  assert.equal("adminCodeHash" in sec, false);
  assert.equal(sec.inviteCode.stringValue, ct.inviteCode);
  const nt: any = await createTeam(ctx("out"), { name: "Pickup", displayName: "Out Sider" });
  assert.match(nt.ownerRecoveryCode, /^([A-Z2-9]{4}-){3}[A-Z2-9]{4}$/);
  assert.ok((await get(`teams/${nt.teamId}/secrets/info`)).adminCodeHash);
  const club: any = await createClub(ctx("out"), { clubName: "Out FC", displayName: "Out Sider" });
  assert.ok(club.ownerRecoveryCode, "the CLUB owner recovery code is still returned (decision covers team codes only)");
  assert.equal((await get(`clubs/${club.clubId}/members/out`)).uid.stringValue, "out");
});

test("create caps: 20/day clubs + standalone teams, and a separate 60/day for teams under your own club", { skip }, async () => {
  await seed();
  setCreateCap(new DailyCap(1), new DailyCap(2));
  await createTeam(ctx("cadm"), { name: "A", clubId: "C1", displayName: "Cass Admin" });
  await createTeam(ctx("cadm"), { name: "B", clubId: "C1", displayName: "Cass Admin" });
  assert.match(await attempt(() => createTeam(ctx("cadm"), { name: "C", clubId: "C1", displayName: "Cass Admin" })), /already created 2 club teams today/);
  assert.equal(await attempt(() => createTeam(ctx("cadm"), { name: "Solo", displayName: "Cass Admin" })), "ok", "standalone cap is separate");
  assert.match(await attempt(() => createClub(ctx("cadm"), { clubName: "X", displayName: "Cass Admin" })), /already created 1 clubs or standalone teams today/);
});

test("club admin roster edit (full control): lands with only the keys the rules allow, no game state touched", { skip }, async () => {
  await seed();
  const r: any = await updateRoster(ctx("cadm"), "TA", [{ player: 2, status: "bench" }, { player: 3, newName: "Cyrus" }]);
  assert.match(r.access, /full control/);
  const f = await get("teams/TA/roster/data");
  assert.equal("editedVia" in f, false, "club seat writes no provenance keys (rules rosterKeysNoGame)");
  assert.equal(f.nextFieldSlotIds.arrayValue.values[0].integerValue, "2", "rotation queues untouched on the club seat");
  assert.equal(f.currentHalf.stringValue, "setup");
  const ps = f.players.arrayValue.values.map((v: any) => v.mapValue.fields);
  assert.equal(ps.find((p: any) => p.slotId.integerValue === "3").name.stringValue, "Cyrus");
  // Team admin seat still writes the app-shaped provenance.
  await updateRoster(ctx("coach"), "TB", [{ player: 3, newName: "Cyrus" }]);
  assert.equal((await get("teams/TB/roster/data")).editedVia.stringValue, "mcp:Grok");
});

test("clock running: even a club admin with full control is refused (club admins never touch a live game)", { skip }, async () => {
  await seed();
  assert.match(await attempt(() => updateRoster(ctx("cadm"), "TG", [{ player: 3, newName: "Z" }])), /clock is running/);
});

test("rules cross-check: where the app is stricter than the rules, the AI follows the app", { skip }, async () => {
  await seed();
  // Rules let ANY team member write the roster (game control requests); the app doesn't let members edit it.
  await ctx("mem").fs.patchDoc("teams/TA/roster/data", { lastModifiedUtc: ts() }, { exists: true });
  assert.match(await attempt(() => updateRoster(ctx("mem"), "TA", [{ player: 3, newName: "Z" }])), /refused/);
  // Where the app refuses, the rules refuse too (the AI would get a 403 even without its own check).
  await assert.rejects(ctx("owner").fs.patchDoc("teams/TB/roster/data", { players: [], lastModifiedUtc: ts() }, { exists: true }), (e: any) => e.status === 403);
  await assert.rejects(ctx("cadm").fs.patchDoc("teams/TN/details/kit", { game: "x" }, { exists: true }), (e: any) => e.status === 403);
  await assert.rejects(ctx("cadm").fs.createDoc("teams/TA/messages", { text: "x", userId: "cadm", senderName: "C", timestamp: ts() }), (e: any) => e.status === 403);
});

test("activity log: one record per write with role used and before/after; refusals logged; no chat text", { skip }, async () => {
  await seed();
  const sink = new MemoryActivitySink();
  const c = { ...ctx("cadm"), activity: sink };
  const wrap = makeWrap(c);
  await wrap("update_kit", (a: any) => updateKit(c, a.teamId, a), true)({ teamId: "TB", game: "Red socks" });
  await wrap("update_roster", (a: any) => updateRoster(c, a.teamId, a.changes), true)({ teamId: "TB", changes: [{ player: 3, newName: "Z" }] });
  await wrap("post_chat_message", (a: any) => postChatMessage(c, a.teamId, a.text), true)({ teamId: "TS", text: "secret plans" });
  const [kit, roster, chat] = sink.records;
  assert.equal(kit.ok, true); assert.equal(kit.tool, "update_kit"); assert.equal(kit.teamId, "TB"); assert.equal(kit.clubId, "C1");
  assert.match(kit.access!, /club admin, Details only/);
  assert.deepEqual(kit.changes, { game: { before: null, after: "Red socks" } });
  assert.equal(kit.client, "Grok"); assert.equal(kit.uid, "cadm");
  assert.equal(roster.ok, false); assert.match(roster.error!, /has a team admin/);
  assert.equal(chat.ok, true); assert.match(chat.access!, /team admin/); assert.ok(chat.ids?.messageId);
  assert.equal(JSON.stringify(chat).includes("secret plans"), false);
});
