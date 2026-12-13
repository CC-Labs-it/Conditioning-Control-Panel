/* ============================================================================
 * dome/cut/core/flow.js - round 12, the rules of the multiplier, the
 * Stillness and the Rush buff (the director's, part of the contract). Pure:
 * no three.js, no DOM, no import, so node tests drive it bare. The contract
 * makes one of these in createCut and feeds it from its own events; a lane
 * never imports this file, it reads cut.mult, cut.still and cut.buff and
 * calls cut.stillStart, cut.mark, cut.marked and cut.fieldTime.
 *
 * Every number here is a guess to tune on the owner's hands and ears.
 * ==========================================================================*/

/** The multiplier (the owner's word for it is Depth; the dome already has a dome.depth, so the code says mult). */
export const MULT = Object.freeze({
  top: 8,                      // the steps are 1..8 and a step is the multiplier itself
  perStep: 3,                  // hits on the beat that climb one step
  offBeat: 1 / 3,              // what a hit off the beat adds, as a share of one on it
  aimK: 0.25,                  // the aim cone is this much wider at the top step (play lane)
});

/** The Stillness: the charge, the hold, the marks, the release. */
export const STILL = Object.freeze({
  chargeHits: 8,               // hits on the beat that fill the charge
  offBeat: 1 / 3,              // what a hit off the beat adds to it
  beats: 4,                    // the hold ends this many beats after the first beat that follows the squeeze
  rate: 0.12,                  // how fast the field (targets, shots, the room) runs in the hold
  easeS: 0.3,                  // the field slows over this long, never in one frame
  catchBeats: 4,               // after the hold the field catches the song up over this many beats
  maxMarks: 8,                 // the most targets one hold can mark
  stepBeats: 0.5,              // the marked targets pop this far apart, in the order they were shot
  markStep: 0.5,               // each mark is worth this much more than the one before (x1, x1.5, x2, ...)
  roomMax: 2,                  // the room's own layers never run faster than this while the field catches up
  muffleHz: 700,               // the song under the hold: a low pass down to here (core/audio.js setMuffle)
});

/** The Rush buff: what starts it, how long it lasts, what it deals. */
export const RUSH = Object.freeze({
  hits: 12,                    // hits in a row (no press that hit nothing between them) that start it
  bars: 8,                     // it lasts this many bars, and never holds more than that
  hitBeats: 0.5,               // every hit adds this much
  missBars: 1,                 // a press that hits nothing takes this much away
  buffs: Object.freeze(['chain', 'pierce', 'stream']),   // dealt in turn, one per Rush
});
export const CHAIN = Object.freeze({ hops: 2, reachM: 1.6, hopS: 0.09 });   // a pop arcs to the nearest target within reach, twice at most
export const PIERCE = Object.freeze({ max: 4, coneK: 1.6 });                 // the shot pops everything along its line, a wider cone
export const STREAM = Object.freeze({ stepBeats: 0.5 });                     // a held trigger fires by itself this often, on the grid
export const PHRASE = Object.freeze({ points: 150, gapS: 8 });               // a bubble, a card and a word in a row; no two nearer than gapS
/**
 * Round 13 (pass 22, BLADE): the Laser, the right grip's power-up. Its own ring fills only from picture cards and
 * words the player shoots (on or off the beat); a full ring and a right grip squeeze draw the beam for `bars` bars,
 * ending on a beat. Cuts at most sweepBeats apart are one swing, and each cut of a swing scores sweepStep more than
 * the one before (x1, x1.5 ... up to the sweepMax-th cut). Laser cuts climb the multiplier and fill neither ring.
 */
export const LASER = Object.freeze({ chargeCuts: 10, bars: 4, sweepBeats: 0.5, sweepStep: 0.5, sweepMax: 8 });
/** A laser cut's place in its swing (0 the first) to its ladder multiplier: x1, x1.5, ... x4.5 at the eighth. */
export function sweepMul(i, L = LASER) { return 1 + L.sweepStep * Math.max(0, Math.min(L.sweepMax - 1, Math.floor(Number(i) || 0))); }

const clamp = (v, a, b) => (v < a ? a : v > b ? b : v);

/** How far the field has fallen behind the song u seconds into a hold. */
export function holdLag(u, S = STILL) {
  if (!(u > 0)) return 0;
  const k = 1 - S.rate, e = Math.max(1e-3, S.easeS);
  return u < e ? (k * u * u) / (2 * e) : k * (u - e / 2);
}

/**
 * When each of n marks pops after a hold that ended at `until`, beatS seconds a beat: S.stepBeats apart, in order,
 * the LAST on a beat. An odd count starts on `until` itself; an even one takes half a beat of breath first.
 */
