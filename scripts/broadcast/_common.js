'use strict';
// Shared setup for scripts/broadcast/*. Uses firebase-admin from functions/node_modules (run "npm ci" in
// functions/ first) and Application Default Credentials (gcloud auth application-default login), or the
// emulator when FIRESTORE_EMULATOR_HOST is set.
const path = require('path');
const fnDir = path.join(__dirname, '..', '..', 'functions');
const { initializeApp } = require(path.join(fnDir, 'node_modules', 'firebase-admin', 'lib', 'app'));
const { getFirestore, Timestamp, FieldValue } = require(path.join(fnDir, 'node_modules', 'firebase-admin', 'lib', 'firestore'));
const broadcast = require(path.join(fnDir, 'broadcast.js'));

function parseArgs(argv) {
    const out = { _: [] };
    for (let i = 0; i < argv.length; i++) {
        const a = argv[i];
        if (a.startsWith('--')) {
            const eq = a.indexOf('=');
            if (eq > 0) out[a.slice(2, eq)] = a.slice(eq + 1);
            else if (argv[i + 1] && !argv[i + 1].startsWith('--')) out[a.slice(2)] = argv[++i];
            else out[a.slice(2)] = true;
        } else out._.push(a);
    }
    return out;
}

function connect(args) {
    const project = args.project;
    if (!project) throw new Error('--project is required (e.g. --project demo-turftimer with the emulator, or turf-timer).');
    if (project === 'turf-timer' && !process.env.FIRESTORE_EMULATOR_HOST) {
        console.log('*** PRODUCTION project turf-timer ***' + (args.apply ? ' (WRITING)' : ' (dry run)'));
    }
    initializeApp({ projectId: project });
    return getFirestore();
}

module.exports = { parseArgs, connect, broadcast, Timestamp, FieldValue };
