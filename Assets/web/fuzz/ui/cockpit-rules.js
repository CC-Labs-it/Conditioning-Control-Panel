/* ui/cockpit-rules.js - the phone cockpit's rules with no page (2026-11-29, handoff-1129/tc-phone-cockpit/BRIEF.md).
 * The layout table of the approved mockup in a 428 x 781 reference screen, scaled to the real one; where a prop fits
 * whole; which slot a newcomer takes and who docks to make room (six interactive things at most); the timed toy's view;
 * the queue of opened toys (one at a time, the others wait their turn). ui/cockpit.js does the page side. */

export const REF = Object.freeze({ W: 428, H: 781 });
/** Six interactive things on screen at most: alive props and skill toys. Tags and passive things do not count. */
export const LIMIT = 6;
/** A timed toy opened by itself folds back after this long untouched. */
export const FOLD_MS = 8000;
/** Feedback round 1, item 8: a toy whose open play runs longer than FOLD_MS folds later. The Toy Box's phone window is
 *  BOX_WINDOW + PHONE_WINDOW_PLUS (13.5 s, a Big Box 16.35 s), so it waits 18 s; when its window runs out it closes and
 *  folds through its own play anyway. Pure. */
export const FOLD_MS_BY = Object.freeze({ toy_box: 18000 });
export const foldMsFor = (id) => FOLD_MS_BY[id] ?? FOLD_MS;
/** A breath between one opened toy folding and the next opening. */
export const OPEN_BREATH_MS = 700;
/** The tag is a 40 px circle whatever the screen. */
export const TAG = 40;
/** A timed toy opened on the glass, or a skill toy grown, without its own grown size (reference px). */
export const OPEN_BOX = Object.freeze({ w: 230, h: 254 });
/** Feedback round 1, item 9 (owner: "make on phone the default size of the toybox bigger"): the Toy Box opens in a bigger
 *  box (reference px), so its size is set by the room: the screen less 16 px a side, and the band between the deck and
 *  the main button (openBand). The learned smaller draw (awayScale) and the clamp above the button still apply. */
export const TOY_BOX_OPEN = Object.freeze({ w: 400, h: 400 });

const r = (x, y, w, h) => Object.freeze([x, y, w, h]);
/** The mockup's table (BRIEF.md "Layout"), reference px [x, y, w, h]. Round five (2026-11-29, BRIEF.md "Layout after
 *  round five"): the power-up strip `ups` takes the first row under the counter, the second banner moves under it, and
 *  the two rows of slots and the popup spot give up its 58 px evenly; the main button zone and the tag homes stay. */
export const LAYOUT = Object.freeze({
  ctl: r(12, 11, 404, 44),
  counter: r(12, 65, 404, 56),
  ups: r(12, 131, 404, 48),
  ban2: r(54, 189, 320, 50),
  L1: r(12, 249, 124, 116),
  L2: r(12, 375, 124, 84),
  C1: r(146, 249, 136, 90),
  pop: r(146, 349, 136, 110),
  R1: r(292, 249, 124, 101),
  R2: r(292, 360, 124, 99),
  BL: r(12, 469, 100, 96),
  BR1: r(316, 469, 100, 52),
  BR2: r(316, 531, 100, 78),
  main: r(120, 469, 188, 190),
  ban1: r(54, 669, 320, 50),
  strip: r(0, 729, 428, 52),
});
/** The round four table's rows that moved (BRIEF.md "Layout"), kept for the record and the tests that compare. */
export const LAYOUT_R4 = Object.freeze({
  ban2: r(54, 131, 320, 50), L1: r(12, 191, 124, 150), L2: r(12, 351, 124, 108), C1: r(146, 191, 136, 116),
  pop: r(146, 317, 136, 142), R1: r(292, 191, 124, 130), R2: r(292, 331, 124, 128),
});
/** The power-up strip holds at most this many entries, each a tap target of at least UPS_MIN px. */
export const UPS_MAX = 5;
export const UPS_MIN = 44;
/** Tag homes: the centres of five 40 px circles (the table gives their top-left corners). */
export const TAG_HOMES = Object.freeze([[16, 573], [62, 573], [39, 619], [324, 619], [370, 619]].map(([x, y]) => Object.freeze([x + 20, y + 20])));
/** The prop slots in the order a newcomer fills them, then the small slot, then the passive spots. */
export const PROP_SLOTS = Object.freeze(['L1', 'C1', 'R1', 'R2', 'L2']);
export const SMALL_SLOT = 'BL';
export const PASSIVE_SPOTS = Object.freeze(['BR1', 'BR2']);
/** The top slots that grow upward into the second banner's room when that banner is not shown. */
const TOP_SLOTS = ['L1', 'C1', 'R1'];

export const KINDS = Object.freeze(['alive', 'timed', 'skill', 'passive']);
/** The kind of an object from its descriptor: none (or an odd one) is an alive prop. */
export const kindOf = (phone) => (phone && KINDS.includes(phone.kind) ? phone.kind : 'alive');
/** It counts toward the six: everything but passive things, and only while it is a prop or a small or grown skill toy. */
export const counts = (kind, state) => kind !== 'passive' && (state === 'prop' || state === 'small' || state === 'grown' || state === 'big' || state === 'free');

/** The layout for a W x H viewport. inset = safe areas { top, bottom, left, right }. secondBanner: the top banner shows,
 *  so the top slots start under it; without it they start at y 189, under the power-up strip, and grow. hud: the real bottom of the counter block
 *  (CSS px); when it reaches lower than the table's, the top banner starts 10 px under it and the two rows of slots and
 *  the popup spot share the loss (the band down to the main button is squeezed evenly, never one row crushed). Answers
 *  rects { x, y, w, h } in CSS px, tag centres, and the scale. */
export function layoutFor({ W = REF.W, H = REF.H, inset = {}, secondBanner = false, hud = 0 } = {}) {
  const t = inset.top || 0, b = inset.bottom || 0, l = inset.left || 0, rt = inset.right || 0;
  const sx = Math.max(0.5, (W - l - rt) / REF.W), sy = Math.max(0.5, (H - t - b) / REF.H);
  const box = ([x, y, w, h]) => ({ x: Math.round(l + x * sx), y: Math.round(t + y * sy), w: Math.round(w * sx), h: Math.round(h * sy) });
  const out = { sx, sy, rects: {}, tags: [] };
  for (const [k, v] of Object.entries(LAYOUT)) {
    let [x, y, w, h] = v;
    if (!secondBanner && TOP_SLOTS.includes(k)) { y -= 60; h += 60; }
    out.rects[k] = box([x, y, w, h]);
  }
  // round five: the power-up strip keeps its tap height on a short screen, and a tall counter block pushes it first
  out.rects.ups = { ...out.rects.ups, h: Math.max(UPS_MIN + 2, out.rects.ups.h) };
  const push = Math.max(0, Math.round(hud + 10 - out.rects.ups.y));
  if (push) {
    const gap = Math.round(10 * sy), end = out.rects.main.y - gap;
    let y0 = out.rects.L1.y, n0 = y0 + push;
    out.rects.ups = { ...out.rects.ups, y: out.rects.ups.y + push };
    out.rects.ban2 = { ...out.rects.ban2, y: out.rects.ban2.y + push };
    const f = Math.max(0.3, (end - n0) / Math.max(1, end - y0));
    for (const k of [...TOP_SLOTS, 'L2', 'R2', 'pop']) {
      const r0 = out.rects[k];
      const y = Math.round(n0 + (r0.y - y0) * f), b = Math.round(n0 + (r0.y + r0.h - y0) * f);
      out.rects[k] = { ...r0, y, h: Math.max(30, b - y) };
    }
  }
  // the strip sits on the safe area's edge: its own height stays 52 plus the inset under it
  out.rects.strip = { x: 0, y: Math.round(H - b - 52), w: W, h: 52 + b };
  out.tags = TAG_HOMES.map(([x, y]) => ({ x: Math.round(l + x * sx - TAG / 2), y: Math.round(t + y * sy - TAG / 2), w: TAG, h: TAG }));
  return out;
}

/** A spare tag home past the five: along the row above the strip, from the left, never over the main button. */
export function tagHome(i, lay) {
  if (i < lay.tags.length) return lay.tags[i];
  const main = lay.rects.main, strip = lay.rects.strip;
  const y = strip.y - TAG - 8, k = i - lay.tags.length;
  const xs = [];
  for (let x = 12; x + TAG <= main.x - 4; x += TAG + 6) xs.push(x);
  for (let x = main.x + main.w + 4; x + TAG <= lay.rects.strip.w - 12; x += TAG + 6) xs.push(x);
  const x = xs.length ? xs[k % xs.length] : 12;
  return { x, y: y - Math.floor(k / Math.max(1, xs.length)) * (TAG + 6), w: TAG, h: TAG };
}

/** Fit a whole prop of natural size natW x natH into a rect: scaled to fit (never cropped), centred. minW: grow to it
 *  when the rect is wide enough and the height still fits, so its control stays a 44 px target. */
export function fitWhole(rect, natW, natH, { minW = 0, grow = 2.5 } = {}) {
  if (!(natW > 0)) return { x: rect.x, y: rect.y, w: rect.w, h: rect.h, k: 1 };
  let k = Math.min(grow, rect.w / natW, natH > 0 ? rect.h / natH : grow);
  if (minW > 0 && natW * k < minW && minW <= rect.w && (!(natH > 0) || (minW / natW) * natH <= rect.h)) k = minW / natW;
  const w = natW * k, h = natH > 0 ? natH * k : 0;
  return { x: Math.round(rect.x + (rect.w - w) / 2), y: Math.round(rect.y + (h ? (rect.h - h) / 2 : 0)), w: Math.round(w), h: Math.round(h), k };
}

