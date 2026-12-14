/* ============================================================================
 * dome/cut/haze/index.js - the pink steam all around the seated player and the
 * light that plays in it (lane HAZE, round 2 wave 2).
 *
 *   mount({ THREE, renderer, scene, world, field, xr, dome, media, cut, boot, shell, params })
 *     -> { api, frame(dt), dispose() }
 *
 * The owner: "pink fog/steam (actual particles, allaround us, like a dense
 * field of puffs or clouds, where we can play with shimmers, and light effects
 * on the music)". Three parts, two draws, one reading of the music:
 *
 *   field.js   where the puffs stand (clear in the middle of the view, dense
 *              toward the sides, the floor and overhead; pure, node tested)
 *   light.js   what the music does to the light (pure, node tested): the kick
 *              a pulse out from the video, the bass a bright and dark recovery,
 *              the hats glints, the snare one side, the build gathers, the drop
 *              blooms, the section's colours
 *   steam.js   the puffs, one instanced draw, lit in the vertex shader
 *   shafts.js  a few beams from the video through the steam, one draw
 *   bus.js     shared with sync/lights.js (also this lane's), so the dome's
 *              light shell answers the same pulses and colours: one picture
 *
 * Everything lives in the field group (it stays in front of the body when the
 * room turns, as the video and the play window do). The music comes only from
 * the contract: cut.energy (read at the eye time by the sync lane) and the
 * events 'onset' (kick, snare, hat), 'drop' and 'section'. With no music lane
 * telling kicks, the kick falls back to the grid's 'beat'.
 *
 * Options (the kit's switches, the headset's picker, or ?opt=steam:dense):
 *   steam   thin | lush (default) | dense   how many puffs, how thick; thin is
 *                                           also the cheaper cloud shader
 *   lights  soft | rich (default)           how much the light plays
 * and the dome's motion setting halves the drift and every light in `low`.
 * Round 6 (lane TONE): the steam's colours follow the room's tone per section
 * (cut.tone): its body and pale cores and the shafts through the shell's
 * theme, which the sync lane paints with the tone, and the heat's cool and hot
 * ends read every frame from cut.tone (sync/tone.js toneRole).
 * Round 9 (lane HOUSE): the Deeper performance's pink and haptic cues (haze/cue.js): a long pink band swells the
 * steam and leans it pink (the sync lane holds the room's tone on the pink pair meanwhile), a short one is a soft
 * pulse of pink light in the steam and on the shell, and a haptic moment swells the light in the steam along its toy
 * pattern. No controller rumble. They only move uniforms of the two draws that exist.
 * ?hazedebug=shafts hides the steam and lights the beams six times over (a look aid).
 * window.__cut.lanes.haze is the probe's window: numbers and states only.
 * ==========================================================================*/

import { puffHomes, STEAM_CHOICES, STEAM_DEFAULT, CAP, FIELD } from './field.js';
import { createLightPlay, LIGHTS_CHOICES, LIGHTS_DEFAULT, PULSE } from './light.js';
import { createSteam, PARTS } from './steam.js';
import { createShafts } from './shafts.js';
import { hazeBus, heartPoint } from './bus.js';
import { motionK } from '../../core/motion.js';
import { fullPalette } from '../../air/tones.js';
import { toneRole } from '../sync/tone.js';
import { createCueBank, pinkIsWash, CUE } from './cue.js';   // round 9 (lane HOUSE)
import { roomRate, createLadder } from '../sync/room.js';   // pass 20 (lane ROOM)
/** Pass 20 (lane ROOM): the steam's light at the multiplier's top step, as a share of a full haptic glow (a guess). */
export const STEAM_LIGHT = 0.45;

