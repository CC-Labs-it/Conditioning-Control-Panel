/* Wallpaper wears the picture wall (T&C 1.0.1, #tnc-feedback): on the web the fake desktop used to be an opaque sheet laid
 * over the back layer, so buying it hid the Wall of Frames and the theme's backdrops. Now the desktop is the bottom of the
 * back layer and its wallpaper is the player's picture wall: the run's own Wall of Frames, or the same wall built inside it. */
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { deskWear, deskIconBox } from '../ui/unlocks/basics/trunk.js';
import { mountPictureWall } from '../ui/unlocks/routes/slides.js';
import { BY_ID } from '../data/items.js';
import { FAKE_DESKTOP } from '../data/content/fakes.js';
import { CLAUSES } from '../data/content/clauses.js';
import { existsSync } from 'node:fs';
import { WALLPAPER_DEMO, DESIGN, demoSources } from '../dev/gen-items.mjs';

const read = (name) => readFileSync(new URL('../' + name, import.meta.url), 'utf8');
const block = (src, from, to) => src.slice(src.indexOf(from), src.indexOf(to, src.indexOf(from)));

test('the desktop wears the run\'s Wall when it has one, its own picture wall when there are pictures, else the spiral', () => {
  assert.deepEqual(deskWear({ runWall: true, source: 'own' }), { ownWall: false, spiral: false }, 'the Wall of Frames is the wallpaper');
  assert.deepEqual(deskWear({ runWall: false, source: 'own' }), { ownWall: true, spiral: false });
  assert.deepEqual(deskWear({ runWall: false, source: 'scrolller' }), { ownWall: true, spiral: false });
  assert.deepEqual(deskWear({ runWall: false, source: 'none' }), { ownWall: false, spiral: true }, 'empty frames: the old desktop');
  assert.deepEqual(deskWear({ runWall: false, source: 'none', spiralElsewhere: true }), { ownWall: false, spiral: false });
});

test('the desktop is the bottom of the back layer, so nothing behind the page is covered by it any more', () => {
  const wp = block(read('ui/unlocks/basics/trunk.js'), '  wallpaper: {', '  tunnel: {');
  assert.ok(wp.includes('back.insertBefore(desk, back.firstChild);'), 'the desk goes under everything already in the layer');
  assert.ok(wp.includes('pics = mountPictureWall(ctx, desk)'), 'its own wall is the Wall of Frames code itself');
  assert.ok(wp.includes("e.dataset.fzOwner === 'v_wall'"), 'icons and taskbar ride just above the run\'s Wall');
  assert.ok(wp.includes("ctx.on('pictures', wear)"), 'a source change puts the wall on or takes it off');
  assert.ok(wp.includes("icons.className = 'wp-icons';"), 'the phone cockpit still hides the icon column');
  assert.equal(BY_ID.wallpaper.what, 'The page turns into a fake desktop, and your pictures are its wallpaper.');
  assert.doesNotMatch(BY_ID.wallpaper.what, /real wallpaper/, 'nothing in the app or a host changes the real one');
  assert.ok(!/[–—!]/.test(BY_ID.wallpaper.what));
  /* The Wall of Frames row builds the same wall as before. */
  assert.ok(block(read('ui/unlocks/routes/slides.js'), '  v_wall: {', '  v_fav: {').includes("mountPictureWall(ctx, 'back');"));
});

test('a desktop wall stops its clocks and leaves the page when the run buys its own Wall', () => {
  const made = [], stopped = [];
  const make = (tag) => {
    const e = { tag, style: {}, dataset: {}, className: '', children: [], removed: false, remove() { this.removed = true; } };
    made.push(e);
    return e;
  };
  const ctx = {
    gentle: false, rng: () => 0.5, has: () => false, pick: () => null, palette: () => ({ themes: [] }),
    bounds: () => ({ w: 390, h: 844 }), css() {}, anim() {},
    el: (tag, css, text, parent) => { const e = make(tag); e.cssText = css; if (parent && typeof parent === 'object') parent.children.push(e); return e; },
    every: () => { const off = () => stopped.push('every'); return off; },
    on: () => () => stopped.push('on'),
    pictures: { next: async () => null, rewardRevision: 0, source: 'own' },
  };
  const desk = make('div');
  const wall = mountPictureWall(ctx, desk);
  assert.equal(desk.children[0], wall.host);
  wall.off();
  assert.equal(wall.host.removed, true);
  assert.deepEqual(stopped.sort(), ['every', 'every', 'every', 'on']);
});

