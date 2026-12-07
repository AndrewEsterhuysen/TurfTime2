/**
 * AI phase 2 role matrix on the Firestore EMULATOR with the real ../../firestore.rules: club players
 * (list, import preview/apply, assign/unassign, edit, roster links), team settings, multi-team updates and
 * club announcements. Same users and teams as roles.emulator.test.ts:
 *   owner club Owner · cadm Club Admin · cmem club member · coach team admin of TB (coachTeamId TB)
 *   tadm team admin of nickname team TN · mem member of TA, TB, TN · nick TN creator, not a member · out nobody
 *   TA club U10, no team admin · TB club U12, coach is admin · TS club U14, cadm is admin · TG club U16, no admin, clock running · TN nickname
 * Expected results are written out by hand from the app's rules (PR #15 answers, item 8), not computed.
 * Skipped unless FIRESTORE_EMULATOR_HOST is set. Run: npm run test:emulator
 */
import { test, before, beforeEach } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { FirestoreUserClient, encodeFields, ts } from "../src/firestore.js";
import { setWriteLimiters, updateRoster, WriteContext } from "../src/writes.js";
import { listClubPlayers, previewClubPlayerImport, applyClubPlayerImport as applyImport0, assignClubPlayers, unassignClubPlayers, updateClubPlayer, setTeamRosterFromClubPlayers, updateTeamSettings, setPlayerCreateCap } from "../src/clubplayers.js";
import { previewMultiTeamUpdate, applyMultiTeamUpdate as applyMulti0, previewClubAnnouncement, applyClubAnnouncement as applyAnn0 } from "../src/bulk.js";
import { getMessagesSince, ToolRefused } from "../src/tools.js";
import { AccessDenied } from "../src/permissions.js";
import { MemoryStore } from "../src/oauth/store.js";
import { RateLimiter, DailyCap } from "../src/ratelimit.js";

// Apply results are a union with the "already applied" retry shape; tests read fields directly.
const applyClubPlayerImport = (...a: Parameters<typeof applyImport0>) => applyImport0(...a) as Promise<any>;
const applyMultiTeamUpdate = (...a: Parameters<typeof applyMulti0>) => applyMulti0(...a) as Promise<any>;
const applyClubAnnouncement = (...a: Parameters<typeof applyAnn0>) => applyAnn0(...a) as Promise<any>;

const HOST = process.env.FIRESTORE_EMULATOR_HOST;
const skip = !HOST && "FIRESTORE_EMULATOR_HOST not set (run npm run test:emulator)";
const PROJECT = "demo-turftimer-mcp";
const DB = `http://${HOST}/v1/projects/${PROJECT}/databases/(default)/documents`;
const b64 = (o: unknown) => Buffer.from(JSON.stringify(o)).toString("base64url");
const idToken = (uid: string) => {
  const now = Math.floor(Date.now() / 1000);
  return `${b64({ alg: "none", typ: "JWT" })}.${b64({ iss: `https://securetoken.google.com/${PROJECT}`, aud: PROJECT, sub: uid, user_id: uid, iat: now, exp: now + 3600, auth_time: now, firebase: { identities: {}, sign_in_provider: "anonymous" } })}.`;
};
let store = new MemoryStore();
const ctx = (uid: string, canWrite = true): WriteContext => ({ uid, fs: new FirestoreUserClient(idToken(uid), PROJECT, fetch as any, `http://${HOST}/v1`), canWrite, clientName: "Grok", store });
const owner = { Authorization: "Bearer owner", "Content-Type": "application/json" };
const put = (p: string, data: Record<string, unknown>) => fetch(`${DB}/${p}`, { method: "PATCH", headers: owner, body: JSON.stringify({ fields: encodeFields(data) }) });
const get = async (p: string) => { const r: any = await (await fetch(`${DB}/${p}`, { headers: owner })).json(); return r.fields ?? null; };
const list = async (p: string) => { const r: any = await (await fetch(`${DB}/${p}?pageSize=300`, { headers: owner })).json(); return (r.documents ?? []) as any[]; };
const P = (slotId: number, name: string, s: string, fieldCell = 0, playerId = "") => ({ slotId, name, field: s === "field", bench: s === "bench", goalie: s === "goalie", inactive: s === "inactive", counterSeconds: 0, fieldCell, playerId });
const ids = (f: any) => (f?.teamIds?.arrayValue?.values ?? []).map((v: any) => v.stringValue);

