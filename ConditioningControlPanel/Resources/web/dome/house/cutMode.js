/* ============================================================================
 * dome/house/cutMode.js - a Session and Play as a mode of the house (lane
 * HOUSE): the cut game's lanes mounted into the house's room.
 *
 * The body of dome/cut/main.js after the room is up (the room, the play field
 * and the cut game's sound bus are the house's and stay): one cut contract
 * (dome/cut/core/contract.js createCut) on the house's one sound bus, then the
 * lanes stream, sync, show, haze, play, words and hud by dynamic import, each
 * in its own try/catch, then the 'preset' the cut page's start sends (its haze
 * paints on it). The take lane is not mounted: recording stays at /rec, the
 * owner's tool. dome/cut/main.js and the owner's Wi-Fi page are not changed.
 *
 * The stream lane gets the house's picker knob (house/flow.js pickerKnob, one
 * object the house refills for each door): the picker shows the show row
 * (plain / deeper) for a session or the difficulty row for Play, never the mode
 * row or record. The mode the cut game runs in follows the picker (plain is
 * today's 'watch', deeper 'deeper', Play 'play').
 *
 * Mounted ONCE per page, then put to sleep and woken (the director's note):
 * asleep, the stream lane's run is torn down (its video lets its decoder go),
 * the lanes' frames, session events, ray targets and dome buttons stop
 * (scope.js), every object they put in the room is hidden (keeper.js), the
 * controllers' own pointer lines come back (the shooter sets them aside while a
 * level plays) and the sound bus is suspended; awake, the picker of the door in
 * force. While the house is paused the cut clock does not tick, no lane's frame
 * runs, the video is held by the house's hush and the bus is suspended.
 *
 * Lane SMOOTH: with the house's pause clock (still, house/still.js) the cut
 * clock and the lanes' frames get dt x the room's speed, so the run slows to a
 * stop with the room (the video itself is slowed by the house's hush and its
 * picture holds still at half speed; the track clock follows the video).
 *
 * mountCutMode({ THREE, renderer, scene, world, field, xr, dome, media, boot, shell, audio, house, knob, moments, keeper, swallowed, still })
 *   -> { cut, api, frame(dt), sleep(), wake(), asleep, stats(), dispose() }
 * ==========================================================================*/

import { createCut } from '../cut/core/contract.js';
import { createScope } from './scope.js';
import { cutModeFor } from './flow.js';
import { device } from './help/device.js';

export const CUT_LANES = Object.freeze(['stream', 'sync', 'show', 'haze', 'play', 'words', 'hud']);
const OWNER = 'cut';

/** The controllers' own pointer lines (three's renderer.xr controllers): shown again, for the panels. */
export function showPointerLines(renderer) {
  const xrm = renderer && renderer.xr;
  if (!xrm || typeof xrm.getController !== 'function') return 0;
  let n = 0;
  for (const i of [0, 1]) {
    let c = null;
    try { c = xrm.getController(i); } catch (e) { c = null; }
    for (const ch of (c && c.children) || []) if (ch && ch.isLine && !ch.visible) { ch.visible = true; n++; }
  }
  return n;
}

