// Lane A, wave 5: the shell's colours by role. The default preset changes nothing, drone is green with no pink
// anywhere in the shell, a preset eases over about a second and lands exactly, and the mounted shell (the real
// three.js scene graph, nothing drawn) repaints its tiles, steam and backdrop from one 'preset' event.
import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';
import { PALETTES, paletteFor } from '../core/palette.js';
import { SITES, SITE_NAMES, tonesFor, paletteOf, isDefaultPalette, createTheme, rgbToHsl, THEME_EASE_S } from '../shell/theme.js';

const here = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.resolve(here, '..', '..');
registerHooks({
  resolve(spec, ctx, next) {
    if (spec.startsWith('/dtrh/')) return { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true };
    return next(spec, ctx);
  },
});
if (!globalThis.window) { const w = new EventTarget(); Object.assign(w, { innerWidth: 1280, innerHeight: 720 }); globalThis.window = w; }

const near = (a, b, eps = 1e-9) => a.every((v, i) => Math.abs(v - b[i]) <= eps);
const hueDeg = (c) => rgbToHsl(c)[0] * 360;
// pink to magenta: a deep wine (hue past 340) reads red and belongs to the red censored palette
const isPink = (c) => { const [h, s, l] = rgbToHsl(c); const d = h * 360; return s > 0.15 && l > 0.08 && l < 0.97 && d >= 280 && d <= 340; };

test('the trance palette gives every site exactly the colour the dome had, and keeps the film rainbow', () => {
  const t = tonesFor(PALETTES.trance);
  for (const k of SITE_NAMES) if (SITES[k].today) assert.ok(near(t[k], SITES[k].today), `${k}`);
  assert.equal(t.iri, 1);
  assert.ok(isDefaultPalette(paletteOf(undefined)), 'no preset at all is trance');
  assert.ok(isDefaultPalette(paletteOf({ id: 'nonsense' })), 'an unknown id is trance');
});

test('drone is green on dark in every site, with no pink left and no rainbow', () => {
  const t = tonesFor(PALETTES.drone);
  assert.equal(t.iri, 0);
  for (const k of SITE_NAMES) {
    assert.ok(!isPink(t[k]), `${k} is not pink (hue ${hueDeg(t[k]).toFixed(0)})`);
  }
  for (const k of ['accent', 'steam', 'steamDeep', 'sky', 'low', 'mid', 'threadA']) {
    const h = hueDeg(t[k]);
    assert.ok(h > 100 && h < 170, `${k} reads green (hue ${h.toFixed(0)})`);
  }
  const lum = (c) => 0.2126 * c[0] + 0.7152 * c[1] + 0.0722 * c[2];
  assert.ok(lum(t.low) < lum(tonesFor(PALETTES.trance).low) + 0.08, 'the wash is no brighter than the trance wash');
});

test('no preset but trance and bimbo and sissy puts a pink in the shell', () => {
  for (const id of ['drone', 'goon', 'chastity', 'censored']) {
    const t = tonesFor(PALETTES[id]);
    const pinks = SITE_NAMES.filter((k) => isPink(t[k]) && !(id === 'goon' && SITES[k].role === 'second'));
    assert.deepEqual(pinks, [], `${id}: ${pinks.join(', ')}`);
  }
});

test('a preset palette is used as given, with any missing or malformed role taken from its id', () => {
  const p = paletteOf({ id: 'drone', palette: { accent: '#123456', hot: 'red' } });
  assert.equal(p.accent, '#123456');
  assert.equal(p.hot, PALETTES.drone.hot);
  assert.equal(p.ink, paletteFor('drone').ink);
});

test('a switch eases over about a second, lands exactly, and the same palette again changes nothing', () => {
  const th = createTheme(undefined);
  assert.ok(th.step(0.016), 'the first frame paints');
  assert.equal(th.step(0.016), false, 'then nothing moves');
  assert.equal(th.set({ id: 'trance' }), false, 'the default again: nothing to do');
  assert.equal(th.set({ id: 'drone', palette: PALETTES.drone }), true);
  assert.ok(THEME_EASE_S >= 0.8 && THEME_EASE_S <= 1.5);
  th.step(THEME_EASE_S / 2);
  const mid = th.tones.accent.slice();
  const a = tonesFor(PALETTES.trance).accent, b = tonesFor(PALETTES.drone).accent;
  assert.ok(!near(mid, a, 1e-3) && !near(mid, b, 1e-3), 'half way it is between');
  th.step(THEME_EASE_S);
  for (const k of SITE_NAMES) assert.ok(near(th.tones[k], tonesFor(PALETTES.drone)[k], 1e-12), `${k} landed`);
  assert.equal(th.tones.iri, 0);
  assert.equal(th.set({ id: 'drone' }), false, 'drone again: nothing to do');
  // a switch in the middle of an ease starts from where the colours are, never jumps
  th.set({ id: 'censored' });
  th.step(0.001);
  assert.ok(near(th.tones.accent, tonesFor(PALETTES.drone).accent, 0.01));
});

test('the mounted shell repaints its tiles, steam and backdrop from one preset event', async () => {
  const THREE = await import('../../dtrh/vendor/three/three.module.min.js');
  const switches = await import('../../dtrh/engine/xr/switches.js');
  const { createDome } = await import('../core/state.js');
  const { mountShell } = await import('../shell/index.js');
  switches._reset('?opt=density:24');
  const dome = createDome();
  const world = new THREE.Group();
  const shell = mountShell({ THREE, world, dome, switches });
  shell.frame(0.016);
  const hexOf = (c) => '#' + c.getHexString(THREE.SRGBColorSpace);
  assert.equal(hexOf(shell.shared.uAccent.value), PALETTES.trance.accent, 'trance before any preset');
  let backdrop = null, fog = null;
  world.traverse((o) => { if (o.name === 'backdrop') backdrop = o; if (o.name === 'dome-fog') fog = o; });
  assert.ok(backdrop && fog);
  const tile = shell.tiles.tiles[0].mesh.material.uniforms;
  assert.equal(tile.uAccent.value, shell.shared.uAccent.value, 'a tile reads the shared accent');
  dome.emit('preset', { id: 'drone', niches: ['hypno'], palette: PALETTES.drone });
  for (let k = 0; k < 80; k++) shell.frame(0.016);
  assert.equal(hexOf(shell.shared.uAccent.value), PALETTES.drone.accent, 'the halo is drone');
  const want = tonesFor(PALETTES.drone);
  const fu = fog.material.uniforms;
  // (three's sRGB round trip is good to a few parts in a million)
  assert.ok(near(fu.uTintA.value.clone().convertLinearToSRGB().toArray(), want.steam, 1e-4), 'the steam is drone');
  const bu = backdrop.material.uniforms;
  assert.ok(near(bu.uLow.value.toArray(), want.low, 1e-9), 'the wash is drone');
  assert.ok(near(bu.uFogTint.value.clone().convertLinearToSRGB().toArray(), want.sky, 1e-4), 'the lift behind the steam is drone');
  assert.equal(bu.uIri.value, 0, 'no rainbow');
  assert.equal(tile.uIri.value, 0, 'no rainbow in the film melt');
  assert.equal(shell.themeState().palette, 'drone');
  shell.dispose();
});
