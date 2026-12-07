/**
 * AI phase 2: one change to several teams, always preview then apply.
 *
 *   preview_multi_team_update / apply_multi_team_update
 *     The same next-match, Kit or Duties change on several (or all) teams the caller may edit. Each team is
 *     checked on its own with permissions.ts (team admin, or the club's Owner / Club Admins), and the
 *     apply only writes a team whose doc has not changed since the preview (updateTime precondition).
 *
 *   preview_club_announcement / apply_club_announcement
 *     A club Owner or Club Admin posts ONE message to all or chosen team chats in their club, labelled as a
 *     club announcement (kind "club_announcement" + clubId/clubName on the message; the app shows the
 *     label). Post-only: club admins still can't read those chats. Needs the firestore.rules create path
 *     for club announcements (see firestore.rules, teams/{t}/messages). The activity log never stores the text.
 */
import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { FsDoc, FirestoreError, ts } from "./firestore.js";
import { ToolRefused, listTeams, listClubTeams, makeWrap } from "./tools.js";
import { AccessDenied, TeamAccess, clubRoleOf, getOrNull, resolveAccess } from "./permissions.js";
import { WriteContext, WriteRefused, gateWrite, clean, detailsChanges, fixtureChanges, commitDetails, DetailsDoc, KIT_FIELDS, DUTIES_FIELDS, SCOPE_WRITE_HINT } from "./writes.js";
import { withActivity } from "./activity.js";
import { savePlan, takePlan, saveDone } from "./plans.js";

export const MAX_TEAMS = 60;
type Target = "kit" | "duties" | "next_fixture";
const docOf = (t: Target): DetailsDoc => (t === "next_fixture" ? "location" : t);

async function pickTeams(ctx: WriteContext, a: { teamIds?: string[]; clubId?: string; allMyTeams?: boolean }): Promise<string[]> {
  const n = (a.teamIds?.length ? 1 : 0) + (a.clubId ? 1 : 0) + (a.allMyTeams ? 1 : 0);
  if (n !== 1) throw new WriteRefused("Choose the teams one way: teamIds (a list), clubId (every team in a club you Own or Admin), or allMyTeams: true (every team you can edit).");
  let ids: string[];
  if (a.teamIds?.length) ids = a.teamIds;
  else if (a.clubId) ids = (await listClubTeams(ctx, a.clubId)).teams.map((t: any) => String(t.teamId));
  else {
    const set = new Set<string>();
    const mine = (await listTeams(ctx)).teams as any[];
    for (const t of mine) set.add(String(t.teamId));
    const clubs = new Set(mine.filter(t => t.clubId && (t.clubRole === "owner" || t.clubRole === "admin")).map(t => String(t.clubId)));
    // Clubs the caller runs but whose teams they haven't joined (club members doc lists them).
    const rows = await ctx.fs.runQuery("", { from: [{ collectionId: "members", allDescendants: true }], where: { fieldFilter: { field: { fieldPath: "uid" }, op: "EQUAL", value: { stringValue: ctx.uid } } }, limit: 200 });
    for (const r of rows) { const p = r.path.split("/"); if (p[0] === "clubs" && p.length === 4 && ["owner", "admin"].includes(String(r.data.role))) clubs.add(p[1]); }
    for (const c of clubs) {
      try { for (const t of (await listClubTeams(ctx, c)).teams as any[]) set.add(String(t.teamId)); }
      catch (e) { if (!(e instanceof AccessDenied)) throw e; }
    }
    ids = [...set];
  }
  ids = [...new Set(ids.map(s => s.trim()).filter(Boolean))];
  if (!ids.length) throw new WriteRefused("No teams found.");
  if (ids.length > MAX_TEAMS) throw new WriteRefused(`At most ${MAX_TEAMS} teams per change.`);
  if (ids.some(id => id.includes("/"))) throw new WriteRefused("teamId must not contain '/'.");
  return ids;
}

