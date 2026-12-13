/* ============================================================================
 * dome/cut/show/index.js - the picture dome alive (lane COLLAGE, round 2 wave 2).
 *
 *   mount({ THREE, renderer, scene, world, field, xr, dome, media, cut, boot, shell, params })
 *     -> { api, frame(dt), dispose() }
 *
 * The owner: "ken burns with particles running through the seams of the image
 * collage on the dome, actual screenshake (subtle, on the beat) the spiral on
 * the floor morphing and changing with the music". Four effects, each with ONE
 * voice of the song (BRIEF-3, "The music"), all read from the sync lane's one
 * reading (cut.energy, the 'onset' events, cut.level), never from an analyser
 * of our own, so they inherit its lag shift:
 *
 *   Ken Burns   (show/kenburns.js) every tile of the wall pans and zooms in its
 *               frame on its own slow path. Voice: the bar (a gentle push of
 *               pace after each bar line), its travel following the section.
 *               Composed onto each tile's cover fit AFTER the shell has stepped
 *               (a frame hook that runs after main.js's own), so the dome's
 *               files are untouched and its drift, crops and flipbooks stay.
 *   the seams   (show/seams.js, show/bolt*.js) light running through the gaps of
 *               the collage like current: the hats feed a trickle, a snare sends
 *               a pulse down a seam, the drop floods every seam and drains over
 *               a few bars. One instanced draw.
 *   the floor   (show/spiral.js, driven through sync/react.js and sync/air.js,
 *               the dome's own floor with its morph seam) the spiral changes
 *               its arms, twist and thickness with the section, turns with the
 *               bar, swells on the kick and blooms on a drop.
 *   the nudge   (show/nudge.js) on each kick the ROOM (the dome's world group:
 *               shell, tiles, floor, air) gives one small soft push and settles
 *               before the next beat; the play field, the cards, the blades and
 *               the video's picture hang in the rig and never move with it. On
 *               the flat page the same push turns the camera a few pixels. The
 *               camera and the rig are never moved in the headset.
 *
 * The world group's place belongs to the dome (boot sets it on a turn or a
 * tilt) and the play lane's hit shake moves it too, after this lane: so the
 * nudge takes its last push back out at the start of its frame (only if
 * nobody moved the group since) and puts this frame's push on in the late
 * hook, after every lane and the shell have run. Neither ever sees the other's
 * offset as the room's own place.
 *
 * Round 9 (lane HOUSE): the Deeper performance's shake (show/shake.js). On a
 * 'cue' of kind shake the ROOM is pushed once, sized by its strength, and one
 * large seam strike fires (bolt.js strike); a run of shakes inside two beats is
 * one push. The push is added to the world group in the same late hook as the
 * nudge, on the flat page as well (the room moves there too; the camera never
 * does for a shake). The view never moves.
 *
 * Options (the headset's picker, or ?opt=name:choice): `collage` calm | alive
 * (default) | wild scales the first three; `nudge` off | soft (default) |
 * strong. The dome's low motion halves everything ambient and stops the nudge.
 * Families (?off=): `kenburns`, `seams`. window.__cut.lanes.show: numbers and
 * states only.
 * ==========================================================================*/

import { bandsOf, anglesOf } from '../../shell/layout.js';
import { ROOM } from '../../core/state.js';
import { motionK, lowShare } from '../../core/motion.js';
import { beatAt } from '../core/contract.js';
import { COLLAGE_CHOICES, COLLAGE_DEFAULT, COLLAGE_LABEL, collageOf } from './collage.js';
import { createKenBurns, kbSeed, kbWindow, composeFit } from './kenburns.js';
import { seamGraph, createSeamFlow, SEAMS } from './seams.js';
import { createSeamDraw } from './boltDraw.js';   // BOLT: the lightning's one draw (draw.js drew the old motes)
import { createNudge, NUDGE_CHOICES, NUDGE_DEFAULT, NUDGE } from './nudge.js';
import { createQuietChoice, quietNudge, QUIET } from '../hud/quiet.js';
import { roomRate, createLadder } from '../sync/room.js';   // pass 20 (lane ROOM)
import { READY_SEAM, readySeamAz } from '../play/readyAim.js';   // pass 23 (lane HUD): the ready moment's seam fork
import { createShake } from './shake.js';   // round 9 (lane HOUSE): the performance's shake, a push of the room   // round 9 (lane HOUSE): no beat nudge in watch and deeper

