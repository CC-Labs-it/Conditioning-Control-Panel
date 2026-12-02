/* Wallpaper wears the picture wall (T&C 1.0.1, #tnc-feedback): on the web the fake desktop used to be an opaque sheet laid
 * over the back layer, so buying it hid the Wall of Frames and the theme's backdrops. Now the desktop is the bottom of the
 * back layer and its wallpaper is the player's picture wall: the run's own Wall of Frames, or the same wall built inside it. */
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { deskWear } from '../ui/unlocks/basics/trunk.js';
import { mountPictureWall } from '../ui/unlocks/routes/slides.js';
import { BY_ID } from '../data/items.js';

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
  assert.match(BY_ID.wallpaper.what, /wearing your pictures/);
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