export async function mount({ THREE, field, cut, boot, shell, dome, params }) {
  const switches = boot && boot.switches;
  const opt = (name, choices, def, label) => (switches ? switches.option(name, choices, def, { label }) : def);
  let steamChoice = opt('steam', STEAM_CHOICES, STEAM_DEFAULT, 'Steam');
  let lightsChoice = opt('lights', LIGHTS_CHOICES, LIGHTS_DEFAULT, 'Lights');
  const tone = shell && shell.tone;
  // the heat's two ends from the preset's palette (soft: a break's cool, hot: a drop's), kept on the preset
  const colors = { cool: new THREE.Color(), hot: new THREE.Color() };
  const paint = (p) => {
    const pal = fullPalette(p && p.palette, (p && p.id) || undefined);
    colors.cool.set(pal.soft); colors.hot.set(pal.hot);
  };
  paint(dome && dome.preset);
  // round 6 (lane TONE): while a section's tone is in force the heat's two ends are the tone's (sync/tone.js toneRole,
  // the soft and hot roles of cut.tone as it stands this frame, the crossing included); the steam's body and pale
  // cores and the shafts follow the shell's theme, which the sync lane paints with the same tone
  let toneHeld = false;
  function followTone() {
    if (cut.tone && cut.tone.index >= 0) { toneRole('soft', cut.tone, colors.cool); toneRole('hot', cut.tone, colors.hot); toneHeld = true; }
    else if (toneHeld) { toneHeld = false; paint(dome && dome.preset); }
  }

  const homes = puffHomes();
  const steam = createSteam({ THREE, parent: field, homes, tone, colors });
  steam.setAmount(steamChoice);
  const shafts = createShafts({ THREE, parent: field, tone });
  const play = createLightPlay();
  const offs = [];
  const st = { kicks: 0, snares: 0, hats: 0, drops: 0, beatsUsed: 0, section: null };
  let lastOnsetKick = -9, clock = 0;
  const parts = new Float32Array(PARTS * 4);
  const heartP = { x: 0, y: 0, z: 0 };
  const frameIn = { time: 0, motion: 1, light: play.L, heart: hazeBus.heart, heartP, video: hazeBus.video, parts, on: 1 };
  // ?hazedebug=shafts (a look aid for the lane, never a player's): the steam hidden and the beams six times as bright
  const debug = params && params.get ? params.get('hazedebug') : null;
  if (debug === 'shafts') frameIn.on = 6;

  if (switches) {
    offs.push(switches.onOption('steam', (v) => { steamChoice = STEAM_CHOICES.includes(v) ? v : STEAM_DEFAULT; steam.setAmount(steamChoice); }));
    offs.push(switches.onOption('lights', (v) => { lightsChoice = LIGHTS_CHOICES.includes(v) ? v : LIGHTS_DEFAULT; }));
  }
  offs.push(cut.on('onset', (e) => {
    if (!e || cut.phase !== 'play') return;
    const s = Number.isFinite(e.strength) ? e.strength : 0.8;
    if (e.band === 'kick') { play.kick(0.45 + 0.55 * s); lastOnsetKick = clock; st.kicks++; }
    else if (e.band === 'snare') { play.snare(0.5 + 0.5 * s); st.snares++; }
    else if (e.band === 'hat') { play.hat(0.4 + 0.6 * s); st.hats++; }
  }));
  // no music lane telling kicks: the grid's beats send the pulse (softer, the one a little taller)
  offs.push(cut.on('beat', (b) => {
    if (cut.phase !== 'play' || clock - lastOnsetKick < 2.5) return;
    play.kick(b && b.downbeat ? 0.6 : 0.4); st.beatsUsed++;
  }));
  offs.push(cut.on('drop', (d) => { if (cut.phase === 'play') { play.drop(d && Number.isFinite(d.strength) ? d.strength : 1); st.drops++; } }));
  offs.push(cut.on('section', (s) => { st.section = s && s.kind ? String(s.kind) : null; }));
  offs.push(cut.on('track', () => { st.section = null; }));
  // round 9 (lane HOUSE): the performance's pink bands and haptic moments
  const cues = createCueBank({ take: (e) => (e.cue === 'haptic' ? 'haptic' : e.cue === 'pink' ? (pinkIsWash(e) ? 'pinkWash' : 'pinkPulse') : null) });
  st.cues = { pinkWash: 0, pinkPulse: 0, haptic: 0 };
  offs.push(cut.on('cue', (e) => { if (e && cut.phase === 'play') { const x = cues.cue(e); if (x) st.cues[x.name]++; } }));
  offs.push(cut.on('cueend', (e) => cues.end(e)));
  offs.push(cut.on('show', () => cues.endAll()));
  offs.push(cut.on('phase', (p) => { if (p !== 'play') cues.endAll(); }));
  const room = { pink: 0, swell: 0, glow: 0 };
  const ladder = createLadder();   // pass 20 (lane ROOM)
  if (dome && dome.on) offs.push(dome.on('preset', (p) => { if (!toneHeld) paint(p || dome.preset); }));

  // pass 31 (lane PERF): the writer and the light's options made once, not a closure and an object every frame
  let k = 0;
  const put = (x, y, z, r) => { parts[k * 4] = x; parts[k * 4 + 1] = y; parts[k * 4 + 2] = z; parts[k * 4 + 3] = r; k++; };
  const lightIn = { motion: 1, choice: lightsChoice, playing: false, sectionKind: null };
  function fillParts() {
    k = 0;
    const live = cut.live;
    if (live && live.blades) {
      for (let i = 0; i < live.blades.length && k < 3; i++) {
        const b = live.blades[i];
        if (b && b.on) put((b.tip.x + b.base.x) * 0.5, (b.tip.y + b.base.y) * 0.5, (b.tip.z + b.base.z) * 0.5, 0.24);
      }
    }
    if (live && live.cards) {
      const L = live.cards;
      for (let i = 0; i < L.n && k < PARTS; i++) {
        const c = L.list[i];
        if (c && c.pos) put(c.pos.x, c.pos.y, c.pos.z, Math.max(0.12, Math.max(c.hw || 0, c.hh || 0) * 1.5 + 0.08));
      }
    }
    for (; k < PARTS; k++) parts[k * 4 + 3] = 0;
  }

  function frame(dt) {
    // pass 20 (lane ROOM): the steam, its light and the shafts slow with the field in a Stillness
    const real = Math.max(0, Math.min(0.1, dt || 0));
    const step = real * roomRate(cut);
    clock += step;
    const motion = motionK();
    cues.step(step);
    const wash = cues.level('pinkWash'), pulse = cues.level('pinkPulse');
    room.pink = Math.max(CUE.pink.tintLong * wash, CUE.pink.tintPulse * pulse);
    room.swell = CUE.pink.swell * Math.max(wash, 0.4 * pulse);
    // pass 20 (lane ROOM): the multiplier's top step makes the steam catch light (the haptic glow's own path)
    ladder.step(real, cut.mult ? cut.mult.x : 1);
    room.glow = Math.max(cues.level('haptic'), STEAM_LIGHT * ladder.steam);
    play.room(room);
    lightIn.motion = motion; lightIn.choice = lightsChoice; lightIn.playing = cut.phase === 'play'; lightIn.sectionKind = st.section;
    const L = play.step(step, cut.energy, lightIn);
    heartPoint(hazeBus.heart, heartP);
    followTone();
    fillParts();
    frameIn.time = clock; frameIn.motion = motion; frameIn.heart = hazeBus.heart; frameIn.video = hazeBus.video;
    steam.frame(step, frameIn);
    if (debug === 'shafts') steam.mesh.visible = false;
    shafts.frame(step, frameIn);
    hazeBus.light = L;
    hazeBus.tick++;
  }

  const api = {
    /** Numbers and states for the probe. */
    stats() {
      const L = play.L, r = (v) => Math.round(v * 1000) / 1000;
      const sc = steam.counts(), sh = shafts.counts();
      return {
        steam: steamChoice, lights: lightsChoice, ...st,
        puffs: sc, shafts: sh, calls: sc.calls + sh.calls, triangles: sc.triangles + sh.triangles,
        cap: { ...CAP }, homes: homes.length, max: FIELD.n, heartSet: !!hazeBus.heart.set, video: !!hazeBus.video.has,
        light: { pulses: L.pulseAge.filter((a, i) => a < PULSE.life && L.pulseAmp[i] > 0).length, bright: r(L.bright), dark: r(L.dark),
          warm: r(L.warm), glint: r(L.glint), sector: r(L.sector), gather: r(L.gather), bloom: r(L.bloom), heat: r(L.heat),
          breath: r(L.breath), k: r(L.k), pink: r(L.pink), swell: r(L.swell), glow: r(L.glow) },
        cues: { ...st.cues, live: cues.count }, steamLight: r(ladder.steam),
      };
    },
    get light() { return play.L; },
  };

  return {
    api, frame,
    dispose() {
      for (const off of offs) { try { off(); } catch (e) { /* ignore */ } }
      hazeBus.light = null;
      steam.dispose(); shafts.dispose();
    },
  };
}
