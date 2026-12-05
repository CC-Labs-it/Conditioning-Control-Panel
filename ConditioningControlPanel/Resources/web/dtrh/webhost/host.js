/* ============================================================================
 * webhost/host.js - the browser stand-in for the C# host (Protocol v1).
 *
 * Loaded by bridge.js only in web mode (index.html?host=web with no WebView2
 * host), it plays DtrhHostService.OnPageReady / OnPageMessage so the real game
 * boots and plays a descent in a plain browser or a headset browser:
 *
 *   ready         -> virtual hosts up (webhost/vhost.js), then init, meta,
 *                    manifest, loom-list, in the C# order
 *   meta-command  -> webhost/meta.js (the DtrhMetaBridge port, save in localStorage)
 *   request-run   -> run-config (webhost/runConfig.js, the BuildRunConfig port)
 *   run-started / run-progress / run-ended -> payout-result with the C# numbers
 *   everything native (fire-payload, sfx, bark, haptic-state, freeze-state,
 *   vn-speaking, mute-state, asset-stats, report-bug, loom-*, telemetry) is
 *   accepted and counted; nothing is voiced, buzzed or shown for it here.
 *
 * Messages are deep-copied and delivered on a later task in both directions,
 * as WebView2's postMessage is, so no handler ever runs inside another.
 *
 * Debug surface: window.__dtrhHost = { mode: 'web', ready, state, startRun(opts),
 * log, counts, runCounts, detail, ... }. `state` follows the run brain through
 * its own 'dtrh:feel' phase events; `startRun()` presses the Warren's real FALL IN
 * button (and the one-time invitation card after it), the same road a player's
 * click takes. ?autorun=1 calls it once after the Warren is up.
 * ==========================================================================*/

import { createMetaStore } from './meta.js';
import { dealRun, computePayout, buildRunSetup, normalizeSettings } from './runConfig.js';
import { ensureVirtualHosts } from './vhost.js';

const LOG_CAP = 1500;
/** Chatty page messages: counted, but kept out of the event log line by line. */
const CHATTY = new Set(['heartbeat', 'pong', 'log', 'haptic-state', 'asset-stats', 'run-progress', 'sfx', 'bark']);
/** Types whose one telling field is tallied per value, for the next wave's sound and payload work. */
const DETAIL_FIELD = { bark: 'event', sfx: 'name', 'fire-payload': 'kind', 'meta-command': 'op', 'freeze-state': 'on', 'vn-speaking': 'on', 'mute-state': 'on' };

const nowMs = () => (typeof performance !== 'undefined' ? performance.now() : Date.now());
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

async function fetchJson(url) {
  try {
    const r = await fetch(url, { cache: 'no-store' });
    if (!r.ok) return null;
    return await r.json();
  } catch (e) { return null; }
}

