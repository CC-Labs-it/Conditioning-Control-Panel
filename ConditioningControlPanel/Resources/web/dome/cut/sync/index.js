/* ============================================================================
 * dome/cut/sync/index.js - the sync lane of the cut game (working title Deep
 * Cut): the beat, the level, and the dome that moves to the sound.
 *
 *   mount({ THREE, renderer, scene, world, field, xr, dome, media, cut, boot, shell, params })
 *     -> { api, frame(dt), dispose() }
 *
 * What it does, through the contract only (core/contract.js):
 *
 *   - on 'track' it loads ../levels/<id>.json when there is one (a `cut-level/1`
 *     file from C:/wt-vr-kit/deepcut/analyze/) and hands the game its grid
 *     (setGrid) and its spawn plan (setPlan). With no file it follows the sound
 *     live (live.js, an AnalyserNode on cut.track.audio), keeps the stand-in
 *     grid until a steady beat is found, then sets that grid; the play lane
 *     makes its own plan from it, as the contract says.
 *   - every frame it writes cut.energy. Its reading of "live analyser, else the
 *     file's curves": level, bass, mid and high come from the live analyser
 *     while it hears something, else from the file's curves at cut.time(); the
 *     kick, when a file is loaded, is always the grid's own pulse (level.js
 *     kickAt), because that one is known ahead and peaks ON the beat where a
 *     live meter is a frame or two late. ?energy=file or ?energy=live forces
 *     one source. With no track at all the room breathes on the stand-in grid.
 *   - the look (look.js): the dome as a music visualizer and the track's
 *     picture as the heart of the room. It is mounted in its own try, so the
 *     beat and the level still reach the game if the look fails.
 *
 * ROUND 2 (lane MUSIC): the level is a `cut-level/2` chart. On 'track' the
 * page hands it to cut.setLevel; every frame it also writes the new energy
 * fields (snare, hat, build, drop, beatPhase, barPhase, section), each read
 * from the file ahead (song.js) so it peaks ON its hit, else from the live
 * follower as well as it can; it emits 'onset', 'section' and 'drop' as the
 * clock crosses them, never across a seek. Everything the eye sees (the
 * energy, the events, the look, the beat mark's dot) is read at the EYE time,
 * cut.time() less the lag (lag.js), so it lands when the sound reaches the ear.
 * The game's own timing (the plan, 'beat', the judge) stays on cut.time().
 *
 * Address knobs of this lane: devtrack, devid, devstart (devtrack.js),
 * level=off (ignore the file, to see the live path), livelag=<ms> (move the live beat), energy=auto|file|live,
 * lag=<ms> (the eye's wait for the ear; else the headset slider `lag`, else measured),
 * hand=1 (round 5, lane TAKE: the owner's newest take, from the kit server, over the analysed level; sync/hand.js),
 * level=track (round 6, lane TRACKS: the level made from the video's catalogue track, /__cut/track/<id>.json, loaded
 * the same way as a hand level; read at every track, since the picker sets it on the shared params before a start),
 * tone=off (round 6, lane TONE: the room keeps today's pink instead of a tone per section, sync/tone.js),
 * beatmark=1|2 (a mark on every beat of the grid in force, 2 adds CCP's own
 * pop as a tick, for the owner's ear), and the options react, screen and glow
 * (opt=react:strong, or the headset's picker).
 * Round 9 (lane HOUSE): in 'deeper' it hands the level's show list to
 * cut.setShow (null in every other mode) and performs three of the room's
 * cues on 'cue' / 'cueend' (haze/cue.js): drain and melt soften the video's own
 * picture under THEATER.bandCap times the band's strength (melt adds a slow
 * warp, sync/heart.js setCue), and a pink band of CUE.pink.washS or longer
 * holds the room's tone on the pink pair for the band (sync/tone.js hold),
 * crossing over its ramp, back to the section's pair over two beats after it.
 * Pass 30 (lane LIVE): a video with neither a level file nor a kit track level
 * loads the kit's level built for it on demand (/__cut/level/<id>.json,
 * liveLevelUrl); while that builds (202) the run deals the live plan, and the
 * built level is used from the next play. stats().live says which.
 * window.__cut.lanes.sync is the probe's window: numbers and states only.
 * ==========================================================================*/