/** The best free slot for a kind. free = set of free slot keys; rects = the layout's rects; aspect = width / height
 *  of the whole prop (0 = unknown). Passive: its spots, then any prop slot from the end. Skill: the small slot first.
 *  Alive and timed: the prop slot where it shows biggest, then the small slot. Null when none fits. */
export function pickSlot(kind, free, { rects = layoutFor().rects, aspect = 0 } = {}) {
  const has = (k) => free.has(k);
  if (kind === 'passive') return PASSIVE_SPOTS.find(has) || [...PROP_SLOTS].reverse().find(has) || null;
  if (kind === 'skill') return has(SMALL_SLOT) ? SMALL_SLOT : PROP_SLOTS.find(has) || null;
  const open = PROP_SLOTS.filter(has);
  if (!open.length) return has(SMALL_SLOT) ? SMALL_SLOT : null;
  if (!(aspect > 0)) return open[0];
  const area = (k) => { const f = fitWhole(rects[k], aspect * 100, 100); return f.w * f.h; };
  return open.reduce((best, k) => (area(k) > area(best) + 1 ? k : best), open[0]);
}

/** The approved mockup's homes (review4.png, owner 2026-11-29), by owner id: a named toy always comes back to its slot,
 *  and a slot whose toy is not owned is free for the next object. A role is set in a descriptor (`phone.role`). */
export const HOMES = Object.freeze({ lofi_radio: 'L1', mini_race: 'R1', mini_breakout: 'R2', mini_deep: 'BL' });
export const ROLE_HOMES = Object.freeze({ podcast: 'BR1' });
/** Picture frames: three on screen at most, in these slots; further frames start in the strip. */
export const FRAME_SLOTS = Object.freeze(['L2', 'C1', 'BR2']);
/** The five tag homes in this order; any other timed toy takes the spare homes after them. */
export const TAG_ORDER = Object.freeze(['mini_slots', 'dispenser', 'toy_box', 'wheel', 'boxes']);
export const homeOf = ({ owner = '', role = '' } = {}) => HOMES[owner] || ROLE_HOMES[role] || null;

/** Room for a newcomer. items: what is on screen [{ id, kind, state, slot, touched, home, role }]; newcomer
 *  { id, kind, aspect, owner, role }; force: the player asked for it (its pill), so someone docks to make room; a fresh
 *  purchase without room waits in the strip instead. Answers { slot, dock: [ids] } or { strip: true }.
 *  A named toy takes its home, docking whoever borrowed it. A frame takes a frame slot. Any other passive thing starts
 *  in the strip (its pill brings it out). An alive or skill thing takes a free slot, else pushes a frame to the strip.
 *  The six limit docks the least recently touched interactive thing. A tag takes no slot. */
export function admit(items, newcomer, { slots = [...PROP_SLOTS, SMALL_SLOT, ...PASSIVE_SPOTS], rects, force = false, limit = LIMIT } = {}) {
  const kind = newcomer.kind || 'alive';
  const taken = new Set(items.filter((i) => i.slot).map((i) => i.slot));
  const free = new Set(slots.filter((k) => !taken.has(k)));
  const dock = [];
  const lru = (list) => list.slice().sort((a, b) => (a.touched || 0) - (b.touched || 0))[0];
  const home = homeOf(newcomer);
  if (home && slots.includes(home)) {
    const at = items.find((i) => i.slot === home);
    if (!at) return { slot: home, dock };
    if (at.home !== home) {
      // a borrower gives the slot back; an interactive newcomer still minds the six
      if (kind !== 'passive' && !counts(at.kind, at.state) && items.filter((i) => counts(i.kind, i.state)).length >= limit) {
        if (!force) return { strip: true };
        const old = lru(items.filter((i) => counts(i.kind, i.state))); dock.push(old.id);
      }
      return { slot: home, dock: [...dock, at.id] };
    }
    // its home holds its twin (a second podcast): it is any other thing of its kind from here on
  }
  if (newcomer.role === 'frame') {
    const f = FRAME_SLOTS.find((k) => free.has(k) && slots.includes(k));
    if (f) return { slot: f, dock };
    if (!force) return { strip: true, dock: [] };
    const pool = items.filter((i) => i.role === 'frame' && FRAME_SLOTS.includes(i.slot));
    if (!pool.length) return { strip: true, dock: [] };
    const p = lru(pool); return { slot: p.slot, dock: [p.id] };
  }
  if (kind === 'passive' && !force) return { strip: true, dock: [] };
  if (kind !== 'passive') {
    // named homes stay free for their toys; an unnamed thing borrows one only when nothing else is left
    const own = new Set(Object.values(HOMES));
    const spare = [...PROP_SLOTS, SMALL_SLOT].filter((k) => free.has(k) && !own.has(k));
    if (spare.length && items.filter((i) => counts(i.kind, i.state)).length < limit) {
      const pick = pickSlot(kind, new Set(spare), { rects, aspect: newcomer.aspect || 0 });
      if (pick) return { slot: pick, dock };
    }
    const frames = items.filter((i) => i.role === 'frame' && PROP_SLOTS.includes(i.slot));
    if (!free.size || ![...PROP_SLOTS, SMALL_SLOT].some((k) => free.has(k))) {
      if (frames.length && items.filter((i) => counts(i.kind, i.state)).length < limit) { const p = lru(frames); return { slot: p.slot, dock: [p.id] }; }
    }
  }
  const live = items.filter((i) => counts(i.kind, i.state));
  const interactive = kind !== 'passive';
  if (interactive && live.length >= limit) {
    if (!force) return { strip: true };
    const old = lru(live); dock.push(old.id); if (old.slot) free.add(old.slot);
  }
  let slot = pickSlot(kind, free, { rects, aspect: newcomer.aspect || 0 });
  if (!slot && interactive) {
    // passive things in a prop slot are the first to give it up
    const pass = items.filter((i) => i.kind === 'passive' && i.slot && PROP_SLOTS.includes(i.slot) && !dock.includes(i.id));
    if (pass.length) { const p = lru(pass); dock.push(p.id); free.add(p.slot); slot = pickSlot(kind, free, { rects, aspect: newcomer.aspect || 0 }); }
  }
  if (!slot && force) {
    const pool = items.filter((i) => i.slot && !dock.includes(i.id) && (kind === 'passive' ? i.kind === 'passive' : counts(i.kind, i.state)));
    if (pool.length) { const p = lru(pool); dock.push(p.id); free.add(p.slot); slot = pickSlot(kind, free, { rects, aspect: newcomer.aspect || 0 }); }
  }
  if (!slot) return { strip: true, dock: [] };
  return { slot, dock };
}

/** What a timed toy shows. headsUp off: a whole prop like any other. On: a tag while recharging, opened on the glass. */
export const timedView = ({ headsUp = true, open = false } = {}) => (!headsUp ? 'prop' : open ? 'open' : 'tag');
/** What a skill toy shows. */
export const skillView = ({ grown = false } = {}) => (grown ? 'grown' : 'small');

/** The queue of opened toys: one opened at a time, the others wait their turn in order.
 *  auto: "Opens by itself" (a ready toy joins the line on its own); manual: "I open it" (only a tap opens one).
 *  step(now) folds the opened one after FOLD_MS untouched and opens the next after a breath. */
export function createOpenQueue({ foldMs = FOLD_MS, breathMs = OPEN_BREATH_MS } = {}) {
  const line = [];
  let open = null, touchedAt = 0, freeAt = 0;
  const api = {
    get open() { return open; },
    get line() { return line.slice(); },
    /** It became ready. auto: it waits its turn (once). */
    ready(id, auto = true) { if (auto && id !== open && !line.includes(id)) line.push(id); return api; },
    /** It is not ready any more, or it docked: out of the line. */
    forget(id) { const i = line.indexOf(id); if (i >= 0) line.splice(i, 1); return api; },
    /** The player tapped its tag: it opens now, even over another opened toy, which the page folds (the owner on the beta,
     *  2026-11-30: a red Toy Box tag tapped while the Dispenser stood open did nothing, and its 9.5 s window ran out in the
     *  line). Answers true when it opened, false when it was the opened one already. */
    request(id, now) {
      if (open === id) return false;
      api.forget(id);
      open = id; touchedAt = now; freeAt = 0;
      return true;
    },
    touch(id, now) { if (open === id) touchedAt = now; },
    /** Folded (played, its X, docked): the next waits a breath. */
    close(id, now) { if (open !== id) return false; open = null; freeAt = now + breathMs; return true; },
    /** Mode switch: manual empties the line (tags show the red dot instead). */
    clear() { line.length = 0; },
    step(now, { canOpen = () => true } = {}) {
      let opened = null, closed = null;
      if (open && now - touchedAt >= (typeof foldMs === 'function' ? foldMs(open) : foldMs)) { closed = open; open = null; freeAt = now + breathMs; }
      if (!open && now >= freeAt) {
        const i = line.findIndex(canOpen);
        if (i >= 0) { open = line.splice(i, 1)[0]; touchedAt = now; opened = open; }
      }
      return { opened, closed };
    },
  };
  return api;
}

/** The popup spot: the pile's item scaled down to the spot, never under `minK` (a card stays readable), never wider than
 *  the screen less its sides, never down into the main button zone. */
export function popupPlace(spot, w, h, { W, side = 12, floorY = Infinity, minK = 0.62 } = {}) {
  let k = w > 0 && h > 0 ? Math.min(1, spot.w / w, spot.h / h) : 1;
  k = Math.max(k, Math.min(1, minK));
  k = Math.min(k, (W - side * 2) / Math.max(1, w), Math.max(0.2, (floorY - spot.y) / Math.max(1, h)));
  const x = Math.round(Math.max(side, Math.min(W - side - w * k, spot.x + (spot.w - w * k) / 2)));
  const y = Math.round(Math.max(0, Math.min(floorY - h * k, spot.y + Math.max(0, spot.h - h * k) / 2)));
  return { k, x, y };
}

