/* dev/phone-bench/bench.js - the T&C phone bench (2026-11-29). DEV ONLY: nothing in the game links here, and the stage
 * script puts it under an unguessable folder (handoff in the session notes).
 *
 * The page is a HOST in the CONTRACT.md sense. It frames the staged game copy (fuzz/<folder>.html, which loads
 * game-host.js before main.js), answers init with the edition of the run, and answers every picture request with real
 * Scrolller CDN urls from pics.json (urls only, gathered at stage time, refused when older than 24 hours), so the game
 * draws real pictures with its own "via Scrolller" credit. Nothing else ever sends the full edition: a bare page off
 * localhost stays small (ui/edition.js).
 *
 * A run: seed a New run save (contract signed, no run), frame the game, wait for the button, grant half the shop with
 * the route's first three forks, wait 8 s, grant the rest with all five forks, wait 10 s (the LATE recipe of
 * handoff-1129/tc-heat-fix/fix.mjs), then measure. What Safari offers is all it reads: rAF frame times, long tasks when
 * the API exists, context-lost events, canvases, DOM nodes, getAnimations, screen facts; performance.memory only when
 * present. A breadcrumb in localStorage says which run was live, so a tab iOS kills still reports on the next load. */

import { ROUTES, RUNS, ROBOT_TAPS_PER_S, SETTLE_MID_MS, SETTLE_LATE_MS, PICS_MAX_AGE_MS } from './presets.js';
import { crumbText, pushTrail, diedLines, probeLine } from './crumbs.js';
import { ZERO_KEY, ZERO_KEEP_MS, SPEED_SMALL_KEY, SPEED_FULL_KEY, zeroStart, zeroKeep, zeroEnd, zeroRecover } from './zero.js';
import { offers, nextGrant, allStep, pillText, tallyText, toggleSpeed, ALL_MAX } from './speed.js';
import { HECTIC_TAPS_PER_S, HECTIC_MAX_S, SEGMENT_MIN_S, HECTIC_LEVERS, HECTIC_TOGGLES, leverQs, leverText, togglesOn, toggleText, readout, segmentLine, pageToggles } from './hectic.js';

/** Run 0 (fix round five): a brand new game in the phone cockpit, free play, nothing measured, its own save. */
const ZERO_RUN = Object.freeze({ id: '0', label: 'Play from zero: a new game in the phone cockpit, free play, kept between visits', edition: 'small', slot: ZERO_KEY, qs: Object.freeze({ 'phone-shell': 1 }) });
/** The speedruns (2026-11-30, fix9/NOTES.md "Speedrun on the bench"): run 0's free play on a save slot of their own each,
 *  with the speed bar behind the pill (Next, x10, x100, All). The full edition was never played in the phone layout. */
const SPEED_RUNS = Object.freeze([
  Object.freeze({ id: 'Fs', label: 'Speedrun, free edition', edition: 'small', slot: SPEED_SMALL_KEY, speed: true, qs: Object.freeze({ 'phone-shell': 1 }) }),
  Object.freeze({ id: 'Ff', label: 'Speedrun, full edition (UNTESTED in the phone layout)', edition: 'full', slot: SPEED_FULL_KEY, speed: true, qs: Object.freeze({ 'phone-shell': 1 }) }),
]);

/** The hectic run (2026-11-30, handoff-1130/tc-beta-perf PLAN.md lane B point 4, hectic.js): the full edition's late game
 *  as run R builds it, robot taps 8 a second, a live frame readout and switches. Its levers go on the address at start. */
const HECTIC_RUN = Object.freeze({ id: 'H', label: 'Hectic: full edition, late game, taps 8 a second, live readout and switches', edition: 'full', qs: Object.freeze({ 'phone-shell': 1 }), real: true, hectic: true });

const RESULTS_KEY = 'tcbench.results.v1';
const CRUMB_KEY = 'tcbench.live.v1';
const PREFS_KEY = 'tcbench.prefs.v1';
const $ = (id) => document.getElementById(id);
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const q = new URLSearchParams(location.search);
/* ?seconds=N shortens every measured window (the headless proof uses it); the soak keeps its 10 s samples. */
const SHORT = Number(q.get('seconds')) > 0 ? Number(q.get('seconds')) : 0;

const store = {
  get(k, d) { try { const v = localStorage.getItem(k); return v ? JSON.parse(v) : d; } catch { return d; } },
  set(k, v) { try { localStorage.setItem(k, JSON.stringify(v)); return true; } catch { return false; } },
  del(k) { try { localStorage.removeItem(k); } catch { /* private mode */ } },
};
const prefs = Object.assign({ route: 'slides', robot: true, levers: {} }, store.get(PREFS_KEY, {}));
const savePrefs = () => store.set(PREFS_KEY, prefs);

/* ---- where things are ---- */
const dir = location.pathname.replace(/[^/]*$/, '');
let config = null;      // bench.json, written by the stage script: { game, builtAt, tree }
let pics = null;        // pics.json: { at, ua, rows:[{url, kind, mime}] }
let picsProblem = '';

async function loadJson(name) {
  const r = await fetch(name, { cache: 'no-store' });
  if (!r.ok) throw new Error(name + ' ' + r.status);
  return r.json();
}

/* ---- the host: what the game hears ---- */
const host = { gw: null, deliver: null, edition: 'small', frames: {}, feeds: 0, niches: null, fuzzUp: 0 };
window.__tcBench = {
  attach(gw, deliver) {
    host.gw = gw; host.deliver = deliver;
    return { fromGame: onGameFrame, fuzzUp: () => { host.fuzzUp = performance.now(); } };
  },
};
const hash = (s) => { let h = 2166136261 >>> 0; for (const ch of String(s)) { h ^= ch.charCodeAt(0); h = Math.imul(h, 16777619) >>> 0; } return h; };
/* The rig shim's feed (handoff-1129 rig/pics/host.js): 36 rows, about one in three a clip, a different slice per niche
 * list so a theme pick refills the screens the way the website does. */
