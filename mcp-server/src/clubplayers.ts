/**
 * AI phase 2: the club player list (clubs/{clubId}/players/{playerId}), following the app
 * (Services/ClubPlayerService.cs, Pages/ChangePlayerPage.xaml.cs, PR #15 answers):
 *
 *   Who            list   add / import   rename   date of birth   assign / unassign            link roster slots
 *   club Owner     yes    yes            yes      yes             teams with no other admin     same as roster edit
 *   Club Admin     yes    yes            yes      yes             teams with no other admin     same as roster edit
 *   coach          yes    yes            yes      no              teams they are team admin of  their teams
 *   (coach = team admin of one of the club's teams; recorded on the club membership as coachTeamId,
 *    the same way the app's GetAccessAsync does, so the rules can check it.)
 *
 * Never through the AI: delete, archive / restore, merge (Andrew, 7 Dec 2026: no deletes through the AI;
 * PR #15: only club admins merge or archive, in the app). A full date of birth is required for every new
 * player. Preferred name, never jersey number. Age group from the date of birth with a 1 January cutoff;
 * players may play up, never down. Writes go to Firestore as the signed-in user, so firestore.rules decide.
 *
 * The activity log records which players were created, linked and assigned (ids), never names' dates of birth.
 */
import { randomBytes } from "crypto";
import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { FirestoreError, FsDoc, Ts, ts } from "./firestore.js";
import { ToolRefused, listTeams, makeWrap } from "./tools.js";
import { AccessDenied, TeamAccess, clubRoleOf, getOrNull, resolveAccess } from "./permissions.js";
import { WriteContext, WriteRefused, gateWrite, conflictWrap, loadRosterForEdit, commitRoster, defaultSlotName, shapeRosterPlayer, SCOPE_WRITE_HINT } from "./writes.js";
import { withActivity } from "./activity.js";
import { DailyCap } from "./ratelimit.js";
import { savePlan, takePlan, saveDone } from "./plans.js";
import * as R from "./clubrules.js";

export const MAX_IMPORT_ROWS = 50;
let playerCreateCap = new DailyCap(Number(process.env.CLUB_PLAYER_DAILY_CAP ?? 500));
export function setPlayerCreateCap(c: DailyCap) { playerCreateCap = c; }

// ---- Access -----------------------------------------------------------------------------------------
export interface ClubAccess { clubId: string; clubName: string; role: "owner" | "admin" | "coach"; isClubAdmin: boolean; coachTeamId: string | null; access: string; }

const denied = (clubId: string) => `Only the club's Owner, Club Admins and coaches (team admins of the club's teams) can use club ${clubId}'s player list.`;

/** Owner / Club Admin, or a coach (team admin of a team in this club). teamId picks the coach's team. */
export async function requireClubManager(ctx: WriteContext, clubId: string, teamId?: string): Promise<ClubAccess> {
  const club = await clubRoleOf(ctx, clubId);
  if (club.isAdmin) return { clubId, clubName: club.clubName, role: club.isOwner ? "owner" : "admin", isClubAdmin: true, coachTeamId: null, access: club.isOwner ? "club owner" : "club admin" };
  let t = teamId;
  if (!t) {
    const mine = (await listTeams(ctx)).teams.filter((x: any) => x.clubId === clubId && x.role === "admin").map((x: any) => String(x.teamId));
    if (!mine.length) throw new AccessDenied(denied(clubId));
    if (mine.length > 1) {
      const cm = await getOrNull(ctx, `clubs/${clubId}/members/${ctx.uid}`);
      const cur = String(cm?.data.coachTeamId ?? "");
      if (!mine.includes(cur)) throw new ToolRefused(`You coach more than one team in this club (${mine.join(", ")}). Pass teamId to say which team you are working for.`);
      t = cur;
    } else t = mine[0];
  }
  const a = await resolveAccess(ctx, t);
  if (a.clubId !== clubId || a.teamRole !== "admin") throw new AccessDenied(denied(clubId));
  await ensureCoachLink(ctx, clubId, t, a);
  return { clubId, clubName: a.clubName || club.clubName, role: "coach", isClubAdmin: false, coachTeamId: t, access: `coach (team admin of ${a.teamName || t})` };
}

/** Same as ClubPlayerService.EnsureCoachLinkAsync: record the coach's team on their club membership. */
async function ensureCoachLink(ctx: WriteContext, clubId: string, t: string, a: TeamAccess) {
  const path = `clubs/${clubId}/members/${ctx.uid}`;
  const cm = await getOrNull(ctx, path);
  if (cm && String(cm.data.coachTeamId ?? "") === t) return;
  if (!ctx.canWrite) throw new ToolRefused(`To see the club player list as a coach, open Club players once in the TurfTimer app on ${a.teamName || t} (or reconnect with read and write).`);
  const name = String(a.member?.data.displayName ?? "").trim().slice(0, 40) || "Coach";
  try {
    if (!cm) await ctx.fs.patchDoc(path, { role: "member", uid: ctx.uid, displayName: name, coachTeamId: t, joinedViaTeamId: t, addedAt: ts() }, { exists: false });
    else await ctx.fs.patchDoc(path, { coachTeamId: t }, cm.updateTime ? { updateTime: cm.updateTime } : { exists: true });
  } catch (e) {
    if (e instanceof FirestoreError && (e.status === 403 || e.conflict)) throw new ToolRefused("Could not record your coach seat for this club. Open Club players once in the app, then try again.");
    throw e;
  }
}

// ---- Reading ----------------------------------------------------------------------------------------
async function loadPlayers(ctx: WriteContext, clubId: string): Promise<FsDoc[]> {
  return ctx.fs.runQuery(`clubs/${clubId}`, { from: [{ collectionId: "players" }], limit: 2000 });
}

type Entry = { teamId: string; teamName: string; season: number; assignedAt?: string | null; removedAt?: string | null };
const entriesOf = (d: FsDoc): Entry[] => (Array.isArray(d.data.teams) ? d.data.teams as any[] : [])
  .filter(e => e && typeof e === "object").map(e => ({ teamId: String(e.teamId ?? ""), teamName: String(e.teamName ?? ""), season: Number(e.season ?? 0), assignedAt: e.assignedAt ?? null, removedAt: e.removedAt ?? null }));