/** Phone positions are kept in reference px, so a turned phone or another phone puts them back in the same place. */
export const toRef = ([x, y], lay) => [Math.round(x / lay.sx), Math.round(y / lay.sy)];
export const fromRef = ([x, y], lay) => [Math.round(x * lay.sx), Math.round(y * lay.sy)];
/** Keep a box of w x h on the screen, its top under `top` and its bottom over `bottom`. */
export const clampBox = (x, y, w, h, { W, top = 0, bottom = Infinity }) =>
  [Math.round(Math.max(0, Math.min(W - w, x))), Math.round(Math.max(top, Math.min(bottom - h, y)))];

/* ---- fix round three (2026-11-29, handoff-1129/tc-phone-cockpit/FIX3-BRIEF.md) ---- */

/** EMI's resting spot. The phone keeps its own key, in reference px, so a visit on the phone never moves her on the
 *  desktop (the phone store is apart already; the key keeps a phone spot from being read as desktop pixels too). */
export const EMI_LAYOUT_KEY = 'em_head:mascot';
export const EMI_PHONE_LAYOUT_KEY = 'em_head:mascot:phone';
export const emiLayoutKey = (phone) => (phone ? EMI_PHONE_LAYOUT_KEY : EMI_LAYOUT_KEY);

/** What a ready tag's red badge says: '' = a plain dot. A timed toy with a real stock of plays (descriptor `count`)
 *  shows its number from 1 up, '9+' past nine; anything odd, zero or missing keeps the dot. */
export function badgeText(phone) {
  if (typeof phone?.count !== 'function') return '';
  let n;
  try { n = Math.floor(Number(phone.count())); } catch { return ''; }
  if (!Number.isFinite(n) || n < 1) return '';
  return n > 9 ? '9+' : String(n);
}

/** The cockpit's one-shot tweens run only when neither reduced motion nor the game's gentle mode is on. */
export const tweensOn = ({ reduced = false, gentle = false } = {}) => !reduced && !gentle;

/** The transform that lays a box drawn at `to` over the box `from` (both { x, y, w, h }, transform-origin at the
 *  centre): the first frame of a tween that grows out of `from`, or the last one of a tween that shrinks into it. */
export function flipFrom(from, to) {
  if (!from || !to || !(to.w > 0) || !(to.h > 0)) return 'none';
  const dx = (from.x + from.w / 2) - (to.x + to.w / 2), dy = (from.y + from.h / 2) - (to.y + to.h / 2);
  const sx = Math.max(0.02, from.w / to.w), sy = Math.max(0.02, from.h / to.h);
  return `translate(${dx.toFixed(1)}px, ${dy.toFixed(1)}px) scale(${sx.toFixed(3)}, ${sy.toFixed(3)})`;
}

/* ---- round four: pinch to expand (2026-11-29, handoff-1129/tc-phone-cockpit/FIX4-BRIEF.md) ---- */

/** The pinch's numbers: open past 1.25 of the starting size (or a fast spread), close under 0.8 (or a fast pinch in),
 *  a resting object follows the fingers down to 0.85 of its size, `band` is how far past either end the rubber band
 *  gives (a share of the end it passes), `flick` the spread speed in scale per second that opens or closes on its own
 *  as long as the fingers moved at least `flickMin` that way. */
export const PINCH = Object.freeze({ open: 1.25, close: 0.8, restMin: 0.85, band: 0.12, flick: 1.6, flickMin: 0.05 });

/** The expanded state of each kind: a timed toy opens on the glass, a skill toy grows, anything else goes big. */
export const EXPANDED = Object.freeze(['open', 'grown', 'big']);
export const expandedState = (kind, state = '') => (kind === 'timed' && state !== 'prop' ? 'open' : kind === 'skill' ? 'grown' : 'big');
export const isExpanded = (state) => EXPANDED.includes(state);
/** A descriptor may opt out of the pinch with `pinch: false`. */
export const pinchable = (phone) => phone?.pinch !== false;

/** A soft clamp: x between lo and hi follows exactly, past either end it gives less and less, at most `band` of that end
 *  more (or less), never a hard stop. */
export function rubber(x, lo, hi, band = PINCH.band) {
  if (!Number.isFinite(x)) return 1;
  if (x > hi) { const c = Math.max(1e-6, hi * band); return hi + c * (1 - 1 / (1 + (x - hi) / c)); }
  if (x < lo) { const c = Math.max(1e-6, lo * band); return lo - c * (1 - 1 / (1 + (lo - x) / c)); }
  return x;
}

/** Where the pinched box draws: it scales by k around the fingers' starting midpoint m0 and travels with the midpoint m.
 *  o = the box's own top left (transform-origin 0 0). Answers the CSS transform. */
export function pinchTransform(o, m0, m, k) {
  const tx = m.x - o.x - k * (m0.x - o.x), ty = m.y - o.y - k * (m0.y - o.y);
  return `translate(${tx.toFixed(1)}px, ${ty.toFixed(1)}px) scale(${k.toFixed(4)})`;
}

/** The release: expanded = the object was expanded when the fingers landed; ratio = the fingers' spread against its
 *  start; velocity = scale per second over the last moment. Answers 'expand', 'close' or 'back' (spring to where it was). */
export function pinchDecision({ expanded = false, ratio = 1, velocity = 0 } = {}, p = PINCH) {
  if (!expanded) return ratio >= p.open || (velocity >= p.flick && ratio >= 1 + p.flickMin) ? 'expand' : 'back';
  return ratio <= p.close || (velocity <= -p.flick && ratio <= 1 - p.flickMin) ? 'close' : 'back';
}

/** Scale per second over the samples [{ t (ms), r }] of the last `windowMs`. */
export function pinchVelocity(samples, windowMs = 100) {
  if (!samples?.length) return 0;
  const last = samples[samples.length - 1];
  let first = last;
  for (let i = samples.length - 1; i >= 0 && last.t - samples[i].t <= windowMs; i--) first = samples[i];
  const dt = last.t - first.t;
  return dt > 0 ? ((last.r - first.r) * 1000) / dt : 0;
}

/** Whose pinch it is: the object under the midpoint, else the one under the first finger (two fingers do not fit on a
 *  40 px tag). hit(point) answers an object or null. */
export const pinchTarget = (mid, first, hit) => hit(mid) || (first ? hit(first) : null) || null;

/** An alive or passive object expanded: the largest whole fit of its aspect inside the free area (between the counter
 *  block and the strip, `side` px at the sides), or the descriptor's own `big` size (reference px, scaled by sx and
 *  sy) when that is smaller. Centred in the area. */
export function bigBox({ W, top, bottom, side = 12 }, aspect, big = null, { sx = 1, sy = 1 } = {}) {
  const area = { x: side, y: top, w: Math.max(40, W - side * 2), h: Math.max(40, bottom - top) };
  const a = aspect > 0 ? aspect : area.w / area.h;
  let w = Math.min(area.w, area.h * a);
  if (big?.w > 0 && big?.h > 0) w = Math.min(w, big.w * sx, big.h * sy * a);
  const h = w / a;
  return { x: Math.round(area.x + (area.w - w) / 2), y: Math.round(area.y + (area.h - h) / 2), w: Math.round(w), h: Math.round(h) };
}

/* ---- fix round five (2026-11-29, handoff-1129/tc-phone-cockpit/FIX5-BRIEF.md) ---- */

/** The power-up strip's pick from the shop's own tiles, in shop order ({ key, buyable, ghost }): the buyable ones first,
 *  then one place for the next one coming (the first tile not buyable yet, else the first Next up ghost). With nothing
 *  coming, every place goes to buyable tiles. At most `max`. */
export function pickUps(tiles, max = UPS_MAX) {
  const list = (tiles || []).filter(Boolean);
  const buy = list.filter((t) => t.buyable && !t.ghost);
  const coming = list.find((t) => !t.buyable && !t.ghost) || list.find((t) => t.ghost) || null;
  const out = buy.slice(0, coming ? max - 1 : max);
  if (coming && out.length < max) out.push(coming);
  return out;
}

/** The popup count's spot: its centre on the card's top right corner, so it sits half outside the card, kept inside
 *  the screen (`side` px from every edge). card and the badge in CSS px. */
export function countCorner(card, badge, { W, H = Infinity, side = 4 }) {
  const x = card.x + card.w - badge.w / 2, y = card.y - badge.h / 2;
  return {
    x: Math.round(Math.max(side, Math.min(W - side - badge.w, x))),
    y: Math.round(Math.max(side, Math.min(H - side - badge.h, y))),
  };
}

/** How far an expanded object must move so all of it (its drawn rectangle grown by `m` for the glass edge and the X)
 *  is on screen between `top` and `bottom`. A rectangle wider or taller than the room keeps its left or top edge in. */
export function onScreenShift(rect, { W, top = 0, bottom = Infinity, m = 0 }) {
  const l = rect.x - m, r = rect.x + rect.w + m, t = rect.y - m, b = rect.y + rect.h + m;
  let dx = 0, dy = 0;
  if (r > W) dx = W - r;
  if (l + dx < 0) dx = -l;
  if (b > bottom) dy = bottom - b;
  if (t + dy < top) dy = top - t;
  return { dx: Math.round(dx), dy: Math.round(dy) };
}

/** EMI's speech bubble on the phone: above her, centred on her and inside the screen; when that covers the main
 *  button zone it moves sideways off it if it fits there, else it asks to be narrowed to the wider side column
 *  (answer `w`, at least `minW`: the caller sets that width, measures again and asks again), else it goes above the
 *  zone; with no room above, under her. Screen px. */
