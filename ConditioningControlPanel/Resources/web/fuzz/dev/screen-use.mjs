// dev/screen-use.mjs - the screen-use survey of the phone beta (lane D, handoff-1130/tc-playtest/BRIEF.md). DEV ONLY.
//
//   node dev/screen-use.mjs [out folder]            every set below, both editions
//   SETS=wk-390,cr-360 EDITIONS=full node dev/screen-use.mjs out
//
// Drives the REAL game on dev/measure-page.js's stepped clock (timers, rAF and time are the page's own, advanced from here),
// in phone mode (touch, mobile viewport, an iPhone user agent, ?phone-shell=1 so the cockpit is built the way a phone builds
// it), with real Scrolller pictures in every picture surface through the private capture kit (host.js at document start,
// the CDN urls answered from the local reviewed copy; nothing reaches the network). Muted, temp profiles, audio requests
// refused. The run is bought on the game's own Journey shop row by row (the way dev/hectic-perf.mjs and the phone bench
// build MID and LATE), with the stepped clock running 2 s and taps between purchases so each arrival really happens.
// At every major screen state it takes a screenshot (JPEG) and dev/screen-use-page.js measures how the screen is spent:
//   start (the first button), the phone notice, first taps, the first card, each new toy or game arriving, the first
//   picture screen, each chapter, MID busy (32 rows, tapping), the shop open, a docked toy opened from the strip, LATE
//   hectic (the plan's last row, tapping), the late shop, the Expo door (small: the locked tile's door card; full: the
//   llama ending's wormhole, a fresh page with everything granted), and the route's ending.
// Sets (engine-width): wk-390 wk-375 (WebKit, the testers' iPhones), cr-360 cr-412 cr-430 (Chromium = Chrome), cr-390 cr-375.
// Env: SETS EDITIONS (small,full) ROUTE (slides|feed) DPR (2) Q (jpeg quality, 62) MID_BUYS (32) PORT (8943) PICS_KIT PW
//   CHROME (path) ONLY (comma list of state names to keep) STEP_S (2, seconds of clock between purchases)
// Output: <out>/<set>-<edition>/<nn>-<state>.jpg and <out>/data.json (every measurement). No telemetry: nothing is sent
// anywhere; the page is served from this tree by dev/serve.mjs, started and killed here by PID.
import { spawn } from 'node:child_process';
import { readFileSync, writeFileSync, mkdirSync, existsSync } from 'node:fs';
import { join, extname } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

const HERE = fileURLToPath(new URL('.', import.meta.url));
const env = process.env;
const OUT = process.argv[2] || join(HERE, '..', 'dev-captures', 'screen-use');
const PW = env.PW || 'C:/Users/Admin/glop-art/draft01/web/node_modules/playwright-core/index.mjs';
const CHROME = env.CHROME || 'C:/Program Files/Google/Chrome/Application/chrome.exe';
const PICS_KIT = env.PICS_KIT || 'C:/Projects/ccp-trailer/tc-news-ad/rough3/rig/pics';
const PORT = Number(env.PORT || 8943);
const DPR = Number(env.DPR || 2), Q = Number(env.Q || 62), MID_BUYS = Number(env.MID_BUYS || 32), STEP_S = Number(env.STEP_S || 2);
const ROUTES = {
  slides: { f1: 'eyes', f2: 'sweet', f3: 'slides', f4: 'sell', f5: 'trance' },
  feed: { f1: 'eyes', f2: 'strict', f3: 'scroll', f4: 'sell', f5: 'goon' },
};
const ROUTE = ROUTES[env.ROUTE] ? env.ROUTE : 'slides';
/* lane P (Christmas update, 2026-12-16): F5 picks the theme (the fifth fork); PROBE=1 adds dev/declutter-probe.js and
   measures the counter's contrast (dev/declutter-contrast.mjs) at every state; QUIZ=1 asks EMI's quiz after LATE */
