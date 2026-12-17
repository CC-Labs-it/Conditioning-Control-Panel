/* ui/season-ups.js - lane UPGRADES, the Christmas update round 2 (owner survey 2026-12-16: "Snow shovel, Fairy lights,
 * Bauble button, Second sticker"; after 6 January "Keep and still use"; snow sound "Stay silent").
 *
 * Three chips in the Looks row (#fz-tools: under the counter on a desktop, the Shop sheet's Looks tab on the phone), run by
 * one engine scope of their own, the way ui/season-antler.js runs the antler llama:
 *
 *   Snow Shovel   bought with Fuzz. Snow a player knocks off with a press pays about one tap's worth per full pile
 *                 (lane SNOW2's `tc:snow-knocked` event on window; this file only listens). A hover pays nothing.
 *   Sleigh Bell   bought with Fuzz, early (owner 2026-12-17: a Christmas bell on the button press, "Early Christmas
 *                 buy", "Jingle Bells, note by note"). Every hand press of the main button rings the next note of the
 *                 tune on one bell file (sim/season.js BELL, BELL_TUNE); automatic presses never ring. The plain click
 *                 stays Click Sound's, whose small wooden notes stay out while the bell is on.
 *   Fairy Lights  bought with Fuzz. A string of lights along the very top of the page, under every card and ending,
 *                 taking no presses. A slow twinkle in CSS (no frame loop), one dim every 3.4 to 5.8 s per bulb, steady
 *                 under Gentle visuals and reduced motion.
 *
 * All three are bought ONCE and kept forever (owner survey 2026-12-17, "Buy once, keep forever"): the purchase writes the
 * lifetime mark, and every later run starts with the thing owned, free, switched the way the player left it
 * (sim/season.js keepSeasonUps, called here before the first paint). After the purchase a chip switches on and off (the
 * Dark chip's way). The Bauble is a Button Shop style (ui/button-shop.js, ui/button-face-art.js), not here; the same call
 * puts a kept Bauble in the Button Shop's wardrobe. The second sticker (x_snow) counts presses that
 * knocked snow off, in season, through the same lifetime counter the antler sticker uses (sim/stickers.js noteLife).
 *
 * In season every player gets the chips (each once the run's total reaches the shop's reveal rule for its price). Off
 * season main.js loads this file only for a player who bought one of the four in a season (the lifetime mark,
 * sim/season.js), and then only that player's own rows show; the shovel simply has no snow to pay for. Every number is
 * SEASON_UPS in sim/season.js. It never draws from ctx.rng. A buy plays the Button Shop's own chime and a switch its
 * equip click, both only with Click Sound bought; the Sleigh Bell is a sound of its own and needs only its own switch. */

import { CLICK_SOURCE, makeContext } from './context.js';
import { chip, sfx, squish } from './unlocks/basics/fx.js';
import { whole } from '../sim/format.js';
import { brandText } from '../data/brand.js';
import { BELL, createBellTune, isChristmas, keepSeasonUps, markSeasonUp, seasonRowShows, setSeasonSwitch, SEASON_UPS, SEASON_UPS_KEY } from '../sim/season.js';

export const UPS_SCOPE = SEASON_UPS_KEY;
export const SNOW_EVENT = 'tc:snow-knocked';

/** The three chips. DRAFT copy for the owner; {cur} is filled by data/brand.js. */
export const UPS_CHIPS = Object.freeze([
  Object.freeze({ id: 'bell', name: 'Sleigh Bell', price: SEASON_UPS.bellPrice,
    what: 'Each press of the button rings a bell. Press in time and the bells play a tune.' }),
  Object.freeze({ id: 'shovel', name: 'Snow Shovel', price: SEASON_UPS.shovelPrice,
    what: 'Each pile of snow you knock off with a tap pays about one tap of {cur}. Snow falls only around Christmas.' }),
  Object.freeze({ id: 'lights', name: 'Fairy Lights', price: SEASON_UPS.lightsPrice,
    what: 'A string of fairy lights along the top of the page, twinkling slowly.' }),
]);
export const UPS_COPY = Object.freeze({
  on: '{name}: on',
  off: '{name}: off',
  buy: '{name} · {price}',
  again: 'Tap again to buy · {price}',
  short: '{short} short',
});
const fill = (s, v) => s.replace(/\{(\w+)\}/g, (m, k) => (k in v ? String(v[k]) : m));

