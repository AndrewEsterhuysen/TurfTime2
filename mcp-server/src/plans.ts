/**
 * Preview-then-apply plans (AI phase 2). A preview tool computes exactly what would change, stores it
 * server-side (Store kind "plans" = Firestore mcp_plans, Admin SDK only; rules deny clients) and returns
 * a previewToken. The matching apply tool takes the token ONCE (atomic read-and-delete), re-checks the
 * caller's access and only commits what was previewed. Plans expire after PLAN_TTL_MINUTES (default 30;
 * a Firestore TTL policy on mcp_plans.ttl removes leftovers). The applied result is kept for the same
 * time so a retried apply returns it instead of writing twice.
 */
import { randomBytes } from "crypto";
import type { Store, Rec } from "./oauth/store.js";
import { ToolRefused } from "./tools.js";

export const PLAN_TTL_MS = Number(process.env.PLAN_TTL_MINUTES ?? 30) * 60_000;
export type PlanKind = "club_player_import" | "multi_team_update" | "club_announcement" | "developer_broadcast";

export interface PlanStore { store: Store; }

/** JSON round-trip: Firestore rejects undefined, and plans must not hold class instances. */
const plain = <T>(v: T): T => JSON.parse(JSON.stringify(v));

export async function savePlan(store: Store | undefined, uid: string, kind: PlanKind, body: Record<string, unknown>) {
  if (!store) throw new ToolRefused("Previews are not available on this server.");
  const id = randomBytes(18).toString("base64url");
  const expiresAt = Date.now() + PLAN_TTL_MS;
  await store.set("plans", id, plain({ ...body, uid, kind, expiresAt }));
  return { previewToken: id, expiresAt: new Date(expiresAt).toISOString() };
}

/**
 * Take a plan for apply. Returns { plan } the first time, { done } (the stored result) on a retry,
 * and refuses unknown, expired, wrong-kind or someone else's tokens (all with the same message).
 */
export async function takePlan(store: Store | undefined, uid: string, kind: PlanKind, token: string): Promise<{ plan?: Rec; done?: Rec }> {
  if (!store) throw new ToolRefused("Previews are not available on this server.");
  const id = String(token ?? "").trim();
  if (!/^[A-Za-z0-9_-]{20,40}$/.test(id)) throw new ToolRefused(expired);
  const done = await store.get("plans", `${id}_done`);
  if (done && done.uid === uid && done.kind === kind) return { done: done.result };
  const peek = await store.get("plans", id);
  if (!peek || peek.uid !== uid || peek.kind !== kind) throw new ToolRefused(expired);
  const plan = await store.take("plans", id);
  if (!plan) throw new ToolRefused(expired);
  return { plan };
}

export async function saveDone(store: Store | undefined, uid: string, kind: PlanKind, token: string, result: unknown) {
  if (!store) return;
  await store.set("plans", `${token}_done`, plain({ uid, kind, result, expiresAt: Date.now() + PLAN_TTL_MS })).catch(() => {});
}

const expired = "That preview has expired, was already used, or belongs to another connection. Run the preview again and apply the new previewToken (previews last 30 minutes).";
