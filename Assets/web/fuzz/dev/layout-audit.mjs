// dev/layout-audit.mjs - the phone layout auditor (T&C machine playtest, lane A, 2026-11-30; brief
// handoff-1130/tc-playtest/BRIEF.md). DEV ONLY: it adds nothing to the game and sends nothing anywhere.
//
// Plays whole runs of the REAL game headless on dev/measure-page.js's stepped clock (the same scripted person as
// dev/measure.mjs: taps, buys, answers cards and questions, presses the toys), at phone sizes, both editions, several routes
// and both play styles, and every few seconds of game time asks dev/layout-audit-page.js what a phone player would meet:
// covered or overlapping controls, controls off screen or under the notch / home bar, clipped text, small tap targets,
// controls that move under the finger, cards stacking or stuck. Every few minutes it also opens each tab of the bottom bar
// (Shop, Toys, Pictures, Sound) and checks the sheet. Findings are deduplicated by rule + element + moment (open card or
// sheet); the first sighting of each gets one picture with the boxes outlined.
//
//   node dev/layout-audit.mjs                       full sweep (5 sizes x 2 editions x routes x 2 styles), one browser at a time
//   node dev/layout-audit.mjs --sizes 390x844 --editions full --routes 0 --profiles person --maxmin 20
//   node dev/layout-audit.mjs --report              rebuild REPORT data, reel.html and reel-index.json from findings.json
//
// Flags: --sizes "360x780,375x667,390x844,412x915,430x932"  --editions small,full  --routes 0,3,5 (index into measure.mjs's
//   route spread, or literal "eyes,sweet,slides,sell,trance")  --profiles person,lazy  --maxmin 70  --every 5 (game s between
//   checks)  --tour 150 (game s between bottom-bar tours, 0 = never)  --jobs 1 (the cap, PC LOAD GATE)  --dpr 1.5 (2 at most)  --seed 7  --out <folder>  --shots 1
//   --insets 1 (emulate the notch / home bar on the sizes that have one)
// Env: BROWSER (Chrome or Edge), PICS_KIT (the private picture kit; real Scrolller pictures are part of every capture),
//   FALLBACK (a second web root, as dev/hectic-perf.mjs).
// ENGINE=webkit: Playwright WebKit (PW = its playwright-core), every page muted by WK_MUTE. GATE, LANE, COOL_MS: the PC load gate.
// One headless Chromium per run, muted, on a temp profile outside the repo, killed by its own PID only.
import { spawn, execFileSync } from 'node:child_process';
import { createServer } from 'node:http';
import { readFile, stat } from 'node:fs/promises';
import { readFileSync, writeFileSync, mkdirSync, existsSync, rmSync, readdirSync } from 'node:fs';
import { extname, join, normalize, relative } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { tmpdir } from 'node:os';

const HERE = fileURLToPath(new URL('.', import.meta.url));
const FUZZ = join(HERE, '..');
const ROOT = join(FUZZ, '..');
const env = process.env;
const arg = (k, d) => { const i = process.argv.indexOf(`--${k}`); return i > 0 ? process.argv[i + 1] : d; };
const has = (k) => process.argv.includes(`--${k}`);
const OUT = arg('out', 'C:/Projects/Conditioning-Control-Panel---CSharp-WPF/handoff-1130/tc-playtest/A');
const SPREAD = 'eyes,sweet,slides,sell,trance;ears,strict,scroll,premium,bimbo;eyes,strict,blind,premium,drone;ears,sweet,slides,premium,sissy;eyes,sweet,scroll,sell,goon;ears,strict,blind,sell,locked;eyes,strict,slides,sell,censored;ears,sweet,blind,premium,infection'.split(';');
const SIZES = arg('sizes', '360x780,375x667,390x844,412x915,430x932').split(',').map((s) => s.trim().split('x').map(Number));
const EDITIONS = arg('editions', 'small,full').split(',');
const ROUTES = arg('routes', '0,3,5').split(/[;|]/).flatMap((r) => (/^[\d,]+$/.test(r) ? r.split(',').map((i) => SPREAD[Number(i)]) : [r]));
const PROFILES = arg('profiles', 'person,lazy').split(',');
const TAPS = { person: 4, lazy: 2 };
const MAX_MIN = Number(arg('maxmin', 70));
const EVERY = Number(arg('every', 5));
const TOUR = Number(arg('tour', 150));
/* PC LOAD GATE (brief, after the PC crashed under this round on 2026-11-30): one browser at a time, every launch through the
 * shared gate (3 browsers across all lanes, CPU under 65 %), the browser closed after each run and 20 s of quiet before the
 * next launch. --jobs is capped at 1 on purpose. */
const JOBS = Math.min(2, Number(arg('jobs', 1)));   // owner 2026-11-30 (CPU at 19 %): two at most, each with its own gate slot
const GATE = env.GATE || 'C:/wiki-lanes/gate.mjs';
const LANE = env.LANE || 'A';
const COOL_MS = Number(env.COOL_MS || 20000);
const gate = (cmd, n = 0) => { if (existsSync(GATE)) execFileSync(process.execPath, [GATE, cmd, `${LANE}${n + 1}`], { stdio: ['ignore', 'inherit', 'inherit'] }); };   // slot A1, A2
const SEED = Number(arg('seed', 7));
const SHOTS = arg('shots', '1') !== '0';
const INSETS = arg('insets', '1') !== '0';
/* Layout is in CSS px whatever the density; only canvases read it (ui/perf.js canvasDpr). 1.5 keeps the pictures sharp enough to read
 * and costs a quarter of the raster of an iPhone 3x. --dpr 3 for the real density. */
