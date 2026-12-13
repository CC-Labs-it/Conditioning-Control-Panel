/* Slideshow: pictures that keep turning up, and you only have to look. Every frame is a screen (ui/screens.js): it pays, and
 * it goes where you drag it. The last few rows ask for your taste and then your time. Every picture comes through
 * ctx.pictures: with nothing chosen a screen shows its test card and still pays. */

import { FEED_LINES } from '../../../data/content/index.js';
import { deck, burst, ring, onDark, claim, release } from './kit.js';
import { ROUTE_COPY } from './copy.js';
import { screen, liveScreens, themeLists, themeNiche, mediaSlot } from '../../screens.js';
import { addFrameCollection } from '../../frame-rank.js';
import { capsFor, seatPool, STAND_IN_CSS } from '../../phone-caps.js';   // small on a phone: one picture frame drawn
import { HEAT, isLighter, isShmPaced } from '../../perf.js';

const NICHES = { base: 'pretty', second: 'close', third: 'soft', fav: 'favourite' };
const shared = { favs: 0 };

const HATCH = 'repeating-linear-gradient(45deg,color-mix(in srgb,var(--niche) 14%,var(--page)) 0 6px,color-mix(in srgb,var(--niche) 24%,var(--page)) 6px 8px,color-mix(in srgb,var(--niche) 14%,var(--page)) 8px 12px)';
/* The Wall moves (owner 2026-11-07: it sat still): every picture drifts and zooms slowly (Ken Burns), the whole wall sways, and a
 * new picture arrives by fade, slide or flip. Gentle and reduced motion: no drift, no sway, slow fades only. */
const WALL_CSS = '.vw-k{position:absolute;inset:-7%;background-position:center;background-size:cover;background-repeat:no-repeat;animation:vw-kb var(--kd,14s) ease-in-out var(--kdl,0s) infinite alternate}'
  + '@keyframes vw-kb{from{transform:scale(1.02) translate(var(--kx0,0),var(--ky0,0))}to{transform:scale(1.15) translate(var(--kx1,0),var(--ky1,0))}}'
  + '.vw-sway{animation:vw-sway 41s ease-in-out infinite alternate}'
  + '@keyframes vw-sway{from{transform:translate(calc(var(--sw) * -1),calc(var(--sw) * -.6))}to{transform:translate(var(--sw),calc(var(--sw) * .6))}}'
  + 'body.gentle .vw-k,body.gentle .vw-sway,body.lighter .vw-k,body.lighter .vw-sway,body.shm-paced .vw-k,body.shm-paced .vw-sway{animation:none}'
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
const MAX_CONCURRENT_WALL_DECODES = 2;
let wallDecodeActive = 0;
const wallDecodeQueue = [];

function withDecodeSlot(fn) {
  return new Promise((resolve) => {
    const start = () => {
      wallDecodeActive++;
      Promise.resolve().then(fn).then(resolve, () => resolve(null)).finally(() => {
        wallDecodeActive--;
        const next = wallDecodeQueue.shift();
        if (next) next();
      });
    };
    if (wallDecodeActive < MAX_CONCURRENT_WALL_DECODES) start();
    else wallDecodeQueue.push(start);
  });
}

function canUseTileBitmap(doc, url) {
  const win = doc?.defaultView;
  if (!url || typeof win?.fetch !== 'function' || typeof win?.createImageBitmap !== 'function' || typeof doc?.createElement !== 'function') return false;
  try {
    const base = doc.baseURI || win.location?.href || 'http://127.0.0.1/';
    const u = new URL(url, base);
    if (u.protocol === 'blob:' || u.protocol === 'data:') return true;
    return u.origin === new URL(base).origin;
  } catch {
    return false;
  }
}