import { beatAt, THEATER } from '../core/contract.js';
import { createCueBank, pinkIsWash } from '../haze/cue.js';   // round 9 (lane HOUSE): the room's own cues
import { checkLevel, energyAt, kickAt, sectionState } from './level.js';
import { createFollower, createTap, LIVE } from './live.js';
import { startDevTrack } from './devtrack.js';
import { readSong, songEnergyAt, createSongEvents } from './song.js';
import { createLag } from './lag.js';
import { chooseLevel, gridFor, showFor } from './hand.js';
import { createToneRoom, seedOf, PINK_WHEEL } from './tone.js';
import { STILL_CROSS, roomRate } from './room.js';   // pass 20 (lane ROOM): the Stillness's room
import { planToDeal, dealStats } from './deal.js';   // round 10 (lane LEVELS): the places nearer the middle, the difficulties
import { forcedVariant } from '../core/variants.js';   // pass 25 (lane LEVELS): the variant= switch, honoured in the deal too
import { playFaceDeg } from './heart.js';
import { fitStore, tiltFace } from './screenFit.js';   // pass 22 (lane READY): the seated default and the player's tilt
import { stretchFits } from '../stream/stretch.js';   // round 14 (lane POOL-B): a level that is one stretch of a longer video
import { domeHost } from '../../core/webhost.js';   // lane PAGE: the levels' routes (the kit's, or static files)
/** Round 9 (lane HOUSE): a long pink band leans the room's tone to the pink pair by its strength times lean (a band of
 *  k 0.5 or more all the way; the authors' faint ones, often under 0.2, only a little). */
export const PINK = Object.freeze({ lean: 2 });

export const ENERGY_MODES = Object.freeze(['auto', 'file', 'live']);
/** The room with no track at all: a calm level, the kick on the stand-in grid. */
export const IDLE = Object.freeze({ level: 0.35, bass: 0.3, mid: 0.3, high: 0.25 });
/** Pass 31 (LEVELS): a grid with no sections reads this one empty list, so a frame allocates none (and the tone room
 *  keeps its sequence: a new array every frame made it start again). */
const NO_SECTIONS = Object.freeze([]);

const levelUrl = (id) => new URL('../levels/' + encodeURIComponent(id) + '.json', import.meta.url).href;
/** The kit server's newest hand level of a video (serve-cut.mjs, lane TAKE); lane PAGE: none beside a site. */
const handUrl = (id) => domeHost().cut.hand(id);
/** Round 6 (lane TRACKS): the level made from the video's catalogue track: the kit server's, or (lane PAGE) the static
 *  file beside the page on any other host (core/webhost.js cutRoutes). */
const trackUrl = (id) => domeHost().cut.track(id);
/** Pass 30 (lane LIVE): the kit server's level built on demand for any HypnoTube video (serve-cut.mjs); none beside a
 *  site or the CCP app's bridge (the production home of the build is not decided). */
export const liveLevelUrl = (id) => (/^\d{1,9}$/.test(String(id)) && domeHost().mode === 'kit' ? '/__cut/level/' + encodeURIComponent(id) + '.json' : null);

