/* lane TC-MENU (owner 2026-12-17): Christmas on the opening menu, falling snow and the logo's canes and mistletoe, in season
 * only. Pinned without a browser; the look is checked on stills (C:/tc-stage/tc-menu-7410/). */
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { mountMenuSnow, stepMenuSnow, MENU_SNOW_ID, MENU_BANDS, MENU_SNOW_SCALE, MENU_BANDS_PHONE, menuSnowBands, MENU_NEAR, PHONE_BANDS, DESK_BANDS, CALM_EVERY } from '../ui/season-snow.js';
import { INK_RIM, INK_DROP } from '../ui/season-snow-paint.js';
import { wantFor } from '../ui/season-snow-fall.js';
import { FALL_CEILING } from '../ui/season-snow-fall.js';
import * as Sc from '../ui/season-snow-scene.js';
import { seeded } from '../ui/season-snow-ledge.js';
import { DRESS_SPOTS } from '../ui/season-dress.js';
import { dressMenu, MENU_DRESS, MENU_DRESS_CSS } from '../ui/season-menu.js';
import { holdLayer } from '../ui/main-menu.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');
const code = (p) => src(p).replace(/\/\*[\s\S]*?\*\//g, '').replace(/(^|[^:])\/\/.*$/gm, '$1');

test('off season nothing loads: one door in showMenu, behind the season switch, never a static import', () => {
  const main = src('../main.js');
  assert.doesNotMatch(main, /^import[^\n]*season-menu/m, 'no static import');
  assert.equal((main.match(/season-menu\.js/g) || []).length, 1, 'one door');
  assert.match(main, /if \(isChristmas\(\)\) import\('\.\/ui\/season-menu\.js'\)\.then\(\(m\) => m\.dressMenu\(\{ menu, /);
  const show = main.slice(main.indexOf('function showMenu()'), main.indexOf('function showMenu()') + 9000);
  assert.ok(show.includes("import('./ui/season-menu.js')"), 'asked when the menu opens');
  /* the menu itself never imports a seasonal file, so off season it draws exactly what it drew */
  const menu = code('../ui/main-menu.js');
  assert.doesNotMatch(menu, /^import[^\n]*season/m);
  assert.doesNotMatch(menu, /isChristmas|season-/);
});

/* ---- a fake page: enough DOM for the menu's snow, no browser ---- */
function fakePage({ hidden = false, gentle = false, ids = [] } = {}) {
  const ctx = new Proxy({}, { get: (t, k) => (k in t ? t[k] : k === 'canvas' ? { width: 1, height: 1 } : () => ({ addColorStop() {} })), set: (t, k, v) => { t[k] = v; return true; } });
  const live = new Map(), rafs = new Map(), listeners = {};
  let n = 0, removed = 0;
  const byId = new Map();
  const el = (tag) => {
    const e = {
      tagName: tag.toUpperCase(), _id: '', style: {}, dataset: {}, children: [], attrs: {}, className: '', parentNode: null,
      get id() { return this._id; }, set id(v) { this._id = v; byId.set(v, this); },
      classList: { set: new Set(), add(c) { this.set.add(c); }, remove(c) { this.set.delete(c); }, contains(c) { return this.set.has(c); }, toggle() {} },
      setAttribute(k, v) { this.attrs[k] = v; }, getAttribute(k) { return this.attrs[k] ?? null; }, hasAttribute(k) { return k in this.attrs; },
      appendChild(c) { this.children.push(c); c.parentNode = this; return c; },
      insertBefore(c, b) { const i = b ? this.children.indexOf(b) : -1; if (i < 0) this.children.push(c); else this.children.splice(i, 0, c); c.parentNode = this; return c; },
      remove() { if (this.parentNode) this.parentNode.children = this.parentNode.children.filter((x) => x !== this); this.parentNode = null; if (byId.get(this._id) === this) byId.delete(this._id); removed++; },
      getContext: () => ctx, querySelector: () => null,
    };
    return e;
  };
  for (const id of ids) el('div').id = id;
  const doc = {
    body: el('body'), head: el('head'), documentElement: el('html'), hidden,
    createElement: el, getElementById: (id) => byId.get(id) || null,
    addEventListener(t, f) { (listeners[t] ||= new Set()).add(f); }, removeEventListener(t, f) { listeners[t]?.delete(f); },
  };
  globalThis.Path2D ||= class { moveTo() {} lineTo() {} quadraticCurveTo() {} closePath() {} };
  const win = {
    performance: { now: () => 1000 }, matchMedia: () => ({ matches: false }),
    requestAnimationFrame: (f) => { rafs.set(++n, f); return n; }, cancelAnimationFrame: (k) => { rafs.delete(k); },
    setTimeout: (f, ms) => { live.set(++n, { f, ms }); return n; }, clearTimeout: (k) => { live.delete(k); },
    addEventListener() {}, removeEventListener() {},
  };
  const host = el('nav');
  const flock = el('div'); host.appendChild(flock);
  return { doc, win, host, flock, rafs, live, listeners, gentle: () => gentle, get removed() { return removed; },
    frame(t) { const all = [...rafs.entries()]; rafs.clear(); for (const [, f] of all) f(t); } };
}

test('the menu snow: its own id beside the run\'s #tc-snow, under the flock, no presses, one frame clock', () => {
  assert.notEqual(MENU_SNOW_ID, 'tc-snow');
  const p = fakePage({ ids: ['tc-snow'] });   // the run's snow already up changes nothing
  const api = mountMenuSnow({ doc: p.doc, win: p.win, host: p.host, before: p.flock, z: 1 });
  assert.ok(api, 'mounts beside the run\'s snow');
  assert.equal(p.host.children[0], api.canvas, 'before the flock: over the paper and spiral, under the stickers, logo and rows');
  assert.equal(api.canvas.id, MENU_SNOW_ID);
  assert.equal(api.canvas.style.zIndex, '1');
  assert.equal(mountMenuSnow({ doc: p.doc, win: p.win, host: p.host }), null, 'never twice');
  assert.equal(p.rafs.size, 1, 'one frame clock');
  assert.equal(api.running, true);
  assert.match(code('../ui/season-snow.js'), /#\$\{MENU_SNOW_ID\} \{ position: absolute; left: 0; top: 0; pointer-events: none;/);
  /* falling only: no input listener at all (no knocking, no wake), and nothing is paid or announced */
  const body = code('../ui/season-snow.js').split('export function mountMenuSnow(')[1];
  assert.doesNotMatch(body, /pointer(down|move|up|out)|dispatchEvent|SNOW_EVENT|knock|walk\(/);
  api.stop();
});

test('stop(): the frame loop, the calm timer, the canvas and the style are gone', () => {
  const p = fakePage();
  const api = mountMenuSnow({ doc: p.doc, win: p.win, host: p.host, before: p.flock });
  p.frame(16); p.frame(50); p.frame(90);
  assert.equal(p.rafs.size, 1);
  const before = p.removed;
  api.stop();
  assert.equal(p.rafs.size, 0, 'no frame waiting');
  assert.equal(p.live.size, 0, 'no timer');
  assert.equal(api.running, false);
  assert.ok(!p.host.children.includes(api.canvas), 'the canvas left the menu');
  assert.equal(p.doc.getElementById(MENU_SNOW_ID), null);
  assert.equal(p.doc.getElementById(`${MENU_SNOW_ID}-css`), null, 'the style left too');
  assert.equal(p.removed - before, 2);
  assert.equal(p.listeners.visibilitychange.size, 0, 'no listener left');
  api.stop();   // twice is harmless
  /* a mount after stop is a fresh one (the menu back from a visit) */
  const again = mountMenuSnow({ doc: p.doc, win: p.win, host: p.host });
  assert.ok(again);
  again.stop();
  /* calm: the slow look-again timer only, and stop clears it */
  const q = fakePage({ gentle: true });
  const c = mountMenuSnow({ doc: q.doc, win: q.win, host: q.host, gentle: q.gentle });
  assert.equal(q.rafs.size, 0, 'calm: no frame clock');
  assert.deepEqual([...q.live.values()].map((t) => t.ms), [CALM_EVERY * 1000]);
  assert.ok(c.canvas.classList.contains('tc-snow-off'), 'calm: nothing falls, the canvas stays faded out');
  c.stop();
  assert.equal(q.live.size, 0);
  /* a hidden page: no clock and no timer, the page's own event brings it back */
  const h = fakePage({ hidden: true });
  const d = mountMenuSnow({ doc: h.doc, win: h.win, host: h.host });
  assert.equal(h.rafs.size, 0); assert.equal(h.live.size, 0);
  h.doc.hidden = false;
  for (const f of h.listeners.visibilitychange) f();
  assert.equal(h.rafs.size, 1, 'back on show');
  d.stop();
  assert.equal(h.rafs.size, 0);
});

test('falling only, under the flake ceiling on a big screen: no caps, no edges, no chunks', () => {
  const scene = Sc.createScene({ rand: seeded(5), now: 0, bands: MENU_BANDS, caps: Sc.JUICE_CAPS_PHONE });
  for (let i = 0; i < 90; i++) stepMenuSnow(scene, i / 30, 1 / 30, 3840, 2160);
  const fl = scene.fall.flakes;
  const far = fl.filter((f) => f.band < 2).length;
  assert.ok(far > 0 && far <= FALL_CEILING, `${far} dust and plane flakes`);
  assert.ok(fl.filter((f) => f.band === 2).length <= 70);
  assert.equal(scene.ledges.length, 0);
  assert.equal(scene.chunks.length + scene.puffs.length + scene.melts.length, 0);
  assert.ok(scene.fallA > 0, 'it falls');
  assert.match(code('../ui/season-snow.js').split('export function mountMenuSnow(')[1], /stepMenuSnow\(scene, now, dt, w \/ k, h \/ k\)/, 'the mount steps through the same function');
});

test('the logo wears the run\'s own canes and mistletoe: same files, no presses, no words, inside the logo\'s height', () => {
  const art = Object.fromEntries(DRESS_SPOTS.map((s) => [s.id, s.art]));
  assert.deepEqual(MENU_DRESS.map((s) => s.id), ['cane-left', 'cane-right', 'mistletoe']);
  for (const s of MENU_DRESS) assert.equal(s.art, art[s.id], s.id);
  assert.match(MENU_DRESS_CSS, /\.tc-mdress \{[^}]*pointer-events: none;/);
  assert.match(MENU_DRESS_CSS, /body\.gentle #main-menu \.tc-mlogo \{ animation: none !important; \}/);
  assert.match(MENU_DRESS_CSS, /@media \(prefers-reduced-motion: reduce\) \{ #main-menu \.tc-mlogo \{ animation: none !important; \} \}/);
  /* the box takes the logo's own size rules, so the column does not move */
  const menu = src('../ui/main-menu.js');
  const logoRule = /#main-menu \.mm-logo \{ display: block; width: (min\(440px, 88%\)); height: auto; aspect-ratio: (15 \/ 4); margin: 0 auto;/.exec(menu);
  assert.ok(logoRule);
  assert.ok(MENU_DRESS_CSS.includes(`width: ${logoRule[1]}; aspect-ratio: ${logoRule[2]}; margin: 0 auto; zoom: var(--mm-k);`));
  /* the canes stay inside the logo's height (top >= -8 %, height 8.6 % of the width = 32 % of the height... at most 62 %) */
  for (const [id, top] of [['cane-left', -6], ['cane-right', 19]]) assert.ok(MENU_DRESS_CSS.includes(`[data-dress="${id}"] { ${id === 'cane-left' ? 'left: -5.4%' : 'right: -5.6%'}; top: ${top}%;`), id);
  const caneH = 8.6 * (50 / 26) * (15 / 4);   // percent of the logo's height
  assert.ok(19 + caneH <= 100, `the right cane ends at ${(19 + caneH).toFixed(1)} % of the logo's height`);
  const dress = code('../ui/season-menu.js');
  assert.doesNotMatch(dress.replace("style.textContent = MENU_DRESS_CSS;", ''), /textContent|innerHTML|innerText|sound|audio|fetch\(|XMLHttpRequest|setInterval|requestAnimationFrame/, 'no words, no sound, no request, no clock of its own');
});

test('dressMenu hands the menu a box with the three pieces and a snow layer; a closed menu gets nothing', () => {
  const p = fakePage();
  p.host.isConnected = true;
  p.host.querySelector = (sel) => (sel === '.mm-flock' ? p.flock : null);
  let worn = null;
  const menu = { open: true, el: p.host, wear(o) { worn = o; return true; } };
  const out = dressMenu({ menu, doc: p.doc, win: p.win });
  assert.ok(out);
  assert.equal(worn.box.className, 'tc-mlogo');
  assert.deepEqual(worn.box.children.map((c) => c.dataset.dress), ['cane-left', 'cane-right', 'mistletoe']);
  for (const c of worn.box.children) { assert.equal(c.alt, ''); assert.equal(c.getAttribute('aria-hidden'), 'true'); }
  const stop = worn.layer();
  assert.equal(typeof stop, 'function', 'the layer answers its stop');
  assert.equal(p.host.children[0].id, MENU_SNOW_ID, 'the snow goes under the flock');
  stop();
  assert.equal(p.doc.getElementById(MENU_SNOW_ID), null);
  assert.equal(dressMenu({ menu: { open: false, el: p.host, wear() { throw new Error('never'); } }, doc: p.doc, win: p.win }), null);
});

test('the menu wears it: the logo box takes the motion in flight; the layer stops on hide and when the menu is gone', () => {
  const menu = code('../ui/main-menu.js');
  assert.match(menu, /let logoBox = img, wornLayer = null, layerStop = null;/);
  assert.match(menu, /let last = an\(logoBox, \[\{ transform: 'scale\(0\) rotate\(-16deg\)'/, 'the entrance moves the box');
  assert.match(menu, /an\(logoBox, \[\{ transform: 'scale\(1\)', opacity: 1 \}, \{ transform: 'scale\(\.4\) rotate\(12deg\)'/, 'the leave moves the box');
  assert.doesNotMatch(menu, /an\(img,/, 'nothing moves the picture alone');
  assert.match(menu, /hide\(\) \{[^\n]*if \(layerStop\) \{ layerStop\(\); layerStop = null; \}/, 'hidden for a visit: the snow stops');
  assert.match(menu, /show\(\) \{[\s\S]{0,200}if \(wornLayer && !layerStop\) layerStop = wornLayer\(\) \|\| null;/, 'back from a visit: it starts again');
  assert.match(menu, /const gone = \(\) => \{ clearFx\(\); if \(layerStop\) \{ layerStop\(\); layerStop = null; \} root\.remove\(\); \};/, 'gone: stopped');
  assert.match(menu, /b\.currentTime = a\.currentTime/, 'the entrance in flight carries over at the same moment');
});

test('the menu snow rests while the menu is still (covered or hidden) and comes back once, never twice', () => {
  const p = fakePage();
  let calls = 0;
  const worn = () => { calls++; return mountMenuSnow({ doc: p.doc, win: p.win, host: p.host, before: p.flock })?.stop; };
  let stop = holdLayer(false, worn, null, true);
  assert.equal(typeof stop, 'function');
  assert.equal(p.rafs.size, 1, 'open and uncovered: one frame clock');
  stop = holdLayer(false, worn, stop, true);
  assert.equal(calls, 1, 'a running layer is kept: never two');
  assert.equal(p.host.children.filter((c) => c.id === MENU_SNOW_ID).length, 1);
  /* still on (a sub-page covers the menu, or the page is hidden): no pending frame, no canvas, no timer */
  stop = holdLayer(true, worn, stop, true);
  assert.equal(stop, null);
  assert.equal(p.rafs.size, 0, 'no pending frame');
  assert.equal(p.live.size, 0, 'no timer');
  assert.equal(p.doc.getElementById(MENU_SNOW_ID), null, 'no canvas');
  stop = holdLayer(true, worn, stop, true);
  assert.equal(calls, 1, 'still again: nothing started');
  /* still off: one layer back */
  stop = holdLayer(false, worn, stop, true);
  assert.equal(calls, 2);
  assert.equal(p.rafs.size, 1);
  assert.equal(p.host.children.filter((c) => c.id === MENU_SNOW_ID).length, 1, 'one layer back');
  stop();
  /* away for a visit or closed: still off starts nothing (show() brings it back) */
  assert.equal(holdLayer(false, worn, null, false), null);
  assert.equal(calls, 2);
  /* off season there is no worn layer: nothing is called either way */
  assert.equal(holdLayer(true, null, null, true), null);
  assert.equal(holdLayer(false, null, null, true), null);
  /* the menu's own still() goes through it, with the open-and-not-away test */
  const menu = code('../ui/main-menu.js');
  assert.match(menu, /const still = \(\) => \{[^}]*layerStop = holdLayer\(on, wornLayer, layerStop, open && !away\);\s*\};/);
});

/* Owner 2026-12-17 after the menu in the app: "make the menu snow stronger too". About double: bigger flakes (2 -> 3), more of them on a phone-wide menu,
 * denser (dust 2.5 -> 5, plane 2.5 -> 7, close 1 -> 6), the close flakes 3.5x stronger, and the menu's sprite filled and
 * shadowed (a darker rim, cast down and right, the sprite laid twice). The run's snow is untouched. */
test('the stronger menu snow: the menu-only numbers, the flake counts at both sizes, the ceiling, and the run unchanged', () => {
  assert.equal(MENU_SNOW_SCALE, 3);
  assert.deepEqual({ ...MENU_BANDS }, { dust: 5, plane: 7, close: 6 });
  assert.equal(MENU_NEAR, 3.5);
  assert.equal(INK_RIM, 'rgba(40,46,98,.9)');
  assert.deepEqual({ ...INK_DROP }, { blur: 1 / 14, x: 1 / 18, y: 1 / 16, size: 0.78 });
  /* the shadow ends inside its cell: the master's soft disc (radius 30 of 64) at INK_DROP.size, dropped and blurred */
  const reach = 0.5 + (30 / 64) * INK_DROP.size + Math.max(INK_DROP.x, INK_DROP.y) + INK_DROP.blur;
  assert.ok(reach <= 1, `the shadow reaches ${reach.toFixed(3)} of the cell`);
  assert.deepEqual({ ...MENU_BANDS_PHONE }, { dust: 9, plane: 13, close: 6 });
  assert.equal(menuSnowBands(1280), MENU_BANDS); assert.equal(menuSnowBands(620), MENU_BANDS_PHONE); assert.equal(menuSnowBands(390), MENU_BANDS_PHONE);
  assert.match(code('../ui/season-snow.js'), /scene\.fall\.bands = menuSnowBands\(w\);/);
  const at = (W, H) => wantFor(W / MENU_SNOW_SCALE, H / MENU_SNOW_SCALE, 1, menuSnowBands(W));
  assert.deepEqual(at(1280, 800), { dust: 207, plane: 270, close: 3 });
  assert.deepEqual(at(390, 844), { dust: 120, plane: 161, close: 1 });
  const tall = at(620, 1400);
  assert.ok(tall.dust + tall.plane <= FALL_CEILING, 'the ceiling holds on the biggest phone-wide page');
  const big = at(3840, 2160);
  assert.ok(big.dust + big.plane <= FALL_CEILING, 'the ceiling still holds on a 4K page');
  /* the run: its own bands, its atlas without ink, no near */
  assert.deepEqual({ ...PHONE_BANDS }, { dust: 1, plane: 1, close: 1 });
  assert.deepEqual({ ...DESK_BANDS }, { dust: 1, plane: 1, close: 1 });
  const snow = code('../ui/season-snow.js');
  assert.match(snow, /const atlas = buildAtlas\(doc\);/);
  assert.match(snow, /paintFrame\(g, doc, atlas, scene, \{ scorePen, dpr, capsA, calm: calm\(\), now, w, h, blur: !phone, ink: sheet \}\);/);
  assert.match(snow, /near: MENU_NEAR \}\);/);
  const paint = code('../ui/season-snow-paint.js');
  assert.match(paint, /near = 1 \} = \{\}\) \{/, 'near defaults to the run\'s strength');
  /* baked once into the atlas, never a per-frame filter: the shadow is set only inside buildAtlas's ink branch */
  const atlasBody = paint.split('export function buildAtlas(')[1].split('export function levelFor(')[0];
  assert.match(atlasBody, /if \(ink\) \{\s*g\.shadowColor = INK_RIM;/);
  assert.equal((paint.match(/shadowBlur|\.filter\s*=/g) || []).length, (atlasBody.match(/shadowBlur|\.filter\s*=/g) || []).length + (paint.split('export function renderCap(')[1].match(/shadowBlur|\.filter\s*=/g) || []).length, 'no shadow or filter in the frame painter');
});
