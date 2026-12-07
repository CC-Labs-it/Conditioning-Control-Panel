// dev/tap-hitch.mjs - the per-tap hitch probe for the phone beta (2026-11-30, handoff-1130/tc-beta-perf). DEV ONLY.
//
//   node dev/tap-hitch.mjs [slides|feed]
//
// The owner, mid game on his iPhone right after the Pictures fork: "every tap makes the floating buttons stutter for a
// millisec". dev/hectic-perf.mjs measures fps averages while mashing; this one measures ONE tap at a time. The run is
// bought on the game's own Journey shop (as the hectic probe and the phone bench do) up to and including the route's
// first picture unlock (slides: Picture Frame, feed: Swipe Feed), with real Scrolller pictures through the private
// capture kit, then single taps are sent on the bubble GAP ms apart (600, not mashing). For every tap it prints the
// worst frame gap around the tap against the worst gap of a quiet stretch of the same length, the time of the press task,
// what each of the two frames after it cost (rAF callbacks to the end of rendering), and the browser APIs the tap's
// window called (counts and ms: elements made, animations made, canvases made, text drawn, style and layout reads,
// media started). With ENGINE=chromium (default) it also reads a CDP trace and a CPU profile of the tap windows: main
// thread time by event and the game's own functions with file:line.
//
// ENGINE=webkit runs the same page kit in Playwright's WebKit (no throttle, no trace: in-page numbers only), through the
// playwright-core found at PW (default the one on this machine that matches the installed webkit-2215).
// Every tap gets a paired control window (no tap) half way to the next one: the same stretch of the run, its floats still
// flying, so a drifting background (the live budget's rotation, the slot cabinet) does not read as the tap's price.
// Env: ENGINE (chromium|webkit) THROTTLE (1) TAPS (24) GAP (600) SETTLE (8) QUIET (0, extra control windows before the taps)
//   AFTER (0, rows bought past the picture unlock) DPR (3) W H OUT (json) QS (extra query, the game's levers) PICS_KIT
//   FALLBACK BROWSER PW TOUCH (1: touch taps; 0: mouse) KIT=0 (no API wrappers: the gaps without the probe's own cost)
import { spawn, execFileSync } from 'node:child_process';
import { createServer } from 'node:http';
import { readFile, stat } from 'node:fs/promises';
import { readFileSync, writeFileSync, mkdirSync, existsSync, rmSync } from 'node:fs';
import { extname, join, normalize, dirname } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { tmpdir } from 'node:os';

const HERE = fileURLToPath(new URL('.', import.meta.url));
const ROOT = join(HERE, '..', '..');
const env = process.env;
const ROUTE = (process.argv[2] || env.ROUTE || 'slides') === 'feed' ? 'feed' : 'slides';
const ENGINE = env.ENGINE === 'webkit' ? 'webkit' : 'chromium';
const THROTTLE = Number(env.THROTTLE || 1), TAPS = Number(env.TAPS || 24), GAP = Number(env.GAP || 600);
const SETTLE = Number(env.SETTLE || 8), QUIET = Number(env.QUIET || 0), AFTER = Number(env.AFTER || 0);
const W = Number(env.W || 390), H = Number(env.H || 844), DPR = Number(env.DPR || 3);
const TOUCH = env.TOUCH !== '0';
const ROUTES = {
  slides: [['f1', 'eyes'], ['f2', 'sweet'], ['f3', 'slides'], ['f4', 'sell'], ['f5', 'trance']],
  feed: [['f1', 'eyes'], ['f2', 'strict'], ['f3', 'scroll'], ['f4', 'sell'], ['f5', 'goon']],
};
const TARGET = ROUTE === 'feed' ? 'd_scroll' : 'v_frame';
const PICS_KIT = env.PICS_KIT || 'C:/Projects/ccp-trailer/tc-news-ad/rough3/rig/pics';
const FALLBACK = env.FALLBACK || 'C:/wt-tc-live/ConditioningControlPanel/Resources/web';
const PW = env.PW || 'C:/Users/Admin/glop-art/draft01/web/node_modules/playwright-core/index.mjs';
const UA = 'Mozilla/5.0 (iPhone; CPU iPhone OS 18_1 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.1 Mobile/15E148 Safari/604.1';
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const say = (s) => console.error(new Date().toISOString().slice(11, 19), s);
const r1 = (n) => Math.round(n * 10) / 10, r2 = (n) => Math.round(n * 100) / 100;

