/* Slideshow: pictures that keep turning up, and you only have to look. Every frame is a screen (ui/screens.js): it pays, and
 * it goes where you drag it. The last few rows ask for your taste and then your time. Every picture comes through
 * ctx.pictures: with nothing chosen a screen shows its test card and still pays. */

import { FEED_LINES } from '../../../data/content/index.js';
import { deck, burst, ring, onDark, claim, release } from './kit.js';
import { ROUTE_COPY } from './copy.js';
import { screen, liveScreens, themeLists, themeNiche, mediaSlot } from '../../screens.js';
import { addFrameCollection } from '../../frame-rank.js';
import { capsFor, seatPool, STAND_IN_CSS } from '../../phone-caps.js';   // small on a phone: one picture frame drawn
import { HEAT } from '../../perf.js';

const NICHES = { base: 'pretty', second: 'close', third: 'soft', fav: 'favourite' };
const shared = { favs: 0 };

const HATCH = 'repeating-linear-gradient(45deg,color-mix(in srgb,var(--niche) 14%,var(--page)) 0 6px,color-mix(in srgb,var(--niche) 24%,var(--page)) 6px 8px,color-mix(in srgb,var(--niche) 14%,var(--page)) 8px 12px)';
/* The Wall moves (owner 2026-11-07: it sat still): every picture drifts and zooms slowly (Ken Burns), the whole wall sways, and a
 * new picture arrives by fade, slide or flip. Gentle and reduced motion: no drift, no sway, slow fades only. */
const WALL_CSS = '.vw-k{position:absolute;inset:-7%;background-position:center;background-size:cover;background-repeat:no-repeat;animation:vw-kb var(--kd,14s) ease-in-out var(--kdl,0s) infinite alternate}'
  + '@keyframes vw-kb{from{transform:scale(1.02) translate(var(--kx0,0),var(--ky0,0))}to{transform:scale(1.15) translate(var(--kx1,0),var(--ky1,0))}}'
  + '.vw-sway{animation:vw-sway 41s ease-in-out infinite alternate}'
  + '@keyframes vw-sway{from{transform:translate(calc(var(--sw) * -1),calc(var(--sw) * -.6))}to{transform:translate(var(--sw),calc(var(--sw) * .6))}}'
  + 'body.gentle .vw-k,body.gentle .vw-sway{animation:none}'
  /* Phone heat: a tile without its own drift holds a pose from inside its drift, so the picture is framed the same way. */
  + '.vw-k.vw-hold{animation:none;transform:scale(1.08) translate(var(--kx0,0),var(--ky0,0))}';

/* Phone heat (ui/perf.js HEAT, all 0 on a desktop): how many cells the Wall cuts the page into, at most. Pure. */
export function wallGrid(w, h, maxTiles = 0) {
  let cell = Math.ceil(Math.sqrt((w * h) / 34));
  const fit = () => [Math.ceil((w + cell) / cell), Math.ceil((h + cell) / cell)];
  let [cols, rows] = fit();
  if (maxTiles > 0) {
    cell = Math.max(cell, Math.ceil(Math.sqrt((w * h) / maxTiles)));
    for ([cols, rows] = fit(); cols * rows > maxTiles && cell < Math.max(w, h) * 2; [cols, rows] = fit()) cell += 4;
  }
  return { cell, cols, rows };
}

/** Pure: the `count` cell indexes nearest the middle of the page (the grid sits half a cell up and left). */
export function middleCells(cols, rows, cell, w, h, count) {
  if (!(count > 0)) return new Set();
  const cx = w / 2 + cell / 2, cy = h / 2 + cell / 2;
  const d = (i) => Math.hypot((i % cols + 0.5) * cell - cx, (Math.floor(i / cols) + 0.5) * cell - cy);
  return new Set(Array.from({ length: cols * rows }, (_, i) => i).sort((a, b) => d(a) - d(b) || a - b).slice(0, count));
}

/* Hectic-run round (2026-11-30): a Wall tile's picture is decoded before the tile shows it. A CSS background decodes on the
 * frame that first paints it, so a turnover used to pay the decode inside a frame; now the swap waits for decode(), at most
 * DECODE_WAIT_MS (a slow load then swaps as before), and a picture that cannot decode swaps at once, as before. */