function feedFor(niches) {
  const rows = pics?.rows || [];
  const stills = rows.filter((r) => r.kind === 'image'), clips = rows.filter((r) => r.kind === 'video');
  const off = hash(niches.join(','));
  const take = (list, n) => { const out = []; for (let i = 0; i < Math.min(n, list.length); i++) out.push(list[(off + i * 7) % list.length]); return [...new Set(out)]; };
  const c = take(clips, Math.min(12, clips.length)), s = take(stills, 36 - c.length);
  const out = [];
  for (let i = 0, si = 0, ci = 0; out.length < s.length + c.length; i++) {
    if (i % 3 === 2 && ci < c.length) out.push(c[ci++]); else if (si < s.length) out.push(s[si++]); else out.push(c[ci++]);
  }
  return out.map((r) => ({ url: r.url, kind: r.kind, mime: r.mime }));
}
function onGameFrame(f) {
  if (!f || typeof f.type !== 'string') return;
  host.frames[f.type] = (host.frames[f.type] || 0) + 1;
  const send = (frame) => host.deliver?.(frame);
  if (f.type === 'ready') {
    const full = host.edition === 'full';
    const init = { type: 'init', protocol: 1, lang: 'en', reduced: false, motion: 'full', gentle: false, mod: 'default',
      caps: { platform: 'web', edition: full ? 'full' : 'small', scrolller: { consent: true, clips: true }, plan: full ? 'prime' : 'free' } };
    if (full) init.identity = { displayName: 'Bench' };   // the website sends full only to a signed-in subscriber
    send(init);
  } else if (f.type === 'scrolller-niches') {
    host.niches = Array.isArray(f.niches) ? f.niches.map(String) : [];
    host.feeds++;
    send({ type: 'scrolller-feed', v: 1, rows: feedFor(host.niches) });
  } else if (f.type === 'set-setting' && f.key === 'media.remoteConsent') {
    send({ type: 'setting', key: 'media.remoteConsent', value: true });
  }
}

/* ---- measuring, inside the game's window ---- */
function probe(gw) {
  const p = { times: [], long: [], longAt: [], glLost: 0, stop: false, longtaskApi: false };
  const tick = (t) => { if (p.stop) return; p.times.push(t); gw.requestAnimationFrame(tick); };
  gw.requestAnimationFrame(tick);
  try {
    if (gw.PerformanceObserver?.supportedEntryTypes?.includes('longtask')) {
      p.longtaskApi = true;
      p.obs = new gw.PerformanceObserver((list) => { for (const e of list.getEntries()) { p.long.push(e.duration); p.longAt.push(e.startTime); } });
      p.obs.observe({ type: 'longtask', buffered: false });
    }
  } catch { p.longtaskApi = false; }
  p.onLost = () => { p.glLost++; };
  gw.addEventListener('webglcontextlost', p.onLost, true);
  gw.addEventListener('contextlost', p.onLost, true);
  p.end = () => {
    p.stop = true;
    try { p.obs?.disconnect(); } catch { /* gone */ }
    try { gw.removeEventListener('webglcontextlost', p.onLost, true); gw.removeEventListener('contextlost', p.onLost, true); } catch { /* gone */ }
  };
  return p;
}

/** Frames between `from` and `to` (ms on the game's clock): average, worst whole second, slowest 1%, over 50 ms. */
function frameStats(times, from, to) {
  const t = times.filter((x) => x >= from && x <= to);
  const secs = Math.max(1, Math.floor((to - from) / 1000));
  const per = new Array(secs).fill(0);
  for (const x of t) { const i = Math.floor((x - from) / 1000); if (i >= 0 && i < secs) per[i]++; }
  const gaps = [];
  for (let i = 1; i < t.length; i++) gaps.push(t[i] - t[i - 1]);
  gaps.sort((a, b) => b - a);
  const n1 = Math.max(1, Math.ceil(gaps.length * 0.01));
  const slow = gaps.slice(0, n1);
  const slowMean = slow.length ? slow.reduce((a, b) => a + b, 0) / slow.length : 0;
  return {
    avg: +(t.length / ((to - from) / 1000)).toFixed(1),
    worst: per.length ? Math.min(...per) : 0,
    low1: slowMean ? +(1000 / slowMean).toFixed(1) : 0,
    p99ms: gaps.length ? +gaps[Math.min(gaps.length - 1, n1 - 1)].toFixed(1) : 0,
    maxms: gaps.length ? +gaps[0].toFixed(1) : 0,
    over50: gaps.filter((g) => g > 50).length,
    frames: t.length,
  };
}

function snapshot(gw) {
  const d = gw.document;
  const vis = (e) => { const r = e.getBoundingClientRect(); const s = gw.getComputedStyle(e); return r.width > 0 && r.height > 0 && s.display !== 'none' && s.visibility !== 'hidden'; };
  const cs = [...d.querySelectorAll('canvas')].filter((c) => c.isConnected);
  const cv = cs.filter(vis);
  let anims = [], running = 0, loops = 0;
  try {
    anims = d.getAnimations(); running = anims.filter((a) => a.playState === 'running').length;
    loops = anims.filter((a) => a.playState === 'running' && a.effect?.getTiming?.().iterations === Infinity).length;   // the shell's budget counts these
  } catch { /* old engine */ }
  const isCdn = (u) => /^https:\/\/([a-z0-9-]+\.)*scrolller\.com\//i.test(String(u || ''));
  const imgs = [...d.querySelectorAll('img')].filter((i) => isCdn(i.currentSrc || i.src));
  const vids = [...d.querySelectorAll('video')];
  return {
    dom: d.getElementsByTagName('*').length,
    canvases: cs.length, canvasesShown: cv.length,
    canvasMpx: +(cs.reduce((s, c) => s + c.width * c.height, 0) / 1e6).toFixed(2),
    canvasMpxShown: +(cv.reduce((s, c) => s + c.width * c.height, 0) / 1e6).toFixed(2),
    anims: anims.length, animsRunning: running, loopsRunning: loops,
    videos: vids.length, videosPlaying: vids.filter((v) => !v.paused).length,
    scrolllerImgs: imgs.length, scrolllerShown: imgs.filter((i) => i.complete && i.naturalWidth > 0).length,
    scrolllerVideos: vids.filter((v) => isCdn(v.currentSrc || v.src)).length,
    waitingTiles: [...d.querySelectorAll('*')].filter((e) => e.childElementCount === 0 && /Waiting for Scrolller/.test(e.textContent || '')).length,
    pileWaiting: gw.fuzz?.ui?.pile ? gw.fuzz.ui.pile.waiting : null,
    credits: [...d.querySelectorAll('.scr-credit')].filter((c) => /via Scrolller/.test(c.textContent || '')).length,
    owned: Object.keys(gw.fuzz?.state?.owned || {}).length,
    memMB: gw.performance?.memory ? +(gw.performance.memory.usedJSHeapSize / 1048576).toFixed(1) : null,
  };
}

