#!/usr/bin/env node
'use strict';
/**
 * Paywall phase 1 launch backfill: give every existing online team a free trial that ends
 * trialDays (default 365) after the launch date. Run it with --launch set to the date the paywall is
 * ANNOUNCED to users (Andrew, 13 Dec 2026: existing teams get 12 months from the announcement, which
 * may be the day it is run). Teams that go online after that get 12 months from their own onlineSince. Never shortens a trial a team already has
 * (uses the later of the two). Dry run unless --apply. Does NOT turn enforcement on.
 *
 *   node scripts/paywall/backfill-trials.js --project demo-turftimer --launch 2027-01-15
 *   node scripts/paywall/backfill-trials.js --project turf-timer --launch 2027-01-15 --apply   # ask Andrew first
 */
const { parseArgs, connect, parseDate, iso, Timestamp, entitlement } = require('./_common');

async function main() {
    const args = parseArgs(process.argv.slice(2));
    const launchMs = parseDate(args.launch, 'launch');
    const trialDays = args.days ? Number(args.days) : entitlement.DEFAULT_TRIAL_DAYS;
    if (!Number.isInteger(trialDays) || trialDays < 1) throw new Error('--days must be a positive whole number');
    const db = connect(args);
    const trialEnd = entitlement.trialEndMs(launchMs, trialDays);
    const metas = await db.collectionGroup('metadata').get();
    let teams = 0;
    let changes = 0;
    const writer = args.apply ? db.bulkWriter() : null;
    for (const doc of metas.docs) {
        if (doc.id !== 'info' || !doc.ref.parent.parent || doc.ref.parent.parent.parent.id !== 'teams') continue;
        teams += 1;
        const m = doc.data();
        const cur = entitlement.toMs(m.trialEndsAt);
        const update = {};
        if (cur == null || cur < trialEnd) update.trialEndsAt = Timestamp.fromMillis(trialEnd);
        if (entitlement.toMs(m.onlineSince) == null) {
            update.onlineSince = Timestamp.fromMillis(doc.createTime ? doc.createTime.toMillis() : launchMs);
        }
        if (Object.keys(update).length === 0) continue;
        changes += 1;
        console.log(doc.ref.parent.parent.id + '  ' + (m.teamName || '') + '  trialEndsAt ' + iso(cur) + ' -> ' + iso(trialEnd));
        if (writer) writer.update(doc.ref, update);
    }
    if (writer) await writer.close();
    console.log((args.apply ? 'Updated ' : 'Would update ') + changes + ' of ' + teams + ' online teams. Trial ends ' + iso(trialEnd) + '.');
    if (!args.apply) console.log('Dry run. Add --apply to write.');
}
main().catch((e) => { console.error(e.message || e); process.exit(1); });