export function emiBubbleAt({ emi, w, h, W, main = null, gap = 6, side = 6, top = 0, minW = 96 }) {
  const clampX = (x) => Math.round(Math.max(side, Math.min(W - side - w, x)));
  const hits = (x, y) => !!main && x < main.x + main.w && x + w > main.x && y < main.y + main.h && y + h > main.y;
  let x = clampX(emi.x + emi.w / 2 - w / 2), y = Math.round(emi.y - gap - h);
  if (hits(x, y)) {
    const left = main.x - gap - side, right = W - side - (main.x + main.w + gap);
    if (w <= left) x = clampX(Math.min(x, main.x - gap - w));
    else if (w <= right) x = clampX(Math.max(x, main.x + main.w + gap));
    else if (Math.max(left, right) >= minW) return { x: left >= right ? side : main.x + main.w + gap, y, w: Math.floor(Math.max(left, right)) };
    else y = Math.round(Math.min(y, main.y - gap - h));
  }
  if (y < top) y = Math.round(emi.y + emi.h + gap);
  return { x, y };
}

/* ---- round five follow-up (2026-11-29): the two banners take turns in the bottom spot ---- */

/** How long each banner shows before the other takes its turn, and the cross-fade between them (ms). Round thirteen
 *  (owner pick "Faster turns", fix9/NOTES.md): 10 s, was 20 s. */
export const BANNER_TURN_MS = 10000;
export const BANNER_FADE_MS = 400;
/** Which of n shown banners (0 or 1) stands in the bottom spot at time t: one alone always stays. */
export const bannerTurn = (n, t, turnMs = BANNER_TURN_MS) => (n >= 2 && turnMs > 0 ? Math.floor(Math.max(0, t) / turnMs) % 2 : 0);

/* ---- round sixteen (owner: "the mistery boxes dont need a window or an icon, they can just drop and be clicked on
 * screen, stayng on top") ---- */

/** A Mystery Box on the page: the box (ui/unlocks/basics/box-fx.js SIZE 84, 88 tall with its shade) and its paper tag,
 *  which hangs up to 74 px to one side. pad: kept from the screen's edges; btnGap: kept from the main button's drawn
 *  area all round; gap: between two boxes; tries: random spots tried before the roomiest one is taken. */
export const BOX_LAND = Object.freeze({ w: 84, h: 88, tag: 74, pad: 8, btnGap: 24, gap: 10, tries: 160 });
const hits = (a, b, m = 0) => a.x < b.x + b.w + m && b.x < a.x + a.w + m && a.y < b.y + b.h + m && b.y < a.y + a.h + m;
/** Where a box lands on the phone cockpit, or null when there is no room. W: the page's width; top: under the top row and
 *  the power-up strip; bottom: the bottom strip's top; btn: the main button's drawn rect; taken: the footprints of the
 *  boxes lying there now; rng: the run's random. Answers { x, y, side, foot }: the box's left and top (what box-fx's
 *  make takes), which side its tag hangs on (toward the middle of the screen), and the footprint (box and tag) to pass
 *  back as `taken`. A spot never touches the button (with btnGap round it) and never leaves the screen; among the spots
 *  clear of the other boxes the first random one wins, and with none clear the one that overlaps them least. Boxes land
 *  in two columns, one at each edge, so the middle (the button's column) stays open and three never wall it off. Pure. */
export function boxLanding({ W, top, bottom, btn = null, taken = [], rng = Math.random, k = BOX_LAND } = {}) {
  const fw = k.w + k.tag, fh = k.h;
  const x0 = k.pad, x1 = W - k.pad - fw, y0 = top, y1 = bottom - k.pad - fh;
  if (!(x1 >= x0) || !(y1 >= y0)) return null;
  const nearBtn = btn ? { x: btn.x - k.btnGap, y: btn.y - k.btnGap, w: btn.w + k.btnGap * 2, h: btn.h + k.btnGap * 2 } : null;
  let best = null, bestOver = Infinity;
  for (let i = 0; i < k.tries; i++) {
    /* two columns, one at each edge (a little way in at random), so three boxes never wall the middle off */
    const jit = rng() * Math.min(24, (x1 - x0) / 2);
    const foot = { x: Math.round(rng() < 0.5 ? x0 + jit : x1 - jit), y: Math.round(y0 + rng() * (y1 - y0)), w: fw, h: fh };
    if (nearBtn && hits(foot, nearBtn)) continue;
    const over = taken.reduce((n, t) => n + (hits(foot, t, k.gap) ? Math.max(0, Math.min(foot.x + fw, t.x + t.w) - Math.max(foot.x, t.x)) * Math.max(0, Math.min(foot.y + fh, t.y + t.h) - Math.max(foot.y, t.y)) + 1 : 0), 0);
    if (over < bestOver) { best = foot; bestOver = over; }
    if (over === 0) break;
  }
  if (!best) return null;
  const side = best.x + fw / 2 > W / 2 ? 'left' : 'right';
  return { x: side === 'left' ? best.x + k.tag : best.x, y: best.y, side, foot: best };
}

/* ---- round fifteen (owner: "The button/bubble seems too big") ---- */

/** The main button's size on the phone cockpit against round fourteen's, which filled its zone (1 = that size). The
 *  page's own number is ui/perf.js BUDGET.btnScale (heat-btnScale on a tune host); this is the rule's default. */
export const BTN_SCALE = 0.8;
/** The smallest the main button is drawn, in px across its short side: Apple's 44 pt touch target plus 28 px, about half
 *  a thumb pad, for a thumb that drifts while it taps ten times a second without looking. (96 was tried first: on the
 *  wide trance pendulum, 132 x 72 at zoom 1, it held the button at 0.98 of its old size, so 0.8 never showed.) */
export const BTN_MIN_PX = 72;
/** The zoom on the main button: fill = round fourteen's zoom (fits its zone), scale = BTN_SCALE or the tuned number
 *  (anything not above 0 is 1), w and h = the button at zoom 1. Never under BTN_MIN_PX, never above fill. Pure. */
export function mainButtonK({ fill = 1, scale = BTN_SCALE, w = 0, h = 0, min = BTN_MIN_PX } = {}) {
  const sc = Number(scale) > 0 ? Number(scale) : 1;
  const short = Math.min(w, h);
  const floor = short > 0 ? min / short : 0;
  return Math.round(Math.min(fill, Math.max(fill * sc, floor)) * 100) / 100;
}

/* ---- round thirteen (owner: "Only phrases on top") ---- */

/** The z a child of the floaters layer takes on the cockpit, where #l-floaters itself is not a stacking context any
 *  more: a phrase (nothing in it answers a tap) draws above the objects in their slots (#l-side 62) as in round nine;
 *  anything a player taps (a stray word, a Side Hustle box, side2's buttons and panel, the "onemore" ending panel) goes
 *  back to the layer's old height, 20, and one that set its own z above 0 keeps standing over its tappable siblings. */
export const FLOATER_Z = { phrase: 63, tap: 20, tapUp: 21 };
export const floaterTier = ({ tappable, z = 0 }) => (!tappable ? 'phrase' : Number(z) > 0 ? 'tapUp' : 'tap');
/** Hectic-run round (2026-11-30): the elements added under a floater that already has its tier are the ones taken out
 *  (a bouncing copy re-mirroring the button's face replaces its child with a fresh copy of the same element), so its
 *  tier cannot have changed and it is not sorted again. added, removed: the shapes ("TAG.class") seen in one batch of
 *  mutations. Nothing added asks for nothing either. Pure. */
export function sameMirror(added = [], removed = []) {
  if (!added.length) return true;
  if (added.length !== removed.length) return false;
  const left = new Map();
  for (const r of removed) left.set(r, (left.get(r) || 0) + 1);
  for (const a of added) { const n = left.get(a) || 0; if (!n) return false; left.set(a, n - 1); }
  return true;
}

/* ---- round six (2026-11-29, the owner's first play from zero) ---- */
/** The Shop on the phone is the customisation shop only: the looks row the desktop keeps under the counter (#fz-tools:
 *  the Button Shop and Cursor Shop doors, the colour themes, Dark and the other look chips). It exists when one of them
 *  is there to see. items: [{ hidden, ready, fresh }] read from the row's children. */
export const customShopOpen = (items = []) => items.some((i) => i && !i.hidden);
/** The Shop button's red dot: something inside is new or newly affordable, by the game's own marks (a door's
 *  data-new or data-ready, a chip the game marks new). */
export const customShopDot = (items = []) => items.some((i) => i && !i.hidden && (i.ready || i.fresh));
/** The pile's red count and its paper peek: only cards the player answers (a quiz, a pop-up ad, a box, the golden
 *  button) count as waiting; a toast, a buy line, a tip or a thought line just takes its turn and never makes a count. */
export const pileCounts = (kind) => kind === 'card';
/** The red count is drawn only on a card (owner 2026-11-29, question dialog: "Only on a card"): over a passive item in the
 *  slot it read as a level-up notice. n: cards waiting; shownKind: the kind of what stands in the slot now. */
export const pileCountShown = (n, shownKind) => n > 0 && shownKind === 'card';
/** Where each first-run tip (ui/tips.js) points on the phone cockpit. null: the tip has nothing to show there and never
 *  comes (the Guide chip lives in the desktop's bottom strip, which the phone hides; objects never move or resize). */
export const PHONE_TIP_TARGETS = Object.freeze({
  move: null, resize: null, keep: null, map: null,
  sound: '#audio-mute', wake: '#wake', active: '#btn', choices: '#cards .card.fork',
  pinch: '#l-side .dk[data-phone-state]', volume: '#ck-pills .dk-chip', clutter: '#ck-pills .dk-chip.on',   // the gesture tips (ui/tips.js)
});
/** What a tip's note never covers on the phone cockpit, besides its own target. */
export const PHONE_TIP_AVOID = Object.freeze(['#game-controls', '#counter', '#l-meters', '#ck-ups', '#btn-zone', '#ck-strip']);

