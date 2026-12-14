'use strict';
// Shared setup for scripts/paywall/*. Uses firebase-admin from functions/node_modules
// (run "npm ci" in functions/ first) and Application Default Credentials
// (gcloud auth application-default login), or the emulator when FIRESTORE_EMULATOR_HOST is set.
const path = require('path');
const fnDir = path.join(__dirname, '..', '..', 'functions');
const { initializeApp } = require(path.join(fnDir, 'node_modules', 'firebase-admin', 'lib', 'app'));
const { getFirestore, Timestamp, FieldValue } = require(path.join(fnDir, 'node_modules', 'firebase-admin', 'lib', 'firestore'));
const entitlement = require(path.join(fnDir, 'entitlement.js'));

function parseArgs(argv) {
    const out = { _: [] };
    for (let i = 0; i < argv.length; i++) {
        const a = argv[i];
        if (a.startsWith('--')) {
            const [k, v] = a.slice(2).split('=');
            if (v !== undefined) out[k] = v;
            else if (argv[i + 1] && !argv[i + 1].startsWith('--')) out[k] = argv[++i];
            else out[k] = true;
        } else out._.push(a);
    }
    return out;
}

function connect(args) {
    const project = args.project;
    if (!project) throw new Error('--project is required (e.g. --project demo-turftimer with the emulator, or turf-timer).');
    if (project === 'turf-timer' && !process.env.FIRESTORE_EMULATOR_HOST) {
        console.log('*** PRODUCTION project turf-timer ***' + (args.apply ? ' (writing)' : ' (dry run)'));
    }
    initializeApp({ projectId: project });
    return getFirestore();
}

function parseDate(s, name) {
    const ms = Date.parse(String(s));
    if (!s || Number.isNaN(ms)) throw new Error('--' + name + ' must be a date like 2027-01-15 or 2027-01-15T00:00:00+11:00');
    return ms;
}

const iso = (ms) => (ms == null ? '-' : new Date(ms).toISOString());

module.exports = { parseArgs, connect, parseDate, iso, Timestamp, FieldValue, entitlement };
