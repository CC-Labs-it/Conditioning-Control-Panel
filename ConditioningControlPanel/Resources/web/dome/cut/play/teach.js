/* ============================================================================
 * dome/cut/play/teach.js - the game teaches pass 20 itself (pass 21, lane
 * TEACH): four small prompts at the hand, words in the play lane's text layer.
 *
 * The owner, after his first headset try of pass 20: "i got no idea what to do
 * - i am not reading your tutorial here, needs to be put inside the game and
 * made easy and intuitive". So the Stillness, the charge ring and the Rush's
 * buffs are taught at the moment each becomes possible, and each prompt is gone
 * for good once the player has shown he knows it:
 *   1 ready  the charge is full and no hold runs (until 3 holds were started)
 *   2 hold   in a hold, for the first 3 holds
 *   3 buff   a Rush begins, under the buff's name, the first 2 times each buff
 *            is dealt (counted when shown), about 4 s
 *   4 ring   the charge ring starts to fill, the first 2 times (counted when
 *            shown), about 4 s
 * Only one shows at a time, in the order of importance 2, 1, 3, 4. A prompt
 * never stops the level and never follows the head: it sits at the hand. It
 * rises and falls over TEACH.inS / TEACH.outS (at least 0.3 s), and a change of
 * words happens only once the old words have faded out.
 *
 * The counts are kept on the device in one localStorage key (TEACH.key), read
 * and written inside try/catch, so a browser with storage off still plays (the
 * counts then live for the page only). Knobs: teach=off shows no prompt and
 * touches no count; teach=reset forgets the counts at load. No prompt in a
 * theater mode, in a take, with flow=off, outside play, or for the ghost
 * (auto=1, a probe aid that is not the player).
 *
 * The rules (createTeach) are pure: no three.js, no DOM. drawTeach lays the
 * words out on the text layer (text.js), whose atlas holds every word below
 * (TEACH_WORDS), so a prompt costs no draw of its own: at most the text layer's
 * one draw while it shows, none at rest.
 * ==========================================================================*/

export const TEACH = Object.freeze({
  key: 'deepcut.teach.v1',
  readyHolds: 3,        // prompt 1 shows until this many holds were started
  holdShows: 3,         // prompt 2 shows in the first this many holds
  buffShows: 2,         // prompt 3 shows the first this many times each buff is dealt
  ringShows: 2,         // prompt 4 shows the first this many times the ring starts to fill
  buffS: 4,             // prompt 3 lasts this long (s, fade out included)
  ringS: 4,             // prompt 4 likewise
  waitS: 3,             // a timed prompt kept from showing by a more important one this long in all is dropped
  inS: 0.35,            // rises over this long (s)
  outS: 0.35,           // falls over this long (s)
  h: 0.015,             // a line's height at the hand, metres (the buff's name is 0.018)
  upM: 0.042,           // the line's middle sits this far above the hand
  lineGap: 1.22,        // two lines are this many heights apart
  spaceK: 0.24,         // the space between words, in heights
  flatH: 0.026,         // the flat page: the line's height by the pointer's ring (0.6 m out)
  flatDownM: 0.034,     // ...this far under the ring
  alpha: 0.92,
});

/** The words of each prompt, as lines (the owner reads them at the hand; lowercase like the pause cards' rules). */
export const TEACH_LINES = Object.freeze({
  ready: Object.freeze(['squeeze the left grip to stop time']),   // pass 22: the right grip is the laser's
  readyFlat: Object.freeze(['press Space to stop time']),
  hold: Object.freeze(['shoot targets to mark them, the marked targets', 'pop together when time starts again']),
  chain: Object.freeze(['a popped target pops the nearest target too']),
  pierce: Object.freeze(['one shot pops every target on its line']),
  stream: Object.freeze(['hold the trigger to keep shooting on the beat']),
  ring: Object.freeze(['shots on the beat fill this ring']),
  // pass 22 (BLADE): the laser, at the right hand
  laserReady: Object.freeze(['squeeze the right grip to draw the laser']),
  laserReadyFlat: Object.freeze(['press F to draw the laser']),
  laser: Object.freeze(['swing the laser through pictures and bubbles']),
  laserRing: Object.freeze(['picture cards you shoot fill this ring']),
});

/** Every word the prompts use, once each, for the text layer's atlas. */
export const TEACH_WORDS = Object.freeze([...new Set(Object.values(TEACH_LINES).flatMap((ls) => ls.flatMap((l) => l.split(' '))))]);

/** The lines split into words once, so drawing allocates nothing. */
const SPLIT = Object.freeze(Object.fromEntries(Object.entries(TEACH_LINES).map(([k, ls]) => [k, Object.freeze(ls.map((l) => Object.freeze(l.split(' '))))])));
export function teachWordsOf(id) { return SPLIT[id] || null; }

/** The knob teach= read from the page's search params: 'off', 'reset' or 'on'. */
export function teachKnob(params) {
  const v = params && typeof params.get === 'function' ? String(params.get('teach') || '').toLowerCase() : '';
  return v === 'off' || v === 'reset' ? v : 'on';
}