async function decodeTileViaBitmap(doc, url, tilePx, rawBitmap = false) {
  const win = doc.defaultView;
  const size = Math.min(360, Math.max(140, Math.round(tilePx || 240)));
  const ctrl = typeof AbortController === 'function' ? new AbortController() : null;
  const timer = win.setTimeout?.(() => ctrl?.abort(), DECODE_WAIT_MS) || 0;
  let bmp = null;
  try {
    const res = await win.fetch(url, { signal: ctrl?.signal, credentials: 'same-origin' });
    if (!res?.ok) return null;
    const blob = await res.blob();
    try {
      bmp = await win.createImageBitmap(blob, { resizeWidth: size, resizeQuality: 'medium' });
    } catch {
      bmp = await win.createImageBitmap(blob);
    }
    if (!bmp || !(bmp.width > 0 && bmp.height > 0)) return null;
    if (rawBitmap) {
      const out = bmp;
      bmp = null;
      return out;
    }
    const c = doc.createElement('canvas');
    const g = c.getContext?.('2d', { willReadFrequently: true }) || c.getContext?.('2d');
    if (!g) return null;
    c.width = size;
    c.height = size;
    const scale = Math.max(size / bmp.width, size / bmp.height);
    const dw = bmp.width * scale, dh = bmp.height * scale;
    g.drawImage(bmp, (size - dw) / 2, (size - dh) / 2, dw, dh);
    c.style.cssText = 'display:block;width:100%;height:100%;pointer-events:none;';
    return c;
  } catch {
    return null;
  } finally {
    win.clearTimeout?.(timer);
    try { bmp?.close?.(); } catch {}
  }
}

function decodeFirst(doc, url, tilePx, rawBitmap = false) {
  if (!url) return Promise.resolve(null);
  return withDecodeSlot(() => {
    if (canUseTileBitmap(doc, url)) return decodeTileViaBitmap(doc, url, tilePx, rawBitmap);
    const win = doc?.defaultView, Img = win?.Image;
    if (typeof Img !== 'function') return null;
    const img = new Img();
    let settled = false;
    return new Promise((resolve) => {
      let timer = 0;
      const finish = (ok) => {
        if (settled) return;
        settled = true;
        win.clearTimeout?.(timer);
        img.onload = img.onerror = null;
        if (!ok) img.removeAttribute?.('src');
        resolve(ok ? img : null);
      };
      img.onload = () => finish(true);
      img.onerror = () => finish(false);
      timer = win.setTimeout?.(() => finish(false), DECODE_WAIT_MS) || 0;
      img.src = url;
      if (img.complete && img.naturalWidth > 0) finish(true);
    });
  });
}

function zeroCanvases(root) {
  for (const c of root?.querySelectorAll?.('canvas') || []) {
    try { c.width = c.height = 0; } catch {}
  }
}

function drawTileCanvas(doc, ready, tilePx) {
  if (!ready) return null;
  if (ready.tagName === 'CANVAS') return ready;
  if (!(ready.naturalWidth > 0 && ready.naturalHeight > 0) || typeof doc?.createElement !== 'function') return null;
  const c = doc.createElement('canvas');
  const g = c.getContext?.('2d', { willReadFrequently: true }) || c.getContext?.('2d');
  if (!g) return null;
  const size = Math.min(360, Math.max(140, Math.round(tilePx || 240)));
  c.width = size;
  c.height = size;
  const scale = Math.max(size / ready.naturalWidth, size / ready.naturalHeight);
  const dw = ready.naturalWidth * scale, dh = ready.naturalHeight * scale;
  try { g.drawImage(ready, (size - dw) / 2, (size - dh) / 2, dw, dh); }
  catch { c.width = c.height = 0; return null; }
  c.style.cssText = 'display:block;width:100%;height:100%;pointer-events:none;';
  return c;
}