const USERS = ["owner", "cadm", "cmem", "coach", "tadm", "mem", "nick", "out"] as const;
type U = typeof USERS[number];
const TEAMS = ["TA", "TB", "TS", "TN", "TG"] as const;

const SEASON = 2027;
const player = (id: string, name: string, dob: string, teams: string[] = [], extra: Record<string, unknown> = {}) => {
  const [y, m, d] = dob.split("-").map(Number);
  return { playerId: id, name, preferredName: null, nameKey: name.toLowerCase(), dateOfBirth: dob, dobYear: y, dobMonth: m, dobDay: d,
    teamIds: teams, teams: teams.map(t => ({ teamId: t, teamName: t, season: SEASON, assignedAt: ts("2026-11-01T00:00:00Z") })),
    status: "active", createdAt: ts("2026-11-01T00:00:00Z"), createdBy: "cadm", ...extra };
};

async function seed() {
  await fetch(`http://${HOST}/emulator/v1/projects/${PROJECT}/databases/(default)/documents`, { method: "DELETE" });
  store = new MemoryStore();
  await put("clubs/C1/metadata/info", { clubName: "Cape Crusaders", createdBy: "owner", isActive: true });
  await put("clubs/C1/members/owner", { uid: "owner", role: "owner", displayName: "Olly Owner" });
  await put("clubs/C1/members/cadm", { uid: "cadm", role: "admin", displayName: "Cass Admin" });
  await put("clubs/C1/members/cmem", { uid: "cmem", role: "member", displayName: "Cam Member" });
  await put("clubs/C1/members/coach", { uid: "coach", role: "member", displayName: "Coach Kim", coachTeamId: "TB" });
  const club = (name: string, count: number, ageGroup: string, max: number) => ({ teamName: name, createdBy: "cadm", clubId: "C1", clubName: "Cape Crusaders", kind: "clubbed", teamAdminCount: count, ageGroup, season: SEASON, maxAgeOn1Jan: max, lastActivityUtc: ts("2026-01-01T00:00:00Z") });
  await put("teams/TA/metadata/info", club("U10 Red", 0, "U10", 9));
  await put("teams/TB/metadata/info", club("U12 Blue", 1, "U12", 11));
  await put("teams/TS/metadata/info", club("U14 Gold", 1, "U14", 13));
  await put("teams/TG/metadata/info", club("U16 Green", 0, "U16", 15));
  await put("teams/TN/metadata/info", { teamName: "Hunters", createdBy: "nick", kind: "nickname", teamAdminCount: 1, lastActivityUtc: ts("2026-01-01T00:00:00Z") });
  const mem = (uid: string, role: string, displayName: string) => ({ uid, role, displayName });
  await put("teams/TA/members/mem", mem("mem", "member", "Mem"));
  await put("teams/TB/members/coach", mem("coach", "admin", "Coach Kim"));
  await put("teams/TB/members/mem", mem("mem", "member", "Mem"));
  await put("teams/TS/members/cadm", mem("cadm", "admin", "Cass Admin"));
  await put("teams/TN/members/tadm", mem("tadm", "admin", "Tia Admin"));
  await put("teams/TN/members/mem", mem("mem", "member", "Mem"));
  for (const t of TEAMS) {
    await put(`teams/${t}/details/kit`, { arrive: "Blue", lastModifiedUtc: ts("2026-11-01T10:00:00Z"), updatedByUid: "x" });
    await put(`teams/${t}/details/duties`, { canteen: "Smiths", lastModifiedUtc: ts("2026-11-01T10:00:00Z"), updatedByUid: "x" });
    await put(`teams/${t}/details/location`, { matchDate: "2026-12-12", matchTime: "09:00:00", locationName: "Field 1", lastModifiedUtc: ts("2026-11-01T10:00:00Z") });
    await put(`teams/${t}/messages/m1`, { text: "Training at 5", userId: "x", senderName: "X", timestamp: ts("2026-11-02T09:00:00Z") });
    await put(`teams/${t}/roster/data`, { version: 3, currentHalf: t === "TG" ? "firsthalf" : "setup", timerRunning: t === "TG", controllerUid: "", lastModifiedUtc: ts("2026-11-11T07:00:00Z"),
      nextFieldSlotIds: [2], nextBenchSlotIds: [0], players: [P(1, "Ava", "goalie"), P(2, "Bo", "field", 1), P(3, t === "TB" ? "Cy Linked" : "Cy", "bench", 0, t === "TB" ? "p3" : ""), P(4, "#04 Player", "bench")] });
  }
  await put("clubs/C1/players/p1", player("p1", "Sam Lee", "2018-03-04"));        // age 8 on 1 Jan 2027 (U9): fits U10 and up
  await put("clubs/C1/players/p2", player("p2", "Ava Jones", "2014-05-05"));      // age 12 (U13): too old for U10 / U12
  await put("clubs/C1/players/p3", player("p3", "Cy Linked", "2016-02-02", ["TB"])); // age 10 (U11), on TB, linked to TB slot 3
}