/** teamIds as stored (the rules compare against this list). */
const rawTeamIds = (d: FsDoc): string[] => Array.isArray(d.data.teamIds) ? (d.data.teamIds as unknown[]).map(String).filter(Boolean) : [];
/** The app's view: teamIds, or open history entries when teamIds is empty. */
const currentTeamIds = (d: FsDoc): string[] => {
  const raw = rawTeamIds(d);
  return raw.length ? [...new Set(raw)] : [...new Set(entriesOf(d).filter(e => !e.removedAt && e.teamId).map(e => e.teamId))];
};
const encEntries = (list: Entry[]) => list.map(e => ({
  teamId: e.teamId, teamName: e.teamName, season: e.season,
  ...(e.assignedAt ? { assignedAt: ts(e.assignedAt) } : {}),
  ...(e.removedAt ? { removedAt: ts(e.removedAt) } : {}),
}));
const str = (v: unknown) => (typeof v === "string" ? v : "");
const displayNameOf = (d: FsDoc) => {
  const n = str(d.data.name), p = str(d.data.preferredName).trim();
  return p ? `${n} (${p})` : n;
};

function shapeClubPlayer(d: FsDoc, season: number, teamNames: Map<string, string>) {
  const dob = R.parseDob(str(d.data.dateOfBirth));
  const entries = entriesOf(d);
  return {
    playerId: d.id,
    name: str(d.data.name),
    preferredName: str(d.data.preferredName) || null,
    displayName: displayNameOf(d),
    dateOfBirth: dob?.iso ?? null,
    ageGroup: dob ? R.ageGroupFor(dob, season) : null,
    status: str(d.data.status) || "active",
    teams: currentTeamIds(d).map(id => ({ teamId: id, teamName: teamNames.get(id) || entries.filter(e => e.teamId === id).at(-1)?.teamName || null })),
  };
}

export async function listClubPlayers(ctx: WriteContext, a: { clubId: string; teamId?: string; search?: string; onTeamId?: string; includeArchived?: boolean; season?: number }) {
  const ca = await requireClubManager(ctx, a.clubId, a.teamId);
  const season = a.season ?? R.currentSeason();
  const docs = (await loadPlayers(ctx, a.clubId))
    .filter(d => a.includeArchived || str(d.data.status) !== "archived")
    .filter(d => R.matchesSearch(str(d.data.nameKey) || R.buildNameKey(str(d.data.name), str(d.data.preferredName)), a.search))
    .filter(d => !a.onTeamId || currentTeamIds(d).includes(a.onTeamId))
    .sort((x, y) => (str(x.data.nameKey) || str(x.data.name)).localeCompare(str(y.data.nameKey) || str(y.data.name)));
  const players = docs.map(d => shapeClubPlayer(d, season, new Map()));
  return {
    clubId: a.clubId, clubName: ca.clubName, access: ca.access, season, count: players.length, players,
    note: `Age groups use a 1 January ${season} cutoff (born on 1 January counts as already that age). Players may play up, never down. Club Owners and Club Admins can change dates of birth; coaches can change names and preferred names.`,
  };
}

// ---- Teams ------------------------------------------------------------------------------------------
interface TeamInfo { teamId: string; teamName: string; clubId: string; ageGroup: string | null; season: number | null; maxAge: number | null; acc: TeamAccess; }

async function teamInfo(ctx: WriteContext, t: string, cache: Map<string, TeamInfo>): Promise<TeamInfo> {
  const hit = cache.get(t);
  if (hit) return hit;
  const acc = await resolveAccess(ctx, t);
  const m = acc.meta ?? {};
  const info: TeamInfo = {
    teamId: t, teamName: acc.teamName || t, clubId: acc.clubId,
    ageGroup: str(m.ageGroup) || null,
    season: typeof m.season === "number" ? m.season : null,
    maxAge: typeof m.maxAgeOn1Jan === "number" ? m.maxAgeOn1Jan : null, acc,
  };
  cache.set(t, info);
  return info;
}

/** canAssignToTeam (rules) as the app applies it: the team's admin, or a club admin with full control. */
function assignBlocker(clubId: string, ti: TeamInfo): string | null {
  if (!ti.acc.exists) return `Team ${ti.teamId} was not found.`;
  if (ti.clubId !== clubId) return `${ti.teamName} is not a team in this club.`;
  if (ti.acc.teamRole === "admin" || ti.acc.clubFull) return null;
  if (ti.acc.isClubAdmin) return `${ti.teamName} has its own team admin, so only they can assign or remove its players.`;
  return `Only ${ti.teamName}'s team admin (its coach) or a club admin with full control can assign or remove its players.`;
}

/** ClubPlayerService.AssignToTeamAsync pre-checks: season and a known age group on the team. */
function teamAgeBlocker(ti: TeamInfo): string | null {
  const label = R.canonicalAgeGroup(ti.ageGroup);
  if (!label) return `${ti.teamName} does not have an age group yet. Set it first with update_team_settings (or in the app).`;
  if (ti.season == null || ti.season < 2000 || ti.season > 2100) return `${ti.teamName} needs a season year. Set it first with update_team_settings.`;
  if (label !== R.OPEN && ti.maxAge !== R.maxAgeOn1Jan(label)) return `${ti.teamName}'s age group needs saving again before players can be assigned (update_team_settings with ageGroup "${label}").`;
  return null;
}

type AssignResult = { ok: boolean; already?: boolean; reason?: string; warning?: string };

const rowError = (e: unknown): string => {
  if (e instanceof FirestoreError) return e.conflict ? "Someone changed this player at the same moment; nothing was saved for them. Try again." : e.status === 403 ? "Permission denied by TurfTimer rules." : `Firestore error ${e.status}.`;
  if (e instanceof ToolRefused || e instanceof AccessDenied) return e.message;
  throw e;
};

