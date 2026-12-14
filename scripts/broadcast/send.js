#!/usr/bin/env node
'use strict';
// Send a developer broadcast (a pinned card in each target team's Chat). DRY RUN unless --apply.
//
//   node scripts/broadcast/send.js --project turf-timer --title "Online teams now have a free trial" \
//        --body "Tap for details." --link https://example.com/news --expires 2027-02-01 --target all
//
//   --target all | clubs:CLUB1,CLUB2 | teams:TEAM1,TEAM2        (default: all)
//   --id NAME            fixed id (re-running the same id only fills in teams that failed; 3-40 chars)
//   --link-label TEXT    button text for the link (default "Open")
//   --expires DATE       when the card disappears (default: 30 days; max 180)
//   --no-notify          don't send a push notification (the card still appears)
//   --include-paused     also write to teams whose trial/payment lapsed (they can't read chat)
//   --apply              actually send
// Reads: one per target team's metadata (all/clubs scan every team). Writes: one message per team.
const { parseArgs, connect, broadcast, Timestamp, FieldValue } = require('./_common');

function parseTarget(s) {
    if (!s || s === 'all') return { mode: 'all' };
    const [mode, rest] = String(s).split(':');
    const ids = (rest || '').split(',').map((x) => x.trim()).filter(Boolean);
    if (mode === 'clubs') return { mode, clubIds: ids };
    if (mode === 'teams') return { mode, teamIds: ids };
    throw new Error('--target must be all, clubs:ID1,ID2 or teams:ID1,ID2');
}

async function main() {
    const a = parseArgs(process.argv.slice(2));
    const b = broadcast.validateBroadcast({
        id: a.id, title: a.title, body: a.body, link: a.link, linkLabel: a['link-label'], expiresAt: a.expires,
        notify: !a['no-notify'], includePaused: !!a['include-paused'], target: parseTarget(a.target),
    }, Date.now());
    const db = connect(a);
    const r = await broadcast.sendBroadcast(db, b, { Timestamp, FieldValue, dryRun: !a.apply, sentBy: 'script' });
    console.log(JSON.stringify(r, null, 2));
    if (r.dryRun) console.log('\nDry run only. Add --apply to send to ' + r.teamsTargeted + ' team(s).');
}
main().catch((e) => { console.error(e.message || e); process.exit(1); });
