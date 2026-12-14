/**
 * One permission check for every TurfTimer AI tool, mirroring the app's roles and firestore.rules
 * (to-do item 8 "Club admin design", final rules 25 Nov 2026):
 *
 *   Team member         read team data + chat; post chat.
 *   Team admin          + edit Details (kit, duties, next match), roster / lineup (never while a game runs).
 *   Coach               = team admin of their own club team (club-player powers come in phase 2).
 *   Club admin / Owner  of the team's club:
 *     - "full control" (no team admin other than the caller, teamAdminCount 0, or 1 and it's the caller):
 *        read team data (not chat), edit Details, edit roster names / lineup (never game state, never while
 *        the clock runs).
 *     - another team admin exists ("details only"): read team data (not chat) and edit Details only.
 *     - chat only if also a team member; a club admin who is also team admin has full team-admin rights.
 *   Nickname-team creator who is no longer a member: no access through the AI (as for Details in the rules).
 *
 * The rules still decide every read and write (the server uses the user's own ID token); this module
 * makes the AI refuse what the APP would refuse (the rules are looser in places, e.g. any member may write
 * the roster) and allow what the app allows (e.g. club admins who are not team members).
 */
import { FirestoreError, FsDoc } from "./firestore.js";
import type { ToolContext } from "./tools.js";

export type TeamRole = "admin" | "member";
export type ClubRole = "owner" | "admin" | "member";

export interface TeamAccess {
  teamId: string;
  exists: boolean;
  teamName: string;
  member: FsDoc | null;
  teamRole: TeamRole | null;
  clubId: string;
  clubName: string;
  /** Club role of the caller in the team's club ("owner" = metadata.createdBy or members role owner). */
  clubRole: ClubRole | null;
  isClubOwner: boolean;
  /** Owner or Club Admin of the team's club. */
  isClubAdmin: boolean;
  /** -1 = unknown (treated as "another team admin exists", same as the rules). */
  teamAdminCount: number;
  noOtherTeamAdmin: boolean;
  /** Club admin with full control of this team (rules clubFullControl). */
  clubFull: boolean;
  isNicknameCreator: boolean;
  canReadTeamData: boolean;
  canUseChat: boolean;
  canEditDetails: boolean;
  canEditRoster: boolean;
  /** Which seat a roster edit uses: "team" (team admin) or "club" (club full control; restricted keys). */
  rosterMode: "team" | "club" | null;
  /** Plain label for the caller's access, for tool output and the activity log. */
  access: string;
  /** teams/{t}/metadata/info as read (null if missing or unreadable). */
  meta: Record<string, unknown> | null;
  /**
   * Paywall (phase 1): online access paused. Only possible while config/paywall.enforce is on, because
   * the server writes metadata.accessUntil only then. A paused team gets no AI access, like the rules.
   */
  paused: boolean;
  /** metadata.accessUntil (ISO) when present. */
  accessUntil: string | null;
}

/** Same test as the rules' teamOnline(): no accessUntil = not enforced = open. */
export function isPaused(meta: Record<string, unknown> | null | undefined, now: Date = new Date()): boolean {
  const v = meta?.accessUntil;
  if (v == null || v === "") return false;
  const ms = Date.parse(String(v));
  return Number.isNaN(ms) ? false : ms <= now.getTime();
}

export const pausedMessage = (teamName: string, t: string) =>
  "Online features for team " + (teamName || t) + " are paused because its online access has ended. " +
  "The team still works on each phone in local mode, and everything comes back once a team admin renews online access.";

export class AccessDenied extends Error {}

const role = (d: FsDoc | null) => String(d?.data.role ?? "").trim().toLowerCase();

export async function getOrNull(ctx: ToolContext, path: string): Promise<FsDoc | null> {
  try { return await ctx.fs.getDoc(path); }
  catch (e) { if (e instanceof FirestoreError && (e.status === 403 || e.status === 404)) return null; throw e; }
}

export interface ClubRoleInfo { clubId: string; clubName: string; exists: boolean; role: ClubRole | null; isOwner: boolean; isAdmin: boolean; }

/** Same as the app's GetMyClubRoleAsync: owner when metadata.createdBy is me, else my club member role. */
export async function clubRoleOf(ctx: ToolContext, clubId: string, cache?: Map<string, ClubRoleInfo>): Promise<ClubRoleInfo> {
  const hit = cache?.get(clubId);
  if (hit) return hit;
  const meta = await getOrNull(ctx, `clubs/${clubId}/metadata/info`);
  let r: ClubRoleInfo = { clubId, clubName: String(meta?.data.clubName ?? ""), exists: !!meta, role: null, isOwner: false, isAdmin: false };
  if (meta) {
    if (meta.data.createdBy === ctx.uid) r = { ...r, role: "owner", isOwner: true, isAdmin: true };
    else {
      const m = await getOrNull(ctx, `clubs/${clubId}/members/${ctx.uid}`);
      const cr = role(m);
      if (cr === "owner" || cr === "admin" || cr === "member") r = { ...r, role: cr, isAdmin: cr === "owner" || cr === "admin" };
    }
  }
  cache?.set(clubId, r);
  return r;
}

