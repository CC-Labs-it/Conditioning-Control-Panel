// dev/hectic-perf.mjs - the hectic-run frame probe for the phone beta (2026-11-30, handoff-1130/tc-beta-perf). DEV ONLY.
//
//   node dev/hectic-perf.mjs mid|late|mid-mash|late-mash|worst|worst-mash [switch,switch...]
//
// One headless Chromium, muted, on a temp profile outside the repo, driven over raw CDP (no dependencies), killed by PID.
// Phone profile: 390x844, touch, DPR 3, an iPhone user agent, CPU throttle 4x. It serves the tree itself (no dev/serve.mjs
// needed), builds the run with the game's own doors (?fresh, window.fuzz, the Journey shop bought row by row, as the phone
// bench's "real late run" does), puts real Scrolller pictures in every picture surface through the private capture kit,
// then measures two windows:
//   A (trace)    fps p50/p95 of the rAF gaps, long tasks, and main thread ms per frame the page produced, split into
//                script, style, layout, paint, composite, GC, plus the busy time of the compositor, raster and GPU threads;
//   B (profile)  the CPU profile: top functions with file:line, native calls by caller, ms per unlock scope;
//   S (FORENSIC=1) who forces style and layout (JS stacks), what invalidates style, the costliest selectors.
// Every "ms per frame" is main thread time under the CPU throttle divided by the frames the page produced in the window
// (one rAF each), so a frame that costs more than 16.7 cannot run at 60 and one over 33.3 cannot run at 30.
// and reads the layer tree (count, memory, biggest layers and why) and a census (canvases, loops, videos, filters).
// A switch from dev/hectic-perf-switches.js turns one suspect off in the page (never a game file) for one more trace
// window each, then undoes it: the difference against window A is that suspect's price. `a+b` turns several off at
// once, `scope:<unlock id>` stops one unlock's frame callbacks, timers and tick, `own:<unlock id>` hides everything
// that unlock put on the page, and `hide:<css selector>` hides what matches.
//
// Scenarios: mid = MID_BUYS purchases of the plan (32, about minute 10); late = the plan to its last row before the
// ending; worst = everything granted. "-mash" taps the main button TAPS times a second (8) through real touch input.
// Env: SECS (15) THROTTLE (4) EDITION (full) ROUTE (slides|feed) MID_BUYS (32) TAPS (8) IDLE_TAPS (0) DPR (3) W H
//   QS ("&heat-loopFps=0" and so on, the game's own levers) TOP (30) OUT (json) TRACE (raw trace file) SHOT (png)
//   PROFILE=0 (skip window B) SETTLE (10, seconds after the build) BROWSER (path) PICS_KIT (folder of shim.mjs) PICS=0
//   (ONLY to debug the probe: the owner rule is real Scrolller pictures in every measurement) FORENSIC=1 (window S)
//   PROBE (a page script evaluated before the windows; window.__probeRead() is printed after) FALLBACK (a second web
//   root for files this tree ignores, such as the machine-local lo-fi tracks) UA=android (a Pixel user agent).
// Numbers are relative: Chromium at 4x stands in for an iPhone, it is not WebKit (see the PLAN's "what this cannot tell").
import { spawn, execFileSync } from 'node:child_process';
import { createServer } from 'node:http';
import { readFile, stat } from 'node:fs/promises';
import { writeFileSync, mkdirSync, existsSync, rmSync } from 'node:fs';
import { extname, join, normalize } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { tmpdir } from 'node:os';

const HERE = fileURLToPath(new URL('.', import.meta.url));
const ROOT = join(HERE, '..', '..');
const env = process.env;
const scen = (process.argv[2] || 'late').toLowerCase();
const base = scen.replace(/-mash$/, '');
const mash = /-mash$/.test(scen);
if (!['mid', 'late', 'worst'].includes(base)) { console.error('scenario: mid|late|worst, each with -mash'); process.exit(2); }
const switchNames = (process.argv[3] || env.SW || '').split(',').map((s) => s.trim()).filter(Boolean);
const SECS = Number(env.SECS || 15), THROTTLE = Number(env.THROTTLE || 4), TOP = Number(env.TOP || 30);
const W = Number(env.W || 390), H = Number(env.H || 844), DPR = Number(env.DPR || 3);
const EDITION = env.EDITION === 'small' ? 'small' : 'full';
const MID_BUYS = Number(env.MID_BUYS || 32), TAPS = Number(env.TAPS || 8), IDLE_TAPS = Number(env.IDLE_TAPS || 0);
const SETTLE = Number(env.SETTLE || 10);
const ROUTES = {
  slides: [['f1', 'eyes'], ['f2', 'sweet'], ['f3', 'slides'], ['f4', 'sell'], ['f5', 'trance']],
  feed: [['f1', 'eyes'], ['f2', 'strict'], ['f3', 'scroll'], ['f4', 'sell'], ['f5', 'goon']],
};
const ROUTE = ROUTES[env.ROUTE] ? env.ROUTE : 'slides';
const PICS_KIT = env.PICS_KIT || 'C:/Projects/ccp-trailer/tc-news-ad/rough3/rig/pics';
const FALLBACK = env.FALLBACK || 'C:/wt-tc-live/ConditioningControlPanel/Resources/web';
const UA = env.UA === 'android'
  ? 'Mozilla/5.0 (Linux; Android 14; Pixel 7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/156.0.0.0 Mobile Safari/537.36'
  : 'Mozilla/5.0 (iPhone; CPU iPhone OS 18_1 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.1 Mobile/15E148 Safari/604.1';
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const say = (s) => console.error(new Date().toISOString().slice(11, 19), s);
const r1 = (n) => Math.round(n * 10) / 10, r2 = (n) => Math.round(n * 100) / 100;

/* ---- the static server: the tree first, then the fallback root (machine-local media the tree ignores) ---- */
const TYPES = { '.html': 'text/html; charset=utf-8', '.js': 'text/javascript; charset=utf-8', '.mjs': 'text/javascript; charset=utf-8', '.css': 'text/css; charset=utf-8', '.json': 'application/json', '.png': 'image/png', '.webp': 'image/webp', '.jpg': 'image/jpeg', '.gif': 'image/gif', '.svg': 'image/svg+xml', '.mp3': 'audio/mpeg', '.ogg': 'audio/ogg', '.wav': 'audio/wav', '.mp4': 'video/mp4', '.webm': 'video/webm', '.woff2': 'font/woff2', '.wasm': 'application/wasm', '.glb': 'model/gltf-binary', '.ktx2': 'image/ktx2', '.md': 'text/plain; charset=utf-8' };
const served = { tree: 0, fallback: 0, missing: [] };
async function find(url) {
  for (const [root, kind] of [[ROOT, 'tree'], [FALLBACK, 'fallback']]) {
    if (!root || !existsSync(root)) continue;
    const path = normalize(join(root, url));
    if (!path.startsWith(normalize(root))) continue;
    try { const s = await stat(path); const file = s.isDirectory() ? join(path, 'index.html') : path; const body = await readFile(file); served[kind]++; return { file, body }; } catch { /* next root */ }
  }
  return null;
}
const server = createServer(async (req, res) => {
  const url = decodeURIComponent((req.url || '/').split('?')[0]);
  const hit = await find(url);
  if (!hit) { if (served.missing.length < 40) served.missing.push(url); res.writeHead(404); return res.end('not found'); }
  const type = TYPES[extname(hit.file).toLowerCase()] || 'application/octet-stream';
  const range = /bytes=(\d*)-(\d*)/.exec(req.headers.range || '');
  if (range && (range[1] !== '' || range[2] !== '')) {
    const total = hit.body.length;
    const start = range[1] === '' ? Math.max(0, total - Number(range[2])) : Math.min(Number(range[1]), total - 1);
    const end = range[1] !== '' && range[2] !== '' ? Math.min(total - 1, Number(range[2])) : total - 1;
    res.writeHead(206, { 'content-type': type, 'accept-ranges': 'bytes', 'content-range': `bytes ${start}-${end}/${total}`, 'content-length': end - start + 1 });
    return res.end(hit.body.subarray(start, end + 1));
  }
  res.writeHead(200, { 'content-type': type, 'accept-ranges': 'bytes', 'cache-control': 'max-age=3600' });
  res.end(hit.body);
});
await new Promise((r) => server.listen(Number(env.PORT || 0), '127.0.0.1', r));
const PORT = server.address().port;

