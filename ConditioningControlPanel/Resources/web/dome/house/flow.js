/* ============================================================================
 * dome/house/flow.js - the pure rules of the house page (lane HOUSE): no
 * three.js, no DOM, so node tests import it bare.
 *
 *   cutModeFor(where, session)   the cut game's mode for a house place
 *   pickerKnob(kind, house, ...)  the stream lane's house knob (its words come
 *                                 from COPY in the contract, verbatim)
 *   createMoments({ moment })     when each of the four card moments comes
 *   SCREENS, LOBBY                the screens inside the doors, and how dark
 *                                 the room is held behind them
 *
 * The moments (contract MOMENTS; HELP decides whether a card shows):
 *   doors-filled        the doors screen, DOORS_AFTER_S after the dome has filled
 *                       (every tile dealt), once a page, only while the doors
 *                       screen itself is up (not the niche list, not watch)
 *   drift-20s           Drift, DRIFT_S of running time in (paused time does not
 *                       count), once DRIFT_BUBBLES bubbles float; once per Drift
 *   show-first-cue      a deeper session, CUE_AFTER_S after the first show cue,
 *                       so the cue is on screen when the room freezes; once a run
 *   play-first-targets  Play, TARGETS_AFTER_S after the first target was dealt,
 *                       so it is in the air when the room freezes; once a run
 * Every timer counts the dt it is handed, and the house hands 0 while paused.
 * ==========================================================================*/

import { COPY, SESSIONS, DIFFICULTIES, MOMENTS } from './contract.js';

export const DOORS_AFTER_S = 4;
export const DRIFT_S = 20;
export const DRIFT_BUBBLES = 3;
export const CUE_AFTER_S = 0.8;
export const TARGETS_AFTER_S = 1.2;

/** The screens inside the doors place: the doors, the watch choice, the niche list, the two pickers. */
export const SCREENS = Object.freeze(['doors', 'watch', 'niche', 'pick-session', 'pick-play']);
/** How dark the room is held behind the doors' screens (boot.setHold), the mockup's lobby (brightness about .42). */
export const LOBBY = Object.freeze({ hold: 0.55, key: 'house-lobby' });
/** The grip hold back to the doors (the same second as the stream lane's leave gesture). */
export const GRIPS_S = 1;
/**
 * Pass 22 (director's call): both grips held no longer go back to the doors while a level plays, because each grip
 * now starts a power-up (left the Stillness, right the Laser) and a player squeezing both would be thrown out of the
 * level. "back to the doors" stays in the Y menu. Everywhere else (Drift, a Session) the hold works as before.
 */
export function gripsGoHome(where) { return where !== 'doors' && where !== 'play'; }

/**
 * Pass 22 (lane CARDS): when the three power-up cards come in Play (createMoments power()).
 *   readyAfterS   c5 / c7 come this long after the Stillness / the Laser became ready, while it stays ready
 *   rushAfterS    c6 comes this long into the first Rush (after the buff's name at the hand) ...
 *   rushWindowS   ... and only inside the Rush's first bar, or this long after rushAfterS when a bar is shorter
 *                 (a song over 150 bpm has a first bar under 1.6 s, which would never let c6 show)
 *   gapS          no power-up card within this much running time after the run's last card (any card)
 */
export const POWER = Object.freeze({ readyAfterS: 0.8, rushAfterS: 1.6, rushWindowS: 0.8, gapS: 20 });

/** The cut game's mode for a house place: Play is 'play'; a session is 'deeper' or, plain, today's 'watch'. */
export function cutModeFor(where, session) {
  if (where === 'play') return 'play';
  return session === 'deeper' ? 'deeper' : 'watch';
}

/**
 * The stream lane's house knob for a picker (dome/cut/stream/index.js): kind 'session' | 'play'. The words are the
 * contract's: the title, the sub line, the row's label, back, and the hint under the row (in a session the line for
 * the pill in force). handlers = { onPick, onBack, onPicker, yLine, blocked }; blocked() answers true while the house
 * holds the room, and the picker takes no press then.
 */
export function pickerKnob(kind, { session = 'deeper', difficulty = 'medium' } = {}, handlers = {}) {
  const play = kind === 'play';
  const c = play ? COPY.playPicker : COPY.sessionPicker;
  return {
    kind: play ? 'play' : 'session',
    session: SESSIONS.includes(session) ? session : 'deeper',
    difficulty: DIFFICULTIES.includes(difficulty) ? difficulty : 'medium',
    pills: play ? DIFFICULTIES.slice() : SESSIONS.slice(),
    copy: Object.freeze({
      title: c.title, sub: c.sub, row: c.row, back: COPY.back,
      hint: play ? c.hint : (v) => (v === 'plain' ? c.plain : c.deeper),
    }),
    onPick: handlers.onPick || null, onBack: handlers.onBack || null, onPicker: handlers.onPicker || null, yLine: handlers.yLine || null,
    blocked: handlers.blocked || null,
  };
}