if (env.F5) ROUTES[ROUTE].f5 = env.F5;
const PROBE = env.PROBE === '1', QUIZ = env.QUIZ === '1';
/* css px per mm of glass, from each phone's screen width in mm (for the thumb zones) */
const SETS = {
  'wk-390': { engine: 'webkit', W: 390, H: 844, mm: 390 / 64.2, label: 'iPhone 12-14 (WebKit)' },
  'wk-375': { engine: 'webkit', W: 375, H: 667, mm: 375 / 58.5, label: 'iPhone SE (WebKit)' },
  'cr-360': { engine: 'chromium', W: 360, H: 780, mm: 360 / 64.5, label: 'small Android (Chrome)' },
  'cr-412': { engine: 'chromium', W: 412, H: 915, mm: 412 / 68.0, label: 'Pixel (Chrome)' },
  'cr-430': { engine: 'chromium', W: 430, H: 932, mm: 430 / 71.5, label: 'iPhone Pro Max (Chrome)' },
  'cr-390': { engine: 'chromium', W: 390, H: 844, mm: 390 / 64.2, label: 'iPhone 12-14 (Chrome)' },
  'cr-375': { engine: 'chromium', W: 375, H: 667, mm: 375 / 58.5, label: 'iPhone SE (Chrome)' },
  'cr-1280': { engine: 'chromium', W: 1280, H: 800, mm: 1280 / 300, label: 'desktop (Chrome)', desktop: true },   // lane P: no phone shell
};
const setNames = (env.SETS || 'wk-390,wk-375,cr-360,cr-412,cr-430').split(',').map((s) => s.trim()).filter((s) => SETS[s]);
const editions = (env.EDITIONS || 'small,full').split(',').map((s) => s.trim()).filter((s) => s === 'small' || s === 'full');
const ONLY = env.ONLY ? new Set(env.ONLY.split(',')) : null;
const UA = 'Mozilla/5.0 (iPhone; CPU iPhone OS 18_1 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.1 Mobile/15E148 Safari/604.1';
const UA_ANDROID = 'Mozilla/5.0 (Linux; Android 14; Pixel 7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/142.0.0.0 Mobile Safari/537.36';
const TOYS = ['wheel', 'mini_slots', 'quiz', 'mini_race', 'boxes', 'mini_breakout', 'mini_deep', 'toy_box', 'dispenser'];
const PICS_FIRST = ['v_frame', 'd_scroll', 'b_frame'];
const say = (s) => console.error(new Date().toISOString().slice(11, 19), s);
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

mkdirSync(OUT, { recursive: true });
const measureSrc = readFileSync(join(HERE, 'measure-page.js'), 'utf8');
const suSrc = readFileSync(join(HERE, 'screen-use-page.js'), 'utf8');
const probeSrc = PROBE ? readFileSync(join(HERE, 'declutter-probe.js'), 'utf8') : '';
const { counterContrast } = PROBE ? await import('./declutter-contrast.mjs') : {};

/* the picture kit, Playwright side (as dev/tap-hitch.mjs does for WebKit): host.js at document start, CDN urls from disk */
const shim = await import(pathToFileURL(join(PICS_KIT, 'shim.mjs')).href);
const list = JSON.parse(readFileSync(join(shim.PICS_DIR, 'list.json'), 'utf8'));
if (!list.reviewed) throw new Error('the picture list is not the reviewed one');
const MIME = { '.jpg': 'image/jpeg', '.jpeg': 'image/jpeg', '.png': 'image/png', '.webp': 'image/webp', '.gif': 'image/gif', '.mp4': 'video/mp4', '.webm': 'video/webm' };
const byPath = new Map(), rows = [];
for (const r of list.rows) { const mime = MIME[extname(r.file).toLowerCase()] || 'application/octet-stream'; byPath.set(new URL(r.url).pathname, { file: join(shim.PICS_DIR, r.file), mime }); rows.push({ url: r.url, kind: r.kind === 'clip' ? 'video' : 'image', mime }); }
const hostSrc = (edition) => readFileSync(join(PICS_KIT, 'host.js'), 'utf8').replace('__PICS_ROWS__', () => JSON.stringify(rows)).replace('__PICS_OPTS__', () => JSON.stringify({ edition, identity: null, seed: 'screen-use' }));
const bufs = new Map();
const fileOf = (p) => { if (!bufs.has(p)) bufs.set(p, readFileSync(p)); return bufs.get(p); };