/** The device's storage, or null: reaching localStorage may itself throw (storage off, a sandboxed frame). */
export function deviceStore() {
  try { const s = globalThis.localStorage; return s && typeof s.getItem === 'function' ? s : null; } catch (e) { return null; }
}

const BUFFS = ['chain', 'pierce', 'stream'];
const fresh = () => ({ holds: 0, ring: 0, buff: { chain: 0, pierce: 0, stream: 0 }, lasers: 0, laserRing: 0 });
const whole = (v) => (Number.isFinite(Number(v)) && Number(v) > 0 ? Math.floor(Number(v)) : 0);

/** The counts from a stored string (anything unreadable is a fresh start). */
export function readCounts(raw) {
  const c = fresh();
  if (!raw) return c;
  try {
    const o = JSON.parse(raw);
    if (!o || typeof o !== 'object') return c;
    c.holds = whole(o.holds); c.ring = whole(o.ring); c.lasers = whole(o.lasers); c.laserRing = whole(o.laserRing);
    for (const k of BUFFS) c.buff[k] = whole(o.buff && o.buff[k]);
  } catch (e) { /* a fresh start */ }
  return c;
}

/** Whether prompts may show at all now: play, the rules on, not theater, not a take, not the ghost. */
export function teachAllowed(cut, auto = false) {
  return !!(cut && !auto && cut.flowOn && !cut.theater && !cut.recording && cut.phase === 'play');
}

/**
 * createTeach({ mode, store }) -> { counts, onStill(e), onBuff(e), step(dt, view), shown, alpha, stats() }
 * mode: 'on' | 'off' | 'reset' (teachKnob). store: { getItem, setItem, removeItem } or null.
 * view each frame: { allowed, ready, on, charge, flat } (cut.still read by the play lane).
 * After step, `shown` is the prompt drawn now ('ready' | 'readyFlat' | 'hold' | 'chain' | 'pierce' | 'stream' | 'ring' | null)
 * and `alpha` its strength 0..1.
 */