/** One assignment (rules: one team per write, play up only). Mirrors ClubPlayerAssignments.Assign. */
async function assignOne(ctx: WriteContext, clubId: string, d: FsDoc, ti: TeamInfo): Promise<AssignResult> {
  const raw = rawTeamIds(d);
  if (raw.includes(ti.teamId)) return { ok: true, already: true };
  if (str(d.data.status) === "archived") return { ok: false, reason: "This player is archived. A club admin can restore them in the app." };
  const block = assignBlocker(clubId, ti) ?? teamAgeBlocker(ti);
  if (block) return { ok: false, reason: block };
  const dob = R.parseDob(str(d.data.dateOfBirth));
  if (!dob) return { ok: false, reason: "This player needs a date of birth before they can be assigned (a club admin can add it)." };
  const why = R.ineligibilityReason(dob, ti.ageGroup, ti.season!);
  if (why) return { ok: false, reason: why };
  const now = new Date().toISOString();
  const entries = entriesOf(d);
  const others = new Set(currentTeamIds(d).filter(id => id !== ti.teamId));
  const open = entries.find(e => e.teamId === ti.teamId && e.season === ti.season && !e.removedAt);
  const closed = [...entries].reverse().find(e => e.teamId === ti.teamId && e.season === ti.season && e.removedAt);
  if (open) open.teamName = ti.teamName || open.teamName;
  else if (closed) { closed.removedAt = null; closed.assignedAt = now; closed.teamName = ti.teamName || closed.teamName; }
  else entries.push({ teamId: ti.teamId, teamName: ti.teamName, season: ti.season!, assignedAt: now });
  try {
    await ctx.fs.patchDoc(d.path, {
      teams: encEntries(entries), teamIds: [...raw, ti.teamId], assignmentTeamId: ti.teamId,
      updatedAt: ts(now), updatedBy: ctx.uid, lastUsedAt: ts(now), dobYear: dob.year, dobMonth: dob.month, dobDay: dob.day,
    }, d.updateTime ? { updateTime: d.updateTime } : { exists: true });
  } catch (e) { return { ok: false, reason: rowError(e) }; }
  return { ok: true, ...(others.size >= R.TEAM_COUNT_WARNING_AT ? { warning: `This player is already assigned to ${R.TEAM_COUNT_WARNING_AT} or more teams.` } : {}) };
}

/** ClubPlayerAssignments.Unassign: close every open entry for the team, drop it from teamIds. */
async function unassignOne(ctx: WriteContext, clubId: string, d: FsDoc, ti: TeamInfo): Promise<AssignResult> {
  const raw = rawTeamIds(d);
  if (!raw.includes(ti.teamId)) return { ok: true, already: true };
  const block = assignBlocker(clubId, ti);
  if (block) return { ok: false, reason: block };
  const now = new Date().toISOString();
  const entries = entriesOf(d).map(e => (e.teamId === ti.teamId && !e.removedAt ? { ...e, removedAt: now } : e));
  const dob = R.parseDob(str(d.data.dateOfBirth));
  try {
    await ctx.fs.patchDoc(d.path, {
      teams: encEntries(entries), teamIds: raw.filter(id => id !== ti.teamId), assignmentTeamId: ti.teamId,
      updatedAt: ts(now), updatedBy: ctx.uid, lastUsedAt: ts(now), ...(dob ? { dobYear: dob.year, dobMonth: dob.month, dobDay: dob.day } : {}),
    }, d.updateTime ? { updateTime: d.updateTime } : { exists: true });
  } catch (e) { return { ok: false, reason: rowError(e) }; }
  return { ok: true };
}

const pid = z.string().min(1).max(64).regex(/^[A-Za-z0-9_-]+$/, "playerId is letters, digits, - and _ only");

async function getPlayer(ctx: WriteContext, clubId: string, playerId: string): Promise<FsDoc | null> {
  try { return await ctx.fs.getDoc(`clubs/${clubId}/players/${playerId}`); }
  catch (e) { if (e instanceof FirestoreError && e.status === 403) throw new AccessDenied(denied(clubId)); throw e; }
}

async function bulkAssign(ctx: WriteContext, a: { clubId: string; teamId: string; playerIds: string[] }, remove: boolean) {
  gateWrite(ctx);
  const ids = [...new Set(a.playerIds)];
  if (!ids.length || ids.length > MAX_IMPORT_ROWS) throw new WriteRefused(`Give 1 to ${MAX_IMPORT_ROWS} playerIds.`);
  const ca = await requireClubManager(ctx, a.clubId, a.teamId);
  const ti = await teamInfo(ctx, a.teamId, new Map());
  const block = assignBlocker(a.clubId, ti) ?? (remove ? null : teamAgeBlocker(ti));
  if (block) throw new WriteRefused(block);
  const results = [];
  for (const id of ids) {
    const d = await getPlayer(ctx, a.clubId, id);
    if (!d) { results.push({ playerId: id, ok: false, reason: "Player not found in this club." }); continue; }
    const r = remove ? await unassignOne(ctx, a.clubId, d, ti) : await assignOne(ctx, a.clubId, d, ti);
    results.push({ playerId: id, displayName: displayNameOf(d), ...r });
  }
  const done = results.filter(r => r.ok && !(r as any).already).length;
  const verb = remove ? "removed from" : "assigned to";
  return withActivity({
    clubId: a.clubId, teamId: a.teamId, teamName: ti.teamName, access: ca.access, results,
    summary: `${done} ${verb} ${ti.teamName}; ${results.filter(r => (r as any).already).length} already ${remove ? "off" : "on"} the team; ${results.filter(r => !r.ok).length} refused.`,
    ...(remove ? { note: "Roster slots linked to these players are not changed. To clear a slot too, use set_team_roster_from_club_players with clear." } : { note: "Assigning puts the player on the team's club list; to put them in a roster slot use set_team_roster_from_club_players." }),
  }, {
    clubId: a.clubId, teamId: a.teamId, access: ca.access,
    summary: results.map(r => `${r.playerId}: ${r.ok ? ((r as any).already ? `already ${remove ? "off" : "on"} team` : verb + " team") : "refused: " + r.reason}`),
  });
}
export const assignClubPlayers = (ctx: WriteContext, a: { clubId: string; teamId: string; playerIds: string[] }) => bulkAssign(ctx, a, false);
export const unassignClubPlayers = (ctx: WriteContext, a: { clubId: string; teamId: string; playerIds: string[] }) => bulkAssign(ctx, a, true);

