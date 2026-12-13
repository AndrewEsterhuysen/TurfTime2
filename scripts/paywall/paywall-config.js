#!/usr/bin/env node
'use strict';
/**
 * Show or change config/paywall (the server-only paywall switch). Changing "enforce" makes the
 * applyPaywallConfig Cloud Function add/remove accessUntil on every online team.
 *
 *   node scripts/paywall/paywall-config.js --project demo-turftimer                       # show
 *   node scripts/paywall/paywall-config.js --project demo-turftimer --trial-days 365 --apply
 *   node scripts/paywall/paywall-config.js --project turf-timer --announced on --apply     # ask Andrew first
 *   node scripts/paywall/paywall-config.js --project turf-timer --enforce on --apply       # ask Andrew first
 *
 * announced: shows the "Free trial until" note and the 30-day heads-up in the app (hidden until announced).
 * The applyPaywallConfig function copies it to each team as metadata.paywallAnnounced, which the app
 * already reads when a team opens, so no app update and no extra reads are needed.
 */
const { parseArgs, connect, entitlement } = require('./_common');

async function main() {
    const args = parseArgs(process.argv.slice(2));
    const db = connect(args);
    const ref = db.doc('config/paywall');
    const snap = await ref.get();
    const cur = entitlement.normalizeConfig(snap.exists ? snap.data() : null);
    console.log('current: ' + JSON.stringify(cur) + (snap.exists ? '' : ' (doc missing = defaults)'));
    const next = { ...cur };
    if (args.enforce !== undefined) next.enforce = ['on', 'true', '1', 'yes'].includes(String(args.enforce).toLowerCase());
    if (args.announced !== undefined) next.announced = ['on', 'true', '1', 'yes'].includes(String(args.announced).toLowerCase());
    if (args['trial-days'] !== undefined) next.trialDays = Number(args['trial-days']);
    const norm = entitlement.normalizeConfig(next);
    if (norm.trialDays !== next.trialDays) throw new Error('--trial-days must be a whole number 0-3650');
    if (JSON.stringify(norm) === JSON.stringify(cur) && snap.exists) { console.log('No change.'); return; }
    console.log('new:     ' + JSON.stringify(norm));
    if (!args.apply) { console.log('Dry run. Add --apply to write.'); return; }
    await ref.set({ ...norm, updatedAt: new Date() }, { merge: true });
    console.log('Saved.');
}
main().catch((e) => { console.error(e.message || e); process.exit(1); });