export function releaseTimes(until, n, beatS, S = STILL) {
  const out = [];
  if (!(n > 0)) return out;
  const step = S.stepBeats * beatS;
  const last = until + Math.ceil((n - 1) * S.stepBeats - 1e-9) * beatS;
  for (let i = 0; i < n; i++) out.push(last - (n - 1 - i) * step);
  return out;
}

export function createFlow(cut, { beatCount, beatTime }) {
  const mult = cut.mult, still = cut.still, buff = cut.buff;
  const laser = cut.laser || { ready: false, charge: 0, on: false, since: 0, until: 0, left: 0 };   // round 13
  // round 13 (lane SCORE): the streak, every hit in a row whatever destroyed it
  const streak = cut.streak || (cut.streak = { n: 0 });
  const laserOn = () => !!(cut.laser && cut.laser.on);   // lane BLADE's piece, arriving at the merge
  let prog = 0;                // hits on the beat toward the next step
  let marks = [];              // this hold's marks: { type, id, hand, point, at, done }
  let cursor = 0;              // the next mark to pop
  let released = false;        // the hold ended and its marks are popping
  let peak = 0, catchEnd = 0;  // the lag at the hold's end, and when the field has caught up
  let kinds = [];              // the last hits' kinds, for the phrase
  let phraseT = -1e9;
  let turn = 0;                // which buff the next Rush deals
  let pin = null;              // a buff pinned by the knob
  const dev = { charge: false, step: 0, buff: null, laser: false, laserOn: false };

  const live = () => cut.flowOn && !cut.theater && !cut.recording && cut.phase === 'play';
  function beatS(t) {
    const g = cut.grid, c = beatCount(g, t);
    const a = c > 0 ? beatTime(g, c - 1) : null, b = beatTime(g, c);
    if (a != null && b != null && b > a) return b - a;
    return 60 / ((g && g.bpm) || 100);
  }
  const barS = (t) => ((cut.grid && cut.grid.beatsPerBar) || 4) * beatS(t);

  function tellMult(dir) {
    mult.x = buff.on ? MULT.top : mult.step;
    mult.k = mult.step >= MULT.top ? 1 : clamp(prog / MULT.perStep, 0, 1);
    cut.emit('mult', { step: mult.step, x: mult.x, dir });
  }
  function lower(dir) {
    prog = 0;
    if (mult.step > 1) { mult.step--; tellMult(dir); } else mult.k = 0;
  }

  function lagAt(t) {
    if (still.on) return holdLag(t - still.since);
    if (still.catching) {
      if (t >= catchEnd) return 0;
      const x = clamp((t - still.until) / Math.max(1e-3, catchEnd - still.until), 0, 1);
      return peak * (1 - x * x * (3 - 2 * x));
    }
    return 0;
  }
  function rateAt(t) {
    if (still.on) return 1 - (1 - STILL.rate) * clamp((t - still.since) / Math.max(1e-3, STILL.easeS), 0, 1);
    if (still.catching && t < catchEnd) {
      const span = Math.max(1e-3, catchEnd - still.until), x = clamp((t - still.until) / span, 0, 1);
      return 1 + (peak * 6 * x * (1 - x)) / span;
    }
    return 1;
  }

  function beginBuff(t, kind) {
    buff.on = true; buff.kind = kind || pin || RUSH.buffs[turn++ % RUSH.buffs.length];
    buff.since = t; buff.until = t + RUSH.bars * barS(t); buff.left = 1; buff.count = 0;
    cut.emit('buff', { on: true, kind: buff.kind, t, until: buff.until });
    tellMult('rush');
  }
  function endBuff(t) {
    if (!buff.on) return;
    buff.on = false; buff.kind = null; buff.left = 0; buff.count = 0;
    cut.emit('buff', { on: false, kind: null, t, until: t });
    tellMult('rush');
  }
  function cancelStill(t) {
    if (!still.on && !still.catching && !marks.length) return;
    still.on = false; still.catching = false; still.marks = 0; still.lag = 0; still.rate = 1; still.left = 0;
    marks = []; cursor = 0; released = false;
    cut.emit('still', { on: false, t, cancelled: true });
  }

  // round 13: the Laser
  const beatsPerBar = () => (cut.grid && cut.grid.beatsPerBar) || 4;
  function beginLaser(t, hand) {
    const g = cut.grid, n = LASER.bars * beatsPerBar();
    const until = beatTime(g, beatCount(g, t) + n);
    laser.ready = false; laser.charge = 0; laser.on = true;
    laser.since = t; laser.until = until != null && until > t ? until : t + (n + 0.5) * beatS(t);
    laser.left = n;
    cut.emit('lasercharge', { ready: false, t });
    cut.emit('laser', { on: true, t, since: t, until: laser.until, hand: hand || null, cancelled: false });
  }
  function endLaser(t, cancelled) {
    if (!laser.on) return;
    laser.on = false; laser.left = 0;
    cut.emit('laser', { on: false, t, since: laser.since, until: t, hand: null, cancelled: !!cancelled });
  }
  function clearLaser(t) {
    endLaser(t, true);
    const had = laser.ready || laser.charge > 0;
    laser.charge = 0; laser.ready = false;
    if (had) cut.emit('lasercharge', { ready: false, t });
  }

  function release(t) {
    const bs = beatS(still.until);
    still.on = false; still.catching = true; released = true; cursor = 0;
    peak = holdLag(still.until - still.since);
    catchEnd = still.until + STILL.catchBeats * bs;
    const times = releaseTimes(still.until, marks.length, bs);
    for (let i = 0; i < marks.length; i++) marks[i].at = times[i];
    cut.emit('release', {
      t: still.until, n: marks.length, catchEnd,
      last: marks.length ? times[times.length - 1] : still.until,
      marks: marks.map((m) => ({ type: m.type, id: m.id, at: m.at })),
    });
  }

  const flow = {
    /** A target was destroyed by the player (a shot, a mark's release, a chain, a pierce). */
    hit(kind, onBeat, e) {
      if (!live()) return;
      const t = cut.time();
      const was = streak.n; streak.n = was + 1;
      cut.emit('streak', { n: streak.n, dir: 'up', was });
      if (!buff.on) {
        prog += onBeat ? 1 : MULT.offBeat;
        let climbed = false;
        while (prog >= MULT.perStep - 1e-9 && mult.step < MULT.top) { prog -= MULT.perStep; mult.step++; climbed = true; }
        if (mult.step >= MULT.top) prog = 0;
        if (climbed) tellMult('up'); else mult.k = mult.step >= MULT.top ? 1 : clamp(prog / MULT.perStep, 0, 1);
      }
      const byStill = e && e.by === 'still';
      const byLaser = e && e.by === 'laser';   // round 13: a laser cut climbs the multiplier and nothing else
      if (!byStill && !byLaser && !still.on && !still.catching && !still.ready) {
        still.charge = Math.min(1, still.charge + (onBeat ? 1 : STILL.offBeat) / STILL.chargeHits);
        if (still.charge >= 1 - 1e-9) { still.charge = 1; still.ready = true; cut.emit('charge', { ready: true, t }); }
      }
      // round 13: picture cards and words the player shoots fill the laser's ring, on or off the beat
      if (!byLaser && (kind === 'cut' || kind === 'word') && !laser.on && !laser.ready) {
        laser.charge = Math.min(1, laser.charge + 1 / LASER.chargeCuts);
        if (laser.charge >= 1 - 1e-9) { laser.charge = 1; laser.ready = true; cut.emit('lasercharge', { ready: true, t }); }
      }
      if (byLaser) { /* counts toward no Rush and adds it no time */ }
      else if (buff.on) buff.until = Math.min(t + RUSH.bars * barS(t), buff.until + RUSH.hitBeats * beatS(t));
      else if (++buff.count >= RUSH.hits) beginBuff(t, null);
      kinds.push(kind); if (kinds.length > 3) kinds.shift();
      if (kinds.length === 3 && new Set(kinds).size === 3 && t - phraseT >= PHRASE.gapS) {
        phraseT = t; kinds = [];
        cut.emit('phrase', { t, point: e && e.point ? e.point : null, points: PHRASE.points * mult.x });
      }
    },
    /** A trigger press that hit nothing (never an automatic Stream shot, never one fired in a hold). */
    miss() {
      if (!live() || still.on) return;
      // round 13 (lane SCORE): the streak is lost outside a hold, outside a Rush and while no laser runs
      if (!buff.on && !laserOn() && streak.n > 0) { const was = streak.n; streak.n = 0; cut.emit('streak', { n: 0, dir: 'lost', was }); }
      if (laser.on) return;   // round 13 (lane BLADE): a missed press costs nothing while the laser runs
      if (buff.on) { buff.until -= RUSH.missBars * barS(cut.time()); return; }
      buff.count = 0;
      lower('down');
    },
    /** A bubble nobody shot went off at the edge. Nothing in a hold, in a catch-up or in a Rush. */
    edge() {
      if (!live() || still.on || still.catching || buff.on || laser.on) return;
      lower('down');
    },

    stillStart(hand) {
      if (!live() || !still.ready || still.on || still.catching) return false;
      const t = cut.time(), g = cut.grid;
      const until = beatTime(g, beatCount(g, t) + STILL.beats);
      still.ready = false; still.charge = 0; still.on = true;
      still.since = t; still.until = until != null && until > t ? until : t + (STILL.beats + 0.5) * beatS(t);
      still.marks = 0; still.left = STILL.beats; marks = []; cursor = 0; released = false;
      cut.emit('charge', { ready: false, t });
      cut.emit('still', { on: true, t, since: t, until: still.until, hand: hand || null, beats: STILL.beats });
      return true;
    },
    /** Round 13: the play lane, on a right grip squeeze (the flat page: F). True when the laser began. */
    laserStart(hand) {
      if (!live() || !laser.ready || laser.on) return false;
      beginLaser(cut.time(), hand);
      return true;
    },
    mark(m) {
      if (!still.on || !m || m.id == null || marks.length >= STILL.maxMarks) return false;
      const type = String(m.type), id = String(m.id);
      if (marks.some((k) => k.type === type && k.id === id)) return false;
      const p = m.point || {};
      marks.push({ type, id, hand: m.hand || null, point: { x: +p.x || 0, y: +p.y || 0, z: +p.z || 0 }, at: 0, done: false });
      still.marks = marks.length;
      cut.emit('mark', { i: marks.length - 1, n: marks.length, type, id, hand: m.hand || null, point: marks[marks.length - 1].point, t: cut.time() });
      return true;
    },
    marked(type, id) {
      const a = String(type), b = String(id);
      for (let i = 0; i < marks.length; i++) if (!marks[i].done && marks[i].type === a && marks[i].id === b) return true;
      return false;
    },
    fieldTime(t) { return t - lagAt(t); },

    tick(t) {
      if (!cut.flowOn || cut.theater || cut.recording) { if (still.on || still.catching || buff.on || laser.on) { cancelStill(t); endBuff(t); endLaser(t, true); } return; }
      if (cut.phase !== 'play') {
        if (cut.phase === 'done' || cut.phase === 'idle' || cut.phase === 'pick') { cancelStill(t); endBuff(t); endLaser(t, true); }
        return;
      }
      if ((dev.laser || dev.laserOn) && !laser.ready && !laser.on) { laser.charge = 1; laser.ready = true; cut.emit('lasercharge', { ready: true, t }); }
      if (dev.laserOn && laser.ready && !laser.on) beginLaser(t, 'right');
      if (laser.on) {
        laser.left = clamp((laser.until - t) / beatS(t), 0, LASER.bars * beatsPerBar());
        if (t >= laser.until) endLaser(t, false);
      }
      if (dev.charge && !still.ready && !still.on && !still.catching) { still.charge = 1; still.ready = true; cut.emit('charge', { ready: true, t }); }
      if (dev.step && mult.step !== dev.step && !buff.on) { mult.step = dev.step; prog = 0; tellMult('up'); }
      if (dev.buff && !buff.on) beginBuff(t, dev.buff);
      if (still.on && t >= still.until) release(t);
      if (released) {
        while (cursor < marks.length && marks[cursor].at <= t) {
          const m = marks[cursor], i = cursor++;
          m.done = true;
          cut.emit('markpop', { i, n: marks.length, type: m.type, id: m.id, hand: m.hand, point: m.point, t: m.at, last: i === marks.length - 1, mul: 1 + STILL.markStep * i });
        }
        if (cursor >= marks.length && t >= catchEnd) {
          released = false; still.catching = false; marks = []; cursor = 0; still.marks = 0;
          cut.emit('still', { on: false, t });
        }
      }
      still.lag = lagAt(t); still.rate = rateAt(t);
      still.left = still.on ? clamp((still.until - t) / beatS(t), 0, STILL.beats) : 0;
      if (buff.on) {
        buff.left = clamp((buff.until - t) / (RUSH.bars * barS(t)), 0, 1);
        if (t >= buff.until) endBuff(t);
      }
    },
    /** A seek or a jump: a hold cannot survive it, and a Rush never lasts longer than its bars from here. */
    jump(t) {
      cancelStill(t);
      endLaser(t, true);   // round 13: a seek cuts the laser short; its ring was spent at the squeeze
      if (buff.on) buff.until = Math.min(buff.until, t + RUSH.bars * barS(t));
    },
    /** A fresh run. */
    reset() {
      const t = cut.time();
      cancelStill(t); endBuff(t); clearLaser(t);
      prog = 0; kinds = []; phraseT = -1e9; buff.count = 0; streak.n = 0;
      const had = still.ready || still.charge > 0;
      still.charge = 0; still.ready = false;
      if (had) cut.emit('charge', { ready: false, t });
      mult.step = 1; tellMult('reset');
    },
    pin(kind) { pin = RUSH.buffs.includes(kind) ? kind : null; },
    dev(o) {
      dev.charge = !!(o && o.charge);
      dev.step = o && o.step ? clamp(Math.floor(Number(o.step) || 0), 1, MULT.top) : 0;
      dev.buff = o && RUSH.buffs.includes(o.buff) ? o.buff : null;
      dev.laser = !!(o && o.laser); dev.laserOn = !!(o && o.laseron);   // round 13: flowdev=laser (ring full), laseron (held on)
    },
  };
  return flow;
}