// ---- Edit name / preferred name / date of birth ------------------------------------------------------
export async function updateClubPlayer(ctx: WriteContext, a: { clubId: string; playerId: string; name?: string; preferredName?: string; dateOfBirth?: string; teamId?: string }) {
  gateWrite(ctx);
  const ca = await requireClubManager(ctx, a.clubId, a.teamId);
  const d = await getPlayer(ctx, a.clubId, a.playerId);
  if (!d) throw new WriteRefused("Player not found in this club.");
  const data: Record<string, unknown> = {};
  const log: string[] = [];
  let name = str(d.data.name), preferred = str(d.data.preferredName) || null;
  if (a.name !== undefined) {
    const n = R.cleanDisplay(a.name);
    if (!n) throw new WriteRefused("Enter the player's name.");
    if (n !== name) { log.push(`name: "${name}" -> "${n}"`); name = n; data.name = n; }
  }
  if (a.preferredName !== undefined) {
    const p = R.cleanDisplay(a.preferredName, R.MAX_PREFERRED) || null;
    if (p !== preferred) { log.push(`preferredName: "${preferred ?? ""}" -> "${p ?? ""}"`); preferred = p; data.preferredName = p; }
  }
  if ("name" in data || "preferredName" in data) data.nameKey = R.buildNameKey(name, preferred);
  if (a.dateOfBirth !== undefined) {
    if (!ca.isClubAdmin) throw new WriteRefused("Only the club's Owner and Club Admins can change a player's date of birth. Coaches can change names and preferred names.");
    const dob = R.parseDob(a.dateOfBirth);
    if (!dob) throw new WriteRefused("dateOfBirth must be a real date in the form YYYY-MM-DD.");
    if (dob.iso > R.todayIso()) throw new WriteRefused("Date of birth can't be in the future.");
    if (dob.year < 1950) throw new WriteRefused("Date of birth must be 1950 or later.");
    if (dob.iso !== str(d.data.dateOfBirth)) {
      log.push("dateOfBirth changed");
      Object.assign(data, { dateOfBirth: dob.iso, dobYear: dob.year, dobMonth: dob.month, dobDay: dob.day });
    }
  }
  if (!Object.keys(data).length) return withActivity({ clubId: a.clubId, playerId: d.id, updated: false, note: "Nothing changed." }, { clubId: a.clubId, access: ca.access, ids: { playerId: d.id }, summary: ["no changes"] });
  const now = ts();
  Object.assign(data, { updatedAt: now, updatedBy: ctx.uid });
  await conflictWrap(ctx.fs.patchDoc(d.path, data, d.updateTime ? { updateTime: d.updateTime } : { exists: true }));
  const after = { ...d, data: { ...d.data, ...data } };
  return withActivity({
    clubId: a.clubId, playerId: d.id, updated: true, player: shapeClubPlayer(after, R.currentSeason(), new Map()),
    note: "Roster slots already linked to this player keep the name they were given until they are linked again (set_team_roster_from_club_players) or edited in the app.",
  }, { clubId: a.clubId, access: ca.access, ids: { playerId: d.id }, summary: log });
}

// ---- Import: preview, then apply --------------------------------------------------------------------
export interface ImportRowIn { name: string; dateOfBirth?: string; preferredName?: string; teamId?: string; }
type Candidate = { playerId: string; displayName: string; dateOfBirth: string | null; match: string };
type PlanRow = { row: number; name: string; preferredName: string | null; dob: string | null; action: "create" | "use_existing" | "needs_decision" | "error"; candidates: string[]; teamId: string | null; teamOk: boolean };