/* ---- the LATE recipe ---- */
async function grant(gw, fraction, picks, all = picks) {
  const f = gw.fuzz, out = { granted: 0, picked: [] };
  /* The route is set the way the dev grant itself sets it (sim/economy.js grant writes s.picks on the first row of a
   * lane): without this a grant in catalog order lands on the first lane of every fork, which is the Slideshow route
   * the profile measured, and the Swipe Feed route could never be reached. Only forks not yet chosen. */
  for (const [k, v] of all) if (!f.state.picks[k]) f.state.picks[k] = v;
  for (const [k, v] of picks) { try { f.add(1e15); const r = f.pick(k, v); if (r?.ok) out.picked.push(k + '=' + v); } catch { /* locked */ } }
  const items = f.items.filter((i) => i.kind === 'item' && !/^go_|hive|onemore/.test(i.id));
  const stop = Math.floor(items.length * fraction);
  for (let i = 0; i < stop; i++) {
    const it = items[i];
    if (f.state.owned[it.id]) continue;
    try { const g = f.grant(it.id); if (g && g.length) out.granted++; } catch { /* not here */ }
    if (i % 10 === 0) await sleep(50);
  }
  for (const [k, v] of picks) { try { const r = f.pick(k, v); if (r?.ok) out.picked.push(k + '=' + v); } catch { /* locked */ } }
  out.owned = Object.keys(f.state.owned).length;
  out.route = { ...f.state.picks };
  out.ended = !!f.state.ended;
  return out;
}

/** The real late run: the reference player on the run's own Journey shop (sim/journey.js plan), row by row, up to the
 *  ending, or `limit` purchases. A dev wallet can make the next fork's gate ready early, so a planned row on the shelf is
 *  bought before that fork, as a player paying their way would. Rows the shop stops offering are granted in plan order. */
async function realRun(gw, route, limit = Infinity) {
  const f = gw.fuzz, e = f.engine, want = Object.fromEntries(route), out = { bought: 0, forks: [], stop: null, rest: 0 };
  for (let n = 0; n < 400; n++) {
    if (out.bought >= limit) { out.stop = 'half'; break; }
    const sh = e.shop(8);
    let goal = sh.goal;
    if (goal?.kind === 'fork') goal = (sh.rows || []).find((it) => it.kind !== 'fork' && it.kind !== 'end') || goal;
    if (!goal) { out.stop = 'empty'; break; }
    if (goal.kind === 'end') { out.stop = 'end ' + goal.id; break; }
    f.add(e.price(goal.id) + 10);
    if (goal.kind === 'fork') {
      const lanes = Object.keys(f.forks[goal.id]?.opts || {});
      const r = f.pick(goal.id, lanes.includes(want[goal.id]) ? want[goal.id] : lanes[0]);
      out.forks.push(goal.id); if (!r?.ok) { out.stop = 'fork ' + goal.id; break; }
    } else {
      const r = f.buy(goal.id, goal.options?.[0]?.[0]);
      if (!r?.ok) { out.stop = 'buy ' + goal.id; break; }
      out.bought++;
    }
    if (n % 4 === 0) await sleep(60);
  }
  if (out.stop === 'empty') {
    const game = new URL(config.game, location.href);
    const J = await import(new URL('sim/journey.js', game).href), E = await import(new URL('sim/economy.js', game).href);
    const st = f.state;
    for (const x of J.buildPlan(st.picks, undefined, 1, E.fateOf(st), E.runEdition(st))) {
      if (x.item.kind !== 'item' || x.rank || x.item.options || E.count(st, x.item.id) >= x.occurrence) continue;
      try { if (f.grant(x.item.id)?.length) out.rest++; } catch { /* not here */ }
      await sleep(30);
    }
  }
  out.owned = Object.keys(f.state.owned).length;
  out.route = { ...f.state.picks };
  return out;
}

/** A New run save: contract signed, no run, the reload flag set, so the game skips the contract and the menu exactly as
 *  after the player's own New run. The iPhone home tip is marked seen so it never lands mid-measure. */
async function seedSave() {
  const save = await import(new URL('sim/save.js', new URL(config.game, location.href)).href);
  const life = save.createLife();
  life.age = true; life.contract = true;
  localStorage.setItem(save.SAVE_KEY, save.serialize(null, life, { again: 1 }));
  localStorage.setItem('fuzz:home-tip', '1');
  localStorage.setItem('fuzz:phone-notice', '1');   // the phone shell's one-time card (ui/phone-shell.js) never lands mid-measure
}

/* ---- the run ---- */
let live = null;
function crumb(phase, extra = {}) {
  if (!live) return;
  // the 2 s heartbeat carries the trail and the per-10 s fps too, so a death right after a beat still reports them
  if (extra.trail) live.trail = extra.trail;
  if (extra.soak) live.soak = extra.soak;
  store.set(CRUMB_KEY, { id: live.def.id, label: live.def.label, route: live.route, startedAt: live.startedAt, beatAt: Date.now(), phase, measureFrom: live.measureWall || 0, ...extra, trail: live.trail || [], soak: live.soak || [] });
}

