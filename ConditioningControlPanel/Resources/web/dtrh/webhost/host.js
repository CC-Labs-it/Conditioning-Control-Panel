/* ============================================================================
 * webhost/host.js - the browser stand-in for the C# host (Protocol v1).
 *
 * Loaded by bridge.js only in web mode (index.html?host=web with no WebView2
 * host), it plays DtrhHostService.OnPageReady / OnPageMessage so the real game
 * boots and plays a descent in a plain browser or a headset browser:
 *
 *   ready         -> virtual hosts up (webhost/vhost.js), then init, meta,
 *                    manifest, loom-list, in the C# order; the manifest's
 *                    Scrolller entries ride the kit server's same-origin
 *                    pass-through (webhost/remoteMedia.js), and when any came
 *                    the headset's "via Scrolller" line loads (engine/xr/credit.js)
 *   meta-command  -> webhost/meta.js (the DtrhMetaBridge port, save in localStorage)
 *   request-run   -> run-config (webhost/runConfig.js, the BuildRunConfig port)
 *   run-started / run-progress / run-ended -> payout-result with the C# numbers
 *   everything native (fire-payload, sfx, bark, haptic-state, freeze-state,
 *   vn-speaking, mute-state, asset-stats, report-bug, loom-*, telemetry) is
 *   accepted and counted; only `sfx` makes a sound here, the app's recorded
 *   stinger through webhost/sfxRouter.js (barks stay silent), and nothing is
 *   buzzed or shown for the rest.
 *
 * Where all of that is served comes from webhost/config.js: the kit server's
 * root paths by default, or what a production host (the website's /dtrh-vr/
 * copy) set in window.__dtrhWebHostConfig - its mounts, its manifest and info
 * record handed over instead of fetched, and its own pass-through.
 *
 * Messages are deep-copied and delivered on a later task in both directions,
 * as WebView2's postMessage is, so no handler ever runs inside another.
 *
 * Debug surface: window.__dtrhHost = { mode: 'web', ready, state, startRun(opts),
 * log, counts, runCounts, detail, ... }. `state` follows the run brain through
 * its own 'dtrh:feel' phase events; `startRun()` presses the Warren's real FALL IN
 * button (and the one-time invitation card after it), the same road a player's
 * click takes. ?autorun=1 calls it once after the Warren is up.
 *
 * VR wave 10 (lane M): the headset menu's "skip the tutorial" row reads and
 * writes the save through two calls this host lends it (engine/xr/ui/hostMenu.js:
 * tutorialOpen, skipTutorial = the meta op skip-tutorial), told again after every
 * save broadcast; and a wake-up reload drops ?autorun=1, so the player wakes in
 * the menu rather than in a fresh descent.
 *
 * Lane DESCENT-PANIC (2026-12-11): the CCP app's stop (the PC's panic key)
 * reaches the Descent through webhost/remoteStop.js, the house's rules from
 * engine/xr/remote.js: the session ends, every sound stops, the descent holds
 * and one line on the flat page says why. window.__dtrhHost.remoteStop.stats().
 * ==========================================================================*/

import { createMetaStore, tutorialOpen, TUTORIAL_SKIP_EVENT } from './meta.js';
import { provideHostMenu, hostMenuChanged } from '../engine/xr/ui/hostMenu.js';
import { dealRun, computePayout, buildRunSetup, normalizeSettings } from './runConfig.js';
import { ensureVirtualHosts } from './vhost.js';
import { routeRemote, clipsFromLoops } from './remoteMedia.js';
import { webhostConfig } from './config.js';
import { sourceCredit } from '../shared/sourceCredit.js';
import { createSfxRouter } from './sfxRouter.js';
import { installPacks, packInit, packRunConfig } from './packApply.js';
import { installPackSound, packSoundInit, packSoundMessage } from './packSound.js';
import { installRemoteStop } from './remoteStop.js';

/** Run-brain states during which the tube shows media cards (the mark is held only in these). */
const RUN_STATES = new Set(['running', 'drafting']);
const TUBE_CREDIT_KEY = 'web-tube';

const LOG_CAP = 1500;
/** Chatty page messages: counted, but kept out of the event log line by line. */
const CHATTY = new Set(['heartbeat', 'pong', 'log', 'haptic-state', 'asset-stats', 'run-progress', 'sfx', 'bark']);
/** Types whose one telling field is tallied per value, for the next wave's sound and payload work. */
const DETAIL_FIELD = { bark: 'event', sfx: 'name', 'fire-payload': 'kind', 'meta-command': 'op', 'freeze-state': 'on', 'vn-speaking': 'on', 'mute-state': 'on' };

const nowMs = () => (typeof performance !== 'undefined' ? performance.now() : Date.now());
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