export async function previewClubPlayerImport(ctx: WriteContext, a: { clubId: string; rows: ImportRowIn[]; teamId?: string; season?: number }) {
  if (!ctx.canWrite) throw new WriteRefused(SCOPE_WRITE_HINT);
  if (!Array.isArray(a.rows) || !a.rows.length || a.rows.length > MAX_IMPORT_ROWS) throw new WriteRefused(`Send 1 to ${MAX_IMPORT_ROWS} rows per preview (split bigger lists into batches).`);
  const ca = await requireClubManager(ctx, a.clubId, a.teamId);
  const existing = await loadPlayers(ctx, a.clubId);
  const teams = new Map<string, TeamInfo>();
  const today = R.todayIso();
  const planRows: PlanRow[] = [];
  const out: any[] = [];
  const seen: { row: number; key: string; dob: string | null }[] = [];
  for (let i = 0; i < a.rows.length; i++) {
    const r = a.rows[i] ?? ({} as ImportRowIn);
    const row = i + 1;
    const errors: string[] = [], warnings: string[] = [];
    const name = R.cleanDisplay(r.name);
    const preferred = R.cleanDisplay(r.preferredName, R.MAX_PREFERRED) || null;
    if (!name) errors.push("name is required");
    if (r.name && R.cleanDisplay(r.name, 10_000).length > R.MAX_NAME) warnings.push(`name shortened to ${R.MAX_NAME} characters`);
    let dob: R.Dob | null = null;
    if (!r.dateOfBirth || !String(r.dateOfBirth).trim()) errors.push("date of birth is missing (a full date of birth is required, YYYY-MM-DD)");
    else if (!(dob = R.parseDob(r.dateOfBirth))) errors.push(`date of birth "${String(r.dateOfBirth).slice(0, 20)}" is not a real date in the form YYYY-MM-DD`);
    else if (dob.iso > today) { errors.push("date of birth is in the future"); dob = null; }
    else if (dob.year < 1950) { errors.push("date of birth must be 1950 or later"); dob = null; }

    // Team (optional): eligibility and who may assign.
    const t = (r.teamId ?? a.teamId ?? "").trim() || null;
    let team: Record<string, unknown> | null = null;
    let teamOk = false;
    let season = a.season ?? R.currentSeason();
    if (t) {
      const ti = await teamInfo(ctx, t, teams);
      if (ti.season && ti.season >= 2000 && ti.season <= 2100) season = ti.season;
      const block = assignBlocker(a.clubId, ti) ?? teamAgeBlocker(ti);
      const why = !block && dob ? R.ineligibilityReason(dob, ti.ageGroup, ti.season!) : null;
      teamOk = !block && !!dob && !why;
      team = { teamId: t, teamName: ti.teamName, ageGroup: ti.ageGroup, season: ti.season, willAssign: teamOk, ...(block || why ? { reason: block ?? why } : {}) };
      if (block || why) warnings.push(`won't be assigned to ${ti.teamName}: ${block ?? why}`);
    }

    // Duplicates: exact (name or preferred name, the app's guard) and possible (§7.3); then within this batch.
    const candidates: Candidate[] = [];
    if (name) for (const d of existing) {
      const exact = R.isExactDuplicate(name, str(d.data.name), str(d.data.preferredName));
      const dDob = R.parseDob(str(d.data.dateOfBirth));
      const close = exact ? null : R.possibleDuplicateReason(name, dob?.year ?? null, str(d.data.name), dDob?.year ?? null);
      if (exact || close) candidates.push({ playerId: d.id, displayName: displayNameOf(d), dateOfBirth: dDob?.iso ?? null, match: exact ? (dDob && dob && dDob.iso === dob.iso ? "same name and date of birth" : "same name, different date of birth") : close! });
    }
    const key = R.normalizeName(name);
    const twin = seen.find(s => key && s.key === key);
    if (twin && twin.dob === (dob?.iso ?? null)) errors.push(`same name and date of birth as row ${twin.row} in this batch`);
    else if (twin) warnings.push(`same name as row ${twin.row} in this batch (different date of birth)`);
    if (key) seen.push({ row, key, dob: dob?.iso ?? null });

    const same = candidates.filter(c => c.match === "same name and date of birth");
    let action: PlanRow["action"] = errors.length ? "error" : same.length === 1 && candidates.length === 1 ? "use_existing" : candidates.length ? "needs_decision" : "create";
    if (action === "use_existing" && preferred && preferred !== (str(existing.find(d => d.id === same[0].playerId)?.data.preferredName) || null)) warnings.push("the existing player has a different preferred name (it is not changed)");
    planRows.push({ row, name, preferredName: preferred, dob: dob?.iso ?? null, action, candidates: candidates.map(c => c.playerId), teamId: t, teamOk });
    out.push({
      row, name, preferredName: preferred, dateOfBirth: dob?.iso ?? null,
      ageGroup: dob ? R.ageGroupFor(dob, season) : null, season,
      action, ...(errors.length ? { errors } : {}), ...(warnings.length ? { warnings } : {}),
      ...(candidates.length ? { possibleDuplicates: candidates } : {}), ...(team ? { team } : {}),
    });
  }
  const plan = await savePlan(ctx.store, ctx.uid, "club_player_import", { clubId: a.clubId, role: ca.role, coachTeamId: ca.coachTeamId, rows: planRows });
  const count = (k: string) => out.filter(o => o.action === k).length;
  return {
    clubId: a.clubId, clubName: ca.clubName, access: ca.access, ...plan,
    summary: { rows: out.length, create: count("create"), useExisting: count("use_existing"), needsDecision: count("needs_decision"), errors: count("error"), willAssign: out.filter(o => (o.team as any)?.willAssign).length },
    rows: out,
    next: "Nothing is saved yet. Show this to the user. Then call apply_club_player_import with previewToken. Rows marked needs_decision are skipped unless you pass decisions [{row, action: 'create' | 'use_existing' | 'skip', playerId}] (playerId from possibleDuplicates for use_existing). Rows with errors are never saved: fix them and preview again.",
  };
}

