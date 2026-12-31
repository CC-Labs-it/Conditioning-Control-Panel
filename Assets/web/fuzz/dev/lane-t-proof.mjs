// dev/lane-t-proof.mjs - before / after stills and numbers for lane T of the T&C phone beta layout fix round
// (handoff-1130/tc-playtest/FIX-BRIEF.md: calls 1, 5, 6, 7 and the toy X and picture pill parts of call 4). DEV ONLY.
//
//   GATE=1 SETS=wk-390,wk-375,cr-360 node dev/lane-t-proof.mjs <out folder> [web root]
//
// Built on dev/screen-use.mjs (lane D): the REAL game on dev/measure-page.js's stepped clock, phone mode (touch, a phone
// viewport and user agent, ?phone-shell=1), real Scrolller pictures from the private capture kit, every page muted, every
// sound file refused, nothing sent anywhere. The run is bought row by row on its own Journey shop to MID (32 rows), then the
// plan's rest is granted for LATE. States: mid, mid-menu (the chevron dropdown open), mid-toy (a docked toy opened from
// the strip, its X sampled through the open), late, late-arrange (a long press held on a strip tile, then a drag),
// and a close-up of the lo-fi radio. Numbers per state in <out>/data.json: the radio Play and Next boxes, the top row's
// buttons, the X samples, the strip order, the page's overscroll-behavior and dev/screen-use-page.js's text sizes.
// web root: the Resources/web folder to serve (default: this tree's), so a base checkout can be shot with the same driver.
// PC LOAD GATE: one browser at a time, closed after each set, 20 s of quiet before the next, gate slot T.
import { spawn, execFileSync } from 'node:child_process';
import { readFileSync, writeFileSync, mkdirSync, existsSync } from 'node:fs';
import { join, extname } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

const HERE = fileURLToPath(new URL('.', import.meta.url));
const env = process.env;
const OUT = process.argv[2] || join(HERE, '..', 'dev-captures', 'lane-t');
const WEBROOT = process.argv[3] || join(HERE, '..', '..');
const PW = env.PW || 'C:/Users/Admin/glop-art/draft01/web/node_modules/playwright-core/index.mjs';
const CHROME = env.CHROME || 'C:/Program Files/Google/Chrome/Application/chrome.exe';
const PICS_KIT = env.PICS_KIT || 'C:/Projects/ccp-trailer/tc-news-ad/rough3/rig/pics';
const PORT = Number(env.PORT || 8951);
const DPR = Math.min(2, Number(env.DPR || 2)), Q = Number(env.Q || 60), MID_BUYS = Number(env.MID_BUYS || 32), STEP_S = Number(env.STEP_S || 2);
const GATE = 'C:/wiki-lanes/gate.mjs', COOL_MS = Number(env.COOL_MS || 20000);
const ROUTE = { f1: 'eyes', f2: 'sweet', f3: 'slides', f4: 'sell', f5: 'trance' };
const SETS = {
  'wk-390': { engine: 'webkit', W: 390, H: 844, mm: 390 / 64.2 },
  'wk-375': { engine: 'webkit', W: 375, H: 667, mm: 375 / 58.5 },
  'cr-360': { engine: 'chromium', W: 360, H: 780, mm: 360 / 64.5 },
};
const setNames = (env.SETS || 'wk-390,wk-375,cr-360').split(',').map((s) => s.trim()).filter((s) => SETS[s]);
const edition = env.EDITION === 'small' ? 'small' : 'full';
const UA = 'Mozilla/5.0 (iPhone; CPU iPhone OS 18_1 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.1 Mobile/15E148 Safari/604.1';
const UA_ANDROID = 'Mozilla/5.0 (Linux; Android 14; Pixel 7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/142.0.0.0 Mobile Safari/537.36';
const say = (s) => console.error(new Date().toISOString().slice(11, 19), s);
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const gate = (cmd) => { if (env.GATE !== '0' && existsSync(GATE)) execFileSync(process.execPath, [GATE, cmd, 'T'], { stdio: ['ignore', 'inherit', 'inherit'] }); };

