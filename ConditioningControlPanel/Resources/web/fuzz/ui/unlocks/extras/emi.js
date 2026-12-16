import {drawFace, animateEmiFace, FACE_CSS} from './emi-face.js';
export {drawFace} from './emi-face.js';
/* ui/unlocks/extras/emi.js - EMI herself: the art in assets/img/emi with a face drawn on her screen, one per page.
 * Whoever needs her first (em_head, or Watched on its way in) brings her; every other EMI unlock talks to the same one. */

import { dragLine } from '../../../data/content/emi-takeover.js';
import { HOLD_SLOP, railWidth } from '../../dock.js';
import { FONT, h } from './kit.js';
import { emiLayoutKey } from '../../cockpit-rules.js';
import { isChristmas } from '../../../sim/season.js';   // lane X (Christmas): EMI's Santa hat, in season only

/* lane X (Christmas, 2026-12-16): EMI's Santa hat, the pixel hat CCP draws on the same 859 x 869 desk sprite (CCP PR #6259,
 * CCP.Avalonia/Views/Overlays/WinterHats.cs SantaHat.PixelMap), cell for cell: 29 x 23 cells of 10.1 sprite px with its top
 * left at (439.15, -3.48). Drawn as one crisp svg over her sprite, so it sways and squashes with her. Worn by default in
 * season wherever she stands; EMI Hats (emi-unlocks.js em_hat) can swap it. Off season nothing here is built. */
export const SANTA_PIXELS = Object.freeze([
  '...............oo............', '...........ooooLLooo.........', '..........oLRLLLLLLLoo.......', '.........oLLRRRRRLLLLLo......',
  '........oLLLRRRRRRRRRRRo.....', '.......oLLLRRRRRRRRRRRRRo....', '......oLLLLRRRRRRRRRDRRRo....', '......oLLLRRRRRRDDoooDDRRo...',
  '.....oLLLRRRRRRRRDDoooDDRo...', '.....oLLLRRRRRRRRDDoooDDDo...', '....oLLLRRRRRRRRRDDDoooDDo...', '....oLLLRRRRRRRRRRDDoooDWRo..',
  '...oLLLLRRRRRRRRRRDDDooWWWo..', '...oLLLRRRRRRRRRRRDDDoWWWWWo.', '.ooWWLLWWRRRRRRRRRDDDDWWWWWWo', 'oWWWWWWWWWRWWRRWWRRDDDoWWWSSo',
  'oWWWWWWWWWWWWWWWWRRWWDDWSWSo.', '.oWWWWWWWWWWWWWWWWWWWWWWoSo..', '.oWSSWWSSWWWWWWWWWWWWWWWWo...', '.oSooSSooSWSSWWSSWWWWWWWSo...',
  '..o..oo..oSooSSooWWSSWWSo....', '..........o..oo.oSSooSSo.....', '.................oo..oo......',
]);
const SANTA_INK = { o: '#101330', L: '#ff5f73', D: '#a1142f', W: '#ffffff', S: '#c9d8f2', R: '#d92b45' };
/** Where the hat sits on her sprite, in % of the 859 x 869 picture. */
export const SANTA_BOX = Object.freeze({ left: 439.15 / 859 * 100, top: -3.48 / 869 * 100, width: 29 * 10.1 / 859 * 100, height: 23 * 10.1 / 869 * 100 });
/** The hat as an svg: one rect per run of a colour in a row, crisp edges. */
export function santaSvg() {
  let rects = '';
  SANTA_PIXELS.forEach((row, y) => {
    for (let x = 0; x < row.length;) {
      let x2 = x;
      while (x2 < row.length && row[x2] === row[x]) x2++;
      if (row[x] !== '.') rects += `<rect x="${x}" y="${y}" width="${x2 - x}" height="1" fill="${SANTA_INK[row[x]] || SANTA_INK.R}"/>`;
      x = x2;
    }
  });
  return `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 29 23" shape-rendering="crispEdges" preserveAspectRatio="none">${rects}</svg>`;
}
const SANTA_CSS = `.xe-sprite>img.xe-santa{position:absolute;inset:auto;left:${SANTA_BOX.left.toFixed(3)}%;top:${SANTA_BOX.top.toFixed(3)}%;width:${SANTA_BOX.width.toFixed(3)}%;height:${SANTA_BOX.height.toFixed(3)}%;pointer-events:none;image-rendering:pixelated;opacity:0;transition:opacity .45s ease-out;}
.xe-sprite>img.xe-santa[data-on]{opacity:1;}
.xe[data-borrowed] .xe-santa{visibility:hidden;}`;