/* ---- the static server (the tree, then the fallback root for machine-local media) ---- */
const TYPES = { '.html': 'text/html; charset=utf-8', '.js': 'text/javascript; charset=utf-8', '.mjs': 'text/javascript; charset=utf-8', '.css': 'text/css; charset=utf-8', '.json': 'application/json', '.png': 'image/png', '.webp': 'image/webp', '.jpg': 'image/jpeg', '.gif': 'image/gif', '.svg': 'image/svg+xml', '.mp3': 'audio/mpeg', '.ogg': 'audio/ogg', '.wav': 'audio/wav', '.mp4': 'video/mp4', '.webm': 'video/webm', '.woff2': 'font/woff2', '.wasm': 'application/wasm' };
async function find(url) {
  for (const root of [ROOT, FALLBACK]) {
    if (!root || !existsSync(root)) continue;
    const path = normalize(join(root, url));
    if (!path.startsWith(normalize(root))) continue;
    try { const s = await stat(path); const file = s.isDirectory() ? join(path, 'index.html') : path; return { file, body: await readFile(file) }; } catch { /* next */ }
  }
  return null;
}
const server = createServer(async (req, res) => {
  const hit = await find(decodeURIComponent((req.url || '/').split('?')[0]));
  if (!hit) { res.writeHead(404); return res.end('not found'); }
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
await new Promise((r) => server.listen(0, '127.0.0.1', r));
const PORT = server.address().port;

/* ---- the page kit, injected at document start: a frame clock, the tap windows, and timed wrappers on the browser
   APIs a tap could start. Nothing is counted outside a tap window (and the quiet windows used as the control). ---- */
const KIT = `(() => { if (window.__tk) return; const WRAP = ${env.KIT !== '0'};
  const now = () => performance.now();
  const K = window.__tk = { on: false, frames: [], taps: [], quiet: [], cur: null, names: new WeakMap() };
  const raf = window.requestAnimationFrame.bind(window);
  const mc = new MessageChannel(); const ends = []; mc.port1.onmessage = (e) => { const f = ends.shift(); if (f) f(now()); };
  const after = (fn) => { ends.push(fn); mc.port2.postMessage(0); };
  const open = () => K.cur && K.cur.open ? K.cur : null;
  const note = (label, ms) => { const c = open(); if (!c) return; const a = c.api[label] || (c.api[label] = [0, 0]); a[0]++; a[1] += ms; };
  const loop = () => { if (K.on) { const f = { t: now(), end: 0 }; K.frames.push(f); after((t) => { f.end = t; });
      const c = K.cur; if (c && c.open && K.frames.length - c.frame >= 3) c.open = false; }
    raf(loop); };
  raf(loop);
  /* every rAF callback timed while a tap window is open, by the callback's name (or its first source chars) */
  window.requestAnimationFrame = function (cb) { if (!WRAP) return raf(cb); return raf((t) => { if (!open()) return cb(t); const s = now(); try { return cb(t); } finally { let n = K.names.get(cb); if (!n) { n = cb.name || String(cb).slice(0, 48).replace(/\\s+/g, ' '); K.names.set(cb, n); } note('raf ' + n, now() - s); } }); };
  const startTap = (e, kind) => { if (!K.on || !e.isTrusted) return; const c = { kind, t: now(), ts: e.timeStamp, frame: K.frames.length, open: true, api: {}, nodes: {}, handler: 0, task: 0, upHandler: 0, upTask: 0, onBtn: !!(e.target && e.target.closest && e.target.closest('#btn')) };
    K.cur = c; K.taps.push(c); after((t) => { c.task = t - c.t; }); };
  window.addEventListener('pointerdown', (e) => startTap(e, 'down'), true);
  window.addEventListener('pointerdown', () => { const c = K.cur; if (c && !c.handler) c.handler = now() - c.t; }, false);
  window.addEventListener('pointerup', (e) => { const c = K.cur; if (!c || !c.open) return; const s = now(); c.upAt = s - c.t; after((t) => { c.upTask = t - s; }); }, true);
  /* quiet windows: the same accounting with no tap, as the control */
  K.quietMark = () => { const c = { kind: 'quiet', t: now(), frame: K.frames.length, open: true, api: {}, nodes: {} }; K.cur = c; K.quiet.push(c); };
  if (WRAP) {
    const wrap = (proto, name, label, extra) => { const o = proto && proto[name]; if (typeof o !== 'function') return; proto[name] = function (...a) { if (!open()) return o.apply(this, a); const s = now(); try { return o.apply(this, a); } finally { note(label || name, now() - s); if (extra) extra(this, a); } }; };
    const getter = (proto, name) => { const d = proto && Object.getOwnPropertyDescriptor(proto, name); if (!d || !d.get) return; Object.defineProperty(proto, name, { ...d, get() { if (!open()) return d.get.call(this); const s = now(); try { return d.get.call(this); } finally { note('read ' + name, now() - s); } } }); };
    wrap(Document.prototype, 'createElement', null, (d, a) => { const c = open(); if (c) c.nodes[a[0]] = (c.nodes[a[0]] || 0) + 1; });
    wrap(Element.prototype, 'animate', 'animate');
    wrap(HTMLCanvasElement.prototype, 'getContext', 'getContext', (cv) => { const c = open(); if (c) c.nodes['ctx ' + cv.width + 'x' + cv.height] = (c.nodes['ctx ' + cv.width + 'x' + cv.height] || 0) + 1; });
    for (const p of [window.CanvasRenderingContext2D && CanvasRenderingContext2D.prototype, window.OffscreenCanvasRenderingContext2D && OffscreenCanvasRenderingContext2D.prototype]) for (const n of ['drawImage', 'fillText', 'strokeText', 'measureText', 'getImageData', 'putImageData', 'createRadialGradient', 'createLinearGradient', 'createPattern', 'clearRect', 'fill', 'stroke']) wrap(p, n, 'ctx.' + n);
    wrap(window, 'getComputedStyle', 'getComputedStyle');
    wrap(Element.prototype, 'getBoundingClientRect', 'getBoundingClientRect');
    wrap(Element.prototype, 'getClientRects', 'getClientRects');
    for (const n of ['offsetWidth', 'offsetHeight', 'offsetTop', 'offsetLeft']) getter(HTMLElement.prototype, n);
    for (const n of ['clientWidth', 'clientHeight', 'scrollWidth', 'scrollHeight']) getter(Element.prototype, n);
    wrap(HTMLMediaElement.prototype, 'play', 'media.play'); wrap(HTMLMediaElement.prototype, 'load', 'media.load');
    if (window.AudioBufferSourceNode) wrap(AudioBufferSourceNode.prototype, 'start', 'audio.start');
    if (window.OscillatorNode) wrap(OscillatorNode.prototype, 'start', 'osc.start');
    const AC = window.AudioContext || window.webkitAudioContext; if (AC) for (const n of ['createBufferSource', 'createGain', 'createOscillator', 'createBiquadFilter', 'decodeAudioData', 'resume', 'createMediaElementSource']) wrap(AC.prototype, n, 'ac.' + n);
    if (window.BaseAudioContext) for (const n of ['createBufferSource', 'createGain', 'createOscillator', 'createBiquadFilter', 'decodeAudioData', 'createStereoPanner']) wrap(BaseAudioContext.prototype, n, 'ac.' + n);
    wrap(HTMLImageElement.prototype, 'decode', 'img.decode');
    if (document.fonts) { wrap(Object.getPrototypeOf(document.fonts), 'check', 'fonts.check'); wrap(Object.getPrototypeOf(document.fonts), 'load', 'fonts.load'); }
    if (window.AnimationEffect) wrap(AnimationEffect.prototype, 'getComputedTiming', 'getComputedTiming');
    if (window.Animation) { wrap(Animation.prototype, 'cancel', 'anim.cancel'); wrap(Animation.prototype, 'play', 'anim.play'); }
    for (const n of ['appendChild', 'insertBefore', 'removeChild', 'replaceChild']) wrap(Node.prototype, n, 'dom.' + n);
    for (const n of ['append', 'prepend', 'remove', 'replaceChildren', 'before', 'after']) wrap(Element.prototype, n, 'dom.' + n);
    wrap(Element.prototype, 'setAttribute', 'setAttribute'); wrap(Element.prototype, 'removeAttribute', 'removeAttribute');
    wrap(CSSStyleDeclaration.prototype, 'setProperty', 'style.setProperty');
    const csd = Object.getOwnPropertyDescriptor(Element.prototype, 'innerHTML'); if (csd && csd.set) Object.defineProperty(Element.prototype, 'innerHTML', { ...csd, set(v) { if (!open()) return csd.set.call(this, v); const s = now(); try { csd.set.call(this, v); } finally { note('innerHTML=', now() - s); } } });
    const tcd = Object.getOwnPropertyDescriptor(Node.prototype, 'textContent'); if (tcd && tcd.set) Object.defineProperty(Node.prototype, 'textContent', { ...tcd, set(v) { if (!open()) return tcd.set.call(this, v); const s = now(); try { tcd.set.call(this, v); } finally { note('textContent=', now() - s); } } });
    const cl = window.DOMTokenList && DOMTokenList.prototype; if (cl) for (const n of ['add', 'remove', 'toggle']) wrap(cl, n, 'classList.' + n);
    const OA = window.Audio; if (OA) { window.Audio = function (...a) { const s = now(); const r = new OA(...a); note('new Audio', now() - s); return r; }; window.Audio.prototype = OA.prototype; }
    const OI = window.Image; window.Image = function (...a) { const r = new OI(...a); note('new Image', 0); return r; }; window.Image.prototype = OI.prototype;
    wrap(window, 'setTimeout', 'setTimeout');
  }
  K.start = () => { K.on = true; K.frames = []; K.taps = []; K.quiet = []; K.cur = null; };
  K.stop = () => { K.on = false; if (K.cur) K.cur.open = false; return { frames: K.frames.map((f) => [f.t, f.end]), taps: K.taps.map(({ open, ...r }) => r), quiet: K.quiet.map(({ open, ...r }) => r) }; };
})();`;

const BOOT = `(() => { try { localStorage.setItem('fuzz:home-tip', '1'); localStorage.setItem('fuzz:phone-notice', '1'); } catch (e) {} })();`;

/* The run, bought on its own Journey shop up to the route's first picture unlock, AFTER rows more. */
const BUILD = (route, target, after) => `(async () => {
  const f = window.fuzz, e = f.engine, want = Object.fromEntries(${JSON.stringify(route)}), out = { bought: 0, forks: [], stop: null, ids: [] };
  const nap = (ms) => new Promise((r) => setTimeout(r, ms));
  let past = -1;
  for (let n = 0; n < 500; n++) {
    if (past >= ${after}) { out.stop = 'target'; break; }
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
      out.bought++; out.ids.push(goal.id);
      if (past >= 0) past++; else if (goal.id === ${JSON.stringify(target)}) past = 0;
    }
    if (n % 4 === 0) await nap(60);
  }
  out.owned = Object.keys(f.state.owned).length; out.route = { ...f.state.picks };
  return out; })()`;
const CLEAR = `(() => { const b = [...document.querySelectorAll('#cards .backdrop:not(.corner) .card-buttons button, .tc [data-pick=none], .tc [data-accept]')].filter((x) => !x.disabled).pop(); if (b) { b.click(); return 1; } return 0; })()`;
/* a point of the button nothing covers */
const AIM = `(() => { const b = document.getElementById('btn'); const r = b.getBoundingClientRect(); for (const fy of [0.5, 0.35, 0.65, 0.2, 0.8]) for (const fx of [0.5, 0.35, 0.65, 0.2, 0.8]) { const x = r.x + r.width * fx, y = r.y + r.height * fy; const el = document.elementFromPoint(x, y); if (el && b.contains(el)) return [x, y]; } return [r.x + r.width / 2, r.y + r.height / 2]; })()`;
const CENSUS = `(() => ({ owned: Object.keys(window.fuzz.state.owned), dom: document.getElementsByTagName('*').length, anims: document.getAnimations().length, canvases: document.querySelectorAll('canvas').length, copies: document.querySelectorAll('#l-floaters > *').length, pics: window.__pics ? window.__pics.state() : null, phone: document.documentElement.hasAttribute('data-phone-cockpit') }))()`;

/* ---- engines ---- */
async function chromium() {
  const BROWSER = env.BROWSER || ['C:/Program Files/Google/Chrome/Application/chrome.exe', 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe'].find((p) => existsSync(p));
  const profile = join(tmpdir(), 'tc-taphitch-' + process.pid + '-' + Date.now());
  mkdirSync(profile, { recursive: true });
  const DBG = 9800 + Math.floor(Math.random() * 150);
  const child = spawn(BROWSER, ['--headless=new', '--mute-audio', '--remote-debugging-port=' + DBG, '--user-data-dir=' + profile, `--window-size=${W},${H}`, '--no-first-run', '--no-default-browser-check',
    '--autoplay-policy=no-user-gesture-required', '--hide-scrollbars', '--disable-extensions', '--disable-sync', '--disable-component-update', '--disable-background-networking',
    '--host-resolver-rules=MAP * ~NOTFOUND , EXCLUDE 127.0.0.1', '--disable-features=Translate,MediaRouter,OptimizationHints', 'about:blank'], { stdio: 'ignore' });
  say(`chromium pid ${child.pid}`);
  const kill = () => {
    try { execFileSync('taskkill', ['/PID', String(child.pid), '/T', '/F'], { stdio: 'ignore' }); } catch { /* gone */ }
    const tag = profile.split(/[\\/]/).pop();
    try { execFileSync('powershell', ['-NoProfile', '-Command', `Get-CimInstance Win32_Process | Where-Object { $_.CommandLine -like '*${tag}*' -and $_.Name -match 'chrome|msedge' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }`], { stdio: 'ignore' }); } catch { /* none */ }
    try { rmSync(profile, { recursive: true, force: true }); } catch { /* held */ }
  };
  let ver = null;
  for (let i = 0; i < 200 && !ver; i++) { try { ver = await (await fetch('http://127.0.0.1:' + DBG + '/json/version')).json(); } catch { await sleep(150); } }
  const ws = new WebSocket(ver.webSocketDebuggerUrl);
  await new Promise((res, rej) => { ws.onopen = res; ws.onerror = () => rej(new Error('cdp')); });
  let id = 0; const wait = new Map(), subs = new Set();
  ws.onmessage = (ev) => { const m = JSON.parse(ev.data); if (m.id && wait.has(m.id)) { const w = wait.get(m.id); wait.delete(m.id); m.error ? w.rej(new Error(m.error.message)) : w.res(m.result); } else if (m.method) for (const fn of [...subs]) fn(m); };
  const c = { send(method, params = {}, sessionId) { const msg = { id: ++id, method, params }; if (sessionId) msg.sessionId = sessionId; ws.send(JSON.stringify(msg)); return new Promise((res, rej) => wait.set(msg.id, { res, rej })); }, on(fn) { subs.add(fn); return () => subs.delete(fn); } };
  const { targetId } = await c.send('Target.createTarget', { url: 'about:blank' });
  const { sessionId: sid } = await c.send('Target.attachToTarget', { targetId, flatten: true });
  const ev = async (expr) => { const r = await c.send('Runtime.evaluate', { expression: expr, awaitPromise: true, returnByValue: true }, sid); if (r.exceptionDetails) throw new Error(expr.slice(0, 60) + ' -> ' + (r.exceptionDetails.exception?.description || r.exceptionDetails.text)); return r.result.value; };
  await c.send('Runtime.enable', {}, sid); await c.send('Page.enable', {}, sid);
  await c.send('Emulation.setDeviceMetricsOverride', { width: W, height: H, deviceScaleFactor: DPR, mobile: true, screenWidth: W, screenHeight: H }, sid);
  await c.send('Emulation.setTouchEmulationEnabled', { enabled: true, maxTouchPoints: 5 }, sid);
  await c.send('Emulation.setUserAgentOverride', { userAgent: UA, platform: 'iPhone' }, sid);
  await c.send('Emulation.setFocusEmulationEnabled', { enabled: true }, sid);
  await c.send('Page.addScriptToEvaluateOnNewDocument', { source: BOOT }, sid);
  await c.send('Page.addScriptToEvaluateOnNewDocument', { source: KIT }, sid);
  const shim = await import(pathToFileURL(join(PICS_KIT, 'shim.mjs')).href);
  const pics = await shim.installPics(c, sid, { edition: 'full' });
  await c.send('Page.navigate', { url: `http://127.0.0.1:${PORT}/fuzz/index.html?fresh=1&edition=full${env.QS || ''}` }, sid);
  let traceEvents = null, profileOut = null;
  return {
    name: 'chromium ' + ver.Browser + ' ' + THROTTLE + 'x', pics, ev, kill,
    async tap([x, y]) {
      if (TOUCH) { await c.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: [{ x, y, id: 1 }] }, sid); await sleep(70); await c.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] }, sid); }
      else { await c.send('Input.dispatchMouseEvent', { type: 'mousePressed', x, y, button: 'left', clickCount: 1 }, sid); await sleep(70); await c.send('Input.dispatchMouseEvent', { type: 'mouseReleased', x, y, button: 'left', clickCount: 1 }, sid); }
    },
    async throttle() { await c.send('Emulation.setCPUThrottlingRate', { rate: THROTTLE }, sid); },
    /* LAYERS=1: the composited layers at rest, 60 ms into a press and 700 ms after it: which ones a tap makes and drops */
    async layers(at) {
      const snap = async () => {
        const got = new Promise((res) => { const off = c.on((m) => { if (m.sessionId === sid && m.method === 'LayerTree.layerTreeDidChange' && m.params.layers) { off(); res(m.params.layers); } }); setTimeout(() => { off(); res([]); }, 4000); });
        await c.send('LayerTree.enable', {}, sid); const ls = await got; await c.send('LayerTree.disable', {}, sid);
        const out = new Map();
        for (const l of ls) { if (!l.drawsContent) continue; let who = '?'; if (l.backendNodeId) { try { const n = await c.send('DOM.describeNode', { backendNodeId: l.backendNodeId }, sid); const a = n.node.attributes || []; const g = (k) => { const i = a.indexOf(k); return i >= 0 ? a[i + 1] : ''; }; who = n.node.nodeName.toLowerCase() + (g('id') ? '#' + g('id') : '') + (g('class') ? '.' + g('class').split(' ').slice(0, 2).join('.') : ''); } catch { /* gone */ } } out.set(l.layerId, `${who} ${Math.round(l.width)}x${Math.round(l.height)}`); }
        return out;
      };
      await c.send('DOM.getDocument', { depth: 0 }, sid);
      const rest = await snap();
      await c.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: [{ x: at[0], y: at[1], id: 1 }] }, sid);
      await sleep(60);
      const down = await snap();
      await c.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] }, sid);
      await sleep(900);
      const after = await snap();
      const diff = (a, b) => [...b].filter(([k]) => !a.has(k)).map(([, v]) => v);
      return { rest: rest.size, down: down.size, after: after.size, madeByPress: diff(rest, down), droppedAfter: diff(after, down) };
    },
    async startTrace() {
      traceEvents = []; const off = c.on((m) => { if (m.method === 'Tracing.dataCollected') traceEvents.push(...m.params.value); });
      this._done = new Promise((r) => { const o2 = c.on((m) => { if (m.method === 'Tracing.tracingComplete') { off(); o2(); r(); } }); });
      await c.send('Tracing.start', { traceConfig: { recordMode: 'recordAsMuchAsPossible', includedCategories: ['devtools.timeline', 'disabled-by-default-devtools.timeline', 'disabled-by-default-devtools.timeline.stack', 'v8', 'toplevel', '__metadata', 'blink.user_timing'] }, transferMode: 'ReportEvents' });
      await c.send('Profiler.enable', {}, sid); await c.send('Profiler.setSamplingInterval', { interval: 100 }, sid); await c.send('Profiler.start', {}, sid);
    },
    async stopTrace() { profileOut = (await c.send('Profiler.stop', {}, sid)).profile; await c.send('Tracing.end'); await this._done; return { events: traceEvents, profile: profileOut }; },
  };
}