mkdirSync(OUT, { recursive: true });
const measureSrc = readFileSync(join(HERE, 'measure-page.js'), 'utf8');
const suSrc = readFileSync(join(HERE, 'screen-use-page.js'), 'utf8');
const shim = await import(pathToFileURL(join(PICS_KIT, 'shim.mjs')).href);
const list = JSON.parse(readFileSync(join(shim.PICS_DIR, 'list.json'), 'utf8'));
if (!list.reviewed) throw new Error('the picture list is not the reviewed one');
const MIME = { '.jpg': 'image/jpeg', '.jpeg': 'image/jpeg', '.png': 'image/png', '.webp': 'image/webp', '.gif': 'image/gif', '.mp4': 'video/mp4', '.webm': 'video/webm' };
const byPath = new Map(), rows = [];
for (const r of list.rows) { const mime = MIME[extname(r.file).toLowerCase()] || 'application/octet-stream'; byPath.set(new URL(r.url).pathname, { file: join(shim.PICS_DIR, r.file), mime }); rows.push({ url: r.url, kind: r.kind === 'clip' ? 'video' : 'image', mime }); }
const hostSrc = readFileSync(join(PICS_KIT, 'host.js'), 'utf8').replace('__PICS_ROWS__', () => JSON.stringify(rows)).replace('__PICS_OPTS__', () => JSON.stringify({ edition, identity: null, seed: 'lane-t' }));
const bufs = new Map();
const fileOf = (p) => { if (!bufs.has(p)) bufs.set(p, readFileSync(p)); return bufs.get(p); };

const server = spawn(process.execPath, [join(WEBROOT, 'fuzz', 'dev', 'serve.mjs'), String(PORT)], { stdio: 'ignore' });
await sleep(700);
const pw = await import(pathToFileURL(PW).href);

const MUTE = `(() => { const hush = (e) => { const m = e.target; if (m instanceof HTMLMediaElement && (!m.muted || m.volume)) { m.muted = true; m.volume = 0; } }; for (const t of ['play', 'playing', 'volumechange', 'loadstart']) document.addEventListener(t, hush, true); const p = HTMLMediaElement.prototype.play; HTMLMediaElement.prototype.play = function () { this.muted = true; this.volume = 0; return p.call(this); };
  window.__suCtx = []; for (const k of ['AudioContext', 'webkitAudioContext']) { const A = window[k]; if (!A) continue; const M = class extends A { constructor(...a) { super(...a); window.__suCtx.push(this); try { this.suspend(); } catch (e) {} } resume() { return Promise.resolve(); } }; window[k] = M; } })();`;
const MUTE_CHECK = `(() => { const media = [...document.querySelectorAll('audio, video')]; const ctx = (window.__suCtx || []).map((c) => c.state); return { media: media.length, loud: media.filter((m) => !m.muted && m.volume > 0).length, running: ctx.filter((s) => s === 'running').length }; })()`;

