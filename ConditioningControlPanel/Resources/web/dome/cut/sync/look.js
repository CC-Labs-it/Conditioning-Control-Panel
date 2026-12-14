/* ============================================================================
 * dome/cut/sync/look.js - the dome as a music visualizer (lane SYNC, points 5
 * to 7): it gathers the sound and the grid each frame, asks react.js what
 * moves, and hands that to the things that draw.
 *
 *   the shell   through its additive seam shell.react (dome/shell/index.js):
 *               the tiles' small breathing zoom on the kick, the steam's
 *               thickness and count with the bass and the section, the lift
 *               behind it. The shell's colours through its own theme
 *               (shell.theme.set), moved by the section's heat.
 *   the air     floor, mist, dust and breath, built here from the dome's own
 *               factories (air.js)
 *   the heart   the track's picture melting into the fog, its spill and its
 *               steam (heart.js)
 *   the lights  shimmers, the bar's wave, the beat's glow, a hit's ripple, the
 *               ring on the floor, the beat mark (lights.js)
 *
 * The owner flips three options in the headset's picker (or ?opt=name:choice):
 *   react    soft (default) | strong | off     how much the room moves
 *   screen   far (default) | near | off        where the picture hangs
 *   glow     soft (default) | bright | off     the picture's spill on the room
 *   room     dim (default) | lit | dark        the room's own lights under the picture (the dome's dim, which
 *                                              lowers the tiles, the shell and the air together): dim makes the
 *                                              picture the light of the room and lets the shimmers show
 * and the dome's own motion setting halves all of it in `low`.
 *
 * ROUND 6 (lane TONE): while a section's tone is in force (cut.tone.index 0 or
 * more, sync/tone.js) its palette takes the place of the preset's moved by the
 * heat: on each 'tone' the shell's theme and the air are painted with it (each
 * easing over its own second, about the two beats the tone crosses in), and the
 * light shell's hot end follows cut.tone every frame.
 * ==========================================================================*/

import { beatAt, beatTime } from '../core/contract.js';
import { ROOM } from '../../core/state.js';
import { motionK } from '../../core/motion.js';
import { fullPalette, rgbToHsl, hslToRgb, hexToRgb, rgbToHex } from '../../air/tones.js';
import { createReact, REACT_CHOICES, REACT_DEFAULT, heatPalette, heatStep } from './react.js';
import { createHeart, SCREEN_CHOICES, SCREEN_DEFAULT, GLOW_CHOICES, GLOW_DEFAULT } from './heart.js';
import { fitStore, playFit } from './screenFit.js';   // lane DOME: the Session screen's distance, size and tilt (options menu)
import { createLights, createBeatMark, beatMarkMode } from './lights.js';
import { createAir } from './air.js';
import { tonePalette, toneRole } from './tone.js';   // TONE: the room's tone per section
import { kickHeight } from './level.js';
import { createLadder, boardKnob, focusOf, FOCUS, ramp } from './room.js';   // pass 20 (lane ROOM): the multiplier's ladder; pass 22 (SCORE): the focus
import { THEME_EASE_S } from '../../shell/theme.js';
import { STILL } from '../core/contract.js';
import { beatCount } from '../core/contract.js';
import { COLLAGE_CHOICES, COLLAGE_DEFAULT, COLLAGE_LABEL, collageOf } from '../show/collage.js';   // COLLAGE: the floor spiral's amount

const HSL = { rgbToHsl, hslToRgb, hexToRgb, rgbToHex };
export const ROOM_CHOICES = Object.freeze(['dim', 'lit', 'dark']);
export const ROOM_DEFAULT = 'dim';
export const ROOM_DIM = Object.freeze({ lit: 0, dim: 0.34, dark: 0.58 });

/**
 * Pass 31 (lane LEVELS): the fit the picture wears, handed to heart.setFit only when the store's fit (fitStore().get()
 * is the same object until a pick) or the theater changes, so a frame allocates nothing (the fit's key and its clean
 * copy were built every frame before). feed(fit, theater) answers whether it handed one on.
 */
export function createFitFeed(heart) {
  let seen = null, theater = null;
  return (fit, th) => {
    const t = !!th;
    if (fit === seen && t === theater) return false;
    seen = fit; theater = t;
    heart.setFit(t ? fit : playFit(fit));
    return true;
  };
}