export async function previewMultiTeamUpdate(ctx: WriteContext, a: { target: Target; fields: Record<string, unknown>; teamIds?: string[]; clubId?: string; allMyTeams?: boolean }) {
  if (!ctx.canWrite) throw new WriteRefused(SCOPE_WRITE_HINT);
  const changes = a.target === "next_fixture" ? fixtureChanges(a.fields ?? {}) : detailsChanges(a.target === "kit" ? KIT_FIELDS : DUTIES_FIELDS, a.fields ?? {});
  const ids = await pickTeams(ctx, a);
  const doc = docOf(a.target);
  const cache = new Map();
  const teams: Record<string, unknown>[] = [];
  const planTeams: { teamId: string; updateTime: string | null }[] = [];
  for (const t of ids) {
    const acc = await resolveAccess(ctx, t, cache);
    const base = { teamId: t, teamName: acc.teamName || null, access: acc.access };
    if (!acc.exists) { teams.push({ ...base, willChange: false, reason: "Team not found." }); continue; }
    if (!acc.canEditDetails) { teams.push({ ...base, willChange: false, reason: acc.canReadTeamData ? "Only team admins (or the club's Owner and Club Admins) can change this team." : "You are not on this team (and not an Owner or Club Admin of its club)." }); continue; }
    const cur = await ctx.fs.getDoc(`teams/${t}/details/${doc}`);
    const diff = Object.fromEntries(Object.entries(changes).filter(([k, v]) => (cur?.data[k] ?? "") !== v).map(([k, v]) => [k, { before: cur?.data[k] ?? null, after: v }]));
    if (!Object.keys(diff).length) { teams.push({ ...base, willChange: false, reason: "Already has these values." }); continue; }
    teams.push({ ...base, willChange: true, changes: diff });
    planTeams.push({ teamId: t, updateTime: cur?.updateTime ?? null });
  }
  const plan = planTeams.length ? await savePlan(ctx.store, ctx.uid, "multi_team_update", { target: a.target, changes, teams: planTeams }) : null;
  return {
    target: a.target, fields: changes, ...(plan ?? { previewToken: null }),
    summary: { teams: teams.length, willChange: planTeams.length, notChanged: teams.length - planTeams.length },
    teams,
    next: plan ? "Nothing is saved yet. Show this to the user, then call apply_multi_team_update with previewToken (valid 30 minutes). Only the teams marked willChange are written; a team changed by someone else since the preview is skipped." : "Nothing to apply.",
  };
}

export async function applyMultiTeamUpdate(ctx: WriteContext, a: { previewToken: string }) {
  gateWrite(ctx);
  const { plan, done } = await takePlan(ctx.store, ctx.uid, "multi_team_update", a.previewToken);
  if (done) return { ...done, alreadyApplied: true, note: "This preview was already applied; these are its results. Nothing was written again." };
  const target = plan!.target as Target, doc = docOf(target), changes = plan!.changes as Record<string, string>;
  const results: Record<string, unknown>[] = [];
  const log: string[] = [];
  const cache = new Map();
  for (const pt of plan!.teams as { teamId: string; updateTime: string | null }[]) {
    const acc: TeamAccess = await resolveAccess(ctx, pt.teamId, cache);
    if (!acc.canEditDetails) { results.push({ teamId: pt.teamId, teamName: acc.teamName || null, updated: false, reason: "You can no longer edit this team." }); log.push(`${pt.teamId}: refused (no access)`); continue; }
    const cur: FsDoc | null = await ctx.fs.getDoc(`teams/${pt.teamId}/details/${doc}`);
    if ((cur?.updateTime ?? null) !== pt.updateTime) { results.push({ teamId: pt.teamId, teamName: acc.teamName || null, updated: false, reason: "Changed by someone else since the preview; not overwritten. Preview again to include it." }); log.push(`${pt.teamId}: skipped (changed since preview)`); continue; }
    try {
      const { summary } = await commitDetails(ctx, acc, pt.teamId, doc, changes, cur);
      results.push({ teamId: pt.teamId, teamName: acc.teamName || null, updated: true });
      log.push(...summary.map(s => `${pt.teamId} ${s}`));
    } catch (e: any) {
      const reason = e instanceof ToolRefused ? e.message : e instanceof FirestoreError ? (e.status === 403 ? "Permission denied by TurfTimer rules." : `Firestore error ${e.status}.`) : (() => { throw e; })();
      results.push({ teamId: pt.teamId, teamName: acc.teamName || null, updated: false, reason });
      log.push(`${pt.teamId}: failed`);
    }
  }
  const result = { target, fields: changes, summary: { updated: results.filter(r => r.updated).length, notUpdated: results.filter(r => !r.updated).length }, results };
  await saveDone(ctx.store, ctx.uid, "multi_team_update", a.previewToken, result);
  return withActivity(result, { summary: log, ids: { teams: (plan!.teams as any[]).map(t => t.teamId).join(",").slice(0, 1500) } });
}

// ---- Club announcements -----------------------------------------------------------------------------
export const ANNOUNCEMENT_KIND = "club_announcement";