before(async () => {
  if (skip) return;
  const rules = readFileSync(new URL("../../../firestore.rules", import.meta.url), "utf8");
  const r = await fetch(`http://${HOST}/emulator/v1/projects/${PROJECT}:securityRules`, { method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ rules: { files: [{ name: "firestore.rules", content: rules }] } }) });
  assert.equal(r.status, 200, await r.text());
});
beforeEach(() => {
  setWriteLimiters(new RateLimiter(100000, 0), new RateLimiter(100000, 0));
  setPlayerCreateCap(new DailyCap(100000));
});

/** "ok", or the refusal message. Anything other than our own refusal (e.g. a rules 403) fails the test. */
async function attempt(p: () => Promise<unknown>): Promise<string> {
  try { await p(); return "ok"; }
  catch (e: any) {
    if (e instanceof AccessDenied || e instanceof ToolRefused) return `refused: ${e.message}`;
    throw new Error(`unexpected error (not an AI-layer refusal): ${e?.status ?? ""} ${e?.message ?? e} ${e?.body ?? ""}`);
  }
}

// ---- Expected access (by hand) -------------------------------------------------------------------
const MANAGERS: U[] = ["owner", "cadm", "coach"];        // club player list: Owner, Club Admins, coaches
const CLUB_ADMINS: U[] = ["owner", "cadm"];              // dates of birth, announcements
const ASSIGN: Record<string, U[]> = {                    // assign / unassign: team admin, or club admin with full control
  TA: ["owner", "cadm"], TB: ["coach"], TS: ["cadm"], TN: [], TG: ["owner", "cadm"],
};
const LINK: Record<string, U[]> = {                      // roster links: roster edit + club team, never while the clock runs
  TA: ["owner", "cadm"], TB: ["coach"], TS: ["cadm"], TN: [], TG: [],
};
const SETTINGS: Record<string, U[]> = {                  // age group / season / name: team admin or club full control, club teams
  TA: ["owner", "cadm"], TB: ["coach"], TS: ["cadm"], TN: [], TG: ["owner", "cadm"],
};
const DETAILS: Record<string, U[]> = {                   // same as phase 1: team admin, or any club Owner / Club Admin
  TA: ["owner", "cadm"], TB: ["owner", "cadm", "coach"], TS: ["owner", "cadm"], TN: ["tadm"], TG: ["owner", "cadm"],
};

function check(label: string, u: U, r: string, want: boolean) {
  assert.equal(r === "ok", want, `${label} as ${u}: expected ${want ? "allowed" : "refused"}, got ${r}`);
}

test("matrix list_club_players: club Owner, Club Admins and coaches only", { skip }, async () => {
  await seed();
  for (const u of USERS) check("list_club_players", u, await attempt(() => listClubPlayers(ctx(u), { clubId: "C1" })), MANAGERS.includes(u));
  const r = await listClubPlayers(ctx("coach"), { clubId: "C1", season: SEASON });
  assert.deepEqual(r.players.map(p => p.name), ["Ava Jones", "Cy Linked", "Sam Lee"]);
  const byId = Object.fromEntries(r.players.map(p => [p.playerId, p]));
  assert.equal(byId.p1.ageGroup, "U9"); assert.equal(byId.p2.ageGroup, "U13"); assert.equal(byId.p3.ageGroup, "U11");
  assert.deepEqual(byId.p3.teams.map((t: any) => t.teamId), ["TB"]);
  assert.equal((await listClubPlayers(ctx("owner"), { clubId: "C1", search: "sa le" })).count, 1);
  assert.equal((await listClubPlayers(ctx("owner"), { clubId: "C1", onTeamId: "TB" })).players[0].playerId, "p3");
});

