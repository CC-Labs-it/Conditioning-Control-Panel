/* ui/arrival-guard.js - round eleven (owner: "If a noti comes like the sticker one, add a guard so we dont insta dismiss
 * while clicking on the button"). A surface that shows up unasked and answers a tap (the sticker announcement, the pile's
 * cards, a card over the page) takes no tap for a short while after it arrives, and for as long as a burst of presses on
 * the main button that began before it keeps going, up to a ceiling. While it is guarded the surface and everything in it
 * let a tap through (pointer-events none), so a tap aimed at the main button under it still presses the main button, and
 * it is drawn a little dimmed. Phone cockpit only (ui/app.js). */

/** minMs: no tap counts this soon after it arrives (its arrival tween is about this long, and a thumb that was already
 *  coming down lands within it). quietMs: a burst is over once the main button has had no press for this long (presses
 *  at 3 a second or faster are about 330 ms apart). ceilMs: however long the burst goes on, the surface takes taps this
 *  long after it arrived, so a player who never stops can reach it by aiming at it. */
export const ARRIVAL = Object.freeze({ minMs: 600, quietMs: 400, ceilMs: 1200 });
export const GUARD_ATTR = 'data-arrival-guard';
export const ARRIVAL_CSS = `[${GUARD_ATTR}], [${GUARD_ATTR}] * { pointer-events: none !important; }
[${GUARD_ATTR}]:not(.stk-note) { opacity: .82; }`;   /* owner 2026-12-01: the sticker note stays solid while guarded */

/** Pure: when a surface that arrived at arrivedAt starts taking taps. lastPress = the last press of the main button,
 *  burstStart = when the burst it belongs to began (both on one clock, -Infinity for none). */
export function guardEnd({ arrivedAt = 0, lastPress = -Infinity, burstStart = -Infinity } = {}, a = ARRIVAL) {
  const inBurst = burstStart < arrivedAt && lastPress >= arrivedAt - a.quietMs;
  const end = inBurst ? Math.max(arrivedAt + a.minMs, lastPress + a.quietMs) : arrivedAt + a.minMs;
  return Math.min(end, arrivedAt + a.ceilMs);
}
/** Pure: the burst a press at t belongs to. Answers the new { lastPress, burstStart }. */
export const notePress = ({ lastPress = -Infinity, burstStart = -Infinity } = {}, t, a = ARRIVAL) =>
  ({ lastPress: t, burstStart: t - lastPress > a.quietMs ? t : burstStart });
/** Pure: is a burst running at `now` that began before `at` (a card the player did not ask for arrives in it). */
export const inBurstAt = ({ lastPress = -Infinity, burstStart = -Infinity } = {}, at, a = ARRIVAL) => burstStart < at && lastPress >= at - a.quietMs;

/** Watches the main button's presses (#btn, read only) and guards surfaces as they arrive. guard(el, { onlyInBurst })
 *  answers a release; onlyInBurst = guard only when it arrives inside a burst (a card the player may have asked for). */
export function createArrivalGuard({ doc, win = doc.defaultView, now = () => win.performance.now(), a = ARRIVAL } = {}) {
  if (!doc.getElementById('arrival-guard-css')) { const st = doc.createElement('style'); st.id = 'arrival-guard-css'; st.textContent = ARRIVAL_CSS; doc.head.appendChild(st); }
  let presses = { lastPress: -Infinity, burstStart: -Infinity };
  const onDown = (ev) => { if (ev.target?.closest?.('#btn')) presses = notePress(presses, now(), a); };
  doc.addEventListener('pointerdown', onDown, true);
  const stats = { guarded: 0, released: 0 };
  /** hold: a floor in ms on top of the rules above, whatever the burst does (HOLD_MS, a sticker note: owner 2026-11-30). */
  function guard(el, { onlyInBurst = false, hold = 0 } = {}) {
    if (!el) return () => {};
    const arrivedAt = now();
    if (onlyInBurst && !inBurstAt(presses, arrivedAt, a)) return () => {};
    el.setAttribute(GUARD_ATTR, '');
    stats.guarded++;
    let timer = 0, done = false;
    const release = () => { if (done) return; done = true; win.clearTimeout(timer); el.removeAttribute(GUARD_ATTR); stats.released++; };
    const tick = () => {
      if (done) return;
      if (!el.isConnected) { release(); return; }
      const end = Math.max(guardEnd({ arrivedAt, ...presses }, a), arrivedAt + hold);
      const left = end - now();
      if (left <= 0) release(); else timer = win.setTimeout(tick, Math.max(16, left));
    };
    tick();
    return release;
  }
  /* A card over the page (ui/cards.js puts each one in #cards) is guarded when it arrives inside a burst. */
  const cardsHost = doc.getElementById('cards');
  const mo = cardsHost && win.MutationObserver ? new win.MutationObserver((ms) => {
    for (const m of ms) for (const n of m.addedNodes) if (n.nodeType === 1) guard(n, { onlyInBurst: true });
  }) : null;
  mo?.observe(cardsHost, { childList: true });
  /* Round sixteen: a Mystery Box that falls onto the phone cockpit inside a burst is guarded the same way (#ck-boxes). */
  const boxHost = doc.getElementById('ck-boxes');
  if (boxHost && mo) mo.observe(boxHost, { childList: true });
  return {
    guard, stats,
    get presses() { return { ...presses }; },
    stop() { doc.removeEventListener('pointerdown', onDown, true); mo?.disconnect(); },
  };
}

/** Which of the pile's sources (ui/pile.js PILE_SOURCES) are guarded: every one a tap answers. EMI's speech hangs on EMI
 *  (inline) and the floating lines take no tap, so they are left alone. */
export const GUARDED_SOURCES = Object.freeze(['.xq-dock', '#l-over > [data-fz-owner^="o_"]', '#l-toast > .toast', '#stk-notes > .stk-note']);
/** Owner 2026-11-30 (phone beta): "a Popup of the Sticker book appear, but since we are mashing the button we just insta
 *  dismiss it, put a guard so those popups stay for about 2 sec at least". The burst rule's 1.2 s ceiling let a mashing
 *  thumb through, so a sticker note takes no tap for its first 2 s however the presses go. */
export const HOLD_MS = Object.freeze({ '#stk-notes > .stk-note': 2000 });
export const holdFor = (src) => (src && HOLD_MS[src.sel]) || 0;
export const arrivalGuarded = (src) => !!src && !src.inline && GUARDED_SOURCES.includes(src.sel);