async function requireClubAdmin(ctx: WriteContext, clubId: string) {
  const club = await clubRoleOf(ctx, clubId);
  if (!club.exists) throw new AccessDenied(`Club ${clubId} was not found.`);
  if (!club.isAdmin) throw new AccessDenied(`Only the Owner or a Club Admin of ${club.clubName || clubId} can post a club announcement.`);
  return club;
}

async function senderNameFor(ctx: WriteContext, clubId: string, isOwner: boolean) {
  const cm = await getOrNull(ctx, `clubs/${clubId}/members/${ctx.uid}`);
  const n = String(cm?.data.displayName ?? "").trim();
  return (n || (isOwner ? "Club owner" : "Club admin")).slice(0, 40);
}

export async function previewClubAnnouncement(ctx: WriteContext, a: { clubId: string; text: string; teamIds?: string[] }) {
  if (!ctx.canWrite) throw new WriteRefused(SCOPE_WRITE_HINT);
  const club = await requireClubAdmin(ctx, a.clubId);
  const body = clean(a.text ?? "").trim();
  if (!body) throw new WriteRefused("The announcement is empty.");
  if (body.length > 500) throw new WriteRefused("The announcement is longer than 500 characters (the chat limit).");
  const all = (await listClubTeams(ctx, a.clubId)).teams as any[];
  let chosen = all;
  if (a.teamIds?.length) {
    const want = new Set(a.teamIds);
    const missing = [...want].filter(id => !all.some(t => t.teamId === id));
    if (missing.length) throw new WriteRefused(`Not teams in this club: ${missing.join(", ")}.`);
    chosen = all.filter(t => want.has(t.teamId));
  }
  if (!chosen.length) throw new WriteRefused("This club has no teams to post to.");
  if (chosen.length > MAX_TEAMS) throw new WriteRefused(`At most ${MAX_TEAMS} teams per announcement.`);
  const senderName = await senderNameFor(ctx, a.clubId, club.isOwner);
  const teams = chosen.map(t => ({ teamId: String(t.teamId), teamName: String(t.teamName ?? "") }));
  const plan = await savePlan(ctx.store, ctx.uid, "club_announcement", { clubId: a.clubId, clubName: club.clubName, text: body, teams });
  return {
    clubId: a.clubId, clubName: club.clubName, ...plan,
    label: `Club announcement · ${club.clubName}`, senderName, text: body, characters: body.length,
    teams, summary: { teams: teams.length },
    note: "Each team's chat gets this one message, shown with a 'Club announcement' label and your name. Members get the usual chat notification. You still can't read those chats (unless you're a member), and you can't edit or delete the message afterwards; a team admin can hide it on their team.",
    next: "Nothing is posted yet. Show this to the user, then call apply_club_announcement with previewToken (valid 30 minutes).",
  };
}

export async function applyClubAnnouncement(ctx: WriteContext, a: { previewToken: string }) {
  gateWrite(ctx, true);
  const { plan, done } = await takePlan(ctx.store, ctx.uid, "club_announcement", a.previewToken);
  if (done) return { ...done, alreadyApplied: true, note: "This announcement was already posted; these are its results. Nothing was posted again." };
  const clubId = String(plan!.clubId);
  const club = await requireClubAdmin(ctx, clubId);
  const senderName = await senderNameFor(ctx, clubId, club.isOwner);
  const results: Record<string, unknown>[] = [];
  const log: string[] = [];
  for (const t of plan!.teams as { teamId: string; teamName: string }[]) {
    const meta = await getOrNull(ctx, `teams/${t.teamId}/metadata/info`);
    if (!meta || String(meta.data.clubId ?? "") !== clubId) { results.push({ ...t, posted: false, reason: "No longer a team in this club." }); log.push(`${t.teamId}: skipped (not in club)`); continue; }
    try {
      const d = await ctx.fs.createDoc(`teams/${t.teamId}/messages`, {
        text: plan!.text, userId: ctx.uid, senderName, timestamp: ts(),
        kind: ANNOUNCEMENT_KIND, clubId, clubName: String(plan!.clubName || club.clubName).slice(0, 80),
      });
      results.push({ ...t, posted: true, messageId: d.id });
      log.push(`${t.teamId}: posted ${d.id}`);
    } catch (e) {
      if (!(e instanceof FirestoreError)) throw e;
      results.push({ ...t, posted: false, reason: e.status === 403 ? "Permission denied by TurfTimer rules (club announcements need the updated rules)." : `Firestore error ${e.status}.` });
      log.push(`${t.teamId}: failed ${e.status}`);
    }
  }
  const result = { clubId, clubName: club.clubName, summary: { posted: results.filter(r => r.posted).length, notPosted: results.filter(r => !r.posted).length }, results };
  await saveDone(ctx.store, ctx.uid, "club_announcement", a.previewToken, result);
  return withActivity(result, { clubId, access: club.isOwner ? "club owner" : "club admin", summary: [`club announcement (${String(plan!.text).length} characters) to ${results.length} teams`, ...log] });
}