/* ---- round seven (2026-11-29) ---- */
/** Scrolling Thoughts on the phone cockpit: one line of its own between the controls row and the counter, once owned.
 *  The counter block moves down by the row plus its gap and no more; layoutFor sees it through the measured hud. */
export const TICKER_ROW_H = 20;
export const TICKER_ROW_GAP = 2;

/** Round seven: an alive or passive object may be left at any size between its rest and big. Within FREE_SNAP of its
 *  resting width it settles back into its slot, within FREE_SNAP of big it lands big, in between it stays at the width
 *  the fingers left it. Timed and skill toys keep their snap (pinchDecision). */
export const FREE_SNAP = 0.10;
export const freeSizes = (kind) => kind === 'alive' || kind === 'passive';
/** The release of a free-sizing pinch: startW = the width when the fingers landed, restW its slot width, bigW its big
 *  width, endW the width drawn when they let go, velocity scale per second. Answers { to: 'rest' | 'big' } or
 *  { to: 'free', w } (screen px). A flick still throws it all the way. */
export function pinchRelease({ startW = 0, restW = 0, bigW = 0, endW = 0, velocity = 0 } = {}, p = PINCH, snap = FREE_SNAP) {
  if (velocity >= p.flick && endW >= startW * (1 + p.flickMin)) return { to: 'big' };
  if (velocity <= -p.flick && endW <= startW * (1 - p.flickMin)) return { to: 'rest' };
  if (!(endW > restW * (1 + snap))) return { to: 'rest' };
  if (endW >= bigW * (1 - snap)) return { to: 'big' };
  return { to: 'free', w: Math.round(endW) };
}

/** Round seven (owner 2026-11-29: "we never should remove tiles alredy shown"): the strip is sticky. prev = what it
 *  showed ({ keys, coming }), tiles = the shop's tiles now in shop order ({ key, buyable, ghost }). A tile keeps its place,
 *  affordable or not, until its row leaves the shop (bought, or retired by a fork or an ending); a stacking item's row
 *  stays, so its tile does. Freed places close up and take the next buyable tiles in shop order; the last place is the
 *  one coming (the first tile not yet buyable, else a Next up ghost), and a coming tile that turns buyable stays where
 *  it is as a normal tile. With nothing before it, this is pickUps. Answers { keys, coming, added }. */
export function stickUps(prev, tiles, max = UPS_MAX) {
  const list = (tiles || []).filter((t) => t && t.key);
  const by = new Map(list.map((t) => [t.key, t]));
  const kept = [...new Set((prev?.keys || []).filter((k) => by.has(k)))];
  let coming = prev?.coming && kept.includes(prev.coming) ? prev.coming : null;
  if (coming && by.get(coming).buyable && !by.get(coming).ghost) coming = null;   // it arrived: a normal tile in place
  const real = kept.filter((k) => k !== coming);
  const taken = (t) => real.includes(t.key) || t.key === coming;
  const next = coming ? null : list.find((t) => !t.ghost && !t.buyable && !taken(t)) || list.find((t) => t.ghost && !taken(t)) || null;
  const room = max - (coming || next ? 1 : 0);
  for (const t of list) { if (real.length >= room) break; if (t.buyable && !t.ghost && !taken(t)) real.push(t.key); }
  if (!coming && next && real.length < max) coming = next.key;
  const keys = coming ? [...real, coming] : real;
  const was = new Set(prev?.keys || []);
  return { keys, coming, added: keys.filter((k) => !was.has(k)) };
}

/* ---- round eight (2026-11-29) ---- */
/** A dragged object is lifted by this scale (no filter: Safari left a moved filter's overflow behind as stale marks). */
export const DRAG_LIFT = 1.04;
/** The transform a dragged object wears: where the drag took it from where it was laid out, lifted. */
export const dragTransform = (dx, dy, lift = DRAG_LIFT) => `translate(${Math.round(dx * 10) / 10}px, ${Math.round(dy * 10) / 10}px) scale(${lift})`;

/* Safari's own pinch (owner, round eight: "we should be able to pinch the screen to exit on safari iphone, at least while
   in the pause menu, preferably whenever"). The tune-host switch safari-pinch (ui/perf.js safariPinchFor) picks the mode. */
export const SAFARI_PINCH_MODES = ['always', 'pause', 'off'];
/** Who owns a two-finger gesture: 'game' (our object pinch, Safari's held off) or 'safari' (we claim nothing).
 *  mode: always = Safari unless the fingers start on one of our objects that pinches (with the pause card up, Safari always);
 *  pause = Safari only with the pause card up; off = the game always (the behaviour before round eight). */
export function pinchOwner({ mode = 'always', paused = false, own = false } = {}) {
  if (mode === 'off') return 'game';
  if (paused) return 'safari';
  if (mode === 'pause') return 'game';
  return own ? 'game' : 'safari';
}
/** While Safari owns a pinch: its pinch-in (the tab overview, scale below 1) goes through, a pinch-out that would zoom
 *  the page in (scale above 1) is refused. */
export const refuseSafariZoom = (scale) => Number.isFinite(scale) && scale > 1;
/** The page's touch-action for a mode: pinch-zoom has to be allowed for Safari to see the pinch at all. */
export const safariPinchTouchAction = (mode, paused = false) => (mode === 'always' || (mode === 'pause' && paused)) ? 'manipulation' : 'pan-x pan-y';

/* ---- round nine (2026-11-29) ---- */
/** An object may go big on the glass unless its descriptor says `enlarge: false` (the Swipe Feed, owner: "it should Not
 *  enlarge"). Such an object still takes middle sizes, under freeCap. */
export const canEnlarge = (phone) => phone?.enlarge !== false;
/** The widest an object that cannot enlarge may be pinched, in screen px: whole between top (under the power-up strip)
 *  and bottom (above the main button), side px in from each edge. natW/natH = its natural size. */
export function freeCap({ natW = 0, natH = 0, W = REF.W, top = 0, bottom = 0, side = 12 } = {}) {
  const wMax = Math.max(40, W - side * 2);
  if (!(natW > 0) || !(natH > 0) || !(bottom > top)) return wMax;
  return Math.max(40, Math.min(wMax, Math.floor(((bottom - top) * natW) / natH)));
}
/** A free size saved by an earlier build is kept only while it is under the cap; above it the object comes back at rest. */
export const freeOnLoad = (freeW, cap) => (freeW > 0 && cap > 0 && freeW <= cap + 1 ? freeW : 0);
/** The y a capped object may stand at: its box stays between top and bottom when it fits. */
export const capY = (y, h, top, bottom) => (h <= bottom - top ? Math.min(Math.max(y, top), bottom - h) : top);

/** Lane FULL (2026-11-30): the top controls row's tightening steps (ui/cockpit.js fitRow, data-ck-row). */
export const ROW_STEPS = 4;   // fix1: a fourth step (34 px buttons) for a pen a theme pushed right
/** 0 when the row's buttons (their widths in px, the flex gap between them) fit the room it has, else 1 (tighten one more
 *  step). Pure. */
export const rowStep = ({ avail = 0, widths = [], gap = 0 } = {}) => {
  const need = widths.reduce((a, w) => a + (Number(w) || 0), 0) + Math.max(0, widths.length - 1) * gap;
  return need <= avail + 0.5 ? 0 : 1;
};
/** fix1 (2026-11-30): where the controls row starts, in px from the left. The llama pen sits in #world, which late themes
 *  transform, so its on-screen right edge (`screen`) can pass its layout box (`box`); the row starts 2 px right of the
 *  widest of the two and of the widest edge seen since the last refit (`seen`), so a swaying world never makes it jitter.
 *  0 when there is no pen. Pure. */
export const rowLeftOf = ({ box = 0, screen = 0, seen = 0 } = {}) => {
  const edge = Math.max(Number(box) || 0, Number(screen) || 0, Number(seen) || 0);
  return edge > 0 ? Math.ceil(edge + 2) : 0;
};
/** Lane FULL (2026-11-30): on the phone a floating pop's centre keeps this many px from each side of the screen (ui/app.js float). */
export const FLOAT_EDGE = 34;
/** Owner pick 2026-11-30 (lane FULL follow-up 2): an opened surface made of rows and text stands on a darker glass so
 *  it reads over a busy page: the Toy Box, the Inbox, the fake chat and Your Permanent Record. Slots, Wheel, Dispenser,
 *  the minis and everything else keep the faint glass. (The Renewal sheet is the pause card's own opaque paper card,
 *  never on this glass.) */
export const DENSE_GLASS = Object.freeze(['toy_box', 'inbox', 'fakechat', 'screen']);
export const DENSE_GLASS_BG = '#140f32e6';
export const denseGlassCss = () => DENSE_GLASS.map((id) => `.dk[data-fz-owner="${id}"] > .ck-glass`).join(', ') + ` { background: ${DENSE_GLASS_BG}; }`;

/* ---- hectic-run round (2026-11-30, handoff-1130/tc-beta-perf PLAN.md lane B) ----
 * A custom property changed on <html> restyles the whole page, and a geometry read after any write forces the browser
 * to finish style and layout on the spot. The shell's timers (the cockpit's slow tick, the phone shell's measure, the
 * pile's scan) read first, then write through setVar, which leaves a value that is already there alone. */
/** Writes `value` to the custom property `name` of `style` (an element's inline style) only when it differs from what is
 *  there now: answers whether it wrote. Reading an inline value forces nothing. */
export function setVar(style, name, value) {
  const v = String(value);
  if (style.getPropertyValue(name) === v) return false;
  style.setProperty(name, v);
  return true;
}
/** Sets an inline style property with !important only when the value there now differs (the banners' transforms). */
export function setImportant(style, name, value) {
  if (style.getPropertyValue(name) === value && style.getPropertyPriority(name) === 'important') return false;
  style.setProperty(name, value, 'important');
  return true;
}