export async function mountCutMode({ THREE, renderer, scene, world, field, xr, dome, media, boot, shell, audio, house, knob, moments = null,
  keeper = null, swallowed = () => false, still = null, lanes = CUT_LANES, importLane = (a) => import(`../cut/${a}/index.js`), search = '' } = {}) {
  const on0 = dome.on;
  const speed = () => (still ? still.rate() : (house.paused ? 0 : 1));
  const scope = createScope({ xr, domeOn0: (n, f) => on0.call(dome, n, f), frozen: () => !!house.paused, swallowed, rate: still ? () => still.rate() : null });
  const sx = scope.xr;
  const cut = createCut();
  cut.audio = audio;
  cut.setRecording(false);
  cut.setOverdub(false);
  cut.setMode(knob.kind === 'play' ? 'play' : cutModeFor('session', knob.session));
  cut.setDifficulty(knob.difficulty);
  // pass 20 (director): the multiplier, the Stillness and the Rush buff run in the house as on the cut page. The
  // page's own knobs: flow=off leaves the game as it was before them, buff= pins the Rush's buff, and
  // flowdev=charge,step5,chain holds any of them for stills and probes (dome/cut/main.js reads the same three).
  {
    const q = new URLSearchParams(search || (typeof location !== 'undefined' && location ? location.search : '') || '');
    cut.setFlow(q.get('flow') !== 'off');
    cut.pinBuff(q.get('buff'));
    const fd = (q.get('flowdev') || '').split(',').map((s) => s.trim()).filter(Boolean);
    const stepKnob = fd.find((s) => s.startsWith('step'));
    if (fd.length) cut.flowDev({ charge: fd.includes('charge'), step: stepKnob ? Number(stepKnob.slice(4)) : 0, buff: fd.find((s) => s === 'chain' || s === 'pierce' || s === 'stream') || null, laser: fd.includes('laser'), laseron: fd.includes('laseron') });   // round 13: laser, laseron
  }
  // the page's shared knobs for this mount: the stream lane sets level / hand on them per card, the sync lane reads them
  const params = new URLSearchParams(search || '');
  for (const k of ['v', 'len', 'mode', 'diff', 'record', 'over', 'level', 'hand', 'lanes']) params.delete(k);

  const dbg = { lanes: {} };
  const handles = [];
  const apis = {};
  const offs = [];
  let disposed = false;
  let asleep = false;

  // pass 31 (lane HOUSE): the context's state changes only when its promise settles, so a resume asked for just before
  // a suspend (the Y menu's "back to the doors": the menu's close resumes, the sleep suspends in the same press) read
  // 'suspended' and skipped the suspend, leaving the bus running while the mode slept. Each call now asks for what it
  // wants unless the state already is that and nothing else was asked meanwhile (the context runs the asks in order).
  let busWant = null;
  const bus = (on) => {
    try {
      const c = audio && audio.ctx; if (!c || c.state === 'closed') return;
      const want = on ? 'running' : 'suspended';
      if (c.state === want && (busWant === null || busWant === want)) { busWant = want; return; }
      busWant = want;
      const p = on ? c.resume() : c.suspend();
      if (p && typeof p.catch === 'function') p.catch(() => {});
    } catch (e) { /* ignore */ }
  };
  // the moments: the first show cue of a deeper run, the first targets of a Play run
  if (moments) {
    offs.push(cut.on('cue', () => { if (cut.phase === 'play') moments.cue(cut.mode); }));
    offs.push(cut.on('spawn', () => { if (cut.phase === 'play' && cut.mode === 'play') moments.spawn(); }));
    offs.push(cut.on('track', (t) => { if (t) moments.newRun(); }));
  }
  // the sound bus: still while the house is paused
  offs.push(house.addPausable({ pause: () => bus(false), resume: () => { if (!asleep) bus(true); } }));
  // pass 22 (lane CARDS): what the power-up moments read each frame of a level (moments.power), and which power-up
  // cards the player has seen (cut.setTaught: the play lane's prompts at the hand step back once a card taught the
  // rule). The Laser is lane BLADE's (cut.laser), read only behind a guard until it is merged.
  const pv = { allowed: false, grip: true, ready: false, on: false, catching: false, rush: false, rushAge: 0, barS: 0, laserReady: false, laserOn: false };
  const taught = { still: false, rush: false, laser: false };
  function powerFrame() {
    taught.still = house.seen('c5'); taught.rush = house.seen('c6'); taught.laser = house.seen('c7');
    if (typeof cut.setTaught === 'function') cut.setTaught(taught);
    if (!moments || typeof moments.power !== 'function') return;
    const L = cut.laser, S = cut.still, B = cut.buff, g = cut.grid || {};
    const d = device();
    pv.allowed = !house.paused && house.where === 'play' && cut.mode === 'play' && cut.phase === 'play' && !!cut.flowOn && !cut.theater && !cut.recording;
    pv.grip = !!d && d.kind !== 'hands' && d.kind !== 'gaze';
    pv.ready = !!(S && S.ready); pv.on = !!(S && S.on); pv.catching = !!(S && S.catching);
    pv.rush = !!(B && B.on); pv.rushAge = pv.rush ? cut.time() - B.since : 0;
    pv.barS = (60 / (g.bpm || 100)) * (g.beatsPerBar || 4);
    pv.laserReady = !!(L && L.ready); pv.laserOn = !!(L && L.on);
    moments.power(pv);
  }

  dome.on = scope.domeOn;
  try {
    for (const area of lanes) {
      try {
        const m = await importLane(area);
        if (disposed) break;
        if (!m || typeof m.mount !== 'function') { dbg.lanes[area] = 'no mount'; continue; }
        const h = await m.mount({ THREE, renderer, scene, world, field, xr: sx, dome, media, cut, boot, shell, params, ...(area === 'stream' ? { house: knob } : {}) });
        handles.push(h);
        if (h && h.api) apis[area] = h.api;
        dbg.lanes[area] = 'mounted';
      } catch (e) {
        dbg.lanes[area] = 'skipped';
        dbg['error_' + area] = String(e && e.message || e).slice(0, 160);
        try { console.error('[house] cut lane ' + area + ' failed to mount', e); } catch (err) { /* ignore */ }
      }
    }
  } finally {
    if (dome.on === scope.domeOn) dome.on = on0;
  }
  // nobody owns the flow (no stream lane): free play on the pulse grid, as the cut page does
  if (!disposed && !cut.flowClaimed) cut.setPhase('play');
  // the cut page's start: one 'preset', so the lanes that paint on it (the haze) take the niche's colours
  if (!disposed) { try { dome.emit('preset', dome.preset, { first: true, pick: false, by: 'house' }); } catch (e) { /* ignore */ } }
  // each lane's frame, run inside the scope by frame() below with laneDt set first
  let laneDt = 0;
  function laneFrames() {
    for (let i = 0; i < handles.length; i++) {
      const h = handles[i];
      if (h && h.frame) { try { h.frame(laneDt); } catch (e) { if (!h._told) { h._told = true; try { console.error('[cut] a lane frame threw', e); } catch (err) { /* ignore */ } } } }
    }
  }

  return {
    cut,
    api: apis,
    params,
    get asleep() { return asleep; },
    frame(dt0) {
      // pass 22 (lane SCORE): the scoreboard steps aside for the house's pause pill, on real time (the lanes are held)
      if (!disposed && !asleep && apis.hud && typeof apis.hud.hush === 'function') { try { apis.hud.hush(dt0, !!house.paused); } catch (e) { /* ignore */ } }
      const r = speed();
      if (disposed || asleep || !(r > 0)) return;
      const dt = r === 1 ? dt0 : dt0 * r;
      cut.tick(dt);
      try { powerFrame(); } catch (e) { /* a card moment never breaks the level */ }
      laneDt = dt;
      scope.within(laneFrames);   // pass 31 (lane HOUSE): one function made at mount, no closure each frame
    },
    /** Asleep: the run torn down (its decoder let go), nothing drawn, nothing heard, no press taken. */
    sleep() {
      if (asleep || disposed) return;
      asleep = true;
      try { if (apis.stream && apis.stream.sleep) apis.stream.sleep(); } catch (e) { /* ignore */ }
      // pass 20 (director): a hold or a Rush never outlives its level. Leaving by "back to the doors" in the middle of
      // one cancels it here (the contract's own reset, reached through its flow switch), so the lanes hear 'still' and
      // 'buff' end and give back the room's colour, the muffle and the marks before the still frame below
      // pass 31 (lane HOUSE, RULES' R3): a laser that runs, its ring or a streak count too, so the laser ends ('laser'
      // off) and its ring and the streak go back to rest even when the multiplier is at 1 and the hold's charge is empty
      try {
        const L = cut.laser || {}, K = cut.streak || {};
        if (cut.flowOn && (cut.still.on || cut.still.catching || cut.buff.on || cut.mult.step > 1 || cut.still.charge > 0
          || L.on || L.ready || L.charge > 0 || K.n > 0)) { cut.setFlow(false); cut.setFlow(true); }
      } catch (e) { /* ignore */ }
      // one still frame after the teardown, so each lane settles out of the run as it does on the cut page between runs
      // (the shooter puts the world and the pointer lines back, the show takes its push back)
      for (const h of handles) { if (h && h.frame) { try { h.frame(0); } catch (e) { /* ignore */ } } }
      // what the sync lane's dispose gives back to the room: the shell's reactions, the dim and the niche's colours
      try { if (shell && shell.react) { shell.react.zoom = 0; shell.react.fog = 1; shell.react.puffs = 1; shell.react.sky = 0; } } catch (e) { /* ignore */ }
      try { dome.setDim(0); } catch (e) { /* ignore */ }
      try { if (shell && shell.theme) shell.theme.set(dome.preset || null); } catch (e) { /* ignore */ }
      scope.sleep();
      if (keeper) keeper.sleep(OWNER);
      showPointerLines(renderer);
      bus(false);
    },
    /** Awake on the picker of the door the knob names now. */
    wake() {
      if (!asleep || disposed) return;
      asleep = false;
      if (keeper) keeper.wake(OWNER);
      scope.wake();
      cut.setMode(knob.kind === 'play' ? 'play' : cutModeFor('session', knob.session));
      cut.setDifficulty(knob.difficulty);
      if (!house.paused) bus(true);
      try { if (apis.stream && apis.stream.wake) apis.stream.wake(); } catch (e) { /* ignore */ }
    },
    stats: () => ({ asleep, phase: cut.phase, mode: cut.mode, difficulty: cut.difficulty, time: +cut.time().toFixed(2), track: cut.track ? cut.track.id : null,
      lanes: { ...dbg.lanes }, errors: Object.fromEntries(Object.entries(dbg).filter(([k]) => k.startsWith('error_'))), scope: scope.stats(),
      objects: keeper ? keeper.count(OWNER) : null }),
    dispose() {
      if (disposed) return;
      disposed = true;
      for (const h of handles) { try { if (h && h.dispose) h.dispose(); } catch (e) { /* ignore */ } }
      for (const off of offs) { try { off(); } catch (e) { /* ignore */ } }
      scope.dispose();
    },
  };
}