const DECODE_WAIT_MS = 1500;
function decodeFirst(doc, url) {
  const win = doc?.defaultView, Img = win?.Image;
  if (!url || typeof Img !== 'function') return Promise.resolve(null);
  const img = new Img();
  img.decoding = 'async';
  img.src = url;
  if (typeof img.decode !== 'function') return Promise.resolve(img);
  return Promise.race([
    img.decode().then(() => img, () => img),
    new Promise((done) => win.setTimeout(() => done(img), DECODE_WAIT_MS)),
  ]);
}

/** One background tile, for the Wall: too many to be real screens. Null draws a hatch in the theme's colour. */
function wallSlot(ctx, parent, hold = false) {
  const box = ctx.el('div', 'position:relative;width:100%;height:100%;overflow:hidden;', null, parent);
  const creditEl = ctx.el('div', 'position:absolute;right:2px;bottom:1px;font:10px Arial,Helvetica,sans-serif;color:#fff;text-shadow:0 1px 2px #000;z-index:2;', '', box);
  creditEl.classList.add('fz-credit');   // lane T (phone beta fix round, call 7): a fixed readable size on the phone cockpit
  let top = null, ask = 0, version = -1, held = null;
  const fading = new Set();
  const layer = (pic) => {
    const e = ctx.el('div', 'position:absolute;inset:0;overflow:hidden;', null, box);
    const k = ctx.el('div', '', null, e);
    k.className = hold ? 'vw-k vw-hold' : 'vw-k';
    k.style.backgroundImage = pic ? `url("${pic.url}")` : HATCH;
    const r = ctx.rng, pct = () => `${((r() - 0.5) * 9).toFixed(1)}%`;
    for (const v of ['--kx0', '--ky0', '--kx1', '--ky1']) k.style.setProperty(v, pct());
    k.style.setProperty('--kd', `${(9 + r() * 9).toFixed(1)}s`);
    k.style.setProperty('--kdl', `-${(r() * 12).toFixed(1)}s`);
    return e;
  };
  const retire = (old, ms) => {
    if (!old) return;
    fading.add(old);
    ctx.after(ms, () => { if (fading.delete(old)) old.remove(); });
  };
  return {
    async next(niche) {
      const mine = ++ask;
      const revision = ctx.pictures.rewardRevision;
      if (version !== revision) {
        version = revision;
        top?.remove(); top = null;
        for (const old of fading) old.remove();
        fading.clear();
        creditEl.textContent = '';
      }
      const pic = await ctx.pictures.next({ niche, still: true, allowScrolller: true });
      if (mine !== ask || revision !== ctx.pictures.rewardRevision || !box.isConnected) return;
      const ready = await decodeFirst(box.ownerDocument, pic?.url);
      if (mine !== ask || revision !== ctx.pictures.rewardRevision || !box.isConnected) return;
      held = ready;   // the decoded copy stays referenced while its tile shows it
      const e = layer(pic);
      box.insertBefore(e, creditEl);
      creditEl.textContent = pic?.credit || '';
      const old = top;
      top = e;
      const roll = ctx.rng();
      if (ctx.gentle || !old || roll < 0.5) {
        const ms = ctx.gentle ? 1100 : 450;
        ctx.anim(e, [{ opacity: 0 }, { opacity: 1 }], { duration: ms });
        retire(old, ms + 20);
      } else if (roll < 0.85) {
        // Slide in from a side; the old one is pushed a little the other way.
        const [dx, dy] = [[100, 0], [-100, 0], [0, 100], [0, -100]][Math.floor(ctx.rng() * 4)];
        ctx.anim(e, [{ transform: `translate(${dx}%,${dy}%)` }, { transform: 'none' }], { duration: 520, easing: 'cubic-bezier(.2,.8,.2,1)' });
        ctx.anim(old, [{ transform: 'none', opacity: 1 }, { transform: `translate(${-dx * 0.35}%,${-dy * 0.35}%)`, opacity: 0.3 }], { duration: 520, easing: 'cubic-bezier(.2,.8,.2,1)', fill: 'forwards' });
        retire(old, 540);
      } else {
        // Flip the whole tile: the new picture is on its back.
        e.style.visibility = 'hidden';
        ctx.anim(parent, [{ transform: 'perspective(500px) rotateY(0deg)' }, { transform: 'perspective(500px) rotateY(90deg)' }], { duration: 190, easing: 'ease-in' });
        ctx.after(190, () => {
          if (!box.isConnected) return;
          e.style.visibility = '';
          old?.remove();
          ctx.anim(parent, [{ transform: 'perspective(500px) rotateY(-90deg)' }, { transform: 'perspective(500px) rotateY(0deg)' }], { duration: 260, easing: 'cubic-bezier(.2,.9,.3,1.25)' });
        });
      }
    },
  };
}