const POSE = { happy: 'body-idle', glee: 'body-pet', annoyed: 'body-smug', rage: 'body-shock', sleep: 'body-sad' };
const SWAY = ['body-sway1', 'body-sway2', 'body-sway3', 'body-sway4'];
const art = (name) => `assets/img/emi/${name}.png`;
/* She swaps pose every 420 ms. A host that sends no-store would refetch the png on every swap (60 s of sway = 1.4 MB a frame),
 * so each pose is fetched once and kept as a blob url; until it lands the plain path stands in. */
const frames = new Map();
const frame = (name) => {
  if (!frames.has(name)) {
    frames.set(name, art(name));
    fetch(art(name)).then(r => (r.ok ? r.blob() : null)).then(b => { if (b) frames.set(name, URL.createObjectURL(b)); }).catch(() => {});
  }
  return frames.get(name);
};

const CSS = `
.xe{position:absolute;left:0;top:0;transform-origin:0 0;pointer-events:auto;touch-action:none;user-select:none;-webkit-user-select:none;cursor:grab;will-change:transform;}
.xe[data-held]{cursor:grabbing;}
.xe-sprite{position:absolute;inset:0;transform-origin:50% 85%;pointer-events:none;}
.xe-sprite>img{position:absolute;inset:0;width:100%;height:100%;image-rendering:pixelated;pointer-events:none;}
${FACE_CSS}
.xe-h{position:absolute;left:0;right:0;bottom:79%;text-align:center;line-height:1;font-family:"Segoe UI Emoji","Apple Color Emoji","Noto Color Emoji",sans-serif;pointer-events:auto;}
.xe-s{position:absolute;z-index:4;width:max-content;max-width:min(230px,70vw);padding:4px 8px;background:#fff;color:#111;border:1px solid #333;border-radius:7px;font:600 14px/1.2 ${FONT};pointer-events:none;box-shadow:1px 2px 0 rgba(0,0,0,.25);}
.xe-c{position:absolute;display:flex;gap:4px;pointer-events:auto;transition:opacity .18s ease-out;}
.xe:has(.xe-h:not(:empty)){--emi-hat-gap:calc(21% + 24px);}
.xe .xe-c,.xe .xe-s,.xe .xe-t{left:0;}
.xe[data-align-right] :is(.xe-c,.xe-s,.xe-t){left:auto;right:0;}
.xe-c{top:100%;}
.xe[data-above] .xe-c{top:auto;bottom:calc(100% + var(--emi-hat-gap,0px));}
.xe-s,.xe-t{top:calc(100% + var(--emi-gap,4px));transform-origin:left top;}
.xe[data-above] :is(.xe-s,.xe-t){top:auto;bottom:calc(100% + var(--emi-gap,4px) + var(--emi-hat-gap,0px));transform-origin:left bottom;}
.xe[data-align-right] .xe-s{transform-origin:right top;}
.xe[data-align-right][data-above] .xe-s{transform-origin:right bottom;}
.xe-t{--emi-gap:34px;}
.xe-b{min-height:30px;padding:2px 8px;background:#fff;color:#111;border:1px solid #333;border-radius:5px;font:600 13px ${FONT};touch-action:manipulation;white-space:nowrap;}
.xe-t{position:absolute;left:0;font:600 12px ${FONT};color:var(--ink-soft);white-space:nowrap;pointer-events:none;}
@media(hover:hover) and (pointer:fine){
  .xe-c{opacity:.3;}
  .xe:hover>.xe-c,.xe-c:has(:focus-visible){opacity:1;}
}
@media(prefers-reduced-motion:reduce){.xe-c{transition:none;}}
body.gentle .xe-c{transition:none;}
.xe[data-borrowed]{pointer-events:none;cursor:auto;}
.xe[data-borrowed]>:is(.xe-sprite,.xe-c,.xe-s,.xe-t){visibility:hidden!important;pointer-events:none!important;}
`;

let emi = null;