/* ---- raw CDP ---- */
async function cdpConnect(wsUrl) {
  const ws = new WebSocket(wsUrl);
  await new Promise((res, rej) => { ws.onopen = res; ws.onerror = () => rej(new Error('cdp socket')); });
  let id = 0; const wait = new Map(), subs = new Set();
  ws.onmessage = (ev) => {
    const m = JSON.parse(ev.data);
    if (m.id && wait.has(m.id)) { const w = wait.get(m.id); wait.delete(m.id); m.error ? w.rej(new Error(m.error.message)) : w.res(m.result); }
    else if (m.method) for (const fn of [...subs]) fn(m);
  };
  return {
    send(method, params = {}, sessionId) { const msg = { id: ++id, method, params }; if (sessionId) msg.sessionId = sessionId; ws.send(JSON.stringify(msg)); return new Promise((res, rej) => wait.set(msg.id, { res, rej })); },
    on(fn) { subs.add(fn); return () => subs.delete(fn); }, close() { try { ws.close(); } catch { /* gone */ } },
  };
}

/* ---- page side ---- */
const BOOT = `(() => { const g = HTMLCanvasElement.prototype.getContext; HTMLCanvasElement.prototype.getContext = function (k, o) { const r = g.call(this, k, o); if (r && !this.__ctxKind) this.__ctxKind = k; return r; };
  try { localStorage.setItem('fuzz:home-tip', '1'); localStorage.setItem('fuzz:phone-notice', '1'); } catch (e) {} })();`;

const PROBE = `(() => { if (window.__hp) return 1; const hp = window.__hp = { gaps: [], last: 0, lt: 0, ltMs: 0, on: false, t0: 0, delays: [] };
  const raf = window.requestAnimationFrame.bind(window);
  const tick = (t) => { if (hp.on && hp.last) hp.gaps.push(t - hp.last); hp.last = t; raf(tick); }; raf(tick);
  try { new PerformanceObserver((l) => { for (const e of l.getEntries()) if (hp.on) { hp.lt++; hp.ltMs += e.duration; } }).observe({ type: 'longtask' }); } catch (e) {}
  hp.hand = 0; document.addEventListener('pointerdown', (e) => { if (e.isTrusted && e.target && e.target.closest && e.target.closest('#btn')) { hp.hand++; if (hp.on) hp.delays.push(performance.now() - e.timeStamp); } }, true);
  hp.start = () => { hp.gaps = []; hp.delays = []; hp.lt = 0; hp.ltMs = 0; hp.last = 0; hp.t0 = performance.now(); hp.on = true; };
  hp.stop = () => { hp.on = false; return { gaps: hp.gaps, lt: hp.lt, ltMs: hp.ltMs, ms: performance.now() - hp.t0, delays: hp.delays }; };
  import('./ui/perf.js').then((m) => { const b = document.getElementById('btn'); hp.btn = () => { const r = m.frameRect(b); /* a point of the button nothing covers (EMI likes to stand on it) */ for (const fy of [0.5, 0.3, 0.7, 0.15, 0.85]) for (const fx of [0.5, 0.3, 0.7, 0.15, 0.85]) { const x = r.x + r.width * fx, y = r.y + r.height * fy; const el = document.elementFromPoint(x, y); if (el && b.contains(el)) return [x, y]; } return [r.x + r.width / 2, r.y + r.height / 2]; }; hp.perf = { lite: m.LITE, caps: m.CAPS, shell: m.PHONE_SHELL, heat: { ...m.HEAT }, budget: { ...m.BUDGET } }; });
  return 1; })()`;

/* The run, bought on its own Journey shop (dev/phone-bench/bench.js realRun): row by row, a fork taken the route's way. */
const BUILD = (route, limit) => `(async () => {
  const f = window.fuzz, e = f.engine, want = Object.fromEntries(${JSON.stringify(route)}), out = { bought: 0, forks: [], stop: null, rest: 0 };
  const nap = (ms) => new Promise((r) => setTimeout(r, ms));
  for (let n = 0; n < 500; n++) {
    if (out.bought >= ${limit}) { out.stop = 'limit'; break; }
    const sh = e.shop(8);
    let goal = sh.goal;
    if (goal && goal.kind === 'fork') goal = (sh.rows || []).find((it) => it.kind !== 'fork' && it.kind !== 'end') || goal;
    if (!goal) { out.stop = 'empty'; break; }
    if (goal.kind === 'end') { out.stop = 'end ' + goal.id; break; }
    f.add(e.price(goal.id) + 10);
    if (goal.kind === 'fork') {
      const lanes = Object.keys(f.forks[goal.id]?.opts || {});
      const r = f.pick(goal.id, lanes.includes(want[goal.id]) ? want[goal.id] : lanes[0]);
      out.forks.push(goal.id); if (!r || !r.ok) { out.stop = 'fork ' + goal.id; break; }
    } else {
      const r = f.buy(goal.id, goal.options && goal.options[0] && goal.options[0][0]);
      if (!r || !r.ok) { out.stop = 'buy ' + goal.id; break; }
      out.bought++;
    }
    if (n % 4 === 0) await nap(60);
  }
  if (out.stop === 'empty' && ${limit} > 9999) {   // rows the shop stopped offering are granted in plan order, as the bench does
    const J = await import('./sim/journey.js'), E = await import('./sim/economy.js'), st = f.state;
    for (const x of J.buildPlan(st.picks, undefined, 1, E.fateOf(st), E.runEdition(st))) {
      if (x.item.kind !== 'item' || x.rank || x.item.options || E.count(st, x.item.id) >= x.occurrence) continue;
      try { const g = f.grant(x.item.id); if (g && g.length) out.rest++; } catch (e) {}
      await nap(30);
    }
  }
  out.owned = Object.keys(f.state.owned).length; out.route = { ...f.state.picks }; out.clock = Math.round(f.state.clock || 0);
  return out; })()`;

/* The worst case: every row granted in catalog order on the route (the heat profile's LATE). */
const GRANT_ALL = (route) => `(async () => {
  const f = window.fuzz, out = { granted: 0 }, picks = ${JSON.stringify(route)};
  for (const [k, v] of picks) if (!f.state.picks[k]) f.state.picks[k] = v;
  for (const [k, v] of picks) { try { f.add(1e15); f.pick(k, v); } catch (e) {} }
  const items = f.items.filter((i) => i.kind === 'item' && !/^go_|hive|onemore/.test(i.id));
  for (let i = 0; i < items.length; i++) { if (f.state.owned[items[i].id]) continue; try { const g = f.grant(items[i].id); if (g && g.length) out.granted++; } catch (e) {} if (i % 10 === 0) await new Promise((r) => setTimeout(r, 50)); }
  out.owned = Object.keys(f.state.owned).length; out.route = { ...f.state.picks };
  return out; })()`;

/* Cards the build opens are answered the way a player moving on would: the last button of the top card. */
const CLEAR = `(() => { const b = [...document.querySelectorAll('#cards .backdrop:not(.corner) .card-buttons button, .tc [data-pick=none], .tc [data-accept]')].filter((x) => !x.disabled).pop(); if (b) { b.click(); return 1; } return 0; })()`;