/* ---- lane S (2026-12-01, handoff-1130/tc-playtest/FIX-BRIEF.md calls 2, 3 and the upgrade-row part of 4) ----
 * The Shop button opens the upgrades in a bottom sheet, so the band under the counter that the power-up strip held is
 * free: the deck. It holds the ads (the banner spot), the passive cards (the pile's slot) and two toy tags at its ends,
 * leaning like stickers. Toys open in the band between the deck and the main button. Anything resting on the main button
 * drifts off it slowly, never under a finger. The tiles in the Shop sheet keep their places. */

/** The drift is OFF (owner 2026-12-01: "the image drift from the button is too strong, lets remove it"). The rules below
 *  stay for a later call; nothing on the page drifts while this is false. */
export const DRIFT_ON = false;
/** A drift off the main button takes this long (owner: "a slow drift away overtime, from the button", 4 to 5 s). */
export const DRIFT_MS = 4500;
/** It starts only after the thing has rested this long untouched, so a release is never followed by a jump. */
export const DRIFT_REST_MS = 1200;
/** Where a drift ends: this far from the main button's drawn edge. Touching = closer than DRIFT_TOUCH. */
export const DRIFT_GAP = 10;
export const DRIFT_TOUCH = 2;
/** The two toy tags in the deck lean like stickers: left one, right the other (degrees). */
export const DECK_TILT = Object.freeze({ l: -9, r: 8 });
/** How many tag homes sit in the deck (TAG_ORDER's first two: the Slots and the Dispenser). */
export const DECK_TAGS = 2;

/** The deck: the band under the counter block, down to where the top row of slots starts. lay = layoutFor's answer. */
export function deckRect(lay) {
  const u = lay.rects.ups, slotTop = Math.min(lay.rects.L1.y, lay.rects.C1.y, lay.rects.R1.y);
  return { x: u.x, y: u.y, w: u.w, h: Math.max(u.h, slotTop - u.y - 4) };
}
/** The deck's parts: a tag home at each end (TAG px, centred on the deck's height) and the centre between them, where
 *  the banners and the pile's small cards take turns. */
export function deckParts(lay) {
  const d = deckRect(lay), pad = 4, side = TAG + pad * 2;
  const ty = Math.round(d.y + (d.h - TAG) / 2);
  return {
    deck: d,
    left: { x: d.x + pad, y: ty, w: TAG, h: TAG },
    right: { x: d.x + d.w - pad - TAG, y: ty, w: TAG, h: TAG },
    center: { x: d.x + side, y: d.y, w: Math.max(60, d.w - side * 2), h: d.h },
  };
}
/** A tag's home: the first DECK_TAGS in the deck (left, then right), the rest where tagHome puts them. */
export function deckTagHome(i, lay) {
  if (i === 0) return deckParts(lay).left;
  if (i === 1) return deckParts(lay).right;
  return tagHome(i, lay);
}
/** Which way a tag in home i leans: 'l', 'r' or '' (not in the deck). */
export const deckTilt = (i) => (i === 0 ? 'l' : i === 1 ? 'r' : '');
/** Where an opened toy may stand: under the deck's top edge (room for its glass and X), above the main button. mainY
 *  the main button's top as drawn (buttonTop), the zone's top when not given. */
export function openBand(lay, gap = 14, mainY = lay.rects.main.y) {
  return { top: deckRect(lay).y + gap, bottom: mainY - gap };
}
/** The main button's top as drawn, steadied: heat grows the button past its zone (mainButtonK), so its drawn top can sit
 *  above the zone's. seen holds the last few readings (CSS px); the lowest of them is used, so a rise counts only once it
 *  lasts (a pop pulse is over in one reading) and a press squish never lowers it under the zone's top. Pure. */
export function buttonTop(lay, seen = []) {
  const ok = (seen || []).filter((v) => Number.isFinite(v));
  return ok.length ? Math.min(lay.rects.main.y, Math.max(...ok)) : lay.rects.main.y;
}
/** A big card (the quiz, a fork card) from the pile: whole, centred across, its top at the deck's top (under the counter,
 *  as far from the main button as it goes), never down into the main button zone. w x h its natural size. */
export function bigCardPlace(lay, w, h, { W, side = 16, gap = 8, mainY = lay.rects.main.y }) {
  const top = deckRect(lay).y, bottom = mainY - gap;
  const k = Math.min(1, (W - side * 2) / Math.max(1, w), (bottom - top) / Math.max(1, h));
  return { k, x: Math.round((W - w * k) / 2), y: Math.round(top), big: true };
}

const touches = (a, b, m) => a.x < b.x + b.w + m && b.x < a.x + a.w + m && a.y < b.y + b.h + m && b.y < a.y + a.h + m;
/** Where a box resting on or touching the main button drifts to, or null when it is clear. box and btn { x, y, w, h }
 *  (CSS px, as laid out); W the page's width; top and bottom the band it may stand in. The shortest of four ways off the
 *  button (left, right, up, down) that keeps it whole on the screen and inside the band; with none, up as far as it goes.
 *  Pure. */
export function driftTarget(box, btn, { W, top = 0, bottom = Infinity, gap = DRIFT_GAP, touch = DRIFT_TOUCH } = {}) {
  if (!box || !btn || !(box.w > 0) || !(btn.w > 0) || !touches(box, btn, touch)) return null;
  const fits = (x, y) => x >= 0 && x + box.w <= W && y >= top && y + box.h <= bottom;
  const ways = [
    { x: btn.x - gap - box.w, y: box.y },
    { x: btn.x + btn.w + gap, y: box.y },
    { x: box.x, y: btn.y - gap - box.h },
    { x: box.x, y: btn.y + btn.h + gap },
  ].filter((p) => fits(p.x, p.y)).map((p) => ({ ...p, d: Math.hypot(p.x - box.x, p.y - box.y) }));
  if (ways.length) { const b = ways.reduce((a, c) => (c.d < a.d ? c : a)); return { x: Math.round(b.x), y: Math.round(b.y) }; }
  return { x: Math.round(Math.max(0, Math.min(W - box.w, box.x))), y: Math.round(Math.max(top, Math.min(bottom - box.h, btn.y - gap - box.h))) };
}
/** A drift in progress at time t: how far from its start it has gone (0 to 1, eased in and out). Pure. */
export function driftAt(t, start, ms = DRIFT_MS) {
  const p = Math.max(0, Math.min(1, (t - start) / Math.max(1, ms)));
  return p < 0.5 ? 2 * p * p : 1 - (-2 * p + 2) ** 2 / 2;
}
/** Whether a thing may start drifting now: not held, no finger on it, rested DRIFT_REST_MS since its last touch. Pure. */
export const driftMay = ({ held = false, finger = false, touched = 0, now = 0, rest = DRIFT_REST_MS } = {}) => !held && !finger && now - touched >= rest;

/** The Shop sheet's order (call 4: "new items join at the END of the upgrade row and the tiles already there never
 *  move"). prev = the keys shown, in order ('' = the place a tile left while the sheet was open); keys = the tiles the
 *  shop offers now, in shop order; open = the sheet is open. A tile shown keeps its index; a tile that left stays a hole
 *  while the sheet is open (the tiles after it never move under a finger), and the holes close when it is shut; a new
 *  tile joins at the end. Pure. */
export function shopOrder(prev = [], keys = [], { open = false } = {}) {
  const now = new Set(keys);
  const out = [];
  for (const k of prev) { if (k && now.has(k) && !out.includes(k)) out.push(k); else if (open) out.push(''); }
  while (out.length && !out[out.length - 1]) out.pop();
  for (const k of keys) if (!out.includes(k)) out.push(k);
  return out;
}
/** An opened toy that drew taller than its band (parts hanging past its box) is drawn smaller by `away` (0 or 1 = as
 *  fitted), about its centre, so every part of it stays above the main button. f = fitWhole's answer. Pure. */
export function awayScale(f, away = 0) {
  const a = away > 0 && away < 1 ? away : 1;
  if (a === 1) return f;
  const w = f.w * a, h = f.h * a;
  return { x: Math.round(f.x + (f.w - w) / 2), y: Math.round(f.y + (f.h - h) / 2), w: Math.round(w), h: Math.round(h), k: f.k * a };
}
/** Where a toy's open tween starts (lane S, call 3): its tag's rect, lifted so its bottom stays at floorY (the main
 *  button's top less a gap). The tween runs from there to the opened box, which also ends above the button, so no frame
 *  of it crosses the button the way a tag beside the button used to sweep the growing glass over it. Pure. */
export function tweenFrom(before, floorY) {
  if (!before || !Number.isFinite(floorY) || before.y + before.h <= floorY) return before;
  return { ...before, y: Math.round(floorY - before.h) };
}
/** The next `away` for an opened toy whose drawn height is `drawnH` in a band `room` tall: unchanged (null) when it fits,
 *  else smaller in proportion, never under `min`. Pure. */
export function awayNext(away, drawnH, room, min = 0.5) {
  if (!(drawnH > 0) || !(room > 0) || drawnH <= room + 1) return null;
  const a = away > 0 && away < 1 ? away : 1;
  const next = Math.max(min, Math.floor(a * (room / drawnH) * 0.98 * 1000) / 1000);
  return next < a - 0.005 ? next : null;
}
/** EMI's home on the phone cockpit (lane S): the tag home the deck freed (the table's second, left of the main button),
 *  centred on it, so neither she nor the buttons she wakes lie on the main button. size = her px. Pure. */
export function emiHome(lay, size = 46) {
  const t = lay.tags[1];
  const below = lay.tags[2];   // the tag home under it: she stands clear of it on a short screen too
  return { x: Math.round(t.x + (TAG - size) / 2), y: Math.round(Math.min(t.y + (TAG - size) / 2, below ? below.y - size - 4 : Infinity)) };
}