test("matrix preview + apply_club_player_import (no team): managers only; creates via the real rules", { skip }, async () => {
  await seed();
  for (const u of USERS) {
    const r = await attempt(async () => {
      const p = await previewClubPlayerImport(ctx(u), { clubId: "C1", rows: [{ name: `New ${u}`, dateOfBirth: "2017-06-01" }] });
      assert.equal(p.rows[0].action, "create");
      const a = await applyClubPlayerImport(ctx(u), { previewToken: p.previewToken });
      assert.equal(a.summary.created, 1, JSON.stringify(a));
    });
    check("club player import", u, r, MANAGERS.includes(u));
  }
  const docs = await list("clubs/C1/players");
  assert.equal(docs.length, 3 + MANAGERS.length);
  const made = docs.find(d => d.fields.name.stringValue === "New coach");
  assert.equal(made.fields.createdBy.stringValue, "coach");
  assert.equal(made.fields.status.stringValue, "active");
  assert.equal(made.fields.dobYear.integerValue, "2017");
});

for (const t of TEAMS) {
  test(`matrix assign_club_players on ${t}: allowed for [${ASSIGN[t].join(", ")}]`, { skip }, async () => {
    await seed();
    for (const u of USERS) {
      const r = await attempt(async () => {
        const out = await assignClubPlayers(ctx(u), { clubId: "C1", teamId: t, playerIds: ["p1"] });
        assert.ok(out.results[0].ok, JSON.stringify(out.results));
      });
      check(`assign ${t}`, u, r, ASSIGN[t].includes(u));
    }
    const f = await get("clubs/C1/players/p1");
    assert.deepEqual(ids(f), ASSIGN[t].length ? [t] : []);
  });
  test(`matrix unassign_club_players on ${t}: allowed for [${ASSIGN[t].join(", ")}]`, { skip }, async () => {
    await seed();
    await put("clubs/C1/players/p1", player("p1", "Sam Lee", "2018-03-04", t === "TN" ? [] : [t]));
    for (const u of USERS) check(`unassign ${t}`, u, await attempt(() => unassignClubPlayers(ctx(u), { clubId: "C1", teamId: t, playerIds: ["p1"] })), ASSIGN[t].includes(u));
    const f = await get("clubs/C1/players/p1");
    assert.deepEqual(ids(f), []);
    if (t !== "TN") assert.ok(f.teams.arrayValue.values[0].mapValue.fields.removedAt, "history kept with removedAt");
  });
  test(`matrix set_team_roster_from_club_players on ${t}: allowed for [${LINK[t].join(", ")}]`, { skip }, async () => {
    await seed();
    for (const u of USERS) {
      const r = await attempt(async () => {
        const out = await setTeamRosterFromClubPlayers(ctx(u), { teamId: t, links: [{ playerId: "p1", slot: 4 }] });
        assert.ok(out.results[0].linked, JSON.stringify(out.results));
      });
      check(`link roster ${t}`, u, r, LINK[t].includes(u));
    }
    if (LINK[t].length) {
      const roster = await get(`teams/${t}/roster/data`);
      const s4 = roster.players.arrayValue.values.find((v: any) => v.mapValue.fields.slotId.integerValue === "4").mapValue.fields;
      assert.equal(s4.playerId.stringValue, "p1"); assert.equal(s4.name.stringValue, "Sam Lee");
      assert.ok(ids(await get("clubs/C1/players/p1")).includes(t), "linking assigns the player to the team");
    }
  });
  test(`matrix update_team_settings on ${t}: allowed for [${SETTINGS[t].join(", ")}]`, { skip }, async () => {
    await seed();
    for (const u of USERS) check(`team settings ${t}`, u, await attempt(() => updateTeamSettings(ctx(u), { teamId: t, ageGroup: "u17", season: 2028 })), SETTINGS[t].includes(u));
    if (SETTINGS[t].length) {
      const m = await get(`teams/${t}/metadata/info`);
      assert.equal(m.ageGroup.stringValue, "U17"); assert.equal(m.maxAgeOn1Jan.integerValue, "16"); assert.equal(m.season.integerValue, "2028");
    }
  });
}