const CENSUS = `(() => { const vis = (e) => { const r = e.getBoundingClientRect(); const s = getComputedStyle(e); return r.width > 0 && r.height > 0 && s.display !== 'none' && s.visibility !== 'hidden' && r.bottom > 0 && r.right > 0 && r.top < innerHeight && r.left < innerWidth; };
  const name = (t) => !t ? '?' : (t.id ? '#' + t.id : (String(t.className && t.className.baseVal !== undefined ? t.className.baseVal : t.className).split(' ')[0] || t.tagName.toLowerCase()));
  const own = (t) => { const o = t && t.closest && t.closest('[data-fz-owner]'); return o ? o.getAttribute('data-fz-owner') + ':' : ''; };
  const anims = document.getAnimations(); const running = anims.filter((a) => a.playState === 'running');
  const by = {}; let endless = 0, seen = 0;
  for (const a of running) { const t = a.effect && a.effect.target; const inf = a.effect && a.effect.getComputedTiming().iterations === Infinity; if (inf) endless++; const v = t && vis(t); if (v) seen++; const k = (a.animationName || 'waapi') + ' @' + own(t) + name(t) + (inf ? ' loop' : '') + (v ? '' : ' unseen'); by[k] = (by[k] || 0) + 1; }
  let filt = 0, bdf = 0, wc = 0, blend = 0, mask = 0, fixed = 0; const filtTop = {};
  for (const el of document.querySelectorAll('*')) { const s = getComputedStyle(el); if (s.display === 'none') continue;
    if (s.filter !== 'none') { filt++; const k = own(el) + name(el) + ' ' + s.filter.slice(0, 40); filtTop[k] = (filtTop[k] || 0) + 1; }
    if ((s.backdropFilter && s.backdropFilter !== 'none') || (s.webkitBackdropFilter && s.webkitBackdropFilter !== 'none')) { bdf++; const k = own(el) + name(el) + ' backdrop ' + (s.backdropFilter || s.webkitBackdropFilter).slice(0, 30); filtTop[k] = (filtTop[k] || 0) + 1; }
    if (s.willChange !== 'auto') wc++; if (s.mixBlendMode !== 'normal') blend++; if (s.maskImage && s.maskImage !== 'none') mask++; if (s.position === 'fixed') fixed++; }
  const cs = [...document.querySelectorAll('canvas')];
  const vids = [...document.querySelectorAll('video')], auds = [...document.querySelectorAll('audio')];
  const st = window.fuzz && window.fuzz.state;
  return { dom: document.getElementsByTagName('*').length, heapMB: performance.memory ? +(performance.memory.usedJSHeapSize / 1048576).toFixed(1) : null,
    owned: st ? Object.keys(st.owned || {}).length : -1, scopes: window.fuzz ? window.fuzz.engine.scopes.size : -1, paused: window.fuzz ? !!window.fuzz.engine.paused : null, ended: st ? !!st.ended : null,
    cards: document.querySelectorAll('#cards .backdrop').length,
    canvases: cs.map((c) => ({ id: own(c) + name(c), w: c.width, h: c.height, mpx: +(c.width * c.height / 1e6).toFixed(2), vis: vis(c), ctx: c.__ctxKind || '', seatOff: c.hasAttribute('data-seat-off') })).sort((a, b) => b.mpx - a.mpx).slice(0, 24),
    canvasCount: cs.length, canvasMpxVisible: +cs.filter(vis).reduce((s, c) => s + c.width * c.height / 1e6, 0).toFixed(2),
    animations: anims.length, running: running.length, endless, runningSeen: seen, topAnims: Object.entries(by).sort((a, b) => b[1] - a[1]).slice(0, 30),
    videos: vids.map((v) => ({ playing: !v.paused, w: v.videoWidth, h: v.videoHeight, vis: vis(v), own: own(v) + name(v) })), audioPlaying: auds.filter((a) => !a.paused).length,
    imgs: document.querySelectorAll('img').length, scrolllerImgs: [...document.querySelectorAll('img')].filter((i) => /scrolller/.test(i.currentSrc || i.src)).length,
    filterEls: filt, backdropEls: bdf, willChangeEls: wc, blendEls: blend, maskEls: mask, fixedEls: fixed, filterTop: Object.entries(filtTop).sort((a, b) => b[1] - a[1]).slice(0, 16),
    bigBoxes: [...document.querySelectorAll('body *')].map((el) => { const w = el.offsetWidth || 0, h = el.offsetHeight || 0; return { el, w, h, a: w * h }; }).filter((x) => x.a >= innerWidth * innerHeight * 0.9).map((x) => { const s = getComputedStyle(x.el); if (s.display === 'none' || s.visibility === 'hidden') return null; const an = x.el.getAnimations().filter((a) => a.playState === 'running').map((a) => (a.animationName || 'waapi') + ':' + (a.effect.getKeyframes().map((k) => Object.keys(k).filter((p) => !['offset', 'easing', 'composite', 'computedOffset'].includes(p)).join('+'))[0] || ''));
      return { who: own(x.el) + x.el.tagName.toLowerCase() + (x.el.id ? '#' + x.el.id : '') + (typeof x.el.className === 'string' && x.el.className ? '.' + x.el.className.split(' ').slice(0, 2).join('.') : ''), size: x.w + 'x' + x.h, opacity: s.opacity, blend: s.mixBlendMode, filter: s.filter === 'none' ? '' : s.filter.slice(0, 30), willChange: s.willChange === 'auto' ? '' : s.willChange, bg: s.backgroundImage === 'none' ? '' : s.backgroundImage.slice(0, 40), anim: an.join(' ') }; }).filter(Boolean).slice(0, 40),
    phoneStates: [...document.querySelectorAll('.dk[data-phone-state]')].map((d) => (d.getAttribute('data-fz-owner') || d.id || '?') + '=' + d.dataset.phoneState) }; })()`;

/* ms per unlock scope: every frame callback, timer and tick of every mounted unlock, timed (dev/phone-perf-scopes.js). */
const SCOPES_ON = `(() => { const acc = window.__scopeAcc = {};
  const wrap = (id, fn, kind) => function (...a) { const t = performance.now(); try { return fn.apply(this, a); } finally { const k = id + ':' + kind; acc[k] = (acc[k] || 0) + performance.now() - t; } };
  let n = 0;
  for (const [id, s] of window.fuzz.engine.scopes) { try {
    const fr = [...s.frames]; s.frames.clear(); fr.forEach((f) => s.frames.add(wrap(id, f, 'frame')));
    for (const t of s.timers) t.fn = wrap(id, t.fn, 'timer');
    if (s.ret && s.ret.tick) s.ret.tick = wrap(id, s.ret.tick, 'tick'); n++; } catch (e) {} }
  return n; })()`;
const SCOPES_READ = `Object.entries(window.__scopeAcc || {}).sort((a, b) => b[1] - a[1]).slice(0, 40)`;

/* ---- trace reading ---- */
const BUCKET = (() => {
  const m = new Map();
  const put = (b, names) => names.forEach((n) => m.set(n, b));
  put('script', ['FunctionCall', 'EvaluateScript', 'v8.run', 'v8.callFunction', 'v8.compile', 'v8.compileModule', 'v8.evaluateModule', 'TimerFire', 'FireAnimationFrame', 'EventDispatch', 'RunMicrotasks', 'FireIdleCallback', 'v8.callModuleMethod', 'V8.Execute', 'ProfileCall', 'XHRReadyStateChange', 'XHRLoad', 'v8.parseOnBackground', 'v8.produceCache', 'V8.DeoptimizeCode', 'v8.wasm.compiledModule', 'IntersectionObserverController::computeIntersections', 'ResizeObserverController::DeliverObservations', 'PageAnimator::serviceScriptedAnimations', 'Animation', 'WebSocketReceive']);
  put('style', ['UpdateLayoutTree', 'RecalculateStyles', 'Document::updateStyle', 'ParseAuthorStyleSheet', 'Document::recalcStyle', 'Document::rebuildLayoutTree', 'StyleEngine::UpdateActiveStyle', 'InvalidationSet', 'UpdateStyle', 'CSSParserImpl::parseStyleSheet']);
  put('layout', ['Layout', 'UpdateLayout', 'LocalFrameView::layout', 'LocalFrameView::performLayout', 'LocalFrameView::performPostLayoutTasks', 'FrameView::performLayout', 'LayoutShift', 'HitTest', 'LocalFrameView::UpdateViewportIntersectionsForSubtree', 'IntersectionObservation::ComputeIntersection']);
  put('paint', ['Paint', 'PrePaint', 'PaintImage', 'LocalFrameView::RunPaintLifecyclePhase', 'LocalFrameView::RunPrePaintLifecyclePhase', 'PaintController::CommitNewDisplayItems', 'CullRect', 'UpdateLayerTree', 'PaintLayer::UpdateDescendantDependentFlags', 'LocalFrameView::paintTree']);
  put('composite', ['Layerize', 'Commit', 'CompositeLayers', 'UpdateLayer', 'PaintArtifactCompositor::Update', 'LayerTreeHost::UpdateLayers', 'ProxyMain::BeginMainFrame::commit', 'ProxyMain::BeginMainFrame', 'LayerTreeHost::DoUpdateLayers', 'LocalFrameView::RunCompositingInputsLifecyclePhase', 'LocalFrameView::UpdateAllLifecyclePhases', 'LocalFrameView::updateStyleAndLayoutIfNeededRecursive', 'cc::CommitState', 'LayerTreeHostInProcess::DoUpdateLayers', 'RenderWidget::DidCommitCompositorFrame', 'LayerTreeHost::WillCommit', 'LayerTreeHost::ActivateCommitState', 'ProxyMain::SetNeedsCommit', 'Animate', 'LayerTreeHost::AnimateLayers', 'DocumentAnimations::UpdateAnimations', 'PaintArtifactCompositor::Layerize', 'PaintArtifactCompositor::UpdateRepaintedLayers', 'LocalFrameView::RunStyleAndLayoutLifecyclePhases']);
  put('gc', ['MinorGC', 'MajorGC', 'V8.GCScavenger', 'V8.GCCompactor', 'V8.GCIncrementalMarking', 'V8.GCFinalizeMC', 'V8.GCIncrementalMarkingStart', 'V8.GCIncrementalMarkingFinalize', 'BlinkGC.AtomicPhase', 'BlinkGC.CompleteSweep', 'BlinkGC.LazySweepInIdle', 'V8.GC_SCAVENGER', 'V8.GC_MARK_COMPACTOR', 'V8.GC_MC_INCREMENTAL', 'V8.GC_HEAP_EXTERNAL_PROLOGUE', 'CppGC.IncrementalSweep', 'ThreadState::performIdleLazySweep', 'V8.GC_MC_INCREMENTAL_START', 'V8.GC_MINOR_MS', 'V8.GC_TIME_TO_SAFEPOINT', 'V8.GCDeoptMarkedAllocationSites', 'V8.GC_SCAVENGER_SCAVENGE', 'V8.GC_MC_BACKGROUND_MARKING', 'V8.GC_MC_INCREMENTAL_SWEEPING', 'BlinkGC.IncrementalMarkingStep', 'V8.GC_HEAP_EMBEDDER_TRACING_EPILOGUE']);
  put('image', ['Decode Image', 'ImageDecodeTask', 'Decode LazyPixelRef', 'Draw LazyPixelRef', 'ImageUploadTask', 'Resize Image', 'DecodedDataDocumentParser::AppendBytes', 'ImageFrameGenerator::decode', 'GpuImageDecodeCache::DecodeImage', 'GpuImageDecodeCache::UploadImage']);
  return m;
})();
const bucketOf = (name) => BUCKET.get(name) || (/^V8\.GC|^BlinkGC|^CppGC|GC$/.test(name) ? 'gc' : /^v8\.|^V8\./.test(name) ? 'script' : 'other');

