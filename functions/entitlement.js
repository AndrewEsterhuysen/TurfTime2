'use strict';
/**
 * Paywall phase 1 (Andrew, Dec 2026): per-online-team entitlement, server side only.
 *
 * teams/{teamId}/metadata/info carries these Admin-SDK-only fields (firestore.rules block clients):
 *   onlineSince  Timestamp  when the team first went online (metadata created, or backfill time)
 *   trialEndsAt  Timestamp  end of the free trial (onlineSince + trialDays; backfill: launch + 365 days)
 *   paidUntil    Timestamp  paid online access (set by the phase 2 Stripe webhook or scripts/paywall/set-paid-until.js)
 *   accessUntil  Timestamp  max(trialEndsAt, paidUntil). Present ONLY while config/paywall.enforce is true.
 *                           The rules pause a team when accessUntil < now; no accessUntil = never paused.
 *
 * config/paywall (Admin SDK only): { enforce: bool (default false), trialDays: int (default 365) }.
 * Local (device-only) teams never reach Firestore, so they are always free.
 */

const DAY_MS = 24 * 60 * 60 * 1000;
const DEFAULT_TRIAL_DAYS = 365;
const ENTITLEMENT_FIELDS = ['onlineSince', 'trialEndsAt', 'paidUntil', 'accessUntil'];

/** Firestore Timestamp | Date | number | ISO string | null -> epoch ms or null. */
function toMs(v) {
    if (v == null) return null;
    if (typeof v === 'number') return Number.isFinite(v) ? v : null;
    if (v instanceof Date) return v.getTime();
    if (typeof v.toMillis === 'function') return v.toMillis();
    if (typeof v === 'string') {
        const t = Date.parse(v);
        return Number.isNaN(t) ? null : t;
    }
    if (typeof v._seconds === 'number') return v._seconds * 1000 + Math.floor((v._nanoseconds || 0) / 1e6);
    return null;
}

/** Normalised paywall config with safe defaults (switch OFF, 12-month trial). */
function normalizeConfig(data) {
    const d = data || {};
    let trialDays = Number(d.trialDays);
    if (!Number.isInteger(trialDays) || trialDays < 0 || trialDays > 3650) trialDays = DEFAULT_TRIAL_DAYS;
    return { enforce: d.enforce === true, announced: d.announced === true, trialDays };
}

function trialEndMs(onlineSinceMs, trialDays) {
    return onlineSinceMs + trialDays * DAY_MS;
}

/** max(trialEndsAt, paidUntil) in ms, or null when neither is set. */
function entitledUntilMs(meta) {
    const a = toMs(meta && meta.trialEndsAt);
    const b = toMs(meta && meta.paidUntil);
    if (a == null && b == null) return null;
    return Math.max(a == null ? -Infinity : a, b == null ? -Infinity : b);
}

/**
 * The entitlement fields the server wants on a team's metadata, given the config and now.
 * Returns { set: {field: ms}, clear: [field] } describing only the changes needed.
 * - missing trialEndsAt: onlineSince = createdMs (or now), trialEndsAt = onlineSince + trialDays
 * - enforce on: accessUntil = max(trialEndsAt, paidUntil); enforce off: no accessUntil
 */
function planEntitlement(meta, config, nowMs, createdMs) {
    const cfg = normalizeConfig(config);
    const m = meta || {};
    const set = {};
    const clear = [];
    const flags = {};
    let trialEnd = toMs(m.trialEndsAt);
    if (trialEnd == null) {
        const since = toMs(m.onlineSince) ?? createdMs ?? nowMs;
        if (toMs(m.onlineSince) == null) set.onlineSince = since;
        trialEnd = trialEndMs(since, cfg.trialDays);
        set.trialEndsAt = trialEnd;
    }
    const until = entitledUntilMs({ trialEndsAt: trialEnd, paidUntil: m.paidUntil });
    const current = toMs(m.accessUntil);
    if (cfg.enforce) {
        if (until != null && current !== until) set.accessUntil = until;
    } else if (m.accessUntil !== undefined) {
        clear.push('accessUntil');
    }
    // paywallAnnounced: lets the app show the trial note / heads-up without any extra read (it rides on
    // the team metadata read the app already does). Turned on and off by config/paywall.announced.
    if (cfg.announced) {
        if (m.paywallAnnounced !== true) flags.paywallAnnounced = true;
    } else if (m.paywallAnnounced !== undefined) {
        clear.push('paywallAnnounced');
    }
    return { set, clear, flags };
}

function entitlementChanged(before, after) {
    const b = before || {};
    const a = after || {};
    return ENTITLEMENT_FIELDS.some((f) => toMs(b[f]) !== toMs(a[f])) || (b.paywallAnnounced === true) !== (a.paywallAnnounced === true);
}

/**
 * Dormancy clock for cleanupDormantTeams: the later of last activity and the end of the team's
 * entitled access (max of trialEndsAt, paidUntil). A lapsed team is therefore kept for the full
 * dormancy window (365 days) counted from when its access ended, even if nobody opened it since.
 */
function dormancyReferenceMs(activityMs, meta) {
    return Math.max(activityMs || 0, entitledUntilMs(meta) || 0);
}

/** Plain status for scripts / logs: local-equivalent states the app also shows. */
function accessStatus(meta, nowMs) {
    const until = toMs(meta && meta.accessUntil);
    if (until != null && until <= nowMs) return 'paused';
    const paid = toMs(meta && meta.paidUntil);
    if (paid != null && paid > nowMs) return 'paid';
    const trial = toMs(meta && meta.trialEndsAt);
    if (trial != null && trial > nowMs) return 'trial';
    if (trial != null || paid != null) return 'expired_not_enforced';
    return 'unknown';
}

module.exports = {
    DAY_MS,
    DEFAULT_TRIAL_DAYS,
    ENTITLEMENT_FIELDS,
    toMs,
    normalizeConfig,
    trialEndMs,
    entitledUntilMs,
    planEntitlement,
    entitlementChanged,
    dormancyReferenceMs,
    accessStatus,
};
