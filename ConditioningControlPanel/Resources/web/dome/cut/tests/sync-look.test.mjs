// Lane SYNC: what moves to what (sync/react.js), the heart's shape (sync/heart.js) and the shell's seam, no browser.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createReact, restDrive, slew, sectionLook, heatPalette, heatStep, GAINS, REACT_CHOICES, REACT_DEFAULT, FULL_VIEW_RISE_S, HEAT_HOME } from '../sync/react.js';
import { heartAlpha, pictureSpans, puffHomes, SHRINK, PORTRAIT_SHRINK, LANDSCAPE_SHRINK, SCREENS, SCREEN_CHOICES, SCREEN_DEFAULT, GLOW_CHOICES, GLOWS, GROW, PUFFS } from '../sync/heart.js';
import { beatMarkMode, MARK } from '../sync/lights.js';
import { rgbToHsl, hslToRgb, hexToRgb, rgbToHex } from '../../air/tones.js';
import { PALETTES } from '../../core/palette.js';
import { PLAY } from '../core/contract.js';

const HSL = { rgbToHsl, hslToRgb, hexToRgb, rgbToHex };
const loud = { level: 1, kick: 1, bass: 1, mid: 1, high: 1 };
const quiet = { level: 0, kick: 0, bass: 0, mid: 0, high: 0 };
const inp = (over = {}) => ({ energy: loud, beatS: 0.47, beatsPerBar: 4, sinceBeat: 0.1, sinceBar: 0.3, barPos: 5.2, beatHeight: 1,
  section: { kind: 'build', energy: 0.8, since: 5, until: 20, next: 'drop' }, choice: 'soft', motion: 1, playing: true, roomDim: 0.34, ...over });
const run = (r, seconds, i, fps = 90) => { for (let k = 0; k < seconds * fps; k++) r.step(1 / fps, i); return r.drive; };

test('the options: soft is the default, off holds the room at rest', () => {
  assert.equal(REACT_DEFAULT, 'soft');
  assert.deepEqual([...REACT_CHOICES], ['soft', 'strong', 'off']);
  const r = createReact();
  const d = run(r, 3, inp({ choice: 'off' }));
  const rest = restDrive();
  for (const k of ['zoom', 'fog', 'puffs', 'sky', 'shimmer', 'waveA', 'ringA', 'beat', 'dust', 'mist', 'drop', 'swell']) assert.ok(Math.abs(d[k] - rest[k]) < 1e-9, k + ' moved with react off: ' + d[k]);
  assert.ok(GAINS.strong.zoom > GAINS.soft.zoom && GAINS.off.zoom === 0);
});

test('no strobe: a jump of the sound takes at least 0.3 s to arrive in every whole-view term', () => {
  const fps = 90;
  for (const choice of ['soft', 'strong']) {
    const r = createReact();
    run(r, 4, inp({ energy: quiet, choice, section: { kind: 'break', energy: 0.2, since: 9, until: 30, next: 'build' } }));
    const ranges = { amb: 1.3, glow: 1.5, sky: 0.3, fog: 1.5, drop: 1, dim: 1 };
    const before = { ...r.drive };
    const worst = { amb: 0, glow: 0, sky: 0, fog: 0, drop: 0, dim: 0 };
    // the loudest thing at once: a drop begins with everything at full
    const now = inp({ energy: loud, choice, section: { kind: 'drop', energy: 1, since: 0, until: 8, next: 'break' } });
    let prev = before;
    for (let k = 0; k < fps * 2; k++) {
      now.section.since = k / fps;
      r.step(1 / fps, now);
      for (const key of Object.keys(worst)) worst[key] = Math.max(worst[key], Math.abs(r.drive[key] - prev[key]) * fps / ranges[key]);
      prev = { ...r.drive };
    }
    for (const key of Object.keys(worst)) assert.ok(worst[key] <= 1 / FULL_VIEW_RISE_S + 1e-6, choice + ' ' + key + ' moves ' + worst[key].toFixed(2) + ' ranges a second');
  }
  assert.ok(Math.abs(slew(0, 1, 0.1, 0.3) - 1 / 3) < 1e-9);
  assert.ok(Math.abs(slew(1, 0, 0.1, 0.3, 0.5) - 0.8) < 1e-9);
});

test('one layer, one voice: each band moves its own thing', () => {
  const only = (band) => ({ ...quiet, level: 0.5, [band]: 1 });
  const base = run(createReact(), 3, inp({ energy: { ...quiet, level: 0.5 } }));
  const kick = run(createReact(), 3, inp({ energy: only('kick') }));
  assert.ok(kick.zoom > base.zoom + 0.005 && kick.swell > 0 && kick.beat > 0, 'the kick is the breath');
  assert.ok(Math.abs(kick.fog - base.fog) < 1e-6 && Math.abs(kick.dust - base.dust) < 1e-6);
  const bass = run(createReact(), 3, inp({ energy: only('bass') }));
  assert.ok(bass.fog > base.fog + 0.1 && bass.mist > base.mist, 'the bass is the fog');
  assert.equal(bass.zoom, base.zoom);
  const mid = run(createReact(), 3, inp({ energy: only('mid') }));
  assert.ok(mid.shimmer > base.shimmer + 0.2 && mid.flow > base.flow, 'the mids are the shimmers and their travel');
  const high = run(createReact(), 3, inp({ energy: only('high') }));
  assert.ok(high.dust > base.dust + 0.3, 'the highs are the dust');
  assert.ok(Math.abs(high.shimmer - base.shimmer) < 1e-6);
});