function readTrace(events, seconds) {
  { let lo = Infinity, hi = 0; for (const e of events) { if (e.ph !== 'X' || !e.ts) continue; if (e.ts < lo) lo = e.ts; if (e.ts + (e.dur || 0) > hi) hi = e.ts + (e.dur || 0); } if (hi > lo) seconds = (hi - lo) / 1e6; }
  const tn = new Map(), pn = new Map();
  for (const e of events) { if (e.ph !== 'M') continue; if (e.name === 'thread_name') tn.set(e.pid + ':' + e.tid, e.args.name); else if (e.name === 'process_name') pn.set(e.pid, e.args.name); }
  const by = new Map();
  for (const e of events) { if (e.ph !== 'X' || !(e.dur > 0)) continue; const k = e.pid + ':' + e.tid; let a = by.get(k); if (!a) by.set(k, a = []); a.push(e); }
  // the page's renderer: the CrRendererMain with the most script events
  let mainKey = null, most = -1;
  for (const [k, a] of by) { if (tn.get(k) !== 'CrRendererMain') continue; let n = 0; for (const e of a) if (e.name === 'FunctionCall' || e.name === 'FireAnimationFrame') n++; if (n > most) { most = n; mainKey = k; } }
  const rpid = mainKey ? Number(mainKey.split(':')[0]) : -1;
  const threads = {};
  let main = null;
  for (const [k, a] of by) {
    a.sort((x, y) => x.ts - y.ts || y.dur - x.dur);
    const self = new Map(); const stack = []; let busy = 0;
    for (const e of a) {
      while (stack.length && stack[stack.length - 1].end <= e.ts) stack.pop();
      if (stack.length) { const p = stack[stack.length - 1]; self.set(p.name, self.get(p.name) - Math.min(e.dur, p.end - e.ts)); } else busy += e.dur;
      self.set(e.name, (self.get(e.name) || 0) + e.dur);
      stack.push({ name: e.name, end: e.ts + e.dur });
    }
    const pid = Number(k.split(':')[0]);
    const proc = pn.get(pid) || String(pid), th = tn.get(k) || k;
    const label = (pid === rpid ? 'page' : proc) + '/' + th.replace(/\d+$/, '').replace(/[/_]$/, '');
    const t = threads[label] || (threads[label] = { busy: 0, self: new Map() });
    t.busy += busy / 1000;
    for (const [n, v] of self) t.self.set(n, (t.self.get(n) || 0) + v / 1000);
    if (k === mainKey) main = { busy: busy / 1000, self };
  }
  const out = { traceSeconds: r1(seconds), mainBusyMsPerS: 0, buckets: {}, topEvents: [], threads: {}, frames: {} };
  if (main) {
    out.mainBusyMsPerS = r1(main.busy / seconds);
    const b = { script: 0, style: 0, layout: 0, paint: 0, composite: 0, gc: 0, image: 0, other: 0 };
    const ev = [];
    for (const [n, v] of main.self) { const ms = v / 1000; b[bucketOf(n)] += ms; ev.push([n, ms]); }
    out.bucketMs = b;
    out.topEvents = ev.sort((x, y) => y[1] - x[1]).slice(0, 28).map(([n, ms]) => [n, bucketOf(n), r1(ms / seconds)]);
  }
  for (const [label, t] of Object.entries(threads)) {
    if (t.busy / seconds < 3 || /VSync/.test(label)) continue;   // a vsync thread only waits
    const top = [...t.self].sort((x, y) => y[1] - x[1]).slice(0, 5).map(([n, ms]) => n + '=' + r1(ms / seconds));
    out.threads[label] = { busyMsPerS: r1(t.busy / seconds), top };
  }
  // what reached the screen, and how the main thread kept up
  const count = (name) => { let n = 0; for (const e of events) if (e.name === name && (e.ph === 'X' || e.ph === 'I' || e.ph === 'i' || e.ph === 'b' || e.ph === 'B')) n++; return n; };
  const mf = count('BeginMainThreadFrame') || 1;
  // style passes by size: a pass over 400 elements is a whole-page restyle (a root custom property, a body class, a :has anchor)
  const sp = { small: { n: 0, ms: 0, els: 0 }, mid: { n: 0, ms: 0, els: 0 }, page: { n: 0, ms: 0, els: 0 } };
  for (const e of events) { if (e.ph !== 'X' || e.name !== 'UpdateLayoutTree') continue; const n = e.args?.elementCount || 0; const k = n > 400 ? 'page' : n > 60 ? 'mid' : 'small'; sp[k].n++; sp[k].ms += e.dur / 1000; sp[k].els += n; }
  out.stylePasses = Object.fromEntries(Object.entries(sp).map(([k, v]) => [k, { perFrame: r2(v.n / mf), msPerFrame: r2(v.ms / mf), elsPerPass: v.n ? Math.round(v.els / v.n) : 0, msPerPass: v.n ? r1(v.ms / v.n) : 0 }]));
  out.msPerMainFrame = main ? r1(main.busy / mf) : 0;
  for (const k of Object.keys(out.bucketMs || {})) out.buckets[k] = { msPerS: r1(out.bucketMs[k] / seconds), msPerFrame: r2(out.bucketMs[k] / mf) };
  delete out.bucketMs;
  out.frames = { beginMainFrame: r1(count('BeginMainThreadFrame') / seconds), drawFrame: r1(count('DrawFrame') / seconds), commits: r1(count('Commit') / seconds), dropped: r1(count('DroppedFrame') / seconds),
    rasterTasks: r1(count('RasterTask') / seconds), imageDecodes: r1((count('Decode Image') + count('ImageDecodeTask')) / seconds), paints: r1(count('Paint') / seconds), layerizes: r1(count('Layerize') / seconds), styleRecalcs: r1(count('UpdateLayoutTree') / seconds), layouts: r1(count('Layout') / seconds) };
  return out;
}

/* Window S: who forces style and layout (the JS stack of every forced pass), what invalidates style, and which selectors
   cost the most to match. All per main frame. */