export function createTeach({ mode = 'on', store = null } = {}) {
  const off = mode === 'off';
  let counts = fresh();
  let writes = 0, failed = 0;
  if (!off && store) {
    if (mode === 'reset') { try { store.removeItem(TEACH.key); } catch (e) { failed++; } }
    else { try { counts = readCounts(store.getItem(TEACH.key)); } catch (e) { failed++; } }
  }
  function save() {
    if (off || !store) return;
    try { store.setItem(TEACH.key, JSON.stringify(counts)); writes++; } catch (e) { failed++; }
  }
  // the timed prompts waiting or showing: { id, age (shown), wait (since asked) }
  const buffP = { id: null, age: 0, wait: 0, life: TEACH.buffS, counted: false };
  const ringP = { id: null, age: 0, wait: 0, life: TEACH.ringS, counted: false };
  const laserRingP = { id: null, age: 0, wait: 0, life: TEACH.ringS, counted: false };   // pass 22 (BLADE)
  let laserShow = false;     // this laser is one of the first TEACH.holdShows
  let lastLaserCharge = -1;
  let holdShow = false;      // this hold is one of the first TEACH.holdShows
  let lastCharge = -1;
  let cur = null, alpha = 0;
  const seen = { ready: 0, readyFlat: 0, hold: 0, chain: 0, pierce: 0, stream: 0, ring: 0, laserReady: 0, laserReadyFlat: 0, laser: 0, laserRing: 0 };
  /** Pass 22 (BLADE): the laser began or ended ('laser' { on }). */
  function onLaser(e) {
    if (off || !e) return;
    if (e.on) { counts.lasers++; laserShow = counts.lasers <= TEACH.holdShows; save(); } else laserShow = false;
  }

  function onStill(e) {
    if (off || !e) return;
    if (e.on) {
      counts.holds++;
      holdShow = counts.holds <= TEACH.holdShows;
      save();
    } else holdShow = false;
  }
  // a timed prompt is counted when its words first show, not when it is asked for: one put aside by a more important
  // prompt until it went stale was never seen, so it is still owed
  function onBuff(e) {
    if (off || !e || !e.on || !BUFFS.includes(e.kind)) return;
    if (counts.buff[e.kind] >= TEACH.buffShows) return;
    buffP.id = e.kind; buffP.age = 0; buffP.wait = 0; buffP.counted = false;
  }
  function countShown(id) {
    if (buffP.id === id && !buffP.counted && BUFFS.includes(id)) { buffP.counted = true; counts.buff[id]++; save(); }
    else if (id === 'ring' && ringP.id && !ringP.counted) { ringP.counted = true; counts.ring++; save(); }
    else if (id === 'laserRing' && laserRingP.id && !laserRingP.counted) { laserRingP.counted = true; counts.laserRing++; save(); }
  }
  /** What wants to show now, in the order of importance 2, 1, 3, 4. */
  function want(v) {
    if (off || !v || !v.allowed) return null;
    if (v.on && holdShow) return 'hold';
    if (v.ready && !v.on && counts.holds < TEACH.readyHolds) return v.flat ? 'readyFlat' : 'ready';
    if (buffP.id && buffP.age < buffP.life - TEACH.outS) return buffP.id;
    if (ringP.id && ringP.age < ringP.life - TEACH.outS) return 'ring';
    // pass 22 (BLADE): the laser's prompts, after the Stillness's
    if (v.laserOn && laserShow) return 'laser';
    if (v.laserReady && !v.laserOn && counts.lasers < TEACH.readyHolds) return v.flat ? 'laserReadyFlat' : 'laserReady';
    if (laserRingP.id && laserRingP.age < laserRingP.life - TEACH.outS) return 'laserRing';
    return null;
  }
  function step(dt, v) {
    const d = Math.max(0, Number(dt) || 0);
    if (off) { cur = null; alpha = 0; return null; }
    const allowed = !!(v && v.allowed);
    if (!allowed) { holdShow = holdShow && !!(v && v.on); buffP.id = null; ringP.id = null; }
    // the ring starts to fill: above nothing and below ready, from nothing
    const ch = allowed ? Number(v.charge) || 0 : 0;
    if (allowed && lastCharge <= 0 && ch > 0 && !v.ready && !v.on && counts.ring < TEACH.ringShows) {
      ringP.id = 'ring'; ringP.age = 0; ringP.wait = 0; ringP.counted = false;
    }
    lastCharge = allowed ? ch : -1;
    const lch = allowed ? Number(v.laserCharge) || 0 : 0;   // pass 22 (BLADE): the laser's ring starts to fill
    if (allowed && lastLaserCharge <= 0 && lch > 0 && !v.laserReady && !v.laserOn && counts.laserRing < TEACH.ringShows) {
      laserRingP.id = 'laserRing'; laserRingP.age = 0; laserRingP.wait = 0; laserRingP.counted = false;
    }
    lastLaserCharge = allowed ? lch : -1;
    if (!allowed) { laserRingP.id = null; laserShow = laserShow && !!(v && v.laserOn); }
    const w = want(v);
    // the timed prompts: age while shown, wait while asked; dropped when over or kept waiting too long
    for (const p of [buffP, ringP, laserRingP]) {
      if (!p.id) continue;
      p.wait += d;
      const mine = p === buffP ? p.id : p === ringP ? 'ring' : 'laserRing';
      if (cur === mine && alpha > 0) p.age += d;
      // kept from showing (waiting, or put aside by a more important prompt) longer than waitS: stale, dropped
      if (p.age >= p.life || p.wait - p.age > TEACH.waitS) p.id = null;
    }
    // one slot: the old words fall out before the new ones rise
    if (cur !== w) {
      alpha = Math.max(0, alpha - d / TEACH.outS);
      if (alpha <= 0) { cur = w; if (w) { seen[w]++; countShown(w); } }
    } else if (cur) alpha = Math.min(1, alpha + d / TEACH.inS);
    if (!cur) alpha = 0;
    return cur;
  }
  return {
    get counts() { return counts; },
    get shown() { return alpha > 0 ? cur : null; },
    get alpha() { return alpha; },
    get mode() { return mode; },
    onStill, onBuff, onLaser, step,
    stats: () => ({ mode, shown: alpha > 0 ? cur : null, alpha: Math.round(alpha * 1000) / 1000, counts: { holds: counts.holds, ring: counts.ring, buff: { ...counts.buff }, lasers: counts.lasers, laserRing: counts.laserRing },
      seen: { ...seen }, writes, failed, stored: !!store }),
  };
}

/** The eased strength (smoothstep), so the words ease in and out. */
const ease = (v) => { const x = v < 0 ? 0 : v > 1 ? 1 : v; return x * x * (3 - 2 * x); };

const _one = [''];
/**
 * The prompt's words on the text layer (text.js): centred on p, turned to the eye, at height h (metres), each line
 * centred, two lines stacked downward from p. colour 0..255. Answers the lines drawn.
 */
export function drawTeach(text, id, alpha, p, eye, colour, h = TEACH.h) {
  const lines = teachWordsOf(id);
  if (!lines || !p || !text || !(alpha > 0.004)) return 0;
  let qx = eye.z - p.z, qz = -(eye.x - p.x);
  const L = Math.hypot(qx, qz) || 1; qx /= L; qz /= L;
  const a = ease(alpha) * TEACH.alpha, r = colour[0] / 255, g = colour[1] / 255, b = colour[2] / 255;
  const gap = h * TEACH.spaceK, step = h * TEACH.lineGap;
  const top = p.y + (lines.length - 1) * step / 2;
  for (let li = 0; li < lines.length; li++) {
    const ws = lines[li];
    let W = gap * (ws.length - 1);
    for (let i = 0; i < ws.length; i++) { _one[0] = ws[i]; W += text.widthOf(_one, 1, h); }
    let o = -W / 2;
    const y = top - li * step;
    for (let i = 0; i < ws.length; i++) {
      _one[0] = ws[i];
      const w = text.widthOf(_one, 1, h);
      const m = o + w / 2;
      text.glyph(ws[i], p.x + qx * m, y, p.z + qz * m, h, r, g, b, a);
      o += w + gap;
    }
  }
  return lines.length;
}
