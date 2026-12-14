#!/usr/bin/env node
'use strict';
// Manage who may send broadcasts: the uids in config/developers (server-only doc).
//   node scripts/broadcast/developers.js --project turf-timer list
//   node scripts/broadcast/developers.js --project turf-timer add UID --apply
//   node scripts/broadcast/developers.js --project turf-timer remove UID --apply
const { parseArgs, connect } = require('./_common');

async function main() {
    const a = parseArgs(process.argv.slice(2));
    const [cmd, uid] = a._;
    const db = connect(a);
    const ref = db.doc('config/developers');
    const cur = ((await ref.get()).data() || {}).uids || [];
    if (cmd === 'list' || !cmd) { console.log(JSON.stringify(cur)); return; }
    if (!uid || !/^[A-Za-z0-9]{6,128}$/.test(uid)) throw new Error('A uid is required.');
    const next = cmd === 'add' ? [...new Set([...cur, uid])] : cmd === 'remove' ? cur.filter((u) => u !== uid) : null;
    if (!next) throw new Error('Use list, add UID or remove UID.');
    console.log('uids: ' + JSON.stringify(cur) + ' -> ' + JSON.stringify(next));
    if (!a.apply) { console.log('Dry run only. Add --apply to save.'); return; }
    await ref.set({ uids: next });
    console.log('Saved.');
}
main().catch((e) => { console.error(e.message || e); process.exit(1); });