export function describeAccess(a: Omit<TeamAccess, "access">): string {
  if (a.paused) return "online access paused";
  if (a.teamRole === "admin") return a.isClubAdmin ? `team admin (also club ${a.isClubOwner ? "owner" : "admin"})` : "team admin";
  if (a.isClubAdmin) {
    const who = a.isClubOwner ? "club owner" : "club admin";
    return a.clubFull ? `${who}, full control (no other team admin)` : `${who}, Details only (team has a team admin)`;
  }
  if (a.teamRole === "member") return "team member";
  if (a.isNicknameCreator) return "team creator (not a member)";
  return "none";
}

export async function resolveAccess(ctx: ToolContext, teamId: string, clubCache?: Map<string, ClubRoleInfo>): Promise<TeamAccess> {
  const [member, meta] = await Promise.all([
    getOrNull(ctx, `teams/${teamId}/members/${ctx.uid}`),
    getOrNull(ctx, `teams/${teamId}/metadata/info`),
  ]);
  const tr = role(member);
  const teamRole: TeamRole | null = member ? (tr === "admin" ? "admin" : "member") : null;
  const clubId = String(meta?.data.clubId ?? "").trim();
  const club = clubId ? await clubRoleOf(ctx, clubId, clubCache) : null;
  const isClubAdmin = !!club?.isAdmin;
  const n = typeof meta?.data.teamAdminCount === "number" ? (meta!.data.teamAdminCount as number) : -1;
  const noOtherTeamAdmin = n === 0 || (n === 1 && teamRole === "admin");
  const clubFull = isClubAdmin && noOtherTeamAdmin;
  const isNicknameCreator = !!meta && !clubId && meta.data.createdBy === ctx.uid;
  const paused = isPaused(meta?.data);
  const base = {
    teamId, exists: !!meta || !!member, teamName: String(meta?.data.teamName ?? ""), meta: meta?.data ?? null,
    member, teamRole, clubId, clubName: String(meta?.data.clubName ?? club?.clubName ?? ""),
    clubRole: club?.role ?? null, isClubOwner: !!club?.isOwner, isClubAdmin,
    teamAdminCount: n, noOtherTeamAdmin, clubFull, isNicknameCreator,
    // Not the nickname creator on their own: the rules don't let a non-member creator read Details.
    canReadTeamData: !paused && (!!member || isClubAdmin),
    canUseChat: !paused && !!member,
    canEditDetails: !paused && (teamRole === "admin" || isClubAdmin),
    canEditRoster: !paused && (teamRole === "admin" || clubFull),
    rosterMode: (paused ? null : teamRole === "admin" ? "team" : clubFull ? "club" : null) as TeamAccess["rosterMode"],
    paused,
    accessUntil: meta?.data.accessUntil == null ? null : String(meta.data.accessUntil),
  };
  return { ...base, access: describeAccess(base) };
}

const notMember = (t: string) => `Not a member of team ${t} (and not an Owner or Club Admin of its club)`;

/** Paused teams: refuse with the paywall message, but only to people who'd otherwise have access. */
function throwIfPaused(a: TeamAccess, t: string): void {
  if (a.paused && (a.member || a.isClubAdmin)) throw new AccessDenied(pausedMessage(a.teamName, t));
}

export async function requireRead(ctx: ToolContext, t: string): Promise<TeamAccess> {
  const a = await resolveAccess(ctx, t);
  throwIfPaused(a, t);
  if (!a.canReadTeamData) throw new AccessDenied(notMember(t));
  return a;
}

export async function requireChat(ctx: ToolContext, t: string): Promise<TeamAccess> {
  const a = await resolveAccess(ctx, t);
  throwIfPaused(a, t);
  if (!a.canUseChat) {
    if (a.isClubAdmin) throw new AccessDenied(`Team chat is only for members of team ${t}. Club admins can read and edit the team's details, but not its chat, unless they join the team.`);
    throw new AccessDenied(`Not a member of team ${t}`);
  }
  return a;
}

export async function requireDetailsEdit(ctx: ToolContext, t: string): Promise<TeamAccess> {
  const a = await resolveAccess(ctx, t);
  throwIfPaused(a, t);
  if (!a.canEditDetails) {
    if (!a.canReadTeamData) throw new AccessDenied(notMember(t));
    throw new AccessDenied(`Only team admins (or the club's Owner and Club Admins) can change this for team ${t}`);
  }
  return a;
}

export async function requireRosterEdit(ctx: ToolContext, t: string): Promise<TeamAccess> {
  const a = await resolveAccess(ctx, t);
  throwIfPaused(a, t);
  if (!a.canEditRoster) {
    if (!a.canReadTeamData) throw new AccessDenied(notMember(t));
    if (a.isClubAdmin) throw new AccessDenied(`Team ${t} has a team admin, so only they can change its roster or lineup. As a club admin you can still edit its Details (kit, duties, next match).`);
    throw new AccessDenied(`Only team admins can change this for team ${t}`);
  }
  return a;
}