/** The one EMI. A later caller gets the same one. Her elements belong to the scope that brought her. */
export function getEmi(ctx) {
  if (emi?.el.isConnected) return emi;
  ctx.css(CSS);
  const wide = ctx.bounds().w >= 1040;
  /* The phone cockpit (fix round three, 2026-11-29): she stands small at the left foot of the main button and the player
   * can drag her like anywhere else; her spot is kept apart from the desktop's, in reference px, and Tidy sends her home. */
  const ck = ctx.cockpit?.emi || null;
  const baseSize = wide ? 104 : ck ? ck.size : 66;
  let size = baseSize;
  const el = ctx.el('div', `width:${size}px;height:${size}px;z-index:3;font-size:${size / 36}px;`, null, ctx.layer('over'));
  el.className = 'xe';
  el.dataset.emi = '1';
  const sprite = h('div', '', null, el);
  sprite.className = 'xe-sprite';
  const img = h('img', '', null, sprite);
  img.alt = 'EMI';
  img.src = art('body');
  img.draggable = false;
  const face = drawFace(sprite, 'happy');
  animateEmiFace(ctx, face, el);
  const hat = h('div', `font-size:${Math.round(size * 0.42)}px;`, '', sprite);
  hat.className = 'xe-h';
  /* lane X (Christmas): the Santa hat, on by default in season; em_hat may take it off for one of its own and back. */
  let santa = null;
  if (isChristmas()) {
    ctx.css(SANTA_CSS);
    santa = h('img', '', null, sprite);
    santa.className = 'xe-santa';
    santa.alt = '';
    santa.draggable = false;
    santa.src = `data:image/svg+xml,${encodeURIComponent(santaSvg())}`;
    santa.toggleAttribute('data-on', true);
  }
  const controls = h('div', '', null, el);
  controls.className = 'xe-c';
  for (const name of [...Object.values(POSE), ...SWAY, 'body']) frame(name);

  /* Home: bottom-left on a wide screen, tucked left of the counter on a phone. */
  let ctxs = ctx;
  const layoutKey = emiLayoutKey(!!ck);
  let resting = ctx.store.getLayout(layoutKey);
  const legacyQuiz = ck ? {} : ctx.store.getLayout('quiz:_dock1');
  if (!Number.isFinite(resting.x) && !legacyQuiz.attached && Number.isFinite(legacyQuiz.x) && Number.isFinite(legacyQuiz.y)) {
    resting = { x: legacyQuiz.x + 8, y: legacyQuiz.y + 28 };
    ctx.store.setLayout(layoutKey, resting);
  }
  /* on the phone the saved spot is in reference px: read it for this screen, write it back the same way */
  const restingNow = () => (ck && Number.isFinite(resting.x) && Number.isFinite(resting.y) ? ck.fromRef(resting) : resting);
  const rest = (p) => { resting = ck ? ck.toRef(p) : p; ctx.store.setLayout(layoutKey, resting); };
  const placements = new Set();
  let grab = null, lastRide = '';
  const fit = (x, y, scale = 1) => {
    const { w, h } = ctxs.bounds();
    const floor = ck ? ck.bottom() : h - (el.ownerDocument.getElementById('dock-strip')?.offsetHeight || 0);
    return {
      x: Math.round(Math.max(0, Math.min(x, w - size * scale))),
      y: Math.round(Math.max(0, Math.min(y, floor - size * scale))),
    };
  };
  const home = () => {
    const r = restingNow();
    if (Number.isFinite(r.x) && Number.isFinite(r.y)) return fit(r.x, r.y);
    if (ck) { const at = ck.home(); return fit(at.x, at.y); }
    const { w, h } = ctxs.bounds();
    return wide ? fit(railWidth(w) + 126, h - size - 16) : fit(2, Math.max(38, ctxs.button.el.getBoundingClientRect().top - 4));
  };
  const pos = { ...home(), s: 1 };
  let aimBubble = null;   // the phone cockpit places her bubble itself (round five)
  const place = () => {
    el.style.transform = `translate(${pos.x}px,${pos.y}px) scale(${pos.s})`;
    const { w, h } = ctxs.bounds();
    el.toggleAttribute('data-above', pos.y > (wide ? Math.min(130, h / 2) : h / 2));
    el.toggleAttribute('data-align-right', pos.x + size * pos.s / 2 > w / 2);
    for (const align of placements) align();
    aimBubble?.();
  };
  place();

  let mood = 'happy', moodUntil = 0, swayAt = 0, bubble = null, bubbleOff = null, busyPose = false;
  const setPose = (name) => { const url = frame(name); if (img.getAttribute('src') !== url) img.src = url; };
  let petBubble = null;
  const self = {
    el, sprite, img, wide, face, hat, controls, home, pos, place,
    get size() { return size; },
    setQuizScale(scale) {
      const next = Math.round(baseSize * scale);
      if (size === next) return;
      size = next;
      Object.assign(el.style, { width:`${size}px`, height:`${size}px`, fontSize:`${size / 36}px` });
      hat.style.fontSize = `${Math.round(size * .42)}px`;
      Object.assign(pos, self.napping || self.blocking || grab ? fit(pos.x, pos.y, pos.s) : home());
      place();
    },
    onPlace(fn) { placements.add(fn); return () => placements.delete(fn); },
    shift(dx, dy) {
      const p = fit(pos.x + dx, pos.y + dy);
      rest(p);
      self.moveTo(p.x, p.y, 1, 0);
    },
    lastTouch: ctxs.state.clock,
    get held() { return grab !== null; },
    tapFns: new Set(),
    petAt(event, showLine = null) {
      self.lastTouch = ctxs.state.clock;
      petBubble = showLine;
      try { for (const fn of [...self.tapFns]) fn(event); }
      finally { petBubble = null; }
    },
    adopt(c) { ctxs = c; },
    /** lane X (Christmas): the Santa hat on or off (a 450 ms fade, none under Gentle or reduced motion). Answers whether
     *  there is one: off season there is none and this does nothing. */
    santa(on) {
      if (!santa) return false;
      santa.style.transition = ctxs.gentle || ctxs.reduced ? 'none' : '';
      santa.toggleAttribute('data-on', !!on);
      return true;
    },
    get hasSanta() { return !!santa; },
    /** lane DRESS (Christmas round 2): is the Santa hat on her right now? Her copies in the themed scenes read this
     *  (themes-b/emi-kit.js copiesWearSanta), so they wear it exactly when she does. Hidden while borrowed, still worn. */
    get santaOn() { return !!santa?.hasAttribute('data-on'); },
    /* Mood for ms, then back to happy. No ms: until the next mood call. */
    mood(m, ms = 0) {
      mood = m;
      moodUntil = ms ? ctxs.state.clock + ms : 0;
      face.dataset.m = m;
      setPose(POSE[m] || 'body');
    },
    get currentMood() { return mood; },
    /* The EMI Takeover borrows her: its main sprite stands where she stood and she is hidden (the sprite, her buttons
     * and bubbles; a question card anchored to her stays). While borrowed she says nothing and takes no grab or tap;
     * the lane features check `borrowed` and stand down. Released, she is back where she was. */
    borrowed: false,
    borrow(on) {
      on = !!on;
      if (self.borrowed === on) return;
      self.borrowed = on;
      el.toggleAttribute('data-borrowed', on);
      if (on) { cancel(); bubbleOff?.(); bubble?.remove(); bubble = null; return; }
      self.lastTouch = ctxs.state.clock;
      place();
    },
    say(text, ms = 3000) {
      if (self.borrowed) { petBubble?.(text); return; }
      bubbleOff?.();
      bubble?.remove();
      bubble = h('div', '', ctxs.brand.text(text), el);
      bubble.className = 'xe-s';
      const scale = 1 / (pos.s || 1);
      bubble.style.transform = `scale(${scale})`;
      bubble.style.setProperty('--emi-gap', controls.childElementCount && controls.style.display !== 'none' ? '34px' : '4px');
      const b = bubble;
      /* Round five, the phone cockpit: above her, inside the screen and off the main button (FIX5-BRIEF.md shot 3) */
      if (ck?.bubble) {
        aimBubble = () => {
          if (!b.isConnected) return;
          const s = pos.s || 1, me = { x: pos.x, y: pos.y, w: size * s, h: size * s };
          b.style.maxWidth = '';
          let at = ck.bubble(me, b.offsetWidth, b.offsetHeight);
          // too wide for the column beside the button: narrowed to it, measured again, placed again
          if (at.w) { b.style.maxWidth = `${at.w}px`; at = ck.bubble(me, b.offsetWidth, b.offsetHeight); }
          Object.assign(b.style, { left: `${Math.round((at.x - pos.x) / s)}px`, top: `${Math.round((at.y - pos.y) / s)}px`, right: 'auto', bottom: 'auto', transformOrigin: 'left top' });
        };
        aimBubble();
      }
      ctxs.anim(b, [{ opacity: 0, translate: '0 6px' }, { opacity: 1, translate: '0 0' }], { duration: 160, easing: 'ease-out' });
      bubbleOff = ctxs.after(ms, () => { b.remove(); if (bubble === b) bubble = null; });
    },
    /* Move in one go; the transition is the tween. */
    moveTo(x, y, s = 1, ms = 420) {
      Object.assign(pos, fit(x, y, s), {s});
      el.style.transition = ctxs.gentle ? 'none' : `transform ${ms}ms ease-in-out`;
      place();
    },
    goHome(ms) { if (!grab) { const p = home(); self.moveTo(p.x, p.y, 1, ms); } },
    wiggle() {
      if (ctxs.gentle) return;
      ctxs.anim(img, [{ transform: 'rotate(-5deg)' }, { transform: 'rotate(5deg)' }, { transform: 'none' }], { duration: 260 });
    },
    setBusy(v) { busyPose = v; },
    tick() {
      const t = ctxs.state.clock;
      if (moodUntil && t >= moodUntil) self.mood('happy');
      if (mood !== 'happy' || busyPose || ctxs.gentle || t < swayAt) return;
      swayAt = t + 420;
      setPose(SWAY[Math.floor(t / 420) % SWAY.length]);
    },
  };
  const boundsChange = () => {
    if (grab) return;
    if (self.napping || self.blocking) Object.assign(pos, fit(pos.x, pos.y, pos.s));
    else Object.assign(pos, home());
    place();
  };
  el.addEventListener('pointerdown', ev => {
    if (ctxs.paused || grab || self.borrowed || ev.button !== 0 || !ev.isPrimary || ev.target.closest('button,input,textarea,select,a,.xe-c,[data-dock-interactive]')) return;
    ev.preventDefault();
    const transform = new DOMMatrixReadOnly(getComputedStyle(el).transform);
    const world = new DOMMatrixReadOnly(getComputedStyle(ctx.world).transform);
    grab = {
      id: ev.pointerId, x: ev.clientX, y: ev.clientY, left: transform.e, top: transform.f,
      scale: transform.a, world: world.inverse(), previous: { ...pos }, moved: false,
      tapBody: !ev.target.closest('.xq-dock'),
    };
    self.lastTouch = ctxs.state.clock;
    el.setPointerCapture(ev.pointerId);
  });
  const track = ev => {
    if (!grab || ev.pointerId !== grab.id || ctxs.paused) return;
    const dx = ev.clientX - grab.x, dy = ev.clientY - grab.y;
    if (!grab.moved && Math.hypot(dx, dy) <= HOLD_SLOP) return;
    if (!grab.moved) {
      // A new grab can interrupt her walk in or her return from a nap.
      for (const animation of el.getAnimations()) animation.cancel();
      el.style.transition = 'none';
      el.setAttribute('data-held', '');
      grab.moved = true;
      if (grab.tapBody) {
        lastRide = dragLine(false, lastRide);
        if (!self.napping && !self.blocking) self.mood('glee', 1400);
        self.say(lastRide, 2100);
      }
      pos.s = grab.scale;
    }
    const delta = new DOMPoint(dx, dy, 0, 0).matrixTransform(grab.world);
    Object.assign(pos, fit(grab.left + delta.x, grab.top + delta.y, pos.s));
    self.lastTouch = ctxs.state.clock;
    place();
  };
  const finish = ev => {
    if (!grab || (ev && ev.pointerId !== grab.id)) return;
    const released = ev?.type === 'pointerup' && !ctxs.paused;
    if (released) track(ev);
    const { id, moved, previous, tapBody } = grab;
    grab = null;
    el.removeAttribute('data-held');
    if (el.hasPointerCapture(id)) el.releasePointerCapture(id);
    if (moved) {
      if (released) rest(fit(pos.x, pos.y));
      if (!self.napping && !self.blocking) self.goHome(0);
      else if (!released) self.moveTo(previous.x, previous.y, previous.s, 0);
    } else if (released && tapBody) {
      self.petAt(ev);
    }
  };
  el.addEventListener('pointermove', track);
  for (const type of ['pointerup','pointercancel','lostpointercapture']) el.addEventListener(type, finish);
  const cancel = () => finish(null);
  const win = el.ownerDocument.defaultView;
  for (const type of ['pause','suspend','ending']) ctx.on(type, cancel);
  win.addEventListener('resize', boundsChange);
  win.addEventListener('blur', cancel);
  /* Tidy on the phone: her saved spot goes and she walks home (unless she is napping or sitting on the button) */
  const offTidy = ck?.onTidy?.(() => {
    resting = {}; ctx.store.setLayout(layoutKey, {});
    if (!self.napping && !self.blocking) self.goHome(320);
  });
  ctx.cleanup(() => {
    cancel();
    offTidy?.();
    win.removeEventListener('resize', boundsChange);
    win.removeEventListener('blur', cancel);
  });
  el.addEventListener('contextmenu', (ev) => ev.preventDefault());
  emi = self;
  return self;
}

/** The EMI on the page, or null. Never brings her (her elements belong to the scope that did). */
export const liveEmi = () => (emi?.el.isConnected ? emi : null);

/** Register a tap handler that dies with this unlock. */
export function onEmiTap(ctx, e, fn) {
  e.tapFns.add(fn);
  return { off() { e.tapFns.delete(fn); } };
}

export { CSS as EMI_CSS };