/** The Wall of Frames itself (v_wall), built into `parent` (a layer name or an element). Wallpaper (ui/unlocks/basics/
 * trunk.js) builds the same wall as the fake desktop's own wallpaper when the player has no Wall (T&C 1.0.1: the fake
 * desktop used to cover the wall, so buying it took something away). Answers { host, off }: off stops its clocks and
 * takes it off the page. */
export function mountPictureWall(ctx, parent = 'back') {
  const { w, h } = ctx.bounds();
  ctx.css(WALL_CSS);
  /* One cell larger than the page on every side, so the sway never shows an edge. */
  const { cell, cols, rows } = wallGrid(w, h, HEAT.wallTiles);
  const host = ctx.el('div', `position:absolute;inset:0;overflow:hidden;${onDark(ctx) ? 'opacity:.7;' : ''}`, null, parent);
  const stops = [];
  const grid = ctx.el('div', `position:absolute;left:${-Math.round(cell / 2)}px;top:${-Math.round(cell / 2)}px;width:${cols * cell}px;height:${rows * cell}px;--sw:${Math.round(cell * 0.32)}px;`, null, host);
  grid.className = 'vw-sway';
  const cells = [], movers = [];
  /* A few tiles carry a clip or a gif when the source has one (else a picture). Few at once: each is a live decoder. */
  const total = cols * rows, MOVERS = HEAT.wallMovers > 0 ? Math.round(HEAT.wallMovers) : 3;
  const moverAt = new Set(Array.from({ length: MOVERS }, (_, i) => Math.floor(total * (i + 0.5) / MOVERS + cols / 2) % total));
  /* Phone heat: only the wallKenBurns picture tiles nearest the middle keep their own drift. null: every tile drifts. */
  const drift = HEAT.wallKenBurns > 0
    ? new Set([...middleCells(cols, rows, cell, w, h, total)].filter((i) => !moverAt.has(i)).slice(0, HEAT.wallKenBurns)) : null;
  let n = 0;
  const niche = (base) => themeNiche(themeLists(ctx), base, ctx.rng);
  const add = () => {
    if (n >= total) return;
    const c = ctx.el('div', `position:absolute;left:${(n % cols) * cell}px;top:${Math.floor(n / cols) * cell}px;width:${cell - 3}px;height:${cell - 3}px;box-sizing:border-box;border:3px solid var(--niche);background:var(--niche-soft);box-shadow:0 2px 5px rgba(0,0,0,.4);overflow:hidden;`, null, grid);
    if (!ctx.gentle) ctx.anim(c, [{ transform: 'scale(.3)', opacity: 0 }, { transform: 'scale(1)', opacity: 1 }], { duration: 220 });
    if (moverAt.has(n)) {
      const slot = mediaSlot(ctx, c, { kind: 'mixed', card: false });
      slot.next(niche(NICHES.base));
      movers.push(slot);
    } else {
      const slot = wallSlot(ctx, c, !!drift && !drift.has(n));
      slot.next(niche(NICHES.base));
      cells.push(slot);
    }
    n += 1;
  };
  const stop = ctx.every(ctx.gentle ? 400 : 190, () => { add(); if (n >= total) stop(); });
  stops.push(stop);
  /* Every tile turns over every few seconds, in a shuffled round so neighbours do not change together. */
  let order = [], at = 0;
  const turnOne = () => {
    if (!cells.length) return;
    if (at >= order.length) { order = cells.map((_, i) => i).sort(() => ctx.rng() - 0.5); at = 0; }
    cells[order[at++]]?.next(niche(ctx.rng() < 0.5 ? NICHES.base : NICHES.second));
  };
  const turnMs = Math.max(110, Math.round(5200 / Math.max(1, total - MOVERS)), HEAT.wallTurns > 0 ? Math.round(1000 / HEAT.wallTurns) : 0);
  stops.push(ctx.every(ctx.gentle ? 520 : turnMs, turnOne));
  stops.push(ctx.every(ctx.gentle ? 16000 : 8500, () => { const m = movers[Math.floor(ctx.rng() * movers.length)]; if (m && !m.busy) m.next(niche(NICHES.base)); }));
  stops.push(ctx.on('pictures', () => { for (const c of cells) c.next(niche(NICHES.base)); for (const m of movers) m.next(niche(NICHES.base)); }));
  /* A plate in the page's own colour, so the page's ink always reads on it, whatever the theme did to both. */
  ctx.css('#counter{background:color-mix(in srgb,var(--page) 88%,transparent);-webkit-background-clip:border-box;background-clip:border-box;color:var(--ink);padding:0 14px;border-radius:6px}#l-meters{background:color-mix(in srgb,var(--page) 80%,transparent);padding:0 8px;border-radius:4px}#more{background:color-mix(in srgb,var(--page) 80%,transparent);width:max-content;margin-left:auto;margin-right:auto;padding:0 8px;border-radius:4px}');
  return { host, off() { for (const s of stops) s?.(); stops.length = 0; for (const m of movers) m.clear?.(); host.remove(); } };
}

