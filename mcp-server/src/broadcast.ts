/**
 * Developer broadcasts through the AI connection (docs/chat-broadcasts.md).
 *
 *   preview_developer_broadcast / apply_developer_broadcast
 *     Only the TurfTimer developer (custom claim developer=true, or uid in config/developers) can send. The
 *     work is done by the sendBroadcast Cloud Function with the caller's own ID token: it re-checks the
 *     developer identity, validates, and writes one chat message per target team (Admin SDK; clients can't).
 *     Preview = the function's dry run (nothing written). Apply = the real send, with the same broadcast id,
 *     so a retry never doubles a card. The text is never stored in the activity log.
 */
import { z } from "zod";
import { randomBytes } from "crypto";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { ToolRefused, makeWrap } from "./tools.js";
import { WriteContext, WriteRefused, gateWrite } from "./writes.js";
import { CallableError } from "./firestore.js";
import { withActivity } from "./activity.js";
import { savePlan, takePlan, saveDone } from "./plans.js";

export interface BroadcastArgs {
  title: string; body?: string; link?: string; linkLabel?: string; expiresAt?: string; notify?: boolean; includePaused?: boolean;
  target: { mode: "all" } | { mode: "clubs"; clubIds: string[] } | { mode: "teams"; teamIds: string[] };
}

const NOT_DEVELOPER = "Only the TurfTimer developer can send broadcasts. This connection's account is not on the developer list.";

async function callSend(ctx: WriteContext, payload: Record<string, unknown>) {
  try {
    return await ctx.fs.callFunction("sendBroadcast", payload);
  } catch (e) {
    if (!(e instanceof CallableError)) throw e;
    if (e.code === "PERMISSION_DENIED" || e.code === "UNAUTHENTICATED") throw new ToolRefused(NOT_DEVELOPER);
    if (e.code === "INVALID_ARGUMENT") throw new WriteRefused(e.message);
    throw new ToolRefused("The broadcast service could not be reached (" + e.code + "). Nothing was sent.");
  }
}

export async function previewDeveloperBroadcast(ctx: WriteContext, a: BroadcastArgs) {
  gateWrite(ctx);
  const id = "b" + Date.now().toString(36) + randomBytes(3).toString("hex");
  const payload = { ...a, id, dryRun: true };
  const r = await callSend(ctx, payload);
  const plan = await savePlan(ctx.store, ctx.uid, "developer_broadcast", { payload: { ...a, id } });
  return {
    broadcastId: id, ...plan, teamsTargeted: r.teamsTargeted, skippedPaused: r.skippedPaused, sampleTeams: r.sampleTeams,
    card: { title: r.title, body: r.body, link: r.link || null, expiresAt: r.expiresAt, notify: r.notify },
    oldVersionsSee: r.fallbackText,
    note: "Each target team's chat gets one pinned card from TurfTimer (members of paused teams are skipped). The card stays until the user closes it, taps its link, or it expires. You can't edit or recall it afterwards; a team admin can hide it on their team.",
    next: "Nothing is sent yet. Show this to the user, then call apply_developer_broadcast with previewToken (valid 30 minutes).",
  };
}

export async function applyDeveloperBroadcast(ctx: WriteContext, a: { previewToken: string }) {
  gateWrite(ctx);
  const { plan, done } = await takePlan(ctx.store, ctx.uid, "developer_broadcast", a.previewToken);
  if (done) return { ...done, alreadyApplied: true, note: "This broadcast was already sent; these are its results. Nothing was sent again." };
  const payload = { ...(plan!.payload as Record<string, unknown>), dryRun: false };
  const r = await callSend(ctx, payload);
  const result = {
    broadcastId: r.broadcastId, teamsTargeted: r.teamsTargeted, written: r.written, alreadyThere: r.alreadyThere, failed: r.failed,
    ...(r.failedTeams?.length ? { failedTeams: r.failedTeams } : {}),
  };
  await saveDone(ctx.store, ctx.uid, "developer_broadcast", a.previewToken, result);
  return withActivity(result, { access: "developer", summary: ["developer broadcast " + r.broadcastId + " to " + r.written + " of " + r.teamsTargeted + " teams"] });
}

const id = z.string().min(1).max(128).regex(/^[^/]+$/, "ids must not contain '/'");
const target = z.discriminatedUnion("mode", [
  z.object({ mode: z.literal("all") }),
  z.object({ mode: z.literal("clubs"), clubIds: z.array(id).min(1).max(100) }),
  z.object({ mode: z.literal("teams"), teamIds: z.array(id).min(1).max(1000) }),
]);

export function registerBroadcastTools(server: McpServer, ctx: WriteContext) {
  const wrap = makeWrap(ctx);
  const ro = { readOnlyHint: true, destructiveHint: false, idempotentHint: true, openWorldHint: false };
  const w = { readOnlyHint: false, destructiveHint: false, idempotentHint: false, openWorldHint: false };
  const note = " Developer only. Needs a read-and-write connection.";
  server.registerTool("preview_developer_broadcast", {
    title: "Preview a TurfTimer broadcast",
    description: "Step 1 of a TurfTimer broadcast: a pinned card at the top of Chat for every team (target all), chosen clubs or chosen teams, from TurfTimer itself (e.g. an app announcement). title (max 80), optional body (max 400), optional https link (+ linkLabel), optional expiresAt (default 30 days, max 180). notify=false skips the push notification. Nothing is sent: returns how many teams get it, what older app versions will show, and a previewToken for apply_developer_broadcast (valid 30 minutes)." + note,
    inputSchema: {
      title: z.string().min(1).max(80), body: z.string().max(400).optional(), link: z.string().max(500).optional(), linkLabel: z.string().max(30).optional(),
      expiresAt: z.string().max(40).optional().describe("e.g. 2027-02-01 or 2027-02-01T00:00:00+11:00"), notify: z.boolean().optional(), includePaused: z.boolean().optional(),
      target,
    }, annotations: ro,
  }, wrap("preview_developer_broadcast", a => previewDeveloperBroadcast(ctx, a as BroadcastArgs)));
  server.registerTool("apply_developer_broadcast", {
    title: "Send a TurfTimer broadcast",
    description: "Step 2: send the previewed broadcast (each token works once; a retry returns the first result and sends nothing). Members of the target teams get the card in Chat, plus a push notification unless notify was false." + note,
    inputSchema: { previewToken: z.string().min(1).max(80) }, annotations: w,
  }, wrap("apply_developer_broadcast", a => applyDeveloperBroadcast(ctx, a), true));
}