/** The page address a wake-up reload opens: the same one without ?autorun (it would start a descent again). */
export function reloadUrl(href) {
  try {
    const u = new URL(href);
    u.searchParams.delete('autorun');
    return u.href;
  } catch (e) { return href; }
}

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

  // Where the mounts and sources are: the kit server's root paths, unless a production host (the website's
  // /dtrh-vr/ copy) set window.__dtrhWebHostConfig before the game's modules ran (webhost/config.js).
  const cfg = webhostConfig({ fetchJson });
  dbg.config = { mode: cfg.mode, mountBase: cfg.mountBase, sfxBase: cfg.sfxBase };

  let storage = null;
  try { storage = window.localStorage; } catch (e) { storage = null; record('no-localstorage', {}); }
  // Lane DESCENT-PANIC: the CCP app's stop (webhost/remoteStop.js). A real browser only: node tests have no media elements.
  if (typeof HTMLMediaElement === 'function') {
    try { dbg.remoteStop = installRemoteStop({ storage, record }); }
    catch (e) { record('remote-stop-failed', { error: String(e && e.message || e) }); }
  }
  // every save broadcast also tells the headset menu (engine/xr/ui/hostMenu.js) to read its rows again
  const meta = createMetaStore({ storage, broadcast: (m) => { post(m); hostMenuChanged(); }, log: (kind, data) => record(kind, data) });

  // ---- the headset menu's two calls into the save (VR wave 10): is the tutorial ahead, and skip it ----
  // The skip is the meta op skip-tutorial (webhost/meta.js); once the save took it, the page's Cheshire guide hears
  // TUTORIAL_SKIP_EVENT and stands down at once instead of waiting for her next read of the snapshot.
  function skipTutorial() {
    const ok = meta.handle({ type: 'meta-command', op: 'skip-tutorial' });
    record('skip-tutorial', { ok });
    if (ok) { try { window.dispatchEvent(new CustomEvent(TUTORIAL_SKIP_EVENT)); } catch (e) { /* the save already holds it */ } }
    return ok;
  }
  provideHostMenu({ tutorialOpen: () => tutorialOpen(meta.state), skipTutorial });
  Object.defineProperty(dbg, 'tutorialOpen', { enumerable: true, get: () => tutorialOpen(meta.state) });
  // The recorded stingers (ChaosSfx) at the app's master volume; barks stay silent (webhost/sfxRouter.js).
  const sfxRouter = createSfxRouter({ masterVolume: () => normalizeSettings(meta.settings).masterVolume, mount: cfg.sfxBase });

  // ---- run-brain state, read from the game's own phase events (chaosRun.js setState) ----
  let autorunDone = false;
  window.addEventListener('dtrh:feel', (e) => {
    const d = e && e.detail;
    if (!d || d.kind !== 'phase' || typeof d.state !== 'string') return;
    if (d.state === dbg.state) return;
    dbg.state = d.state;
    record('state', { state: d.state });
    syncTubeCredit();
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

  // ---- "via Scrolller" while the tube is Scrolller only ----
  // A touch (hostMedia's acquire of an online entry) keeps the page's mark up for 12 s, but a wall card can stay in
  // view longer than that. When every picture the tube can draw is a Scrolller one (the owner's "online" source,
  // where the library steps aside, or no library at all), any card in the scene is theirs: so while the run is in
  // running or drafting and a Scrolller picture has been acquired (often already in the Warren, where the spawner
  // fills its pool ahead), the mark is held, and it drops as the run leaves those states (chaosRun's own clear()
  // at the run's end drops it too). With a mixed tube the touch rule stands alone, exactly as in the desktop app.
  let tubeAllScrolller = false;
  let touched = false;
  function syncTubeCredit() {
    try {
      if (tubeAllScrolller && touched && RUN_STATES.has(dbg.state)) sourceCredit.hold(TUBE_CREDIT_KEY);
      else sourceCredit.drop(TUBE_CREDIT_KEY);
    } catch (e) { /* the mark never breaks the host */ }
  }
  sourceCredit.onTouch(() => { touched = true; if (tubeAllScrolller && RUN_STATES.has(dbg.state)) syncTubeCredit(); });

  // ---- the headset's "via Scrolller" line (engine/xr/credit.js), loaded only when Scrolller pictures came ----
  let creditHandle = null;
  let creditAsked = false;
  Object.defineProperty(dbg, 'xrCredit', { enumerable: true, get: () => (creditHandle ? creditHandle.state() : null) });
  function loadHeadsetCredit() {
    if (creditAsked) return;
    creditAsked = true;
    import('../engine/xr/credit.js')
      .then((m) => m.autoInstall())
      .then((h) => { creditHandle = h; record('xr-credit', { installed: !!h }); })
      .catch((e) => record('xr-credit-failed', { error: String(e && e.message || e) }));
  }

  // ---- the manifest: Scrolller entries onto the pass-through, then the counts and the credit ----
  // Scrolller entries go out on a same-origin pass-through (the kit server's, or the one the production host
  // names), the web-mode twin of the app's copies on disk, so the tube's WebGL cards can draw them
  // (webhost/remoteMedia.js has the why).
  function routeManifest(raw) {
    const manifest = raw && typeof raw === 'object' ? raw : { images: [], videos: [], skipped: 0, truncated: false };
    // the website's feed has gif clips but no plain clip: its loops double as the video doors' clips (remoteMedia.js
    // clipsFromLoops, wave 12); the doubled entries are the same Scrolller rows, so they count as neither local nor new
    const routed = clipsFromLoops(routeRemote(manifest, cfg.remote));
    const doubled = routed.clipsFromLoops | 0;
    dbg.media = {
      images: routed.images.length, videos: routed.videos.length, clipsFromLoops: doubled,
      local: routed.images.length + routed.videos.length - doubled - routed.routed, scrolller: routed.routed,
      scrolllerState: (manifest.web && manifest.web.scrolllerState) || null,
    };
    if (routed.dropped) dbg.media.dropped = routed.dropped;
    tubeAllScrolller = routed.routed > 0 && dbg.media.local === 0;
    dbg.media.tubeAllScrolller = tubeAllScrolller;
    if (routed.routed > 0) loadHeadsetCredit();
    syncTubeCredit();
    return {
      type: 'manifest',
      images: routed.images,
      videos: routed.videos,
      skipped: manifest.skipped | 0,
      truncated: !!manifest.truncated,
    };
  }

  // ---- boot: OnPageReady ----
  let booted = false;
  async function onReady() {
    if (booted) { record('ready-again', {}); return; }
    booted = true;
    dbg.vhost = await ensureVirtualHosts({ mountBase: cfg.mountBase });
    record('vhost', dbg.vhost);
    const info = dbg.vhost.ok ? await cfg.info() : null;
    dbg.content = !!(info && info.content);
    // The C# host injects CCP_CONTENT_READY before any page script; here it is set before init,
    // which is still before any engine code builds an audio URL (shared/audioSrc.js reads it per call).
    try { window.CCP_CONTENT_READY = dbg.content; } catch (e) { /* ignore */ }
    const manifest = dbg.vhost.ok ? await cfg.manifest() : null;
    const manifestMsg = routeManifest(manifest);
    const s = normalizeSettings(meta.settings);
    // The niche pack (webhost/packs.js): its words and niches (packApply.js) and its voice and music
    // (packSound.js) come up once, before init, and each may hand back a changed copy of init.
    try { installPacks({ record, post }); } catch (e) { record('packs-failed', { error: String(e && e.message || e) }); }
    try { installPackSound({ record, masterVolume: () => normalizeSettings(meta.settings).masterVolume }); } catch (e) { record('pack-sound-failed', { error: String(e && e.message || e) }); }
    post(packSoundInit(packInit({
      type: 'init',
      protocol: 1,
      settings: { masterVolume: s.masterVolume },
      motionLevel: 'full',                     // DtrhMotionWire.Current(): the app's Motion setting
      modId: 'builtin-ccp-default',            // the installer's only mod, CCP Default
      modContent: null,                        // DtrhModContent.BuildInitPayload: no creator mod here
      runSetup: buildRunSetup(meta),
      m2Test: false,
      // `plans` (Vault.PlanCatalog, the end card's price) is left out: the page shows a price only when present.
    })));
    post(meta.snapshotMessage());
    post(manifestMsg);
    post({ type: 'loom-list', spirals: [] });   // no Spirals library in the browser yet
    // `favorites` is only sent when DtrhAssetStatsStore has a ranking; the browser keeps none.
    // A production host may hand over a later manifest (its online feed answered after a thin first moment);
    // the page takes a second `manifest` as the new pool (boot.js), so it goes out the same road. The kit never does.
    cfg.onManifest((m) => {
      try { post(routeManifest(m)); record('manifest-again', { scrolller: dbg.media.scrolller }); }
      catch (e) { record('manifest-again-failed', { error: String(e && e.message || e) }); }
    });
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
          post({ type: 'run-config', runConfig: packRunConfig(dealt.runConfig) });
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
        // The reload drops ?autorun=1, or it would press FALL IN again and the player would wake into a descent.
        record('exit-done', {});
        setTimeout(() => { try { location.replace(reloadUrl(location.href)); } catch (e) { try { location.reload(); } catch (e2) { /* ignore */ } } }, 300);
        break;
      default:
        // fire-payload, powerup, bark, sfx, haptic-state, freeze-state, vn-speaking, mute-state,
        // asset-stats, report-bug, loom-reveal, funnel and the in-world telemetry pings: accepted and
        // counted in receive(). The sound router plays `sfx` from the recorded files, keeps the VN
        // hold from `vn-speaking` and counts `bark` (silent); it ignores every other type.
        sfxRouter.message(o);
        try { packSoundMessage(o); } catch (e) { /* a pack sound fault never stops the game */ }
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
