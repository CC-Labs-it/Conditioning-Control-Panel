/* Lanes: trunk look side. Bulky entries live in ./basics/. See ENGINE.md. */

import look from './basics/look.js';
import { mountScoreHeat } from './basics/score-heat.js';
import look2 from './basics/look2.js';
import trunk from './basics/trunk.js';
import side from './basics/side.js';
import side2 from './basics/side2.js';
import { btnCenter, fresh, rings } from './basics/fx.js';
import { createTapPhrase } from './basics/tap-feel.js';

import { bindBounce, FACE_CSS } from '../bouncing-art.js';
import { createJelly, jellyShape, JELLY_PRESS, PRESS_KICK, WALL_KICK } from './basics/jelly.js';
import { createOrbits, snapDiag } from './basics/pair-orbit.js';
import { STRAY_WORDS, THEME_STRAY_WORDS } from '../../data/content/side.js';
import { capPlan, capsFor, markStandIn, STAND_IN_CSS } from '../phone-caps.js';   // small edition on a phone: at most 4 drawn
import { createRallyBadge, rallyTag, RALLY_CSS } from './basics/rally.js';
import { rallyStep, rallyRatio } from '../../sim/economy.js';
import { CONFIG } from '../../data/config.js';
import { bounceFloor, riseTo } from '../cockpit-rules.js';   // feedback round 1, item 4
import { isLighter, isShmPaced } from '../perf.js';

/* Owner 2026-11-08: the little copies read plain triggers; once a theme is picked they glitch over to that theme's words
 * (and a Second Theme's). A word changes every second wall hit. Gentle and reduced motion swap with a plain fade. */
const STRAY_CSS = `
[data-stray][data-bounce-art=dvd] strong { display:block; }
[data-stray].stray-glitch strong { text-shadow: 2px 0 #ff2bd6, -2px 0 #2bf0ff; animation: stray-glitch .48s steps(6) 1; }
[data-stray].stray-blip strong { text-shadow: 1px 0 #ff2bd6, -1px 0 #2bf0ff; animation: stray-glitch .22s steps(3) 1; }
@keyframes stray-glitch { 0% { clip-path: inset(0 0 58% 0); translate: -3px 0; } 20% { clip-path: inset(42% 0 18% 0); translate: 3px 0; }
  40% { clip-path: inset(8% 0 52% 0); translate: -2px 0; } 60% { clip-path: inset(62% 0 0 0); translate: 2px 0; } 80% { clip-path: inset(0 0 30% 0); translate: -1px 0; } 100% { clip-path: inset(0); translate: 0 0; } }
[data-stray].stray-fade strong { animation: stray-fade .3s ease-out 1; }
@keyframes stray-fade { from { opacity: 0; } to { opacity: 1; } }
body.phone-cockpit [data-stray]::before { content: ''; position: absolute; left: 50%; top: 50%; width: max(100%, 44px); height: max(100%, 44px); transform: translate(-50%, -50%); }
`;
const GLYPHS = '#%&@$*?!/<>=+01';
/** The run's themes (picked, plus a Second Theme), as keys of THEME_STRAY_WORDS. */
function strayThemes(ctx) {
  const first = ctx.pick('f5'), second = ctx.has('taste2') ? ctx.state.store?.taste2?.theme : null;
  return [first, second].filter((t, i, all) => t && Object.hasOwn(THEME_STRAY_WORDS, t) && all.indexOf(t) === i);
}

const CORNER_NEAR = 6;
/** The phone cockpit draws its one Bouncing Button copy at this share of its size (fix round three, 2026-11-29: the
 *  owner found it too big on a phone). Its press area never drops under 44 px (STRAY_CSS). Desktop and iPad: 1. */
export const PHONE_COPY_SIZE = 0.67;
const onCockpit = (ctx) => !!ctx.world?.ownerDocument?.body?.classList?.contains('phone-cockpit');

