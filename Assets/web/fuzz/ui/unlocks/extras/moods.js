/* ui/unlocks/extras/moods.js - Run Moods. The rules are numbers in sim/moods.js; a Mood Ring owner picks the mood on the
 * start card (ui/mood-pick.js, opened by main.js). This file is how you can tell: a small badge under the counter shows
 * the mood's emoji while it is on. Tap it for its name and what line, there is no hover. */

import { MOODS } from '../../../data/content/combos.js';
import { EMI_BUY_ANY, EMI_EARLY } from '../../../data/content/emi.js';
import { BY_ID } from '../../../data/items.js';
import { moodOf, watchTip } from '../../../sim/moods.js';
import { getEmi } from './emi.js';
import { arrive, buyLine } from './emi-unlocks.js';
import { picker } from './kit.js';
import { isLighter, isShmPaced } from '../../perf.js';

const EMOJI_FONT = '"Segoe UI Emoji","Apple Color Emoji","Noto Color Emoji",sans-serif';
const contentOf = (id) => MOODS.find((m) => m.id === id);

/** The badge under the counter (the top bar on the phone cockpit, never over the button): the mood's emoji only.
 *  Press it to read its name and what line. */
function chip(ctx, id) {
  const m = contentOf(id);
  const b = ctx.el('button', `pointer-events:auto;margin-top:2px;padding:0 6px;min-height:24px;min-width:28px;background:transparent;color:var(--ink-soft);border:1px solid var(--line);border-radius:12px;font:14px/1 ${EMOJI_FONT};touch-action:manipulation;white-space:nowrap;`, BY_ID[id].emoji, 'meters');
  b.type = 'button';
  b.setAttribute('aria-label', m.name);
  b.title = m.name;
  b.addEventListener('click', () => ctx.toast(`${m.name}. ${m.rule}`));
  return b;
}

const mood = (fn) => ({
  mount(ctx) {
    const b = chip(ctx, ctx.item.id);
    return fn?.(ctx, b) || {};
  },
});

export const MOOD_UNLOCKS = {
  /* Busy: a faint band of static rolls down the page now and then. The bouncers are in the sim (1.25x, pays 25% more). */
  m_static: mood((ctx) => {
    if (ctx.gentle) return;
    const band = ctx.el('div', 'position:absolute;left:0;right:0;top:0;height:60px;opacity:0;background:repeating-linear-gradient(0deg,rgba(0,0,0,.09) 0 1px,transparent 1px 3px);', null, 'wash');
    const roll = () => { if (ctx.gentle) return; ctx.anim(band, [{ transform: 'translateY(-60px)', opacity: 0.6 }, { transform: `translateY(${ctx.bounds().h}px)`, opacity: 0.6 }], { duration: 3600, easing: 'linear' }); };
    ctx.after(1200, roll);
    ctx.every(19000, roll);
  }),

  /* Pink Day: a blush on the page and a few petals. Gentle keeps the blush. */
  m_pink: mood((ctx) => {
    ctx.el('div', 'position:absolute;inset:0;background:rgba(255,105,180,.1);', null, 'wash');
    if (ctx.gentle || isLighter() || isShmPaced()) return;
    const { w, h: H } = ctx.bounds();
    const count = w < 760 ? 4 : 7;
    for (let i = 0; i < count; i++) {
      const p = ctx.el('div', `position:absolute;left:${Math.round(ctx.rng() * (w - 24))}px;top:-30px;font:18px/1 ${EMOJI_FONT};opacity:.7;`, '🌸', 'floaters');
      const sway = (ctx.rng() - 0.5) * 80;
      ctx.anim(p, [{ transform: 'translate(0,0) rotate(0deg)' }, { transform: `translate(${sway}px,${H + 60}px) rotate(240deg)` }], { duration: 9000 + ctx.rng() * 6000, delay: -ctx.rng() * 9000, iterations: Infinity, easing: 'linear' });
    }
  }),

  /* Hushed: Rest pays more and the music sits a little softer (ui/engine.js syncQuiet). Sound is never held back. */
  m_quiet: mood(),

  /* Rush: a car goes past, for no reason. */
  m_rush: mood((ctx) => {
    if (ctx.gentle) return;
    const r = ctx.parts.counter?.getBoundingClientRect();
    const car = ctx.el('div', `position:absolute;left:0;top:${Math.round((r?.bottom ?? 90) + 2)}px;font:22px/1 ${EMOJI_FONT};transform:translateX(-40px) scaleX(-1);`, '🏎️', 'floaters');
    const go = () => { const { w } = ctx.bounds(); ctx.anim(car, [{ transform: 'translateX(-40px) scaleX(-1)' }, { transform: `translateX(${w + 40}px) scaleX(-1)` }], { duration: 1500, easing: 'ease-in' }); };
    ctx.after(1000, go);
    ctx.every(23000, go);
  }),

  /* Lucky: a clover for every golden button. */
  m_lucky: mood((ctx) => {
    ctx.on('golden', () => {
      const { w } = ctx.bounds();
      ctx.float(w / 2, 120, '🍀', 'font-size:28px;');
    });
  }),

  /* Sponsored: every ad press says what it was worth to you. */
  m_broke: mood((ctx) => {
    ctx.on('ad', () => {
      const r = ctx.parts.counter?.getBoundingClientRect();
      ctx.float((r?.left ?? 100) + (r?.width ?? 100) / 2, (r?.bottom ?? 90), 'Worth it', 'color:#1f9d55;font:800 20px sans-serif;');
    });
  }),

  /* Watched: EMI turns up at 1,000 and has a view on everything. */
  m_watch: mood((ctx) => {
    const at = moodOf(ctx.state)?.emiAt ?? 1000;
    const early = picker(ctx, EMI_EARLY);
    const any = picker(ctx, EMI_BUY_ANY);
    let e = null, lastTip = ctx.state.clock;
    /* Every comment tips a little Fuzz: about 5 s of income, never more than 5% of income over time (sim/moods.js). */
    const comment = (text, ms) => {
      e.say(text, ms);
      const t = ctx.state.clock, gain = watchTip(ctx.rates().fps, (t - lastTip) / 1000);
      lastTip = t;
      if (gain > 0) ctx.pay(gain, 'm_watch');
    };
    const come = () => {
      e = getEmi(ctx);
      e.early = true;
      if (!ctx.store.get('came')) { ctx.store.set('came', 1); arrive(ctx, e); ctx.after(500, () => { e.mood('glee', 1400); e.say(EMI_EARLY[0]); }); }
      ctx.every(16000, () => { if (!ctx.has('em_head') && e.pos.s === 1) comment(early(), 3400); });
      ctx.on('buy', ({ item }) => { if (!ctx.has('em_chat')) ctx.after(260, () => comment(buyLine(ctx, item, any), 3000)); });
      ctx.on('tap', () => { if (ctx.state.taps % 40 === 0 && !ctx.has('em_chat')) comment(early(), 2600); });
    };
    if (ctx.state.total >= at) come();
    else { const stop = ctx.every(200, () => { if (ctx.state.total >= at) { stop(); come(); } }); }
    return { tick() { e?.tick(); } };
  }),

  /* The roll itself is every mood's first card, above. This row is the rule of the game, not a thing on screen. */
  m_mood: { mount() { return {}; } },
};