// ---- Registration -----------------------------------------------------------------------------------
const teamId = z.string().min(1).max(128).regex(/^[^/]+$/, "teamId must not contain '/'");
const clubId = z.string().min(1).max(128).regex(/^[^/]+$/, "clubId must not contain '/'");
const s = (max: number) => z.string().max(max).optional();

export function registerBulkTools(server: McpServer, ctx: WriteContext) {
  const wrap = makeWrap(ctx);
  const ro = { readOnlyHint: true, destructiveHint: false, idempotentHint: true, openWorldHint: false };
  const w = { readOnlyHint: false, destructiveHint: false, idempotentHint: false, openWorldHint: false };
  const note = " Needs a read-and-write connection.";
  server.registerTool("preview_multi_team_update", {
    title: "Preview the same change on several teams",
    description: "Step 1 of one next-match, Kit or Duties change on many teams (e.g. 'all games this weekend are cancelled': target next_fixture with locationName 'CANCELLED – wet weather', or clear the date). Choose teams with exactly one of teamIds, clubId (every team in a club you Own or Admin) or allMyTeams. Each team is checked on its own (team admin, or the club's Owner / Club Admins). Nothing is saved; returns each team's before/after and a previewToken for apply_multi_team_update (valid 30 minutes). Fields: next_fixture matchDate YYYY-MM-DD, matchTime/arriveTime HH:mm, locationName, latitude, longitude, mapsLink; kit arrive, warmUp, game, departure, nonPlaying, specialEvent; duties officer, canteen, groundsSetup, groundsPackup, other. \"\" clears a field. To tell players, also use preview_club_announcement." + note,
    inputSchema: {
      target: z.enum(["kit", "duties", "next_fixture"]),
      fields: z.object({ matchDate: s(10), matchTime: s(8), arriveTime: s(8), locationName: s(120), latitude: s(20), longitude: s(20), mapsLink: s(500),
        arrive: s(1000), warmUp: s(1000), game: s(1000), departure: s(1000), nonPlaying: s(1000), specialEvent: s(1000),
        officer: s(1000), canteen: s(1000), groundsSetup: s(1000), groundsPackup: s(1000), other: s(1000) }),
      teamIds: z.array(teamId).max(MAX_TEAMS).optional(), clubId: clubId.optional(), allMyTeams: z.boolean().optional(),
    }, annotations: ro,
  }, wrap("preview_multi_team_update", a => previewMultiTeamUpdate(ctx, a)));
  server.registerTool("apply_multi_team_update", {
    title: "Apply the same change on several teams",
    description: "Step 2: write exactly what preview_multi_team_update showed, team by team (each token works once). A team whose doc changed since the preview, or that you can no longer edit, is skipped and listed. Retrying the same token returns the first result." + note,
    inputSchema: { previewToken: z.string().min(1).max(80) }, annotations: w,
  }, wrap("apply_multi_team_update", a => applyMultiTeamUpdate(ctx, a), true));
  server.registerTool("preview_club_announcement", {
    title: "Preview a club announcement",
    description: "Step 1 of a club announcement: club Owner and Club Admins post ONE message (max 500 characters) to every team chat in their club, or the teamIds chosen. It appears in each team's chat under your name with a 'Club announcement' label. Post-only: you still can't read those chats unless you're a member. Nothing is posted yet; returns the teams and a previewToken for apply_club_announcement (valid 30 minutes)." + note,
    inputSchema: { clubId, text: z.string().min(1).max(2000), teamIds: z.array(teamId).max(MAX_TEAMS).optional() }, annotations: ro,
  }, wrap("preview_club_announcement", a => previewClubAnnouncement(ctx, a)));
  server.registerTool("apply_club_announcement", {
    title: "Post a club announcement",
    description: "Step 2: post the previewed announcement to each team chat (each token works once; a retry returns the first result and posts nothing). Members get the usual chat notification." + note,
    inputSchema: { previewToken: z.string().min(1).max(80) }, annotations: w,
  }, wrap("apply_club_announcement", a => applyClubAnnouncement(ctx, a), true));
}