/* ---- feedback round 1, item 3 (2026-12-01, owner: "on press only the main button animates on phone") ----
 * On the phone cockpit a press moves the main button alone: the bouncing copies keep the face they cloned instead of
 * re-dressing with the button's on each press, the Pressed flinch no longer dips the whole world, and the spiral and
 * tunnel backgrounds keep their own pace instead of a kick per press. Their own motion carries on. Pure over the page. */
export const pressStill = (doc) => !!doc?.body?.classList?.contains('phone-cockpit');

/* ---- feedback round 1, item 4 (2026-12-01, owner: "the bouncing buttons also go past the shop bar, they should bounce
 * there") ---- On the phone cockpit the bouncing copies take the strip's top as their floor. lay: the cockpit's layout
 * (its cached rects, laid out again on a resize or refit); none (the desktop): the page's own height. Pure. */
export const bounceFloor = (h, lay) => (Number.isFinite(lay?.rects?.strip?.y) ? Math.max(0, Math.min(h, lay.rects.strip.y)) : h);
/** A copy caught under the floor comes back up to it over about a third of a second, never a snap. Pure. */
export function riseTo(y, floor, dt, k = 12) {
  const n = floor + (y - floor) * Math.exp(-k * Math.max(0, dt));
  return n - floor < 1 ? floor : n;
}

/* ---- feedback round 1, item 7 (2026-12-01, owner: "lets have the active toys open less often (about 30% lower, toy box,
 * dispenser, slot, etc), and also pay more to compensate") ---- On the phone cockpit each timed toy (TAG_ORDER) waits
 * 1 / TOY_PACE as long between plays and each of its plays pays 1 / TOY_PACE as much, so what the toys earn a minute
 * stays about the same. TOY_PACE is the one knob for both. */
export const TOY_PACE = 0.7;
/** The pace a toy runs at: TOY_PACE on the phone cockpit, 1 everywhere else. Pure. */
export const toyPace = (phone) => (phone ? TOY_PACE : 1);
/** A wait in ms at that pace; slowed waits round to a whole second, so a clock that prints them stays whole. Pure. */
export const toyWaitMs = (ms, pace = 1) => (pace === 1 ? ms : Math.round(ms / pace / 1000) * 1000);
/** What one of a timed toy's plays pays at that pace (owner: an item id in TAG_ORDER); anything else pays as it did. Pure. */
export const toyPay = (amount, owner, pace = 1) => (pace !== 1 && TAG_ORDER.includes(owner) && Number.isFinite(amount) ? amount / pace : amount);

/* ---- feedback round 1, item 10 (2026-12-01, owner: "lets have the popup question window be movable and also remember
 * where it was when it comes back up again") ---- On the phone cockpit EMI's quiz card moves by its frame with the glass
 * drag (ui/dock.js glassGesture: past the slop, no hold); its answers still answer. Where the player leaves it is kept
 * with the run under phoneLayouts QUIZ_SPOT_KEY ({ seed, x, y }, reference px), so the next question comes up there,
 * after a reload too. Boxes are { x, y, w, h } in CSS px as drawn; view = { W, top, bottom, btn } (btn: the main button). */
export const QUIZ_SPOT_KEY = 'cockpit:quiz';
/** The saved spot for this run ({ x, y }, reference px), or null: none, another run's, or not numbers. Pure. */
export function quizSpotFor(value, seed) {
  if (!value || typeof value !== 'object') return null;
  if (seed != null && value.seed != null && value.seed !== seed) return null;
  const x = Number(value.x), y = Number(value.y);
  return Number.isFinite(x) && Number.isFinite(y) ? { x, y } : null;
}
/** The card whole on screen: inside 0..W across and top..bottom down (a card taller than the band keeps its top). Pure. */
export function quizClamp(box, { W, top = 0, bottom = Infinity }) {
  const x = Math.max(0, Math.min(W - box.w, box.x));
  const y = Math.max(top, Math.min(bottom - box.h, box.y));
  return { ...box, x: Math.round(x), y: Math.round(y) };
}
const overlapsBox = (a, b) => !!b && b.w > 0 && a.x < b.x + b.w && b.x < a.x + a.w && a.y < b.y + b.h && b.y < a.y + a.h;
/** A saved spot coming back: clamped on screen; null (the card takes its default spot) when it would sit over the main
 *  button. Pure. */
export function quizBack(box, view) {
  const c = quizClamp(box, view);
  return overlapsBox(c, view.btn) ? null : { x: c.x, y: c.y };
}
/** Where a dragged card lands: clamped on screen; dropped over the main button it goes the shortest way off it
 *  (driftTarget), still inside the band. Pure. */
export function quizDrop(box, view) {
  const c = quizClamp(box, view);
  const off = view.btn ? driftTarget(c, view.btn, { W: view.W, top: view.top, bottom: view.bottom }) : null;
  return off ? { x: off.x, y: off.y } : { x: c.x, y: c.y };
}

/* ---- feedback round 1, item 11 (2026-12-01, owner: "when we spawn new items, they should be slotted where possible,
 * not overlapping") ---- A thing coming onto the phone glass takes its slot as before when that slot is clear of what is
 * already there; when it is not, it takes the clear spot nearest its slot. Candidates step across the band from the top
 * row of slots to the strip, never over the main button or the deck (avoid); each is scored by how much it overlaps the
 * boxes already on the glass (the cockpit's cached rects, no layout read); least overlap wins, nearest the slot on a tie.
 * With no spot better than its slot (a full screen) the slot stands. Nothing already on the glass moves. */
export const FREE_STEP = 12;
/** want: the box its slot gives it { x, y, w, h }; taken: the boxes on the glass; view { W, top, bottom, avoid, step,
 *  side }. Answers { x, y, overlap } for a better spot, or null when its slot stands. Pure. */
export function freeSpot(want, taken = [], { W, top = 0, bottom = Infinity, avoid = [], step = FREE_STEP, side = 4 } = {}) {
  if (!want || !(want.w > 0) || !(want.h > 0)) return null;
  const over = (b) => taken.reduce((n, t) => n + Math.max(0, Math.min(b.x + b.w, t.x + t.w) - Math.max(b.x, t.x)) * Math.max(0, Math.min(b.y + b.h, t.y + t.h) - Math.max(b.y, t.y)), 0);
  const home = over(want);
  if (home === 0) return null;   // its slot is clear: the current rule stands
  const x0 = side, x1 = W - side - want.w, y0 = top, y1 = bottom - want.h;
  if (!(x1 >= x0) || !(y1 >= y0)) return null;
  const run = (a, b) => { const out = []; for (let v = a; v < b; v += Math.max(1, step)) out.push(v); out.push(b); return out; };
  let best = null;
  for (const y of run(y0, y1)) for (const x of run(x0, x1)) {
    const b = { x, y, w: want.w, h: want.h };
    if (avoid.some((a) => overlapsBox(b, a))) continue;
    const o = over(b), d = Math.hypot(x - want.x, y - want.y);
    if (!best || o < best.o || (o === best.o && d < best.d)) best = { x, y, o, d };
  }
  if (!best || best.o >= home) return null;   // the screen is full: the slot, as before
  return { x: Math.round(best.x), y: Math.round(best.y), overlap: best.o };
}

/* ---- feedback round 2, item A (2026-12-01, owner: "Lets make the games go away faster as we complete them, so reduce the
 * time we got for gaining the fuzz, add a fly through to the counter and shorten the time") ---- On the phone cockpit a
 * timed toy that finished a play leaves about twice as soon: its settle after the play, the part of its payout show the
 * cockpit waits for (at most SHOW_HOLD_MS, the longest show a toy plays) and the cockpit's own beat before it folds all
 * take FINISH_PACE of their time. The show itself keeps playing on the glass. The won Fuzz flies to the counter as a
 * bigger number on an arc (ui/app.js paid, the lump every pay with a place already throws). The desktop runs at pace 1. */
export const FINISH_PACE = 0.5;
/** The pace a finished toy leaves at: FINISH_PACE on the phone cockpit, 1 everywhere else. Pure. */
export const finishPace = (phone) => (phone ? FINISH_PACE : 1);
/** A finishing wait in ms at that pace. Pure. */
export const finishMs = (ms, pace = 1) => (pace === 1 ? ms : Math.round(ms * pace));
/** The longest payout show a toy plays (slot-effects words and the dispenser burst, 4.5 s). */
export const SHOW_HOLD_MS = 4500;
/** How long after its play a toy still waits for its show: the whole show at pace 1, FINISH_PACE of the longest one on the
 *  phone. Pure. */
export const showCapMs = (pace = 1) => (pace === 1 ? Infinity : finishMs(SHOW_HOLD_MS, pace));
/** The cockpit's beat between a toy's play being over and its fold (600 ms before; phone only). */
export const PLAYED_FOLD_MS = finishMs(600, FINISH_PACE);
/** The won Fuzz of a timed toy (TAG_ORDER) flies to the counter bigger and slower on the phone; any other pay keeps the
 *  plain lump. Pure. */
export const TOY_FLY = Object.freeze({ ms: 820, lift: 44, px: 22 });
export const toyFlies = (owner, phone) => !!phone && TAG_ORDER.includes(owner);
/** The fly's keyframes from `at` to the counter's centre `to`: up off the toy, then an arc into the counter. Pure. */
export function toyFlyFrames(at, to, lift = TOY_FLY.lift) {
  const mx = (at.x + to.x) / 2, my = Math.min(at.y, to.y) - lift;
  return [
    { transform: `translate(${at.x}px,${at.y}px) translate(-50%,-50%) scale(.7)`, opacity: 0 },
    { transform: `translate(${at.x}px,${at.y - lift / 2}px) translate(-50%,-50%) scale(1.15)`, opacity: 1, offset: 0.2 },
    { transform: `translate(${mx}px,${my}px) translate(-50%,-50%) scale(1)`, opacity: 1, offset: 0.6 },
    { transform: `translate(${to.x}px,${to.y}px) translate(-50%,-50%) scale(.5)`, opacity: 0.5 },
  ];
}

