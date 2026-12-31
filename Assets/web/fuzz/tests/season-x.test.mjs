/* lane X of the small Christmas update (2026-12-16, handoff-1216/tc-christmas/BRIEF.md): the antler llama, the gift
 * paper on the Mystery Box and EMI's Santa hat. The radio songs are pinned in lofi-tracks.test.mjs and the sticker in
 * stickers.test.mjs. Everything here is pinned without a browser. */
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { ANTLER_GAP_MS, ANTLER_SCOPE, antlerBlocked, antlerLlamaSvg, boxPay, crossMs, HOP_HZ, mountAntler, nextGap, FADE_MS } from '../ui/season-antler.js';
import { llamaSvg } from '../ui/llama-pen.js';
import { prizeMult } from '../ui/unlocks/prestige/boosts.js';
import { popupPace, popupPay, toyPaceFor, toyPay } from '../ui/cockpit-rules.js';
import { PAPER_SPOTS, paperSvg } from '../ui/unlocks/basics/box-fx.js';
import { SANTA_BOX, SANTA_PIXELS, santaSvg } from '../ui/unlocks/extras/emi.js';
import { hatPress, SANTA_HAT } from '../ui/unlocks/extras/emi-unlocks.js';
import { EMI_HATS } from '../data/content/emi.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');
/** The code without its comments, for scans that must not trip on a comment naming what the code never does. */
const code = (p) => src(p).replace(/\/\*[\s\S]*?\*\//g, '').replace(/(^|[^:])\/\/.*$/gm, '$1');

test('antler llama: off season nothing is made, and it never draws from the run rng or touches the herd', () => {
  const engine = { scopes: new Map(), stopped: false };
  assert.equal(mountAntler({ engine, on: false }), null);
  assert.equal(engine.scopes.size, 0, 'no scope, no timer, no element');
  const antler = code('../ui/season-antler.js');
  assert.doesNotMatch(antler, /ctx\.rng|engine\.rng|\.rng\(/, 'Math.random only');
  assert.doesNotMatch(antler, /findLlama|life\.llamas|penHerd|mountLlamaPen/, 'never the herd or the pen');
  assert.doesNotMatch(antler, /setTimeout|setInterval|requestAnimationFrame/, 'game clock only');
  assert.equal(ANTLER_SCOPE, 'season_antler');
});

test('antler llama: main.js fetches it only in season, in one line', () => {
  const main = src('../main.js');
  assert.match(main, /import \{ isChristmas \} from '\.\/sim\/season\.js';/);
  assert.match(main, /if \(isChristmas\(\)\) import\('\.\/ui\/season-antler\.js'\)\.then\(\(m\) => m\.mountAntler\(\{ engine \}\)\)/);
  assert.doesNotMatch(main, /^import .*season-antler/m, 'never a static import');
});

test('antler llama: about every 4 to 6 minutes of active play, a calm crossing, a hop under 3 Hz', () => {
  assert.deepEqual(ANTLER_GAP_MS, [240000, 360000]);
  assert.equal(nextGap(0), 240000);
  assert.equal(nextGap(0.999999) <= 360000, true);
  assert.equal(nextGap(0.5), 300000);
  assert.equal(crossMs(390), 5000);
  assert.equal(crossMs(1280), Math.round(1280 / 150 * 1000));
  assert.equal(crossMs(4000), 10000);
  assert.ok(HOP_HZ < 3);
  assert.ok(FADE_MS >= 300);
});

test('antler llama: it pays what a Mystery Box pays, with the box phone pace', () => {
  const rates = { fps: 40, click: 30 };
  const want = Math.max(40, 60, 2) * 12 * prizeMult(null);
  assert.equal(toyPaceFor('boxes', false), 1, 'the desktop has no toy pace');
  assert.equal(boxPay(rates, null, false), want / popupPace('boxes', false));
  assert.equal(boxPay(rates, null, true), popupPay(toyPay(want, 'boxes', toyPaceFor('boxes', true)), popupPace('boxes', true)), 'the phone pace ctx.pay gives a box');
  assert.equal(boxPay({ fps: 0, click: 0 }, null, false) > 0, true, 'a floor early in the run');
  /* the same formula side.js writes for an opened box */
  const side = src('../ui/unlocks/basics/side.js');
  assert.match(side, /const worth = \(ctx, seconds\) => \{ const r = ctx\.rates\(\); return Math\.max\(r\.fps, r\.click \* 2, 2\) \* seconds; \};/);
  assert.match(side, /ctx\.pay\(worth\(ctx, 12\) \* prizeMult\(ctx\.prestige\), 'boxes', mouth\)/);
  assert.match(src('../ui/season-antler.js'), /engine\.pay\(boxPay\(ctx\.rates\(\), ctx\.prestige\), 'boxes', at, 'boxes'\)/);
});

test('antler llama: the pen drawing with antlers, behind the ears, in a box tall enough', () => {
  const svg = antlerLlamaSvg();
  assert.ok(svg.startsWith(llamaSvg().slice(0, 15)), 'the pen llama');
  assert.match(svg, /viewBox="0 -5 26 33"/, 'the viewBox grew for the antlers (llama-pen changed if this fails)');
  assert.match(svg, /<g class="lp-head"><g class="lp-antlers">/, 'drawn first in the head group');
  assert.equal((svg.match(/stroke="#6b4a2b" stroke-width="1\.7"/g) || []).length, 2, 'two antlers, ink first');
});

test('antler llama: blocked by a Golden Button, a card, the phone sheet, the Sticker Book or an ending', () => {
  const fake = ({ body = [], html = [], sel = null } = {}) => ({
    body: { hasAttribute: (a) => body.includes(a) },
    documentElement: { hasAttribute: (a) => html.includes(a) },
    querySelector: (q) => (sel && q.includes(sel) ? {} : null),
  });
  assert.equal(antlerBlocked(fake()), false);
  assert.equal(antlerBlocked(fake({ body: ['data-card-open'] })), true);
  assert.equal(antlerBlocked(fake({ body: ['data-tc-ending'] })), true);
  assert.equal(antlerBlocked(fake({ html: ['data-phone-sheet'] })), true);
  assert.equal(antlerBlocked(fake({ html: ['data-ck-open'] })), true, 'a toy open on the phone glass');
  assert.equal(antlerBlocked(fake({ sel: '.fz-gold' })), true);
  assert.equal(antlerBlocked(fake({ sel: '#sticker-book' })), true);
  assert.equal(antlerBlocked(null), true);
});

test('box paper: stars and dots clear of the ribbon bands and the seal, in the paper white and the ribbon colour', () => {
  const svg = paperSvg('front', { a: '#f00', b: '#00f' });
  assert.match(svg, /fill="#fffdf5"/);
  assert.match(svg, /fill="#00f"/);
  assert.doesNotMatch(svg, /#f00/, 'the body colour stays the theme\'s, untouched');
  for (const [x, , r] of PAPER_SPOTS.front.stars) assert.ok(x + r < 34 || x - r > 45.5, `front star at ${x} clear of the ribbon`);
  for (const [x, y, r] of PAPER_SPOTS.front.stars) assert.ok(Math.hypot(x - 40, y - 76) > 13 + r, `front star at ${x},${y} clear of the seal`);
  for (const [x] of PAPER_SPOTS.front.dots) assert.ok(x < 33 || x > 46.5, `front dot at ${x} clear of the ribbon`);
  for (const [x, , r] of PAPER_SPOTS.lid.stars) assert.ok(x + r < 33 || x - r > 45.4, `lid star at ${x}`);
  const box = code('../ui/unlocks/basics/box-fx.js');
  assert.match(box, /export function createBoxFx\(ctx, \{ paper = isChristmas\(\) \} = \{\}\)/, 'asked once, when Mystery Boxes mount');
  assert.match(box, /\$\{paper \? 'paper' : ''\}/, 'the cache keeps the two looks apart');
  assert.doesNotMatch(box, /ctx\.rng/, 'presentation only');
});

test('Santa hat: the CCP pixel hat cell for cell, placed on the same sprite box', () => {
  assert.equal(SANTA_PIXELS.length, 23);
  for (const row of SANTA_PIXELS) assert.equal(row.length, 29);
  assert.ok(Math.abs(SANTA_BOX.left - 51.12) < 0.01);
  assert.ok(Math.abs(SANTA_BOX.width - 34.1) < 0.01);
  const svg = santaSvg();
  assert.match(svg, /shape-rendering="crispEdges"/);
  const cells = SANTA_PIXELS.join('').replace(/\./g, '').length;
  const drawn = [...svg.matchAll(/width="(\d+)" height="1"/g)].reduce((a, m) => a + Number(m[1]), 0);
  assert.equal(drawn, cells, 'every coloured cell drawn once');
});

test('Santa hat: on by default in season, the first Hat press gives back the run\'s pick, then Santa is one more stop', () => {
  const n = EMI_HATS.length;
  assert.deepEqual(hatPress({ xmas: false, mode: undefined, i: 1 }), { santa: false, i: 2, mode: null }, 'off season: the old cycle');
  assert.deepEqual(hatPress({ xmas: false, mode: 'santa', i: n - 1 }), { santa: false, i: 0, mode: null }, 'off season a stored Santa pick is ignored');
  assert.deepEqual(hatPress({ xmas: true, mode: undefined, i: 2 }), { santa: false, i: 2, mode: 'own' }, 'first press: their pick wins');
  assert.deepEqual(hatPress({ xmas: true, mode: 'own', i: 0 }), { santa: false, i: 1, mode: null });
  assert.deepEqual(hatPress({ xmas: true, mode: 'own', i: n - 1 }), { santa: true, i: n - 1, mode: 'santa' }, 'after the snow globe');
  assert.deepEqual(hatPress({ xmas: true, mode: 'santa', i: n - 1 }), { santa: false, i: 0, mode: 'own' }, 'and round again');
  assert.deepEqual(hatPress({ xmas: false, mode: 'santa', i: 99 }), { santa: false, i: 1, mode: null }, 'a bad stored index never throws');
  assert.ok(SANTA_HAT.line && !/[—–!]/.test(SANTA_HAT.line));
  const emi = src('../ui/unlocks/extras/emi.js');
  assert.match(emi, /if \(isChristmas\(\)\) \{\r?\n\s+ctx\.css\(SANTA_CSS\);/, 'built only in season');
  assert.match(emi, /\.xe-sprite>img\.xe-santa\{position:absolute;inset:auto;/, 'beats .xe-sprite>img, which would stretch the hat over her whole sprite');
});