export async function mount({ THREE, renderer, scene, world, field, xr, dome, media, cut, boot, shell, params }) {
  const q = params || new URLSearchParams('');
  const mode = ENERGY_MODES.includes(q.get('energy')) ? q.get('energy') : 'auto';
  const useFile = q.get('level') !== 'off';
  const wantHand = q.get('hand') === '1';
  const st = { level: 'none', levelWhy: null, source: 'idle', liveGrid: 0, loads: 0, look: 'none', lookWhy: null,
    events: { onset: 0, section: 0, drop: 0 }, seeks: 0, hand: wantHand ? 'waiting' : 'off', handWhy: null, live: 'off' };
  const offs = [];
  let level = null, song = null, songEvents = null, tap = null, follower = null, trackNo = 0, disposed = false;
  const fileE = { level: 0, kick: 0, bass: 0, mid: 0, high: 0 };
  const songE = { snare: 0, hat: 0, kickHit: 0, build: 0, drop: 0 };
  const lag = createLag({ params: q, switches: boot && boot.switches, ctx: () => (cut.audio && cut.audio.ctx) || null });
  let prevEye = null, liveDropWas = 0, liveSection = -1;
  const emit = (name, data) => { st.events[name] = (st.events[name] || 0) + 1; cut.emit(name, data); };
  const section = { index: -1, kind: 'intro', energy: 0, since: 0, until: Infinity, next: null };
  // round 6 (lane TONE): the room's tone per section (tone.js), written into cut.tone at the eye time; ?tone=off keeps
  // today's pink room (the probe's measure of the light before)
  const toneOn = q.get('tone') !== 'off';
  const toneRoom = createToneRoom(cut.tone);
  st.events.tone = 0;
  // round 9 (lane HOUSE): the performance's drain, melt and long pink bands
  const cues = createCueBank({ take: (e) => (e.cue === 'drain' || e.cue === 'melt' ? e.cue : e.cue === 'pink' && pinkIsWash(e) ? 'pink' : null) });
  const washes = new Map();   // id -> the band's authored strength k
  const pinkLean = () => { let k = 0; for (const v of washes.values()) k = Math.max(k, v); return Math.min(1, k * PINK.lean); };
  st.cues = { drain: 0, melt: 0, pink: 0, soften: 0, warp: 0 };
  offs.push(cut.on('cue', (e) => {
    if (!e || cut.phase !== 'play') return;
    const x = cues.cue(e);
    if (!x) return;
    st.cues[x.name]++;
    if (x.name === 'pink') { washes.set(x.id, x.k); toneRoom.hold(PINK_WHEEL, e.ramp > 0 ? e.ramp : null, pinkLean()); }
  }));
  offs.push(cut.on('cueend', (e) => {
    if (!e) return;
    cues.end(e);
    if (washes.delete(String(e.id))) { if (washes.size) toneRoom.hold(PINK_WHEEL, null, pinkLean()); else toneRoom.hold(-1); }
  }));
  const letGo = () => { cues.endAll(); washes.clear(); toneRoom.hold(-1); };
  offs.push(cut.on('show', letGo));
  offs.push(cut.on('phase', (p) => { if (p !== 'play') { letGo(); unstill(); } }));
  // pass 20 (lane ROOM): the Stillness. The room drains to one cool tone and the song goes under a muffle on the
  // squeeze; the room's own tone and the clear song come back on the release (or a cancel)
  st.still = { holds: 0, releases: 0, cancels: 0 };
  let muffled = false;
  function unstill() {
    toneRoom.still(false, STILL_CROSS.outS);
    if (muffled && cut.audio && cut.audio.setMuffle) cut.audio.setMuffle(0, 0.15);
    muffled = false;
  }
  offs.push(cut.on('still', (e) => {
    if (!e) return;
    if (e.on) {
      st.still.holds++;
      toneRoom.still(true, STILL_CROSS.inS);
      if (cut.audio && cut.audio.setMuffle) { cut.audio.setMuffle(1); muffled = true; }
    } else if (e.cancelled) { st.still.cancels++; unstill(); }
    else unstill();
  }));
  offs.push(cut.on('release', () => { st.still.releases++; unstill(); }));

  function dropTap() { if (tap) { tap.dispose(); tap = null; } follower = null; }

  async function onTrack(track) {
    const mine = ++trackNo;
    level = null; song = null; songEvents = null; prevEye = null; st.level = 'none'; st.levelWhy = null; st.liveGrid = 0; st.handWhy = null; st.live = 'off';
    const wantTrack = q.get('level') === 'track';   // round 6: read per track (the picker sets it before each start)
    // round 8 (lane OVER): hand=1 is read per track too, since the picker now sets it for a video with his take on it
    const wantHand = q.get('hand') === '1' && !wantTrack;
    const wantLevel = wantHand || wantTrack;
    st.hand = wantHand || wantTrack ? 'waiting' : 'off';
    if (cut.level) cut.setLevel(null);
    handShow();
    dropTap();
    if (!track) return;
    // the live follower, whenever the track's sound can be tapped
    const ctx = cut.audio && cut.audio.ctx;
    if (track.audio && ctx) {
      tap = createTap(ctx, track.audio);
      // ?livelag=<ms> trims where the live beat is put, for a device whose sound path is later or earlier than assumed
      const trim = Number(q.get('livelag'));
      if (tap) follower = createFollower({ sampleRate: tap.sampleRate, latencyS: Number.isFinite(trim) && q.has('livelag') ? LIVE.fftSize / 2 / tap.sampleRate + trim / 1000 : null });
    }
    if (!useFile || track.id == null) { st.level = 'off'; return; }
    st.level = 'loading'; st.loads++;
    let analysed = null, why = null;
    try {
      const res = await fetch(levelUrl(String(track.id)), { cache: 'no-cache' });
      if (mine !== trackNo || disposed) return;
      if (!res.ok) why = { level: 'none', why: 'no file (' + res.status + ')' };
      else {
        const read = checkLevel(await res.json());
        if (mine !== trackNo || disposed) return;
        // round 14 (lane POOL-B): a level that is a stretch of the video is used only by a run of that stretch
        if (read.ok && !stretchFits(read.level, track)) why = { level: 'bad', why: 'another stretch of the video' };
        else if (read.ok) analysed = read.level; else why = { level: 'bad', why: read.why };
      }
    } catch (e) {
      if (mine !== trackNo || disposed) return;
      why = { level: 'none', why: String(e && e.message || e) };
    }
    // round 5 (lane TAKE): hand=1 plays the owner's newest take over the analysed level (sync/hand.js)
    let hand = null;
    if (wantLevel) {
      try {
        const url = (wantTrack ? trackUrl : handUrl)(String(track.id));
        const r = url ? await fetch(url, { cache: 'no-store' }) : { ok: false, status: 404 };
        if (mine !== trackNo || disposed) return;
        if (r.ok) hand = await r.json(); else st.handWhy = (wantTrack ? 'no track level (' : 'no take (') + r.status + ')';
        if (hand && !stretchFits(hand, track)) { hand = null; st.handWhy = 'another stretch of the video'; }
      } catch (e) { if (mine !== trackNo || disposed) return; st.handWhy = String(e && e.message || e); }
    }
    // pass 30 (lane LIVE): a video with neither a level file nor a kit track level gets the kit's level built for it
    // (/__cut/level/<id>.json); while that is still building (202) or failed, the run deals the live plan as before
    if (!analysed && !hand) {
      const url = liveLevelUrl(String(track.id));
      if (url) {
        try {
          const r = await fetch(url, { cache: 'no-store' });
          if (mine !== trackNo || disposed) return;
          if (r.status === 200) {
            const read = checkLevel(await r.json());
            if (mine !== trackNo || disposed) return;
            if (read.ok && stretchFits(read.level, track)) { analysed = read.level; why = null; st.live = 'loaded'; }
            else st.live = 'bad: ' + (read.ok ? 'another stretch of the video' : read.why);
          } else st.live = r.status === 202 ? 'building' : 'none (' + r.status + ')';
        } catch (e) { if (mine !== trackNo || disposed) return; st.live = 'none: ' + String(e && e.message || e).slice(0, 60); }
      }
    } else st.live = 'off';
    let pick = chooseLevel({ analysed, hand, want: wantLevel, id: String(track.id) });
    if (pick.source === 'hand') {
      const chk = checkLevel(pick.level);
      if (!chk.ok) { st.handWhy = 'hand level: ' + chk.why; pick = { level: analysed, source: analysed ? 'file' : 'none', why: null }; }
    }
    if (wantLevel) { st.hand = pick.source === 'hand' ? 'loaded' : 'none'; if (pick.why && !st.handWhy) st.handWhy = pick.why; }
    st.track = wantTrack ? (pick.source === 'hand' ? 'loaded' : 'none') : 'off';
    if (!pick.level) { st.level = why ? why.level : 'none'; st.levelWhy = why ? why.why : null; return; }
    level = pick.level;
    // round 9 (lane HOUSE): a gridless level (a catalogue track with no beat analysis) has no curves and no onsets of
    // its own: the room follows the sound live as with no level, only its sections (the tone) and its show are used
    song = level.gridless ? null : readSong(level);
    songEvents = song ? createSongEvents(song) : null;
    prevEye = null;
    st.level = pick.source === 'hand' && wantTrack ? 'track' : pick.source;
    if (level.gridless) st.level += ' (live beat)';
    if (why) st.levelWhy = why.why;
    cut.setGrid(gridFor(level));
    cut.setLevel(level);
    dealKey = ''; deal();   // round 10 (lane LEVELS): the level's plan placed nearer the middle, at the difficulty in force
    handShow();
  }

  // ---- round 10 (lane LEVELS): the plan dealt (sync/deal.js) ---------------------------------------------------------
  // The level's own places move nearer the middle (his aimed ones never); in mode 'play' at a harder difficulty, never
  // while recording, targets are added on the beats. Dealt at the level's arrival, on 'difficulty', 'mode', at the start
  // of each run, and for a video with no beat analysis when the live beat is found or moves; only when something it
  // depends on changed, so an easy run gets the very plan it got before.
  let dealKey = '', liveDealt = false;
  st.deal = { source: 'none', difficulty: cut.difficulty, targets: 0, added: 0, deals: 0 };
  function faceNow() {
    const v = cut.track && cut.track.video;
    const aspect = v && v.videoWidth > 0 ? v.videoWidth / Math.max(1, v.videoHeight) : 9 / 16;
    let choice = 'far';
    try { if (look && look.heart && look.heart.stats().screen === 'near') choice = 'near'; } catch (e) { /* the look is optional */ }
    return tiltFace(playFaceDeg(aspect, choice), fitStore().get());   // pass 22: the spread follows the screen's tilt (the seated default)
  }
  const runLen = () => (cut.track ? (cut.track.capS > 0 ? cut.track.capS : cut.track.duration) : null);
  function liveKey() {
    if (level && !level.gridless) return '';
    const g = cut.grid;
    return g && g.source === 'analysis' ? (Math.round(g.bpm * 2) / 2) + ':' + (Math.round((g.offset || 0) * 20) / 20) + ':' + (g.beats ? g.beats.length : 0) : '';
  }
  function deal() {
    if (disposed) return;
    const face = faceNow();
    const forced = forcedVariant('?' + q.toString());
    const key = [trackNo, level ? String(level.id) : '-', face.halfAz.toFixed(2), face.el.toFixed(2), cut.mode, cut.recording ? 1 : 0, cut.difficulty, liveKey(), forced || ''].join('|');
    if (key === dealKey) return;
    dealKey = key;
    const r = planToDeal({ level, mode: cut.mode, recording: !!cut.recording, difficulty: cut.difficulty, grid: cut.grid, face, runLen: runLen(),
      id: cut.track && cut.track.id != null ? String(cut.track.id) : 'free', forced });
    st.deal.deals++;
    st.deal.source = r.source; st.deal.difficulty = cut.difficulty;
    if (!level && r.plan == null) {
      // no level and nothing harder to deal: the play lane's own plan, as before (a live plan of ours is taken back)
      if (liveDealt) { liveDealt = false; cut.setPlan(null); }
      st.deal.targets = 0; st.deal.added = 0;
      return;
    }
    liveDealt = !level;
    const s = dealStats(r.plan, null, 4, cut.difficulty);
    st.deal.targets = s.targets; st.deal.added = s.added;
    cut.setPlan(r.plan || null);
  }
  offs.push(cut.on('difficulty', () => deal()));
  offs.push(cut.on('mode', () => deal()));
  offs.push(cut.on('phase', (p) => { if (p === 'countdown' || p === 'play') deal(); }));
  offs.push(cut.on('grid', () => { if (!level || level.gridless) deal(); }));
  /** Round 9 (lane HOUSE): the performance: the level's show list in 'deeper', null in every other mode (per run). */
  function handShow() {
    const want = showFor(cut.mode, level);
    st.show = want ? want.length : 0;
    if (want !== cut.show && (want || cut.show)) cut.setShow(want);
  }
  offs.push(cut.on('mode', () => handShow()));
  offs.push(cut.on('track', (t) => { onTrack(t); }));

  // running alone: ?devtrack builds the video, the track and the clock (never beside a stream lane)
  const dev = startDevTrack({ cut, params: q, xr });
  if (cut.track) onTrack(cut.track);

  // the look: the dome as a visualizer and the picture as the heart of the room
  let look = null;
  try {
    const m = await import('./look.js');
    look = await m.mountLook({ THREE, renderer, scene, world, field, xr, dome, media, cut, boot, shell, params: q });
    st.look = 'mounted';
  } catch (e) {
    st.look = 'failed'; st.lookWhy = String(e && e.message || e);
    console.error('[cut sync] the look failed to mount', e);
  }

  /** The energy at the eye time tE (t is the track clock, for the live tap, which hears the graph itself). */
  function writeEnergy(t, tE, dt) {
    const E = cut.energy;
    const playing = cut.phase === 'play';
    let live = false;
    if (tap && follower && playing) {
      const changed = follower.push(tap.read(), t, dt);
      live = !follower.silent;
      if (changed && (!level || level.gridless)) { const g = follower.grid(); if (g) { cut.setGrid(gridFor(level, g)); st.liveGrid++; } }
    }
    const F = follower ? follower.energy : null;
    if (level && !level.gridless) {
      energyAt(level, cut.grid, tE, fileE);
      const fromLive = live && mode !== 'file';
      if (fromLive) { E.level = F.level; E.bass = F.bass; E.mid = F.mid; E.high = F.high; }
      else { E.level = fileE.level; E.bass = fileE.bass; E.mid = fileE.mid; E.high = fileE.high; }
      songEnergyAt(song, tE, songE);
      // the kick: the grid's own pulse (every beat, as tall as that beat's kick) joined to the listed kicks
      E.kick = mode === 'live' && live ? F.kick : Math.max(fileE.kick, songE.kickHit);
      if (song.known && !(mode === 'live' && live)) { E.snare = songE.snare; E.hat = songE.hat; }
      else if (live) { E.snare = F.snare; E.hat = F.hat; }
      else { E.snare = 0; E.hat = 0; }
      E.build = songE.build; E.drop = songE.drop;
      st.source = fromLive ? 'live bands, file kick' : 'file';
    } else if (live && mode !== 'file') {
      E.level = F.level; E.bass = F.bass; E.mid = F.mid; E.high = F.high;
      // once a beat is found the kick is that grid's pulse too, tall as the live kick says
      E.kick = cut.grid.source === 'analysis' ? Math.max(F.kick, 0.6 * kickAt(cut.grid, null, tE)) : F.kick;
      E.snare = F.snare; E.hat = F.hat; E.build = F.build; E.drop = F.drop;
      st.source = 'live';
    } else if (playing) {
      E.level = IDLE.level; E.bass = IDLE.bass; E.mid = IDLE.mid; E.high = IDLE.high;
      E.kick = kickAt(cut.grid, null, tE) * 0.7;
      E.snare = 0; E.hat = 0; E.build = 0; E.drop = 0;
      st.source = 'idle';
    } else {
      // before play (a picker, a countdown): the room rests
      const k = Math.exp(-dt / 0.5);
      E.level *= k; E.bass *= k; E.mid *= k; E.high *= k; E.kick *= k; E.snare *= k; E.hat *= k; E.build *= k; E.drop *= k;
      st.source = 'rest';
    }
    // where the eye is in the beat and the bar, and the energy of the section in force
    const b = beatAt(cut.grid, tE);
    const per = cut.grid.beatsPerBar || 4;
    E.beatPhase = b.phase;
    E.barPhase = b.n >= 0 ? ((b.n % per) + b.phase) / per : b.phase;
    E.section = level && (!level.gridless || (cut.grid.sections || NO_SECTIONS).length) ? section.energy : (live && F ? F.section : 0);
  }

  /** 'onset', 'section' and 'drop' as the eye clock crosses them; nothing across a seek or outside play. */
  function writeEvents(tE) {
    if (cut.phase !== 'play') { prevEye = null; return; }
    if (prevEye != null && (tE < prevEye - 0.05 || tE - prevEye > 0.5)) st.seeks++;
    if (songEvents && prevEye != null) songEvents.step(prevEye, tE, cut.grid.sections || NO_SECTIONS, emit);
    else if ((!level || level.gridless) && follower) {
      // the live fallback: the follower's hits as it hears them, a drop as it notices one
      follower.takeHits((h) => emit('onset', { band: h.band, t: h.t, strength: Math.round(h.strength * 100) / 100 }));
      const d = follower.energy.drop;
      if (d > 0.95 && liveDropWas <= 0.95) emit('drop', { t: tE, strength: 1 });
      liveDropWas = d;
      const sec = cut.grid.sections || NO_SECTIONS;
      if (sec.length && section.index !== liveSection && section.index >= 0 && prevEye != null) {
        const s = sec[section.index];
        emit('section', { index: section.index, kind: s.kind, energy: Number.isFinite(s.energy) ? s.energy : 0.5, t: s.t });
      }
      liveSection = section.index;
    }
    prevEye = tE;
  }

  /**
   * Round 6 (lane TONE): the tone of the section in force at the eye time, a fade over two beats from the one before;
   * 'tone' when a new one begins. The same level gives the same tones (seeded by its id; a track level by its own).
   */
  // pass 31 (LEVELS): the tone's seed is made once a level or a track, never in a frame
  let toneFor = undefined, toneTrack = undefined, toneSeed = 0;
  function writeTone(tE) {
    if (level !== toneFor || cut.track !== toneTrack) {
      toneFor = level; toneTrack = cut.track;
      const id = level ? String(level.id) + (level.handInfo && level.handInfo.from === 'track' ? ':track' : level.hand ? ':hand' : '')
        : cut.track && cut.track.id != null ? String(cut.track.id) : 'free';
      toneSeed = seedOf(id);
    }
    toneRoom.setSections(cut.grid.sections || NO_SECTIONS, toneSeed);
    const b = beatAt(cut.grid, tE);
    const beatS = b.prev != null && b.next != null ? b.next - b.prev : 60 / (cut.grid.bpm || 100);
    const ev = toneRoom.step(section.index, tE, beatS);
    if (ev) emit('tone', ev);
  }

  function frame(dt) {
    if (disposed) return;
    if (dev) dev.frame();
    lag.frame(dt);
    const t = cut.time();
    const tE = t - lag.s;
    sectionState(cut.grid.sections || NO_SECTIONS, tE, section);
    writeEnergy(t, tE, dt);
    writeEvents(tE);
    if (toneOn) writeTone(tE);
    // round 9 (lane HOUSE): the picture softens under a drain or melt band, never past the theater cap
    cues.step(dt);
    const soften = THEATER.bandCap * Math.max(cues.level('drain'), cues.level('melt'));
    const warp = cues.level('melt');
    st.cues.soften = Math.round(soften * 1000) / 1000; st.cues.warp = Math.round(warp * 1000) / 1000;
    if (look && look.heart && look.heart.setCue) look.heart.setCue(soften, warp);
    if (look) look.frame(dt, tE, section, level, roomRate(cut));
  }

  const api = {
    /** Pass 23 (lane PERF, the house's governor): the video's mip levels rebuilt on every n-th upload (1 = all). */
    setMipEvery(n) { try { if (look && look.heart && look.heart.setMipEvery) look.heart.setMipEvery(n); } catch (e) { /* the look is optional */ } },
    /** Numbers and states for the probe. */
    stats() {
      return {
        ...st, events: { ...st.events }, cues: { ...st.cues, live: cues.count, washes: washes.size }, show: cut.show ? cut.show.length : 0, mode, section: { index: section.index, kind: section.kind, energy: section.energy },
        lag: { ms: lag.ms, source: lag.source, autoMs: lag.autoMs },
        energy: Object.fromEntries(Object.entries(cut.energy).map(([k, v]) => [k, Math.round(v * 1000) / 1000])),
        song: song ? { kick: song.onsets.kick.t.length, snare: song.onsets.snare.t.length, hat: song.onsets.hat.t.length,
          drops: song.drops.t.length, builds: song.builds.length, phrases: song.phrases.length } : null,
        follower: follower ? follower.stats() : null, dev: dev ? { ...dev.state } : null,
        levelInfo: level ? { id: level.id, bpm: level.grid.bpm, beats: level.grid.beats ? level.grid.beats.length : 0,
          sections: level.grid.sections.length, plan: level.plan ? level.plan.length : 0, tuned: !!level.tuned, hand: !!level.hand,
          track: !!(level.handInfo && level.handInfo.from === 'track'), drops: Array.isArray(level.drops) ? level.drops.length : 0 } : null,
        look: look && look.stats ? look.stats() : st.look,
        tone: toneOn ? toneRoom.stats() : 'off',
      };
    },
    get level() { return level; },
    /** The eye's wait for the ear in seconds (lag.js): what another lane would subtract to draw on the heard sound. */
    get lagS() { return lag.s; },
    get look() { return look; },
  };

  return {
    api, frame,
    dispose() {
      disposed = true;
      for (const off of offs) { try { off(); } catch (e) { /* ignore */ } }
      dropTap();
      lag.dispose();
      if (look) { try { look.dispose(); } catch (e) { /* ignore */ } }
      if (dev) dev.dispose();
    },
  };
}