const pickFav = (ctx, niche) => () => (shared.favs > 0 && ctx.rng() < Math.min(0.75, shared.favs * 0.25) ? NICHES.fav : (typeof niche === 'function' ? niche() : niche));

function frame(ctx, { niche, every = 3400, first = 0, ratio = 1.15, scale = 1, hint = false }) {
  return screen(ctx, { kind: 'mixed', ratio, scale, every, first, hint, niche: pickFav(ctx, niche) });
}

/* Phone caps (ui/phone-caps.js seatPool): a small run on a phone draws ONE picture frame of the three it may own. The drawn
 * one wears the owned count, turns over the niches of every frame it stands for, and its heart pays for each of them. A
 * frame's per-second pay is the sim's and never changes. Everywhere else each frame draws its own, exactly as before. */
const frameNiches = [];
function seatedFrame(ctx, opts, after = null) {
  const caps = capsFor(ctx.state);
  if (!caps) { const view = frame(ctx, opts); after?.(view); return; }
  ctx.css(STAND_IN_CSS);
  frameNiches.push(opts.niche);
  const mix = () => (frameNiches.length > 1 ? frameNiches[Math.floor(ctx.rng() * frameNiches.length)] : opts.niche);
  const box = {};
  box.seat = seatPool('pictureFrames', caps.pictureFrames).join({ draw: () => {
    const view = frame(ctx, { ...opts, niche: mix });
    view.seatBox = box;
    after?.(view);
    return view.el;
  } });
  ctx.cleanup(() => { const i = frameNiches.indexOf(opts.niche); if (i >= 0) frameNiches.splice(i, 1); box.seat.leave(); });
}