async function openPage(browser, S) {
  const ctx = await browser.newContext({ viewport: { width: S.W, height: S.H }, screen: { width: S.W, height: S.H }, deviceScaleFactor: DPR, isMobile: true, hasTouch: true, userAgent: S.engine === 'webkit' ? UA : UA_ANDROID });
  await ctx.addInitScript(MUTE);
  const page = await ctx.newPage();
  const errors = [];
  page.on('pageerror', (e) => errors.push(String(e.message).slice(0, 200)));
  await page.addInitScript(measureSrc);
  await page.addInitScript('window.__seed(7)');
  await page.addInitScript(suSrc);
  await page.addInitScript(`try { localStorage.setItem('fuzz:home-tip', '1'); localStorage.setItem('fuzz:phone-notice', '1'); } catch (e) {}`);
  await page.addInitScript(hostSrc);
  await ctx.route(/^https?:\/\/(?!127\.0\.0\.1)/, (route) => route.abort('blockedbyclient'));
  await ctx.route(/\.(mp3|wav|ogg|m4a)(\?|$)/, (route) => route.abort());
  await ctx.route(/scrolller\.com\//, async (route) => {
    const req = route.request(); const e = byPath.get(new URL(req.url()).pathname);
    if (!e) return route.abort('blockedbyclient');
    const buf = fileOf(e.file), total = buf.length;
    const head = { 'content-type': e.mime, 'accept-ranges': 'bytes', 'access-control-allow-origin': '*', 'cache-control': 'max-age=86400' };
    const mm = /bytes=(\d*)-(\d*)/.exec(req.headers().range || '');
    if (mm && (mm[1] !== '' || mm[2] !== '')) { const start = mm[1] === '' ? Math.max(0, total - Number(mm[2])) : Math.min(Number(mm[1]), total - 1); const end = mm[1] !== '' && mm[2] !== '' ? Math.min(total - 1, Number(mm[2])) : total - 1; return route.fulfill({ status: 206, headers: { ...head, 'content-range': `bytes ${start}-${end}/${total}` }, body: buf.subarray(start, end + 1) }); }
    return route.fulfill({ status: 200, headers: head, body: buf });
  });
  await page.goto(`http://127.0.0.1:${PORT}/fuzz/index.html?fresh=1&edition=${edition}&phone-shell=1`);
  for (let i = 0; i < 600; i++) {
    if (await page.evaluate(() => { window.__vt.advance(50); return !!(window.fuzz && window.fuzz.tips); }).catch(() => false)) break;
    await sleep(25);
  }
  return { page, ctx, errors };
}
async function run(page, secs, taps = 0) {
  await page.evaluate(async ([secs, taps]) => {
    const btn = () => document.getElementById('btn');
    let debt = 0;
    for (let i = 0; i < secs * 10; i++) {
      window.__vt.advance(100);
      debt += taps / 10;
      while (debt >= 1) { debt -= 1; const b = btn(); if (!b) break; const r = b.getBoundingClientRect(); const o = { bubbles: true, cancelable: true, clientX: r.left + r.width / 2, clientY: r.top + r.height / 2, button: 0, pointerId: 1, pointerType: 'touch', isPrimary: true }; b.dispatchEvent(new PointerEvent('pointerdown', o)); b.dispatchEvent(new PointerEvent('pointerup', o)); }
      const p = document.getElementById('pause'); if (p && !p.hidden && window.fuzz) window.fuzz.ui.resume();
      if (i % 5 === 4) await new Promise((r) => { const ch = new MessageChannel(); ch.port1.onmessage = () => r(); ch.port2.postMessage(0); });
    }
  }, [secs, taps]);
}
const CLEAR = `(() => { let n = 0; for (let k = 0; k < 6; k++) { const b = [...document.querySelectorAll('#cards .backdrop:not(.corner) .card-buttons button, #cards .backdrop .card button, .tc [data-pick=scrolller], .tc [data-pick=none], .tc [data-accept], .door-card [data-door=back]')].filter((x) => !x.disabled && x.getBoundingClientRect().width > 0).pop(); if (!b) break; b.click(); n++; } return n; })()`;
const BUY_ONE = `(() => {
  const f = window.fuzz, e = f.engine, want = ${JSON.stringify(ROUTE)};
  const sh = e.shop(8); let goal = sh.goal;
  if (goal && goal.kind === 'fork') goal = (sh.rows || []).find((it) => it.kind !== 'fork' && it.kind !== 'end') || goal;
  if (!goal) return { stop: 'empty' };
  if (goal.kind === 'end') return { stop: 'end', id: goal.id };
  f.add(e.price(goal.id) + 10);
  if (goal.kind === 'fork') { const lanes = Object.keys(f.forks[goal.id]?.opts || {}); const r = f.pick(goal.id, lanes.includes(want[goal.id]) ? want[goal.id] : lanes[0]); return { fork: goal.id, ok: !!(r && r.ok) }; }
  const r = f.buy(goal.id, goal.options && goal.options[0] && goal.options[0][0]);
  return { id: goal.id, ok: !!(r && r.ok) };
})()`;
/* the numbers this lane is judged on, read in the page */
const NUMBERS = `(() => {
  const R = (el) => { if (!el) return null; const r = el.getBoundingClientRect(); return r.width ? { x: Math.round(r.left), y: Math.round(r.top), w: Math.round(r.width), h: Math.round(r.height) } : null; };
  const radio = document.querySelector('.fm-object');
  const play = radio && radio.querySelector('.fm-toggle'), next = radio && radio.querySelector('.fm-next');
  const p = R(play), n = R(next);
  const pad = (b) => b && { x: b.x + b.w / 2 - Math.max(44, b.w) / 2, w: Math.max(44, b.w) };
  const pp = pad(p), np = pad(n);
  const row = [...(document.getElementById('game-controls')?.children || [])].filter((c) => c.getBoundingClientRect().width > 0).map((c) => c.id || c.className);
  const cs = getComputedStyle(document.documentElement), bs = getComputedStyle(document.body);
  return {
    overscroll: { html: cs.overscrollBehaviorY || cs.overscrollBehavior || null, body: bs.overscrollBehaviorY || bs.overscrollBehavior || null },
    radio: p ? { play: p, next: n, padGap: pp && np && Math.abs(p.y - n.y) < 4 ? Math.round(np.x - (pp.x + pp.w)) : 'not on one row', object: R(radio), slot: R(radio.closest('.dk')) } : null,
    topRow: row, wake: (() => { const w = document.getElementById('wake'); if (!w) return null; const s = getComputedStyle(w); return { color: s.color, bg: s.backgroundColor, size: R(w) }; })(),
    strip: [...document.querySelectorAll('#ck-pills .dk-chip')].map((c) => (c.querySelector('.dk-label')?.textContent || '').trim().slice(0, 18)),
  };
})()`;