/** One bouncing button. Speed is set from the page size so every screen gets the same wall hits per second. */
function bouncer(ctx,index,share=null,present=()=>false) {
  /* Owner 2026-11-08: every copy presses like the main button. Only its own small box takes the pointer; a trusted
   * pointerdown goes through ctx.button.pressFrom (ui/app.js), the same engine.tap #btn uses, at the copy's position. */
  const el = ctx.el('div','position:absolute;left:0;top:0;will-change:transform;pointer-events:auto;touch-action:manipulation;cursor:pointer;user-select:none;-webkit-user-select:none;');
  el.dataset.stray = '1';
  let pressAt = -1;
  el.addEventListener('pointerdown', (ev) => {
    if (ev.button !== 0 && ev.button !== 2) return;
    ev.preventDefault?.();
    if (ctx.button.pressFrom?.(ev) > 0) pressAt = 0;
  });
  el.addEventListener('contextmenu', (ev) => ev.preventDefault());
  /* `shown` is the theme set the words follow: a fresh pick waits for its turn below, so the glitch is never under the reveal. */
  let shown = strayThemes(ctx), key = shown.join(), hits = 0, wordAt = index * 5, scrambleTimer = 0, clearTimer = 0;
  const pickWord = () => { const list = shown.length ? shown.flatMap((t) => THEME_STRAY_WORDS[t]) : STRAY_WORDS; wordAt = (wordAt + 1 + Math.floor(Math.random() * 3)) % list.length; return list[wordAt]; };
  const art = bindBounce(ctx,el,{index,caption:pickWord(),shrink:()=>(onCockpit(ctx)?PHONE_COPY_SIZE:1)});
  /* The rally (sim/economy.js rallyStep): this copy's own multi, climbing while the player presses. */
  let rally = 1;
  const badge = createRallyBadge(ctx, el);
  /** Swap the word. Crossing into a theme (or adding a second) scrambles and glitches; later theme words blip; Gentle fades. */
  const swap = () => {
    const live = strayThemes(ctx);
    if (shown.length && live.join() !== shown.join()) shown = live;   // a Second Theme picked later
    const now = shown.join(), crossed = now !== key;
    key = now;
    const next = pickWord();
    clearTimeout(scrambleTimer); clearTimeout(clearTimer);
    el.classList.remove('stray-glitch', 'stray-blip', 'stray-fade');
    const cls = el.dataset.bounceArt !== 'dvd' || isLighter() || isShmPaced() ? '' : ctx.gentle || ctx.reduced ? 'stray-fade' : crossed ? 'stray-glitch' : now ? 'stray-blip' : '';
    if (!cls) { art.setCaption(next); return; }
    void el.offsetWidth;
    el.classList.add(cls);
    clearTimer = setTimeout(() => el.classList.remove(cls), 520);
    if (cls !== 'stray-glitch') { art.setCaption(next); return; }
    const label = el.querySelector('strong');
    let n = 0;
    const scramble = () => {
      if (++n > 5 || !label) { art.setCaption(next); return; }
      art.setCaption(Array.from(next, (ch) => (ch === ' ' ? ' ' : GLYPHS[Math.floor(Math.random() * GLYPHS.length)])).join(''));
      scrambleTimer = setTimeout(scramble, 70);
    };
    scramble();
  };
  /* The theme pick turns every copy over once the theme reveal has cleared (about 4.5 s), staggered a little. A Second Theme shows on the next swap. */
  ctx.on('fork', ({ fork }) => { if (fork === 'f5') ctx.after(4500 + index * 90, () => { shown = strayThemes(ctx); swap(); }); });
  /* A Second Theme joins on its next word, with the same glitch. */
  ctx.on('buy', ({ item }) => { if (item?.id === 'taste2') ctx.after(4500 + index * 90, () => { shown = strayThemes(ctx); swap(); }); });
  const initial = art.sync();
  const b = ctx.bounds();
  const main = ctx.button.el.getBoundingClientRect?.();
  let x = Math.min(b.w - initial.w, Math.max(0, (main?.left ?? b.w / 2) - 10));
  let y = Math.min(b.h - initial.h, Math.max(0, (main?.top ?? b.h / 2) - 30));
  const sign = () => (ctx.rng() < 0.5 ? -1 : 1);
  const a = 0.8 + ctx.rng() * 0.4;
  let dx = sign() * a, dy = sign() * (2 - a);
  const inks = ['var(--accent)','var(--accent-2)','var(--ink)'];
  let ink = index % inks.length;
  let lastTf = `translate(${Math.round(x * 2) / 2}px,${Math.round(y * 2) / 2}px)`;
  el.style.transform = lastTf;
  /* Wall feel (owner 2026-11-08), spaced out by rows the copies already have; owner 2026-11-20 made every copy elastic.
   * Each copy is a jelly on two damped springs (ui/unlocks/basics/jelly.js): every wall hit squashes it flat against the
   * wall and it wobbles back in a few overshoots, a press squeezes it in and it boings out. Wall Pop makes the wall
   * squash deeper, Corner Bonus adds a rotation wobble. Little EMIs (and a copy of an EMI face) get both and flinch on
   * each hit. Gentle and reduced motion: a plain bounce, no squash. */
  let hitAt = -1, hitAxis = 'x', hitOrigin = '50% 50%', origin = '', flinch = 0;
  const WOBBLE_S = .6;
  const wall = createJelly(), squeeze = createJelly(JELLY_PRESS);
  /* The squash pivots on the wall it hit, so the flattened side stays on the wall instead of lifting off it. */
  const pivot = (o) => { if (o !== origin) { origin = o; el.style.transformOrigin = o; } };
  const emiCopy = () => el.dataset.bounceArt === 'emi' || Boolean(el.querySelector('.xe-f'));
  /** A wall or a copy hit: kick the wall spring, harder with Wall Pop or for an EMI copy. */
  const thump = () => wall.kick(emiCopy() || ctx.has('wallpop') ? WALL_KICK.pop : WALL_KICK.plain);
  function feel(dt) {
    if (ctx.gentle || ctx.reduced) { hitAt = pressAt = -1; wall.reset(); squeeze.reset(); return ''; }
    if (pressAt === 0) { squeeze.kick(PRESS_KICK); pressAt = -1; }
    let sx = 1, sy = 1, rot = 0;
    const s = wall.step(dt), p = squeeze.step(dt);
    if (hitAt >= 0) {
      hitAt += dt;
      if ((emiCopy() || ctx.has('corner')) && hitAt < WOBBLE_S) rot = 7 * Math.exp(-hitAt * 7) * Math.sin(hitAt * 34) * (dx * dy < 0 ? -1 : 1);
      if (hitAt >= WOBBLE_S && !wall.moving()) hitAt = -1;
    }
    if (s) {
      const { along, across } = jellyShape(s);
      if (hitAxis === 'x') { sx = along; sy = across; } else if (hitAxis === 'y') { sx = across; sy = along; } else sx = sy = (along + across) / 2;
    }
    pivot(hitAt >= 0 || wall.moving() ? hitOrigin : '50% 50%');
    if (p) { sx *= 1 - p; sy *= 1 - p; }
    return sx === 1 && sy === 1 && !rot ? '' : ` rotate(${rot.toFixed(2)}deg) scale(${sx.toFixed(3)},${sy.toFixed(3)})`;
  }
  /** An EMI copy flinches on a wall hit (shocked pose and face), then goes back. Never under Gentle or reduced motion. */
  function react() {
    if (ctx.gentle || ctx.reduced || !emiCopy()) return;
    const img = el.dataset.bounceArt === 'emi' ? el.querySelector('img') : null;
    const faces = [...el.querySelectorAll('.xe-f')];
    if (!flinch) {
      const src = img?.getAttribute('src');
      if (img) img.src = 'assets/img/emi/body-shock.png';
      for (const f of faces) f.paint?.('>_<');
      /* data-flinch holds a face copy's live mirroring (ui/bouncing-art.js) until the flinch is over. */
      el.dataset.flinch = '1';
      flinch = { restore() { delete el.dataset.flinch; if (img && src && img.isConnected) img.src = src; for (const f of faces) f.paint?.(f.dataset.m === 'annoyed' ? '¬_¬' : f.dataset.m === 'rage' ? '>_<' : '0_0'); } };
    }
    clearTimeout(flinch.timer);
    flinch.timer = setTimeout(() => { flinch.restore(); flinch = 0; }, 380);
  }
  /* Last frame's size and px-per-unit, for the pair spiral (ui/unlocks/basics/pair-orbit.js) that runs before each step. */
  let lastW = 0, lastH = 0, ux = 0, uy = 0;
  return {
    el,
    /** Centre and px/s velocity, or null before the first step or while the copy cannot move. */
    body() {
      if (!(ux > 0 && uy > 0) || !el.isConnected) return null;
      return { x: x + lastW / 2, y: y + lastH / 2, vx: dx * ux, vy: dy * uy, w: lastW, h: lastH };
    },
    /** Take a body back after the spiral turned or pushed it. */
    apply(b) {
      if (!b || !(ux > 0 && uy > 0)) return;
      x = b.x - lastW / 2; y = b.y - lastH / 2;
      dx = b.vx / ux; dy = b.vy / uy;
    },
    /** A spiral ended: back to the usual diagonal lean and wall-hit rate. */
    settle() { [dx, dy] = snapDiag(dx, dy); },
    /** Touched another copy: the wall feel on the touching side, and an EMI flinch. */
    bump(axis, nx, ny) {
      if (ctx.gentle || ctx.reduced) return;
      hitAt = 0; hitAxis = axis;
      hitOrigin = axis === 'x' ? `${nx > 0 ? '100%' : '0%'} 50%` : `50% ${ny > 0 ? '100%' : '0%'}`;
      thump();
      react();
    },
    step(dt) {
      const {w:W,h:H} = art.sync();
      badge.keep();
      const { w, h: fullH } = ctx.bounds();
      const h = bounceFloor(fullH, ctx.cockpit?.layout);   // feedback round 1, item 4: the phone strip's top is the floor
      const r = ctx.rates().walls * (ctx.gentle ? 0.5 : 1);
      lastW = W; lastH = H; ux = r * 0.5 * (w - W); uy = r * 0.5 * (h - H);
      // feedback round 1, item 4: a copy already under the strip's top (read before this step's move) comes back up, no wall hit
      const rise = h < fullH && y > h - H + 1;
      // Half the hits on each axis: speed = hits/s * travel / 2.
      x += dx * r * 0.5 * (w - W) * dt;
      if (rise) { y = riseTo(y, h - H, dt); dy = -Math.abs(dy); } else
      y += dy * r * 0.5 * (h - H) * dt;
      let hx = false, hy = false;
      if (x < 0) { x = 0; dx = Math.abs(dx); hx = true; } else if (x > w - W) { x = w - W; dx = -Math.abs(dx); hx = true; }
      if (y < 0) { y = 0; dy = Math.abs(dy); hy = true; } else if (!rise && y > h - H) { y = h - H; dy = -Math.abs(dy); hy = true; }
      // Near enough to a corner counts, and snaps there: two walls on one exact frame would almost never happen.
      if (hx && !hy) { if (y < CORNER_NEAR) { y = 0; dy = Math.abs(dy); hy = true; } else if (y > h - H - CORNER_NEAR) { y = h - H; dy = -Math.abs(dy); hy = true; } }
      if (hy && !hx) { if (x < CORNER_NEAR) { x = 0; dx = Math.abs(dx); hx = true; } else if (x > w - W - CORNER_NEAR) { x = w - W; dx = -Math.abs(dx); hx = true; } }
      if (hx || hy) {
        hitAt = 0; hitAxis = hx && hy ? 'xy' : hx ? 'x' : 'y';
        hitOrigin = `${!hx ? '50%' : x <= 0 ? '0%' : '100%'} ${!hy ? '50%' : y <= 0 ? '0%' : '100%'}`;
        if (!ctx.gentle && !ctx.reduced) thump();
        react();
      }
      const nextTf = `translate(${Math.round(x * 2) / 2}px,${Math.round(y * 2) / 2}px)` + feel(dt);
      if (nextTf !== lastTf) { lastTf = nextTf; el.style.transform = nextTf; }
      if (hx || hy) {
        if (ctx.has('colour') && el.dataset.bounceArt === 'dvd') {
          ink = (ink + 1) % inks.length;
          el.style.setProperty('--bounce-ink',inks[ink]);
        }
        if (++hits % 2 === 0) swap(false);
        const rt = ctx.rates(), was = rally, corner = hx && hy, out = {};
        rally = rallyStep(rally, { cap: rt.rally, present: present(), corner });
        const gain = ctx.wallHit({ x: x + W / 2, y: y + H / 2, corner, times: share?.times || 1, multi: rally, out });
        // on the phone cockpit nothing that flies wears a badge (owner 2026-11-29): the rally shows only as the pop's tag
        badge.show(onCockpit(ctx) ? 1 : rallyRatio(rt, rally), corner && rally > was ? 'jump' : rally > was ? 'climb' : rally < was ? 'sink' : '');
        if (gain) ctx.float(x + W / 2, y, `+${ctx.fmt(gain)}${rallyTag(out.ratio) ? ' ' + rallyTag(out.ratio) : ''}`, 'color:var(--stamp);');
      }
    },
  };
}