/* the server: dev/serve.mjs, ours, killed by PID */
const server = spawn(process.execPath, [join(HERE, 'serve.mjs'), String(PORT)], { stdio: 'ignore' });
await sleep(600);

const pw = await import(pathToFileURL(PW).href);
const browsers = {};
async function browserFor(engine) {
  if (browsers[engine]) return browsers[engine];
  browsers[engine] = engine === 'webkit'
    ? await pw.webkit.launch({ headless: true })
    : await pw.chromium.launch({ headless: true, executablePath: CHROME, args: ['--mute-audio', '--autoplay-policy=no-user-gesture-required'] });
  return browsers[engine];
}

/* MUTED, every engine (owner 2026-11-30, "pls test with audio muted"; WebKit has no --mute-audio switch): every clip is
   muted before it plays, an AudioContext stays suspended, and the routes below refuse every sound file. Lane A's WK_MUTE
   (dev/layout-audit.mjs). Checked before each survey by MUTE_CHECK. */
const MUTE = `(() => { const hush = (e) => { const m = e.target; if (m instanceof HTMLMediaElement && (!m.muted || m.volume)) { m.muted = true; m.volume = 0; } }; for (const t of ['play', 'playing', 'volumechange', 'loadstart']) document.addEventListener(t, hush, true); const p = HTMLMediaElement.prototype.play; HTMLMediaElement.prototype.play = function () { this.muted = true; this.volume = 0; return p.call(this); };
  window.__suCtx = []; for (const k of ['AudioContext', 'webkitAudioContext']) { const A = window[k]; if (!A) continue; const M = class extends A { constructor(...a) { super(...a); window.__suCtx.push(this); try { this.suspend(); } catch (e) {} } resume() { return Promise.resolve(); } }; window[k] = M; } })();`;
const MUTE_CHECK = `(() => { const media = [...document.querySelectorAll('audio, video')]; const loud = media.filter((m) => !m.muted && m.volume > 0).length; const ctx = (window.__suCtx || []).map((c) => c.state); let probe = 'none'; try { const A = window.AudioContext || window.webkitAudioContext; const c = new A(); probe = c.state; window.__suCtx.pop(); c.close(); } catch (e) { probe = 'error'; } return { media: media.length, loud, contexts: ctx.length, running: ctx.filter((s) => s === 'running').length, probe }; })()`;