async function webkit() {
  const { webkit: wk } = await import(pathToFileURL(PW).href);
  const browser = await wk.launch({ headless: true });
  const ctx = await browser.newContext({ viewport: { width: W, height: H }, deviceScaleFactor: DPR, isMobile: true, hasTouch: TOUCH, userAgent: UA });
  const page = await ctx.newPage();
  await page.addInitScript(BOOT); await page.addInitScript(KIT);
  /* the picture kit, WebKit side: host.js at document start, the CDN urls answered from the local copy */
  const shim = await import(pathToFileURL(join(PICS_KIT, 'shim.mjs')).href);
  const dir = shim.PICS_DIR; const list = JSON.parse(readFileSync(join(dir, 'list.json'), 'utf8'));
  const MIME = { '.jpg': 'image/jpeg', '.jpeg': 'image/jpeg', '.png': 'image/png', '.webp': 'image/webp', '.gif': 'image/gif', '.mp4': 'video/mp4', '.webm': 'video/webm' };
  const byPath = new Map(), rows = [];
  for (const r of list.rows) { const mime = MIME[extname(r.file).toLowerCase()] || 'application/octet-stream'; byPath.set(new URL(r.url).pathname, { file: join(dir, r.file), mime }); rows.push({ url: r.url, kind: r.kind === 'clip' ? 'video' : 'image', mime }); }
  const host = readFileSync(join(PICS_KIT, 'host.js'), 'utf8').replace('__PICS_ROWS__', () => JSON.stringify(rows)).replace('__PICS_OPTS__', () => JSON.stringify({ edition: 'full', identity: null, seed: '' }));
  await page.addInitScript(host);
  let served = 0;
  await ctx.route(/^https?:\/\/(?!127\.0\.0\.1)/, (route) => route.abort('blockedbyclient'));   // first: a later route wins
  await ctx.route(/scrolller\.com\//, async (route) => {
    const req = route.request(); const e = byPath.get(new URL(req.url()).pathname);
    if (!e) return route.abort('blockedbyclient');
    const buf = readFileSync(e.file); const total = buf.length; served++;
    const head = { 'content-type': e.mime, 'accept-ranges': 'bytes', 'access-control-allow-origin': '*', 'cache-control': 'max-age=86400' };
    const mm = /bytes=(\d*)-(\d*)/.exec(req.headers().range || '');
    if (mm && (mm[1] !== '' || mm[2] !== '')) { const start = mm[1] === '' ? Math.max(0, total - Number(mm[2])) : Math.min(Number(mm[1]), total - 1); const end = mm[1] !== '' && mm[2] !== '' ? Math.min(total - 1, Number(mm[2])) : total - 1; return route.fulfill({ status: 206, headers: { ...head, 'content-range': `bytes ${start}-${end}/${total}` }, body: buf.subarray(start, end + 1) }); }
    return route.fulfill({ status: 200, headers: head, body: buf });
  });
  await page.goto(`http://127.0.0.1:${PORT}/fuzz/index.html?fresh=1&edition=full${env.QS || ''}`);
  return {
    name: 'webkit ' + browser.version() + ' (Playwright, Windows, no throttle)', pics: { rows: rows.length, served: () => served },
    ev: (expr) => page.evaluate(expr),
    kill: async () => { try { await browser.close(); } catch { /* gone */ } },
    async tap([x, y]) { if (TOUCH) await page.touchscreen.tap(x, y); else { await page.mouse.move(x, y); await page.mouse.down(); await sleep(70); await page.mouse.up(); } },
    async throttle() {}, startTrace: null, stopTrace: null,
  };
}