test('the breathing zoom is small, and low motion halves it', () => {
  const full = createReact().step(1 / 90, inp());
  assert.ok(full.zoom > 0 && full.zoom <= 0.015, 'soft zoom ' + full.zoom);
  const strong = createReact().step(1 / 90, inp({ choice: 'strong' }));
  assert.ok(strong.zoom <= 0.03);
  const low = createReact().step(1 / 90, inp({ motion: 0.5 }));
  assert.ok(Math.abs(low.zoom - full.zoom / 2) < 1e-9);
  assert.ok(Math.abs(low.ringA - full.ringA / 2) < 1e-9);
});

test('the section: the fog clears in a break, the bar before a drop hushes, the drop surges then settles', () => {
  const build = run(createReact(), 6, inp());
  const brk = run(createReact(), 6, inp({ section: { kind: 'break', energy: 0.3, since: 5, until: 20, next: 'build' } }));
  assert.ok(brk.fog < build.fog - 0.2 && brk.puffs < build.puffs && brk.heat < build.heat);
  assert.ok(sectionLook('break').fog < sectionLook('build').fog && sectionLook('drop').heat === 1);
  assert.ok(sectionLook('something else', 0.9).heat > sectionLook('something else', 0.1).heat);
  // the last bar before a drop
  const r = createReact();
  run(r, 4, inp());
  const hushed = run(r, 1.5, inp({ section: { kind: 'build', energy: 0.8, since: 12, until: 0.3, next: 'drop' } }));
  assert.ok(hushed.hush > 0.6, 'hush ' + hushed.hush);
  assert.ok(hushed.dim > 0.34, 'the room goes a little further down before the drop');
  // the drop itself
  const sec = { kind: 'drop', energy: 1, since: 0, until: 8, next: 'break' };
  let peak = 0;
  for (let k = 0; k < 90 * 1; k++) { sec.since = k / 90; r.step(1 / 90, inp({ section: sec, sinceBar: sec.since })); peak = Math.max(peak, r.drive.drop); }
  assert.ok(peak > 0.5, 'the surge reached ' + peak);
  assert.ok(r.drive.waveA > build.waveA || peak > 0.5);
  for (let k = 0; k < 90 * 6; k++) { sec.since = 1 + k / 90; r.step(1 / 90, inp({ section: sec })); }
  assert.ok(r.drive.drop < 0.05, 'and settled: ' + r.drive.drop);
  assert.ok(r.drive.dim <= 0.34 + 1e-6);
});

test('the ring runs out over one beat and the wave over two', () => {
  const r = createReact();
  const a = { ...r.step(1 / 90, inp({ sinceBeat: 0.05, sinceBar: 0.05 })) };
  const b = { ...r.step(1 / 90, inp({ sinceBeat: 0.4, sinceBar: 0.4 })) };
  assert.ok(b.ringR > a.ringR && b.ringA < a.ringA);
  assert.ok(b.waveR > a.waveR);
  const gone = r.step(1 / 90, inp({ sinceBeat: 0.6, sinceBar: 1.2 }));
  assert.equal(gone.ringA, 0);
  assert.equal(gone.waveA, 0);
});

test('the colours move with the heat: the palette itself at home, cooler and paler in a break', () => {
  const pal = PALETTES.trance;
  assert.deepEqual(heatPalette(pal, HEAT_HOME, HSL), { ...pal });
  const cool = heatPalette(pal, 0, HSL), hot = heatPalette(pal, 1, HSL);
  const h = (hex) => rgbToHsl(hexToRgb(hex));
  assert.notEqual(cool.accent, pal.accent);
  assert.ok(h(cool.accent)[1] < h(pal.accent)[1], 'a break is less saturated');
  assert.ok(h(hot.accent)[1] >= h(pal.accent)[1] - 1e-6);
  assert.equal(cool.ink, pal.ink);
  assert.equal(heatStep(0.4), 0.5);
  assert.equal(heatStep(0.93), 1);
});