async function runOne(def) {
  const lpm = await askLowPower();
  if (!lpm) return;
  const route = def.route || prefs.route;
  const seconds = def.hectic ? HECTIC_MAX_S : SHORT ? (def.soak ? Math.max(20, SHORT * 3) : SHORT) : def.seconds;
  live = { def, route, startedAt: Date.now(), stopped: false, measureWall: 0, text: 'boot' };
  crumb('boot');
  const beat = setInterval(() => crumb(live?.phase || 'boot'), 2000);
  const result = { id: def.id, label: def.label, edition: def.edition, route, qs: def.qs, lpm, at: new Date().toISOString(), seconds, soak: !!def.soak };
  const view = $('runview');
  let frame = null, p = null, tapper = null, ticker = null;
  try {
    host.edition = def.edition; host.frames = {}; host.feeds = 0; host.gw = null; host.fuzzUp = 0;
    await seedSave();
    const params = new URLSearchParams();
    for (const [k, v] of Object.entries(def.qs || {})) params.set(k, String(v));
    if (q.get('safari-pinch')) params.set('safari-pinch', q.get('safari-pinch'));   // the bench link's own switch reaches the game
    for (const [k, v] of q) if (k.startsWith('heat-')) params.set(k, v);   // round fifteen: so do the heat- numbers (heat-btnScale)
    frame = document.createElement('iframe');
    frame.setAttribute('allow', 'autoplay; fullscreen');
    frame.src = new URL(config.game, location.href).href + (params.toString() ? '?' + params : '');
    view.appendChild(frame);
    view.classList.add('on');
    document.body.style.overflow = 'hidden';
    const status = (s) => { live.text = s; $('strip-text').textContent = `Run ${def.id} · ${s}`; };
    live.phase = 'boot'; status('starting the game');
    const t0 = performance.now();
    let gw = null;
    for (let i = 0; i < 1800 && !live.stopped; i++) {
      gw = frame.contentWindow;
      if (gw?.fuzz?.tips) break;
      await sleep(100);
    }
    if (!gw?.fuzz?.tips) throw new Error(live.stopped ? 'stopped' : 'the game never reached the button (' + JSON.stringify(host.frames) + ')');
    result.bootMs = Math.round(performance.now() - t0);
    try { gw.__benchStopPress?.(); } catch { /* old copy */ }
    result.perf = await gw.__benchGame.perf().catch((e) => ({ error: String(e) }));
    const picks = ROUTES[route].picks;
    live.phase = 'grant'; status(def.real ? 'playing the first half of the plan' : 'granting half the shop'); crumb('grant');
    result.mid = def.real ? await realRun(gw, picks, 32) : await grant(gw, 0.5, picks.slice(0, 3), picks);
    status('settling'); await sleep(SETTLE_MID_MS);
    if (live.stopped) throw new Error('stopped');
    status(def.real ? 'playing the plan to its end' : 'granting the rest'); crumb('grant');
    result.late = def.real ? await realRun(gw, picks) : await grant(gw, 1.0, picks);
    for (const id of ROUTES[route].show || []) { try { gw.fuzz.engine.scopes.get(id)?.ret?.show?.(); } catch { /* not mounted */ } }
    status('settling'); await sleep(SETTLE_LATE_MS);
    if (live.stopped) throw new Error('stopped');
    live.phase = 'measure';
    live.measureWall = Date.now(); crumb('measure');
    p = probe(gw);
    const from = gw.performance.now();
    /* run H: the live readout and its switches until Stop (hectic.js); every other run: the fixed window below */
    const hecticOut = def.hectic ? await hectic(gw, p, from) : null;
    if (prefs.robot && !def.hectic) {
      tapper = setInterval(() => {
        try {
          const b = gw.document.getElementById('btn'); if (!b) return;
          const r = b.getBoundingClientRect(), x = r.x + r.width / 2, y = r.y + r.height / 2;
          const o = { bubbles: true, cancelable: true, clientX: x, clientY: y, button: 0, buttons: 1, pointerType: 'touch', isPrimary: true, pointerId: 7 };
          b.dispatchEvent(new gw.PointerEvent('pointerdown', o));
          b.dispatchEvent(new gw.PointerEvent('pointerup', { ...o, buttons: 0 }));
        } catch { /* the frame went */ }
      }, Math.round(1000 / ROBOT_TAPS_PER_S));
    }
    const soak = [];
    const snaps = [];
    let next = 10;
    /* the breadcrumb trail: the game copy's probe read once a second and kept in the crumb, so a dead tab still tells
       the next load what its last seconds looked like (crumbs.js) */
    let trail = [];
    const probes = [];
    if (!def.hectic) gw.__tcProbe?.sample?.();   // starts a clean second
    if (!def.hectic) ticker = setInterval(() => {
      try {
        const now = gw.performance.now(), el = (now - from) / 1000;
        const last = p.times.filter((x) => x > now - 1000).length;
        status(`measuring ${Math.min(seconds, Math.floor(el))}/${seconds} s · ${last} fps`);
        const s = gw.__tcProbe?.sample?.() || null;
        if (s) probes.push(s);
        trail = pushTrail(trail, crumbText(s, Math.floor(el)));
        crumb('measure', { soak, trail });
      } catch { /* gone */ }
    }, 1000);
    while (!live.stopped && !def.hectic) {
      const el = (gw.performance.now() - from) / 1000;
      if (el >= next || el >= seconds) {
        const a = from + (next - 10) * 1000, b = from + Math.min(next, seconds) * 1000;
        const st = frameStats(p.times, a, b);
        soak.push(st.avg);
        if (def.soak || snaps.length < 6) snaps.push(snapshot(gw));
        crumb('measure', { soak, trail });
        next += 10;
      }
      if (el >= seconds) break;
      await sleep(250);
    }
    if (hecticOut) { result.hectic = hecticOut.info; result.segments = hecticOut.segments; probes.push(...hecticOut.probes); snaps.push(...hecticOut.snaps); }
    const to = Math.min(gw.performance.now(), from + seconds * 1000);
    result.measured = +((to - from) / 1000).toFixed(1);
    result.stopped = live.stopped;
    result.fps = frameStats(p.times, from, to);
    result.longtasks = p.longtaskApi ? { n: p.long.length, ms: Math.round(p.long.reduce((a, b) => a + b, 0)) } : null;
    result.glLost = p.glLost;
    result.snap = snapshot(gw);
    try { result.audio = gw.fuzz?.audioLatency || null; } catch { result.audio = null; }   // round ten: what the phone's audio reports
    result.peak = { dom: Math.max(result.snap.dom, ...snaps.map((s) => s.dom)), animsRunning: Math.max(result.snap.animsRunning, ...snaps.map((s) => s.animsRunning)) };
    if (def.soak || soak.length > 1) result.per10 = soak;
    result.host = { feeds: host.feeds, niches: host.niches, frames: host.frames };
    result.probe = probeLine(probes);
  } catch (e) {
    result.error = String(e?.message || e);
  } finally {
    clearInterval(beat); clearInterval(tapper); clearInterval(ticker);
    try { p?.end(); } catch { /* gone */ }
    result.env = envFacts();
    if (frame) { try { frame.src = 'about:blank'; } catch { /* gone */ } frame.remove(); }
    view.classList.remove('on');
    document.body.style.overflow = '';
    store.del(CRUMB_KEY);
    live = null;
  }
  addResult(result);
  render();
  document.getElementById('results')?.firstElementChild?.scrollIntoView({ block: 'center' });
}

/* ---- run H: taps 8 a second, the live readout and its switches, until Stop (hectic.js) ----
 * The readout sits at the top of the game in big type (tap the fps to fold it to the number alone). Each switch press
 * closes the running segment (kept when it lasted SEGMENT_MIN_S or more) and starts the next, so the result lists the
 * frame rate of every setting tried. Answers { info, segments, probes, snaps } for runOne. */