export async function mountLook({ THREE, world, field, xr, dome, cut, boot, shell, params }) {
  const switches = boot.switches;
  let choice = switches.option('react', REACT_CHOICES, REACT_DEFAULT);
  let screen = switches.option('screen', SCREEN_CHOICES, SCREEN_DEFAULT);
  let glow = switches.option('glow', GLOW_CHOICES, GLOW_DEFAULT);
  let room = switches.option('room', ROOM_CHOICES, ROOM_DEFAULT);
  // COLLAGE: the option `collage` (show/collage.js) also scales the floor spiral's morph (react.js drive.spiral)
  let collage = switches.option('collage', COLLAGE_CHOICES, COLLAGE_DEFAULT, { label: COLLAGE_LABEL });
  const offs = [];
  offs.push(switches.onOption('collage', (v) => { collage = v; }));   // COLLAGE
  let dimSet = 0;
  const presetId = () => (dome.preset && dome.preset.id) || undefined;
  let base = fullPalette(dome.preset && dome.preset.palette, presetId());
  let painted = 'base';        // the heat step the room is painted for, or 'base'

  const air = createAir({ THREE, world, xr, dome, switches, palette: base, activeCamera: () => boot.activeCamera() });
  const heart = createHeart({ THREE, parent: field, tone: shell && shell.tone, screen, glow });
  const feedFit = createFitFeed(heart);
  const lights = createLights({ THREE, field, world, room: ROOM, tone: shell && shell.tone });
  const markMode = beatMarkMode(params);
  const mark = markMode ? createBeatMark({ THREE, field, cut, mode: markMode, beatTimeOf: beatTime, beatCountOf: beatCount }) : null;
  const react = createReact();
  const inp = { energy: cut.energy, beatS: 0.6, beatsPerBar: 4, sinceBeat: -1, sinceBar: -1, barPos: 0, beatHeight: 0.7, section: null, choice, motion: 1, playing: false };
  const st = { hits: 0, repaints: 0, themeCatch: 0 };
  const ladder = createLadder();   // pass 20 (lane ROOM)
  const boardOn = boardKnob(params) !== 'off';   // pass 22 (lane SCORE): the streak draws the room in round the targets
  let focus = 0;
  let themeT = 1;                  // pass 20: where the shell's theme ease stands, as the look last set it

  if (lights.uniforms.uColHot && base.hot) lights.uniforms.uColHot.value.set(base.hot);
  // TONE (round 6): a new tone repaints the room with its palette (tone.js tonePalette: the shell's theme, the air, each
  // with its own second's ease) and the light shell's hot follows cut.tone every frame
  let tonePal = null, toneN = 0, toneHot = false, toneKey = 'tone0';
  // pass 31 (LEVELS): the paint key is made once a tone, never in a frame
  offs.push(cut.on('tone', (e) => { if (e && e.a && e.b) { tonePal = tonePalette(e.a, e.b); toneN++; toneKey = 'tone' + toneN; } }));
  offs.push(switches.onOption('react', (v) => { choice = REACT_CHOICES.includes(v) ? v : REACT_DEFAULT; }));
  offs.push(switches.onOption('screen', (v) => { screen = v; heart.setScreen(v); }));
  offs.push(switches.onOption('glow', (v) => { glow = v; heart.setGlow(v); }));
  offs.push(switches.onOption('room', (v) => { room = ROOM_CHOICES.includes(v) ? v : ROOM_DEFAULT; }));
  offs.push(cut.on('track', (t) => heart.setVideo(t && t.video ? t.video : null)));
  if (cut.track && cut.track.video) heart.setVideo(cut.track.video);
  // a hit on the beat borrows the room: a ripple of light from where it landed
  const onHit = (e) => { if (e && e.onBeat && e.point && choice !== 'off') { lights.hit(e.point); st.hits++; } };
  offs.push(cut.on('pop', onHit));
  offs.push(cut.on('cut', onHit));
  // a new preset: its palette is the new base, and the room is painted again for the heat in force
  offs.push(dome.on('preset', (p) => {
    base = fullPalette((p || dome.preset || {}).palette, (p && p.id) || presetId());
    if (base.hot && cut.tone.index < 0) lights.uniforms.uColHot.value.set(base.hot);
    painted = null;
  }));

  function paint(heat) {
    // TONE: while a section's tone is in force it is the room's palette (no heat turn on it: the tone is the change)
    if (tonePal && cut.tone.index >= 0) {
      const key = toneKey;
      if (key === painted) return;
      air.setPalette(tonePal, false);
      if (shell && shell.theme) { try { if (shell.theme.set({ id: presetId(), palette: tonePal })) themeT = 0; } catch (e) { /* the shell keeps its colours */ } }
      painted = key; st.repaints++;
      return;
    }
    const want = choice === 'off' ? 'base' : heatStep(heat);
    if (want === painted) return;
    // the first 'preset' of the page repaints with the base itself: let the shell's own ease finish first
    if (shell && shell.theme && shell.theme.easing) return;
    const pal = want === 'base' ? base : heatPalette(base, want, HSL);
    air.setPalette(pal, false);
    if (shell && shell.theme) { try { shell.theme.set({ id: presetId(), palette: pal }); } catch (e) { /* the shell keeps its colours */ } }
    painted = want; st.repaints++;
  }

  /** t is the EYE time (sync/index.js: cut.time() less the lag), so the room moves when the sound is heard. */
  function frame(dt, t, section, level, rate = 1) {
    const grid = cut.grid;
    // pass 20 (lane ROOM): the multiplier's steps 6 and 7 open the floor spiral; the Stillness slows the room's own
    // clocks (the air, the light shell, the floor's turn) by rate, never the picture
    ladder.step(dt, cut.mult ? cut.mult.x : 1);
    inp.open = ladder.floor; inp.rate = rate;
    const rdt = dt * rate;
    const b = beatAt(grid, t);
    const per = grid.beatsPerBar || 4;
    inp.beatsPerBar = per;
    inp.beatS = b.prev != null && b.next != null ? b.next - b.prev : 60 / (grid.bpm || 100);
    inp.sinceBeat = b.prev != null ? t - b.prev : -1;
    if (b.n >= 0) {
      const one = beatTime(grid, b.n - (b.n % per));
      inp.sinceBar = one != null ? t - one : -1;
      inp.barPos = (b.n + b.phase) / per;
      inp.beatHeight = kickHeight(level && level.beat, b.n);
    } else { inp.sinceBar = -1; inp.barPos = 0; inp.beatHeight = 0.7; }
    inp.section = section;
    inp.choice = choice;
    inp.motion = motionK();
    inp.playing = cut.phase === 'play';
    inp.roomDim = cut.track ? ROOM_DIM[room] || 0 : 0;
    inp.dropE = cut.energy.drop || 0;
    inp.collage = collageOf(collage).spiral;   // COLLAGE: the floor spiral's amount
    focus = ramp(focus, focusOf(cut, boardOn), dt, FOCUS.slewS, FOCUS.slewS);   // pass 22 (SCORE): in and back over 1.2 s
    inp.focus = focus;
    const d = react.step(dt, inp);
    if (Math.abs(d.dim - dimSet) > 0.002 || (d.dim === 0 && dimSet !== 0)) { dimSet = d.dim; dome.setDim(dimSet); }

    if (shell && shell.react) { shell.react.zoom = d.zoom; shell.react.fog = d.fog; shell.react.puffs = d.puffs; shell.react.sky = d.sky; }
    air.frame(dt, d, rate);
    // the shell's theme eases on room time (main.js steps shell.frame by the rate), so in a Stillness the cool tone
    // would take 1/rate as long to cross: the look steps the theme by the rest of the real time, and never lands it
    // (the shell's own step does, and paints)
    if (shell && shell.theme && shell.theme.easing && rate < 1 && themeT < 1) {
      const extra = Math.min(dt * (1 - rate), Math.max(0, (0.98 - themeT) * THEME_EASE_S - dt * rate));
      if (extra > 0) { shell.theme.step(extra); themeT += extra / THEME_EASE_S; st.themeCatch++; }
    }
    themeT = shell && shell.theme && shell.theme.easing ? themeT + (dt * Math.min(STILL.roomMax, rate)) / THEME_EASE_S : 1;
    feedFit(fitStore().get(), cut.theater);   // lane DOME: a Session wears the fit; pass 22: Play its tilt (pass 31: only on a change)
    heart.frame(dt, d, cut.track ? 1 : 0);
    lights.setVideo(heart.texture, heart.live);
    lights.setHeart(heart.spans.el, heart.spans.halfAz, heart.spans.halfEl, heart.spans.r, heart.spans.drop);   // HAZE: the distance too, so the steam's pulse leaves from the picture; TUNE: the portrait drop
    lights.frame(rdt, d, choice === 'off' ? 0 : 1);
    // TONE: the light shell's hot end (its shimmers, the bar's wave, the steam's pulse on the shell) is the tone's
    if (cut.tone.index >= 0) { toneRole('hot', cut.tone, lights.uniforms.uColHot.value); toneHot = true; }
    else if (toneHot) { toneHot = false; if (base.hot) lights.uniforms.uColHot.value.set(base.hot); }
    paint(d.heat);
    if (mark) mark.frame(dt, t);
  }

  return {
    frame,
    heart, lights, air,
    stats() {
      const d = react.drive, r = (v) => Math.round(v * 1000) / 1000;
      return {
        react: choice, screen, glow, room, dim: r(d.dim), focus: r(focus), painted, ...st, floorOpen: r(ladder.floor), beatmark: mark ? mark.stats() : 'off',
        drive: { zoom: r(d.zoom), fog: r(d.fog), puffs: r(d.puffs), sky: r(d.sky), amb: r(d.amb), shimmer: r(d.shimmer), waveA: r(d.waveA),
          ringA: r(d.ringA), dust: r(d.dust), heat: r(d.heat), hush: r(d.hush), drop: r(d.drop), glow: r(d.glow), k: r(d.k) },
        seam: shell && shell.react ? { ...shell.react } : null,
        heart: heart.stats(), air: air.stats(),
        draws: [...heart.meshes, ...lights.meshes, ...(mark ? [mark.mesh] : [])].filter((m) => m.visible).length + air.stats().families.length,
      };
    },
    dispose() {
      for (const off of offs) { try { off(); } catch (e) { /* ignore */ } }
      if (shell && shell.react) { shell.react.zoom = 0; shell.react.fog = 1; shell.react.puffs = 1; shell.react.sky = 0; }
      if (dimSet) dome.setDim(0);
      if (shell && shell.theme) { try { shell.theme.set(dome.preset || null); } catch (e) { /* ignore */ } }
      if (mark) mark.dispose();
      lights.dispose(); heart.dispose(); air.dispose();
    },
  };
}
