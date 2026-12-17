/* ============================================================================
 * dome/cut/main.js - the cut game's page (working title Deep Cut), a second
 * headset page beside the Hypnodrome's own (dome/main.js, which this never
 * changes). The director's file: lanes do not edit it, they ask in their log.
 *
 * It boots the same renderer, world and DtRH session as the dome
 * (dome/core/boot.js), resolves the niche preset (no card: ?preset=, the
 * stored pick, else trance), loads the Scrolller media and deals the dome's
 * tile shell as the room. There is no watched tile, no menu and none of the
 * dome's sound: the game owns the hands and the video is the music.
 *
 * Then the game's lanes are mounted by dynamic import, each inside its own
 * try/catch, so a lane that is missing or throws is skipped and the page
 * still runs:
 *   ./stream/index.js, ./sync/index.js, ./play/index.js
 * each called as
 *   mount({ THREE, renderer, scene, world, field, xr, dome, media, cut, boot, shell, params })
 * and returning { api?, frame?(dt), dispose?() }.
 *   world   the dome's room group (tilts and turns; the shell hangs here)
 *   field   the play field: a group in the session's rig, origin at the seated
 *           eye, -Z straight ahead, +Y up, metres. Every point the contract
 *           carries is in it. On the flat page the flat camera sits at its origin.
 *   cut     core/contract.js createCut(), with cut.audio = core/audio.js
 *
 * The gaze turn is off on this page (the play window stays in front of the
 * body); the left stick still turns the room.
 *
 * URL knobs: lanes=play,sync (mount only these), plus the dome's own (off=,
 * opt=, preset=, motion=). window.__cut is the probe's window: numbers and
 * states only, never an address.
 * ==========================================================================*/

import { boot } from '../core/boot.js';
import { createMedia } from '../feed/media.js';
import { createDomeFeed } from '../feed/domeFeed.js';
import { createDealer } from '../feed/dealer.js';
import { mountShell, depthNorm } from '../shell/index.js';
import { installPresets } from '../presets/index.js';
import { ROOM } from '../core/state.js';
import { createCut, STILL } from './core/contract.js';
import { createAudio } from './core/audio.js';

const LANES = ['stream', 'sync', 'show', 'haze', 'play', 'words', 'hud', 'take'];