const DPR = Math.min(2, Number(arg('dpr', 1.5)));   // PC LOAD GATE (brief): never above 2
const ENGINE = (env.ENGINE || arg('engine', 'chromium')) === 'webkit' ? 'webkit' : 'chromium';
const PW = env.PW || 'C:/Users/Admin/glop-art/draft01/web/node_modules/playwright-core/index.mjs';   // matches webkit-2215
const PICS_KIT = env.PICS_KIT || 'C:/Projects/ccp-trailer/tc-news-ad/rough3/rig/pics';
const FALLBACK = env.FALLBACK || 'C:/wt-tc-live/ConditioningControlPanel/Resources/web';
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const say = (s) => console.error(new Date().toISOString().slice(11, 19), s);

/* Phone facts per size: an iPhone or an Android user agent, and the notch / home bar bands the page would meet full screen
 * (the viewport is the whole screen, so no browser bar stands in between). The SE has a status bar and no home bar. */
const DEVICE = {
  '360x780': { ua: 'android', inset: { top: 24, bottom: 0 } },
  '375x667': { ua: 'iphone', inset: { top: 20, bottom: 0 } },
  '390x844': { ua: 'iphone', inset: { top: 47, bottom: 34 } },
  '412x915': { ua: 'android', inset: { top: 24, bottom: 0 } },
  '430x932': { ua: 'iphone', inset: { top: 59, bottom: 34 } },
  // an iPhone 12-14 in a Safari tab with its bottom bar: the page gets about 664 of the 844, and no inset (the bars take them)
  '390x664': { ua: 'iphone', inset: { top: 0, bottom: 0 } },
};
const UAS = {
  iphone: 'Mozilla/5.0 (iPhone; CPU iPhone OS 18_1 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.1 Mobile/15E148 Safari/604.1',
  android: 'Mozilla/5.0 (Linux; Android 14; Pixel 7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/156.0.0.0 Mobile Safari/537.36',
};

/* ---------------------------------------------------------------- report only ---------------------------------------- */
if (has('report')) { buildReport(); process.exit(0); }