async function openPage(set, edition, { notice = true } = {}) {
  const S = SETS[set];
  const browser = await browserFor(S.engine);
  const ctx = await browser.newContext(S.desktop ? { viewport: { width: S.W, height: S.H }, deviceScaleFactor: Math.min(DPR, 1) } : { viewport: { width: S.W, height: S.H }, screen: { width: S.W, height: S.H }, deviceScaleFactor: DPR, isMobile: S.engine !== 'firefox', hasTouch: true,
    userAgent: S.engine === 'webkit' || /390|375|430/.test(set) ? UA : UA_ANDROID });
  await ctx.addInitScript(MUTE);   // on the context: every page it ever opens is muted
  const page = await ctx.newPage();
  const errors = [];
  page.on('pageerror', (e) => errors.push(String(e.message).slice(0, 200)));
  await page.addInitScript(measureSrc);
  await page.addInitScript('window.__seed(7)');
  await page.addInitScript(suSrc);
  if (PROBE) await page.addInitScript(probeSrc);
  await page.addInitScript(`try { localStorage.setItem('fuzz:home-tip', '1'); ${notice ? '' : "localStorage.setItem('fuzz:phone-notice', '1');"} } catch (e) {}`);
  await page.addInitScript(hostSrc(edition));
  let served = 0;
  await ctx.route(/^https?:\/\/(?!127\.0\.0\.1)/, (route) => route.abort('blockedbyclient'));   // first: a later route wins
  await ctx.route(/\.(mp3|wav|ogg|m4a)(\?|$)/, (route) => route.abort());
  await ctx.route(/scrolller\.com\//, async (route) => {
    const req = route.request(); const e = byPath.get(new URL(req.url()).pathname);
    if (!e) return route.abort('blockedbyclient');
    const buf = fileOf(e.file), total = buf.length; served++;
    const head = { 'content-type': e.mime, 'accept-ranges': 'bytes', 'access-control-allow-origin': '*', 'cache-control': 'max-age=86400' };
    const mm = /bytes=(\d*)-(\d*)/.exec(req.headers().range || '');
    if (mm && (mm[1] !== '' || mm[2] !== '')) { const start = mm[1] === '' ? Math.max(0, total - Number(mm[2])) : Math.min(Number(mm[1]), total - 1); const end = mm[1] !== '' && mm[2] !== '' ? Math.min(total - 1, Number(mm[2])) : total - 1; return route.fulfill({ status: 206, headers: { ...head, 'content-range': `bytes ${start}-${end}/${total}` }, body: buf.subarray(start, end + 1) }); }
    return route.fulfill({ status: 200, headers: head, body: buf });
  });
  await page.goto(`http://127.0.0.1:${PORT}/fuzz/index.html?fresh=1&edition=${edition}${S.desktop ? '' : '&phone-shell=1'}`);
  for (let i = 0; i < 600; i++) {
    if (await page.evaluate(() => { window.__vt.advance(50); return !!(window.fuzz && window.fuzz.tips); }).catch(() => false)) break;
    await sleep(25);
  }
  return { page, ctx, errors, served: () => served };
}

/* the clock: seconds of game time in 100 ms steps, tapping the main button `taps` times a second (synthetic pointerdown,
   as dev/measure-page.js taps), letting the page breathe between batches so images decode and layout settles */