export async function applyClubPlayerImport(ctx: WriteContext, a: { previewToken: string; decisions?: { row: number; action: "create" | "use_existing" | "skip"; playerId?: string }[] }) {
  gateWrite(ctx);
  const { plan, done } = await takePlan(ctx.store, ctx.uid, "club_player_import", a.previewToken);
  if (done) return { ...done, alreadyApplied: true, note: "This preview was already applied; these are its results. Nothing was written again." };
  const clubId = String(plan!.clubId);
  const ca = await requireClubManager(ctx, clubId, plan!.coachTeamId || undefined);
  const rows = plan!.rows as PlanRow[];
  const decisions = new Map((a.decisions ?? []).map(d => [d.row, d]));
  const creates = rows.filter(r => r.action !== "error" && (decisions.get(r.row)?.action ?? r.action) === "create").length;
  if (playerCreateCap.peek(ctx.uid) + creates > playerCreateCap.limit) throw new WriteRefused(`That would go over today's limit of ${playerCreateCap.limit} new club players through this connection. Try a smaller batch tomorrow.`);
  const existing = new Map((await loadPlayers(ctx, clubId)).map(d => [d.id, d]));
  const teams = new Map<string, TeamInfo>();
  const results: Record<string, unknown>[] = [];
  const log: string[] = [];
  for (const r of rows) {
    const dec = decisions.get(r.row);
    const action = r.action === "error" ? "error" : dec?.action ?? r.action;
    const res: Record<string, unknown> = { row: r.row, name: r.name };
    if (action === "error") { results.push({ ...res, outcome: "skipped", reason: "this row had errors in the preview" }); continue; }
    if (action === "skip") { results.push({ ...res, outcome: "skipped", reason: "skipped as asked" }); continue; }
    if (action === "needs_decision") { results.push({ ...res, outcome: "skipped", reason: "possible duplicate: needs a decision (create, use_existing or skip)" }); continue; }
    let d: FsDoc | null = null;
    try {
      if (action === "use_existing") {
        const id = dec?.playerId ?? (r.candidates.length === 1 ? r.candidates[0] : "");
        if (!id || !r.candidates.includes(id)) { results.push({ ...res, outcome: "skipped", reason: "use_existing needs a playerId from this row's possibleDuplicates" }); continue; }
        d = existing.get(id) ?? null;
        if (!d) { results.push({ ...res, outcome: "skipped", reason: "that existing player is no longer in the club list" }); continue; }
        Object.assign(res, { outcome: "used_existing", playerId: id });
        log.push(`row ${r.row}: used existing player ${id}`);
      } else {
        // Re-check the app's exact-duplicate guard: someone may have added this player since the preview.
        if (!dec) {
          const late = [...existing.values()].find(x => !r.candidates.includes(x.id) && R.isExactDuplicate(r.name, str(x.data.name), str(x.data.preferredName)));
          if (late) { results.push({ ...res, outcome: "skipped", reason: `a player with this name was added since the preview (${late.id}); preview again` }); continue; }
        }
        const dob = R.parseDob(r.dob)!;
        const id = randomBytes(10).toString("hex");
        const now = ts();
        const path = `clubs/${clubId}/players/${id}`;
        await ctx.fs.patchDoc(path, {
          playerId: id, name: r.name, preferredName: r.preferredName, nameKey: R.buildNameKey(r.name, r.preferredName),
          dateOfBirth: dob.iso, dobYear: dob.year, dobMonth: dob.month, dobDay: dob.day,
          teams: [], teamIds: [], status: "active", createdAt: now, createdBy: ctx.uid, updatedAt: now, lastUsedAt: now,
        }, { exists: false });
        playerCreateCap.take(ctx.uid);
        d = await ctx.fs.getDoc(path);
        Object.assign(res, { outcome: "created", playerId: id });
        log.push(`row ${r.row}: created player ${id}`);
      }
      if (r.teamId && d) {
        const ti = await teamInfo(ctx, r.teamId, teams);
        const asg = await assignOne(ctx, clubId, d, ti);
        Object.assign(res, { team: { teamId: r.teamId, teamName: ti.teamName, assigned: asg.ok, ...(asg.already ? { alreadyOnTeam: true } : {}), ...(asg.reason ? { reason: asg.reason } : {}), ...(asg.warning ? { warning: asg.warning } : {}) } });
        log.push(`row ${r.row}: ${asg.ok ? (asg.already ? "already on" : "assigned to") : "not assigned to"} ${r.teamId}`);
      }
    } catch (e) {
      Object.assign(res, { outcome: res.outcome ?? "failed", reason: rowError(e) });
      log.push(`row ${r.row}: failed`);
    }
    results.push(res);
  }
  const n = (k: string) => results.filter(x => x.outcome === k).length;
  const result = { clubId, access: ca.access, summary: { created: n("created"), usedExisting: n("used_existing"), skipped: n("skipped"), failed: n("failed"), assigned: results.filter(x => (x.team as any)?.assigned && !(x.team as any)?.alreadyOnTeam).length }, results };
  await saveDone(ctx.store, ctx.uid, "club_player_import", a.previewToken, result);
  return withActivity(result, { clubId, access: ca.access, summary: log.length ? log : ["nothing written"] });
}

// ---- Roster slots from club players (playerId links; ChangePlayerPage + GameViewModel.LinkClubPlayer) -----
export async function setTeamRosterFromClubPlayers(ctx: WriteContext, a: { teamId: string; links?: { playerId: string; slot?: number }[]; clear?: number[] }) {
  gateWrite(ctx);
  const links = a.links ?? [], clear = [...new Set(a.clear ?? [])];
  if (!links.length && !clear.length) throw new WriteRefused("Give links (club players to put in slots) and/or clear (slot numbers to unlink).");
  if (links.length > 16) throw new WriteRefused("Give at most 16 links.");
  const ti = await teamInfo(ctx, a.teamId, new Map());
  const acc = ti.acc;
  if (!acc.canEditRoster) {
    if (!acc.canReadTeamData) throw new AccessDenied(`Not a member of team ${a.teamId} (and not an Owner or Club Admin of its club)`);
    if (acc.isClubAdmin) throw new AccessDenied(`Team ${a.teamId} has a team admin, so only they can change its roster.`);
    throw new AccessDenied(`Only team admins can change this for team ${a.teamId}`);
  }
  if (!acc.clubId) throw new WriteRefused("This team is not in a club, so it has no club player list. Use update_roster to name its players.");
  const ca = await requireClubManager(ctx, acc.clubId, acc.teamRole === "admin" && !acc.isClubAdmin ? a.teamId : undefined);
  const r = await loadRosterForEdit(ctx, a.teamId);
  const players = r.players;
  const touched = new Set<number>();
  const log: string[] = [];
  const results: Record<string, unknown>[] = [];
  const slotOf = (n: number) => {
    const p = players.find(x => x.slotId === n);
    if (!p) throw new WriteRefused(`No slot #${n} on this roster.`);
    return p;
  };
  // Clear first (the app's Clear button: unassign from the team, then the slot goes back to "#NN Player").
  for (const n of clear) {
    const p = slotOf(n);
    const id = str(p.playerId).trim();
    if (id) {
      const d = await getPlayer(ctx, acc.clubId, id);
      const u = d ? await unassignOne(ctx, acc.clubId, d, ti) : { ok: true };
      if (!u.ok) { results.push({ slot: n, cleared: false, reason: u.reason }); continue; }
    }
    p.playerId = ""; p.name = defaultSlotName(n); touched.add(n);
    results.push({ slot: n, cleared: true });
    log.push(`slot ${n}: cleared${id ? ` (was ${id})` : ""}`);
  }
  for (const l of links) {
    const d = await getPlayer(ctx, acc.clubId, l.playerId);
    if (!d) { results.push({ playerId: l.playerId, linked: false, reason: "Player not found in this club." }); continue; }
    const asg = await assignOne(ctx, acc.clubId, d, ti);
    if (!asg.ok) { results.push({ playerId: l.playerId, displayName: displayNameOf(d), linked: false, reason: asg.reason }); continue; }
    const already = players.find(x => str(x.playerId) === d.id);
    let target = l.slot !== undefined ? slotOf(l.slot)
      : already ?? players.find(x => !str(x.playerId) && x.name === defaultSlotName(x.slotId)) ?? players.find(x => !str(x.playerId));
    if (!target) { results.push({ playerId: d.id, displayName: displayNameOf(d), linked: false, assigned: true, reason: "No free slot: every slot is linked to a club player. Pass slot to choose one, or clear one first." }); continue; }
    for (const o of players) if (o !== target && str(o.playerId) === d.id) { o.playerId = ""; o.name = defaultSlotName(o.slotId); touched.add(o.slotId); log.push(`slot ${o.slotId}: moved out`); }
    const replaced = str(target.playerId) && str(target.playerId) !== d.id ? str(target.playerId) : null;
    target.playerId = d.id; target.name = displayNameOf(d); touched.add(target.slotId);
    results.push({ playerId: d.id, displayName: target.name, linked: true, slot: target.slotId, ...(asg.already ? {} : { assignedToTeam: true }), ...(replaced ? { replacedPlayerId: replaced, note: "the player who was in this slot is still assigned to the team" } : {}), ...(asg.warning ? { warning: asg.warning } : {}) });
    log.push(`slot ${target.slotId}: linked ${d.id}${asg.already ? "" : " (assigned to team)"}`);
  }
  // Linking never changes status or pitch cells, so rotation queues stay valid (as LinkClubPlayer).
  const now = touched.size ? await commitRoster(ctx, acc, a.teamId, r, new Set()) : null;
  return withActivity({ teamId: a.teamId, clubId: acc.clubId, access: acc.access, results, saved: !!now, players: players.map(shapeRosterPlayer), ...(now ? { lastModifiedUtc: now.iso } : {}) },
    { teamId: a.teamId, clubId: acc.clubId, access: `${acc.access}; ${ca.access}`, summary: log.length ? log : ["roster not changed"] });
}