/* ---- the static server: the tree first, then the fallback root (as dev/hectic-perf.mjs) ---- */
const TYPES = { '.html': 'text/html; charset=utf-8', '.js': 'text/javascript; charset=utf-8', '.mjs': 'text/javascript; charset=utf-8', '.css': 'text/css; charset=utf-8', '.json': 'application/json', '.png': 'image/png', '.webp': 'image/webp', '.jpg': 'image/jpeg', '.gif': 'image/gif', '.svg': 'image/svg+xml', '.mp3': 'audio/mpeg', '.ogg': 'audio/ogg', '.wav': 'audio/wav', '.mp4': 'video/mp4', '.webm': 'video/webm', '.woff2': 'font/woff2', '.wasm': 'application/wasm', '.glb': 'model/gltf-binary', '.md': 'text/plain; charset=utf-8' };
async function find(url) {
  for (const root of [ROOT, FALLBACK]) {
    if (!root || !existsSync(root)) continue;
    const path = normalize(join(root, url));
    if (!path.startsWith(normalize(root))) continue;
    try { const s = await stat(path); const file = s.isDirectory() ? join(path, 'index.html') : path; return { file, body: await readFile(file) }; } catch { /* next root */ }
  }
  return null;
}
const server = createServer(async (req, res) => {
  const url = decodeURIComponent((req.url || '/').split('?')[0]);
  if (/\.(mp3|wav|ogg|m4a)$/i.test(url)) { res.writeHead(404); return res.end(); }   // sound costs time and no layout
  const hit = await find(url);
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

/* ---- raw CDP (as dev/hectic-perf.mjs) ---- */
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
const BROWSER = env.BROWSER || ['C:/Program Files/Google/Chrome/Application/chrome.exe', 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe'].find((p) => existsSync(p));
if (!BROWSER) { console.error('no Chromium found: set BROWSER'); process.exit(2); }
const MEASURE = readFileSync(join(HERE, 'measure-page.js'), 'utf8');
const AUDIT = readFileSync(join(HERE, 'layout-audit-page.js'), 'utf8');
const kit = join(PICS_KIT, 'shim.mjs');
if (!existsSync(kit)) { console.error('the picture kit is not at ' + kit + ' (set PICS_KIT). Real Scrolller pictures are part of every capture.'); process.exit(2); }
const shim = await import(pathToFileURL(kit).href);
/* Painting is what costs here: CSS animations and transitions are stopped (layout lands where it ends), the look stays. */
const SPEED_CSS = '*,*::before,*::after{animation-duration:0s!important;animation-delay:0s!important;transition:none!important;}';

mkdirSync(join(OUT, 'shots'), { recursive: true });
const FINDINGS = join(OUT, 'findings.json');
const store = existsSync(FINDINGS) && has('append') ? JSON.parse(readFileSync(FINDINGS, 'utf8')) : { runs: [], findings: {} };
const F = store.findings;
let shotN = Object.keys(F).length;
const save = () => writeFileSync(FINDINGS, JSON.stringify(store, null, 1));

async function openBrowser(n) {
  gate('acquire', n);
  try { return await launchBrowser(n); } catch (e) { gate('release', n); throw e; }
}
async function launchBrowser(n) {
  if (ENGINE === 'webkit') {
    const { webkit } = await import(pathToFileURL(PW).href);
    const browser = await webkit.launch({ headless: true });
    return { browser, close: async () => { try { await browser.close(); } catch { /* gone */ } gate('release', n); await sleep(COOL_MS); }, version: 'webkit ' + browser.version() };
  }
  const profile = join(tmpdir(), `tc-layout-${process.pid}-${n}-${Date.now()}`);
  mkdirSync(profile, { recursive: true });
  const DBG = 9800 + n * 7 + Math.floor(Math.random() * 60);
  const flags = ['--headless=new', '--mute-audio', '--remote-debugging-port=' + DBG, '--user-data-dir=' + profile, '--window-size=500,1000',
    '--no-first-run', '--no-default-browser-check', '--autoplay-policy=no-user-gesture-required', '--hide-scrollbars', '--disable-extensions', '--disable-sync',
    '--disable-component-update', '--disable-background-networking', '--host-resolver-rules=MAP * ~NOTFOUND , EXCLUDE 127.0.0.1',
    '--disable-features=Translate,MediaRouter,OptimizationHints,EdgeCollections', '--disable-renderer-backgrounding', '--disable-background-timer-throttling', 'about:blank'];
  const child = spawn(BROWSER, flags, { stdio: 'ignore' });
  let ver = null;
  for (let i = 0; i < 200 && !ver; i++) { try { ver = await (await fetch('http://127.0.0.1:' + DBG + '/json/version')).json(); } catch { await sleep(150); } }
  if (!ver) throw new Error('the browser never opened its debug port');
  const c = await cdpConnect(ver.webSocketDebuggerUrl);
  const close = async () => {
    try { c.close(); } catch { /* gone */ }
    try { execFileSync('taskkill', ['/PID', String(child.pid), '/T', '/F'], { stdio: 'ignore' }); } catch { /* already gone */ }
    await sleep(400);
    try { rmSync(profile, { recursive: true, force: true }); } catch { /* held */ }
    gate('release', n);
    await sleep(COOL_MS);
  };
  return { c, close, pid: child.pid, version: ver.Browser };
}

/* Rules where the moment does not change the finding (an element's size is its size): one entry whatever is open. */
const MOMENT_FREE = new Set(['small-target', 'text-ellipsis', 'no-label', 'overscroll', 'moving-target']);
function momentKey(m) { return m.ending ? 'ending' : m.card ? 'card: ' + m.card.replace(/[\d.,]+/g, '#') : m.sheet ? 'sheet: ' + m.sheet : 'play'; }

/* One page per run, Chromium over raw CDP (the bulk) or WebKit through Playwright (ENGINE=webkit: the testers' iPhones).
 * Both answer { ev, shot, errors, dispose }; everything after the page is open is the same code. */
async function openPageCdp(b, job, dev, row) {
  const { c } = b;
  const [W, H] = job.size;
  const { browserContextId } = await c.send('Target.createBrowserContext', { disposeOnDetach: true });
  const { targetId } = await c.send('Target.createTarget', { url: 'about:blank', browserContextId });
  const { sessionId: sid } = await c.send('Target.attachToTarget', { targetId, flatten: true });
  const errors = [];
  const off = c.on((m) => { if (m.sessionId === sid && m.method === 'Runtime.exceptionThrown') errors.push((m.params.exceptionDetails.exception?.description || m.params.exceptionDetails.text || '').slice(0, 200)); });
  const ev = async (expr, timeout = 60000) => {
    const r = await Promise.race([c.send('Runtime.evaluate', { expression: expr, awaitPromise: true, returnByValue: true }, sid), sleep(timeout).then(() => ({ timeout: true }))]);
    if (r.timeout) throw new Error('evaluate timed out: ' + expr.slice(0, 60));
    if (r.exceptionDetails) throw new Error(expr.slice(0, 70) + ' -> ' + (r.exceptionDetails.exception?.description || r.exceptionDetails.text));
    return r.result.value;
  };
  const dispose = async () => { off(); try { await c.send('Target.disposeBrowserContext', { browserContextId }); } catch { /* gone */ } };
  await c.send('Runtime.enable', {}, sid); await c.send('Page.enable', {}, sid);
  await c.send('Emulation.setDeviceMetricsOverride', { width: W, height: H, deviceScaleFactor: DPR, mobile: true, screenWidth: W, screenHeight: H }, sid);
  await c.send('Emulation.setTouchEmulationEnabled', { enabled: true, maxTouchPoints: 5 }, sid);
  await c.send('Emulation.setUserAgentOverride', { userAgent: UAS[dev.ua], platform: dev.ua === 'android' ? 'Linux armv81' : 'iPhone' }, sid);
  await c.send('Emulation.setFocusEmulationEnabled', { enabled: true }, sid);
  row.insetsEmulated = false;
  if (INSETS && (dev.inset.top || dev.inset.bottom)) {
    try { await c.send('Emulation.setSafeAreaInsetsOverride', { insets: { top: dev.inset.top, bottom: dev.inset.bottom, left: 0, right: 0 } }, sid); row.insetsEmulated = true; } catch (e) { row.insetsError = e.message; }
  }
  await c.send('Page.addScriptToEvaluateOnNewDocument', { source: MEASURE }, sid);
  await c.send('Page.addScriptToEvaluateOnNewDocument', { source: AUDIT }, sid);
  await c.send('Page.addScriptToEvaluateOnNewDocument', { source: `window.__seed(${SEED + job.n})` }, sid);
  row.pics = await shim.installPics(c, sid, { edition: job.edition });
  delete row.pics.stats;
  await c.send('Page.navigate', { url: `http://127.0.0.1:${PORT}/fuzz/index.html?fresh=1&edition=${job.edition}` }, sid);
  const shot = async () => Buffer.from((await c.send('Page.captureScreenshot', { format: 'jpeg', quality: 62, clip: { x: 0, y: 0, width: W, height: H, scale: 1.5 / DPR } }, sid)).data, 'base64');
  return { ev, shot, errors, dispose };
}

/* WebKit has no mute switch: the server never sends a sound file, every clip is muted before it plays, and an AudioContext
 * stays suspended. The picture kit is wired as dev/tap-hitch.mjs does for WebKit (host.js + the CDN urls from the local copy). */
const WK_MUTE = `(() => { const hush = (e) => { const m = e.target; if (m instanceof HTMLMediaElement && (!m.muted || m.volume)) { m.muted = true; m.volume = 0; } }; for (const t of ['play', 'playing', 'volumechange', 'loadstart']) document.addEventListener(t, hush, true); const p = HTMLMediaElement.prototype.play; HTMLMediaElement.prototype.play = function () { this.muted = true; this.volume = 0; return p.call(this); };
  for (const k of ['AudioContext', 'webkitAudioContext']) { const A = window[k]; if (!A) continue; const M = class extends A { constructor(...a) { super(...a); try { this.suspend(); } catch (e) {} } resume() { return Promise.resolve(); } }; window[k] = M; } })();`;
async function openPageWebkit(b, job, dev, row) {
  const [W, H] = job.size;
  const ctx = await b.browser.newContext({ viewport: { width: W, height: H }, deviceScaleFactor: DPR, isMobile: true, hasTouch: true, userAgent: UAS.iphone });
  await ctx.addInitScript(WK_MUTE);   // on the context: every page it ever opens is muted (owner: no unmuted run of any kind)
  const page = await ctx.newPage();
  const errors = [];
  page.on('pageerror', (e) => errors.push(String(e.message || e).slice(0, 200)));
  await page.addInitScript(MEASURE); await page.addInitScript(AUDIT); await page.addInitScript(`window.__seed(${SEED + job.n})`);
  const dir = shim.PICS_DIR; const list = JSON.parse(readFileSync(join(dir, 'list.json'), 'utf8'));
  const MIME = { '.jpg': 'image/jpeg', '.jpeg': 'image/jpeg', '.png': 'image/png', '.webp': 'image/webp', '.gif': 'image/gif', '.mp4': 'video/mp4', '.webm': 'video/webm' };
  const byPath = new Map(), rows = [];
  for (const r of list.rows) { const mime = MIME[extname(r.file).toLowerCase()] || 'application/octet-stream'; byPath.set(new URL(r.url).pathname, { file: join(dir, r.file), mime }); rows.push({ url: r.url, kind: r.kind === 'clip' ? 'video' : 'image', mime }); }
  await page.addInitScript(readFileSync(join(PICS_KIT, 'host.js'), 'utf8').replace('__PICS_ROWS__', () => JSON.stringify(rows)).replace('__PICS_OPTS__', () => JSON.stringify({ edition: job.edition, identity: null, seed: '' })));
  row.pics = { rows: rows.length, stills: rows.filter((r) => r.kind === 'image').length, clips: rows.filter((r) => r.kind === 'video').length, dir };
  await ctx.route(/^https?:\/\/(?!127\.0\.0\.1)/, (route) => route.abort('blockedbyclient'));   // first: a later route wins
  await ctx.route(/scrolller\.com\//, async (route) => {
    const req = route.request(); const e = byPath.get(new URL(req.url()).pathname);
    if (!e) return route.abort('blockedbyclient');
    const buf = readFileSync(e.file); const total = buf.length;
    const head = { 'content-type': e.mime, 'accept-ranges': 'bytes', 'access-control-allow-origin': '*', 'cache-control': 'max-age=86400' };
    const mm = /bytes=(\d*)-(\d*)/.exec(req.headers().range || '');
    if (mm && (mm[1] !== '' || mm[2] !== '')) { const st = mm[1] === '' ? Math.max(0, total - Number(mm[2])) : Math.min(Number(mm[1]), total - 1); const en = mm[1] !== '' && mm[2] !== '' ? Math.min(total - 1, Number(mm[2])) : total - 1; return route.fulfill({ status: 206, headers: { ...head, 'content-range': `bytes ${st}-${en}/${total}` }, body: buf.subarray(st, en + 1) }); }
    return route.fulfill({ status: 200, headers: head, body: buf });
  });
  row.insetsEmulated = false;
  await page.goto(`http://127.0.0.1:${PORT}/fuzz/index.html?fresh=1&edition=${job.edition}`, { waitUntil: 'load' });
  const ev = async (expr, timeout = 60000) => {
    const r = await Promise.race([page.evaluate(expr), sleep(timeout).then(() => { throw new Error('evaluate timed out: ' + expr.slice(0, 60)); })]);
    return r;
  };
  const shot = () => page.screenshot({ type: 'jpeg', quality: 62, scale: 'device' });
  const dispose = async () => { try { await ctx.close(); } catch { /* gone */ } };
  return { ev, shot, errors, dispose };
}

async function oneRun(b, job) {
  const [W, H] = job.size;
  const dev = DEVICE[`${W}x${H}`] || { ua: 'iphone', inset: { top: 0, bottom: 0 } };
  const t0 = Date.now();
  const row = { id: job.id, engine: ENGINE, size: `${W}x${H}`, edition: job.edition, route: job.route, profile: job.profile, checks: 0, tours: 0, findings: 0, shots: 0 };
  let pg = null, ev = null;
  try {
    pg = await (ENGINE === 'webkit' ? openPageWebkit : openPageCdp)(b, job, dev, row);
    ev = pg.ev;
    for (let i = 0; i < 200; i++) { if (await ev('document.readyState === "complete"').catch(() => false)) break; await sleep(50); }
    await ev(`(() => { const s = document.createElement('style'); s.textContent = ${JSON.stringify(SPEED_CSS)}; document.head.appendChild(s); return 1; })()`);
    for (let i = 0; i < 400; i++) { if (await ev('(() => { window.__vt.advance(50); return !!window.fuzz; })()')) break; await sleep(25); }
    await ev(`window.__audit.setInsets(${JSON.stringify(ENGINE === 'webkit' ? { top: 0, bottom: 0 } : dev.inset)})`);   // WebKit cannot emulate env(safe-area-inset-*), so the bands would only cry wolf there
    const lanes = job.route.split(',');
    await ev(`window.__play.start(${JSON.stringify({ picks: { f1: lanes[0], f2: lanes[1], f3: lanes[2], f4: lanes[3], f5: lanes[4] }, taps: TAPS[job.profile], frame: 200, collect: 30 })})`);
    await ev(`(async () => { const { QUESTIONS } = await import('/fuzz/data/content/questions.js'); const { THEMED_QUESTIONS } = await import('/fuzz/data/content/themed-questions.js');
      window.__yes = new Set([...QUESTIONS, ...Object.values(THEMED_QUESTIONS).flat()].flatMap((q) => q.answers.filter((a) => a.tone === 'yes').map((a) => a.label))); return 1; })()`);
    for (let i = 0; i < 60 && !(await ev('window.__pics.ready(0)').catch(() => true)); i++) await sleep(100);
    row.shell = await ev('({ phone: document.documentElement.hasAttribute("data-phone-shell"), cockpit: document.documentElement.hasAttribute("data-phone-cockpit"), edition: window.fuzz?.state?.edition || null, env: getComputedStyle(document.documentElement).getPropertyValue("--ps-reserve") })');

    let t = 0, nextTour = TOUR > 0 ? 40 : Infinity, done = false;
    const seenHere = new Set();
    const record = async (res, tour) => {
      row.checks++;
      if (!tour) (row.series ||= []).push([Math.round(t / 6) / 10, res.taps, res.pops || 0]);
      const mk0 = momentKey(res.moment);
      for (const fd of res.findings) {
        const mk = MOMENT_FREE.has(fd.rule) ? 'any' : mk0;
        const key = `${fd.rule} | ${fd.sig}${fd.pair ? ' + ' + fd.pair : ''} | ${mk}`;
        let rec = F[key];
        if (!rec) {
          rec = F[key] = { key, rule: fd.rule, sig: fd.sig, pair: fd.pair || null, moment: mk, n: 0, runs: [], sizes: [], editions: [], profiles: [], routes: [], minutes: [], labels: [], owner: fd.owner || '', detail: fd.detail, font: fd.font, size: fd.size, first: null, shot: null };
        }
        rec.n++;
        const push = (k, v) => { if (!rec[k].includes(v)) rec[k].push(v); };
        push('runs', job.id); push('sizes', row.size); push('editions', job.edition); push('profiles', job.profile); push('routes', job.route.split(',')[4]);
        if (rec.minutes.length < 40) rec.minutes.push(Math.round(t / 6) / 10);
        if (fd.label && rec.labels.length < 6 && !rec.labels.includes(fd.label)) rec.labels.push(fd.label);
        if (fd.size != null) rec.size = Math.min(rec.size ?? 99, fd.size);
        if (fd.edge === 'corner' || (fd.edge === 'edge' && rec.edge !== 'corner')) rec.edge = fd.edge;
        if (!seenHere.has(key)) { seenHere.add(key); row.findings++; }
        if (!rec.first) {
          rec.first = { run: job.id, size: row.size, edition: job.edition, profile: job.profile, route: job.route, min: Math.round(t / 6) / 10, chapter: res.moment.chapter, buys: res.moment.buys, card: res.moment.card, sheet: res.moment.sheet, tour: !!tour, detail: fd.detail, box: fd.box, other: fd.other || null, html: fd.html || '' };
          if (SHOTS) {
            try {
              for (let i = 0; i < 15 && !(await ev('window.__pics.ready(0)').catch(() => true)); i++) await sleep(100);
              await ev(`window.__audit.outline(${JSON.stringify([fd])})`);
              const shot = await pg.shot();
              await ev('window.__audit.clear()');
              const name = `f${String(++shotN).padStart(4, '0')}-${fd.rule}-${row.size}-${job.edition}${ENGINE === 'webkit' ? '-wk' : ''}.jpg`;
              writeFileSync(join(OUT, 'shots', name), shot);
              rec.shot = 'shots/' + name; row.shots++;
            } catch (e) { rec.shotError = String(e.message || e).slice(0, 120); }
          }
        }
      }
    };
    while (!done) {
      /* play EVERY seconds, then a snapshot, one 200 ms step (a tap's press to release), and the whole check */
      const tp0 = Date.now();
      const r = await ev(`window.__play.run(${EVERY})`);
      row.msPlay = (row.msPlay || 0) + Date.now() - tp0;
      t = r.t; done = r.done || t >= MAX_MIN * 60;
      /* the 200 ms of a tap: the game's own clock only, the scripted person presses nothing meanwhile, so whatever moves
       * moved by itself */
      const tc0 = Date.now();
      await ev('window.__audit.snap()');
      await ev('window.__vt.advance(200)');
      const moved = await ev('window.__audit.moved()');
      const res = await ev('window.__audit.check()');
      row.msCheck = (row.msCheck || 0) + Date.now() - tc0;
      /* the iPhone home screen tip: a player taps it away; the bot does at minute 3, after it has been audited */
      if (t > 180 && !row.tipGone) row.tipGone = await ev(`(() => { const b = document.getElementById('home-tip'); if (b) b.click(); return 1; })()`);
      res.findings.push(...moved);
      await record(res);
      /* a tour of the bottom bar: each tab opened, checked and closed again, as a player looks around */
      if (!done && t >= nextTour) {
        nextTour = t + TOUR;
        const tabs = await ev(`(() => { if (document.querySelector('#cards .backdrop:not(.corner):not([hidden]), #pause:not([hidden])')) return []; return [...document.querySelectorAll('#phone-tabs button[data-tab]')].filter((b) => !b.disabled && b.offsetParent).map((b) => b.dataset.tab); })()`);
        for (const tab of tabs) {
          const opened = await ev(`(() => { const b = document.querySelector('#phone-tabs button[data-tab="${tab}"]'); if (!b) return false; b.click(); return document.documentElement.getAttribute('data-phone-sheet') === '${tab}'; })()`);
          await ev('window.__vt.advance(200)');
          const tr = await ev('window.__audit.check()');
          if (!opened) tr.findings.push({ rule: 'tab-dead', sig: `nav#phone-tabs > button[tab=${tab}]`, label: tab, detail: 'the tab did not open its sheet', box: null });
          await record(tr, true);
          const closed = await ev(`(() => { const b = document.querySelector('#phone-tabs button[data-tab="${tab}"]'); if (document.documentElement.getAttribute('data-phone-sheet') === '${tab}') b?.click(); return !document.documentElement.hasAttribute('data-phone-sheet'); })()`);
          await ev('window.__vt.advance(200)');
          if (!closed) { const cr = await ev('window.__audit.check()'); cr.findings = [{ rule: 'sheet-stuck', sig: `#phone-sheet[tab=${tab}]`, label: tab, detail: 'pressing its tab again did not close the sheet', box: null }]; await record(cr, true); await ev(`(() => { document.querySelector('#phone-tabs button[aria-pressed=true]')?.click(); return 1; })()`); }
        }
        row.tours++;
      }
    }
    row.report = await ev('(() => { const r = window.__play.report(); return { t: Math.round(r.t), ended: r.ended, buys: r.buys, forks: r.forks, hudBlocked: r.hudBlocked, pressed: r.pressed }; })()');
  } catch (e) { row.fatal = String(e && e.message || e).slice(0, 300); }
  finally { await pg?.dispose(); }
  row.errors = (pg?.errors || []).slice(0, 5);
  row.wallS = Math.round((Date.now() - t0) / 1000);
  return row;
}

/* ---- the sweep ---- */
const jobs = [];
let n = 0;
for (const edition of EDITIONS) for (const size of SIZES) for (const route of ROUTES) for (const profile of PROFILES) jobs.push({ n: n++, id: `${ENGINE === 'webkit' ? 'wk-' : ''}${size.join('x')}-${edition}-${route.split(',')[4]}-${profile}`, size, edition, route, profile });
say(`${jobs.length} runs, ${JOBS} at a time, server ${PORT}, browser ${BROWSER}`);
const tStart = Date.now();
let next = 0;
async function worker(w) {
  let b = null;
  try {
    while (next < jobs.length) {
      const job = jobs[next++];
      b = await openBrowser(w);           // a fresh browser per run, closed (and the gate released) right after it
      const row = await oneRun(b, job);
      await b.close(); b = null;
      store.runs.push(row); save();
      say(`[${w}] ${row.id}: ${row.report ? `${Math.round(row.report.t / 60)} min, ended ${row.report.ended || 'no'}` : 'FATAL ' + row.fatal} ${row.checks} checks, ${row.findings} findings, ${row.shots} new pictures, ${row.wallS} s wall${row.errors.length ? ', page errors ' + row.errors.length : ''}`);
    }
  } catch (e) { say(`[${w}] worker failed: ${e.message}`); }
  finally { await b?.close(); }
}
await Promise.all(Array.from({ length: Math.min(JOBS, jobs.length) }, (_, i) => worker(i)));
(store.sweeps ||= []).push(store.sweep = { engine: ENGINE, at: new Date().toISOString(), wallS: Math.round((Date.now() - tStart) / 1000), jobs: jobs.length, sizes: SIZES.map((s) => s.join('x')), editions: EDITIONS, routes: ROUTES, profiles: PROFILES, maxmin: MAX_MIN, every: EVERY, tour: TOUR, browser: ENGINE === 'webkit' ? 'webkit (Playwright)' : BROWSER });
save();
server.close();
say(`done in ${store.sweep.wallS} s, ${Object.keys(F).length} distinct findings`);
buildReport();

/* ---------------------------------------------------------------- the report ---------------------------------------- */
function buildReport() {
  const st = JSON.parse(readFileSync(join(OUT, 'findings.json'), 'utf8'));
  let all = Object.values(st.findings);
  /* Things that move by design (the bouncing words, a word to catch: rule moving-target) are judged once each, as what they
   * drift over: every overlap or cover they take part in folds into one drift-over finding per mover, and their own edge,
   * notch and cover findings are dropped (they leave by themselves). */
  const movers = new Set(all.filter((f) => f.rule === 'moving-target').map((f) => f.sig));
  const strayRe = /\[fzOwner=stray\]/;
  const moverOf = (sg) => { if (!sg) return null; if (strayRe.test(sg)) return sg.slice(0, sg.search(strayRe) + '[fzOwner=stray]'.length); for (const m of movers) if (sg === m || sg.startsWith(m + ' > ')) return m; return null; };
  const drift = new Map();
  const keep = [];
  for (const f of all) {
    const self = moverOf(f.sig), other = moverOf(f.pair || f.first?.other?.sig);
    if (self && /^(safe-area|offscreen|covered|covered-part)$/.test(f.rule)) continue;
    if (/^(overlap|covered|covered-part)$/.test(f.rule) && (self || other)) {
      const m = self || other, victim = self ? (f.pair || f.first?.other?.sig) : f.sig;
      let d = drift.get(m);
      if (!d) drift.set(m, d = { key: 'drift-over | ' + m, rule: 'drift-over', sig: m, pair: null, moment: 'play', n: 0, runs: [], sizes: [], editions: [], profiles: [], routes: [], minutes: [], labels: [], victims: {}, first: null, shot: null });
      d.n += f.n; for (const k of ['runs', 'sizes', 'editions', 'profiles', 'routes']) for (const v of f[k]) if (!d[k].includes(v)) d[k].push(v);
      const vn = (victim || '?').split(' > ').pop(); d.victims[vn] = (d.victims[vn] || 0) + f.n;
      if (!d.shot && f.shot) { d.shot = f.shot; d.first = { ...f.first }; }
      continue;
    }
    keep.push(f);
  }
  for (const d of drift.values()) {
    const v = Object.entries(d.victims).sort((x, y) => y[1] - x[1]);
    d.labels = v.slice(0, 6).map(([k]) => k);
    d.detail = `drifts over ${v.length} control${v.length > 1 ? 's' : ''}: ${v.slice(0, 5).map(([k, c]) => `${k} (${c}x)`).join(', ')}`;
    if (d.first) d.first.detail = d.detail; else d.first = { detail: d.detail };
    keep.push(d);
  }
  all = keep;
  /* Findings a person looked at and cleared (OUT/cleared.json: { "rule|element sig": "why" }): out of the ranking and the
   * reel, listed at the end of FINDINGS.md with the reason. */
  let cleared = {};
  try { cleared = JSON.parse(readFileSync(join(OUT, 'cleared.json'), 'utf8')); } catch { /* none */ }
  const clearedOut = all.filter((f) => cleared[`${f.rule}|${f.sig}`]);
  all = all.filter((f) => !cleared[`${f.rule}|${f.sig}`]);
  const runs = st.runs.length || 1;
  const WEIGHT = { 'drift-over': 3, 'overscroll': 9, 'panel-offscreen': 7, 'no-label': 3, 'moving-target': 2, 'card-stuck': 10, 'covered': 8, 'tab-dead': 8, 'sheet-stuck': 8, 'moves': 7, 'card-stack': 6, 'offscreen': 6, 'safe-area': 5, 'covered-part': 4, 'text-clip': 4, 'overlap': 3, 'small-target': 2, 'text-spill': 2, 'text-ellipsis': 1 };
  /* the research lane (C/RESEARCH.md): taps near the edges and corners land less accurately than in the middle, so a
   * small or crowded target there weighs more */
  const EDGE = { corner: 2, edge: 1.5 };
  for (const f of all) f.score = Math.round((WEIGHT[f.rule] || 1) * (/small-target|overlap/.test(f.rule) ? EDGE[f.edge] || 1 : 1) * (1 + Math.log2(1 + f.runs.length)) * (1 + f.sizes.length / 5) * 10) / 10;
  all.sort((a, b) => b.score - a.score || b.n - a.n);
  all.forEach((f, i) => { f.id = 'A' + String(i + 1).padStart(3, '0'); });
  /* a hint where it is styled: the first rule naming the id or class of the finding's element */
  const srcs = [];
  const walk = (d) => { for (const e of readdirSync(d, { withFileTypes: true })) { const p = join(d, e.name); if (e.isDirectory()) { if (!/^(dev|tests|vendor|assets|audio|node_modules|sim)$/.test(e.name)) walk(p); } else if (/\.(css|js)$/.test(e.name)) srcs.push(p); } };
  try { walk(FUZZ); } catch { /* no tree */ }
  const texts = srcs.map((p) => ({ p, lines: readFileSync(p, 'utf8').split('\n') }));
  const hint = (sigStr) => {
    const last = sigStr.split(' > ').pop();
    const id = /#([\w-]+)/.exec(last)?.[1];
    const cls = /\.([\w-]+)/.exec(last)?.[1];
    const pats = id ? [new RegExp(`#${id}\\b`), new RegExp(`['"]${id}['"]`)] : cls ? [new RegExp(`\\.${cls}\\b`), new RegExp(`['" ]${cls}['" ]`)] : [];
    for (const re of pats) for (const { p, lines } of texts) { const i = lines.findIndex((l) => re.test(l)); if (i >= 0) return `${relative(FUZZ, p).replace(/\\/g, '/')}:${i + 1}`; }
    return '';
  };
  for (const f of all) f.hint = hint(f.sig);
  const index = all.map((f) => ({ id: f.id, rule: f.rule, picture: f.shot, size: f.first?.size, edition: f.first?.edition, minute: f.first?.min, moment: f.moment, element: f.sig, other: f.pair || f.first?.other?.sig || null, detail: f.first?.detail || f.detail, edge: f.edge || null, runs: f.runs.length, sizes: f.sizes, editions: f.editions, hint: f.hint, labels: f.labels }));
  writeFileSync(join(OUT, 'reel-index.json'), JSON.stringify({ made: new Date().toISOString(), runs: st.runs.length, sweep: st.sweep || null, findings: index }, null, 1));
  /* the data half of the report (the written half is REPORT.md, which links here) */
  const byRule = {};
  for (const f of all) { const r = byRule[f.rule] ||= { n: 0, runs: new Set() }; r.n++; f.runs.forEach((x) => r.runs.add(x)); }
  const L = [];
  L.push(`# Lane A layout audit: every finding, ranked`, '', `Made ${new Date().toISOString().slice(0, 16).replace('T', ' ')} UTC from ${st.runs.length} runs. Score = rule weight x how many runs x how many sizes. Picture paths are relative to this folder.`, '');
  L.push('| rule | distinct findings | runs it showed in |', '|---|---|---|');
  for (const [k, v] of Object.entries(byRule).sort((a, b) => b[1].n - a[1].n)) L.push(`| ${k} | ${v.n} | ${v.runs.size} of ${runs} |`);
  L.push('', '| id | rule | element | moment | runs | sizes | editions | first seen | detail | styled at | picture |', '|---|---|---|---|---|---|---|---|---|---|---|');
  const esc = (s) => String(s ?? '').replace(/\|/g, '\\|');
  for (const f of all) L.push(`| ${f.id} | ${f.rule} | \`${esc(f.sig)}\`${f.pair ? ` + \`${esc(f.pair)}\`` : ''}${f.labels.length ? ` "${esc(f.labels[0])}"` : ''} | ${esc(f.moment)} | ${f.runs.length} | ${f.sizes.join(' ')} | ${f.editions.join(' ')} | min ${f.first?.min} ${f.first?.size} ${f.first?.edition} | ${esc(f.first?.detail || f.detail)} | ${f.hint} | ${f.shot ? `[pic](${f.shot})` : ''} |`);
  /* how busy the screen gets: tappable things and pop-ups on screen by game minute (the research lane's minute-10 overload) */
  const dens = {};
  for (const r of st.runs) for (const [m, taps, pops] of r.series || []) { const k = `${r.edition} ${r.size}`; const b = Math.min(60, Math.floor(m / 5) * 5); const d = ((dens[k] ||= {})[b] ||= { taps: 0, pops: 0, n: 0, max: 0 }); d.taps += taps; d.pops += pops; d.n++; d.max = Math.max(d.max, taps); }
  const buckets = [...new Set(Object.values(dens).flatMap((d) => Object.keys(d).map(Number)))].sort((a, b) => a - b);
  L.push('', '## How busy the screen gets', '', 'Mean number of tappable things on screen (max in brackets), by game minute, all routes and play styles together.', '', `| edition size | ${buckets.map((b) => `min ${b}-${b + 5}`).join(' | ')} |`, `|---|${buckets.map(() => '---').join('|')}|`);
  for (const k of Object.keys(dens).sort()) L.push(`| ${k} | ${buckets.map((b) => (dens[k][b] ? `${Math.round(dens[k][b].taps / dens[k][b].n)} (${dens[k][b].max})` : '')).join(' | ')} |`);
  if (clearedOut.length) {
    L.push('', '## Cleared by hand (not in the ranking or the reel)', '', '| rule | element | moment | why |', '|---|---|---|---|');
    for (const f of clearedOut) L.push(`| ${f.rule} | \`${esc(f.sig)}\` | ${esc(f.moment)} | ${esc(cleared[`${f.rule}|${f.sig}`])} |`);
  }
  L.push('', '## Runs', '', '| run | minutes | ended | checks | findings | pictures | wall s | page errors |', '|---|---|---|---|---|---|---|---|');
  for (const r of st.runs) L.push(`| ${r.id} | ${r.report ? Math.round(r.report.t / 60) : 'FATAL'} | ${r.report?.ended || (r.fatal ? esc(r.fatal.slice(0, 60)) : 'no')} | ${r.checks} | ${r.findings} | ${r.shots} | ${r.wallS} | ${r.errors?.length || 0} |`);
  writeFileSync(join(OUT, 'FINDINGS.md'), L.join('\n') + '\n');
  /* the reel: one card per finding with its picture, filterable by rule and size */
  const rules = Object.keys(byRule);
  /* the reel: one card per rule + element (+ the other element), its best-scoring moment; the moments it also showed in
   * are counted under it. The first REEL_TOP open, the rest behind a button, so the owner reads the worst in 10 minutes. */
  const groups = new Map();
  for (const f of all) { const k = `${f.rule}|${f.sig}|${f.pair || ''}`; const g = groups.get(k); if (!g) groups.set(k, { top: f, more: [] }); else g.more.push(f); }
  const REEL_TOP = 120;
  const reel = [...groups.values()].filter((g) => g.top.shot);
  const cards = reel.map(({ top: f, more }, i) => `<figure data-rule="${f.rule}" data-size="${f.first.size}" data-ed="${f.first.edition}"${i >= REEL_TOP ? ' data-later hidden' : ''}><a href="${f.shot}" target="_blank"><img loading="lazy" src="${f.shot}" alt="${f.id}"></a><figcaption><b>${f.id}</b> <span class="r r-${f.rule}">${f.rule}</span>${f.edge ? ` <span class="r">${f.edge === 'corner' ? 'corner' : 'edge'}</span>` : ''}<br><code>${htm(f.sig.split(' > ').slice(-2).join(' > '))}</code>${f.labels[0] ? ` <q>${htm(f.labels[0])}</q>` : ''}<br>${htm(f.first.detail || '')}<br><small>${htm(f.moment)}${more.length ? ` (+${more.length} other moment${more.length > 1 ? 's' : ''})` : ''}, min ${f.first.min}, ${f.first.size} ${f.first.edition}; in ${f.runs.length} of ${runs} runs, ${f.sizes.length} sizes${f.hint ? `; ${htm(f.hint)}` : ''}</small></figcaption></figure>`).join('\n');
  const later = Math.max(0, reel.length - REEL_TOP);
  const html = `<!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Layout audit reel</title>
<style>:root{--bg:#f6f2ee;--ink:#1d1a22;--card:#fff;--line:#d9d0c8}@media (prefers-color-scheme:dark){:root{--bg:#16141a;--ink:#eee8f0;--card:#222029;--line:#3a3542}}
body{margin:0;padding:16px;background:var(--bg);color:var(--ink);font:14px/1.4 system-ui,sans-serif}h1{font-size:20px;margin:0 0 4px}p{margin:4px 0 12px;max-width:70ch}
.bar{position:sticky;top:0;background:var(--bg);padding:8px 0;z-index:2;display:flex;flex-wrap:wrap;gap:6px}.bar button{border:1px solid var(--line);background:var(--card);color:var(--ink);border-radius:14px;padding:4px 10px;font:inherit;cursor:pointer}.bar button.on{background:#e0002a;color:#fff;border-color:#e0002a}
.grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(230px,1fr));gap:12px}figure{margin:0;background:var(--card);border:1px solid var(--line);border-radius:10px;overflow:hidden}figure img{width:100%;display:block;background:#000}figcaption{padding:8px;font-size:12.5px}code{font-size:11.5px;word-break:break-all}.r{display:inline-block;padding:0 6px;border-radius:8px;background:#e0002a22;font-weight:600}small{opacity:.75}</style></head><body>
<h1>T&amp;C phone layout audit: the reel</h1><p>One picture per finding (rule + element), the worst first; the first ${Math.min(REEL_TOP, reel.length)} of ${reel.length} show, a rule button shows all of that rule. Red box = the thing the finding is about, blue box = the other thing (what covers it, what it overlaps, or what the finger lands on after a move), the striped bands = notch and home bar. ${st.runs.length} runs; the full table is FINDINGS.md and the reading is REPORT.md.</p>
<div class="bar"><button class="on" data-f="*">all</button>${rules.map((r) => `<button data-f="${r}">${r} (${byRule[r].n})</button>`).join('')}</div>
<div class="grid">${cards}</div>${later ? `<p><button id="later" style="font:inherit;padding:6px 14px;border-radius:14px;border:1px solid var(--line);background:var(--card);color:var(--ink);cursor:pointer">Show the other ${later}</button></p>` : ''}
<script>document.querySelectorAll('.bar button').forEach(b=>b.onclick=()=>{document.querySelectorAll('.bar button').forEach(x=>x.classList.toggle('on',x===b));const f=b.dataset.f;document.querySelectorAll('figure').forEach(g=>g.hidden=!(f==='*'?!g.hasAttribute('data-later'):g.dataset.rule===f));});const L=document.getElementById('later');if(L)L.onclick=()=>{document.querySelectorAll('figure[data-later]').forEach(g=>{g.hidden=false;g.removeAttribute('data-later');});L.remove();};</script></body></html>`;
  writeFileSync(join(OUT, 'reel.html'), html);
  console.error(`report: ${all.length} findings, ${all.filter((f) => f.shot).length} pictures -> ${OUT}`);
}
function htm(s) { return String(s ?? '').replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;'); }