const data = existsSync(join(OUT, 'data.json')) ? JSON.parse(readFileSync(join(OUT, 'data.json'), 'utf8')) : { sets: {} };
async function snap(rec, page, state, extra = {}) {
  const file = `${rec.key}-${state}.jpg`;
  await page.screenshot({ path: join(OUT, file), type: 'jpeg', quality: Q });
  const m = await page.evaluate((o) => window.__su.measure(o), { pxPerMm: rec.mm, tag: state }).catch(() => null);
  const nums = await page.evaluate(NUMBERS).catch((e) => ({ error: String(e) }));
  rec.states[state] = { file, text: m && { under12: m.text.under12, under10: m.text.under10, smallest: m.text.smallest, list: m.text.list }, ...nums, ...extra };
  say(`  ${rec.key} ${state}: small text ${m?.text?.under12} row ${JSON.stringify(nums.topRow)} radio ${JSON.stringify(nums.radio)}`);
}
/* a synthetic touch held on an element (the page's own clock, so its hold timers see it), then optionally dragged */
const HOLD = (sel, ms, dx) => `(async () => {
  const el = document.querySelector(${JSON.stringify(sel)}); if (!el) return null;
  const r = el.getBoundingClientRect(); let x = r.left + r.width / 2; const y = r.top + r.height / 2;
  const o = (t, xx) => ({ bubbles: true, cancelable: true, composed: true, clientX: xx, clientY: y, button: 0, pointerId: 7, pointerType: 'touch', isPrimary: true });
  el.dispatchEvent(new PointerEvent('pointerdown', o('down', x)));
  for (let t = 0; t < ${ms}; t += 50) { window.__vt.advance(50); await new Promise((res) => { const ch = new MessageChannel(); ch.port1.onmessage = res; ch.port2.postMessage(0); }); }
  for (let k = 1; k <= 8; k++) { x += ${dx} / 8; (document.elementFromPoint(x, y) || el).dispatchEvent(new PointerEvent('pointermove', o('move', x))); window.__vt.advance(16); }
  window.__held = { el, x, y, o };
  return { label: (el.querySelector('.dk-label')?.textContent || '').trim(), arrange: document.documentElement.hasAttribute('data-ck-arrange'), vol: !document.getElementById('dock-vol')?.hidden };
})()`;
const LIFT = `(() => { const h = window.__held; if (!h) return; (document.elementFromPoint(h.x, h.y) || h.el).dispatchEvent(new PointerEvent('pointerup', h.o('up', h.x))); window.__held = null; })()`;