/** Snares and hats with no level file: an energy crossing this upward counts as a hit; hats feed at this rate. */
const LIVE_HIT = Object.freeze({ snare: 0.55, hatRate: 4 });
/** cut.energy.drop crossing this upward is a drop (it starts at the drop's strength, not at 1). */
const DROP_EDGE = 0.3;
/** Pass 20 (lane ROOM): the seams at the ladder's steps 4 and 5, at full: embers this much brighter, crackles a second. */
const SEAM_GLOW = Object.freeze({ ember: 2.5, crackles: 1.5 });

export async function mount({ THREE, world, cut, boot, shell }) {
  const switches = boot.switches;
  let collage = switches.option('collage', COLLAGE_CHOICES, COLLAGE_DEFAULT, { label: COLLAGE_LABEL });
  let nudgeChoice = switches.option('nudge', NUDGE_CHOICES, NUDGE_DEFAULT, { label: 'beat nudge' });
  const offs = [];
  offs.push(switches.onOption('collage', (v) => { collage = COLLAGE_CHOICES.includes(v) ? v : COLLAGE_DEFAULT; }));
  offs.push(switches.onOption('nudge', (v) => { nudgeChoice = NUDGE_CHOICES.includes(v) ? v : NUDGE_DEFAULT; nudgeQuiet.flipped(cut.mode); }));
  // round 9 (lane HOUSE): in watch and deeper the beat nudge starts off, one flip of the option away (hud/quiet.js)
  const nudgeQuiet = createQuietChoice({ quiet: QUIET.nudge, when: quietNudge });
  const nudgeNow = () => nudgeQuiet.value(cut.mode, nudgeChoice);
  const kbOff = !!(switches.familyOff && switches.familyOff('kenburns'));
  const seamsOff = !!(switches.familyOff && switches.familyOff('seams'));

  const kb = createKenBurns();
  const flow = createSeamFlow({ max: SEAMS.max, cut, centreY: ROOM.centreY });   // BOLT: lightning in the seams, coloured by cut.tone
  const draw = seamsOff ? null : createSeamDraw({ THREE, parent: world, centreY: ROOM.centreY, tone: shell && shell.tone, max: SEAMS.max });
  const nudge = createNudge();
  const shake = createShake();
  const st = { kicks: 0, snares: 0, hats: 0, drops: 0, pushes: 0, kbTiles: 0, maxPushMm: 0, flatPx: 0, shakes: 0, shakePushes: 0, shakeStrikes: 0, maxShakeMm: 0 };

  // ---- the tiles and the seam graph, made again when the shell rebuilds its tiles (a density pick) ----
  let tileSet = null, seeds = [];
  function bind() {
    const set = shell && shell.tiles;
    if (set === tileSet) return set;
    tileSet = set;
    seeds = set ? set.tiles.map((t) => kbSeed(t.index)) : [];
    flow.setGraph(set ? seamGraph(set.layout, bandsOf(shell.density)) : null);
    return set;
  }
  bind();
  const bandOff = (b) => (tileSet && tileSet.drift ? tileSet.drift.bandOff(b) : 0);

  // ---- where the player looks, in the world group's angles (trickles and pulses start in front of him) ----
  const _v = new THREE.Vector3(), _m = new THREE.Matrix4(), _ang = { az: 0, el: 0 };
  function frontAz() {
    const cam = boot.activeCamera ? boot.activeCamera() : null;
    if (!cam || !cam.matrixWorld) return 0;
    _v.set(0, 0, -1).transformDirection(cam.matrixWorld);
    _m.copy(world.matrixWorld).invert();
    _v.transformDirection(_m);
    return anglesOf(_v.x, _v.y, _v.z, _ang).az;
  }

  // ---- the music: one voice each ----
  const beatS = () => { const b = beatAt(cut.grid, cut.time()); return b.prev != null && b.next != null ? b.next - b.prev : 60 / (cut.grid.bpm || 100); };
  const hasOnsets = () => !!(cut.level && cut.level.onsets);
  const hasDrops = () => !!(cut.level && Array.isArray(cut.level.drops));
  const amount = () => collageOf(collage);
  function kick(strength) {
    st.kicks++;
    // pass 20 (lane ROOM): no push of the room while the field stands still
    if (!(cut.still && cut.still.on) && nudge.kick(strength, beatS(), nudgeNow(), lowShare(), cut.energy.drop || 0)) st.pushes++;
    flow.kick(strength, frontAz(), amount().motes, cut.time());   // BOLT: a big branching strike on the kick
  }
  function snare(strength) { st.snares++; flow.pulse(strength, frontAz(), amount().motes, cut.time()); }
  function hat(strength) { st.hats++; flow.trickle(strength, frontAz(), amount().motes); }
  function flood(strength) { st.drops++; flow.flood(strength, amount().motes); }
  offs.push(cut.on('drop', (e) => {
    if (cut.phase !== 'play') return;
    flood(Number.isFinite(Number(e && e.strength)) ? Number(e.strength) : 1);
  }));
  offs.push(cut.on('onset', (e) => {
    if (!e || cut.phase !== 'play') return;
    const s = Number.isFinite(Number(e.strength)) ? Number(e.strength) : 0.6;
    if (e.band === 'kick') kick(s);
    else if (e.band === 'snare') snare(s);
    else if (e.band === 'hat') hat(s);
  }));
  // round 9 (lane HOUSE): the performance's shake: the room pushed once, one large strike; a run inside two beats is one
  offs.push(cut.on('cue', (e) => {
    if (!e || e.cue !== 'shake' || cut.phase !== 'play') return;
    st.shakes++;
    const r = shake.cue(e.k, Number.isFinite(e.t) ? e.t : cut.time(), beatS(), lowShare());
    if (r === 'merged') return;
    if (r === 'push') st.shakePushes++;
    if (flow.strike(0.6 + 0.4 * (Number.isFinite(Number(e.k)) ? Number(e.k) : 1), frontAz(), Math.max(1, amount().motes), cut.time())) st.shakeStrikes++;
  }));
  offs.push(cut.on('show', () => shake.clear()));
  // pass 20 (lane ROOM): ONE seam strike on the last pop of a Stillness's release, and one small fork for a phrase
  st.room = { releaseStrikes: 0, phraseForks: 0 };
  offs.push(cut.on('markpop', (e) => {
    if (!e || !e.last || cut.phase !== 'play') return;
    if (flow.strike(1, frontAz(), Math.max(1, amount().motes), cut.time())) st.room.releaseStrikes++;
  }));
  offs.push(cut.on('phrase', () => {
    if (cut.phase !== 'play' || cut.theater) return;
    if (flow.fork(0.7, frontAz(), amount().motes)) st.room.phraseForks++;
  }));
  // pass 23 (lane HUD): the moment a power-up is ready, one soft fork of the seams on its side (play/readyAim.js)
  st.room.readyForks = 0;
  for (const [ev, hand] of [['charge', 'left'], ['lasercharge', 'right']]) offs.push(cut.on(ev, (e) => {
    if (!e || !e.ready || cut.phase !== 'play' || cut.theater) return;
    if (flow.fork(READY_SEAM.strength, readySeamAz(frontAz(), hand), amount().motes)) st.room.readyForks++;
  }));
  const ladder = createLadder();
  let glowAcc = 0;
  // no level file: the grid's beats are the kicks (the live energies stand in for the snare and the hats, in frame)
  offs.push(cut.on('beat', (e) => {
    if (cut.phase !== 'play' || hasOnsets()) return;
    kick(e && e.downbeat ? 0.9 : Math.max(0.4, cut.energy.kick || 0.6));
  }));

  let snareWas = 0, hatAcc = 0, dropWas = false, idleAcc = 0;
  let hooked = null, worldMine = null;
  const pushed = new THREE.Vector3();
  const win = { z: 1, s: 1, ox: 0, oy: 0 };

  /** The late hook: after every lane and the shell have stepped this frame, before the render. */
  function late(dt, presenting) {
    // Ken Burns onto each tile's fresh cover fit (tiles.js sets uFitA and uFitB anew every frame)
    if (!kbOff && tileSet) {
      let n = 0;
      for (const t of tileSet.tiles) {
        const seed = seeds[t.index];
        if (!seed) continue;
        kbWindow(seed, kb.tau, kb.travel, win);
        composeFit(t.u.uFitA.value, win, t.hold);
        composeFit(t.u.uFitB.value, win, t.hold);
        n++;
      }
      st.kbTiles = n;
    }
    // the nudge, and round 9's shake (the room itself on the flat page too)
    const o = nudge.offset, so = shake.offset;
    const px = (presenting ? o.x : 0) + so.x, py = (presenting ? o.y : 0) + so.y, pz = (presenting ? o.z : 0) + so.z;
    if (px || py || pz) {
      pushed.set(px, py, pz);
      world.position.add(pushed);
      world.updateMatrixWorld(true);
      if (!worldMine) worldMine = new THREE.Vector3();
      worldMine.copy(world.position);
    }
    if (!presenting && o.y) {
      // the flat page: the camera dips a few pixels with the push; play (or main.js) sets it afresh every frame
      const cam = boot.camera;
      const turn = o.y * NUDGE.flatRadPerM;
      if (cam) { cam.rotation.x += turn; cam.updateMatrixWorld(true); }
      const fov = (((cam && cam.fov) || 75) * Math.PI) / 180;
      const px = (Math.abs(turn) / fov) * (typeof window !== 'undefined' ? window.innerHeight || 720 : 720);
      if (px > st.flatPx) st.flatPx = Math.round(px * 10) / 10;
    }
    const mm = nudge.metres() * 1000;
    if (mm > st.maxPushMm) st.maxPushMm = Math.round(mm * 10) / 10;
    const smm = shake.metres() * 1000;
    if (smm > st.maxShakeMm) st.maxShakeMm = Math.round(smm * 10) / 10;
  }

  function frame(dt) {
    if (!hooked && boot.onFrame) hooked = boot.onFrame(late);   // added while the frame runs: it runs after main.js's own
    // take last frame's push back out, if nobody moved the room since (a turn or a tilt sets its place afresh)
    if (worldMine && world.position.distanceToSquared(worldMine) < 1e-12) { world.position.sub(pushed); world.updateMatrixWorld(true); }
    worldMine = null;
    pushed.set(0, 0, 0);

    bind();
    const d = Math.max(0, Math.min(0.1, Number(dt) || 0));
    const E = cut.energy;
    const playing = cut.phase === 'play';
    const A = amount();
    const mk = motionK();
    // pass 20 (lane ROOM): the room's own clocks slow with the field in a Stillness (the Ken Burns, the seams)
    const rate = roomRate(cut), rd = d * rate;
    kb.step(rd, { amount: A.kb, pace: A.pace, sectionE: E.section, barPhase: E.barPhase, playing, motion: mk });

    // with no level the drop the live follower notices floods the seams (cut.energy.drop rises to the drop's
    // strength, about 0.8 to 0.9 on the test level, then falls); with a level the 'drop' event does it
    const dropNow = (E.drop || 0) > DROP_EDGE;
    if (playing && dropNow && !dropWas && !hasDrops()) flood(E.drop);
    dropWas = dropNow;
    if (playing && !hasOnsets()) {
      if ((E.snare || 0) > LIVE_HIT.snare && snareWas <= LIVE_HIT.snare) snare(E.snare);
      snareWas = E.snare || 0;
      hatAcc += d * LIVE_HIT.hatRate * (E.hat || 0);
      while (hatAcc >= 1) { hatAcc -= 1; hat(0.6); }
    }
    // before the song plays the seams are not dead: a slow trickle
    if (!playing) { idleAcc += d * 0.7 * A.motes; while (idleAcc >= 1) { idleAcc -= 1; flow.trickle(0.5, frontAz(), 1); } }

    // pass 20 (lane ROOM): the multiplier's steps 4 and 5 make the collage seams glow: their embers last brighter and
    // small crackles run in them now and then (the strikes' own draw, the same pool)
    ladder.step(d, cut.mult ? cut.mult.x : 1);
    if (playing && ladder.seams > 0.01) { glowAcc += rd * SEAM_GLOW.crackles * ladder.seams; while (glowAcc >= 1) { glowAcc -= 1; flow.trickle(0.6, frontAz(), 1); } }
    flow.step(rd, { bandOff, amount: A.motes, motion: mk, beatS: beatS() });
    if (draw) { draw.uniforms.uEmber.value = 1 + SEAM_GLOW.ember * ladder.seams; draw.write(flow); }
    nudge.step(d);
    shake.step(d);
  }

  const api = {
    state() {
      const r = (v, k = 1000) => Math.round(v * k) / k;
      return {
        collage, nudge: nudgeChoice, nudgeNow: nudgeNow(), kb: { tau: r(kb.tau, 100), travel: r(kb.travel), rate: r(kb.rate), off: kbOff },
        seams: { ...flow.stats(), graph: flow.graph ? { vertical: flow.graph.vertical, rings: flow.graph.ringCount } : null, draw: draw ? draw.stats() : 'off' },
        push: { mm: r(nudge.metres() * 1000, 10), ...st }, hooked: !!hooked, seamGlow: r(ladder.seams),
      };
    },
    /** For a probe that wants a still of one effect: 'flood', 'pulse', 'hat' or 'kick'. */
    poke(kind = 'flood', strength = 1) {
      if (kind === 'flood') flood(strength); else if (kind === 'pulse') snare(strength); else if (kind === 'hat') hat(strength); else if (kind === 'kick') kick(strength);
      else if (kind === 'shake') { const r = shake.cue(strength, cut.time(), beatS(), lowShare()); if (r !== 'merged') flow.strike(0.6 + 0.4 * strength, frontAz(), 1, cut.time()); }
      return api.state();
    },
  };

  return {
    api,
    frame,
    dispose() {
      for (const off of offs) { try { off(); } catch (e) { /* ignore */ } }
      if (typeof hooked === 'function') hooked();
      if (worldMine && world.position.distanceToSquared(worldMine) < 1e-12) world.position.sub(pushed);
      if (draw) draw.dispose();
    },
  };
}