test('the heart has no edge to find: its alpha is zero at its own border and the patch border, whatever the noise', () => {
  assert.ok(heartAlpha(0, 0) > 0.99);
  for (const n1 of [-0.5, 0, 0.5]) for (const n2 of [-0.5, 0, 0.5]) {
    for (let k = 0; k <= 40; k++) {
      const u = -1 + (2 * k) / 40;
      // the picture's own border is at |q| = 1, that is |p| = 1 / GROW
      assert.equal(heartAlpha(1 / GROW, u / GROW, n1, n2), 0);
      assert.equal(heartAlpha(u / GROW, 1 / GROW, n1, n2), 0);
      // the patch's square
      assert.equal(heartAlpha(1, u, n1, n2), 0);
      assert.equal(heartAlpha(u, -1, n1, n2), 0);
    }
  }
  // round 2: solid over most of the picture, then a short soft rim (no step, never the long fade of round 1)
  let last = 1;
  for (let k = 0; k <= 200; k++) {
    const a = heartAlpha((k / 200) / GROW, 0);
    if (k <= 170) assert.ok(a > 0.98, 'solid out to 85 per cent of the half span, ' + a + ' at ' + k);
    assert.ok(a <= last + 1e-9 && last - a < 0.12, 'a step of ' + (last - a) + ' at ' + k);
    last = a;
  }
  assert.equal(last, 0);
  // and on a diagonal it is solid well inside the corner, round at the corner itself
  assert.ok(heartAlpha(0.7 / GROW, 0.7 / GROW) > 0.98);
  assert.ok(heartAlpha(0.95 / GROW, 0.95 / GROW) < 0.05);
});

test('the heart fits a tall picture and a wide one inside its box, behind the play window', () => {
  for (const choice of ['far', 'near']) {
    const box = SCREENS[choice].boxDeg;
    for (const aspect of [360 / 640, 640 / 360, 1, 4 / 3]) {
      const s = pictureSpans(aspect, choice);
      const w = (2 * s.halfAz * 180) / Math.PI, h = (2 * s.halfEl * 180) / Math.PI;
      assert.ok(w <= box[0] + 1e-6 && h <= box[1] + 1e-6, choice + ' ' + aspect + ': ' + w + ' x ' + h);
      assert.ok(Math.abs(w / h - aspect) < 1e-6);
      // round 10 (lane LEVELS): as large as the box allows, then drawn at SHRINK of it
      const k = SHRINK * (aspect < 1 ? PORTRAIT_SHRINK : LANDSCAPE_SHRINK);   // pass 26: a portrait picture is smaller again; pass 27: a landscape one too
      assert.ok(Math.abs(w - box[0] * k) < 1e-6 || Math.abs(h - box[1] * k) < 1e-6, 'a tenth under what the box allows');
      assert.ok(s.r > PLAY.bubbleDist[1], 'the picture hangs behind the farthest bubble');
    }
  }
  assert.equal(SCREEN_DEFAULT, 'far');
  assert.ok(SCREEN_CHOICES.includes('off') && GLOW_CHOICES.includes('off') && GLOWS.off === 0);
});

test('the heart\'s steam is laid the same way every run, in the band where the picture thins', () => {
  const a = puffHomes(), b = puffHomes();
  assert.deepEqual(a.home, b.home);
  assert.equal(a.home.length, PUFFS.count * 4);
  for (let i = 0; i < PUFFS.count; i++) {
    const k = a.home[i * 4 + 1];
    assert.ok(k >= PUFFS.k[0] - 1e-6 && k <= PUFFS.k[1] + 1e-6);
    assert.ok(a.info[i * 2] >= PUFFS.size[0] - 1e-6 && a.info[i * 2] <= PUFFS.size[1] + 1e-6);
  }
});

test('the beat mark is asked for in the address, and its tick is CCP\'s own pop', () => {
  assert.equal(beatMarkMode(new URLSearchParams('')), 0);
  assert.equal(beatMarkMode(new URLSearchParams('beatmark=1')), 1);
  assert.equal(beatMarkMode(new URLSearchParams('beatmark=2')), 2);
  assert.match(MARK.tickUrl, /\/__sounds\/bubbles\/Pop\.mp3$/);
});

test('the shell\'s seam is neutral until written: 1, 1, 0, 0, and the sync lane makes no sound of its own', () => {
  const shell = readFileSync(new URL('../../shell/index.js', import.meta.url), 'utf8');
  assert.match(shell, /const react = \{ fog: 1, puffs: 1, sky: 0, zoom: 0 \};/);
  assert.match(shell, /if \(react\.fog !== 1 \|\| react\.puffs !== 1\)/);
  const tiles = readFileSync(new URL('../../shell/tiles.js', import.meta.url), 'utf8');
  assert.match(tiles, /if \(shared\.zoom\) u\.uScale\.value \*= 1 \+ shared\.zoom \* \(1 - s\);/);
  // no generated tone anywhere in the lane (the owner's rule): no oscillator, no noise buffer, no speech
  for (const f of ['index.js', 'look.js', 'lights.js', 'heart.js', 'air.js', 'live.js', 'react.js', 'level.js', 'plan.js', 'devtrack.js']) {
    const src = readFileSync(new URL('../sync/' + f, import.meta.url), 'utf8');
    assert.ok(!/createOscillator|speechSynthesis|SpeechSynthesisUtterance|createBuffer\(/.test(src), f + ' makes a sound of its own');
  }
});