/* ---- feedback round 2, item B (2026-12-01, owner: "also increase the reload time of slot and dispenser (balance giving
 * more sparkles)") ---- On the phone cockpit the Mini Slots and the Dispenser reload RELOAD_SLOWER times as long again on
 * top of TOY_PACE, and each of their plays pays as much more, so what they earn a minute stays about the same. Their
 * "sparkles" are the Fuzz they pay (neither pays another currency). The other timed toys keep TOY_PACE. */
export const RELOAD_SLOWER = Object.freeze({ mini_slots: 1.5, dispenser: 1.5 });
/** The pace one toy runs at: TOY_PACE (slowed again by RELOAD_SLOWER for its id) on the phone cockpit, 1 elsewhere. Pure. */
export const toyPaceFor = (id, phone) => (phone ? TOY_PACE / (RELOAD_SLOWER[id] || 1) : 1);

/* ---- feedback round 2, item C (2026-12-01, owner: "finally make popup question, ads and boxes way more rare? About half
 * as often (raise the fuzz here too)") ---- On the phone cockpit EMI's quiz card (quiz), the ad cards (Pop-up Ads,
 * Skip Countdown, Sponsored Mascot) and the Mystery Boxes come round POPUP_PACE as often (their recurring wait is
 * 1 / POPUP_PACE as long; a first showing keeps its time) and each of their pays is 1 / POPUP_PACE as much, so they pay
 * about the same a minute. On top of TOY_PACE for the boxes. One knob for all of it. */
export const POPUP_PACE = 0.5;
export const POPUP_IDS = Object.freeze(['quiz', 'o_popup', 'o_skip', 'o_emi', 'boxes']);
/* Owner 2026-12-01 (T&C 1.0): "the quizzes and ad card should be less on web and desktop too". The quiz and the three
 * ad cards keep POPUP_PACE on every platform; the Mystery Boxes stay phone only, like the toys. */
export const POPUP_EVERYWHERE = Object.freeze(['quiz', 'o_popup', 'o_skip', 'o_emi']);
/** The pace one of those runs at: POPUP_PACE for the quiz and ad cards everywhere and for the boxes on the phone cockpit,
 *  1 for anything else. Pure. */
export const popupPace = (id, phone) => (POPUP_EVERYWHERE.includes(id) || (phone && POPUP_IDS.includes(id)) ? POPUP_PACE : 1);
/** A recurring wait in ms at that pace. Pure. */
export const popupWaitMs = (ms, pace = 1) => (pace === 1 ? ms : Math.round(ms / pace));
/** What one of their pays asks at that pace. Pure. */
export const popupPay = (amount, pace = 1) => (pace !== 1 && Number.isFinite(amount) ? amount / pace : amount);

/* ---- feedback round 2, item D (2026-12-01, owner: "We should also try to space games and things like the popup
 * ads/questions/boxes so they dont compete, if one is on, we add a 5 sec cooldown to the next so we pace ourself (tldr one
 * auto open each 4-5 sec or more, never less, so we got a few secs to recover)") ---- On the phone cockpit one gate
 * spaces everything that opens by itself: a timed toy the cockpit opens, a card the pile shows (EMI's quiz, an ad card)
 * and a Mystery Box dropping on the page. While one is open nothing else opens by itself; after one opens or closes,
 * whichever is later, the next waits AUTO_GAP_MS. What comes due in the gap waits for its end (the cockpit's line, the
 * pile's line, the box's one deferred drop), and only one opens then. A player's own open (a tap) is never asked: it
 * opens at once and counts as open. An entry older than AUTO_HOLD_MAX_MS is let go, so a lost close never jams it. */
export const AUTO_GAP_MS = 5000;
export const AUTO_HOLD_MAX_MS = 90000;
/** The gate. now(): its clock in ms. Keys are anything (a string, a pile item). Pure apart from that clock. */
export function createAutoGate({ gapMs = AUTO_GAP_MS, holdMaxMs = AUTO_HOLD_MAX_MS, now = () => 0 } = {}) {
  const open = new Map();   // key -> when it opened
  let freeAt = -Infinity;
  const prune = (t) => { for (const [k, at] of open) if (t - at >= holdMaxMs) open.delete(k); };
  const api = {
    /** Something may open by itself now. */
    can() { const t = now(); prune(t); return open.size === 0 && t >= freeAt; },
    /** How long until it may (Infinity while something is open). */
    waitMs() { const t = now(); prune(t); return open.size ? Infinity : Math.max(0, freeAt - t); },
    /** It opened, by itself or by a tap: it holds the gate, and the gap counts from now. */
    opened(key) { const t = now(); open.set(key, t); freeAt = Math.max(freeAt, t + gapMs); return api; },
    /** It closed: the gap counts from now. A key not open changes nothing. */
    closed(key) { if (open.delete(key)) freeAt = Math.max(freeAt, now() + gapMs); return api; },
    isOpen: (key) => open.has(key),
    get busy() { return open.size > 0; },
  };
  return api;
}

/* ---- Christmas update, lane P (2026-12-16, handoff-1216/tc-christmas/BRIEF.md item 6, decluttering; owner: maintain and
 * polish, never take away a choice the player has). Three of the four fixes are rules here; the fourth (the counter's
 * card) is CSS beside the Score Heat. All of it is permanent and phone cockpit only, the counter's card aside. ---- */

/** The quiz waits for a free spot: a quiz that opens by itself never stands over a toy on the glass. It takes its spot
 *  (the player's saved one, else the default) when that covers no toy; else the nearest spot that covers none; else it
 *  waits in the pile and asks again every QUIZ_ROOM_RETRY_MS. After QUIZ_ROOM_CAP_MS of waiting it opens anyway, where it
 *  covers the least toy (its give-up clock runs from when it was asked, 30 s or more, so a capped quiz still has most of
 *  its time on screen and pays the same). Asked from its chip it opens at once, where it always did. */
export const QUIZ_ROOM_CAP_MS = 10000;
export const QUIZ_ROOM_RETRY_MS = 1000;
/** The things on the glass the quiz keeps clear of: toys (alive, skill, timed) and the podcast player; never a picture,
 *  an ad, a card or a tag (a resting timed toy is a 40 px coin). Pure. */
export const quizAvoids = ({ kind = '', role = '', state = '' } = {}) => state !== 'tag' && state !== 'docked' && (kind === 'alive' || kind === 'skill' || kind === 'timed' || role === 'podcast');
/** want: the quiz's box where it would stand { x, y, w, h }; toys: the boxes it keeps clear of; view { W, top, bottom,
 *  btn }: the band it may stand in and the main button; waited: ms it has waited so far. Answers { x, y, clear } (clear:
 *  it covers no toy) or { wait: true }. Pure. */
export function quizRoom(want, toys = [], view = {}, { waited = 0, cap = QUIZ_ROOM_CAP_MS } = {}) {
  if (!want || !(want.w > 0) || !(want.h > 0)) return { x: want?.x ?? 0, y: want?.y ?? 0, clear: true };
  const covers = (b) => toys.some((t) => overlapsBox(b, t));
  if (!covers(want)) return { x: want.x, y: want.y, clear: true };
  const top = Number.isFinite(view.top) ? view.top : 0, bottom = Number.isFinite(view.bottom) ? view.bottom : Infinity;
  const spot = freeSpot(want, toys, { W: view.W, top, bottom, avoid: view.btn ? [view.btn] : [] });
  if (spot && spot.overlap === 0) return { x: spot.x, y: spot.y, clear: true };
  if (waited < cap) return { wait: true };
  return spot ? { x: spot.x, y: spot.y, clear: false } : { x: want.x, y: want.y, clear: false };
}

/** One badge lit at a time: of every red badge the phone screen would show, only the most useful one stays red and the
 *  others turn into a quiet mark in their own place (nothing is hidden, nothing stops working). Most useful first:
 *  something to collect now (a prize in the dispenser, plays in the slots), a free spin or a prize (the wheel, the toy box,
 *  a Mystery Box), any other toy with a play ready, then something new (in the Shop, a thing just bought, a folded
 *  button such as the Sticker Book), and last the count of cards waiting behind the one shown. */
export const BADGE_ORDER = Object.freeze(['dispenser', 'mini_slots', 'wheel', 'toy_box', 'boxes', 'toy', 'shop', 'new', 'fold', 'pile']);
/** A badge's place in BADGE_ORDER: a toy that is not named there ranks as 'toy'. Pure. */
export function badgeRank(key) {
  const i = BADGE_ORDER.indexOf(key);
  return i >= 0 ? i : BADGE_ORDER.indexOf('toy');
}
/** cands: [{ id, key }] in a steady order (on screen now, its badge shown); prev: the id lit last time. Answers the id to
 *  light, or null with none. The best rank wins, the first of it on a tie; the one already lit keeps it while nothing
 *  ranks above it, so the light never hops between equals. Pure. */
export function litBadge(cands = [], prev = null) {
  let best = null;
  for (const c of cands) if (c && (!best || badgeRank(c.key) < badgeRank(best.key))) best = c;
  if (!best) return null;
  const kept = prev != null && cands.find((c) => c && c.id === prev && badgeRank(c.key) === badgeRank(best.key));
  return kept ? kept.id : best.id;
}

/** The floating copies of the main button sit back: on the phone cockpit they draw at this opacity (they already draw
 *  under the button and at PHONE_COPY_SIZE), so the real button is the one solid thing in its face. They still bounce,
 *  press and pay as before. */
export const COPY_BACK_OPACITY = 0.5;