async function hectic(gw, p, from) {
  const hud = $('hud'), read = $('hud-fps'), sub = $('hud-sub'), row = $('hud-row');
  const state = togglesOn(), page = pageToggles(gw), segments = [], probes = [], snaps = [];
  let seg = { from, state: { ...state } }, tapper = 0, trail = [];
  const longIn = (a, b) => {
    if (!p.longtaskApi) return null;
    let n = 0, ms = 0;
    p.longAt.forEach((t, i) => { if (t >= a && t < b) { n++; ms += p.long[i]; } });
    return { n, ms: Math.round(ms) };
  };
  const close = (now) => {
    const secs = (now - seg.from) / 1000;
    if (secs >= SEGMENT_MIN_S) segments.push({ state: seg.state, secs: Math.round(secs), fps: frameStats(p.times, seg.from, now), long: longIn(seg.from, now) });
    seg = { from: now, state: { ...state } };
  };
  const tap = () => {
    try {
      const b = gw.document.getElementById('btn'); if (!b) return;
      const r = b.getBoundingClientRect(), x = r.x + r.width / 2, y = r.y + r.height / 2;
      const o = { bubbles: true, cancelable: true, clientX: x, clientY: y, button: 0, buttons: 1, pointerType: 'touch', isPrimary: true, pointerId: 7 };
      b.dispatchEvent(new gw.PointerEvent('pointerdown', o));
      b.dispatchEvent(new gw.PointerEvent('pointerup', { ...o, buttons: 0 }));
    } catch { /* the frame went */ }
  };
  const taps = (on) => { clearInterval(tapper); tapper = on ? setInterval(tap, Math.round(1000 / HECTIC_TAPS_PER_S)) : 0; };
  const paint = () => {
    for (const b of row.querySelectorAll('button')) {
      const on = state[b.dataset.key] !== false;
      b.setAttribute('aria-pressed', String(on));
      b.textContent = `${b.dataset.label} ${on ? 'on' : 'off'}`;
    }
  };
  row.textContent = '';
  for (const t of HECTIC_TOGGLES) {
    const b = document.createElement('button'); b.type = 'button'; b.dataset.key = t.key; b.dataset.label = t.label;
    b.onclick = () => {
      state[t.key] = state[t.key] === false;
      close(gw.performance.now());
      if (t.key === 'taps') taps(state.taps); else page.set(t.key, state[t.key]);
      paint();
    };
    row.appendChild(b);
  }
  paint();
  read.onclick = () => hud.classList.toggle('folded');
  $('hud-stop').onclick = () => { if (live) live.stopped = true; };
  $('strip').hidden = true; hud.hidden = false;
  taps(true);
  gw.__tcProbe?.sample?.();   // starts a clean second
  const ticker = setInterval(() => {
    try {
      const now = gw.performance.now(), r = readout(p.times, now, seg.from);
      read.textContent = `${r.fps1} fps`;
      read.className = r.fps1 >= 50 ? 'good' : r.fps1 >= 30 ? 'fair' : 'bad';
      sub.textContent = `worst gap ${r.worst5} ms in 5 s · this setting ${r.avg ?? '-'} fps over ${r.secs} s · ${leverText(live?.def?.levers)}`;
      const s = gw.__tcProbe?.sample?.() || null;
      if (s) probes.push(s);
      trail = pushTrail(trail, crumbText(s, Math.floor((now - from) / 1000)));
      if (snaps.length < 6 && Math.floor((now - from) / 1000) % 10 === 0) snaps.push(snapshot(gw));
      crumb('measure', { trail });
    } catch { /* gone */ }
  }, 1000);
  try {
    while (!live.stopped && gw.performance.now() - from < HECTIC_MAX_S * 1000) await sleep(250);
    close(gw.performance.now());
  } finally {
    clearInterval(ticker); taps(false);
    try { page.undo(); } catch { /* the frame went */ }
    hud.hidden = true; hud.classList.remove('folded'); $('strip').hidden = false;
  }
  return { info: { levers: leverText(live?.def?.levers), tapsPerS: HECTIC_TAPS_PER_S }, segments, probes, snaps };
}

/* ---- run 0 and the speedruns: a new game, free play, its own save slot (zero.js, fix round five) ---- */
async function playZero(fresh, def = ZERO_RUN) {
  const view = $('runview'), strip = $('strip');
  live = { def, route: '-', startedAt: Date.now(), stopped: false, measureWall: 0, text: 'play', zero: true };
  let frame = null, keep = null, bar = null;
  try {
    host.edition = def.edition; host.frames = {}; host.feeds = 0; host.gw = null; host.fuzzUp = 0;
    const how = zeroStart(localStorage, { fresh, slot: def.slot });
    const params = new URLSearchParams();
    for (const [k, v] of Object.entries(def.qs)) params.set(k, String(v));
    if (q.get('safari-pinch')) params.set('safari-pinch', q.get('safari-pinch'));   // the bench link's own switch reaches the game
    for (const [k, v] of q) if (k.startsWith('heat-')) params.set(k, v);   // round fifteen: so do the heat- numbers (heat-btnScale)
    frame = document.createElement('iframe');
    frame.setAttribute('allow', 'autoplay; fullscreen');
    frame.src = new URL(config.game, location.href).href + '?' + params;
    view.appendChild(frame);
    view.classList.add('on');
    document.body.style.overflow = 'hidden';
    // free play: the bench's strip starts as one small pill that never covers the game's controls row
    strip.classList.add('pill');
    $('strip-text').textContent = `Run ${def.id} · ${how === 'new' ? 'a new game' : 'your game from where you left it'} · free play, nothing measured`;
    if (def.speed) bar = speedBar(frame, def, how);
    keep = setInterval(() => zeroKeep(localStorage), ZERO_KEEP_MS);
    while (!live.stopped) await sleep(250);
  } finally {
    clearInterval(keep);
    bar?.end();
    // the game copy saves on its way out: the frame goes first, then run 0's game is kept and the other save goes back
    if (frame) { try { frame.src = 'about:blank'; } catch { /* gone */ } frame.remove(); }
    await sleep(100);
    zeroEnd(localStorage);
    strip.classList.remove('pill', 'open', 'speedrun');
    $('pill').textContent = '0';
    view.classList.remove('on');
    document.body.style.overflow = '';
    live = null;
    render();
  }
}