function readForensic(events, seconds, frames) {
  const f = Math.max(1, frames);
  const short = (u) => String(u || '').replace(/^https?:\/\/[^/]+\//, '').replace(/\?.*$/, '');
  const who = (st) => { if (!st || !st.length) return '(frame lifecycle, not forced)'; const g = st.find((x) => /^https?:/.test(x.url || '')) || st[0]; return `${g.functionName || '(anon)'} ${short(g.url)}:${(g.lineNumber || 0) + 1}`; };
  const add = (m, k, o) => { const c = m.get(k) || { n: 0, ms: 0, els: 0 }; c.n += o.n || 0; c.ms += o.ms || 0; c.els += o.els || 0; m.set(k, c); };
  const style = new Map(), layout = new Map(), inval = new Map(), sched = new Map(), sel = new Map();
  let recalcs = 0, els = 0, layouts = 0, dirty = 0;
  for (const e of events) {
    if (e.ph === 'X' && e.name === 'UpdateLayoutTree') { recalcs++; const n = e.args?.elementCount || 0; els += n; add(style, who(e.args?.beginData?.stackTrace), { n: 1, ms: e.dur / 1000, els: n }); }
    else if (e.ph === 'X' && e.name === 'Layout') { layouts++; const d = e.args?.beginData || {}; dirty += d.dirtyObjects || 0; add(layout, who(d.stackTrace), { n: 1, ms: e.dur / 1000, els: d.dirtyObjects || 0 }); }
    else if (e.name === 'StyleRecalcInvalidationTracking') { const d = e.args?.data || {}; add(inval, `${d.reason || '?'}${d.extraData ? ' (' + d.extraData + ')' : ''} on ${d.nodeName || '?'}${d.subtree ? ' +subtree' : ''} <- ${who(d.stackTrace)}`, { n: 1 }); }
    else if (e.name === 'ScheduleStyleInvalidationTracking') { const d = e.args?.data || {}; const what = d.changedClass ? '.' + d.changedClass : d.changedId ? '#' + d.changedId : d.changedAttribute ? '[' + d.changedAttribute + ']' : d.changedPseudo ? ':' + d.changedPseudo : (d.invalidationSet || '?'); add(sched, `${what} on ${d.nodeName || '?'}`, { n: 1 }); }
    else if (e.name === 'SelectorStats') { for (const t of e.args?.selector_stats?.selector_timings || []) { const c = sel.get(t.selector) || { us: 0, attempts: 0, matches: 0, reject: 0 }; c.us += t['elapsed (us)'] || 0; c.attempts += t.match_attempts || 0; c.matches += t.match_count || 0; c.reject += t.fast_reject_count || 0; sel.set(t.selector, c); } }
  }
  const top = (m, n) => [...m].sort((a, b) => (b[1].ms - a[1].ms) || (b[1].n - a[1].n)).slice(0, n).map(([k, v]) => ({ perFrame: r2(v.n / f), msPerFrame: r2(v.ms / f), elsPerFrame: r1(v.els / f), what: k }));
  return { recalcsPerFrame: r2(recalcs / f), elementsRestyledPerFrame: r1(els / f), layoutsPerFrame: r2(layouts / f), dirtyObjectsPerFrame: r1(dirty / f),
    styleBy: top(style, 22), layoutBy: top(layout, 16), invalidatedBy: top(inval, 30), scheduledBy: top(sched, 20),
    selectors: [...sel].sort((a, b) => b[1].us - a[1].us).slice(0, 25).map(([k, v]) => ({ msPerFrame: r2(v.us / 1000 / f), attemptsPerFrame: Math.round(v.attempts / f), matchesPerFrame: Math.round(v.matches / f), selector: k.slice(0, 150) })) };
}

function readProfile(prof, seconds, top, frames) {
  const byId = new Map(prof.nodes.map((n) => [n.id, n]));
  const parent = new Map(); for (const n of prof.nodes) for (const c of (n.children || [])) parent.set(c, n);
  const short = (u) => u.replace(/^https?:\/\/[^/]+\//, '').replace(/\?.*$/, '');
  const key = (n) => `${n.callFrame.functionName || '(anon)'} ${short(n.callFrame.url) || '(native)'}:${n.callFrame.lineNumber + 1}`;
  const self = new Map(), byFile = new Map(), natives = new Map(), incl = new Map();
  let total = 0;
  for (let i = 0; i < prof.samples.length; i++) {
    const n = byId.get(prof.samples[i]); const dt = (prof.timeDeltas[i] || 0) / 1000; const cf = n.callFrame;
    if (cf.functionName === '(idle)' || cf.functionName === '(program)' || cf.functionName === '(root)') continue;
    total += dt;
    self.set(key(n), (self.get(key(n)) || 0) + dt);
    const file = short(cf.url) || (cf.functionName === '(garbage collector)' ? '(gc)' : '(native)');
    byFile.set(file, (byFile.get(file) || 0) + dt);
    // inclusive time per game function (each function once per stack), and the first game frame above a native
    const seen = new Set(); let p = n, owner = null;
    while (p) { if (/^https?:/.test(p.callFrame.url || '')) { const k = key(p); if (!owner) owner = k; if (!seen.has(k)) { seen.add(k); incl.set(k, (incl.get(k) || 0) + dt); } } p = parent.get(p.id); }
    if (!cf.url && cf.functionName !== '(garbage collector)') { const k = `${cf.functionName} <- ${owner || '?'}`; natives.set(k, (natives.get(k) || 0) + dt); }
  }
  const pf = (ms) => r2(ms / Math.max(1, frames));
  const fmt = (m, n) => [...m].sort((a, b) => b[1] - a[1]).slice(0, n).map(([k, ms]) => ({ msPerFrame: pf(ms), msPerS: r1(ms / seconds), what: k }));
  return { scriptMsPerS: r1(total / seconds), scriptMsPerFrame: pf(total), topSelf: fmt(self, top), topInclusive: fmt(incl, top), nativesByCaller: fmt(natives, top), byFile: fmt(byFile, 25) };
}

function frameStats(gaps, seconds) {
  const g = gaps.slice(1); const s = [...g].sort((a, b) => a - b);
  const pct = (p) => (s.length ? r1(s[Math.min(s.length - 1, Math.floor(s.length * p))]) : 0);
  return { fps: r1(g.length / seconds), p50: pct(0.5), p95: pct(0.95), p99: pct(0.99), max: pct(1), over34: g.filter((x) => x > 34).length, over50: g.filter((x) => x > 50).length, over100: g.filter((x) => x > 100).length };
}

/* ---- the run ---- */
const BROWSER = env.BROWSER || ['C:/Program Files/Google/Chrome/Application/chrome.exe', 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe', '/usr/bin/google-chrome', '/Applications/Google Chrome.app/Contents/MacOS/Google Chrome'].find((p) => existsSync(p));
if (!BROWSER) { console.error('no Chromium found: set BROWSER'); process.exit(2); }
const profile = join(tmpdir(), 'tc-hectic-' + process.pid + '-' + Date.now());
mkdirSync(profile, { recursive: true });
const DBG = 9400 + Math.floor(Math.random() * 400);
const flags = ['--headless=new', '--mute-audio', '--remote-debugging-port=' + DBG, '--user-data-dir=' + profile, `--window-size=${W},${H}`,
  '--no-first-run', '--no-default-browser-check', '--autoplay-policy=no-user-gesture-required', '--hide-scrollbars', '--disable-extensions', '--disable-sync',
  '--disable-component-update', '--disable-background-networking', '--enable-precise-memory-info', '--host-resolver-rules=MAP * ~NOTFOUND , EXCLUDE 127.0.0.1',
  '--disable-features=Translate,MediaRouter,OptimizationHints,EdgeCollections', 'about:blank'];
const child = spawn(BROWSER, flags, { stdio: 'ignore' });
say(`browser pid ${child.pid}, port ${PORT}, scenario ${scen}, edition ${EDITION}, route ${ROUTE}`);
const result = { scenario: scen, edition: EDITION, route: ROUTE, seconds: SECS, throttle: THROTTLE, dpr: DPR, viewport: [W, H], at: new Date().toISOString(), qs: env.QS || '' };
let c = null, exit = 0;
try {
  let ver = null;
  for (let i = 0; i < 200 && !ver; i++) { try { ver = await (await fetch('http://127.0.0.1:' + DBG + '/json/version')).json(); } catch { await sleep(150); } }
  if (!ver) throw new Error('the browser never opened its debug port');
  c = await cdpConnect(ver.webSocketDebuggerUrl);
  result.browser = ver.Browser;
  try { const gi = await c.send('SystemInfo.getInfo'); result.gpu = (gi.gpu.devices[0]?.deviceString || '') + ' | ' + (gi.gpu.auxAttributes?.glRenderer || ''); } catch { result.gpu = '?'; }
  const { targetId } = await c.send('Target.createTarget', { url: 'about:blank' });
  const { sessionId: sid } = await c.send('Target.attachToTarget', { targetId, flatten: true });
  const errors = [];
  c.on((m) => { if (m.sessionId === sid && m.method === 'Runtime.exceptionThrown') errors.push((m.params.exceptionDetails.exception?.description || m.params.exceptionDetails.text || '').slice(0, 240)); });
  const ev = async (expr) => { const r = await c.send('Runtime.evaluate', { expression: expr, awaitPromise: true, returnByValue: true }, sid); if (r.exceptionDetails) throw new Error(expr.slice(0, 70) + ' -> ' + (r.exceptionDetails.exception?.description || r.exceptionDetails.text)); return r.result.value; };
  await c.send('Runtime.enable', {}, sid); await c.send('Page.enable', {}, sid); await c.send('Performance.enable', { timeDomain: 'timeTicks' }, sid);
  await c.send('Emulation.setDeviceMetricsOverride', { width: W, height: H, deviceScaleFactor: DPR, mobile: true, screenWidth: W, screenHeight: H }, sid);
  await c.send('Emulation.setTouchEmulationEnabled', { enabled: true, maxTouchPoints: 5 }, sid);
  await c.send('Emulation.setUserAgentOverride', { userAgent: UA, platform: env.UA === 'android' ? 'Linux armv81' : 'iPhone' }, sid);
  await c.send('Emulation.setFocusEmulationEnabled', { enabled: true }, sid);
  await c.send('Page.addScriptToEvaluateOnNewDocument', { source: BOOT }, sid);
  if (env.PICS === '0') { say('PICS=0: NO REAL PICTURES. A debug run of the probe only, never a measurement to report.'); result.pics = null; }
  else {
    const kit = join(PICS_KIT, 'shim.mjs');
    if (!existsSync(kit)) throw new Error('the picture kit is not at ' + kit + ' (set PICS_KIT). Real Scrolller pictures are part of the measurement.');
    const shim = await import(pathToFileURL(kit).href);
    result.pics = await shim.installPics(c, sid, { edition: EDITION });
    result.picsStateExpr = shim.PICS_STATE;
  }
  const url = `http://127.0.0.1:${PORT}/fuzz/index.html?fresh=1&edition=${EDITION}${env.QS || ''}`;
  result.url = url;
  await c.send('Page.navigate', { url }, sid);
  for (let i = 0; i < 300 && !(await ev('!!(window.fuzz && window.fuzz.tips)').catch(() => false)); i++) await sleep(100);
  if (!(await ev('!!window.fuzz'))) throw new Error('the game never published window.fuzz');
  await sleep(2000);
  await ev(PROBE); await sleep(300);
  result.perf = await ev('window.__hp.perf');
  say('game up ' + JSON.stringify({ lite: result.perf?.lite, shell: result.perf?.shell, loopFps: result.perf?.heat?.loopFps }));

  const clear = async (rounds = 12) => { let n = 0; for (let i = 0; i < rounds; i++) { const did = await ev(CLEAR).catch(() => 0); if (!did) break; n++; await sleep(350); } return n; };
  const route = ROUTES[ROUTE];
  if (base === 'worst') { result.build = await ev(GRANT_ALL(route)); }
  else {
    result.build = await ev(BUILD(route, base === 'mid' ? MID_BUYS : 100000));
    if (base === 'late' && result.build.stop === 'fork f1') throw new Error('the plan stopped at the first fork');
  }
  result.cardsCleared = await clear();
  if (ROUTE === 'feed') await ev(`(() => { try { window.fuzz.engine.scopes.get('d_scroll')?.ret?.show?.(); } catch (e) {} })()`);
  say('built ' + JSON.stringify(result.build));
  await sleep(SETTLE * 1000);
  result.cardsCleared += await clear();
  await ev(`document.getElementById('home-tip')?.click()`).catch(() => {});   // the one-time iPhone tip, tapped away as a player does
  if (result.picsStateExpr) { for (let i = 0; i < 80 && !(await ev('window.__pics.ready(0)').catch(() => true)); i++) await sleep(100); result.picsState = await ev(result.picsStateExpr).catch(() => null); delete result.picsStateExpr; }
  await c.send('Emulation.setCPUThrottlingRate', { rate: THROTTLE }, sid);
  await sleep(2500);

  /* Real touch input (trusted events through the browser's own hit test). The page is too busy to be asked where the
     button is before every tap, so its place is read twice a second and the taps are sent without waiting for it. */
  if (env.PROBE) { const { readFileSync } = await import('node:fs'); result.probeInstall = await ev(readFileSync(env.PROBE, 'utf8')).catch((e) => 'ERR ' + e.message); await sleep(500); }
  let tapping = 0, tapsSent = 0, at = null;
  const quiet = (p) => { p.catch(() => {}); };
  const tapLoop = async () => {
    const every = 1000 / tapping;
    const aim = async () => { while (tapping > 0) { try { at = await ev('window.__hp.btn()'); } catch { /* busy */ } await sleep(500); } };
    const aiming = aim();
    while (tapping > 0) {
      const t0 = Date.now();
      if (at) { quiet(c.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: [{ x: at[0], y: at[1], id: 1 }] }, sid)); await sleep(40); quiet(c.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] }, sid)); tapsSent++; }
      await sleep(Math.max(5, every - (Date.now() - t0)));
    }
    await aiming;
  };
  const perSecond = mash ? TAPS : IDLE_TAPS;

  async function window_(name, { trace = true, profile: prof = false, forensic = false } = {}) {
    const events = []; let done = null;
    const fin = new Promise((r) => { done = r; });
    const off = c.on((m) => { if (m.method === 'Tracing.dataCollected') events.push(...m.params.value); else if (m.method === 'Tracing.tracingComplete') done(); });
    if (prof) { await ev(SCOPES_ON).catch(() => 0); await c.send('Profiler.enable', {}, sid); await c.send('Profiler.setSamplingInterval', { interval: 400 }, sid); await c.send('Profiler.start', {}, sid); }
    if (forensic) await c.send('Tracing.start', { traceConfig: { recordMode: 'recordAsMuchAsPossible', includedCategories: ['devtools.timeline', 'disabled-by-default-devtools.timeline', 'disabled-by-default-devtools.timeline.stack', 'disabled-by-default-devtools.timeline.invalidationTracking', 'disabled-by-default-blink.debug', '__metadata'] }, transferMode: 'ReportEvents' });
    else if (trace) await c.send('Tracing.start', { traceConfig: { recordMode: 'recordAsMuchAsPossible', includedCategories: ['toplevel', 'devtools.timeline', 'disabled-by-default-devtools.timeline', 'disabled-by-default-devtools.timeline.frame', '__metadata', 'v8', 'blink.user_timing', 'benchmark', 'viz', 'gpu', 'cc'] }, transferMode: 'ReportEvents' });
    const m0 = Object.fromEntries((await c.send('Performance.getMetrics', {}, sid)).metrics.map((x) => [x.name, x.value]));
    const taps0 = await ev('window.__hp.hand').catch(() => 0);
    tapsSent = 0; tapping = perSecond; const tl = perSecond > 0 ? tapLoop() : null;
    await ev('window.__hp.start()');
    await sleep(SECS * 1000);
    tapping = 0;
    const hp = await ev('window.__hp.stop()');
    await tl;
    const secs = Math.max(1, hp.ms / 1000);   // a page too busy to answer stretches the window: its own clock is the measure
    const m1 = Object.fromEntries((await c.send('Performance.getMetrics', {}, sid)).metrics.map((x) => [x.name, x.value]));
    const taps1 = await ev('window.__hp.hand').catch(() => 0);
    const dl = [...hp.delays].sort((a, b) => a - b);
    const out = { name, seconds: r1(secs), ...frameStats(hp.gaps, secs), longTasks: hp.lt, longTaskMsPerS: r1(hp.ltMs / secs), tapsSent, tapsCounted: taps1 - taps0,
      tapDelay: dl.length ? { p50: Math.round(dl[Math.floor(dl.length / 2)]), p95: Math.round(dl[Math.min(dl.length - 1, Math.floor(dl.length * 0.95))]), max: Math.round(dl[dl.length - 1]) } : null };
    const d = (k) => r1((m1[k] - m0[k]) * 1000 / secs);
    out.metricsMsPerS = { task: d('TaskDuration'), script: d('ScriptDuration'), style: d('RecalcStyleDuration'), layout: d('LayoutDuration'), layoutsPerS: r1((m1.LayoutCount - m0.LayoutCount) / secs), stylesPerS: r1((m1.RecalcStyleCount - m0.RecalcStyleCount) / secs) };
    out.frames = hp.gaps.length;
    if (forensic) { await c.send('Tracing.end'); await fin; off(); out.forensic = readForensic(events, secs, hp.gaps.length); }
    else if (trace) { await c.send('Tracing.end'); await fin; off(); out.trace = readTrace(events, secs); if (env.TRACE && name === 'A') writeFileSync(env.TRACE, JSON.stringify(events)); } else off();
    if (prof) { const p = (await c.send('Profiler.stop', {}, sid)).profile; await c.send('Profiler.disable', {}, sid); out.profile = readProfile(p, secs, TOP, hp.gaps.length);
      out.scopes = (await ev(SCOPES_READ).catch(() => [])).map(([k, ms]) => ({ msPerFrame: r2(ms / Math.max(1, hp.gaps.length)), scope: k })); }
    out.errors = errors.splice(0).slice(0, 6);
    return out;
  }

  result.A = await window_('A');
  say(`A ${result.A.fps} fps, p50 ${result.A.p50}, p95 ${result.A.p95}, frame ${result.A.trace.msPerMainFrame} ms, window ${result.A.seconds} s`);
  result.census = await ev(CENSUS);
  if (env.SHOT) { const s = await c.send('Page.captureScreenshot', { format: 'png' }, sid); writeFileSync(env.SHOT, Buffer.from(s.data, 'base64')); }

  // the layer tree: how many, how much memory, the biggest and why they are layers
  try {
    const got = new Promise((res) => { const off = c.on((m) => { if (m.sessionId === sid && m.method === 'LayerTree.layerTreeDidChange' && m.params.layers) { off(); res(m.params.layers); } }); setTimeout(() => { off(); res(null); }, 8000); });
    await c.send('LayerTree.enable', {}, sid);
    const layers = await got;
    if (layers) {
      const draws = layers.filter((l) => l.drawsContent);
      const mem = (l) => l.width * l.height * 4 * DPR * DPR / 1048576;
      const big = [...draws].sort((a, b) => b.width * b.height - a.width * a.height).slice(0, 14);
      const rows = [];
      for (const l of big) {
        let why = [];
        try { why = (await c.send('LayerTree.compositingReasons', { layerId: l.layerId }, sid)).compositingReasonIds || []; } catch { /* gone */ }
        let who = '';
        if (l.backendNodeId) { try { const n = await c.send('DOM.describeNode', { backendNodeId: l.backendNodeId }, sid); const a = n.node.attributes || []; const at = (k) => { const i = a.indexOf(k); return i >= 0 ? a[i + 1] : ''; }; who = n.node.nodeName.toLowerCase() + (at('id') ? '#' + at('id') : '') + (at('class') ? '.' + at('class').split(' ').slice(0, 2).join('.') : ''); } catch { /* gone */ } }
        rows.push({ size: l.width + 'x' + l.height, mb: r1(mem(l)), who, why: why.join(',') });
      }
      result.layers = { count: layers.length, drawing: draws.length, memMB: r1(draws.reduce((s, l) => s + mem(l), 0)), biggest: rows };
    }
    await c.send('LayerTree.disable', {}, sid);
  } catch (e) { result.layers = { error: String(e.message || e) }; }

  if (env.PROFILE !== '0') { result.B = await window_('B', { trace: false, profile: true }); say(`B ${result.B.fps} fps, script ${result.B.profile.scriptMsPerFrame} ms/frame`); }
  if (env.FORENSIC === '1') { result.S = await window_('S', { trace: false, forensic: true }); say(`S ${result.S.fps} fps, ${result.S.forensic.recalcsPerFrame} style passes a frame`); }

  if (env.PROBE) result.probe = await ev('window.__probeRead ? window.__probeRead() : null').catch((e) => 'ERR ' + e.message);
  if (switchNames.length) {
    const lib = (await import(pathToFileURL(join(HERE, 'hectic-perf-switches.js')).href)).SWITCHES;
    result.switches = [];
    for (const name of switchNames) {
      const hideOne = (sel) => ({ what: 'everything matching ' + sel + ' hidden (visibility)', on: `(undo) => { const s = document.createElement('style'); s.textContent = ${JSON.stringify(sel + '{visibility:hidden!important}')}; document.head.appendChild(s); undo(() => s.remove()); return document.querySelectorAll(${JSON.stringify(sel)}).length; }` });
      /* hide:<css selector> hides what matches; own:<unlock id> hides everything that unlock put on the page */
      const one = (name) => (name.startsWith('hide:') ? hideOne(name.slice(5)) : name.startsWith('own:') ? hideOne('[data-fz-owner="' + name.slice(4) + '"]') : name.startsWith('scope:') ? { what: 'the unlock ' + name.slice(6) + ' runs no frame callback, timer or tick', on: `(undo) => { const s = window.fuzz.engine.scopes.get(${JSON.stringify(name.slice(6))}); if (!s) return 'not mounted'; const fr = [...s.frames]; s.frames.clear(); const tm = [...s.timers].map((t) => [t, t.fn]); for (const [t] of tm) t.fn = () => {}; const tick = s.ret && s.ret.tick; if (tick) s.ret.tick = () => {}; undo(() => { fr.forEach((f) => s.frames.add(f)); for (const [t, fn] of tm) t.fn = fn; if (tick) s.ret.tick = tick; }); return fr.length + ' frames, ' + tm.length + ' timers'; }` } : lib[name]);
      const parts = name.split('+').map((n) => [n, one(n)]);   // a+b applies both: what the fixes buy together
      const missing = parts.filter(([, x]) => !x).map(([n]) => n);
      if (missing.length) { say('no switch ' + missing.join(', ') + ' (have: ' + Object.keys(lib).join(' ') + ', scope:<unlock id>)'); continue; }
      const sw = { what: parts.map(([, x]) => x.what).join(' AND ') };
      const info = await ev(`(() => { window.__undo = []; const undo = (f) => window.__undo.push(f); return [${parts.map(([, x]) => `(${x.on})(undo)`).join(', ')}].join(' | '); })()`).catch((e) => 'ERR ' + e.message);
      await sleep(2500);
      const w = await window_(name);
      await ev('(window.__undo || []).reverse().forEach((f) => { try { f(); } catch (e) {} })').catch(() => {});
      await sleep(1500);
      result.switches.push({ name, what: sw.what, info, ...w });
      say(`${name}: ${w.fps} fps (A ${result.A.fps}), frame ${w.trace.msPerMainFrame} ms (A ${result.A.trace.msPerMainFrame}), info ${String(JSON.stringify(info)).slice(0, 120)}`);
    }
    result.A2 = await window_('A2');
    say(`A2 (nothing off, after the switches) ${result.A2.fps} fps, frame ${result.A2.trace.msPerMainFrame} ms`);
  }
  await c.send('Emulation.setCPUThrottlingRate', { rate: 1 }, sid);
  result.served = served;
} catch (e) { result.fatal = String(e && e.stack || e); console.error(e); exit = 1; }
finally {
  try { c?.close(); } catch { /* gone */ }
  // only what this run started: the spawned pid and its tree, then anything still carrying this run's profile folder
  try { if (process.platform === 'win32') execFileSync('taskkill', ['/PID', String(child.pid), '/T', '/F'], { stdio: 'ignore' }); else child.kill('SIGKILL'); } catch { /* already gone */ }
  if (process.platform === 'win32') {
    const tag = profile.split(/[\\/]/).pop();
    try { execFileSync('powershell', ['-NoProfile', '-Command', `Get-CimInstance Win32_Process | Where-Object { $_.CommandLine -like '*${tag}*' -and $_.ProcessId -ne ${process.pid} -and $_.Name -match 'chrome|msedge' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }`], { stdio: 'ignore' }); } catch { /* none left */ }
  }
  server.close();
  await sleep(400);
  try { rmSync(profile, { recursive: true, force: true }); } catch { /* the browser still held a file */ }
}