async function main() {
  const canvas = document.getElementById('dome');
  const b = await boot({ canvas });
  const { THREE, renderer, scene, world, xr, dome, switches, params } = b;
  const dbg = { lanes: {}, error: null };

  // the play window stays in front of the body: index.html adds opt=turn:off to the address before this module
  // loads, which the kit's switches read for this page only (an address choice is never saved, so the
  // Hypnodrome keeps the player's own turn setting)

  let presets = null;
  try { presets = await installPresets({ dome, switches }); } catch (e) { dbg.error = 'presets: ' + (e && e.message); }

  const media = createMedia({ THREE, renderer, dome });
  if (dome.preset && typeof media.setNiches === 'function') media.setNiches(dome.preset.niches);
  try { dbg.mediaCounts = await media.load(); } catch (e) { dbg.error = 'manifest: ' + (e && e.message); }

  // the room: the dome's tile shell, dealt once and left to drift (no watched tile on this page)
  let dealer = null;
  const dfeed = createDomeFeed({ items: media.items, count: 24, statsSeed: null, save: () => {} });
  function wire(tileSet) {
    dealer = createDealer({ media, dfeed, shell, dome });
    dealer.bind(tileSet);
    dfeed.setCount(tileSet.tiles.length);
    dealer.dealPage(dfeed.turn('next'), 0, 0.2);
  }
  const warmTiles = (set) => { if (set && set.warm) set.warm(renderer, b.activeCamera(), scene); };
  const shell = mountShell({ THREE, world, dome, switches, onRebuild: (tileSet) => {
    if (dealer) dealer.dispose();
    warmTiles(tileSet);
    wire(tileSet);
  } });
  warmTiles(shell.tiles);
  if (shell.tiles && media.items.length) wire(shell.tiles);

  // the play field: in the rig (the body), origin at the seated eye, -Z ahead. The session's 'local' space has its
  // origin at the head where the session began, so the rig's origin is that eye.
  const field = new THREE.Group();
  field.name = 'cut-field';
  // The rig is hidden off a session (nothing in it draws on the flat page), so there the field hangs in the scene,
  // where the rig, never moved on this page, would put it anyway; it goes back into the rig at each session start.
  const seatField = () => { const host = xr.presenting && xr.rig ? xr.rig : scene; if (field.parent !== host) host.add(field); };
  seatField();
  xr.on('start', seatField);
  xr.on('end', seatField);

  const cut = createCut();
  cut.audio = createAudio();
  cut.setRecording(params.get('record') === '1');   // round 5: the owner records a take, nothing is dealt
  cut.setOverdub(params.get('over') === '1');       // round 7: recording over a level that exists
  cut.setMode(params.get('mode') || 'play');         // round 9: theater mode seeds from the knob; the stream lane sets it at pick time
  cut.setDifficulty(params.get('diff') || 'easy');   // round 10: the difficulty seeds from the knob; the stream lane sets it at pick time
  // round 12: the multiplier, the Stillness and the Rush buff. flow=off leaves the game as it was before them;
  // buff= pins the Rush's buff; flowdev=charge,step5,chain holds any of them for stills and probes
  cut.setFlow(params.get('flow') !== 'off');
  cut.pinBuff(params.get('buff'));
  {
    const fd = (params.get('flowdev') || '').split(',').map((s) => s.trim()).filter(Boolean);
    const stepKnob = fd.find((s) => s.startsWith('step'));
    if (fd.length) cut.flowDev({ charge: fd.includes('charge'), step: stepKnob ? Number(stepKnob.slice(4)) : 0, buff: fd.find((s) => s === 'chain' || s === 'pierce' || s === 'stream') || null, laser: fd.includes('laser'), laseron: fd.includes('laseron') });   // round 13: laser, laseron
  }
  const wake = () => cut.audio.resume();
  window.addEventListener('pointerdown', wake);
  window.addEventListener('keydown', wake);
  xr.on('start', wake);

  const wanted = (params.get('lanes') || '').split(',').map((s) => s.trim()).filter(Boolean);
  const lanes = [];
  const apis = {};
  for (const area of LANES) {
    if (wanted.length && !wanted.includes(area)) { dbg.lanes[area] = 'not asked'; continue; }
    try {
      const m = await import(`./${area}/index.js`);
      if (!m || typeof m.mount !== 'function') { dbg.lanes[area] = 'no mount'; continue; }
      const h = await m.mount({ THREE, renderer, scene, world, field, xr, dome, media, cut, boot: b, shell, params });
      lanes.push(h);
      if (h && h.api) apis[area] = h.api;
      dbg.lanes[area] = 'mounted';
    } catch (e) {
      dbg.lanes[area] = 'skipped';
      dbg['error_' + area] = String(e && e.message || e);
      console.error('[cut] lane ' + area + ' failed to mount', e);
    }
  }
  if (presets) presets.start();   // the one first 'preset', heard by every lane that mounted

  // nobody owns the flow (no stream lane): free play on the pulse grid, at once
  if (!cut.flowClaimed) cut.setPhase('play');

  b.onFrame((dt, presenting) => {
    // the flat page (boot fix, lane STREAM): the session's rig never draws there (session.js hides it off the headset),
    // so the field hangs in the scene, and the flat camera looks straight ahead from the field's origin instead of
    // the dome's slow look round
    const home = presenting ? (xr.rig || scene) : scene;
    if (field.parent !== home) home.add(field);
    if (!presenting) { b.camera.rotation.set(0, 0, 0); b.camera.updateMatrixWorld(true); }
    cut.tick(dt);
    for (const h of lanes) { if (h && h.frame) { try { h.frame(dt); } catch (e) { if (!h._told) { h._told = true; console.error('[cut] a lane frame threw', e); } } } }
    // round 12: the room slows with the field in a Stillness and surges a little as the field catches up
    const roomDt = dt * Math.min(STILL.roomMax, cut.still.rate);
    if (dealer) dealer.frame(roomDt, depthNorm(dome.depth));
    shell.frame(roomDt);
  });

  const warmScene = () => { try { renderer.compile(scene, b.activeCamera()); } catch (e) { /* compiled on first use */ } };
  xr.on('start', warmScene);
  warmScene();

  window.addEventListener('pagehide', () => {
    for (const h of lanes) { try { if (h && h.dispose) h.dispose(); } catch (e) { /* ignore */ } }
    cut.audio.dispose();
  });

  window.__cut = {
    cut, boot: b, dome, ROOM,
    state() {
      return {
        presenting: !!xr.presenting, phase: cut.phase, time: +cut.time().toFixed(3),
        track: cut.track ? { id: cut.track.id, duration: cut.track.duration, capS: cut.track.capS } : null,
        grid: { bpm: cut.grid.bpm, source: cut.grid.source, listed: cut.grid.beats ? cut.grid.beats.length : 0, sections: cut.grid.sections.length },
        plan: cut.plan ? cut.plan.length : 0, energy: { ...cut.energy }, score: { ...cut.score },
        audio: cut.audio.ready, lanes: { ...dbg.lanes }, error: dbg.error,
        errors: Object.fromEntries(Object.entries(dbg).filter(([k]) => k.startsWith('error_'))),
        tiles: shell.tiles ? shell.tiles.tiles.length : 0, dealt: dealer && dealer.counts ? dealer.counts.dealt : 0,
        preset: dome.preset ? dome.preset.id : null,
      };
    },
    frames() { return b.frames(); },
    lanes: apis,
  };
}

main().catch((e) => { console.error(e); window.__cutBootError = String(e && e.message || e); });