test("matrix update_club_player: names for managers, date of birth for Owner / Club Admins only", { skip }, async () => {
  await seed();
  for (const u of USERS) check("rename club player", u, await attempt(() => updateClubPlayer(ctx(u), { clubId: "C1", playerId: "p1", preferredName: `Sammy ${u}` })), MANAGERS.includes(u));
  for (const u of USERS) check("club player DOB", u, await attempt(() => updateClubPlayer(ctx(u), { clubId: "C1", playerId: "p2", dateOfBirth: u === "owner" ? "2014-05-06" : "2014-05-07" })), CLUB_ADMINS.includes(u));
  const f = await get("clubs/C1/players/p1");
  assert.equal(f.nameKey.stringValue, "sam lee sammy coach");
  assert.equal((await get("clubs/C1/players/p2")).dateOfBirth.stringValue, "2014-05-07");
  assert.match(await attempt(() => updateClubPlayer(ctx("coach"), { clubId: "C1", playerId: "p2", dateOfBirth: "2014-01-01" })), /Only the club's Owner and Club Admins/);
});

test("matrix multi-team kit update: each user changes exactly the teams the app lets them edit", { skip }, async () => {
  for (const u of USERS) {
    await seed();
    const r = await attempt(async () => {
      const p = await previewMultiTeamUpdate(ctx(u), { target: "kit", fields: { game: "Wet weather: no games" }, teamIds: [...TEAMS] });
      const want = TEAMS.filter(t => DETAILS[t].includes(u));
      assert.deepEqual(p.teams.filter((x: any) => x.willChange).map((x: any) => x.teamId), want, `${u} preview`);
      if (p.previewToken) {
        const a = await applyMultiTeamUpdate(ctx(u), { previewToken: p.previewToken });
        assert.deepEqual(a.results.filter((x: any) => x.updated).map((x: any) => x.teamId), want, `${u} apply`);
      }
      for (const t of TEAMS) assert.equal((await get(`teams/${t}/details/kit`)).game?.stringValue ?? null, want.includes(t) ? "Wet weather: no games" : null, `${u} ${t}`);
    });
    assert.equal(r, "ok", `${u}: ${r}`);
  }
});

test("multi-team next match: clubId picks every club team; a team changed since the preview is skipped", { skip }, async () => {
  await seed();
  const p = await previewMultiTeamUpdate(ctx("cadm"), { target: "next_fixture", fields: { locationName: "CANCELLED - wet weather", matchTime: "" }, clubId: "C1" });
  assert.deepEqual(p.teams.map((x: any) => x.teamId).sort(), ["TA", "TB", "TG", "TS"]);
  await put("teams/TB/details/location", { matchDate: "2026-12-12", matchTime: "10:00:00", locationName: "Coach moved it", lastModifiedUtc: ts() });
  const a = await applyMultiTeamUpdate(ctx("cadm"), { previewToken: p.previewToken! });
  assert.deepEqual(a.results.filter((x: any) => x.updated).map((x: any) => x.teamId).sort(), ["TA", "TG", "TS"]);
  assert.match(String(a.results.find((x: any) => x.teamId === "TB").reason), /Changed by someone else/);
  assert.equal((await get("teams/TB/details/location")).locationName.stringValue, "Coach moved it");
  assert.equal((await get("teams/TA/details/location")).locationName.stringValue, "CANCELLED - wet weather");
  // single use; a retry returns the first result and writes nothing
  const again = await applyMultiTeamUpdate(ctx("cadm"), { previewToken: p.previewToken! });
  assert.equal((again as any).alreadyApplied, true);
  assert.match(await attempt(() => applyMultiTeamUpdate(ctx("owner"), { previewToken: p.previewToken! })), /expired, was already used, or belongs to another/);
});

test("matrix club announcement: Owner and Club Admins post to every club team chat, labelled; still can't read chat", { skip }, async () => {
  await seed();
  for (const u of USERS) {
    const r = await attempt(async () => {
      const p = await previewClubAnnouncement(ctx(u), { clubId: "C1", text: `No games this weekend (${u})` });
      const a = await applyClubAnnouncement(ctx(u), { previewToken: p.previewToken });
      assert.equal(a.summary.posted, 4, JSON.stringify(a));
    });
    check("club announcement", u, r, CLUB_ADMINS.includes(u));
  }
  for (const t of ["TA", "TB", "TS", "TG"]) {
    const ann = (await list(`teams/${t}/messages`)).filter(d => d.fields.kind?.stringValue === "club_announcement");
    assert.equal(ann.length, 2, t);
    assert.equal(ann[0].fields.clubName.stringValue, "Cape Crusaders");
  }
  assert.equal((await list("teams/TN/messages")).length, 1, "nickname team untouched");
  assert.match(await attempt(() => getMessagesSince(ctx("owner"), "TA", "2026-01-01T00:00:00Z")), /only for members/);
  // chosen teams only
  const p = await previewClubAnnouncement(ctx("owner"), { clubId: "C1", text: "U10 only", teamIds: ["TA"] });
  assert.deepEqual(p.teams.map(t => t.teamId), ["TA"]);
  assert.match(await attempt(() => previewClubAnnouncement(ctx("owner"), { clubId: "C1", text: "x", teamIds: ["TN"] })), /Not teams in this club/);
});

test("import preview: age groups, missing / invalid DOB, duplicates (app guard + close matches), batch twins, team eligibility", { skip }, async () => {
  await seed();
  const p = await previewClubPlayerImport(ctx("owner"), { clubId: "C1", teamId: "TA", rows: [
    { name: "Mia Chen", dateOfBirth: "2018-01-01" },          // 1 Jan: age 9 on 1 Jan 2027 -> U10, fits TA
    { name: "Sam Lee", dateOfBirth: "2018-03-04" },           // exact duplicate of p1 (same DOB) -> use_existing
    { name: "Ava Jones", dateOfBirth: "2015-05-05" },         // same name as p2, different DOB -> needs_decision
    { name: "Sam Leee", dateOfBirth: "2018-03-04" },          // close spelling -> needs_decision
    { name: "No Dob" },                                        // missing DOB -> error
    { name: "Bad Dob", dateOfBirth: "2018-02-30" },           // invalid -> error
    { name: "Old Kid", dateOfBirth: "2014-01-02" },           // age 12: too old for U10 -> created, not assigned
    { name: "Mia  Chen", dateOfBirth: "2018-01-01" },         // batch twin of row 1 -> error
    { name: "Fut Ure", dateOfBirth: "2099-01-01" },           // future -> error
  ] });
  const by = (n: number) => p.rows[n - 1];
  assert.equal(by(1).action, "create"); assert.equal(by(1).ageGroup, "U10"); assert.equal(by(1).team.willAssign, true);
  assert.equal(by(2).action, "use_existing"); assert.equal(by(2).possibleDuplicates[0].playerId, "p1");
  assert.equal(by(3).action, "needs_decision"); assert.equal(by(3).possibleDuplicates[0].match, "same name, different date of birth");
  assert.equal(by(4).action, "needs_decision"); assert.equal(by(4).possibleDuplicates[0].match, "similar spelling");
  assert.equal(by(5).action, "error"); assert.match(by(5).errors[0], /missing/);
  assert.equal(by(6).action, "error");
  assert.equal(by(7).action, "create"); assert.equal(by(7).team.willAssign, false); assert.match(by(7).team.reason, /too old for U10/);
  assert.equal(by(8).action, "error"); assert.match(by(8).errors[0], /row 1/);
  assert.equal(by(9).action, "error");
  const a = await applyClubPlayerImport(ctx("owner"), { previewToken: p.previewToken, decisions: [{ row: 3, action: "create" }, { row: 4, action: "use_existing", playerId: "p1" }] });
  assert.deepEqual(a.summary, { created: 3, usedExisting: 2, skipped: 4, failed: 0, assigned: 2 });
  const docs = await list("clubs/C1/players");
  assert.equal(docs.length, 6);
  const mia = docs.find(d => d.fields.name.stringValue === "Mia Chen");
  assert.deepEqual(ids(mia.fields), ["TA"]);
  const old = docs.find(d => d.fields.name.stringValue === "Old Kid");
  assert.deepEqual(ids(old.fields), []);
  assert.deepEqual(ids(await get("clubs/C1/players/p1")), ["TA"], "use_existing assigns the existing player");
  // retry is a no-op
  const again = await applyClubPlayerImport(ctx("owner"), { previewToken: p.previewToken });
  assert.equal((again as any).alreadyApplied, true);
  assert.equal((await list("clubs/C1/players")).length, 6);
});

test("import as coach: rows for their own team are assigned; rows for another team are created but not assigned", { skip }, async () => {
  await seed();
  const p = await previewClubPlayerImport(ctx("coach"), { clubId: "C1", rows: [{ name: "Kai B", dateOfBirth: "2016-07-07", teamId: "TB" }, { name: "Lou A", dateOfBirth: "2018-07-07", teamId: "TA" }] });
  assert.equal(p.rows[0].team.willAssign, true);
  assert.equal(p.rows[1].team.willAssign, false); assert.match(p.rows[1].team.reason, /team admin/);
  const a = await applyClubPlayerImport(ctx("coach"), { previewToken: p.previewToken });
  assert.equal(a.summary.created, 2); assert.equal(a.summary.assigned, 1);
});

test("assign follows the app: play up yes, play down no; team needs an age group; one write per player", { skip }, async () => {
  await seed();
  const r = await assignClubPlayers(ctx("owner"), { clubId: "C1", teamId: "TA", playerIds: ["p1", "p2", "missing"] });
  assert.deepEqual(r.results.map((x: any) => x.ok), [true, false, false]);
  assert.match(String(r.results[1].reason), /age 12 on 1 Jan 2027 — too old for U10/);
  assert.ok((await assignClubPlayers(ctx("cadm"), { clubId: "C1", teamId: "TS", playerIds: ["p2"] })).results[0].ok, "plays up into U14");
  await put("teams/TA/metadata/info", { teamName: "U10 Red", createdBy: "cadm", clubId: "C1", clubName: "Cape Crusaders", kind: "clubbed", teamAdminCount: 0 });
  assert.match(await attempt(() => assignClubPlayers(ctx("owner"), { clubId: "C1", teamId: "TA", playerIds: ["p1"] })), /does not have an age group/);
  await updateTeamSettings(ctx("owner"), { teamId: "TA", ageGroup: "U10", season: SEASON });
  assert.ok((await assignClubPlayers(ctx("owner"), { clubId: "C1", teamId: "TA", playerIds: ["p1"] })).results[0].ok);
});

test("update_roster refuses to rename a slot linked to a club player and points to the club player record", { skip }, async () => {
  await seed();
  const r = await attempt(() => updateRoster(ctx("coach"), "TB", [{ player: 3, newName: "Someone Else" }]));
  assert.match(r, /linked to a club player \(clubPlayerId p3\).*update_club_player/);
  assert.equal((await get("teams/TB/roster/data")).players.arrayValue.values[2].mapValue.fields.name.stringValue, "Cy Linked");
  assert.equal(await attempt(() => updateRoster(ctx("coach"), "TB", [{ player: 3, status: "field", cell: 5 }])), "ok", "status changes still work");
  assert.equal(await attempt(() => updateRoster(ctx("coach"), "TB", [{ player: 4, newName: "Dee" }])), "ok", "unlinked slots can be renamed");
});

test("roster clear: unlinks the slot and takes the player off the team (the app's Clear button)", { skip }, async () => {
  await seed();
  const r = await setTeamRosterFromClubPlayers(ctx("coach"), { teamId: "TB", clear: [3] });
  assert.equal(r.results[0].cleared, true);
  const s3 = (await get("teams/TB/roster/data")).players.arrayValue.values[2].mapValue.fields;
  assert.equal(s3.playerId.stringValue, ""); assert.equal(s3.name.stringValue, "#03 Player");
  assert.deepEqual(ids(await get("clubs/C1/players/p3")), []);
  // moving: link p1 into slot 2, then slot 4; slot 2 goes back to default
  await setTeamRosterFromClubPlayers(ctx("coach"), { teamId: "TB", links: [{ playerId: "p1", slot: 2 }] });
  await setTeamRosterFromClubPlayers(ctx("coach"), { teamId: "TB", links: [{ playerId: "p1", slot: 4 }] });
  const ps = (await get("teams/TB/roster/data")).players.arrayValue.values.map((v: any) => [v.mapValue.fields.name.stringValue, v.mapValue.fields.playerId?.stringValue ?? ""]);
  assert.deepEqual(ps[1], ["#02 Player", ""]); assert.deepEqual(ps[3], ["Sam Lee", "p1"]);
});

test("a team admin of a club team with no club membership yet becomes a coach the same way the app does", { skip }, async () => {
  await seed();
  await put("teams/TA/members/newc", { uid: "newc", role: "admin", displayName: "New Coach" });
  await put("teams/TA/metadata/info", { teamName: "U10 Red", createdBy: "cadm", clubId: "C1", clubName: "Cape Crusaders", kind: "clubbed", teamAdminCount: 1, ageGroup: "U10", season: SEASON, maxAgeOn1Jan: 9 });
  assert.match(await attempt(() => listClubPlayers(ctx("newc", false), { clubId: "C1" })), /open Club players once/, "read-only connections never write the coach seat");
  assert.equal((await listClubPlayers(ctx("newc"), { clubId: "C1" })).count, 3);
  const m = await get("clubs/C1/members/newc");
  assert.equal(m.coachTeamId.stringValue, "TA"); assert.equal(m.role.stringValue, "member"); assert.equal(m.joinedViaTeamId.stringValue, "TA");
  assert.match(await attempt(() => assignClubPlayers(ctx("owner"), { clubId: "C1", teamId: "TA", playerIds: ["p1"] })), /own team admin/, "club admins lose full control once TA has a team admin");
  assert.ok((await assignClubPlayers(ctx("newc"), { clubId: "C1", teamId: "TA", playerIds: ["p1"] })).results[0].ok);
});

test("previews need a read-and-write connection; tokens are single-use and per user", { skip }, async () => {
  await seed();
  for (const f of [
    () => previewClubPlayerImport(ctx("owner", false), { clubId: "C1", rows: [{ name: "A B", dateOfBirth: "2017-01-02" }] }),
    () => previewMultiTeamUpdate(ctx("owner", false), { target: "kit", fields: { game: "x" }, teamIds: ["TA"] }),
    () => previewClubAnnouncement(ctx("owner", false), { clubId: "C1", text: "x" }),
  ]) assert.match(await attempt(f), /read-only/);
  const p = await previewClubAnnouncement(ctx("owner"), { clubId: "C1", text: "hello" });
  assert.match(await attempt(() => applyClubAnnouncement(ctx("cadm"), { previewToken: p.previewToken })), /belongs to another/);
  assert.match(await attempt(() => applyClubPlayerImport(ctx("owner"), { previewToken: p.previewToken })), /expired, was already used/, "wrong kind");
  assert.equal((await applyClubAnnouncement(ctx("owner"), { previewToken: p.previewToken })).summary.posted, 4);
  assert.equal((await applyClubAnnouncement(ctx("owner"), { previewToken: p.previewToken }) as any).alreadyApplied, true);
  assert.equal((await list("teams/TA/messages")).length, 2, "posted once");
});

test("activity log: phase 2 writes are recorded with the role used, never names' dates of birth or announcement text", { skip }, async () => {
  await seed();
  const { MemoryActivitySink } = await import("../src/activity.js");
  const { makeWrap } = await import("../src/tools.js");
  const sink = new MemoryActivitySink();
  const c = { ...ctx("owner"), activity: sink };
  const wrap = makeWrap(c);
  const p = await previewClubPlayerImport(c, { clubId: "C1", rows: [{ name: "Secret Kid", dateOfBirth: "2017-06-09" }] });
  await wrap("apply_club_player_import", (a: any) => applyClubPlayerImport(c, a), true)({ previewToken: p.previewToken });
  const ann = await previewClubAnnouncement(c, { clubId: "C1", text: "Private announcement text" });
  await wrap("apply_club_announcement", (a: any) => applyClubAnnouncement(c, a), true)({ previewToken: ann.previewToken });
  await wrap("update_club_player", (a: any) => updateClubPlayer(c, a), true)({ clubId: "C1", playerId: "p1", dateOfBirth: "2018-03-09" });
  await wrap("assign_club_players", (a: any) => assignClubPlayers(c, a), true)({ clubId: "C1", teamId: "TB", playerIds: ["p1"] });
  assert.deepEqual(sink.records.map(r => [r.tool, r.ok]), [["apply_club_player_import", true], ["apply_club_announcement", true], ["update_club_player", true], ["assign_club_players", false]]);
  const all = JSON.stringify(sink.records);
  for (const secret of ["Secret Kid", "2017-06-09", "2018-03-09", "2018-03-04", "Private announcement text"]) assert.ok(!all.includes(secret), secret);
  assert.equal(sink.records[0].clubId, "C1");
  assert.match(sink.records[1].summary!.join(" "), /club announcement \(25 characters\) to 4 teams/);
  assert.match(String(sink.records[3].error), /own team admin/);
});