/* a toy opened from its tag (a timed toy) or from the strip: its X sampled from the tap through the open, in ms of the
   page's clock */
const TOY_X = `(async () => {
  const tag = [...document.querySelectorAll('.ck-tag')].find((t) => !t.hidden && t.getBoundingClientRect().width > 0);
  const pills = [...document.querySelectorAll('#ck-pills .dk-chip')];
  const p = tag ? null : pills.find((x) => !x.classList.contains('on') && ['dispenser', 'toy_box', 'wheel', 'mini_slots'].includes(x.dataset.fzOwner));
  if (!tag && !p) return null;
  (tag || p).click();
  const out = []; let tt = 0;
  for (const t of [0, 40, 80, 120, 200, 400, 800, 1500]) {
    while (tt < t) { window.__vt.advance(20); tt += 20; await new Promise((res) => { const ch = new MessageChannel(); ch.port1.onmessage = res; ch.port2.postMessage(0); }); }
    const x = [...document.querySelectorAll('.ck-x')].find((e) => e.getBoundingClientRect().width > 0);
    const r = x && x.getBoundingClientRect();
    out.push(r ? [t, Math.round(r.left), Math.round(r.top)] : [t, null, null]);
  }
  return { owner: (tag ? tag.closest('.dk') : p)?.dataset?.fzOwner || null, via: tag ? 'tag' : 'strip', samples: out };
})()`;
async function shoot(set) {
  const S = SETS[set], key = `${set}-${edition}`, t0 = Date.now();
  const rec = { key, W: S.W, H: S.H, engine: S.engine, mm: S.mm, states: {}, log: [] };
  say(`${key}`);
  gate('acquire');
  const browser = S.engine === 'webkit' ? await pw.webkit.launch({ headless: true }) : await pw.chromium.launch({ headless: true, executablePath: CHROME, args: ['--mute-audio', '--autoplay-policy=no-user-gesture-required'] });
  let page, ctx, errors;
  try {
    ({ page, ctx, errors } = await openPage(browser, S));
    await run(page, 1); await page.evaluate(CLEAR); await run(page, 8, 4); await page.evaluate(CLEAR);
    let buys = 0, stop = null;
    for (let n = 0; n < 400 && buys < MID_BUYS; n++) {
      const r = await page.evaluate(BUY_ONE);
      if (n < 4 || r.stop || !r.ok) rec.log.push(JSON.stringify(r));
      if (r.stop) { stop = r; break; }
      if (r.id && r.ok) buys++;
      await run(page, STEP_S, 4); await page.evaluate(CLEAR);
    }
    rec.log.push(`mid after ${buys} rows`);
    await run(page, 4, 8); await page.evaluate(CLEAR); await run(page, 1);
    await snap(rec, page, 'mid');
    /* the radio close-up */
    const clip = await page.evaluate(() => { const o = document.querySelector('.fm-object'); if (!o) return null; const r = o.getBoundingClientRect(); return r.width ? { x: Math.max(0, r.left - 8), y: Math.max(0, r.top - 8), width: r.width + 16, height: Math.min(r.height + 16, 260) } : null; });
    if (clip) await page.screenshot({ path: join(OUT, `${key}-mid-radio.jpg`), type: 'jpeg', quality: 80, clip });
    /* the chevron dropdown */
    if (await page.evaluate(() => { const t = document.getElementById('audio-toggle'); if (!t || !t.getBoundingClientRect().width) return false; t.click(); return true; })) {
      await run(page, 0.5); await snap(rec, page, 'mid-menu');
      await page.evaluate(() => document.getElementById('audio-toggle')?.click()); await run(page, 0.5);
    }
    const xs = await page.evaluate(TOY_X);
    if (xs) { await snap(rec, page, 'mid-toy', { x: xs }); await page.evaluate(() => [...document.querySelectorAll('.ck-x')].find((e) => e.getBoundingClientRect().width > 0)?.click()); await run(page, 1); }
    /* on to the end of the Journey shop, then LATE: the plan's rest granted, as the phone bench builds it */
    for (let n = 0; n < 400 && !stop; n++) {
      const r = await page.evaluate(BUY_ONE);
      if (r.stop) { stop = r; rec.log.push(`late after ${buys} rows: ${JSON.stringify(r)}`); break; }
      if (r.id && r.ok) buys++;
      await run(page, STEP_S, 4); await page.evaluate(CLEAR);
    }
    await page.evaluate(async () => {
      const f = window.fuzz, J = await import('/fuzz/sim/journey.js'), E = await import('/fuzz/sim/economy.js'), st = f.state;
      for (const x of J.buildPlan(st.picks, undefined, 1, E.fateOf(st), E.runEdition(st))) {
        if (x.item.kind !== 'item' || x.rank || x.item.options || E.count(st, x.item.id) >= x.occurrence) continue;
        try { f.grant(x.item.id); } catch (e) { /* locked */ }
      }
    });
    await run(page, 3, 4); await page.evaluate(CLEAR); await run(page, 4, 8); await page.evaluate(CLEAR); await run(page, 1);
    await snap(rec, page, 'late');
    const lx = await page.evaluate(TOY_X);
    if (lx) { await snap(rec, page, 'late-toy', { x: lx }); await page.evaluate(() => [...document.querySelectorAll('.ck-x')].find((e) => e.getBoundingClientRect().width > 0)?.click()); await run(page, 1); }
    const clip2 = await page.evaluate(() => { const o = document.querySelector('.fm-object'); if (!o) return null; const r = o.getBoundingClientRect(); return r.width && r.top >= 0 ? { x: Math.max(0, r.left - 8), y: Math.max(0, r.top - 8), width: r.width + 16, height: Math.min(r.height + 16, 260) } : null; });
    if (clip2) await page.screenshot({ path: join(OUT, `${key}-late-radio.jpg`), type: 'jpeg', quality: 80, clip: clip2 });
    /* a long press on the third tile of the strip, then a drag to the right, shot while the finger is still down */
    const held = await page.evaluate(() => { const p = [...document.querySelectorAll('#ck-pills .dk-chip')]; const c = p[Math.min(1, p.length - 1)]; if (!c) return false; c.setAttribute('data-lt-hold', '1'); return true; });
    if (held) {
      const before = await page.evaluate(NUMBERS);
      const h = await page.evaluate(HOLD('[data-lt-hold]', 700, 110));
      await snap(rec, page, 'late-arrange', { hold: h, stripBefore: before.strip });
      await page.evaluate(LIFT); await run(page, 0.3);
      rec.states['late-arrange'].stripAfter = (await page.evaluate(NUMBERS)).strip;
    }
    rec.mute = await page.evaluate(MUTE_CHECK);
  } catch (e) { rec.log.push('ERROR ' + (e.message || e)); say(`  ${key} ERROR ${e.message}`); }
  rec.errors = (errors || []).slice(0, 8);
  try { await ctx?.close(); } catch { /* gone */ }
  try { await browser.close(); } catch { /* gone */ }
  gate('release');
  rec.wallS = Math.round((Date.now() - t0) / 1000);
  data.sets[key] = rec;
  writeFileSync(join(OUT, 'data.json'), JSON.stringify(data, null, 1));
  say(`${key}: ${Object.keys(rec.states).length} states in ${rec.wallS} s, errors ${rec.errors.length}`);
}

try {
  for (const [i, set] of setNames.entries()) { if (i) await sleep(COOL_MS); await shoot(set); }
} finally {
  try { server.kill(); } catch { /* gone */ }
}