export function createWebHost({ deliver }) {
  const t0 = nowMs();
  const params = (() => { try { return new URLSearchParams(location.search); } catch (e) { return new URLSearchParams(''); } })();

  const dbg = {
    mode: 'web',
    ready: false,
    state: 'boot',
    log: [],
    counts: {},        // page -> host message types since boot
    runCounts: {},     // page -> host message types since the last run-started
    lastRunCounts: null, // runCounts frozen at the last run-ended
    detail: {},        // per-type tallies of the telling field (bark events, sfx names, payload kinds, ops)
    runDetail: {},
    outCounts: {},     // host -> page message types
    pageLog: [],       // the page's own bridge.log lines (debug and up)
    vhost: null,
    content: null,
    media: null,
    payouts: [],
    startRun,
  };
  try { window.__dtrhHost = dbg; } catch (e) { /* ignore */ }

  function record(kind, data) {
    dbg.log.push(Object.assign({ t: Math.round(nowMs() - t0), kind }, data || {}));
    if (dbg.log.length > LOG_CAP) dbg.log.splice(0, dbg.log.length - LOG_CAP);
  }

  /** Host -> page: a deep copy, delivered on a later task (WebView2 semantics). */
  function post(msg) {
    let copy;
    try { copy = JSON.parse(JSON.stringify(msg)); } catch (e) { record('post-failed', { type: msg && msg.type, error: String(e && e.message || e) }); return; }
    dbg.outCounts[copy.type] = (dbg.outCounts[copy.type] || 0) + 1;
    if (!CHATTY.has(copy.type) && copy.type !== 'meta') record('out', { type: copy.type });
    setTimeout(() => { try { deliver(copy); } catch (e) { record('deliver-failed', { type: copy.type, error: String(e && e.message || e) }); } }, 0);
  }

  let storage = null;
  try { storage = window.localStorage; } catch (e) { storage = null; record('no-localstorage', {}); }
  const meta = createMetaStore({ storage, broadcast: post, log: (kind, data) => record(kind, data) });

  // ---- run-brain state, read from the game's own phase events (chaosRun.js setState) ----
  let autorunDone = false;
  window.addEventListener('dtrh:feel', (e) => {
    const d = e && e.detail;
    if (!d || d.kind !== 'phase' || typeof d.state !== 'string') return;
    if (d.state === dbg.state) return;
    dbg.state = d.state;
    record('state', { state: d.state });
    if (d.state === 'warren' && !dbg.ready) {
      dbg.ready = true;
      record('ready', {});
      if (!autorunDone && params.get('autorun') === '1') {
        autorunDone = true;
        setTimeout(() => { startRun().then((r) => record('autorun', r)); }, 600);
      }
    }
  });

  // ---- descent bookkeeping (DtrhHostService _runActive / _runStartedUtc / _lastRunProgress) ----
  let runActive = false;
  let runStartedAt = 0;
  let lastRunProgress = null;

  function onRunEnded(o, fromTeardown) {
    const wasActive = runActive;
    const hostElapsed = runStartedAt ? (nowMs() - runStartedAt) / 1000 : null;
    runActive = false;
    lastRunProgress = null;
    runStartedAt = 0;
    dbg.lastRunCounts = JSON.parse(JSON.stringify(dbg.runCounts));
    dbg.lastRunDetail = JSON.parse(JSON.stringify(dbg.runDetail));
    if (!wasActive) { record('run-ended-ignored', { note: 'DtrhRunCloseRule: descent already banked' }); return; }
    const { result, side } = computePayout(meta, o, hostElapsed);
    // Where the desktop app would credit these, the browser only writes them down.
    record('xp', { baseXp: result.baseXp, note: 'App.Progression.AddXP(baseXp, XPSource.Chaos) has no home in the browser' });
    if (side.bubblesPopped > 0) record('achievement', { bubblesPopped: side.bubblesPopped, note: 'App.Achievements.TrackBubblesPopped' });
    if (!fromTeardown) record('bark', { event: 'run-completed', xp: Math.trunc(result.finalXp), difficulty: side.difficulty, note: 'App.Bark.NotifyChaosRunCompleted' });
    record('session-stats', { note: 'DtrhSessionStatsStore.Record has no home in the browser', abandoned: side.abandoned, countsAsRun: side.countsAsRun, paidDurationSec: side.paidDurationSec });
    meta.rebroadcast();   // C# rebroadcasts after RevealService.Sync moved pendingReveals
    dbg.payouts.push(Object.assign({ fromTeardown: !!fromTeardown }, result, side));
    if (!fromTeardown) post(result);
    record('payout', { baseXp: result.baseXp, finalXp: result.finalXp, sparksEarned: result.sparksEarned, rankUp: result.rankUp });
  }

  // The window dying mid-descent banks the last progress snapshot as an abandoned run
  // (DtrhHostService.DisposeAll). A tab close or reload is the browser's version of that.
  window.addEventListener('pagehide', () => {
    if (runActive && lastRunProgress) {
      try { const snap = Object.assign({}, lastRunProgress, { abandoned: true }); onRunEnded(snap, true); } catch (e) { /* best effort */ }
    }
  });

  // ---- boot: OnPageReady ----
  let booted = false;
  async function onReady() {
    if (booted) { record('ready-again', {}); return; }
    booted = true;
    dbg.vhost = await ensureVirtualHosts();
    record('vhost', dbg.vhost);
    const info = dbg.vhost.ok ? await fetchJson('/__kit/dtrh-info.json') : null;
    dbg.content = !!(info && info.content);
    // The C# host injects CCP_CONTENT_READY before any page script; here it is set before init,
    // which is still before any engine code builds an audio URL (shared/audioSrc.js reads it per call).
    try { window.CCP_CONTENT_READY = dbg.content; } catch (e) { /* ignore */ }
    let manifest = dbg.vhost.ok ? await fetchJson('/__media/manifest.json') : null;
    if (!manifest || typeof manifest !== 'object') manifest = { images: [], videos: [], skipped: 0, truncated: false };
    dbg.media = { images: (manifest.images || []).length, videos: (manifest.videos || []).length };
    const s = normalizeSettings(meta.settings);
    post({
      type: 'init',
      protocol: 1,
      settings: { masterVolume: s.masterVolume },
      motionLevel: 'full',                     // DtrhMotionWire.Current(): the app's Motion setting
      modId: 'builtin-ccp-default',            // the installer's only mod, CCP Default
      modContent: null,                        // DtrhModContent.BuildInitPayload: no creator mod here
      runSetup: buildRunSetup(meta),
      m2Test: false,
      // `plans` (Vault.PlanCatalog, the end card's price) is left out: the page shows a price only when present.
    });
    post(meta.snapshotMessage());
    post({
      type: 'manifest',
      images: (manifest.images || []).map((e) => ({ name: e.name, url: e.url })),
      videos: (manifest.videos || []).map((e) => ({ name: e.name, url: e.url })),
      skipped: manifest.skipped | 0,
      truncated: !!manifest.truncated,
    });
    post({ type: 'loom-list', spirals: [] });   // no Spirals library in the browser yet
    // `favorites` is only sent when DtrhAssetStatsStore has a ranking; the browser keeps none.
  }

  // ---- page messages: OnPageMessage ----
  function tally(map, type, o) {
    map[type] = (map[type] || 0) + 1;
  }
  function tallyDetail(map, type, o) {
    const f = DETAIL_FIELD[type];
    if (!f) return;
    const v = String(o[f]);
    map[type] = map[type] || {};
    map[type][v] = (map[type][v] || 0) + 1;
  }

  function receive(raw) {
    let o;
    try { o = JSON.parse(JSON.stringify(raw)); } catch (e) { record('unserializable', {}); return; }
    if (!o || typeof o.type !== 'string') return;
    const type = o.type;
    if (type === 'run-started') { dbg.runCounts = {}; dbg.runDetail = {}; }
    tally(dbg.counts, type, o);
    tally(dbg.runCounts, type, o);
    tallyDetail(dbg.detail, type, o);
    tallyDetail(dbg.runDetail, type, o);
    if (!CHATTY.has(type) && type !== 'meta-command') record('in', { type });
    setTimeout(() => handle(o), 0);
  }

  function handle(o) {
    switch (o.type) {
      case 'ready': onReady().catch((e) => record('boot-failed', { error: String(e && (e.stack || e.message) || e) })); break;
      case 'log': {
        dbg.pageLog.push(`[${o.level}] ${o.msg}`);
        if (dbg.pageLog.length > 400) dbg.pageLog.splice(0, dbg.pageLog.length - 400);
        if (o.level === 'error' || o.level === 'warn') { try { console.warn('[dtrh] ' + o.msg); } catch (e) { /* ignore */ } }
        break;
      }
      case 'heartbeat': case 'pong': dbg.lastBeat = Math.round(nowMs() - t0); break;
      case 'boot-error': dbg.bootError = o.msg || 'boot-error'; record('boot-error', { msg: o.msg }); break;
      case 'meta-command': meta.handle(o); break;
      case 'request-run': {
        try {
          const dealt = dealRun(meta, o.setup);
          if (dealt.rebroadcast) meta.rebroadcast();
          post({ type: 'run-config', runConfig: dealt.runConfig });
          record('dealt', { difficulty: dealt.difficulty, scripted: dealt.scripted, durationSec: dealt.runConfig.durationSec });
        } catch (e) { record('request-run-failed', { error: String(e && e.message || e) }); }
        break;
      }
      case 'run-progress': if (runActive) lastRunProgress = o; break;
      case 'run-started':
        runActive = true;
        lastRunProgress = null;
        runStartedAt = nowMs();
        record('bark', { event: 'run-started', difficulty: o.difficulty, note: 'App.Bark.NotifyChaosRunStarted' });
        break;
      case 'run-ended': onRunEnded(o, false); break;
      case 'loom-save':
        post({ type: 'loom-result', op: 'save', ok: false, slug: null, error: 'saving spirals needs the desktop app' });
        break;
      case 'loom-delete':
        post({ type: 'loom-result', op: 'delete', ok: false, slug: o.slug || null, error: 'the browser has no spiral library' });
        break;
      case 'fullscreen-set':
        // C# toggles its own window and echoes the state; the browser window stays as it is.
        post({ type: 'fullscreen', on: false });
        break;
      case 'exit':
        record('exit', {});
        break;
      case 'exit-done':
        // C# disposes the window here. The browser has no window to close, so the closest
        // honest thing is to open the hole again: a reload boots straight back into the Warren.
        record('exit-done', {});
        setTimeout(() => { try { location.reload(); } catch (e) { /* ignore */ } }, 300);
        break;
      default:
        // fire-payload, powerup, bark, sfx, haptic-state, freeze-state, vn-speaking, mute-state,
        // asset-stats, report-bug, loom-reveal, funnel and the in-world telemetry pings: accepted,
        // counted in receive(), and nothing else. The next waves decide which of them get a voice.
        break;
    }
  }

  // ---- startRun: the player's own road into a descent ----
  async function startRun(opts = {}) {
    const timeoutMs = opts.timeoutMs || 8000;
    if (!dbg.ready) return { ok: false, reason: 'warren not up yet', state: dbg.state };
    if (dbg.state !== 'warren') return { ok: false, reason: 'not in the warren', state: dbg.state };
    const fall = document.querySelector('.wr-fall-cap--btn');
    if (!fall) return { ok: false, reason: 'no FALL IN button in the warren', state: dbg.state };
    fall.click();
    record('startRun', { pressed: 'FALL IN' });
    const until = nowMs() + timeoutMs;
    let introTaken = false;
    while (nowMs() < until) {
      if (dbg.state !== 'warren') return { ok: true, state: dbg.state, introTaken };
      // The one-time invitation card before the very first fall (warren.js openIntro): a player
      // reads it and presses its button, so do the same unless told not to.
      if (!introTaken && opts.acceptIntro !== false) {
        const intro = document.querySelector('.wr-intro-btn');
        if (intro) { intro.click(); introTaken = true; record('startRun', { pressed: 'intro card' }); }
      }
      await sleep(50);
    }
    return { ok: false, reason: `state stayed ${dbg.state} for ${timeoutMs} ms`, state: dbg.state, introTaken };
  }

  record('created', { content: null });
  return { receive };
}