/* ---- the speed bar (speedruns only): Next, x10, x100, All behind the pill (speed.js holds the rules) ---- */
function speedBar(frame, def, how) {
  const strip = $('strip'), pill = $('pill'), text = $('strip-text');
  strip.classList.add('speedrun');
  let speed = 1, econ = null, busy = false, said = how === 'new' ? 'a new game' : 'your game from where you left it';
  const gw = () => frame.contentWindow;
  const ready = async () => {
    const w = gw();
    if (!w?.fuzz?.state || !w.__benchGame?.economy) return null;
    if (!econ) econ = await w.__benchGame.economy();
    return { f: w.fuzz, E: econ };
  };
  const fmt = (n) => (n >= 1e6 ? (n / 1e6).toFixed(n >= 1e7 ? 0 : 1) + 'M' : n >= 1e3 ? (n / 1e3).toFixed(n >= 1e4 ? 0 : 1) + 'k' : String(Math.round(n)));
  const show = () => {
    let tally = '-';
    try { tally = tallyText(gw()?.fuzz?.tally?.()); } catch { tally = '-'; }
    text.textContent = `${def.id} ${tally} · ${speed > 1 ? 'x' + speed : 'normal speed'} · ${said}`;
    pill.textContent = pillText(speed);
    $('sp-x10').setAttribute('aria-pressed', String(speed === 10));
    $('sp-x100').setAttribute('aria-pressed', String(speed === 100));
  };
  const setSpeed = (n) => {
    const f = gw()?.fuzz;
    if (!f) { said = 'the game is not up yet'; show(); return; }
    if (typeof f.speed !== 'function') { said = 'speed is off on this host'; speed = 1; show(); return; }
    speed = f.speed(n);
    said = speed > 1 ? `income x${speed}` : 'normal speed';
    show();
  };
  $('sp-x10').onclick = () => setSpeed(toggleSpeed(speed, 10));
  $('sp-x100').onclick = () => setSpeed(toggleSpeed(speed, 100));
  $('sp-next').onclick = async () => {
    const g = await ready(); if (!g) { said = 'the game is not up yet'; show(); return; }
    const n = nextGrant(offers(g.E, g.f.state), g.f.state.fuzz);
    if (!n) { said = 'nothing on offer'; show(); return; }
    if (n.add > 0) g.f.add(n.add);
    said = `next: ${n.kind === 'fork' ? 'a fork, ' : ''}${n.id} ${fmt(n.price)}` + (n.add > 0 ? ` (+${fmt(n.add)})` : ' (already affordable)');
    show();
  };
  $('sp-all').onclick = async () => {
    if (busy) return;
    const g = await ready(); if (!g) { said = 'the game is not up yet'; show(); return; }
    busy = true;
    let bought = 0, why = 'none';
    const refused = new Map();   // rows the game refused this press (a story step, a guard): passed over, named below
    try {
      for (let i = 0; i < ALL_MAX; i++) {
        const st = allStep(offers(g.E, g.f.state), g.f.state.fuzz, refused);
        if (!st.buy) { why = st.stop === 'fork' ? `a fork waits (${st.fork})` : st.stop === 'poor' ? 'nothing affordable' : 'nothing on offer'; break; }
        const r = g.f.buy(st.buy);
        if (!r?.ok) { refused.set(st.buy, r?.reason || '?'); continue; }
        bought++;
        if (bought % 6 === 0) await sleep(40);   // the page draws between purchases
      }
    } finally { busy = false; }
    said = `all: ${bought} bought, ${why}` + (refused.size ? `; waits on you: ${[...refused].map(([id, r]) => id + ' (' + r + ')').join(', ')}` : '');
    show();
  };
  /* a new or continued speedrun always starts at normal speed: set once the game is up (the page reloads it at 1) */
  let started = false;
  const tick = setInterval(() => { if (!started && gw()?.fuzz) { started = true; setSpeed(1); } show(); }, 1000);
  show();
  return { end() { clearInterval(tick); try { gw()?.fuzz?.speed?.(1); } catch { /* gone */ } strip.classList.remove('speedrun'); } };
}

function envFacts() {
  const mm = (s) => !!matchMedia?.(s).matches;
  return {
    ua: navigator.userAgent, dpr: devicePixelRatio, screen: screen.width + 'x' + screen.height, inner: innerWidth + 'x' + innerHeight,
    touch: navigator.maxTouchPoints || 0, coarse: mm('(pointer: coarse)'), platform: navigator.platform || '',
    mem: navigator.deviceMemory || null, cores: navigator.hardwareConcurrency || null,
  };
}

/* ---- the one-tap question ---- */
function askLowPower() {
  return new Promise((resolve) => {
    const box = $('ask');
    box.classList.add('on');
    const done = (v) => { box.classList.remove('on'); for (const b of box.querySelectorAll('button')) b.onclick = null; resolve(v); };
    for (const b of box.querySelectorAll('button')) b.onclick = () => done(b.dataset.lpm);
  });
}

/* ---- results ---- */
const results = () => store.get(RESULTS_KEY, []);
function addResult(r) { const all = results(); all.unshift(r); store.set(RESULTS_KEY, all); }

