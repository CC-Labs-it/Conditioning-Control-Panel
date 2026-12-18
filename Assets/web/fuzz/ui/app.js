/* ============================================================================
 * ui/app.js - the plain page: layers, counter, the button, shop presses, toasts, floats, the pause card and the frame
 * loop. It is the `ui` half of ui/engine.js. Colour, sound and motion all come from unlocks, never from here.
 * ==========================================================================*/

import { BY_ID, ITEMS } from '../data/items.js';
import { BRAND, brandText, brandTokens } from '../data/brand.js';
import { setRich } from './rich-text.js';
import { CONFIG } from '../data/config.js';
import { whole, clock } from '../sim/format.js';
import { SAVE_EVERY_MS } from '../sim/save.js';
import { writeScore } from './emi-score.js';
import { bindButtonFace, wardrobeSkins } from './button-faces.js';
import { createCards } from './cards.js';
import { openRunRecap } from './recap/recap.js';
import { bindCursorShop } from './cursor-shop.js';
import { createShop, shopDoor } from './shop.js';
import { upCount } from './phone-ups.js';
import { startShopGrid, PEEK_KEY } from './phone-shop.js';
import { bindAudioControls } from './audio-controls.js';
import { iconFor, stopIconMotion } from './icons.js';
import { openFork } from './fork.js';
import { pictureRow } from './picture-card.js';
import { nicheRow, themeNames } from './niche-card.js';
import { openAllowedLink, trimCredits } from './links.js';
import { mountUsageRing } from './usage-ring.js';
import { mountDepthBadge } from './depth-badge.js';
import { createDock } from './dock.js';
import { bindDockVolume } from './dock-volume.js';
import { createPurchaseFeel } from './purchase-feel.js';
import { windowPreferences } from './preferences.js';
import { openClause, clauseLines, skipsCard } from './clause.js';
import { tally } from './adcard/model.js';
import { noteAcceptedTerms } from './unlocks/fate/museum/terms.js';
import { ridersOf } from '../data/folds.js';
import { has as owns, asleep, fateOf } from '../sim/economy.js';
import { FATE_AGAIN, asksAgain } from './fate-look.js';
import { renewalAllowed } from './edition.js';
import { handFor, copyHandFor } from './hands.js';
import { createTapWindow, emiBell } from '../sim/tap-rate.js';
import { createAwayClock } from './away.js';
import { runThemes, themed } from './theme-text.js';
import { nextFrame, frameRect, viewSize, HEAT, PHONE_SHELL, BUDGET, SAFARI_PINCH, LITE, setLighter, setShmPaced } from './perf.js';
import { setMotionDecoderCap, setVideoDecoderCap } from './media-cache.js';
import { TAP_POOL, poolTake, poolGive } from './unlocks/basics/fx.js';
import { createPhoneShell, showPhoneNotice, PHONE_NOTICE_DELAY_MS } from './phone-shell.js';
import { startLiveBudget, startLighterBudget, LIVE_BUDGET_CSS } from './live-budget.js';
import { startPile } from './pile.js';
import { createCockpit } from './cockpit.js';
import { FLOAT_EDGE } from './cockpit-rules.js';
import { STRIP_ORDER_KEY } from './cockpit-strip.js';   // lane T
import { QUIZ_SPOT_KEY } from './cockpit-rules.js';   // feedback round 1, item 10
import { TOY_FLY, toyFlies, toyFlyFrames } from './cockpit-rules.js';   // feedback round 2, item A
import { autoGate } from './auto-gate.js';   // feedback round 2, item D
import { pressUpDelay, PRESS_TIMER_MS } from './press-feel.js';
import { createPress, createRings, wireSmallPresses, PRESS_CSS } from './juice.js';
import { createArrivalGuard, arrivalGuarded, holdFor } from './arrival-guard.js';
import { startLoopSweep } from './loop-sweep.js';
import { glideSpirals } from '../fx/spiral.js';
import { mountStickerBook } from './sticker-book.js';
import { mountRenewalMenu } from './renewal-menu.js';
import { createStage } from './stage.js';
import { isPhone, tickerMs } from './phone.js';
import { mountOptions } from './options.js';
import { expoAllowed, editionState } from './edition.js';

