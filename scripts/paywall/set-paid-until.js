#!/usr/bin/env node
'use strict';
/**
 * Set paidUntil for an invoiced team (or clear it). The stampTeamEntitlement Cloud Function then
 * updates accessUntil when enforcement is on; this script also writes it directly so it takes
 * effect even if functions aren't deployed. No refunds: --clear is for mistakes only.
 *
 *   node scripts/paywall/set-paid-until.js --project demo-turftimer --team <teamId> --until 2028-03-31
 *   node scripts/paywall/set-paid-until.js --project demo-turftimer --team <teamId> --months 12   # extends from max(now, current paidUntil/trial end)
 *   node scripts/paywall/set-paid-until.js --project turf-timer --team <teamId> --until 2028-03-31 --note "INV-0042" --apply
 */
const { parseArgs, connect, parseDate, iso, Timestamp, FieldValue, entitlement } = require('./_common');

async function main() {
    const args = parseArgs(process.argv.slice(2));
    const teamId = String(args.team || '').trim();
    if (!teamId) throw new Error('--team <teamId> is required');
    const db = connect(args);
    const ref = db.doc('teams/' + teamId + '/metadata/info');
    const snap = await ref.get();
    if (!snap.exists) throw new Error('Team ' + teamId + ' not found');
    const m = snap.data();
    const cfgSnap = await db.doc('config/paywall').get();
    const cfg = entitlement.normalizeConfig(cfgSnap.exists ? cfgSnap.data() : null);

    let until = null;
    if (args.clear) until = null;
    else if (args.until) until = parseDate(args.until, 'until');
    else if (args.months) {
        const from = Math.max(Date.now(), entitlement.entitledUntilMs(m) || 0);
        const d = new Date(from);
        d.setUTCMonth(d.getUTCMonth() + Number(args.months));
        until = d.getTime();
    } else throw new Error('Give --until <date>, --months <n> or --clear');

    const update = {
        paidUntil: until == null ? FieldValue.delete() : Timestamp.fromMillis(until),
        paidNote: args.note ? String(args.note) : FieldValue.delete(),
        paidUpdatedAt: FieldValue.serverTimestamp(),
    };
    const next = { ...m, paidUntil: until };
    const access = entitlement.entitledUntilMs(next);
    if (cfg.enforce && access != null) update.accessUntil = Timestamp.fromMillis(access);
    console.log(teamId + ' (' + (m.teamName || '') + ')');
    console.log('  paidUntil   ' + iso(entitlement.toMs(m.paidUntil)) + ' -> ' + iso(until));
    console.log('  trialEndsAt ' + iso(entitlement.toMs(m.trialEndsAt)));
    console.log('  enforcement ' + (cfg.enforce ? 'ON, accessUntil -> ' + iso(access) : 'off (accessUntil not used)'));
    if (!args.apply) { console.log('Dry run. Add --apply to write.'); return; }
    await ref.update(update);
    console.log('Saved.');
}
main().catch((e) => { console.error(e.message || e); process.exit(1); });
