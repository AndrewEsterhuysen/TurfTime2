/**
 * AI activity log: one durable record per WRITE tool call (allowed or refused), for "what did the AI
 * change, as whom, under which role". Written by the server with the Admin SDK to the server-only
 * collection mcp_audit (rules: no client access, same as the other mcp_* collections; the Admin SDK
 * bypasses rules, so no rules change is needed). A Firestore TTL policy on mcp_audit.ttl removes
 * records after ACTIVITY_RETENTION_DAYS (default 400).
 *
 * Never stored: tokens, chat message text, recovery codes, invite codes.
 */
import { randomUUID } from "crypto";
import type { Store } from "./oauth/store.js";

export interface ActivityInfo {
  teamId?: string;
  clubId?: string;
  /** The role/seat the AI used, e.g. "team admin", "club admin, full control (no other team admin)". */
  access?: string;
  /** Plain-language lines, e.g. 'kit.game: "Blue" -> "Red"'. */
  summary?: string[];
  /** Field-level before/after (Details docs). */
  changes?: Record<string, { before: unknown; after: unknown }>;
  /** Ids of anything created (messageId, teamId, clubId). */
  ids?: Record<string, string>;
}

export interface ActivityRecord extends ActivityInfo {
  kind: "mcp_activity";
  at: string;
  uid: string;
  tool: string;
  client: string;
  ok: boolean;
  error?: string;
}

export interface ActivitySink { record(r: ActivityRecord): Promise<void>; }

const RETENTION_DAYS = Number(process.env.ACTIVITY_RETENTION_DAYS ?? 400);

export function storeActivitySink(store: Store): ActivitySink {
  return {
    async record(r) {
      await store.set("audit", `${r.at.slice(0, 10)}_${randomUUID()}`, { ...r, expiresAt: Date.now() + RETENTION_DAYS * 86_400_000 });
    },
  };
}

/** For tests / local dev. */
export class MemoryActivitySink implements ActivitySink {
  records: ActivityRecord[] = [];
  async record(r: ActivityRecord) { this.records.push(r); }
}

// Results carry their activity info out-of-band (never shown to the assistant).
const notes = new WeakMap<object, ActivityInfo>();
export function withActivity<T extends object>(result: T, info: ActivityInfo): T { notes.set(result, info); return result; }
export function activityOf(result: unknown): ActivityInfo | undefined {
  return result && typeof result === "object" ? notes.get(result as object) : undefined;
}