async function run(page, secs, taps = 0) {
  await page.evaluate(async ([secs, taps]) => {
    const btn = () => document.getElementById('btn');
    let debt = 0;
    for (let i = 0; i < secs * 10; i++) {
      window.__vt.advance(100);
      debt += taps / 10;
      while (debt >= 1) { debt -= 1; const b = btn(); if (!b) break; const r = b.getBoundingClientRect(); b.dispatchEvent(new PointerEvent('pointerdown', { bubbles: true, cancelable: true, clientX: r.left + r.width / 2, clientY: r.top + r.height / 2, button: 0, pointerId: 1, pointerType: 'touch', isPrimary: true })); b.dispatchEvent(new PointerEvent('pointerup', { bubbles: true, cancelable: true, clientX: r.left + r.width / 2, clientY: r.top + r.height / 2, button: 0, pointerId: 1, pointerType: 'touch', isPrimary: true })); }
      const p = document.getElementById('pause'); if (p && !p.hidden && window.fuzz) window.fuzz.ui.resume();
      if (i % 5 === 4) await new Promise((r) => { const ch = new MessageChannel(); ch.port1.onmessage = () => r(); ch.port2.postMessage(0); });   // setTimeout is the stepped clock's
    }
  }, [secs, taps]);
}
/* what a card is, if one is up */
const CARD = `(() => { const c = [...document.querySelectorAll('#cards .backdrop .card, .legal-win, .door-card, .tc')].find((x) => { const r = x.getBoundingClientRect(); return r.width > 2 && r.height > 2 && getComputedStyle(x).visibility !== 'hidden'; }); return c ? (c.querySelector('h1,h2,h3,b,.title,.card-title') || c).textContent.replace(/\\s+/g, ' ').trim().slice(0, 60) : null; })()`;
/* answer every card the way a player moving on would: the last enabled button of the top card (the picture card: Scrolller) */
const CLEAR = `(() => { let n = 0; for (let k = 0; k < 6; k++) { const b = [...document.querySelectorAll('#cards .backdrop:not(.corner) .card-buttons button, #cards .backdrop .card button, .tc [data-pick=scrolller], .tc [data-pick=none], .tc [data-accept], .door-card [data-door=back]')].filter((x) => !x.disabled && x.getBoundingClientRect().width > 0).pop(); if (!b) break; b.click(); n++; } return n; })()`;
/* one Journey row, bought the way the bench builds a run (dev/hectic-perf.mjs BUILD): the goal, a fork the route's way */
const BUY_ONE = (route) => `(() => {
  const f = window.fuzz, e = f.engine, want = ${JSON.stringify(route)};
  const sh = e.shop(8); let goal = sh.goal;
  if (goal && goal.kind === 'fork') goal = (sh.rows || []).find((it) => it.kind !== 'fork' && it.kind !== 'end') || goal;
  if (!goal) return { stop: 'empty' };
  if (goal.kind === 'end') return { stop: 'end', id: goal.id };
  f.add(e.price(goal.id) + 10);
  if (goal.kind === 'fork') { const lanes = Object.keys(f.forks[goal.id]?.opts || {}); const r = f.pick(goal.id, lanes.includes(want[goal.id]) ? want[goal.id] : lanes[0]); return { fork: goal.id, ok: !!(r && r.ok) }; }
  const r = f.buy(goal.id, goal.options && goal.options[0] && goal.options[0][0]);
  return { id: goal.id, ok: !!(r && r.ok), kind: goal.kind };
})()`;
const CHAPTER = `(() => { const s = window.fuzz.state; const purchases = s.buys - Object.keys(s.picks).length; const ends = [14, 28, 49, 77, 102, 124, 144]; const k = ends.findIndex((e) => purchases < e); return k < 0 ? 6 : k; })()`;
/* real touch on an element's centre (falls back to a click when the centre is covered: noted) */
async function touch(page, sel) {
  const at = await page.evaluate((sel) => { const e = typeof sel === 'string' ? document.querySelector(sel) : null; if (!e) return null; const r = e.getBoundingClientRect(); if (r.width < 1) return null; const x = r.left + r.width / 2, y = r.top + r.height / 2; const h = document.elementFromPoint(x, y); return { x, y, ok: !!(h && (h === e || e.contains(h))) }; }, sel);
  if (!at) return 'absent';
  if (at.ok) { await page.touchscreen.tap(at.x, at.y); return 'tap'; }
  await page.evaluate((sel) => document.querySelector(sel)?.click(), sel);
  return 'covered-click';
}

const data = { at: new Date().toISOString(), route: ROUTE, dpr: DPR, sets: {}, method: 'dev/screen-use-page.js' };
const dataPath = join(OUT, 'data.json');
if (existsSync(dataPath)) { try { const old = JSON.parse(readFileSync(dataPath, 'utf8')); Object.assign(data.sets, old.sets || {}); } catch { /* fresh */ } }

async function snap(ctxRec, page, state, note = '') {
  if (ONLY && !ONLY.has(state)) return;
  const n = (ONLY ? 'r' : '') + String(ctxRec.shots.length + 1).padStart(2, '0');
  const file = `${n}-${state}.jpg`;
  await sleep(120);
  await page.screenshot({ path: join(ctxRec.dir, file), type: 'jpeg', quality: Q });
  const m = await page.evaluate((o) => window.__su.measure(o), { pxPerMm: ctxRec.mm, tag: state });
  m.file = `${ctxRec.key}/${file}`; m.state = state; m.note = note; m.card = await page.evaluate(CARD).catch(() => null);
  if (PROBE) {
    m.probe = await page.evaluate(() => window.__dc.probe()).catch((e) => ({ error: String(e.message || e).slice(0, 200) }));
    m.contrast = await counterContrast(page, m.probe?.counter, DPR).catch((e) => ({ error: String(e.message || e).slice(0, 200) }));
    const b = m.probe?.badges, q = m.probe?.quiz, c = m.contrast;
    say(`    probe: badges ${b?.n} (red ${b?.red}) | quiz ${q?.card ? 'on, covers ' + (q.coveredToys.join(',') || 'no toy') : q?.waiting ? 'waiting' : 'none'} | copies ${m.probe?.copies?.n} | contrast p5 ${c?.p5} min ${c?.min} median ${c?.median}`);
  }
  ctxRec.shots.push(m);
  say(`  ${ctxRec.key} ${state}: use ${m.area.useNow}% empty ${m.area.empty}% ctl ${m.thumb.n} (<44 ${m.thumb.under44}) tiny ${m.text.under12} ${note}`);
}