/** The shop's reveal rule (sim/economy.js revealed): a price shows once it is no more than 1.5 times what the run made. */
export const revealed = (price, total) => price <= Math.max(8, (Number(total) || 0) * 1.5);

/** What one knock pays, before the engine's pace (engine.pay multiplies by it, as it does for every prize). Only a
 *  press pays; hover knocks pay nothing. manualClick: rates().manualClick, the pay of one hand tap now. */
export function shovelAsk(detail, manualClick) {
  if (!detail || detail.press !== true) return 0;
  const piles = Math.min(SEASON_UPS.shovelMaxPiles, Math.max(0, Number(detail.amount) || 0));
  const tap = Math.max(0, Number(manualClick) || 0);
  return piles * tap * SEASON_UPS.shovelTapsPerPile;
}
/** Does this knock count toward the second sticker: a press that knocked off a real part of a pile. */
export const countsClear = (detail) => !!detail && detail.press === true && (Number(detail.amount) || 0) >= SEASON_UPS.clearMin;

/** Which chip rows show now. own: this run's bought ids; on: the season switch; life: the lifetime save. */
export function chipRows({ own = {}, on = false, life = null, total = 0 } = {}) {
  return UPS_CHIPS.filter((c) => seasonRowShows(c.id, { on, life }) && (own[c.id] || revealed(c.price, total)));
}

/* ---- the fairy lights: one wire in swags across the top, a bulb hanging from each swag ---- */
const INK = '#28232b';
const BULBS = [['#e0473f', '#7d2a27'], ['#3f9b5a', '#244f33'], ['#f2c14e', '#7d6430'], ['#4a7fd6', '#2a4677'], ['#f07ab0', '#7c3f5d']];
export const LIGHTS = Object.freeze({ top: 4, sag: 9, h: 34, gap: 46, min: 6, max: 40, periodMs: [3400, 5800] });
/** How many bulbs a page this wide gets, and the swag width. */
export function lightsLayout(width) {
  const w = Math.max(1, Math.round(Number(width) || 0));
  const n = Math.max(LIGHTS.min, Math.min(LIGHTS.max, Math.round(w / LIGHTS.gap)));
  return { w, n, step: w / n };
}
const GLASS = 'M5 3.6C1.2 5.2.6 10.2 5 15.4 9.4 10.2 8.8 5.2 5 3.6Z';
const bulbSvg = (glass) => `<svg viewBox="-1 -1 12 18" width="12" height="18"><path d="${GLASS}" fill="${glass}" stroke="${INK}" stroke-width="1.2" stroke-linejoin="round"/><rect x="2.6" y=".3" width="4.8" height="4" rx=".8" fill="#6b6470" stroke="${INK}" stroke-width="1"/></svg>`;
const litSvg = (glass) => `<svg viewBox="-1 -1 12 18" width="12" height="18"><path d="${GLASS}" fill="${glass}" stroke="${INK}" stroke-width="1.2" stroke-linejoin="round"/><path d="M3.6 6.6Q3 8.6 3.6 10.4" fill="none" stroke="#fff" stroke-opacity=".8" stroke-width="1.1" stroke-linecap="round"/><rect x="2.6" y=".3" width="4.8" height="4" rx=".8" fill="#6b6470" stroke="${INK}" stroke-width="1"/></svg>`;
/** The whole string as markup for a page this wide. Fixed per index (no randomness): tilt, colour and twinkle period. */
export function lightsHtml(width) {
  const { w, n, step } = lightsLayout(width);
  const { top, sag } = LIGHTS;
  let d = `M0 ${top}`, pins = '', bulbs = '';
  for (let i = 0; i < n; i++) {
    const x0 = step * i, mid = x0 + step / 2, x1 = x0 + step;
    d += `Q${mid.toFixed(1)} ${top + 2 * sag} ${x1.toFixed(1)} ${top}`;
    pins += `<circle cx="${x1.toFixed(1)}" cy="${top}" r="1.7" fill="${INK}"/>`;
    const [lit, dark] = BULBS[i % BULBS.length];
    const tilt = [-9, 6, -4, 10, -7, 3][i % 6];
    const period = LIGHTS.periodMs[0] + ((i * 977) % (LIGHTS.periodMs[1] - LIGHTS.periodMs[0]));
    const delay = -((i * 1531) % period);
    bulbs += `<span class="tc-bulb" style="left:${(mid - 6).toFixed(1)}px;top:${top + sag - 1}px;transform:rotate(${tilt}deg);--p:${period}ms;--d:${delay}ms">${bulbSvg(dark)}<i>${litSvg(lit)}</i></span>`;
  }
  return `<svg class="tc-wire" viewBox="0 0 ${w} ${LIGHTS.h}" width="${w}" height="${LIGHTS.h}"><path d="${d}" fill="none" stroke="${INK}" stroke-width="1.6" stroke-linecap="round"/>${pins}</svg>${bulbs}`;
}