// ---- Team settings (age group, season, name) — ClubAdminService.UpdateTeamAsync ---------------------
export async function updateTeamSettings(ctx: WriteContext, a: { teamId: string; teamName?: string; ageGroup?: string; season?: number }) {
  gateWrite(ctx);
  const acc = await resolveAccess(ctx, a.teamId);
  if (!acc.canReadTeamData) throw new AccessDenied(`Not a member of team ${a.teamId} (and not an Owner or Club Admin of its club)`);
  if (!acc.clubId) throw new WriteRefused("Age group and season are club team settings; this team is not in a club.");
  if (!(acc.teamRole === "admin" || acc.clubFull)) throw new AccessDenied(acc.isClubAdmin ? `${acc.teamName || a.teamId} has its own team admin, so only they can change its name, age group or season.` : `Only the team admin can change this for team ${a.teamId}`);
  const m = acc.meta ?? {};
  const data: Record<string, unknown> = {};
  const log: string[] = [];
  if (a.teamName !== undefined) {
    const n = R.cleanDisplay(a.teamName);
    if (!n) throw new WriteRefused("Enter a team name (up to 80 characters).");
    if (n !== str(m.teamName)) { data.teamName = n; log.push(`teamName: "${str(m.teamName)}" -> "${n}"`); }
  }
  if (a.ageGroup !== undefined) {
    const g = R.canonicalAgeGroup(a.ageGroup);
    if (!g) throw new WriteRefused(`Choose a valid age group: ${R.STANDARD_LABELS.join(", ")}.`);
    if (g !== str(m.ageGroup) || (g !== R.OPEN && m.maxAgeOn1Jan !== R.maxAgeOn1Jan(g))) {
      data.ageGroup = g; log.push(`ageGroup: "${str(m.ageGroup)}" -> "${g}"`);
      const max = R.maxAgeOn1Jan(g);
      if (max !== null) data.maxAgeOn1Jan = max;
    }
  }
  if (a.season !== undefined) {
    if (!Number.isInteger(a.season) || a.season < 2000 || a.season > 2100) throw new WriteRefused("Enter a valid season year (2000-2100).");
    if (a.season !== m.season) { data.season = a.season; log.push(`season: ${m.season ?? "none"} -> ${a.season}`); }
  }
  if (!Object.keys(data).length) return withActivity({ teamId: a.teamId, updated: false, note: "Nothing changed." }, { teamId: a.teamId, clubId: acc.clubId, access: acc.access, summary: ["no changes"] });
  const cur = await ctx.fs.getDoc(`teams/${a.teamId}/metadata/info`);
  await conflictWrap(ctx.fs.patchDoc(`teams/${a.teamId}/metadata/info`, data, cur?.updateTime ? { updateTime: cur.updateTime } : { exists: true }));
  return withActivity({ teamId: a.teamId, updated: true, fields: data, access: acc.access,
    note: "Existing player assignments are not re-checked. Players already on the team stay on it." },
    { teamId: a.teamId, clubId: acc.clubId, access: acc.access, summary: log });
}

// ---- Registration -----------------------------------------------------------------------------------
const clubId = z.string().min(1).max(128).regex(/^[^/]+$/, "clubId must not contain '/'");
const teamId = z.string().min(1).max(128).regex(/^[^/]+$/, "teamId must not contain '/'");
const token = z.string().min(1).max(80);