function line(r) {
  const head = `#${r.id} ${r.edition} ${r.route} ${r.at?.slice(0, 16).replace('T', ' ')} LPM:${r.lpm || '?'}`;
  if (r.died) return [`${head} | TAB DIED in ${r.phase || '?'} after ${r.diedAfter} s` + (r.per10?.length ? ` | fps/10s ${r.per10.join(' ')}` : ''), ...diedLines(r.trail)].join('\n');
  if (r.error && !r.fps) return `${head} | ERROR ${r.error}`;
  const f = r.fps || {}, s = r.snap || {}, pf = r.perf || {}, h = pf.heat || {};
  const heat = h && Object.values(h).some((v) => v) ? Object.entries(h).filter(([, v]) => v).map(([k, v]) => k + v).join(',') : 'off';
  const qs = Object.entries(r.qs || {}).map(([k, v]) => k + '=' + v).join('&') || '-';
  const parts = [
    head + (r.stopped ? ' STOPPED' : '') + ` | ${r.measured}s qs ${qs}`,
    ` fps avg ${f.avg} worst-s ${f.worst} 1%low ${f.low1} p99 ${f.p99ms}ms max ${f.maxms}ms >50ms ${f.over50} | longtask ${r.longtasks ? r.longtasks.n + '/' + r.longtasks.ms + 'ms' : 'n/a'} | glLost ${r.glLost}`,
    ` canvas ${s.canvasesShown}/${s.canvases} ${s.canvasMpxShown}/${s.canvasMpx}Mpx | dom ${s.dom} (peak ${r.peak?.dom}) | anims ${s.animsRunning}/${s.anims} loops ${s.loopsRunning ?? '?'} (peak run ${r.peak?.animsRunning}) | video ${s.videosPlaying}/${s.videos} | pics loaded ${s.scrolllerShown}/${s.scrolllerImgs} img (waiting tiles ${s.waitingTiles ?? '?'}) ${s.scrolllerVideos} vid ${s.credits} credits | owned ${s.owned}` + (s.memMB != null ? ` | heap ${s.memMB}MB` : ''),
    ` LITE ${+!!pf.lite} CAPS ${+!!pf.caps} TABLET ${+!!pf.tablet} phoneCaps ${+!!pf.phoneCaps} shell ${+!!pf.shell} ed ${pf.edition} | heat ${heat} | boot ${Math.round((r.bootMs || 0) / 100) / 10}s`,
  ];
  if (r.per10?.length > 1) parts.push(` fps/10s ${r.per10.join(' ')}`);
  if (r.hectic) parts.push(` hectic ${r.hectic.levers} | taps ${r.hectic.tapsPerS}/s | ${r.segments?.length || 0} segments`, ...(r.segments || []).map(segmentLine));
  if (r.probe) parts.push(r.probe);
  if (r.audio) parts.push(` audio base ${r.audio.base} ms out ${r.audio.output} ms ${r.audio.state} ${r.audio.rate} Hz`);
  if (r.error) parts.push(` error ${r.error}`);
  return parts.join('\n');
}
function textBlock() {
  const all = results();
  const env = all.find((r) => r.env)?.env || envFacts();
  return [`TC PHONE BENCH ${new Date().toISOString().slice(0, 16)} | ${all.length} results | pics ${pics?.at || 'none'}`,
    `UA ${env.ua}`, `dpr ${env.dpr} screen ${env.screen} inner ${env.inner} touch ${env.touch} coarse ${+env.coarse} platform ${env.platform} cores ${env.cores}`,
    ...all.slice().reverse().map(line)].join('\n');
}

function card(r) {
  const c = document.createElement('div');
  c.className = 'card' + (r.died ? ' died' : '');
  const b = document.createElement('b'); b.textContent = `Run ${r.id}: ${r.label}`; c.appendChild(b);
  const big = document.createElement('div'); big.className = 'big';
  big.textContent = r.died ? `Tab died after ${r.diedAfter} s` : r.fps ? `${r.fps.avg} fps` : 'No numbers';
  c.appendChild(big);
  const kv = document.createElement('div'); kv.className = 'kv';
  if (r.died) kv.textContent = `The tab died during run ${r.id} (${r.phase}) after ${r.diedAfter} seconds. ${r.route} route, ${r.at?.slice(11, 16)} UTC.`;
  else if (r.fps) kv.textContent = `worst second ${r.fps.worst} · slowest 1% ${r.fps.low1} fps · ${r.fps.over50} frames over 50 ms · ${r.snap?.canvasesShown} canvases ${r.snap?.canvasMpxShown} Mpx · ${r.snap?.dom} nodes · ${r.snap?.animsRunning} running animations · ${r.snap?.scrolllerShown} of ${r.snap?.scrolllerImgs} Scrolller pictures loaded · ${r.snap?.waitingTiles ?? '?'} tiles still waiting · ${r.route} · Low Power ${r.lpm}` + (r.stopped ? ' · stopped by hand' : '') + (r.error ? ' · ' + r.error : '');
  else kv.textContent = r.error || '';
  c.appendChild(kv);
  if (r.per10?.length > 1) { const t = document.createElement('div'); t.className = 'kv'; t.textContent = 'every 10 s: ' + r.per10.join(' · '); c.appendChild(t); }
  if (r.hectic) {
    const t = document.createElement('div'); t.className = 'kv'; t.textContent = r.hectic.levers; c.appendChild(t);
    for (const sg of r.segments || []) { const d = document.createElement('div'); d.className = 'kv seg-line'; d.textContent = `${sg.fps?.avg} fps, worst second ${sg.fps?.worst}, ${sg.fps?.over50} frames over 50 ms, ${sg.secs} s · ${toggleText(sg.state)}`; c.appendChild(d); }
  }
  return c;
}