/** One background tile, for the Wall: too many to be real screens. Null draws a hatch in the theme's colour. */
function wallSlot(ctx, parent, hold = false, tilePx = 240) {
  const box = ctx.el('div', 'position:relative;width:100%;height:100%;overflow:hidden;', null, parent);
  const creditEl = ctx.el('div', 'position:absolute;right:2px;bottom:1px;font:10px Arial,Helvetica,sans-serif;color:#fff;text-shadow:0 1px 2px #000;z-index:2;', '', box);
  creditEl.classList.add('fz-credit');   // lane T (phone beta fix round, call 7): a fixed readable size on the phone cockpit
  let top = null, ask = 0, version = -1;
  const fading = new Set();
  const layer = (pic, img) => {
    const e = ctx.el('div', 'position:absolute;inset:0;overflow:hidden;', null, box);
    const k = ctx.el('div', '', null, e);
    k.className = hold ? 'vw-k vw-hold' : 'vw-k';
    const cv = pic ? drawTileCanvas(box.ownerDocument, img, tilePx) : null;
    if (cv) k.appendChild(cv);
    else k.style.backgroundImage = pic ? `url("${pic.url}")` : HATCH;
    img?.removeAttribute?.('src');
    const r = ctx.rng, pct = () => `${((r() - 0.5) * 9).toFixed(1)}%`;
    for (const v of ['--kx0', '--ky0', '--kx1', '--ky1']) k.style.setProperty(v, pct());
    k.style.setProperty('--kd', `${(9 + r() * 9).toFixed(1)}s`);
    k.style.setProperty('--kdl', `-${(r() * 12).toFixed(1)}s`);
    return e;
  };
  const retire = (old, ms) => {
    if (!old) return;
    fading.add(old);
    ctx.after(ms, () => { if (fading.delete(old)) { zeroCanvases(old); old.remove(); } });
  };
  return {
    clear() {
      ask++;
      zeroCanvases(top);
      top?.remove(); top = null;
      for (const old of fading) { zeroCanvases(old); old.remove(); }
      fading.clear();
      creditEl.textContent = '';
    },
    async next(niche) {
      const mine = ++ask;
      const revision = ctx.pictures.rewardRevision;
      if (version !== revision) {
        version = revision;
        zeroCanvases(top);
        top?.remove(); top = null;
        for (const old of fading) { zeroCanvases(old); old.remove(); }
        fading.clear();
        creditEl.textContent = '';
      }
      const pic = await ctx.pictures.next({ niche, still: true, allowScrolller: true });
      if (mine !== ask || revision !== ctx.pictures.rewardRevision || !box.isConnected) return;
      const ready = await decodeFirst(box.ownerDocument, pic?.url, tilePx);
      if (mine !== ask || revision !== ctx.pictures.rewardRevision || !box.isConnected) {
        if (ready?.tagName === 'CANVAS') { try { ready.width = ready.height = 0; } catch {} }
        else ready?.removeAttribute?.('src');
        return;
      }
      const e = layer(pic, ready);
      box.insertBefore(e, creditEl);
      creditEl.textContent = pic?.credit || '';
      const old = top;
      top = e;
      if (isLighter() || box.ownerDocument?.body?.classList?.contains?.('shm-paced')) {
        if (old) { zeroCanvases(old); old.remove(); }
        return;
      }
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
          zeroCanvases(old);
          old?.remove();
          ctx.anim(parent, [{ transform: 'perspective(500px) rotateY(-90deg)' }, { transform: 'perspective(500px) rotateY(0deg)' }], { duration: 260, easing: 'cubic-bezier(.2,.9,.3,1.25)' });
        });
      }
    },
  };
}

function releaseDecoded(ready) {
  if (!ready) return;
  try { ready.close?.(); } catch {}
  if (ready.tagName === 'CANVAS') { try { ready.width = ready.height = 0; } catch {} }
  else ready.removeAttribute?.('src');
}