async function survey(set, edition) {
  const S = SETS[set], key = `${set}-${edition}`;
  const dir = join(OUT, key); mkdirSync(dir, { recursive: true });
  const rec = { key, set, edition, label: S.label, W: S.W, H: S.H, engine: S.engine, mm: S.mm, dir, shots: [], log: [] };
  const t0 = Date.now();
  say(`${key}: ${S.label} ${S.W}x${S.H}`);
  const { page, ctx, errors, served } = await openPage(set, edition);
  try {
    await run(page, 1);
    rec.muteAtStart = await page.evaluate(MUTE_CHECK);
    if (rec.muteAtStart.loud || rec.muteAtStart.running || rec.muteAtStart.probe === 'running') throw new Error('not muted ' + JSON.stringify(rec.muteAtStart));
    await snap(rec, page, 'start', 'before the first tap');
    await run(page, 5);
    if (await page.evaluate(CARD)) await snap(rec, page, 'notice', 'the one-time phone notice');
    await page.evaluate(CLEAR);
    await run(page, 8, 4);
    await page.evaluate(CLEAR); await run(page, 1);
    await snap(rec, page, 'first-taps', '8 s of tapping');
    /* the iPhone "add to Home Screen" tip stays until it is tapped: a tester taps it away once (?fresh shows it every load) */
    rec.homeTip = await page.evaluate(() => { const t = document.getElementById('home-tip'); if (!t) return null; const r = t.getBoundingClientRect(), b = document.getElementById('btn').getBoundingClientRect(); t.click(); return { y: Math.round(r.top), h: Math.round(r.height), gapToButton: Math.round(r.top - b.bottom) }; });
    let chapter = await page.evaluate(CHAPTER), buys = 0, cardShot = false, picsShot = false, midDone = false, stop = null, toyOpenShot = false;
    const seen = new Set(await page.evaluate(() => Object.keys(window.fuzz.state.owned)));
    for (let n = 0; n < 400; n++) {
      const r = await page.evaluate(BUY_ONE(ROUTES[ROUTE]));
      if (r.stop) { stop = r; break; }
      if (r.id && r.ok) buys++;
      rec.log.push(r.id || r.fork);
      await run(page, STEP_S, 4);
      const owned = await page.evaluate(() => Object.keys(window.fuzz.state.owned));
      const fresh = owned.filter((id) => !seen.has(id)); fresh.forEach((id) => seen.add(id));
      const card = await page.evaluate(CARD);
      if (card && !cardShot) { cardShot = true; await snap(rec, page, 'popup', `a card: ${card}`); }
      await page.evaluate(CLEAR);
      const toy = fresh.find((id) => TOYS.includes(id));
      const pic = fresh.find((id) => PICS_FIRST.includes(id));
      if (toy || (pic && !picsShot)) { await run(page, 2, 2); await page.evaluate(CLEAR); await run(page, 0.5); }
      if (toy) await snap(rec, page, `toy-${toy}`, `${toy} arrived (row ${buys})`);
      if (pic && !picsShot) { picsShot = true; await snap(rec, page, 'pictures', `${pic} arrived (row ${buys})`); }
      const k = await page.evaluate(CHAPTER);
      if (k !== chapter) { chapter = k; await page.evaluate(CLEAR); await run(page, 1); await snap(rec, page, `chapter-${k + 1}`, `chapter ${k + 1} begins (row ${buys})`); }
      if (!midDone && buys >= MID_BUYS) {
        midDone = true;
        await page.evaluate(CLEAR);
        await run(page, 4, 8);
        await snap(rec, page, 'mid-busy', `${buys} rows, tapping 8 a second`);
        if (await touch(page, '#ck-shop') !== 'absent') { await run(page, 1); await snap(rec, page, 'shop-open', 'the Shop button pressed'); if (await touch(page, '#ck-shopgrid > .row') === 'tap') { await run(page, 0.6); await snap(rec, page, 'shop-tile', 'a tile in the Shop sheet tapped once (lane S)'); } await touch(page, '#ck-shop'); await page.evaluate(CLEAR); await run(page, 1); }
      }
      if (!toyOpenShot && buys >= MID_BUYS) {
        const pill = await page.evaluate(() => { const p = [...document.querySelectorAll('#ck-pills .dk-chip')]; const i = p.findIndex((x) => !x.classList.contains('on')); if (i < 0) return null; p[i].setAttribute('data-su-pill', '1'); p[i].scrollIntoView({ inline: 'nearest' }); return p[i].textContent.trim().slice(0, 30); });
        if (pill) { toyOpenShot = true; await touch(page, '[data-su-pill]'); await run(page, 1.5); await snap(rec, page, 'strip-open', `"${pill}" opened from the strip`); await page.evaluate(() => document.querySelector('.ck-x')?.click()); await page.evaluate(CLEAR); await run(page, 1); }
      }
    }
    /* LATE: the plan's last row; the rows the shop stopped offering are granted in plan order (the bench's real late run) */
    await page.evaluate(async () => {
      const f = window.fuzz, J = await import('/fuzz/sim/journey.js'), E = await import('/fuzz/sim/economy.js'), st = f.state;
      for (const x of J.buildPlan(st.picks, undefined, 1, E.fateOf(st), E.runEdition(st))) {
        if (x.item.kind !== 'item' || x.rank || x.item.options || E.count(st, x.item.id) >= x.occurrence) continue;
        try { f.grant(x.item.id); } catch (e) { /* locked here */ }
      }
    });
    await run(page, 3, 4); await page.evaluate(CLEAR);
    await run(page, 4, 8);
    await snap(rec, page, 'late-hectic', `the plan's last row (${stop ? stop.stop + ' ' + (stop.id || '') : 'no stop'}), tapping 8 a second`);
    if (QUIZ) {   // lane P: EMI's quiz asked on the late screen (the way dev/quiz-drive.mjs asks it), then 12 s later
      const asked = await page.evaluate(() => { const q = window.fuzz.engine.scopes.get('quiz'); if (!q?.ret?.ask) return false; q.ret.close?.(); q.ret.ask('none'); return true; });
      if (asked) { await run(page, 1.5, 4); await snap(rec, page, 'late-quiz', 'the quiz asked on the late screen, 1.5 s on'); await run(page, 12, 4); await snap(rec, page, 'late-quiz-later', 'the quiz, 13.5 s on'); }
    }
    if (await touch(page, '#ck-shop') !== 'absent') { await run(page, 1); await snap(rec, page, 'late-shop', 'the Shop button pressed, late'); await touch(page, '#ck-shop'); await page.evaluate(CLEAR); await run(page, 1); }
    /* small: the locked tile opens the door card (the Expo door of the small edition) */
    if (edition === 'small') {
      const find = () => page.evaluate(() => { const t = document.querySelector('#locked-tile, .fate-locked'); if (!t) return null; t.setAttribute('data-su-door', '1'); t.scrollIntoView({ block: 'nearest' }); const r = t.getBoundingClientRect(); return { w: r.width, y: Math.round(r.top) }; });
      let tile = await find(), via = 'on the page';
      if (!tile || tile.w < 2 || tile.y > SETS[set].H) { await touch(page, '#ck-shop'); await run(page, 1); tile = await find(); via = 'inside the Shop sheet'; }
      rec.lockedTile = tile ? { ...tile, via } : null;
      if (tile && tile.w >= 2) { const how = await touch(page, '[data-su-door]'); await run(page, 1.5); await snap(rec, page, 'door', `the locked tile pressed (${via}, ${how}): the door card`); await page.evaluate(CLEAR); await run(page, 1); if (via !== 'on the page') { await touch(page, '#ck-shop'); await run(page, 1); } }
      else rec.log.push('no locked tile found');
    }
    /* the route's ending, bought */
    const end = stop && stop.stop === 'end' ? stop.id : await page.evaluate(() => { const f = window.fuzz, own = f.state.owned; const ends = f.items.filter((i) => i.kind === 'end' && i.group === 'run' && i.id !== 'onemore' && (i.req || []).every((r) => own[r])); return (ends.find((i) => i.id !== 'drop') || ends[0] || {}).id || null; });
    rec.ending = end;
    if (end) {
      /* bought the way the shop buys it; when the shop refuses (an ending can wait on its own press), the game's own
         dev door window.fuzz.end(id), which runs the same ending */
      rec.endHow = await page.evaluate((id) => { const f = window.fuzz; f.add(f.engine.price(id) * 2 + 10); const r = f.buy(id); if (f.state.ended) return 'bought'; f.end(id); return 'fuzz.end (' + (r && (r.why || r.reason || r.ok)) + ')'; }, end);
      await run(page, 4);
      await snap(rec, page, 'ending', `${end} bought: the ending`);
      await run(page, 12);
      await snap(rec, page, 'ending-later', `${end}, 16 s later`);
    }
  } catch (e) { rec.log.push('ERROR ' + (e.message || e)); say(`  ${key} ERROR ${e.message}`); }
  rec.mute = await page.evaluate(MUTE_CHECK).catch(() => null);
  if (rec.mute && (rec.mute.loud || rec.mute.running)) say(`  ${key} NOT MUTED ${JSON.stringify(rec.mute)}`);
  rec.errors = errors.slice(0, 8); rec.pics = served();
  await ctx.close();
  /* full: the Expo door, a fresh page with everything granted, then the llama ending's wormhole */
  if (edition === 'full' && (!ONLY || ONLY.has('expo-door'))) {
    const p2 = await openPage(set, edition, { notice: false });
    try {
      await run(p2.page, 2); await p2.page.evaluate(CLEAR);
      await p2.page.evaluate(async (route) => {
        const f = window.fuzz; for (const [k, v] of Object.entries(route)) { try { f.add(1e15); f.pick(k, v); } catch (e) { /* later */ } }
        for (const i of f.items) { if (i.kind !== 'item' || /^go_|hive|onemore/.test(i.id) || f.state.owned[i.id]) continue; try { f.grant(i.id); } catch (e) { /* locked */ } }
      }, ROUTES[ROUTE]);
      await run(p2.page, 3, 2); await p2.page.evaluate(CLEAR); await run(p2.page, 1);
      await p2.page.evaluate(() => window.fuzz.end('ll_end'));
      await run(p2.page, 3);
      await snap(rec, p2.page, 'expo-door', 'the llama ending: the wormhole, the door into the Expo');
    } catch (e) { rec.log.push('EXPO ERROR ' + (e.message || e)); }
    await p2.ctx.close();
  }
  rec.wallS = Math.round((Date.now() - t0) / 1000);
  delete rec.dir;
  const old = data.sets[key];
  if (ONLY && old) { const keep = old.shots.filter((m) => !ONLY.has(m.state)); old.shots = [...keep, ...rec.shots]; Object.assign(old, { ending: rec.ending ?? old.ending, endHow: rec.endHow ?? old.endHow }); }
  else data.sets[key] = rec;
  writeFileSync(dataPath, JSON.stringify(data, null, 1));
  say(`${key}: ${rec.shots.length} states in ${rec.wallS} s, ${rec.pics} pictures served, errors ${rec.errors.length}`);
}

try {
  for (const set of setNames) for (const ed of editions) await survey(set, ed);
} finally {
  for (const b of Object.values(browsers)) { try { await b.close(); } catch { /* gone */ } }
  try { server.kill(); } catch { /* gone */ }
}
say(`done: ${dataPath}`);