export function createUi({ doc = document, init = {}, audio, extras = {} }) {
  const $ = (id) => doc.getElementById(id);
  const win = doc.defaultView;
  /* The phone shell (ui/phone-shell.js, ui/perf.js PHONE_SHELL): its layouts live in extras.phoneLayouts, so a desktop
     run's window layout is never overwritten by a visit on the phone. Off the shell nothing here changes. */
  let cockpit = null;
  const shell = PHONE_SHELL ? createPhoneShell({ doc, cockpit: () => cockpit }) : null;
  const layouts = windowPreferences(extras, shell ? 'phoneLayouts' : 'windowLayouts');
  /* The phone cockpit (ui/cockpit.js, handoff-1129/tc-phone-cockpit): the game's objects stand on the page in slots, a
     strip of pills holds the rest, timed toys fold to tags. Heads Up and its mode are kept with the phone layouts. */
  cockpit = PHONE_SHELL ? createCockpit({ doc, win, shell, blur: BUDGET.glassBlur,
    glass: !!BUDGET.ckGlass, autoOpen: !!BUDGET.ckAutoOpen, fitOnce: !!BUDGET.ckFitOnce, tweens: !!BUDGET.ckTweens, safariPinch: SAFARI_PINCH, btnScale: BUDGET.btnScale,
    prefs: { read: () => layouts.get('cockpit:prefs'), write(v) { layouts.set('cockpit:prefs', v); engine?.save(); } },
    /* lane T (2026-12-01, handoff-1130/tc-playtest/FIX-BRIEF.md call 6): the strip's order, kept with the run */
    stripStore: { read: () => layouts.get(STRIP_ORDER_KEY), write(v) { layouts.set(STRIP_ORDER_KEY, v); engine?.save(); }, seed: () => engine?.run?.seed ?? null },
    /* feedback round 1, item 10: where the player left the quiz card, kept with the run beside the strip's order */
    quizStore: { read: () => layouts.get(QUIZ_SPOT_KEY), write(v) { layouts.set(QUIZ_SPOT_KEY, v); engine?.save(); }, seed: () => engine?.run?.seed ?? null } }) : null;
  const el = {
    world: $('world'), page: $('page'), stage: $('stage'), counter: $('counter'), count: $('count'), cur: $('cur'), btn: $('btn'),
    wrap: $('btn-wrap'), lock: $('btn-lock'), pause: $('pause'), wake: $('wake'), resume: $('resume'), gentle: $('gentle'),
    toast: $('l-toast'), fx: $('l-fx'), cards: $('cards'), saveBox: $('save-box'),
  };
  const sideRails = $('l-side').children;
  // The layout lock sits in the HUD row and keeps its state with the dock layouts (ui/dock.js LOCK_COPY).
  const dock = createDock({ doc, rails: { left: sideRails[0], right: sideRails[1] }, strip: $('dock-strip'), onStrip: () => shop?.fit(),
    lock: { host: $('game-controls'), read: () => layouts.get('dock:lock').on === true, write(on) { layouts.set('dock:lock', { on }); engine?.save(); } }, cockpit });
  const LAYERS = { back: 'l-back', wash: 'l-wash', screens: 'l-screens', floaters: 'l-floaters', ticker: 'l-ticker', meters: 'l-meters', banner: 'l-banner', side: 'l-side', over: 'l-over', fx: 'l-fx', toast: 'l-toast', ending: 'l-ending' };
  const cards = createCards(doc, el.cards);
  const motionQuery = win.matchMedia?.('(prefers-reduced-motion: reduce)');
  let gentleOn = !!extras.gentle, initGentle = !!init.gentle, initReduced = !!init.reduced, lighterOn = !!init.caps?.lighter, shmPaced = !!init.caps?.shmCompositor;
  let engine = null, shop = null, purchaseFeel = null, stage = null;
  let started = false, lighterBudget = null, desktopSweep = null;
  let particles = 0, dims = { w: win.innerWidth, h: win.innerHeight };
  let lockUntil = 0, swapUntil = 0, toastEl = null, tickerBusy = 0, tickerAnim = null, tickerHeld = false;
  let downTimer = 0, downAt = -Infinity, mainPress = null, rings = null;
  /* The pressed look (#btn.down) and the spring that moves the button (ui/juice.js) come and go together. */
  const release = () => { el.btn.classList.remove('down'); mainPress?.up(); };
  const skins = [];
  /* Double Wielding (ui/hands.js): one entry per mounted scope, each with its right-hand juice. Empty = left button only. */
  const hands = [];
  const rightHand = (ev, gain) => { if (gain > 0) for (const h of hands) h(ev, gain); };
  let faces = null;
  const tickerQ = [];

  const reduced = () => initReduced || !!motionQuery?.matches;
  const gentle = () => gentleOn || initGentle || reduced();
  const applyGentle = () => {
    doc.body.classList.toggle('gentle', gentle());
    if (gentle()) { stopIconMotion(doc); purchaseFeel?.clear(); }
  };
  const ensureDesktopCalmCss = () => {
    if (shell || doc.getElementById('live-budget-css')) return;
    const st = doc.createElement('style'); st.id = 'live-budget-css';
    st.textContent = LIVE_BUDGET_CSS + '\n'
      + 'body.lighter .adc .bob,body.lighter .adc .vib.buzz,body.lighter .adst-star.boil>i,body.lighter .ck-badge,body.lighter .fz-gold.wink .star,body.lighter .fz-boil.on>i,'
      + 'body.lighter .dk-chip.dk-new .dk-i,body.lighter #fz-tools .fz-door[data-new] svg.ico,body.lighter #goal .row.ready,body.lighter .ck-tag.ready>.ck-badge,'
      + 'body.lighter #ps-more,body.lighter #ps-more:not([hidden]),html[data-ck-arrange] body.lighter #ck-pills .dk-chip,body.lighter .gr .tk.offer,body.lighter .gr .tk.skip,body.lighter .gr .pin,'
      + 'body.lighter .fz-lvl-ready,body.lighter .xq-wob span,body.lighter .mde-tile.deep .mde-face,body.lighter .rs-lane,body.lighter .rs-streak,body.lighter .rs-kart,'
      + 'body.lighter .lp-spit .lp-head,body.lighter .lp-spit .lp-drop,body.lighter .lp-walk,body.lighter .fz-box.live .tag,body.lighter .fz-box.late .glow,body.lighter .sb-tab.foil:not(.still),'
      + 'body.lighter #ps-sky .ps-arm.ready::after,body.lighter #cards .rr.settled:not(.calm) :is(.rr-renew,.rr-twinkle,.rr-freetag,.rr-wmain),'
      + 'body.lighter #main-menu :is(.mm-fly .mm-face,.sd>span,.mm-spiral,.mm-logo,.mm-rows li,.k-wait .mm-tag,.mm-note.unread .mm-dot),body.lighter .td-arrival .td-arrival-spiral,body.lighter .td-wash,'
      + 'body.lighter [data-stray].stray-glitch strong,body.lighter [data-stray].stray-blip strong,body.lighter [data-stray].stray-fade strong,'
      + 'body.shm-paced .adc .bob,body.shm-paced .adc .vib.buzz,body.shm-paced .adst-star.boil>i,body.shm-paced .ck-badge,body.shm-paced .fz-gold.wink .star,body.shm-paced .fz-boil.on>i,'
      + 'body.shm-paced .dk-chip.dk-new .dk-i,body.shm-paced #fz-tools .fz-door[data-new] svg.ico,body.shm-paced #goal .row.ready,body.shm-paced .ck-tag.ready>.ck-badge,'
      + 'body.shm-paced #ps-more,body.shm-paced #ps-more:not([hidden]),html[data-ck-arrange] body.shm-paced #ck-pills .dk-chip,body.shm-paced .gr .tk.offer,body.shm-paced .gr .tk.skip,body.shm-paced .gr .pin,'
      + 'body.shm-paced .fz-lvl-ready,body.shm-paced .xq-wob span,body.shm-paced .mde-tile.deep .mde-face,body.shm-paced .rs-lane,body.shm-paced .rs-streak,body.shm-paced .rs-kart,'
      + 'body.shm-paced .lp-spit .lp-head,body.shm-paced .lp-spit .lp-drop,body.shm-paced .lp-walk,body.shm-paced .fz-box.live .tag,body.shm-paced .fz-box.late .glow,body.shm-paced .sb-tab.foil:not(.still),'
      + 'body.shm-paced #ps-sky .ps-arm.ready::after,body.shm-paced #cards .rr.settled:not(.calm) :is(.rr-renew,.rr-twinkle,.rr-freetag,.rr-wmain),'
      + 'body.shm-paced #main-menu :is(.mm-fly .mm-face,.sd>span,.mm-spiral,.mm-logo,.mm-rows li,.k-wait .mm-tag,.mm-note.unread .mm-dot),body.shm-paced .td-arrival .td-arrival-spiral,body.shm-paced .td-wash,'
      + 'body.shm-paced [data-stray].stray-glitch strong,body.shm-paced [data-stray].stray-blip strong,body.shm-paced [data-stray].stray-fade strong{animation:none!important}\n'
      + 'body.lighter *,body.shm-paced *{transition:none!important}\n'
      + 'body.lighter .dk-chip.dk-new::after,body.lighter #fz-tools .fz-door[data-new]::before,'
      + 'body.shm-paced .dk-chip.dk-new::after,body.shm-paced #fz-tools .fz-door[data-new]::before{animation:none!important;background:none!important}\n'
      + 'body.lighter .expo-worm,body.shm-paced .expo-worm{-webkit-backdrop-filter:none!important;backdrop-filter:none!important}\n'
      + 'body.lighter :is(.adst-shade,.fz-box .shade,.fz-gold .shade,#stage>#l-ticker.on,#shop .row.fate .ico,.gr .tk.fate .ico,.stk-art,.stk-art img,.fz-face .tc-emi-body,.fz-face .tc-emi-art[data-sweet] .tc-emi-body,.expo-eyelids::after),'
      + 'body.shm-paced :is(.adst-shade,.fz-box .shade,.fz-gold .shade,#stage>#l-ticker.on,#shop .row.fate .ico,.gr .tk.fate .ico,.stk-art,.stk-art img,.fz-face .tc-emi-body,.fz-face .tc-emi-art[data-sweet] .tc-emi-body,.expo-eyelids::after){filter:none!important}';
    doc.head.appendChild(st);
  };
  const syncDesktopThrottle = () => {
    if (!started || shell) return;
    const tight = lighterOn || shmPaced;
    if (!HEAT.sweepMs) {
      desktopSweep?.stop?.();
      desktopSweep = startLoopSweep({ doc, win, every: 4500, held: () => engine.paused || engine.suspended });
    }
    if (tight && !lighterBudget) {
      ensureDesktopCalmCss();
      lighterBudget = startLighterBudget({ doc, win, held: () => engine.paused || engine.suspended });
    } else if (!tight && lighterBudget) {
      lighterBudget.stop();
      lighterBudget = null;
    }
    if (!HEAT.loopFps && !doc.hidden) { stopFrame(); scheduleFrame(); }
  };
  const applyLighter = (next) => {
    if (next && next.lighter !== undefined) lighterOn = !!next.lighter;
    if (next && next.shmCompositor !== undefined) shmPaced = !!next.shmCompositor;
    const tight = lighterOn || shmPaced;
    setLighter(lighterOn);
    setShmPaced(shmPaced);
    setMotionDecoderCap(LITE ? 2 : lighterOn ? 2 : 3);
    setVideoDecoderCap(LITE || tight ? 1 : 2);
    doc.body?.classList?.toggle('lighter', lighterOn);
    doc.body?.classList?.toggle('shm-paced', shmPaced);
    if (tight) ensureDesktopCalmCss();
    syncDesktopThrottle();
    if (typeof win?.CustomEvent === 'function') doc.dispatchEvent?.(new win.CustomEvent('fuzz:calm-change'));
  };
  applyLighter();

  /* ---- layers ---- */
  function layer(name, side) {
    if (name === 'credits') return creditsRoot || $('l-credits') || el.fx;
    if (name === 'side') {
      const rails = $('l-side').children;
      if (side === 'left') return rails[0];
      if (side === 'right') return rails[1];
      return rails[0].childElementCount <= rails[1].childElementCount ? rails[0] : rails[1];
    }
    const id = LAYERS[name];
    if (!id) throw new Error(`no layer ${name}`);
    return $(id);
  }

  /* ---- juice: floats, flying lumps, the counter ---- */
  function bumpCounter() {
    if (gentle() || lighterOn || shmPaced || el.counter.hasAttribute('data-score-heat')) return;
    el.counter.animate?.([{ transform: 'scale(1)' }, { transform: 'scale(1.06)' }, { transform: 'scale(1)' }], { duration: 160, easing: 'ease-out' });
  }

  /* Hectic-run round (2026-11-30, handoff-1130/tc-beta-perf lane A): a float is a pooled .fl in #l-fx (fx.js poolTake),
     hidden when idle and taken back with a fresh animation, not a new element per tap; the cap is MAX_PARTICLES as before.
     The lever heat-tapPool=0 on a tune host gives a new one each time. */
  function floatNode(css) {
    const make = () => { const f = doc.createElement('div'); f.className = 'fl'; el.fx.appendChild(f); return f; };
    const f = TAP_POOL ? poolTake(el.fx, make) : make();
    f.style.cssText = css || '';
    return f;
  }
  const floatDone = (f) => { if (TAP_POOL) poolGive(f); else f.remove(); };

  /* look: the passive pops' faint variant (ui/passive-pops.js) { opacity, rise, ms }; a tap pop passes none. */
  function float(x, y, text, css = '', look = null) {
    if (lighterOn || shmPaced || particles >= CONFIG.MAX_PARTICLES) return;
    particles += 1;
    /* lane FULL (2026-11-30): on the phone a pop is centred on its x, and the bouncing copies hit the screen's edges, so a
       wall hit's "+6.2 ×1.2" stood half off the screen at x -10; there it keeps FLOAT_EDGE px from each side
       (the viewport read once, ui/perf.js viewSize: innerWidth is a layout read) */
    if (PHONE_SHELL) x = Math.max(FLOAT_EDGE, Math.min(viewSize().w - FLOAT_EDGE, x));
    const f = floatNode(css);
    setRich(f, text);
    const o = look?.opacity ?? 1, rise = look?.rise ?? 30;
    const a = f.animate([{ transform: `translate(${x}px,${y}px) translate(-50%,0)`, opacity: o }, { transform: `translate(${x}px,${y - rise}px) translate(-50%,0)`, opacity: 0 }], { duration: look?.ms ?? 750, easing: 'ease-out' });
    let done = false;   // finish then cancel would hand a pooled float back twice
    a.onfinish = a.oncancel = () => { if (done) return; done = true; floatDone(f); particles -= 1; };
  }

  /** A lump flies to the counter from where it was earned. owner: who paid (feedback round 2, item A: on the phone cockpit
   *  a timed toy's win flies bigger, on an arc, and is never dropped for the float cap; gentle and reduced still skip it). */
  function paid(amount, at, owner = '') {
    const toy = toyFlies(owner, PHONE_SHELL) && !!at;
    if (!at || lighterOn || shmPaced || (particles >= CONFIG.MAX_PARTICLES && !toy) || gentle()) { bumpCounter(); return; }
    particles += 1;
    const r = frameRect(el.counter);   // this frame's rect (ui/perf.js), no forced layout
    const f = floatNode(toy ? `font-size:${TOY_FLY.px}px;font-weight:700;text-shadow:0 0 3px #000,0 2px 6px #000;` : '');
    f.textContent = `+${whole(amount)}`;
    const to = { x: r.left + r.width / 2, y: r.top + r.height / 2 };
    const a = toy
      ? f.animate(toyFlyFrames(at, to), { duration: TOY_FLY.ms, easing: 'cubic-bezier(.4,0,.6,1)' })
      : f.animate([{ transform: `translate(${at.x}px,${at.y}px)`, opacity: 1 }, { transform: `translate(${to.x}px,${to.y}px)`, opacity: 0.4 }], { duration: 520, easing: 'cubic-bezier(.5,0,.8,.4)' });
    let done = false;
    a.onfinish = a.oncancel = () => { if (done) return; done = true; floatDone(f); particles -= 1; bumpCounter(); };
  }

  function toast(text) {
    toastEl?.remove();
    const t = doc.createElement('div');
    t.className = 'toast';
    setRich(t, text);
    el.toast.style.top = `${el.stage.getBoundingClientRect().bottom - 22}px`;
    el.toast.appendChild(t);
    toastEl = t;
    if (lighterOn || shmPaced) {
      win.setTimeout(() => { if (t.isConnected) t.remove(); }, 2600);
      return;
    }
    t.animate?.([{ opacity: 0 }, { opacity: 1, offset: 0.08 }, { opacity: 1, offset: 0.85 }, { opacity: 0 }], { duration: 2800, fill: 'both' }).finished?.then(() => t.remove(), () => {});
  }

  /* ctx.sayRate: held rates multiply. Thoughts past the rate are dropped, not delayed. */
  const sayRates = new Set();
  let sayOwed = 0;
  const sayRate = () => { let r = 1; for (const h of sayRates) r *= h.r; return r; };
  function holdSayRate(r) {
    const h = { r: Math.min(1, Math.max(0, r)) };
    sayRates.add(h);
    return () => sayRates.delete(h);
  }

  /** One thought at a time crossing the strip. Gentle holds it still and fades it. */
  function say(text) {
    sayOwed += sayRate();
    if (sayOwed < 1) return;
    sayOwed -= 1;
    tickerQ.push(text);
    if (tickerQ.length > 6) tickerQ.shift();
    pumpTicker();
  }
  function pumpTicker() {
    if (tickerBusy || !tickerQ.length) return;
    tickerBusy = 1;
    const host = $('l-ticker');
    const s = doc.createElement('span');
    setRich(s, tickerQ.shift());
    if (lighterOn || shmPaced) {
      // Under SHM compositing or lighter mode, avoid multi-second transform/opacity WAAPI animations (which lock ThreadedCompositor at 60 Hz).
      s.style.cssText = 'position:relative;display:inline-block;max-width:100%;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;';
      host.appendChild(s);
      const showMs = isPhone(win) ? 5000 : 3500;
      win.setTimeout(() => { s.remove(); tickerBusy = 0; pumpTicker(); }, showMs);
      return;
    }
    s.style.cssText = 'position:absolute;left:0;top:0;';
    host.appendChild(s);
    const w = host.clientWidth, tw = s.offsetWidth, phone = isPhone(win);
    const a = gentle()
      ? s.animate([{ opacity: 0 }, { opacity: 1, offset: 0.1 }, { opacity: 1, offset: 0.9 }, { opacity: 0 }], { duration: phone ? 7000 : 4000 })
      : s.animate([{ transform: `translateX(${w}px)` }, { transform: `translateX(${-tw}px)` }], { duration: tickerMs(w, tw, phone) });
    tickerAnim = a;
    a.onfinish = a.oncancel = () => { s.remove(); tickerBusy = 0; if (tickerAnim === a) tickerAnim = null; pumpTicker(); };
    if (!host.dataset.hold) {   // phone: a resting finger holds the thought still (ui/phone.js, styles.css)
      host.dataset.hold = '1';
      host.addEventListener('pointerdown', () => { if (!isPhone(win)) return; tickerHeld = true; tickerAnim?.pause(); });
      const release = () => {
        if (!tickerHeld) return;
        tickerHeld = false;
        if (!engine?.paused && !engine?.suspended && tickerAnim?.playState === 'paused') tickerAnim.play();
      };
      for (const type of ['pointerup', 'pointercancel']) win.addEventListener(type, release, true);
    }
  }

  /* ---- the main button ---- */
  function applySkin() {
    const automatic = skins.reduce((best, s) => (!best || s.seq > best.seq ? s : best), null)?.name || '';
    const run = engine.run;
    const choice = run.store.bubble?.choice;
    const shopActive = skins.some(s => s.scope.item.id === 'bubble');
    const available = choice && shopActive && wardrobeSkins(run,doc.documentElement.hasAttribute('data-combined-preview')).includes(choice);
    const top = available ? choice : automatic;
    faces?.equip(top);
    if (top) el.btn.dataset.skin = top; else delete el.btn.dataset.skin;
  }

  function buttonFor(scope) {
    return {
      el: el.btn,
      skin(name) {
        const entry = { name, scope, seq: engine.seqFor(scope, `skin:${name}`) };
        skins.push(entry);
        applySkin();
        scope.cleanups.add(() => { const i = skins.indexOf(entry); if (i >= 0) skins.splice(i, 1); applySkin(); });
      },
      press() { return engine.tap({ auto: true }); },
      /** A manual press from a bouncing copy of the button (ui/unlocks/basics.js). Only a real, trusted pointer event
       *  counts, so a script, timer or el.click() can never farm it; it then pays and plays exactly like #btn. */
      pressFrom(ev) {
        if (!ev?.isTrusted || ev.button > 0 && !hands.length) return 0;
        const hand = copyHandFor(ev, hands.length > 0);
        if (!hand) return 0;
        const gain = engine.tap({ x: ev.clientX, y: ev.clientY, via: 'copy' });
        if (hand === 'right') rightHand(ev, gain);
        return gain;
      },
      /** Double Wielding: the right mouse button presses #btn and the copies while this scope is mounted. onRight(ev, gain) is juice only. */
      bothHands(onRight = () => {}) {
        hands.push(onRight);
        scope.cleanups.add(() => { const i = hands.indexOf(onRight); if (i >= 0) hands.splice(i, 1); });
      },
      melt(ms = 4000) {
        if (lighterOn || shmPaced) return { finished: Promise.resolve(), cancel() {}, pause() {}, play() {} };
        const d = Math.min(8000, ms);
        const frames = gentle()
          ? [{ opacity: 1 }, { opacity: 0.6 }, { opacity: 1 }]
          : [{ transform: 'none', borderRadius: '0' }, { transform: 'scale(1.08,.72) translateY(14px) skewX(6deg)', borderRadius: '40% 40% 12% 12%' }, { transform: 'scale(.94,1.1) translateY(6px) skewX(-4deg)', borderRadius: '24% 24% 40% 40%' }, { transform: 'none', borderRadius: '0' }];
        const a = el.btn.animate(frames, { duration: d, easing: 'ease-in-out' });
        scope.anims.add(a);
        a.finished?.then(() => scope.anims.delete(a), () => scope.anims.delete(a));
        return a;
      },
      swap(ms = 6000) {
        const d = Math.min(12000, ms);
        const dx = Math.min(180, el.stage.clientWidth / 3);
        el.wrap.style.transform = `translateX(${el.wrap.style.transform.includes('-') ? dx : -dx}px)`;
        swapUntil = engine.real + d;
      },
      lockFor(ms, label = '') {
        lockUntil = engine.real + Math.min(CONFIG.LOCK_MAX_MS, Math.max(0, ms));
        el.btn.classList.add('locked');
        el.lock.hidden = !label;
        el.lock.textContent = brandText(label);
      },
    };
  }

  function tickButton() {
    if (lockUntil && engine.real >= lockUntil) { lockUntil = 0; el.btn.classList.remove('locked'); el.lock.hidden = true; }
    if (swapUntil && engine.real >= swapUntil) { swapUntil = 0; el.wrap.style.transform = ''; }
  }

  /* Trusted left presses on #btn only: the rate the EMI style's bell curve reads (sim/tap-rate.js). */
  const manualTaps = createTapWindow(3000);
  function wireButton() {
    const down = (ev) => {
      const hand = handFor(ev, hands.length > 0);
      if (!hand) return;
      ev.preventDefault?.();
      const via = !ev.isTrusted ? '' : hand === 'left' ? 'hand' : 'right';
      const t = Number.isFinite(ev.timeStamp) && ev.timeStamp > 0 ? ev.timeStamp : win.performance.now();
      let mult = 1;
      if (via === 'hand' && !engine.paused && !engine.suspended) {
        manualTaps.push(t);
        if (el.btn.dataset.skin === 'emi') mult = emiBell(manualTaps.rate(t));
      }
      const gain = engine.tap({ x: ev.clientX, y: ev.clientY, via, mult, t });
      if (gain > 0 && ev.isTrusted && !gentle()) rings?.at(ev.clientX, ev.clientY);   // a soft ring from the finger (ui/juice.js)
      if (hand === 'right') rightHand(ev, gain);
    };
    el.btn.addEventListener('pointerdown', down);
    // round ten: the pressed look follows the finger (ui/press-feel.js), so each press of a fast burst shows on its own
    const lift = () => { if (!el.btn.classList.contains('down')) return; clearTimeout(downTimer); downTimer = setTimeout(release, pressUpDelay(downAt, win.performance.now())); };
    el.btn.addEventListener('pointerup', lift);
    el.btn.addEventListener('pointercancel', lift);
    el.btn.addEventListener('pointermove', (ev) => { if (ev.button >= 0 && hands.length) down(ev); });  // a chord: the other button joins
    el.btn.addEventListener('click', (ev) => { if (ev.detail === 0) engine.tap({ via: 'key' }); });  // keyboard
    el.btn.addEventListener('contextmenu', (ev) => ev.preventDefault());
  }

  /* The spring press (ui/juice.js): the main button squashes on the way down and wobbles back, every other button
   * gets the same spring scaled down, and a soft ring leaves the finger. Gentle Visuals: a dim, no movement. */
  function wireJuice() {
    if (!doc.getElementById('juice-css')) { const st = doc.createElement('style'); st.id = 'juice-css'; st.textContent = PRESS_CSS; doc.head.appendChild(st); }
    doc.documentElement.setAttribute('data-press-spring', '');
    mainPress = createPress(el.btn, { gentle, now: () => win.performance.now() });
    rings = createRings(doc);
    wireSmallPresses(doc, { gentle });
  }

  /** ctx.openLink only works inside a real press. Set while one trusted event is being handled, cleared right after it,
   *  so a timer, an await or a script's el.click() never counts. Pressing the game button or Wake Up does not count
   *  either: tapping to earn must never open a tab. */
  let pressTarget = null;
  function wirePresses() {
    const note = (ev) => {
      if (!ev.isTrusted) return;
      const muting = ev.target.closest?.('#audio-mute') && !audio.muted;
      if (engine && !engine.paused && !engine.suspended && !muting) audio.arm();
      if (ev.type === 'keydown' && ev.key !== 'Enter' && ev.key !== ' ') return;
      pressTarget = ev.target;
      win.setTimeout(() => { pressTarget = null; }, 0);
    };
    for (const type of ['pointerup', 'click', 'keydown']) doc.addEventListener(type, note, true);
  }
  const inPress = () => !!pressTarget && !pressTarget.closest?.('#btn, #game-controls');

  /** Pause and suspend freeze every animation in the world, CSS ones included, and thaw only those they froze, or that were born frozen. */
  let frozen = [];
  const holdLate = (a) => { frozen.push(a); };
  let worldWasInert = false, forkCard = null, clauseCard = null, fateAsk = null;
  function holdWorld(on) {
    if (on) {
      frozen = [el.world, el.cards].flatMap((h) => h.getAnimations?.({ subtree: true }) || []).filter((a) => a.playState === 'running');
      for (const a of frozen) a.pause();
      /* The backdrop stops a mouse. This stops the keyboard: a tile's preview, a collect or a card's button behind the pause card. */
      worldWasInert = !!el.world.inert;
      el.world.inert = true;
      cards.hold(true);   // #cards inert (ui/cards.js), unless its card is one the pause card asked for
    } else {
      for (const a of frozen) {
        if (a.playState !== 'paused') continue;
        if ((lighterOn || shmPaced) && a.effect?.getTiming?.().iterations === Infinity) continue;
        a.play();
      }  // anything cancelled during the pause stays cancelled; infinite loops stay held under calm mode
      frozen = [];
      lighterBudget?.sweep?.();
      if (tickerHeld || tickerAnim?.playState === 'paused') { tickerHeld = false; tickerAnim?.play(); }   // a finger held on the strip as the pause came
      el.world.inert = worldWasInert;
      cards.hold(false);
    }
    if (!forkCard?.closed) forkCard?.hold(on);
  }

  /* ---- shop presses ---- */
  function press(id, row, again = false) {
    const it = engine.item(id);
    if (!it || engine.paused) return;
    const waiting = engine.purchaseHint(id);
    if (waiting) { toast(waiting); return; }
    if (engine.funds(id) < engine.price(id)) { shop.denied(id); return; }
    if (it.options) {
      cards.open({title:it.name,body:it.what,front:true,buttons:[
        ...it.options.map(([key,label])=>({label,onPress:()=>engine.buy(id,key)})),{label:'Later'}]});
      return;
    }
    if (it.kind === 'fork') {
      forkCard = openFork(doc, cards, id, (lane) => { purchaseFeel?.prepare(it, row); engine.choose(id, lane); }, engine.run.prestige?.prepick?.[id]);
      return;
    }
    if (it.kind === 'end' && id !== 'onemore') {
      cards.open({ title: it.name, body: `${it.what} ${it.line}`, front: true, buttons: [{ label: 'Yes', onPress: () => engine.buy(id) }, { label: 'Not yet' }] });
      return;
    }
    /* T&C 1.0.1 (owner 2026-12-02): buying into a set whose ending the player already has asks first whether they want it
     * again (ui/fate-look.js asksAgain). Back ("Pick another"), a tap outside and Escape cancel; Escape is still the pause,
     * which takes the card down with it, so the card never holds panic, pause or the host's Escape. A first run has seen
     * no ending and is never asked. */
    if (!again && asksAgain(engine.life, it, fateOf(engine.run))) {
      if (fateAsk && !fateAsk.closed) return;
      const offs = [
        engine.subscribe('pause', () => fateAsk?.close()),
        engine.subscribe('ending', () => fateAsk?.close()),
        engine.subscribe('suspend', ({ on }) => { if (on) fateAsk?.close(); }),
      ];
      const settle = () => { for (const off of offs) off(); fateAsk = null; };
      fateAsk = cards.open({
        title: FATE_AGAIN.title, body: FATE_AGAIN.body, front: true, dismiss: true, className: 'fate-ask',
        buttons: [
          { label: FATE_AGAIN.yes, onPress: () => { if (!engine.paused && !engine.suspended) press(id, row, true); } },
          { label: FATE_AGAIN.back },
        ],
        onOpen: (dom) => dom.querySelector('.card-buttons button:last-child')?.focus({ preventScroll: true }),
        onClose: settle,
      });
      return;
    }
    /* The terms card (ui/clause.js): accept first, then the purchase lands exactly as before. */
    const riders = ridersOf(id).filter((r) => !owns(engine.run, r) && !asleep(engine.run, r));
    /* Owner 2026-11-07: the terms come once per icon. A repeat buy (another Bouncing Button, a rank of something owned)
     * whose icon the player already bought this run goes straight through. */
    const iconKey = it.iconId || id;
    const seenIcon = Object.keys(engine.run.owned).some((o) => owns(engine.run, o) && (o === iconKey || (engine.item(o) || {}).iconId === iconKey));
    if (CONFIG.TERMS_CARD && !skipsCard(it) && !seenIcon && clauseLines(id, riders).length) {
      if (clauseCard && !clauseCard.closed) return;
      const offs = [
        engine.subscribe('pause', () => dropClause()),
        engine.subscribe('ending', () => dropClause()),
        engine.subscribe('suspend', ({ on }) => { if (on) dropClause(); }),
      ];
      const settle = () => { for (const off of offs) off(); clauseCard = null; };
      const run = engine.run;
      const purchase = run.buys - Object.keys(run.picks).length + 1, laterRun = !!(run.later || run.mood);
      clauseCard = openClause({
        doc, item: it, riders, gentle, purchase, laterRun,
        icon: (() => { try { return iconFor(doc, it); } catch { return null; } })(),
        onAccept: () => {
          settle();
          if (engine.paused || engine.suspended) return;
          purchaseFeel?.prepare(it, row);
          if (!engine.buy(id).ok) { purchaseFeel?.clear(); shop.denied(id); }
          else {
            const n = clauseLines(id, riders).length;
            tally(engine.run, 'terms', n);   // the Living Ad card's terms ACCEPTED
            noteAcceptedTerms(engine.run, id, riders, purchase, laterRun);   // the museum narrator reads back these clauses
            engine.emit('sticker', { key: 'terms', life: true });   // Sticker Book: Signed, Sealed
            if (n >= 3) engine.emit('sticker', { key: 'clause3' });   // Sticker Book: Read the Whole Thing
          }
        },
        onDecline: (line) => { settle(); say(line); engine.emit('sticker', { key: 'decline' }); },   // Sticker Book: Polite No
      });
      clauseCard.settle = settle;
      return;
    }
    purchaseFeel?.prepare(it, row);
    if (!engine.buy(id).ok) purchaseFeel?.clear();
  }
  /** Pause, panic or an ending takes the terms card down. Nothing is bought. */
  function dropClause() {
    const c = clauseCard;
    if (!c || c.closed) return;
    c.close();
    c.settle?.();
  }

  /* ---- pause card ---- */
  let wakeGate = null;   // the intro: Wake Up and Escape have nothing to stop yet, and say so
  let audioControls;
  let options = null;   // the Options view (ui/options.js)
  let toMenu = null;    // hooks.mainMenu: the way back to the main menu, where the build has one
  /* `host`: true for the host's own pause, 'key' for Escape. Both open the card during the intro too (owner
     2026-11-23: Options are there from the first screen); the Wake Up button keeps its line there. */
  function pause(host) {
    audioControls.close();
    if (wakeGate && host !== true && host !== 'key') { wakeGate(); return; }
    if (engine.paused) { el.resume.focus(); return; }
    options?.close();
    shop?.closeTip();
    engine.setPaused(true);
    el.pause.hidden = false;
    const after = engine.life.runs > 0;
    $('save-out').hidden = $('save-in').hidden = !after;
    el.saveBox.hidden = true;
    drawPictureRow();
    el.resume.focus();
    engine.save();
  }
  function drawPictureRow() {
    $('pics-now').textContent = pictureRow(engine.pictures);
    /* The pictures choice beside the theme (ui/niche-card.js): only for a host that names its niches. */
    const niches = nicheRow(engine.pictures, themeNames(engine.run));
    $('niche-row').hidden = !niches;
    $('niche-now').textContent = niches || '';
    $('new-run').hidden = !!wakeGate;   // the intro: no run to start over yet
    $('to-menu').hidden = !toMenu || !!wakeGate || !!doc.body?.classList?.contains('mm-on');   // over the menu itself: no row back to it
    options?.refresh();
  }
  function resume() {
    if (engine.suspended) return;
    options?.close();
    el.pause.hidden = true;
    engine.setPaused(false);
  }

  function wirePause(hooks) {
    const refreshSource = () => { if (!el.pause.hidden) drawPictureRow(); };
    engine.subscribe('pictures', refreshSource);
    engine.subscribe('picture-meter', refreshSource);
    el.wake.addEventListener('click', () => pause());
    el.resume.addEventListener('click', resume);
    $('pics-change').addEventListener('click', () => { if (!engine.suspended) hooks.changePictures?.(drawPictureRow); });
    $('niche-change').addEventListener('click', () => { if (!engine.suspended) hooks.changeNiches?.(drawPictureRow); });
    audioControls = bindAudioControls(doc, audio, extras, () => engine.save());
    options = mountOptions({ doc, win, caps: init?.caps || {}, hosted: !!engine.host?.isHosted, send: (t, f) => engine.host?.send?.(t, f),
      on: (t, fn) => engine.host?.on?.(t, fn), pictures: engine.pictures, expo: expoAllowed(), identity: init?.identity || null, onChange: () => { if (!el.pause.hidden) drawPictureRow(); } });
    if (audio?.mixer) bindDockVolume({ doc, strip: $('dock-strip'), mixer: audio.mixer, avoid: () => $('game-controls')?.getBoundingClientRect?.() || null, pills: () => $('ck-pills') });
    el.gentle.checked = gentleOn;
    el.gentle.addEventListener('change', () => { gentleOn = el.gentle.checked; extras.gentle = gentleOn; applyGentle(); engine.save(); });
    doc.addEventListener('keydown', (e) => {
      if (e.key !== 'Escape') return;
      e.preventDefault();
      if (engine.paused && audioControls.close()) return;
      if (hooks.escapeTaken?.()) return;
      if (engine.paused && options?.close()) return;   // Escape in Options: back to the card
      if (engine.paused) resume(); else pause('key');
    });
    const forget = $('forget');
    forget.addEventListener('click', () => {
      if (forget.dataset.sure) { hooks.forget(); return; }
      forget.dataset.sure = '1';
      forget.textContent = 'Sure. Forget it.';
      setTimeout(() => { forget.dataset.sure = ''; forget.textContent = 'Forget everything'; }, 4000);
    });
    /* New run (owner 2026-11-21): main.js newRun, the same two taps as Forget. Keeps the life save, skips the terms. */
    const again = $('new-run');
    again.addEventListener('click', () => {
      if (engine.suspended || !hooks.newRun) return;   // the host's stop holds the page as it is
      if (again.dataset.sure) { hooks.newRun(); return; }
      again.dataset.sure = '1';
      again.textContent = 'Sure. Start over.';
      setTimeout(() => { again.dataset.sure = ''; again.textContent = 'New run'; }, 4000);
    });
    $('save-out').addEventListener('click', () => { el.saveBox.hidden = false; el.saveBox.readOnly = true; el.saveBox.value = hooks.exportSave(); el.saveBox.select?.(); });
    const inBtn = $('save-in');
    inBtn.addEventListener('click', () => {
      if (!el.saveBox.hidden && !el.saveBox.readOnly && el.saveBox.value) { if (!hooks.importSave(el.saveBox.value)) inBtn.textContent = 'That is not a save'; return; }
      el.saveBox.hidden = false; el.saveBox.readOnly = false; el.saveBox.value = ''; el.saveBox.focus();
      inBtn.textContent = 'Load it';
    });
    /* Main menu: the run is saved and the page starts over, which is where the menu lives. */
    toMenu = hooks.mainMenu || null;
    $('to-menu').addEventListener('click', () => { if (!engine.suspended) toMenu?.(); });
    if (hooks.leave) { const l = $('leave'); l.hidden = false; l.addEventListener('click', hooks.leave); }
    /* Credits: the same link rule as ctx.openLink (real press, hosted = open-url frame, unhosted = new tab). */
    for (const b of el.pause.querySelectorAll('[data-credit]')) {
      b.addEventListener('click', () => openAllowedLink(b.dataset.credit, {
        inPress, hosted: !!engine.host?.isHosted, send: (t, f) => engine.host?.send?.(t, f), win,
      }));
    }
    trimCredits(el.pause, editionState().platform);   // inside a desktop host: no "Get the desktop app"
    mountAccountChip();
    /* The day's online picture meter, beside the chip (web host only, ui/usage-ring.js). */
    const ringRefresh = mountUsageRing({
      doc, win, pictures: engine.pictures, send: (t, f) => engine.host?.send?.(t, f),
      web: init?.caps?.platform === 'web' && !!engine.host?.isHosted,
    });
    engine.subscribe('pictures', ringRefresh);
    engine.subscribe('picture-meter', ringRefresh);
    ringRefresh();
    cockpit?.seatAccount?.();   // the phone cockpit: the chip and the meter go to the pause card (lane FULL, 2026-11-30)
    /* The Depth badge: the Renewal bonuses on hover (ui/depth-badge.js, reads sim/ascension.js). */
    if (renewalAllowed()) mountDepthBadge({ doc, win, life: () => engine.life });   // no Renewal in the small edition
  }

  /* Signed in on the site (app.cclabs.app/tc): the account sits beside the sound button and opens the dashboard.
     The site sends only a display name, never an id or a token. The top controls are outside inPress(), so the
     chip checks that its own click is a real one. */
  function mountAccountChip() {
    const name = typeof init?.identity?.displayName === 'string' ? init.identity.displayName.trim() : '';
    if (!name || init?.caps?.platform !== 'web' || !engine.host?.isHosted || $('account-chip')) return;
    const chip = doc.createElement('button');
    chip.type = 'button';
    chip.id = 'account-chip';
    chip.title = 'Signed in as ' + name + '. Open your CC Labs account.';
    chip.setAttribute('aria-label', chip.title);
    const dot = doc.createElement('i'); dot.setAttribute('aria-hidden', 'true');
    const label = doc.createElement('span'); label.textContent = name.length > 18 ? name.slice(0, 17) + '…' : name;
    chip.append(dot, label);
    chip.addEventListener('click', (ev) => openAllowedLink('https://app.cclabs.app/dashboard', {
      inPress: () => ev.isTrusted, hosted: true, send: (t, f) => engine.host?.send?.(t, f), win,
    }));
    $('game-controls').prepend(chip);
  }

  /* ---- ending ---- */
  function endingFade(_id, { colour, ms } = {}) {
    purchaseFeel?.clear();
    dock.cancelMove();
    doc.body.dataset.tcEnding = 'true';
    /* registry `fadeMs`: a take that already covers the page (Living Ad) shortens the fade nobody sees */
    const dur = Number.isFinite(ms) && ms >= 0 ? Math.min(1600, ms) : 1600;
    return new Promise((res) => {
      const f = doc.createElement('div');
      f.className = 'endfade';
      if (colour) f.style.background = colour;   // an ending row's own fade colour (registry `fadeColour`)
      el.world.appendChild(f);
      const a = f.animate([{ opacity: 0 }, { opacity: 1 }], { duration: dur, easing: 'ease-in', fill: 'forwards' });
      a.onfinish = () => res();
      setTimeout(res, dur + 400);
    });
  }

  let creditsRoot = null;
  function credits(id, { hooks }) {
    dock.cancelMove();
    doc.body.dataset.tcEnding = 'true';
    const run = engine.run, life = engine.life;
    /* The end-of-run card (ui/recap/recap.js, owner 2026-11-09): every ending, no tab bar. The after-run unlocks fill it
     * through ctx.layer('credits'), which answers this root even while the card waits in the queue. */
    creditsRoot = openRunRecap({
      cards, doc, id, run, life, hooks, audio,
      name: init.identity?.displayName || '',
      stats: { time: clock(run.clock), unlocks: Math.max(0, run.order.length - 1) },
      openLink: (url) => openAllowedLink(url, { inPress, hosted: !!engine.host?.isHosted, send: (t, f) => engine.host?.send?.(t, f), win }),
      gentle: () => gentle(),
    });
  }

  /* ---- the loop ---- */
  let shown = -1, lastDraw = 0, lastSave = 0, last = 0;
  function drawCounter() {
    const n = Math.floor(engine.run.fuzz);
    if (n !== shown) { shown = n; writeScore(el.count, whole(n), el.counter.hasAttribute('data-et-score')); shell?.fitCounter(); }
  }
  let refreshCursorShop = null;
  function draw(force) {
    if (force) nextFrame();
    drawCounter();
    const t = win.performance.now();
    if (force || t - lastDraw > 200) { lastDraw = t; shop.draw(); refreshCursorShop?.(); }
  }
  /* Away pay: a hidden tab, a minimised window or a frame off screen draws no frames, so the gap goes to per-second pay
     (ui/away.js, engine.away). A host focus suspend is away too; panic, pause and the end pay nothing. */
  let awayClock = null;
  const backFromAway = (gain) => {
    if (whole(gain) === '0') return;
    /* Themed (owner 2026-11-10): a picked theme words it its own way about 60% of the time. */
    const plain = `While you were away: +${whole(gain)} ${BRAND.currencyPlural}`;
    toast(brandTokens(themed(runThemes(engine.run), 'away', plain).replace('{pay}', whole(gain))));
    draw(true);
  };
  function startAway() {
    awayClock = createAwayClock({ now: () => win.performance.now(), credit: (ms) => engine.away(ms), onBack: backFromAway, capMs: () => engine.awayCap?.() ?? CONFIG.AWAY_CAP_MS });
    win.setInterval(() => { if (awayClock.beat() > 0) engine.save(); }, CONFIG.AWAY_BEAT_MS);
  }
  /* Phone heat (ui/perf.js HEAT, 0 on a desktop): on a phone or tablet the engine, the stage and the page step at most
     loopFps a second, each step taking the whole time since the last one. The frames in between only turn the Loom
     spirals (fx/spiral.js glideSpirals), so the turn still moves on every frame (owner 2026-11-08, judder). With
     hiddenStop the loop stops on a hidden page and starts again when it shows; the away clock pays the gap as before. */
  const loopMs = HEAT.loopFps > 0 ? 1000 / HEAT.loopFps : 0;
  let rafId = 0, paceTimer = 0, glideAt = 0, lastRectAt = 0;
  function scheduleFrame() {
    if (doc.hidden || rafId || paceTimer) return;
    if (HEAT.loopFps > 0 || shell?.toyOpen || doc.body?.dataset?.expo || (!lighterOn && !shmPaced)) {
      rafId = win.requestAnimationFrame(frame);
      return;
    }
    const gap = lighterOn ? 100 : 50;
    paceTimer = win.setTimeout(() => {
      paceTimer = 0;
      if (!doc.hidden && !rafId) rafId = win.requestAnimationFrame(frame);
    }, gap);
  }
  function stopFrame() {
    if (rafId) { win.cancelAnimationFrame(rafId); rafId = 0; }
    if (paceTimer) { win.clearTimeout(paceTimer); paceTimer = 0; }
  }
  function frame(t) {
    rafId = 0;
    if (doc.hidden) return;
    /* A toy open in the phone sheet is never watered down: the page steps at full rate while it is the star. */
    if (HEAT.loopFps > 0 && !shell?.toyOpen && last && t - last < loopMs - 2) {
      rafId = win.requestAnimationFrame(frame);
      const gdt = Math.min(100, t - (glideAt || last));
      glideAt = t;
      if (!engine.paused && !engine.suspended && !engine.stopped) glideSpirals(gdt / 1000 * (engine.speedFactor?.() ?? 1));
      return;
    }
    glideAt = 0;
    // Read the shared FX targets while the page is still clean, cached across desktop frames to avoid Fontconfig layout thrash.
    if (HEAT.loopFps > 0 || !lastRectAt || t - lastRectAt >= 400) { lastRectAt = t; nextFrame(); }
    frameRect(el.btn); frameRect(el.counter);
    const dt = last ? t - last : 16;
    last = t;
    const present = !(engine.suspended && engine.suspendReason === 'focus');
    engine.step(Math.min(dt, awayClock.frame(present)));
    stage?.tick(Math.min(dt, 100));   // small buys get the stage (ui/stage.js)
    tickButton();
    if (!engine.paused && !engine.suspended && !engine.run.ended) faces?.tick();
    draw(false);
    if (t - lastSave > SAVE_EVERY_MS) { lastSave = t; engine.save(); }
    scheduleFrame();
  }

  const ui = {
    doc, win, world: el.world, layer, gentle, reduced, cards, dock, phoneShell: shell, cockpit,
    parts: Object.freeze({ shop: $('shop'), buttonWrap: el.wrap, counter: el.counter, stage: el.stage }),
    bounds: () => dims,
    buttonFor, buttonLocked: () => lockUntil > 0, inPress,
    pressed() { nextFrame(); el.btn.classList.add('down'); mainPress?.down(); downAt = win.performance.now(); clearTimeout(downTimer); downTimer = setTimeout(release, PRESS_TIMER_MS); },
    holdWorld, holdLate,
    paid, float, toast, say, holdSayRate, draw,
    modal: (spec) => cards.open(spec),
    denied: (id) => shop?.denied(id),
    /** The page's opening line goes with the first thing bought. */
    drawPhrase() {
      const p = $('phrase');
      const show = engine.run.order.length <= 1;
      if (p.hidden === !show) return;
      p.hidden = !show;
      shop?.fit();
    },
    showCount(n) { writeScore(el.count, whole(n), el.counter.hasAttribute('data-et-score')); shown = -1; },
    setWakeGate(fn) { wakeGate = fn; },
    getWindowLayout: layouts.get,
    saveWindowLayout(key, value) { layouts.set(key, value); engine?.save(); },
    bought(item) {
      ui.drawPhrase();
      purchaseFeel?.bought(item);
      if (item.kind === 'fork') return;
      if (item.line) toast(item.line);
      bumpCounter();
    },
    ending: endingFade,
    credits: null,
    stage: null,
    pause, resume,
    /** The Options view: its folder pick for the pictures card, and a way straight in for a menu. */
    get options() { return options; },
    openOptions() { pause('key'); if (engine.paused && !el.pause.hidden) options?.open(); },
    applyLighter,
    setInit(f) {
      if (f.gentle !== undefined) initGentle = !!f.gentle;
      if (f.reduced !== undefined) initReduced = !!f.reduced;
      applyGentle();
      if (f.lighter !== undefined || f.shmCompositor !== undefined) applyLighter(f);
    },

    attach(eng, hooks) {
      engine = eng;
      faces = bindButtonFace(el.btn,engine,gentle);
      engine.subscribe('wardrobe-equipped',applySkin);
      refreshCursorShop = bindCursorShop(engine,ui);
      purchaseFeel = createPurchaseFeel({ doc, engine, gentle, reduced, dock });
      ui.stage = stage = createStage({ doc, engine, gentle, reduced });
      shop = createShop({ doc, engine, onPress: press, onReady: (row) => purchaseFeel.ready(row) });
      /* the phone cockpit's power-up strip under the counter: copies of the shop's own tiles, a tap through its door */
      /* lane S (2026-12-01, call 2): on the phone cockpit the Shop button opens the shop's tiles in its sheet, with their
       * names (ui/phone-shop.js); the power-up strip under the counter (ui/phone-ups.js startUps) is not started, so the
       * band it held is the deck (ads, passive cards, two toy tags) */
      if (cockpit) ui.ups = startShopGrid({ doc, win, door: () => shopDoor, host: () => shell?.upsHost, open: () => shell?.open === 'shop', count: (key) => upCount(BY_ID[key], engine.run), layout: () => cockpit?.layout, calm: reduced,
        /* feedback round 1, item 6: the peek's told keys, kept with the run beside the strip's order */
        peekStore: { read: () => layouts.get(PEEK_KEY), write(v) { layouts.set(PEEK_KEY, v); engine?.save(); }, seed: () => engine?.run?.seed ?? null } });
      /* EMI Takeover (owner 2026-11-09): HIVE MIND is the one row EMI may buy herself when the player waited too long
       * (ui/unlocks/themes-b/emi-swarm.js). Free for the player, no terms card; nothing else can be bought this way. */
      doc.addEventListener('fuzz:emi-buys-hive', () => {
        const run = engine.run;
        if (engine.paused || engine.suspended || engine.stopped || run.owned.go_hive || !run.owned.go_corp) return;
        const gift = engine.price('go_hive');
        run.fuzz += gift;
        if (!engine.buy('go_hive').ok) run.fuzz = Math.max(0, run.fuzz - gift);
      });
      ui.credits = (id) => credits(id, { hooks });
      el.cur.textContent = BRAND.currencyPlural;
      wireButton();
      wirePresses();
      wireJuice();
      wirePause(hooks);
      mountStickerBook({ doc, engine, gentle, icon: (d) => iconFor(d, { id: 'sticker-book', iconId: 'b_story' }) });   // the Sticker Book: pause card door, top row door (the icon set's book) + the 'sticker-book' event
      if (renewalAllowed()) mountRenewalMenu({ doc, engine, audio, gentle });   // the Renewal menu: pause card door, bonuses, the Sky mid-run (browse)
      applyGentle();
      motionQuery?.addEventListener?.('change', applyGentle);
      const onResize = () => { nextFrame(); dims = { w: win.innerWidth, h: win.innerHeight }; shop.fit(); };
      win.addEventListener('resize', onResize);
      onResize();
      drawCounter();
      ui.drawPhrase();
      shop.draw();
      shop.fit();
    },
    start() {
      started = true;
      startAway();
      scheduleFrame();
      doc.addEventListener('visibilitychange', () => {
        if (doc.hidden) stopFrame();
        else scheduleFrame();
      });
      if (HEAT.sweepMs) startLoopSweep({ doc, win, every: HEAT.sweepMs, held: () => engine.paused || engine.suspended });
      syncDesktopThrottle();
      /* Rounds eleven and twelve (ui/arrival-guard.js): a card in #cards that arrives inside a burst on the main button takes
         no tap for a moment, on the phone cockpit and on the desktop (owner: "Yes, cards in a burst"). On the cockpit the
         pile also guards the notices it opens (below); the desktop has no pile and its sticker card keeps its corner. */
      if (cockpit || !shell) ui.arrivalGuard = createArrivalGuard({ doc, win });
      if (shell) {
        /* The live budget (ui/live-budget.js): seats for canvases, loops and videos, the sheet's object first. */
        const st = doc.createElement('style'); st.id = 'live-budget-css'; st.textContent = LIVE_BUDGET_CSS; doc.head.appendChild(st);
        ui.liveBudget = startLiveBudget({ doc, win, budget: BUDGET, sheet: () => shell.sheetState(), held: () => engine.paused || engine.suspended });
        /* The pile (ui/pile.js): everything that interrupts comes through one slot above the button, one at a time.
           Lane P (Christmas update): fit passes `opening`, so the cockpit can hold EMI's quiz until it has room. */
        ui.pile = cockpit
          ? startPile({ doc, win, slot: () => cockpit.popupRect(), fit: (w, h, el, opening) => cockpit.popupPlace(w, h, el, opening), emi: () => cockpit.emiAt(), skip: ['#l-banner > *', '#tc-tips > *'], hold: () => cockpit.toyOpen, gone: () => cockpit.popupGone(), gate: autoGate,
            arrive: (el, src) => { if (arrivalGuarded(src)) ui.arrivalGuard?.guard(el, { hold: holdFor(src) }); } })
          : startPile({ doc, win, slot: () => shell.slotRect() });
        ui.cockpit = cockpit;
        cockpit?.mountOptions();
        /* Once per device, a little after the run starts: one card in the queue, one button. Options can show it again. */
        const storage = (() => { try { return win.localStorage; } catch { return null; } })();
        shell.mountNoticeRow({ cards, storage });
        win.setTimeout(() => showPhoneNotice({ cards, storage }), PHONE_NOTICE_DELAY_MS);
      }
    },
    items: ITEMS,
  };
  return ui;
}