/**
 * The four moments. moment(name) is house.moment. Feed it:
 *   enter(where)                 every move (a fresh Drift, Session or Play run starts its own timers)
 *   doors(dt, { screen, filled })   each frame while the doors place is up; filled true once every tile is dealt
 *   drift(dt, { bubbles })          each frame in Drift (dt 0 while paused)
 *   cue(mode)                       the cut game's 'cue' (a show cue began); mode the cut mode in force
 *   spawn()                         the cut game's 'spawn' (a target was dealt) in Play
 *   run(dt)                         each frame of a session or Play run (dt 0 while paused)
 *   newRun()                        a new run of the same video ("again") or another video
 * Pass 22 (lane CARDS), the three power-up moments of Play (c5 c7 c6, in that order when two are due at once):
 *   power(view)                     each Play frame (house/cutMode.js): view = { allowed, grip, ready, on, catching,
 *                                   rush, rushAge, barS, laserReady, laserOn }. allowed: a level of Play runs and
 *                                   the room is not held; grip: the device has grips (not hands, not gaze)
 *   card()                          each frame a card is up in a run (so the next power-up card keeps POWER.gapS
 *                                   of running time away from it)
 * A power-up moment never comes in a hold, its catch-up or while the laser is lit, nor within POWER.gapS of running
 * time after the run's last card; a moment kept back so is not used up and comes at the next chance. Each is said
 * once a run at most, and never once the player has seen its card (seen(id), house.seen).
 */
export function createMoments({ moment = () => {}, seen = () => false } = {}) {
  const said = new Set();
  let doorsT = 0, doorsSaid = false;
  let driftT = 0, driftSaid = false;
  let cueAt = null, cueSaid = false, spawnAt = null, spawnSaid = false, runT = 0;
  // pass 22: the power-up moments' clocks, on runT
  let readyAt = null, laserAt = null, lastCardT = null;
  const runSaid = new Set();
  const say = (name) => { said.add(name); try { moment(name); } catch (e) { /* the house never breaks on a listener */ } };
  const due = (id) => !runSaid.has(id) && !seenSafe(id);
  const seenSafe = (id) => { try { return !!seen(id); } catch (e) { return false; } };
  const sayPower = (id) => { runSaid.add(id); lastCardT = runT; say(MOMENTS[id]); return MOMENTS[id]; };
  return {
    enter(where) {
      if (where === 'drift') { driftT = 0; driftSaid = false; }
      if (where === 'session' || where === 'play') this.newRun();
    },
    newRun() { cueAt = null; cueSaid = false; spawnAt = null; spawnSaid = false; runT = 0; readyAt = null; laserAt = null; lastCardT = null; runSaid.clear(); },
    card() { lastCardT = runT; },
    power(v) {
      if (!v || !v.allowed) { readyAt = null; laserAt = null; return null; }
      readyAt = v.ready ? (readyAt == null ? runT : readyAt) : null;
      laserAt = v.laserReady ? (laserAt == null ? runT : laserAt) : null;
      if (v.on || v.catching || v.laserOn) return null;
      if (lastCardT != null && runT - lastCardT < POWER.gapS) return null;
      if (v.grip && readyAt != null && runT - readyAt >= POWER.readyAfterS && due('c5')) return sayPower('c5');
      if (v.grip && laserAt != null && runT - laserAt >= POWER.readyAfterS && due('c7')) return sayPower('c7');
      const age = Number(v.rushAge) || 0;
      const end = Math.max(Number(v.barS) || 0, POWER.rushAfterS + POWER.rushWindowS);
      if (v.rush && age >= POWER.rushAfterS && age <= end && due('c6')) return sayPower('c6');
      return null;
    },
    doors(dt, { screen = 'doors', filled = false } = {}) {
      if (doorsSaid || !filled) return;
      if (screen !== 'doors') return;   // the timer holds while another screen of the doors is up
      doorsT += Math.max(0, Number(dt) || 0);
      if (doorsT >= DOORS_AFTER_S) { doorsSaid = true; say(MOMENTS.c1); }
    },
    drift(dt, { bubbles = 0 } = {}) {
      if (driftSaid) return;
      driftT += Math.max(0, Number(dt) || 0);
      if (driftT >= DRIFT_S && bubbles >= DRIFT_BUBBLES) { driftSaid = true; say(MOMENTS.c2); }
    },
    cue(mode) { if (mode === 'deeper' && cueAt == null && !cueSaid) cueAt = runT; },
    spawn() { if (spawnAt == null && !spawnSaid) spawnAt = runT; },
    run(dt) {
      runT += Math.max(0, Number(dt) || 0);
      if (cueAt != null && !cueSaid && runT - cueAt >= CUE_AFTER_S) { cueSaid = true; say(MOMENTS.c3); }
      if (spawnAt != null && !spawnSaid && runT - spawnAt >= TARGETS_AFTER_S) { spawnSaid = true; say(MOMENTS.c4); }
    },
    stats: () => ({ doorsT: +doorsT.toFixed(2), driftT: +driftT.toFixed(2), runT: +runT.toFixed(2), said: [...said],
      lastCard: lastCardT == null ? null : +lastCardT.toFixed(2) }),
  };
}

/** Where a 'go' to `to` leaves the doors' screen: the doors themselves, except a picker coming back ("another"). */
export function screenAfterGo(to, opts = {}) {
  if (to !== 'doors') return null;
  return opts && (opts.picker === 'session' || opts.picker === 'play') ? 'pick-' + opts.picker : 'doors';
}