/* ---- the trace: main thread self time by event inside each tap window, and the JS profile inside them ---- */
function readTrace(events, profile, windows) {
  const meta = events.filter((e) => e.name === 'thread_name');
  const mains = meta.filter((e) => e.args?.name === 'CrRendererMain');
  const count = new Map(); for (const e of events) if (e.ph === 'X') { const k = e.pid + ':' + e.tid; count.set(k, (count.get(k) || 0) + 1); }
  const main = mains.map((m) => m.pid + ':' + m.tid).sort((a, b) => (count.get(b) || 0) - (count.get(a) || 0))[0];
  const mx = events.filter((e) => e.ph === 'X' && e.pid + ':' + e.tid === main).sort((a, b) => a.ts - b.ts || b.dur - a.dur);
  // self time: an event's duration minus its direct children's
  const stack = []; const selfOf = new Map();
  for (const e of mx) { while (stack.length && stack[stack.length - 1].ts + stack[stack.length - 1].dur <= e.ts) stack.pop(); const p = stack[stack.length - 1]; selfOf.set(e, e.dur); if (p) selfOf.set(p, selfOf.get(p) - e.dur); stack.push(e); }
  const downs = mx.filter((e) => e.name === 'EventDispatch' && e.args?.data?.type === 'pointerdown');
  const label = (e) => { const d = e.args?.data || e.args?.beginData || {}; if (e.name === 'FunctionCall') return 'js ' + (d.functionName || '(anon)') + ' ' + String(d.url || '').replace(/^https?:\/\/[^/]+\//, '') + ':' + ((d.lineNumber || 0) + 1); if (e.name === 'EventDispatch') return 'EventDispatch ' + d.type; if (e.name === 'TimerFire' || e.name === 'FireAnimationFrame') return e.name; if (e.name === 'UpdateLayoutTree') return 'UpdateLayoutTree' + (d.stackTrace ? ' (forced)' : ''); if (e.name === 'Layout') return 'Layout' + (d.stackTrace ? ' (forced)' : ''); return e.name; };
  const forcedBy = (e) => { const st = (e.args?.beginData || e.args?.data || {}).stackTrace; if (!st || !st.length) return null; const g = st.find((x) => /^https?:/.test(x.url || '')) || st[0]; return `${g.functionName || '(anon)'} ${String(g.url || '').replace(/^https?:\/\/[^/]+\//, '')}:${(g.lineNumber || 0) + 1}`; };
  // profile samples to absolute ts
  const byId = new Map(profile.nodes.map((n) => [n.id, n])); const parent = new Map(); for (const n of profile.nodes) for (const ch of (n.children || [])) parent.set(ch, n);
  const samples = []; let t = profile.startTime; for (let i = 0; i < profile.samples.length; i++) { t += profile.timeDeltas[i] || 0; samples.push([t, profile.samples[i], profile.timeDeltas[i + 1] || 100]); }
  const short = (u) => String(u || '').replace(/^https?:\/\/[^/]+\//, '');
  const key = (n) => `${n.callFrame.functionName || '(anon)'} ${short(n.callFrame.url) || '(native)'}:${n.callFrame.lineNumber + 1}`;
  // page time to trace time, from the taps (a quiet window has no event of its own)
  const offs = windows.filter((w) => w.kind !== 'quiet').map((w, i) => downs[i] ? downs[i].ts / 1000 - w.t : null).filter((x) => x != null).sort((a, b) => a - b);
  const off = offs.length ? offs[Math.floor(offs.length / 2)] : 0;
  const out = [];
  let di = 0;
  for (let i = 0; i < windows.length; i++) {
    const w = windows[i];
    const d = w.kind === 'quiet' ? { ts: (w.t + off) * 1000 } : downs[di++];
    if (!d) { out.push(null); continue; }
    const t0 = d.ts, t1 = d.ts + w.spanMs * 1000;
    const by = new Map(), forced = new Map(); let busy = 0;
    for (const e of mx) { if (e.ts < t0 - 1 || e.ts > t1) continue; const s = selfOf.get(e) / 1000; busy += s; const k = label(e); by.set(k, (by.get(k) || 0) + s); if (e.name === 'UpdateLayoutTree' || e.name === 'Layout') { const f = forcedBy(e); if (f) forced.set(e.name + ' <- ' + f, (forced.get(e.name + ' <- ' + f) || 0) + e.dur / 1000); } }
    const jsSelf = new Map(), jsIncl = new Map();
    for (const [st, nid, dt] of samples) { if (st < t0 || st > t1) continue; const n = byId.get(nid); const fn = n.callFrame.functionName; if (fn === '(idle)' || fn === '(program)' || fn === '(root)') continue; const ms = Math.min(dt, 1000) / 1000; jsSelf.set(key(n), (jsSelf.get(key(n)) || 0) + ms); const seen = new Set(); for (let p = n; p; p = parent.get(p.id)) { if (!/^https?:/.test(p.callFrame.url || '')) continue; const k = key(p); if (seen.has(k)) continue; seen.add(k); jsIncl.set(k, (jsIncl.get(k) || 0) + ms); } }
    out.push({ busy, by, forced, jsSelf, jsIncl });
  }
  return out;
}

/* ---- the run ---- */
const result = { engine: ENGINE, route: ROUTE, target: TARGET, throttle: ENGINE === 'chromium' ? THROTTLE : null, taps: TAPS, gapMs: GAP, at: new Date().toISOString(), qs: env.QS || '', kit: env.KIT !== '0' };
let B = null, exit = 0;
try {
  B = ENGINE === 'webkit' ? await webkit() : await chromium();
  result.browser = B.name;
  for (let i = 0; i < 300 && !(await B.ev('!!(window.fuzz && window.fuzz.tips)').catch(() => false)); i++) await sleep(100);
  await sleep(2000);
  result.build = await B.ev(BUILD(ROUTES[ROUTE], TARGET, AFTER));
  say('built ' + JSON.stringify(result.build));
  const clear = async () => { for (let i = 0; i < 14; i++) { if (!(await B.ev(CLEAR).catch(() => 0))) break; await sleep(350); } };
  await clear();
  if (ROUTE === 'feed') await B.ev(`(() => { try { window.fuzz.engine.scopes.get('d_scroll')?.ret?.show?.(); } catch (e) {} })()`).catch(() => {});
  await sleep(SETTLE * 1000);
  await clear();
  await B.ev(`document.getElementById('home-tip')?.click()`).catch(() => {});
  for (let i = 0; i < 60 && !(await B.ev('window.__pics.ready(0)').catch(() => true)); i++) await sleep(100);
  result.census = await B.ev(CENSUS);
  say('state ' + JSON.stringify({ ...result.census, owned: result.census.owned.length }));
  await B.throttle();
  await sleep(2000);
  let at = await B.ev(AIM);
  // a few warm taps first are NOT what the owner sees (every tap stutters), so they are measured too: tap 1 is reported apart
  if (env.PROBE) result.probeInstall = await B.ev(readFileSync(env.PROBE, 'utf8')).catch((e) => 'ERR ' + e.message);
  if (env.LAYERS === '1' && B.layers) { result.layers = []; for (let i = 0; i < 3; i++) { result.layers.push(await B.layers(at)); await sleep(400); } say('layers ' + JSON.stringify(result.layers)); }
  if (B.startTrace) await B.startTrace();
  await B.ev('window.__tk.start()');
  for (let q = 0; q < QUIET; q++) { await B.ev('window.__tk.quietMark()'); await sleep(GAP); }   // the control: windows with no tap
  for (let i = 0; i < TAPS; i++) {
    if (i % 6 === 5) at = await B.ev(AIM).catch(() => at);
    const t0 = Date.now();
    await B.tap(at);
    /* a paired control half way to the next tap: the same moment of the run, the tap's own floats still flying */
    await sleep(Math.max(10, GAP / 2 - (Date.now() - t0)));
    await B.ev('window.__tk.quietMark()').catch(() => {});
    await sleep(Math.max(10, GAP - (Date.now() - t0)));
  }
  await sleep(400);
  const got = await B.ev('window.__tk.stop()');
  let trace = null;
  if (B.stopTrace) trace = await B.stopTrace();
  if (trace && env.TRACE) writeFileSync(env.TRACE, JSON.stringify({ events: trace.events, taps: got.taps.map((w) => w.t) }));
  if (env.PROBE) result.probe = await B.ev('window.__probeRead ? window.__probeRead() : null').catch((e) => 'ERR ' + e.message);
  result.picsState = await B.ev('window.__pics && window.__pics.state()').catch(() => null);
  // per window: the frame gaps from the last frame before the window to the third frame after it
  const fr = got.frames;
  const gapsOf = (w) => { const k = Math.max(1, w.frame); const g = []; for (let j = k; j < Math.min(fr.length, k + 4); j++) g.push(fr[j][0] - fr[j - 1][0]); return g; };
  const renderOf = (w) => { const out = []; for (let j = w.frame; j < Math.min(fr.length, w.frame + 2); j++) out.push(fr[j][1] ? fr[j][1] - fr[j][0] : null); return out; };
  const per = (w) => ({ kind: w.kind, t: w.t, onBtn: w.onBtn, worstGap: Math.max(0, ...gapsOf(w)), gaps: gapsOf(w).map(r1), render: renderOf(w).map((x) => x == null ? null : r1(x)), handler: r1(w.handler || 0), task: r1(w.task || 0), upTask: r1(w.upTask || 0), api: w.api, nodes: w.nodes,
    spanMs: (fr[Math.min(fr.length - 1, w.frame + 2)]?.[1] || w.t + 100) - w.t });
  result.quiet = got.quiet.map(per);
  result.perTap = got.taps.filter((w) => w.kind === 'down').map(per);
  // every frame gap of the whole run, so a hitch that is not in a tap window still shows
  const allGaps = []; for (let j = 1; j < fr.length; j++) allGaps.push(fr[j][0] - fr[j - 1][0]);
  result.allGaps = { n: allGaps.length, over25: allGaps.filter((g) => g > 25).length, over34: allGaps.filter((g) => g > 34).length, over50: allGaps.filter((g) => g > 50).length, max: r1(Math.max(...allGaps)) };
  if (trace) {
    const all = readTrace(trace.events, trace.profile, [...result.perTap, ...result.quiet]);
    const tw = all.slice(1, result.perTap.length), qw = all.slice(result.perTap.length);   // tap 1 (the first touch) left out
    const sum = (ws, key) => { const m = new Map(); let n = 0; for (const w of ws) { if (!w) continue; n++; for (const [k, v] of w[key]) m.set(k, (m.get(k) || 0) + v); } return new Map([...m].map(([k, v]) => [k, v / Math.max(1, n)])); };
    const rows = (key, n) => { const t = sum(tw, key), q = sum(qw, key); return [...new Set([...t.keys(), ...q.keys()])].map((k) => [k, r2(t.get(k) || 0), r2(q.get(k) || 0)]).sort((a, b) => (b[1] - b[2]) - (a[1] - a[2])).slice(0, n); };
    const busy = (ws) => r1(ws.filter(Boolean).reduce((s, w) => s + w.busy, 0) / Math.max(1, ws.filter(Boolean).length));
    result.trace = { windows: tw.filter(Boolean).length, quietWindows: qw.filter(Boolean).length, busyPerTap: busy(tw), busyQuiet: busy(qw), busyEach: tw.map((w) => w ? r1(w.busy) : null),
      byEvent: rows('by', 30), forced: rows('forced', 15), jsSelf: rows('jsSelf', 30), jsIncl: rows('jsIncl', 30) };
  }
} catch (e) { result.fatal = String(e && e.stack || e); console.error(e); exit = 1; }
finally { try { await B?.kill(); } catch { /* gone */ } server.close(); }

/* ---- report ---- */
if (env.OUT) writeFileSync(env.OUT, JSON.stringify(result, null, 1));
const line = (s = '') => console.log(s);
const stats = (xs) => { const s = [...xs].sort((a, b) => a - b); const p = (q) => s.length ? r1(s[Math.min(s.length - 1, Math.floor(s.length * q))]) : 0; return `p50 ${p(0.5)} p90 ${p(0.9)} max ${p(1)}`; };
if (result.perTap) {
  const T = result.perTap.slice(1), Q = result.quiet;   // tap 1 is the first touch of the session: reported apart
  line(`# tap hitch, ${result.browser}, route ${ROUTE} (target ${TARGET}), ${TAPS} taps ${GAP} ms apart, kit ${result.kit ? 'on' : 'off (no API wrappers)'}`);
  line(`state: owned ${result.census.owned.length} [${result.census.owned.slice(-8).join(' ')}], dom ${result.census.dom}, animations ${result.census.anims}, canvases ${result.census.canvases}, bouncing copies ${result.census.copies}, phone cockpit ${result.census.phone}`);
  line(`pictures: ${JSON.stringify(result.picsState)}`);
  line(`taps landed on #btn: ${result.perTap.filter((t) => t.onBtn).length} of ${result.perTap.length}`);
  line();
  line(`WORST FRAME GAP around a tap (taps 2..n): ${stats(T.map((t) => t.worstGap))}   quiet windows (no tap): ${stats(Q.map((t) => t.worstGap))}`);
  line(`  tap 1 worst gap ${r1(result.perTap[0]?.worstGap || 0)}; every tap: ${result.perTap.map((t) => r1(t.worstGap)).join(' ')}`);
  line(`press task (pointerdown to the task's end): ${stats(T.map((t) => t.task))}   handlers ${stats(T.map((t) => t.handler))}   pointerup task ${stats(T.map((t) => t.upTask))}`);
  line(`first frame after the tap, rAF start to end of rendering: ${stats(T.map((t) => t.render[0] || 0))}   second: ${stats(T.map((t) => t.render[1] || 0))}   quiet: ${stats(Q.map((t) => t.render[0] || 0))}`);
  line(`whole run: ${result.allGaps.n} frames, gaps over 25 ms ${result.allGaps.over25}, over 34 ${result.allGaps.over34}, over 50 ${result.allGaps.over50}, max ${result.allGaps.max}`);
  const apis = new Map(); for (const t of T) for (const [k, [n, ms]] of Object.entries(t.api)) { const a = apis.get(k) || [0, 0]; a[0] += n; a[1] += ms; apis.set(k, a); }
  const qapis = new Map(); for (const t of Q) for (const [k, [n, ms]] of Object.entries(t.api)) { const a = qapis.get(k) || [0, 0]; a[0] += n; a[1] += ms; qapis.set(k, a); }
  line(); line('browser APIs per tap window (calls, ms; quiet window in brackets):');
  for (const [k, [n, ms]] of [...apis].sort((a, b) => b[1][1] - a[1][1]).slice(0, 34)) { const q = qapis.get(k) || [0, 0]; line(`  ${String(r1(ms / T.length)).padStart(6)} ms ${String(r1(n / T.length)).padStart(6)} x  ${k}   [${r1(q[1] / Math.max(1, Q.length))} ms ${r1(q[0] / Math.max(1, Q.length))} x]`); }
  const nodes = new Map(); for (const t of T) for (const [k, n] of Object.entries(t.nodes)) nodes.set(k, (nodes.get(k) || 0) + n);
  line('  made per tap: ' + [...nodes].sort((a, b) => b[1] - a[1]).map(([k, n]) => `${k} ${r1(n / T.length)}`).join(', '));
  if (result.trace) {
    const R = result.trace;
    line(); line(`trace: main thread busy per tap window ${R.busyPerTap} ms against ${R.busyQuiet} in a quiet window of the same frames (each tap: ${R.busyEach.join(' ')})`);
    const show = (title, list, n) => { line(`  ${title} (tap ms, quiet ms; sorted by what the tap adds):`); for (const [k, v, q] of list.slice(0, n)) line(`    ${String(v).padStart(6)} ${String(q).padStart(6)}  ${k}`); };
    show('by event, self', R.byEvent, 22); show('forced style/layout by caller', R.forced, 12); show('JS self (profile)', R.jsSelf, 18); show('game functions inclusive', R.jsIncl, 24);
  }
}
if (result.probe) { line(); line('probe:'); line(JSON.stringify(result.probe, null, 1).slice(0, 6000)); }
if (result.fatal) line('FATAL ' + result.fatal);
process.exit(exit);