export default {
  /* Picture Frame: one framed picture, changing by itself. It pays, and you can put it anywhere. */
  v_frame: { mount(ctx) {
    seatedFrame(ctx, { niche: NICHES.base, hint: !ctx.store.get('spot') }, (view) => addFrameCollection(ctx, view.body));
    return {};
  } },
  /* Wider Picture Mix: a second frame, from one more general category. */
  v_frame2: { mount(ctx) { seatedFrame(ctx, { niche: NICHES.second, every: 4100, first: 300 }); return {}; } },
  /* Extra Frame: a third joins, smaller. */
  v_frame3: { mount(ctx) { seatedFrame(ctx, { niche: NICHES.third, every: 4700, first: 600, ratio: 1, scale: 0.8 }); return {}; } },

  /* Corner GIF: a real gif, looping. With none to show, the test card asks for one. */
  v_gif: {
    mount(ctx) {
      const s = screen(ctx, { kind: 'gif', ratio: 0.72, scale: 0.8, every: 9000, niche: 'loop' });
      ctx.el('div', 'position:absolute;right:3px;top:3px;font:700 10px Arial,Helvetica,sans-serif;background:rgba(0,0,0,.65);color:#fff;padding:1px 3px;z-index:3;pointer-events:none;', ROUTE_COPY.gif, s.body);
      return {};
    },
  },

  /* Wall of Frames: frames tile across the whole page behind everything, one by one, and keep turning over. Not draggable:
   * it is the wallpaper the screens hang on. */
  v_wall: {
    mount(ctx) {
      mountPictureWall(ctx, 'back');
      return {};
    },
  },

  /* Favourite Pictures: a heart on each frame. Press it and the frames start showing more like that. */
  v_fav: {
    mount(ctx) {
      const line = deck(FEED_LINES.fav, ctx);
      shared.favs = ctx.store.get('n') || 0;
      const hearts = [];
      const addTo = (s) => {
        const host = s.body;
        if (!s.slot || host.querySelector('.routes-heart')) return;
        const px = host.clientHeight < 110 ? 30 : 44;
        const h = ctx.el('button', `position:absolute;left:3px;top:3px;width:${px}px;height:${px}px;padding:0;background:rgba(0,0,0,.35);border:0;border-radius:50%;color:#fff;font-size:${px / 2}px;line-height:${px}px;z-index:4;pointer-events:auto;touch-action:manipulation;`, '♥', host);
        h.type = 'button';
        h.className = 'routes-heart';
        h.addEventListener('pointerdown', (e) => {
          e.preventDefault();
          e.stopPropagation();
          if (h.dataset.cool) return;
          h.dataset.cool = '1';
          h.style.color = '#ff3b7a';
          shared.favs += 1;
          ctx.store.set('n', shared.favs);
          const r = h.getBoundingClientRect(), x = r.left + r.width / 2, y = r.top + r.height / 2;
          burst(ctx, x, y, '#ff3b7a', 10, 60);
          ring(ctx, x, y, 90, '#ff3b7a', 500, 'over');
          ctx.pay(ctx.rates().fps * 2 * (s.seatBox?.seat?.times || 1), 'fav', { x, y });   // a capped phone frame stands for several
          ctx.toast(line());
          ctx.after(1500, () => { h.style.color = '#fff'; delete h.dataset.cool; });
        });
        hearts.push(h);
      };
      const scan = () => { for (const s of liveScreens()) addTo(s); };
      scan();
      ctx.every(1500, scan);
      return { off() { shared.favs = 0; for (const h of hearts) h.remove(); } };
    },
  },

  /* Mandatory Video: a muted screen with no close button. It drags like the others, and it does not leave. Wake Up is the way
   * out, and it also ends by itself. Staying to the end pays. The row's own per-second pay runs all the time. */
  v_video: {
    mount(ctx) {
      const s = screen(ctx, { kind: 'clip', ratio: 0.56, wide: true, first: -1, niche: 'clip', css: 'background:#111;' });
      s.show(false);
      const prog = ctx.el('div', 'position:absolute;left:0;right:0;bottom:0;height:5px;background:var(--niche);transform-origin:0 50%;transform:scaleX(0);z-index:3;pointer-events:none;', null, s.body);
      const hole = ctx.el('button', 'position:absolute;right:4px;top:4px;width:40px;height:40px;background:transparent;border:2px dashed #fff;padding:0;pointer-events:auto;z-index:4;touch-action:manipulation;', null, s.body);
      hole.type = 'button';
      hole.setAttribute('aria-label', FEED_LINES.video);
      const note = ctx.el('div', 'position:absolute;right:48px;top:14px;font:700 13px Arial,Helvetica,sans-serif;color:#fff;opacity:0;z-index:4;text-shadow:0 1px 2px #000;pointer-events:none;', FEED_LINES.video, s.body);
      hole.addEventListener('pointerdown', (e) => {
        e.preventDefault();
        e.stopPropagation();
        ctx.anim(note, [{ opacity: 1 }, { opacity: 1, offset: 0.6 }, { opacity: 0 }], { duration: 1100 });
        ctx.toast(ROUTE_COPY.wakeStill);
      });
      let on = false, run = null;
      const finish = (paid) => {
        if (!on) return;
        on = false;
        release('video', 'low');
        run?.cancel();
        if (paid) {
          const f = s.frame();
          ctx.pay(ctx.rates().fps * 12, 'video', { x: f.x + f.w / 2, y: f.y + f.h / 2 });
        }
        s.slot.clear();
        s.show(false);   // Wake Up: timers and animations are frozen now, so it goes at once
      };
      const play = () => {
        if (on || !claim(ctx, 'video', 15000, 'low')) return;
        on = true;
        s.show(true);
        s.next();
        run = ctx.anim(prog, [{ transform: 'scaleX(0)' }, { transform: 'scaleX(1)' }], { duration: 14000, easing: 'linear', fill: 'forwards' });
        if (!ctx.gentle) ctx.anim(s.inner, [{ opacity: 0 }, { opacity: 1 }], { duration: 300 });
        ctx.after(14000, () => { if (on) finish(true); });
      };
      if (!ctx.restored) ctx.after(700, play);
      ctx.every(90000, play);
      ctx.on('pause', () => finish(false));
      ctx.on('suspend', ({ on: stop }) => { if (stop) finish(false); });
      return { off() { release('video', 'low'); } };
    },
  },
};
