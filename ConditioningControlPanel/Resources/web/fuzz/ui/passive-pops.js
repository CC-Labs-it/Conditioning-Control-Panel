/* ui/passive-pops.js - faint "+x" pops rising now and then from the things on screen that earn on their own (owner
 * 2026-11-29 on his iPhone: "a faint +x sparkles every so and often on the passive gen items (really faint and should
 * fade soon ...)"). They ride the tap pop (ui/app.js float, class .fl, never tappable) and exist only where tap pops do:
 * the Floating Numbers unlock mounts them (ui/unlocks/basics/look.js).
 *
 * The number is true. A row's own per-second pay is its `fps` exactly as recalc adds it (sim/economy.js fpsByItem); its
 * share of base.fps is its share of the live per-second rate (rates().fps, every buff and boost included, times the run's
 * pace), banked every tick, and a pop shows what that row earned since its previous pop. A row with no fps of its own
 * (a multiplier, a toy paid in lumps, the Bouncing Button, which pops on its own hits) and a row with no object on screen
 * (a sound, a page-wide effect) never pop, and nothing is ever split evenly to make a number up.
 *
 * Cheap on purpose: one timer, one-shot transform and opacity animations, one rectangle read per pop and none per frame,
 * nothing while the game is paused or hidden or a sheet or card is up, and a whole-screen cap. */
import { fpsByItem } from '../sim/economy.js';
import { frameRect } from './perf.js';

export const PASSIVE_POP = Object.freeze({
  opacity: 0.33,      // of the tap pop's 1
  scale: 0.8,         // of the tap pop's size
  rise: 16,           // px (the tap pop rises 30)
  ms: 700,            // life (the tap pop lives 750)
  everyMin: 5000,     // each object's own jittered interval, ms
  everyMax: 9000,
  gapDesk: 1000,      // the whole screen: at most one pop this often on a desktop
  gapPhone: 1500,     // and on the phone cockpit
  tickMs: 250,        // how often the banks fill (and a pop may go)
  edge: 40,           // px a pop's centre keeps from the left and right screen edges
  maxScreen: 0.6,     // an element wider and taller than this share of the screen is a page-wide effect, not an object
});

/** A tiny visual-only random (never the game's rng, which drives gameplay). */
export function popRng(seed = 1) {
  let a = (seed >>> 0) || 1;
  return () => { a = (a + 0x6D2B79F5) >>> 0; let t = Math.imul(a ^ (a >>> 15), 1 | a); t ^= t + Math.imul(t ^ (t >>> 7), 61 | t); return ((t ^ (t >>> 14)) >>> 0) / 4294967296; };
}

/** Each owned row's live per-second pay: its own fps share of the live rate. { id: per second }. Pure. */
export function passiveRates(state, fps, pace = 1) {
  const own = fpsByItem(state), base = state?.base?.fps || 0, out = {};
  if (!(base > 0) || !(fps > 0)) return out;
  for (const [id, v] of Object.entries(own)) out[id] = (v / base) * fps * (pace || 1);
  return out;
}

/** The rhythm, pure: banks per row, each row's own jittered due time, one pop at a time across the screen.
 *  accrue(dtMs, rates, now) fills the banks; next(now, canShow) returns at most one { id, amount } and empties that bank.
 *  A row that cannot show when due keeps its bank for its next pop. gap: ms between any two pops (a number or a function). */