function singleWallSlot(ctx, doc, host, wallCanvas, wallCtx, rect, tilePx) {
  let ask = 0, version = -1, cleared = false;
  const { dx, dy, dw, dh } = rect;
  return {
    clear() { cleared = true; ask++; wallCtx.clearRect?.(dx, dy, dw, dh); },
    async next(niche) {
      cleared = false;
      const mine = ++ask;
      const revision = ctx.pictures.rewardRevision;
      if (version !== revision) {
        version = revision;
        wallCtx.clearRect?.(dx, dy, dw, dh);
      }
      const pic = await ctx.pictures.next({ niche, still: true, allowScrolller: true });
      if (cleared || mine !== ask || revision !== ctx.pictures.rewardRevision || !host.isConnected) return;
      const ready = await decodeFirst(doc, pic?.url, tilePx, true);
      if (cleared || mine !== ask || revision !== ctx.pictures.rewardRevision || !host.isConnected) {
        releaseDecoded(ready);
        return;
      }
      const rw = ready?.naturalWidth || ready?.width || 0;
      const rh = ready?.naturalHeight || ready?.height || 0;
      if (pic && ready && rw > 0 && rh > 0) {
        wallCtx.clearRect?.(dx, dy, dw, dh);
        wallCtx.save?.();
        wallCtx.beginPath?.();
        wallCtx.rect?.(dx, dy, dw, dh);
        wallCtx.clip?.();
        const sc = Math.max(dw / rw, dh / rh), tw = rw * sc, th = rh * sc;
        try { wallCtx.drawImage(ready, dx + (dw - tw) / 2, dy + (dh - th) / 2, tw, th); } catch {}
        wallCtx.restore?.();
      } else {
        wallCtx.clearRect?.(dx, dy, dw, dh);
        wallCtx.fillStyle = 'rgba(255,255,255,0.06)';
        wallCtx.fillRect?.(dx, dy, dw, dh);
      }
      releaseDecoded(ready);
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
  const lighter = isLighter();
  const shmPaced = isShmPaced() || !!parent?.ownerDocument?.body?.classList?.contains?.('shm-paced');
  /* One cell larger than the page on every side, so the sway never shows an edge. */
  const { cell, cols, rows } = wallGrid(w, h, HEAT.wallTiles || (lighter ? 12 : 16));
  const host = ctx.el('div', `position:absolute;inset:0;overflow:hidden;${onDark(ctx) ? 'opacity:.7;' : ''}`, null, parent);
  const stops = [], picTimers = [];
  const doc = host.ownerDocument;
  const win = doc?.defaultView || globalThis;
  const grid = ctx.el('div', `position:absolute;left:${-Math.round(cell / 2)}px;top:${-Math.round(cell / 2)}px;width:${cols * cell}px;height:${rows * cell}px;--sw:${Math.round(cell * 0.32)}px;`, null, host);
  grid.className = 'vw-sway';
  const cells = [], movers = [];
  /* A few tiles carry a clip or a gif when the source has one (else a picture). Few at once: each is a live decoder. */
  const total = cols * rows, MOVERS = HEAT.wallMovers > 0 ? Math.round(HEAT.wallMovers) : (lighter || shmPaced ? 1 : 2);
  const moverAt = new Set(Array.from({ length: MOVERS }, (_, i) => Math.floor(total * (i + 0.5) / MOVERS + cols / 2) % total));
  /* Keep Ken Burns drift bounded to central tiles so desktop SHM/compositor churn stays low; lighter/shm-paced hold all tiles still. */
  const kbCap = HEAT.wallKenBurns > 0 ? HEAT.wallKenBurns : (lighter || shmPaced ? 0 : 2);
  const drift = kbCap > 0
    ? new Set([...middleCells(cols, rows, cell, w, h, total)].filter((i) => !moverAt.has(i)).slice(0, kbCap))
    : new Set();
  const tilePx = Math.round(cell * (lighter ? 1 : Math.min(1.5, doc?.defaultView?.devicePixelRatio || 1)));
  /* Hosted/SHM/lighter desktop collapses all static Wall tiles into one software-backed <canvas> so 16 cells don't promote 16 GPU FBOs. */
  const wantSingleWall = lighter || shmPaced || !!ctx.hosted;
  const wallCanvas = wantSingleWall && typeof doc?.createElement === 'function' ? doc.createElement('canvas') : null;
  const wallCtx = wallCanvas?.getContext?.('2d', { willReadFrequently: true }) || wallCanvas?.getContext?.('2d') || null;
  const singleMode = Boolean(wallCtx);
  let wallScale = 1;
  if (singleMode) {
    const wallW = Math.max(1, cols * cell), wallH = Math.max(1, rows * cell);
    wallScale = Math.min(1, 1280 / Math.max(wallW, wallH));
    wallCanvas.width = Math.max(1, Math.round(wallW * wallScale));
    wallCanvas.height = Math.max(1, Math.round(wallH * wallScale));
    wallCanvas.style.cssText = 'position:absolute;left:0;top:0;width:100%;height:100%;display:block;pointer-events:none;';
    grid.appendChild?.(wallCanvas);
  }
  let n = 0;
  const niche = (base) => themeNiche(themeLists(ctx), base, ctx.rng);
  const add = () => {
    if (n >= total) return;
    const col = n % cols, row = Math.floor(n / cols);
    if (moverAt.has(n)) {
      const c = ctx.el('div', `position:absolute;left:${col * cell}px;top:${row * cell}px;width:${cell - 3}px;height:${cell - 3}px;box-sizing:border-box;border:3px solid var(--niche);background:var(--niche-soft);overflow:hidden;`, null, grid);
      if (!ctx.gentle && !singleMode) ctx.anim(c, [{ transform: 'scale(.3)', opacity: 0 }, { transform: 'scale(1)', opacity: 1 }], { duration: 220 });
      const slot = mediaSlot(ctx, c, { kind: 'mixed', card: false, motionPriority: 1 });
      slot.next(niche(NICHES.base));
      movers.push(slot);
    } else if (singleMode) {
      const rect = { dx: col * cell * wallScale, dy: row * cell * wallScale, dw: (cell - 3) * wallScale, dh: (cell - 3) * wallScale };
      const slot = singleWallSlot(ctx, doc, host, wallCanvas, wallCtx, rect, tilePx);
      slot.next(niche(NICHES.base));
      cells.push(slot);
    } else {
      const c = ctx.el('div', `position:absolute;left:${col * cell}px;top:${row * cell}px;width:${cell - 3}px;height:${cell - 3}px;box-sizing:border-box;border:3px solid var(--niche);background:var(--niche-soft);overflow:hidden;`, null, grid);
      if (!ctx.gentle) ctx.anim(c, [{ transform: 'scale(.3)', opacity: 0 }, { transform: 'scale(1)', opacity: 1 }], { duration: 220 });
      const slot = wallSlot(ctx, c, !drift.has(n), tilePx);
      slot.next(niche(NICHES.base));
      cells.push(slot);
    }
    n += 1;
  };
  const stop = ctx.every(ctx.gentle ? 400 : 190, () => { add(); if (n >= total) stop(); });
  stops.push(stop);
  /* Every tile turns over every few seconds, in a shuffled round so neighbours do not change together. */
  let order = [], at = 0, lastTurn = 0;
  const turnOne = () => {
    if (!cells.length) return;
    const now = Date.now();
    if (isLighter() && now - lastTurn < 1350) return;
    lastTurn = now;
    if (at >= order.length) { order = cells.map((_, i) => i).sort(() => ctx.rng() - 0.5); at = 0; }
    cells[order[at++]]?.next(niche(ctx.rng() < 0.5 ? NICHES.base : NICHES.second));
  };
  const turnMs = Math.max(lighter ? 1400 : 800, Math.round((lighter ? 16000 : 12000) / Math.max(1, total - MOVERS)), HEAT.wallTurns > 0 ? Math.round(1000 / HEAT.wallTurns) : 0);
  stops.push(ctx.every(ctx.gentle ? 520 : turnMs, turnOne));
  stops.push(ctx.every(ctx.gentle ? 16000 : 8500, () => { const m = movers[Math.floor(ctx.rng() * movers.length)]; if (m && !m.busy) m.next(niche(NICHES.base)); }));
  const clearPicTimers = () => {
    for (const id of picTimers) win.clearTimeout?.(id);
    picTimers.length = 0;
  };
  stops.push(ctx.on('pictures', () => {
    clearPicTimers();
    for (const m of movers) m.next(niche(NICHES.base));
    cells.forEach((c, idx) => {
      const id = win.setTimeout?.(() => {
        if (host.isConnected) c.next(niche(NICHES.base));
      }, idx * 80);
      if (id) picTimers.push(id);
    });
  }));
  /* A plate in the page's own colour, so the page's ink always reads on it, whatever the theme did to both. */
  ctx.css('#counter{background:color-mix(in srgb,var(--page) 88%,transparent);-webkit-background-clip:border-box;background-clip:border-box;color:var(--ink);padding:0 14px;border-radius:6px}#l-meters{background:color-mix(in srgb,var(--page) 80%,transparent);padding:0 8px;border-radius:4px}#more{background:color-mix(in srgb,var(--page) 80%,transparent);width:max-content;margin-left:auto;margin-right:auto;padding:0 8px;border-radius:4px}');
  return { host, off() { clearPicTimers(); for (const s of stops) s?.(); stops.length = 0; for (const c of cells) c.clear?.(); for (const m of movers) m.clear?.(); if (wallCanvas) { try { wallCanvas.width = wallCanvas.height = 0; } catch {} wallCanvas.remove?.(); } host.remove(); } };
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
      const s = screen(ctx, { kind: 'clip', ratio: 0.56, wide: true, first: -1, niche: 'clip', css: 'background:#111;', motionPriority: 3 });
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