test('the icon column stays whole on screen under Page Tilt at 1360, 1920 and 390, with a plate under every label', () => {
  const t = 2.2 * Math.PI / 180;
  for (const [w, h] of [[1360, 800], [1920, 1080], [390, 844]]) {
    const box = deskIconBox({ w, h });
    /* The column's bottom-left corner, leaned the worse way: it must stay at least 8 px inside the left and bottom edges. */
    const dx = -w / 2 + box.left, dy = h / 2 - box.bottom;
    for (const s of [-1, 1]) {
      const x = dx * Math.cos(s * t) - dy * Math.sin(s * t) + w / 2, y = dx * Math.sin(s * t) + dy * Math.cos(s * t) + h / 2;
      assert.ok(x >= 8, `${w}x${h} lean ${s}: left ${x.toFixed(1)}`);
      assert.ok(h - y >= 8, `${w}x${h} lean ${s}: bottom ${(h - y).toFixed(1)}`);
    }
  }
  assert.deepEqual(deskIconBox({ w: 1360, h: 800, lean: 0 }), { left: 10, bottom: 34 }, 'no tilt: the old spot');
  const wp = block(read('ui/unlocks/basics/trunk.js'), '  wallpaper: {', '  tunnel: {');
  assert.ok(wp.includes('transform:scale(calc(1 / var(--tilt-grow, 1)))'), 'the chrome undoes the back layer enlargement');
  assert.match(wp, /background:rgba\(27,34,48,\.86\);color:#fff;/, 'labels sit on a taskbar-coloured plate');
  assert.ok(!/animation|ctx\.anim\(i|ctx\.anim\(icons/.test(wp.slice(wp.indexOf('for (const name of FAKE_DESKTOP.icons)'), wp.indexOf('const placeIcons'))), 'the plates never move');
});

test('the desktop card and its clause carry the owner-approved words, with no real-wallpaper claim', () => {
  assert.equal(FAKE_DESKTOP.body, 'This is a picture of a desktop, wallpapered with your pictures. Your real one is untouched.');
  assert.equal(CLAUSES.wallpaper[0], 'I accept a desktop that is only a picture, wearing my pictures. My real one is left alone.');
  for (const s of [FAKE_DESKTOP.body, ...CLAUSES.wallpaper]) assert.doesNotMatch(s, /real (desktop )?wallpaper|panic puts/i);
});

test('the Wallpaper shop demo is the picture-tile desktop the generator makes: no words, no Panic pitch', () => {
  const tree = read('ui/demos/basics.js').split('\r\n').join('\n');
  const block = (src) => (/^  wallpaper: \(k\) => \{[\s\S]+?^  \},\n/m.exec(src) || [''])[0];
  assert.equal(block(tree), WALLPAPER_DEMO, 'ui/demos/basics.js carries the generator\'s block');
  assert.equal((WALLPAPER_DEMO.match(/k\.pic\(/g) || []).length, 1);
  assert.match(WALLPAPER_DEMO, /i < 6; i\+\+\) w\.appendChild\(k\.pic\(/, 'six tiles, 3 x 2');
  assert.doesNotMatch(WALLPAPER_DEMO, /Panic|Try CCP|k\.ad\(|k\.btn\(|k\.finger\(|k\.spiral\(/);
  if (existsSync(DESIGN)) assert.equal(block(demoSources()['basics.js']), WALLPAPER_DEMO, 'the generator swaps the design source\'s block');
});