export function createPassiveScheduler({ gap = PASSIVE_POP.gapDesk, rng = popRng(), every = [PASSIVE_POP.everyMin, PASSIVE_POP.everyMax] } = {}) {
  const slots = new Map();
  let lastPop = -Infinity;
  const jitter = () => every[0] + rng() * (every[1] - every[0]);
  return {
    accrue(dtMs, rates, now) {
      for (const [id, r] of Object.entries(rates)) {
        let s = slots.get(id);
        if (!s) { s = { bank: 0, due: now + jitter() }; slots.set(id, s); }
        s.bank += r * (dtMs / 1000);
      }
      for (const id of [...slots.keys()]) if (!(id in rates)) slots.delete(id);
    },
    next(now, canShow = () => true) {
      if (now - lastPop < (typeof gap === 'function' ? gap() : gap)) return null;
      const due = [...slots].filter(([, s]) => s.due <= now).sort((a, b) => a[1].due - b[1].due);
      for (const [id, s] of due) {
        s.due = now + jitter();
        if (!(s.bank >= 1) || !canShow(id)) continue;
        const amount = s.bank;
        s.bank = 0;
        lastPop = now;
        return { id, amount };
      }
      return null;
    },
    bank: (id) => slots.get(id)?.bank || 0,
  };
}

const cockpitOn = (doc) => !!doc?.body?.classList?.contains('phone-cockpit');
/** A sheet or a card is up: nothing on the glass is in view. */
const covered = (doc) => !!(doc?.documentElement?.hasAttribute('data-phone-sheet') || doc?.querySelector('#cards .backdrop:not([hidden])'));

/** Where row `id` stands on screen right now, or null: its dock window when open (never its chip, its tag or a docked
 *  one), else its largest own element that is on screen and is an object, not a page-wide effect. */
export function objectRect(doc, id, view) {
  let best = null;
  for (const el of doc.querySelectorAll(`[data-fz-owner="${id}"]`)) {
    if (el.classList.contains('dk-chip') || el.closest('.dk-chip')) continue;
    const dock = el.closest('.dk');
    if (dock && (dock.classList.contains('min') || dock.getAttribute('aria-hidden') === 'true' || dock.dataset.phoneState === 'tag' || dock.dataset.phoneState === 'docked')) continue;
    if (el.closest('[hidden]') || el.style.visibility === 'hidden') continue;
    const r = frameRect(el);
    if (!(r.width >= 16 && r.height >= 12)) continue;
    if (r.width > view.w * PASSIVE_POP.maxScreen && r.height > view.h * PASSIVE_POP.maxScreen) continue;
    if (r.bottom <= 0 || r.top >= view.h || r.right <= 0 || r.left >= view.w) continue;
    if (el.classList.contains('dk')) return r;
    if (!best || r.width * r.height > best.width * best.height) best = r;
  }
  return best;
}

/** Called from the Floating Numbers mount. */
export function mountPassivePops(ctx) {
  const doc = ctx.world?.ownerDocument;
  if (!doc) return;
  const sched = createPassiveScheduler({ gap: () => (cockpitOn(doc) ? PASSIVE_POP.gapPhone : PASSIVE_POP.gapDesk), rng: popRng(ctx.state.seed || 7) });
  let last = ctx.state.clock;
  ctx.every(PASSIVE_POP.tickMs, () => {
    const now = ctx.state.clock, dt = now - last;
    last = now;
    if (!(dt > 0)) return;
    sched.accrue(dt, passiveRates(ctx.state, ctx.rates().fps, ctx.state.pace), now);
    if (ctx.paused || doc.hidden || covered(doc)) return;
    const b = ctx.bounds(), view = { w: b.w, h: b.h };
    let at = null;
    const pop = sched.next(now, (id) => !!(at = objectRect(doc, id, view)));
    if (!pop || !at) return;
    const size = Math.min(30, 15 + Math.log10(Math.max(1, pop.amount)) * 3) * PASSIVE_POP.scale;
    // centred on the object, kept far enough from the screen's edges that the number is never cut in half
    const x = Math.max(PASSIVE_POP.edge, Math.min(view.w - PASSIVE_POP.edge, at.left + at.width / 2)), y = Math.max(8, at.top + Math.min(20, at.height / 2));
    ctx.float(x, y, `+${ctx.fmt(pop.amount)}`, `color:var(--stamp);font-weight:700;font-size:${size.toFixed(1)}px;`, { opacity: PASSIVE_POP.opacity, rise: PASSIVE_POP.rise, ms: PASSIVE_POP.ms });
  });
}