export const UPS_CSS = `
/* lane UPGRADES (Christmas): the three chips and the fairy lights */
#fz-tools .fz-chip.tc-xup { position: relative; isolation: isolate; overflow: hidden; }
#fz-tools .fz-chip.tc-xup[data-price]::before { content: ""; position: absolute; inset: 0; z-index: -1; background: color-mix(in srgb, var(--stamp) 22%, transparent);
  transform-origin: left; transform: scaleX(var(--fill, 0)); transition: transform .3s ease-out; }
#fz-tools .fz-chip.tc-xup[data-afford]::before { background: color-mix(in srgb, #3d9b62 30%, transparent); }
#fz-tools .fz-chip.tc-xup[data-armed] { white-space: normal; max-width: min(320px, 100%); text-align: left; line-height: 1.25; padding-top: 4px; padding-bottom: 4px; }
#fz-tools .fz-chip.tc-xup[aria-pressed=true] { box-shadow: inset 0 1px 3px color-mix(in srgb, var(--ink) 30%, transparent); }
.tc-lights { position: absolute; left: 0; top: 0; width: 100%; height: ${LIGHTS.h}px; pointer-events: none; opacity: 0; transition: opacity .6s ease-out; }
.tc-lights.in { opacity: 1; }
.tc-lights .tc-wire { position: absolute; left: 0; top: 0; display: block; overflow: visible; }
.tc-lights .tc-bulb { position: absolute; width: 12px; height: 18px; transform-origin: 50% 0; }
.tc-lights .tc-bulb svg { position: absolute; left: 0; top: 0; display: block; }
.tc-lights .tc-bulb i { position: absolute; inset: 0; animation: tc-twinkle var(--p, 4600ms) ease-in-out var(--d, 0ms) infinite; }
@keyframes tc-twinkle { 0%, 100% { opacity: 1; } 50% { opacity: .3; } }
body.gentle .tc-lights .tc-bulb i { animation: none; opacity: 1; }
@media (prefers-reduced-motion: reduce) { .tc-lights .tc-bulb i { animation: none; opacity: 1; } }
`;

/** Mounts the scope. Answers its ctx, or null when it has nothing to do (off season with no mark) or is already up. */
export function mountSeasonUps({ engine, on = isChristmas() } = {}) {
  if (!engine || engine.scopes.has(UPS_SCOPE) || engine.stopped) return null;
  if (!on && !UPS_CHIPS.some((c) => seasonRowShows(c.id, { on, life: engine.life })) && !seasonRowShows('bauble', { on, life: engine.life })) return null;
  const item = Object.freeze({ id: UPS_SCOPE, name: 'Christmas looks', group: 'season', lane: 'season', kind: 'season', req: [], cost: 0 });
  const scope = { item, ctx: null, ret: null, els: new Set(), timers: new Set(), frames: new Set(), anims: new Set(), mods: [], subs: new Set(), loops: new Set(), cleanups: new Set(), errors: 0, dead: false, restored: true };
  engine.scopes.set(UPS_SCOPE, scope);
  const ctx = makeContext(engine, scope);
  scope.ctx = ctx;
  try { scope.ret = run(ctx, engine, on) || {}; } catch (e) { console.error('season ups:', e); engine.unmount(UPS_SCOPE); return null; }
  return ctx;
}