/* ---- the page ---- */
function render() {
  const env = envFacts();
  $('device').textContent = `${env.screen} at ${env.dpr}x, ${env.touch} touch points, ${env.cores || '?'} cores`;
  const ok = !picsProblem && config;
  $('pics').textContent = !config ? 'Not staged: run the stage script first.' : picsProblem || `Pictures: ${pics.rows.length} Scrolller urls, gathered ${ageText(pics.at)} ago.`;
  $('pics').className = 'line' + (ok ? '' : ' warn');
  const rb = $('routes'); rb.textContent = '';
  for (const [id, r] of Object.entries(ROUTES)) {
    const b = document.createElement('button'); b.type = 'button'; b.textContent = r.label; b.setAttribute('aria-pressed', String(prefs.route === id));
    b.onclick = () => { prefs.route = id; savePrefs(); render(); };
    rb.appendChild(b);
  }
  $('route-note').textContent = ROUTES[prefs.route].note;
  $('robot').checked = !!prefs.robot;
  const rl = $('runs'); rl.textContent = '';
  /* run 0 first: free play from zero, kept between visits; a second entry starts it over (zero.js) */
  let hasZero = false; try { hasZero = localStorage.getItem(ZERO_KEY) != null; } catch { /* private mode */ }
  for (const [fresh, text, note] of [[false, `0. ${ZERO_RUN.label}`, hasZero ? 'continues your game from where you left it' : 'starts a new game'], [true, '0 again. Start from zero over', 'drops the run 0 game and starts a new one']]) {
    if (fresh && !hasZero) continue;
    const b = document.createElement('button'); b.type = 'button'; b.className = 'run'; b.dataset.run = fresh ? '0new' : '0';
    b.textContent = text;
    const s = document.createElement('small'); s.textContent = note + ' · stop it from the small 0 pill'; b.appendChild(s);
    b.disabled = !ok;
    b.onclick = () => { if (!live) playZero(fresh); };
    rl.appendChild(b);
  }
  /* the speedruns: each on its own save slot beside run 0's, each with an "again" */
  for (const def of SPEED_RUNS) {
    let has = false; try { has = localStorage.getItem(def.slot) != null; } catch { /* private mode */ }
    for (const [fresh, text, note] of [[false, `${def.id}. ${def.label}`, has ? 'continues your speedrun' : 'starts a new game'], [true, `${def.id} again. Start this speedrun over`, 'drops this speedrun and starts a new one']]) {
      if (fresh && !has) continue;
      const b = document.createElement('button'); b.type = 'button'; b.className = 'run'; b.dataset.run = def.id + (fresh ? 'new' : '');
      b.textContent = text;
      const s = document.createElement('small'); s.textContent = note + ' · the pill opens Next, x10, x100, All'; b.appendChild(s);
      b.disabled = !ok;
      b.onclick = () => { if (!live) playZero(fresh, def); };
      rl.appendChild(b);
    }
  }
  /* run H: the levers are chosen here, before the start (the game reads them once at load) */
  const hx = $('hectic');
  if (hx) {
    hx.textContent = '';
    const chips = document.createElement('div'); chips.className = 'row seg levers';
    for (const l of HECTIC_LEVERS) {
      const on = prefs.levers?.[l.key] !== false;
      const c = document.createElement('button'); c.type = 'button'; c.dataset.lever = l.key; c.setAttribute('aria-pressed', String(on));
      c.textContent = `${l.label} ${on ? 'on' : 'off'}`;
      c.onclick = () => { prefs.levers = { ...prefs.levers, [l.key]: !on }; savePrefs(); render(); };
      chips.appendChild(c);
    }
    const b = document.createElement('button'); b.type = 'button'; b.className = 'run'; b.dataset.run = 'H';
    b.textContent = `${HECTIC_RUN.id}. ${HECTIC_RUN.label}`;
    const s = document.createElement('small');
    s.textContent = `${ROUTES[prefs.route].label} · ${leverText(prefs.levers)} · about 2 min to build, then runs until Stop (10 min at most)`;
    b.appendChild(s);
    b.disabled = !ok;
    b.onclick = () => { if (!live) runOne({ ...HECTIC_RUN, qs: { ...HECTIC_RUN.qs, ...leverQs(prefs.levers) }, levers: { ...(prefs.levers || {}) } }); };
    hx.append(chips, b);
  }
  for (const def of RUNS) {
    const b = document.createElement('button'); b.type = 'button'; b.className = 'run'; b.dataset.run = def.id;
    b.textContent = `${def.id}. ${def.label}`;
    const s = document.createElement('small');
    const secs = SHORT ? (def.soak ? Math.max(20, SHORT * 3) : SHORT) : def.seconds;
    s.textContent = `${def.route ? ROUTES[def.route].label : ROUTES[prefs.route].label} · about ${Math.round((secs + 40) / 60)} min`;
    b.appendChild(s);
    b.disabled = !ok;
    b.onclick = () => { if (!live) runOne(def); };
    rl.appendChild(b);
  }
  const rs = $('results'); rs.textContent = '';
  for (const r of results()) rs.appendChild(card(r));
}
const ageText = (at) => { const m = Math.round((Date.now() - Date.parse(at)) / 60000); return m < 90 ? m + ' min' : Math.round(m / 6) / 10 + ' h'; };

async function copyAll() {
  const text = textBlock();
  const box = $('copy-box');
  box.hidden = false; box.value = text;
  let ok = false;
  try { if (navigator.clipboard && isSecureContext) { await navigator.clipboard.writeText(text); ok = true; } } catch { ok = false; }
  if (!ok) { try { box.focus(); box.select(); box.setSelectionRange(0, text.length); ok = document.execCommand('copy'); } catch { ok = false; } }
  $('copy-note').textContent = ok ? 'Copied. Paste it to Claude.' : 'Copy did not work here: select the text below and copy it.';
}

async function boot() {
  /* A tab that died mid-run left its breadcrumb: that becomes a result of its own. */
  const c = store.get(CRUMB_KEY, null);
  if (c && c.id) {
    addResult({ id: c.id, label: c.label, route: c.route, edition: [...RUNS, HECTIC_RUN].find((r) => r.id === c.id)?.edition || '?', at: new Date(c.startedAt).toISOString(), died: true, phase: c.phase,
      diedAfter: Math.round(((c.beatAt || c.startedAt) - (c.phase === 'measure' && c.measureFrom ? c.measureFrom : c.startedAt)) / 1000), per10: c.soak || [], trail: c.trail || [], env: envFacts() });
    store.del(CRUMB_KEY);
  }
  try { config = await loadJson('bench.json'); } catch { config = null; }
  /* a run 0 that died mid-play put its save aside: its game is kept and the save goes back (zero.js) */
  zeroRecover(localStorage);
  try {
    pics = await loadJson('pics.json');
    const age = Date.now() - Date.parse(pics.at);
    if (!(age >= 0) || !Array.isArray(pics.rows) || !pics.rows.length) picsProblem = 'The picture list is broken: rerun the stage script (pics).';
    else if (age > PICS_MAX_AGE_MS) picsProblem = `The picture list is ${ageText(pics.at)} old, over 24 hours: rerun the stage script (pics). Runs are off until then.`;
  } catch { picsProblem = 'No picture list here: rerun the stage script (pics).'; }
  /* The Expo room bench is the sibling lane's page (expo.html in this folder); until it lands the button says so. */
  const noExpo = () => { $('expo-note').textContent = 'not here yet'; $('expo-btn').disabled = true; $('expo-link').removeAttribute('href'); };
  fetch('expo.html', { method: 'HEAD', cache: 'no-store' }).then((r) => { if (r.ok) $('expo-note').textContent = 'the 3D room bench'; else noExpo(); }).catch(noExpo);
  $('robot').onchange = (e) => { prefs.robot = e.target.checked; savePrefs(); };
  $('copy').onclick = copyAll;
  $('clear').onclick = () => { if (confirm('Clear every result?')) { store.del(RESULTS_KEY); render(); } };
  $('stop').onclick = () => { if (live) live.stopped = true; };
  $('pill').onclick = () => $('strip').classList.toggle('open');
  $('hide').onclick = () => {
    if ($('strip').classList.contains('pill')) { $('strip').classList.remove('open'); return; }   // run 0: back to the pill
    const s = $('strip'); s.classList.toggle('hidden'); $('hide').textContent = s.classList.contains('hidden') ? 'Show' : 'Hide';
  };
  render();
}
window.__bench = { results, textBlock, get live() { return live; } };
boot();