export function registerClubPlayerTools(server: McpServer, ctx: WriteContext) {
  const wrap = makeWrap(ctx);
  const ro = { readOnlyHint: true, destructiveHint: false, idempotentHint: true, openWorldHint: false };
  const w = { readOnlyHint: false, destructiveHint: false, idempotentHint: false, openWorldHint: false };
  const note = " Needs a read-and-write connection.";
  const who = "Club Owner, Club Admins and coaches (team admins of the club's teams) only.";
  server.registerTool("list_club_players", {
    title: "Club player list",
    description: `The club's player list: name, preferred name, full date of birth, age group (1 January cutoff), status and current teams. ${who} Coaches of more than one team in the club pass teamId. search matches the start of any name word ("sa le" finds "Sam Lee"). onTeamId lists only one team's players. Archived players are hidden unless includeArchived.`,
    inputSchema: { clubId, teamId: teamId.optional(), search: z.string().max(80).optional(), onTeamId: teamId.optional(), includeArchived: z.boolean().optional(), season: z.number().int().min(2000).max(2100).optional() }, annotations: ro,
  }, wrap("list_club_players", a => listClubPlayers(ctx, a)));
  server.registerTool("preview_club_player_import", {
    title: "Preview club player import",
    description: `Step 1 of adding players to the club list from a spreadsheet, notes or a photo. Send up to ${MAX_IMPORT_ROWS} rows per call: name, full dateOfBirth (YYYY-MM-DD, required), optional preferredName (never a jersey number) and optional teamId (or one teamId for all rows). Nothing is saved. Returns, per row: the age group (1 January cutoff), missing or invalid dates of birth, likely duplicates already in the club (the app's name check plus close spellings), whether the row can be assigned to the team (play up yes, play down no; only the team's admin or a club admin with full control), and a previewToken for apply_club_player_import (valid 30 minutes). Show the preview to the user before applying. ${who}` + note,
    inputSchema: { clubId, teamId: teamId.optional().describe("Default team for rows without teamId; coaches of several teams also use it to say which team they coach"), season: z.number().int().min(2000).max(2100).optional().describe("Season for age groups of rows without a team (default this year)"),
      rows: z.array(z.object({ name: z.string().max(200), dateOfBirth: z.string().max(40).optional(), preferredName: z.string().max(100).optional(), teamId: teamId.optional() })).min(1).max(MAX_IMPORT_ROWS) }, annotations: ro,
  }, wrap("preview_club_player_import", a => previewClubPlayerImport(ctx, a)));
  server.registerTool("apply_club_player_import", {
    title: "Apply club player import",
    description: "Step 2: save exactly what preview_club_player_import showed (only that preview; each token works once). Rows marked create are added; use_existing rows reuse the matching player; needs_decision rows are skipped unless decisions say create, use_existing (with a playerId from possibleDuplicates) or skip; rows with errors are never saved. Then assigns rows with a team where allowed. Retrying the same token returns the first result without writing again. Never deletes, archives or merges." + note,
    inputSchema: { previewToken: token, decisions: z.array(z.object({ row: z.number().int().min(1).max(MAX_IMPORT_ROWS), action: z.enum(["create", "use_existing", "skip"]), playerId: pid.optional() })).max(MAX_IMPORT_ROWS).optional() }, annotations: w,
  }, wrap("apply_club_player_import", a => applyClubPlayerImport(ctx, a), true));
  server.registerTool("assign_club_players", {
    title: "Assign club players to a team",
    description: `Put club players on a team's club list for its season (one write per player). Follows the app: the team needs an age group and season; players may play up, never down; only the team's admin (its coach) or a club Owner / Club Admin while the team has no other team admin. Warns when a player is already on 3 or more teams. Does not change the roster; use set_team_roster_from_club_players to put them in slots.` + note,
    inputSchema: { clubId, teamId, playerIds: z.array(pid).min(1).max(MAX_IMPORT_ROWS) }, annotations: w,
  }, wrap("assign_club_players", a => assignClubPlayers(ctx, a), true));
  server.registerTool("unassign_club_players", {
    title: "Remove club players from a team",
    description: "Take club players off a team (their history and stats stay). Same permissions as assign_club_players. Linked roster slots are not changed; use set_team_roster_from_club_players with clear for that. Never deletes or archives players." + note,
    inputSchema: { clubId, teamId, playerIds: z.array(pid).min(1).max(MAX_IMPORT_ROWS) }, annotations: w,
  }, wrap("unassign_club_players", a => unassignClubPlayers(ctx, a), true));
  server.registerTool("update_club_player", {
    title: "Edit a club player",
    description: `Change a club player's name or preferred name (club Owner, Club Admins and coaches; pass preferredName "" to clear it) or full date of birth (club Owner and Club Admins only). Only fields you pass change. No archive, merge or delete through the AI. Coaches of several club teams pass teamId.` + note,
    inputSchema: { clubId, playerId: pid, name: z.string().max(200).optional(), preferredName: z.string().max(100).optional(), dateOfBirth: z.string().max(20).optional(), teamId: teamId.optional() }, annotations: w,
  }, wrap("update_club_player", a => updateClubPlayer(ctx, a), true));
  server.registerTool("set_team_roster_from_club_players", {
    title: "Fill roster slots from club players",
    description: "Link club players to a club team's roster slots, as the app's Change player screen does: assigns the player to the team if needed (age rules apply), then puts them in the slot you give (or their current slot, or the first free '#NN Player' slot) under their club name. A player already in another slot moves. clear: slot numbers to unlink (the player is taken off the team and the slot goes back to '#NN Player'). Team admins, or a club Owner / Club Admin while the team has no other team admin; never while a game runs. Linked slots can't be renamed with update_roster; edit the club player instead." + note,
    inputSchema: { teamId, links: z.array(z.object({ playerId: pid, slot: z.number().int().min(1).max(99).optional() })).max(16).optional(), clear: z.array(z.number().int().min(1).max(99)).max(16).optional() }, annotations: w,
  }, wrap("set_team_roster_from_club_players", a => setTeamRosterFromClubPlayers(ctx, a), true));
  server.registerTool("update_team_settings", {
    title: "Team age group, season or name (club teams)",
    description: `Set a club team's age group (${R.STANDARD_LABELS.join(", ")}), season year, or team name, as Club admin > team settings does. Needed before players can be assigned. The team's admin, or a club Owner / Club Admin while the team has no other team admin.` + note,
    inputSchema: { teamId, teamName: z.string().max(80).optional(), ageGroup: z.string().max(10).optional(), season: z.number().int().optional() }, annotations: { ...w, idempotentHint: true },
  }, wrap("update_team_settings", a => updateTeamSettings(ctx, a), true));
}