export default {
  ...look,
  ...look2,
  score_heat: { mount: mountScoreHeat },
  ...trunk,
  ...side,
  ...side2,

  /* Bouncing Button: a second button that pays on every wall hit. Stacks to 12. */
  stray: {
    mount(ctx) {
      ctx.css(FACE_CSS);
      ctx.css(STRAY_CSS);
      ctx.css(RALLY_CSS);
      /* The rally climbs while the player pressed in the last RALLY_PRESENT_S (a manual tap, a copy press included). */
      let pressedAt = -Infinity;
      ctx.on('tap', ({ auto }) => { if (!auto) pressedAt = ctx.state.clock; });
      const present = () => ctx.state.clock - pressedAt <= CONFIG.RALLY_PRESENT_S * 1000;
      const list = [];
      /* Phone caps (ui/phone-caps.js): a phone draws at most its cap, each drawn copy pays for its share of the rest
       * and the first wears the owned count. Everywhere else every copy is drawn, exactly as before. */
      const caps = capsFor(ctx.state), share = { times: 1 };
      if (caps) ctx.css(STAND_IN_CSS);
      const grow = (n) => {
        // the phone draws its cap of copies, the cockpit too (owner 2026-11-29: several copies again), each paying its
        // share of the rest; on the cockpit the owned count lives on the power-up tile, never on a copy that flies
        const plan = capPlan(n, caps ? caps.bouncingButtons : undefined);
        share.times = plan.times;
        while (list.length < plan.drawn) list.push(bouncer(ctx,list.length,share,present));
        if (caps) markStandIn(list[0]?.el, { owned: n, drawn: plan.drawn, first: !onCockpit(ctx) });
      };
      grow(ctx.count);
      /* Owner 2026-11-08: copies that pass close spiral into each other and bounce apart. Arrives with Corner Bonus (the
       * later of the two wall-feel rows); Gentle and reduced motion keep straight paths and pass through each other. */
      const orbits = createOrbits();
      const spiral = (dt) => {
        if (list.length < 2 || !ctx.has('corner') || ctx.gentle || ctx.reduced) { orbits.clear(); return; }
        const bodies = list.map((s) => s.body());
        const events = orbits.step(bodies, dt);
        bodies.forEach((b, i) => { if (b) list[i].apply(b); });
        for (const e of events) {
          if (e.type === 'capture') { ctx.emit('stray:spiral', { i: e.i, j: e.j }); continue; }
          list[e.i].settle(); list[e.j].settle();
          if (e.type !== 'contact') continue;
          list[e.i].bump(e.axis, e.nx, e.ny); list[e.j].bump(e.axis, -e.nx, -e.ny);
          ctx.emit('stray:bump', { x: e.x, y: e.y });
        }
      };
      return { grow, tick(dt) { spiral(dt); for (const s of list) s.step(dt); } };
    },
  },

  /* Per Second: the rate under the counter, walls included. */
  fpsv: {
    mount(ctx) {
      const el = ctx.el('div', 'order:1;font-size:16px;', '', ctx.layer('meters'));
      if (fresh(ctx)) ctx.anim(el, [{ opacity: 0, transform: 'translateY(-6px)' }, { opacity: 1, transform: 'none' }], { duration: 300 });
      const draw = () => {
        const r = ctx.rates();
        const rate = r.fps + r.bounce * r.walls * (ctx.state.owned.stray || 0);
        el.textContent = `${ctx.fmt(rate)} ${ctx.brand.currencyPlural} per second`;
      };
      draw();
      ctx.every(250, draw);
      return {};
    },
  },

  /* Click Sound: a tactile click under a small plucked phrase; a purchase resolves it. */
  sound: {
    mount(ctx) {
      const phrase = createTapPhrase();
      const pluck = (n, gain) => ctx.audio.play(`assets/audio/pluck/wood_${String(n).padStart(2, '0')}.wav`, { bus: 'sfx', gain });
      ctx.on('tap', ({ auto }) => {
        const cue = phrase.tap(ctx.state.clock, auto);
        if (!cue) return;
        ctx.audio.play('assets/audio/sfx/ui_click.mp3', { bus: 'sfx', gain: cue.gain });
        if (cue.note != null) pluck(cue.note, .16);
      });
      ctx.on('buy', () => {
        phrase.reset();
        pluck(6, .34);
        ctx.after(100, () => pluck(3, .25));
      });
      ctx.on('pause', () => phrase.reset());
      // A muted player still sees that the button found its voice.
      if (fresh(ctx)) { const c = btnCenter(ctx); rings(ctx, c.x, c.y); ctx.float(c.x, c.y - 34, 'click', 'font-size:20px;font-weight:700;'); ctx.audio.play('assets/audio/sfx/ui_click.mp3', { bus: 'sfx', gain: 0.25 }); }
      return {};
    },
  },
};
