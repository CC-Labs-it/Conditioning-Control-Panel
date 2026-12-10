import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';
import { createColourEase, paletteFor, hexNumber } from '../core/palette.js';
import { SHARP } from '../core/sharp.js';

const threeUrl = pathToFileURL(path.join(path.dirname(fileURLToPath(import.meta.url)), '..', '..', 'dtrh', 'vendor', 'three', 'three.module.min.js')).href;
registerHooks({ resolve(spec, ctx, next) { return spec === 'three' ? next(threeUrl, ctx) : next(spec, ctx); } });

/* Wave 5, lane P: the core's share. The `sharp` clash (DtRH's session owns the option and applies the framebuffer
 * scale once, at each Enter; the dome registers and applies nothing), and the clear colour's ease. The emulated
 * headset run proves the scale is set once per Enter (w5-p-*.json); this test pins the source. */

const here = path.dirname(fileURLToPath(import.meta.url));
const read = (rel) => fs.readFileSync(path.join(here, '..', rel), 'utf8');
const code = (s) => s.replace(/\/\*[\s\S]*?\*\//g, '').replace(/\/\/[^\n]*/g, '');

test('the dome never registers `sharp` nor sets the framebuffer scale: the kit session is the one owner', () => {
  for (const rel of ['core/boot.js', 'main.js', 'core/turn.js', 'core/dip.js', 'presets/index.js', 'presets/card.js', 'menu/index.js', 'sound/index.js']) {
    const c = code(read(rel));
    assert.ok(!/option\(\s*['"]sharp['"]/.test(c), `${rel} registers no sharp option`);
    assert.ok(!/setFramebufferScaleFactor/.test(c), `${rel} never sets the scale`);
  }
  const session = code(fs.readFileSync(path.join(here, '..', '..', 'dtrh', 'engine', 'xr', 'session.js'), 'utf8'));
  assert.equal((session.match(/switches\.option\('sharp'/g) || []).length, 1, 'the kit registers it once');
  assert.equal((session.match(/setFramebufferScaleFactor\(/g) || []).length, 1, 'and sets the scale in one place (setSharp, at Enter)');
  // the dome hands the kit its own table, once
  const boot = code(read('core/boot.js'));
  assert.equal((boot.match(/sharp:\s*SHARP/g) || []).length, 1, 'boot passes SHARP to installXR');
});

test('the dome\'s sharp table: 1, 1.2, 1.4 with 1.2 the default, read by the kit; DtRH\'s own table stands without one', async () => {
  const S = await import('../../dtrh/engine/xr/session.js');
  const t = S.sharpTable(SHARP);
  assert.deepEqual(Object.keys(t.scales), ['1', '1.2', '1.4'], 'the picker order the dome always had');
  assert.equal(t.fallback, '1.2');
  assert.equal(S.sharpScale('1', t), 1);
  assert.equal(S.sharpScale('1.2', t), 1.2);
  assert.equal(S.sharpScale('1.4', t), 1.4);
  assert.equal(S.sharpScale('soft', t), 1.2, 'a DtRH choice means nothing here: the dome default');
  assert.equal(S.sharpScale(null, t), 1.2);
  const kit = S.sharpTable(null);
  assert.deepEqual(Object.keys(kit.scales), ['full', 'soft', 'softer']);
  assert.equal(kit.fallback, 'soft');
  assert.equal(S.sharpScale('1.2'), 0.85, 'a dome choice means nothing to DtRH: its default');
  assert.equal(S.sharpScale('soft'), 0.85);
  assert.deepEqual(S.sharpTable({ scales: { a: 'x', b: -1 } }), kit, 'an unusable table: DtRH\'s');
  assert.equal(S.sharpTable({ scales: { '2': 2 }, fallback: 'nope' }).fallback, '2');
});

test('one saved value, two pages: each takes it only when it is one of its own choices, else its own default', async () => {
  const SAVE_KEY = 'dtrh.xr.options.v1';
  const store = new Map();
  globalThis.localStorage = { getItem: (k) => (store.has(k) ? store.get(k) : null), setItem: (k, v) => store.set(k, String(v)), removeItem: (k) => store.delete(k) };
  const S = await import('../../dtrh/engine/xr/session.js');
  const dome = S.sharpTable(SHARP), kit = S.sharpTable(null);
  let n = 0;
  // a fresh module instance per page visit, so each reads the shared key afresh as a new page would
  const visit = async (table) => {
    const sw = await import('../../dtrh/engine/xr/switches.js?visit=' + (++n));
    return { sw, value: sw.option('sharp', Object.keys(table.scales), table.fallback) };
  };
  try {
    assert.equal((await visit(dome)).value, '1.2', 'a fresh profile: 1.2');
    store.set(SAVE_KEY, JSON.stringify({ sharp: '1.4' }));
    assert.equal((await visit(dome)).value, '1.4', 'a choice he stored before wave 5 still counts');
    assert.equal((await visit(kit)).value, 'soft', 'DtRH never reads the dome\'s 1.4');
    const d = await visit(kit);
    d.sw.setOption('sharp', 'full');
    assert.equal(JSON.parse(store.get(SAVE_KEY)).sharp, 'full');
    assert.equal((await visit(dome)).value, '1.2', 'the dome never reads DtRH\'s full: its default');
    assert.equal(S.sharpScale((await visit(dome)).value, dome), 1.2);
  } finally {
    delete globalThis.localStorage;
  }
});

test('the clear colour eases from ink to ink over a second, and jumps on the first preset', () => {
  const trance = hexNumber(paletteFor('trance').ink);
  const drone = hexNumber(paletteFor('drone').ink);
  assert.equal(trance, 0x140a18, 'the default is the dome\'s dark of before');
  const e = createColourEase(trance, 1);
  assert.equal(e.value, trance);
  e.set(drone);
  assert.equal(e.moving, true);
  const half = e.step(0.5);
  const ch = (c, s) => (c >> s) & 255;
  for (const s of [16, 8, 0]) {
    const lo = Math.min(ch(trance, s), ch(drone, s)), hi = Math.max(ch(trance, s), ch(drone, s));
    assert.ok(ch(half, s) >= lo && ch(half, s) <= hi);
  }
  e.step(0.6);
  assert.equal(e.value, drone);
  assert.equal(e.moving, false);
  // a new ease starts from where the colour is, never a jump back
  e.set(trance); const a = e.step(0.25); e.set(drone); assert.equal(e.value, a);
  e.set(trance, true);
  assert.equal(e.value, trance);
  assert.equal(e.moving, false);
});