/* ---- the report ---- */
if (env.OUT) writeFileSync(env.OUT, JSON.stringify(result, null, 1));
const line = (s = '') => console.log(s);
const pad = (s, n) => String(s).padEnd(n), lpad = (s, n) => String(s).padStart(n);
if (result.A) {
  const A = result.A, T = A.trace, cz = result.census || {};
  line(`# ${scen}  (${EDITION}, route ${ROUTE}, ${W}x${H} @${DPR}x, CPU ${THROTTLE}x, ${SECS} s, ${mash ? TAPS + ' taps/s' : IDLE_TAPS + ' taps/s'})  ${result.browser}`);
  line(`gpu: ${result.gpu}`);
  line(`state: owned ${cz.owned}, scopes ${cz.scopes}, dom ${cz.dom}, heap ${cz.heapMB} MB, cards ${cz.cards}, paused ${cz.paused}, ended ${cz.ended}; build ${JSON.stringify(result.build)}`);
  line(`pictures: ${result.pics ? JSON.stringify(result.picsState) : 'NONE (PICS=0, debug only)'}`);
  line(`perf.js: lite ${result.perf?.lite}, shell ${result.perf?.shell}, loopFps ${result.perf?.heat?.loopFps}`);
  line();
  line(`fps ${A.fps}   frame gap p50 ${A.p50} ms  p95 ${A.p95}  p99 ${A.p99}  max ${A.max}   gaps over 34 ms: ${A.over34}, over 50: ${A.over50}, over 100: ${A.over100}`);
  line(`long tasks ${A.longTasks} (${A.longTaskMsPerS} ms/s)   taps sent ${A.tapsSent}, landed on the button ${A.tapsCounted}${A.tapDelay ? `, press to page delay p50 ${A.tapDelay.p50} ms, p95 ${A.tapDelay.p95}, max ${A.tapDelay.max}` : ''}   window ${A.seconds} s by the page's clock`);
  line(`frames/s: main frames ${T.frames.beginMainFrame}, drawn ${T.frames.drawFrame}, dropped ${T.frames.dropped}; per second: style ${T.frames.styleRecalcs}, layout ${T.frames.layouts}, paint ${T.frames.paints}, layerize ${T.frames.layerizes}, raster tasks ${T.frames.rasterTasks}, image decodes ${T.frames.imageDecodes}`);
  line();
  line(`main thread: ${T.msPerMainFrame} ms per frame produced (16.7 = 60 fps, 33.3 = 30 fps; under ${THROTTLE}x throttle), busy ${T.mainBusyMsPerS} ms/s. Split, ms per frame:`);
  line('  ' + Object.entries(T.buckets).map(([k, v]) => `${k} ${v.msPerFrame}`).join('   '));
  line(`  cross-check (Performance.getMetrics, ms/s): ${JSON.stringify(A.metricsMsPerS)}`);
  line('  style passes by size: ' + Object.entries(T.stylePasses).map(([k, v]) => `${k === 'page' ? 'whole page (over 400 elements)' : k === 'mid' ? '61 to 400' : 'up to 60'}: ${v.perFrame} a frame, ${v.msPerFrame} ms a frame, ${v.elsPerPass} elements and ${v.msPerPass} ms a pass`).join('; '));
  line('  top events (ms/s): ' + T.topEvents.slice(0, 16).map(([n, b, ms]) => `${n}[${b}] ${ms}`).join(', '));
  line('other threads (ms/s busy, not throttled):');
  for (const [k, v] of Object.entries(T.threads).sort((a, b) => b[1].busyMsPerS - a[1].busyMsPerS).slice(0, 9)) line(`  ${pad(k, 44)} ${lpad(v.busyMsPerS, 7)}   ${v.top.join(', ')}`);
  if (result.layers) { const L = result.layers; line(); line(L.error ? `layers: ${L.error}` : `layers: ${L.count} (${L.drawing} drawing), about ${L.memMB} MB at ${DPR}x`); for (const l of L.biggest || []) line(`  ${pad(l.size, 11)} ${lpad(l.mb, 6)} MB  ${pad(l.who.slice(0, 44), 44)} ${l.why}`); }
  line();
  line(`census: canvases ${cz.canvasCount} (${cz.canvasMpxVisible} Mpx on screen), animations running ${cz.running} (${cz.endless} endless, ${cz.runningSeen} on screen), videos ${(cz.videos || []).filter((v) => v.playing).length} playing of ${(cz.videos || []).length}, audio playing ${cz.audioPlaying}, imgs ${cz.imgs} (${cz.scrolllerImgs} Scrolller), filter ${cz.filterEls}, backdrop-filter ${cz.backdropEls}, will-change ${cz.willChangeEls}, blend ${cz.blendEls}, mask ${cz.maskEls}`);
  line('  canvases: ' + (cz.canvases || []).filter((x) => x.mpx >= 0.02).map((x) => `${x.id} ${x.w}x${x.h} ${x.ctx}${x.vis ? '' : ' offscreen'}${x.seatOff ? ' seat-off' : ''}`).join('; '));
  line('  loops: ' + (cz.topAnims || []).slice(0, 18).map(([k, n]) => `${n}x ${k}`).join('; '));
  line('  filters: ' + (cz.filterTop || []).map(([k, n]) => `${n}x ${k}`).join('; '));
  line('  cockpit: ' + (cz.phoneStates || []).join(' '));
  line(`  boxes as big as the screen or bigger (${(cz.bigBoxes || []).length}):`); for (const b of cz.bigBoxes || []) line(`    ${pad(b.size, 10)} ${pad(b.who.slice(0, 46), 46)} opacity ${b.opacity}${b.blend !== 'normal' ? ' blend ' + b.blend : ''}${b.filter ? ' filter ' + b.filter : ''}${b.willChange ? ' will-change ' + b.willChange : ''}${b.anim ? ' anim ' + b.anim : ''}${b.bg ? ' bg ' + b.bg : ''}`);
  if (result.B) {
    const P = result.B.profile;
    line();
    line(`script (window B, CPU profile; ${result.B.fps} fps while profiling): ${P.scriptMsPerFrame} ms per frame (forced style and layout inside a native call count here)`);
    line('  by file:'); for (const x of P.byFile.slice(0, 16)) line(`    ${lpad(x.msPerFrame.toFixed(2), 6)}  ${x.what}`);
    line('  top functions, self time:'); for (const x of P.topSelf) line(`    ${lpad(x.msPerFrame.toFixed(2), 6)}  ${x.what}`);
    line('  top game functions, inclusive:'); for (const x of P.topInclusive.slice(0, 22)) line(`    ${lpad(x.msPerFrame.toFixed(2), 6)}  ${x.what}`);
    line('  native calls by the game function that made them:'); for (const x of P.nativesByCaller.slice(0, 22)) line(`    ${lpad(x.msPerFrame.toFixed(2), 6)}  ${x.what}`);
    line('  ms per frame by unlock scope (frame callbacks, timers, ticks):'); line('    ' + (result.B.scopes || []).slice(0, 20).map((x) => `${x.scope} ${x.msPerFrame}`).join(', '));
  }
  if (result.S) {
    const F = result.S.forensic;
    line();
    line(`style and layout forensic (window S, ${result.S.fps} fps while tracing stacks): ${F.recalcsPerFrame} style passes a frame restyling ${F.elementsRestyledPerFrame} elements, ${F.layoutsPerFrame} layouts a frame over ${F.dirtyObjectsPerFrame} dirty objects`);
    line('  style passes by who forced them (passes/frame, ms/frame, elements/frame):'); for (const x of F.styleBy) line(`    ${lpad(x.perFrame, 5)} ${lpad(x.msPerFrame.toFixed(2), 6)} ${lpad(x.elsPerFrame, 7)}  ${x.what}`);
    line('  layouts by who forced them (layouts/frame, ms/frame, dirty objects/frame):'); for (const x of F.layoutBy) line(`    ${lpad(x.perFrame, 5)} ${lpad(x.msPerFrame.toFixed(2), 6)} ${lpad(x.elsPerFrame, 7)}  ${x.what}`);
    line('  what marked style dirty (times/frame):'); for (const x of F.invalidatedBy) line(`    ${lpad(x.perFrame, 6)}  ${x.what.slice(0, 190)}`);
    line('  invalidation sets scheduled (times/frame):'); for (const x of F.scheduledBy) line(`    ${lpad(x.perFrame, 6)}  ${x.what.slice(0, 150)}`);
    line('  costliest selectors (ms/frame, match attempts/frame, matches/frame):'); for (const x of F.selectors) line(`    ${lpad(x.msPerFrame.toFixed(2), 6)} ${lpad(x.attemptsPerFrame, 7)} ${lpad(x.matchesPerFrame, 6)}  ${x.selector}`);
  }
  if (result.switches?.length) {
    line();
    const A2 = result.A2, base = A2 ? r1((T.msPerMainFrame + A2.trace.msPerMainFrame) / 2) : T.msPerMainFrame;
    line(`switches (one suspect off each, then undone). Baseline frame ${base} ms = the mean of window A before them${A2 ? ' and window A2 after them (the page drifts over a session; the gap between A and A2 is the noise to read every row against)' : ''}:`);
    line(`  ${pad('A (nothing off)', 26)} fps ${lpad(A.fps, 5)}  p95 ${lpad(A.p95, 6)}  frame ${lpad(T.msPerMainFrame, 6)} ms  tap delay ${lpad(A.tapDelay?.p50 ?? '-', 5)}  split: ` + Object.entries(T.buckets).map(([k, v]) => `${k} ${v.msPerFrame}`).join(' ') + `  gpu ${T.threads['GPU Process/CrGpuMain']?.busyMsPerS ?? '-'}`);
    if (A2) line(`  ${pad('A2 (nothing off, after)', 26)} fps ${lpad(A2.fps, 5)}  p95 ${lpad(A2.p95, 6)}  frame ${lpad(A2.trace.msPerMainFrame, 6)} ms  tap delay ${lpad(A2.tapDelay?.p50 ?? '-', 5)}  split: ` + Object.entries(A2.trace.buckets).map(([k, v]) => `${k} ${v.msPerFrame}`).join(' ') + `  gpu ${A2.trace.threads['GPU Process/CrGpuMain']?.busyMsPerS ?? '-'}`);
    for (const s of result.switches) line(`  ${pad(s.name, 26)} fps ${lpad(s.fps, 5)}  p95 ${lpad(s.p95, 6)}  frame ${lpad(s.trace.msPerMainFrame, 6)} ms (${(s.trace.msPerMainFrame - base > 0 ? '+' : '') + r1(s.trace.msPerMainFrame - base)})  tap delay ${lpad(s.tapDelay?.p50 ?? '-', 5)}  split: ` + Object.entries(s.trace.buckets).map(([k, v]) => `${k} ${v.msPerFrame}`).join(' ') + `  gpu ${s.trace.threads['GPU Process/CrGpuMain']?.busyMsPerS ?? '-'}   [${String(JSON.stringify(s.info)).slice(0, 60)}]`);
  }
  if (result.probe) { line(); line('probe ' + env.PROBE + ':'); line(typeof result.probe === 'string' ? result.probe : JSON.stringify(result.probe, null, 1)); }
  if (served.missing.length) { line(); line('404s: ' + served.missing.slice(0, 12).join(' ')); }
  const errs = [...(A.errors || []), ...((result.B && result.B.errors) || [])]; if (errs.length) { line(); line('page errors: ' + errs.slice(0, 5).join(' | ')); }
}
if (result.fatal) line('FATAL ' + result.fatal);
process.exit(exit);