function run(ctx, engine, on) {
  const doc = engine.ui.doc, win = doc.defaultView;
  ctx.css(UPS_CSS);
  const own = () => { let o = ctx.store.get('own'); if (!o || typeof o !== 'object') { o = {}; ctx.store.set('own', o); } return o; };
  const live = () => { let o = ctx.store.get('on'); if (!o || typeof o !== 'object') { o = {}; ctx.store.set('on', o); } return o; };
  const isOn = (id) => !!own()[id] && live()[id] !== false;

  /* the lifetime mark follows what this run bought, the Button Shop's Bauble included */
  const syncMarks = () => {
    let fresh = false;
    for (const id of Object.keys(own())) if (own()[id]) fresh = markSeasonUp(engine.life, id) || fresh;
    if (engine.run.store?.bubble?.faces?.bauble === true) fresh = markSeasonUp(engine.life, 'bauble') || fresh;
    if (fresh) engine.save?.();
  };

  /* ---- the fairy lights ---- */
  let lights = null, lightsW = 0, resizeT = 0;
  const paintLights = () => {
    const want = isOn('lights');
    if (want && !lights) {
      lights = ctx.el('div', '', null, 'over');
      lights.className = 'tc-lights';
      lights.setAttribute('aria-hidden', 'true');
      lightsW = 0;
      fitLights();
      const fading = lights;
      ctx.after(40, () => fading.classList.add('in'));   // one class change after the first paint: the fade in
    } else if (!want && lights) {
      const gone = lights; lights = null;
      gone.classList.remove('in');
      ctx.after(700, () => gone.remove());
    }
  };
  const fitLights = () => {
    if (!lights) return;
    const w = lights.parentElement?.clientWidth || win.innerWidth || 0;   // one read, on mount and on resize only
    if (Math.abs(w - lightsW) < 2) return;
    lightsW = w;
    lights.innerHTML = lightsHtml(w);
  };
  const onResize = () => { const mine = ++resizeT; ctx.after(250, () => { if (mine === resizeT) fitLights(); }); };
  win.addEventListener('resize', onResize);
  ctx.cleanup(() => win.removeEventListener('resize', onResize));

  /* ---- the Sleigh Bell: every hand press of the main button rings the next note of the tune ---- */
  const tune = createBellTune();
  const ringBell = () => {
    const note = tune.press(win.performance?.now?.() ?? Date.now());
    if (note) ctx.audio.play(BELL.file, { bus: 'sfx', gain: BELL.gain, rate: note.rate, source: CLICK_SOURCE[0], sourceLabel: CLICK_SOURCE[1] });
  };
  ctx.on('tap', (e) => { if (!e?.auto && isOn('bell')) ringBell(); });
  ctx.on('pause', () => tune.reset());
  /* decoded ahead of the first ring; the audio kit only loads once the page had its first press, so this is asked again */
  let warm = false;
  const warmBell = () => { if (!warm) warm = !!ctx.audio.preload(BELL.file); };

  /* ---- the chips ---- */
  const chips = new Map();
  let pointer = '';
  const paintChip = (c, el) => {
    const owned = !!own()[c.id];
    delete el.dataset.armed;
    if (owned) {
      const v = isOn(c.id);
      el.textContent = fill(v ? UPS_COPY.on : UPS_COPY.off, { name: c.name });
      el.setAttribute('aria-pressed', String(v));
      delete el.dataset.price; el.removeAttribute('data-afford'); el.style.removeProperty('--fill');
    } else {
      el.textContent = fill(UPS_COPY.buy, { name: c.name, price: whole(c.price) });
      el.removeAttribute('aria-pressed');
      const f = Math.min(1, (ctx.state.fuzz || 0) / c.price);
      el.dataset.price = String(c.price);
      el.style.setProperty('--fill', f.toFixed(3));
      el.toggleAttribute('data-afford', f >= 1);
    }
  };
  const press = (c, el) => {
    if (ctx.paused) return;
    const finger = pointer === 'touch' || pointer === 'pen';
    pointer = '';
    if (own()[c.id]) {
      live()[c.id] = !isOn(c.id);
      ctx.store.set('on', live());
      setSeasonSwitch(engine.life, c.id, live()[c.id]);   // kept forever: the next run starts with the switch where it was left
      engine.save?.();
      sfx(ctx, 'sfx/ui_equip.mp3', 0.4);
      squish(ctx, el, 0.6);
      paintChip(c, el);
      if (c.id === 'lights') paintLights();
      return;
    }
    const short = Math.max(0, c.price - (ctx.state.fuzz || 0));
    /* A finger reads first (the shop's own rule for a tile): the chip opens up with what it does, a second tap buys. */
    if (finger && el.dataset.armed !== c.id) {
      el.dataset.armed = c.id;
      el.textContent = `${brandText(c.what)} ${short ? fill(UPS_COPY.short, { short: whole(short) }) : fill(UPS_COPY.again, { price: whole(c.price) })}`;
      const mine = el.textContent;
      ctx.after(5000, () => { if (el.textContent === mine) paintChip(c, el); });
      return;
    }
    if (short) {
      el.textContent = fill(UPS_COPY.short, { short: whole(short) });
      ctx.after(1200, () => paintChip(c, el));
      return;
    }
    if (ctx.spend(c.price, 'season_' + c.id) !== c.price) return;
    own()[c.id] = 1; ctx.store.set('own', own());
    live()[c.id] = true; ctx.store.set('on', live());
    syncMarks();
    if (c.id === 'bell') { tune.reset(); ringBell(); }   // the bell answers its own purchase with its first note
    else sfx(ctx, 'sfx/reveal_chime.mp3', 0.45);   // the Button Shop's own buy chime
    squish(ctx, el, 0.8);
    paintChip(c, el);
    if (c.id === 'lights') paintLights();
  };
  const paintChips = () => {
    const rows = new Set(chipRows({ own: own(), on, life: engine.life, total: ctx.state.total }).map((c) => c.id));
    for (const c of UPS_CHIPS) {
      let el = chips.get(c.id);
      if (!rows.has(c.id)) { if (el) el.hidden = true; continue; }
      if (!el) {
        el = chip(ctx, '', () => press(c, el));
        el.classList.add('tc-xup');
        el.dataset.xup = c.id;
        el.title = brandText(c.what);
        el.addEventListener('pointerdown', (e) => { pointer = e.pointerType; });
        chips.set(c.id, el);
      }
      el.hidden = false;
      if (!el.dataset.armed && !/short$/.test(el.textContent)) paintChip(c, el);
    }
  };

  /* ---- the snow: the shovel's pay and the sticker's count (lane SNOW2 dispatches the event) ---- */
  const onKnock = (e) => {
    const d = e?.detail;
    if (!d || ctx.paused || engine.stopped) return;
    if (on && countsClear(d)) ctx.stickers.note('snow');
    if (!isOn('shovel')) return;
    const ask = shovelAsk(d, engine.rates().manualClick);
    if (ask > 0) engine.pay(ask, 'shovel', Number.isFinite(d.x) && Number.isFinite(d.y) ? { x: d.x, y: d.y } : null, 'shovel');
  };
  win.addEventListener(SNOW_EVENT, onKnock);
  ctx.cleanup(() => win.removeEventListener(SNOW_EVENT, onKnock));

  /* buy once, keep forever: what the player bought in a season is this run's from its first second, at no price */
  if (keepSeasonUps(engine.run, engine.life)) engine.save?.();
  syncMarks();
  paintChips();
  paintLights();
  ctx.every(1000, () => { paintChips(); syncMarks(); if (own().bell || chips.has('bell')) warmBell(); });

  /* Dev door (window.fuzz exists only where the debug door is on): what the captures and drives read. */
  if (win.fuzz) {
    win.fuzz.ups = { own: () => ({ ...own() }), marks: () => ({ ...(engine.life.store?.[UPS_SCOPE]?.own || {}) }) };
    ctx.cleanup(() => { if (win.fuzz) delete win.fuzz.ups; });
  }
  return {};
}
