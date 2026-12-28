/* ============================================================================
 * dome/feed/dealer.js - puts the feed's cuts on the dome's tiles (lane A,
 * points 3 and 4; wave 2, item 1).
 *
 * Every tile slot shows one cut. Dealing a cut loads its picture first (a still
 * at 512 px, 1024 for the watched tile; a GIF at 320 px; a video's 512 px
 * poster, captured once per clip and kept) and only then crossfades it in, so
 * a tile never goes blank.
 *
 * Wave 2, every tile in view moves. A still drifts inside its frame (the shader,
 * look.still), a GIF plays as a GIF, and a video tile wears a flipbook of its
 * own cut (flipbook.js) as soon as the one capture slot has reached it, the
 * tiles nearest the gaze first; it crossfades from its poster into the book.
 * Live decoders go where the eyes are: the watched tile first, the tile the head
 * approaches next, then the video tiles nearest the centre of the view (a live
 * one keeps its place unless another is clearly nearer), at most the decoder
 * slots less the one kept for captures (3 slots: 2 live). A tile going live
 * crossfades from its book into the clip, and a tile whose decoder is taken
 * away crossfades back to its book (or poster) before the decoder is let go:
 * never a pop. The capture stands aside for posters and gives its slot up to
 * the watched tile when that one cannot go live.
 *
 * The ambient re-deal: one tile, never the watched one, is re-dealt through the
 * feed's own swap about every 1.75 s with a 1.6 s crossfade, slower while the
 * session is shallow. A page turn deals the whole next page as a wave that
 * spreads from the watched direction over about 1.5 s; the next page is
 * prefetched once a page has settled so the wave rarely waits on the network.
 * Tile angles are read where the tiles are now (they drift). Nothing in frame()
 * allocates.
 *
 * Wave 4. Pictures are loaded at the size their tile is drawn at (SIZE: texels
 * a degree of the tile's patch, tiles.patchOf), and a flipbook takes only its
 * tile's window (flipbook.js), so a denser dome of smaller tiles is sharper and
 * holds about the same memory; the books together stay under SIZE.bookBudgetMb,
 * the books furthest behind the head giving way first (their tiles rest on their
 * posters). The feed's no-repeat rule (domeFeed.js) is told what is on the dome
 * (setBusy), and the pool is topped up from the kit's dome pool whenever the
 * items never dealt run low (media.topUp, at most every SIZE.topUpS seconds).
 * ==========================================================================*/

import { cutStartSec } from './domeFeed.js';
import { angleBetween } from '../shell/layout.js';
import { STILL_TILE, STILL_MAX, LIVE_CAP } from './media.js';
import { createFlipbooks, rankBook, mayStart, BOOK, cellFor } from './flipbook.js';
import { createClipDeck } from './clipDeck.js';
import { pageDeal } from '../core/motion.js';
import { fitsTile, LOWRES } from './lowres.js';

export const DEAL = Object.freeze({ everyDeepS: 1.75, everyShallowS: 3.2, fadeS: 1.6, waveS: 1.5, waveFadeS: 0.9, swapFadeS: 0.7,
  prefetchAfterS: 3, gifUploadsPerFrame: 4, posterCache: 12, warmLiveS: 0.25,
  liveFadeS: 0.35, fallbackFadeS: 0.6, bookFadeS: 0.6, liveViewDeg: 50, liveKeepDeg: 12, bookTries: 2, bookRetryS: 0.5,
  meltS: 0.9 });   // wave 3: a real clip melting into the watched tile as it comes forward (HERO.inS)

/** Wave 4: texels a degree of a tile's patch for stills and posters (the headset draws about 14 eye-buffer pixels
 *  a degree at sharp 1.2), the books' budget, and the pool's top-up. */
export const SIZE = Object.freeze({ stillTpd: 12, posterTpd: 8, stillMaxLong: 768, posterMaxLong: 512,
  bookBudgetMb: 72, evictDeg: 80, topUpS: 12, freshPages: 4 });

/** Wave 5, a preset switch: the pool's first answer is asked for fillPages pages of the new niches and waited for
 *  at most waitMs; the new page is dealt a tile every stepS from the gaze outward; the pool is topped up every
 *  fastTopUpS for fastForS after it. */
export const NICHE = Object.freeze({ fillPages: 1, waitMs: 8000, stepS: 0.06, fastTopUpS: 3, fastForS: 45, viewDeg: 50 });

/** Wave 4: the texels a picture needs to cover tile patch p ({ wDeg, hDeg }) at tpd texels a degree. Pure. */
export function texelsFor(p, tpd, maxLong) {
  if (!p) return { w: 0, h: 0, maxLong };
  return { w: Math.round(p.wDeg * tpd), h: Math.round(p.hDeg * tpd), maxLong, pa: p.pa || 0 };
}

/** Wave 4: the book to give way when a new one would pass the budget: the furthest from the gaze past evictDeg,
 *  or -1. books: [{ i, angle, bytes }]. Pure. */
export function evictFor(books, liveBytes, addBytes, budgetBytes, evictRad) {
  if (liveBytes + addBytes <= budgetBytes) return -2;   // no need
  let best = -1, bestA = evictRad;
  for (const b of books) if (b.angle > bestA) { bestA = b.angle; best = b.i; }
  return best;
}

/**
 * Wave 3, the pure rule for what a watched or warm tile needs: 'own' when what it shows is a real clip (its own
 * element plays the clip through), 'melt' when a real clip has to be melted into it, 'none' for no tile.
 */
export function needOf(cur, isClip) {
  if (!cur) return 'none';
  return cur.kind === 'video' && isClip(cur) ? 'own' : 'melt';
}

/** A feed-shaped cut for a clip the deck melted in: the whole clip from its start, never scored as a feed view. */
export function meltCut(item, durationSec) {
  return { asset: { id: item.id, type: 'video', origin: item.remote ? 'online' : 'local', domeKind: 'video', item,
    durationMs: durationSec > 0 ? Math.round(durationSec * 1000) : null, width: null, height: null },
  assetId: item.id, k: 0, segId: null, durKnown: false, lenSec: BOOK.spanS, seed: 0, melt: true, surfaceKey: 'melt:' + item.id };
}

const DEG = Math.PI / 180;
const STILL_LOOK = Object.freeze({ still: true });

export function createDealer({ media, dfeed, shell, dome, now = () => performance.now() / 1000 }) {
  const slots = [];
  const posters = new Map();      // asset id -> { promise, value, refs }
  const prefetched = new Map();   // surfaceKey -> promise of content
  // lane quest2: the sharp swaps prepared for the watched tile (surfaceKeys); a swap only acts on the watched tile,
  // so they are released when the gaze moves on (each glance used to leave two 1024 px stills behind until a page turn)
  let focusPre = [];
  let tiles = null, n = 0;
  let focused = -1, warm = -1;
  // pass 23 (lane PERF): the most a live tile's clip reaches its texture, in seconds between uploads (30 a second by
  // default); the house asks for fewer while a Play level runs (house/main.js LEVEL_TILES), setLiveStep(null) restores
  let liveStepS = 1 / 30;
  // pass 23 (lane PERF, the governor's rung): held, the live clips stop reaching their textures and their videos pause
  // (the decoders rest); let go, each paused one plays again from where it stood
  let liveHeld = false;
  const heldVids = new Set();
  const tickLive = (h) => { if (!liveHeld) { h.tick(liveStepS); return; } const v = h.video; if (v && !v.paused) { try { v.pause(); } catch (e) { /* ignore */ } heldVids.add(v); } };
  let gazeAz = 0, gazeEl = 0;
  let dealClock = 0, prefetchAt = -1, disposed = false, bookRetryAt = 0;
  // wave 5: slotRetries = deals whose poster waited out its decoder and were dealt again with the SAME item (never
  // counted as failed, never burning an item); bookTurns = books started on their turn while posters waited
  // wave 12: lowres = stills passed over on a tile too big for their own pixels, lowresTaken = taken anyway after
  // LOWRES.triesPerDeal pass-overs in a row
  const counts = { dealt: 0, failed: 0, waves: 0, swaps: 0, liveNow: 0, livePeak: 0, fallbacks: 0, yields: 0, slotRetries: 0, bookTurns: 0,
    lowres: 0, lowresTaken: 0 };
  let turnGrant = -1;             // wave 5: media.stats.posterGrants when the last book started while posters waited
  const books = media && media.makeVideo && media.THREE ? createFlipbooks({ THREE: media.THREE, media, now }) : null;
  const cands = [];               // the capture's candidates, pooled
  // wave 3: the watched tile is always a real clip
  const deck = media && media.wakeVideo && media.items ? createClipDeck({ media, now }) : null;
  let claim = null;               // the deck's clip, claimed for a warm or watched tile: { handle, item, info, fallback, slot }
  const exclude = new Set();
  const clipCounts = { melts: 0, meltsFromReady: 0, meltsFresh: 0, meltsFallback: 0, meltsCropped: 0, through: 0, leavePosters: 0, claims: 0, givenBack: 0,
    focusAt: -1, movingAt: -1, lastFocusToMovingMs: -1, focusToMovingMs: [], watchedIsClip: false, watchedMoving: false };
  const isClipContent = (c) => !!(c && c.kind === 'video' && (c.melted || (deck && deck.isClip(c.item))));
  // wave 4: the pool's top-up and the books' budget
  const pool = { topUps: 0, added: 0, lastAt: -1e9, pending: false, evicted: 0, refusedForBudget: 0 };

  function bind(tileSet) {
    tiles = tileSet;
    n = tiles.tiles.length;
    slots.length = 0;
    cands.length = 0;
    for (let i = 0; i < n; i++) {
      slots.push({ i, cut: null, cur: null, token: 0, dealtAt: -1e9, live: null, loading: false, showAt: 0, pendingId: null });
      cands.push({ i: 0, angle: 0, live: false });
    }
    // wave 5: a preset set before the media was made with it (main.js not handing `dome` to createMedia) switches
    // now; the same niches again do nothing
    if (dome && dome.preset && Array.isArray(dome.preset.niches)) applyPreset(dome.preset);
  }

  // wave 6 (lane FRAMES): a new texture reaches the GPU through media's upload queue (feed/uploads.js), a few a frame
  // and before render; whenUp(tex, fn) runs fn in the frame it is in (at once without a queue), warmUp(c) uploads ahead
  const up = media && media.uploads ? media.uploads : null;
  const whenUp = (tex, fn) => { if (up && tex) up.ready(tex, fn); else fn(); };
  const warmUp = (c) => { const t = up && c ? restTex(c) : null; if (t) up.warm(t); };

  const angleOf = (i) => { const c = tiles.tiles[i].cur; return angleBetween(c.az, c.el, gazeAz, gazeEl); };
  /** Wave 4: slot i's patch in degrees (tiles.patchOf), or null before the tiles are bound. */
  const patchAt = (i) => (tiles && tiles.patchOf && i >= 0 && i < n ? tiles.patchOf(i) : null);

  // ---- content --------------------------------------------------------------------
  function posterFor(cut, i = -1) {
    const a = cut.asset;
    let p = posters.get(a.id);
    if (!p) {
      p = { refs: 0, value: null, promise: null };
      const patch = patchAt(i);
      const need = patch ? texelsFor(patch, SIZE.posterTpd, SIZE.posterMaxLong) : null;
      p.promise = media.capturePoster(a.item, (dur) => cutStartSec(cut, dur), need).then((v) => {
        p.value = v;
        if (v.durationSec > 0 || v.w) dfeed.noteMeta(a, { durationMs: v.durationSec > 0 ? Math.round(v.durationSec * 1000) : null, width: v.w, height: v.h });
        if (deck && v.durationSec > 0) deck.note(a.item, { durationSec: v.durationSec });
        return v;
      }, (e) => { posters.delete(a.id); throw e; });
      posters.set(a.id, p);
      trimPosters();
    }
    return p;
  }
  function trimPosters() {
    if (posters.size <= DEAL.posterCache) return;
    for (const [id, p] of posters) {
      if (posters.size <= DEAL.posterCache) break;
      if (p.refs <= 0 && p.value) { p.value.dispose(); posters.delete(id); }
    }
  }

  /** Load what a cut shows: { kind, item, cut, tex, aspect, gif?, poster?, book?, dispose() }. */
  async function prepare(cut, sharp, i = -1, allowLow = false) {
    const kind = cut.asset.domeKind;
    const item = cut.asset.item;
    if (kind === 'still') {
      // wave 4: decoded at the size its tile is drawn at (the watched tile's copy stays STILL_MAX)
      const patch = sharp ? null : patchAt(i);
      // wave 12 (lowres.js): a resting tile takes a still only when its own pixels give LOWRES.minTpd texels a
      // degree there; a size already read is checked before anything is fetched
      if (patch && !allowLow) {
        const known = media.sizeOf ? media.sizeOf(item) : null;
        if (known && !fitsTile(known[0], known[1], patch)) { const e = new Error('still too small for its tile'); e.code = 'lowres'; throw e; }
      }
      const need = patch ? { ...texelsFor(patch, SIZE.stillTpd, SIZE.stillMaxLong), deg: patch, allowLow } : null;
      const want = sharp ? STILL_MAX : need || STILL_TILE;
      const s = media.loadPicture ? await media.loadPicture(item, want) : await media.loadStill(item, want);
      if (s.kind === 'gif') return { kind: 'gif', item, cut, tex: s.tex, aspect: s.aspect, gif: s, dispose() { s.dispose(); } };
      return { kind, item, cut, tex: s.tex, aspect: s.innerAspect || s.aspect, still: s, crop: s.crop || null,
        look: s.crop || s.shape ? { still: true, crop: s.crop || null, shape: s.shape || 0 } : STILL_LOOK, dispose() { s.dispose(); } };
    }
    if (kind === 'gif') {
      const g = await media.loadGif(item);
      return { kind, item, cut, tex: g.tex, aspect: g.aspect, gif: g, dispose() { g.dispose(); } };
    }
    const p = posterFor(cut, i);
    p.refs++;
    let v;
    try { v = await p.promise; } catch (e) { p.refs--; throw e; }
    let freed = false;
    // a clip padded with bars shows only the picture inside them (bars.js): its window and that window's aspect
    const crop = v.crop || null;
    return { kind: 'video', item, cut, tex: v.tex, aspect: crop ? v.innerAspect : v.aspect, poster: v, crop,
      look: crop ? { crop } : null, liveLook: crop ? { crop } : null,
      book: null, bookLook: null, bookJob: null, bookTries: 0, liveTex: null,
      dispose() { if (freed) return; freed = true; p.refs--; trimPosters(); } };
  }

  /** Wave 5: a clip's length as known now: its captured poster's, else its head read's (a poster taken as a
   *  picture knows no length), else 0. */
  function durOf(c) {
    const d = c && c.poster ? c.poster.durationSec : 0;
    if (d > 0) return d;
    const inf = deck && c && c.item ? deck.infoOf(c.item) : null;
    return inf && inf.durationSec > 0 ? inf.durationSec : 0;
  }

  /** What a content shows when it is not live: its flipbook, else its picture. */
  function restTex(c) { return c.book ? c.book.tex : c.tex; }
  // wave 4: a windowed book holds just its tile's window, so it is fitted by that window's aspect
  function restAspect(c) { return c.book && c.book.windowed ? c.book.fitAspect : c.aspect; }
  function restLook(c) { return c.book ? c.bookLook : (c.look || null); }

  function take(cut, sharp, i, allowLow = false) {
    const pre = prefetched.get(cut.surfaceKey);
    if (pre) { prefetched.delete(cut.surfaceKey); return pre; }
    return prepare(cut, sharp, i, allowLow);
  }

  function release(c) {
    if (!c) return;
    c.released = true;
    if (c.live) { c.live.retire(); c.live = null; }
    if (c.bookJob && books && books.job === c.bookJob) books.abort();
    c.bookJob = null;
    if (c.book) { c.book.dispose(); c.book = null; c.bookLook = null; }
    if (c.held) { c.held = false; media.drop(c.item); }
    try { c.dispose(); } catch (e) { /* ignore */ }
  }

  // ---- dealing ----------------------------------------------------------------------
  /** Deal `cut` onto slot i after `delay` seconds (a wave), fading over `dur`, sliding by `slide`. */
  function deal(i, cut, { delay = 0, dur = DEAL.fadeS, slide = 0, allowLow = false } = {}) {
    const s = slots[i];
    if (!s || !cut) return;
    const token = ++s.token;
    s.loading = true;
    s.pendingId = cut.asset ? cut.asset.id : null;   // wave 4: on its way to the dome counts as on it
    const startAt = now() + delay;
    take(cut, i === focused, i, allowLow).then((c) => {
      if (disposed || s.token !== token) { release(c); return; }
      const go = () => {
        if (disposed || s.token !== token) { release(c); return; }
        s.loading = false;
        s.pendingId = null;
        const outgoing = s.cur;
        // the outgoing clip freezes on its last frame while it fades; its decoder goes when the fade is done
        // (unless the sound lane is fading its sound out: then it plays on until it is retired, media.pauseSoft)
        if (outgoing && outgoing.live) media.pauseSoft(outgoing.live.video);
        s.live = null;
        s.cur = c; s.cut = cut; s.dealtAt = now();
        s.lowTries = 0;
        if (!c.held) { c.held = true; media.hold(c.item); }
        tiles.show(i, restTex(c), restAspect(c), { dur, slide, look: restLook(c), onDone: () => release(outgoing) });
        counts.dealt++;
        if (i === focused && c.kind === 'still' && c.still && c.still.maxDim < STILL_MAX) sharpen(i);
      };
      // wave 6: shown in the frame that uploads its texture, before render (feed/uploads.js), never uploaded mid-draw
      const show = () => whenUp(restTex(c), go);
      const wait = startAt - now();
      if (wait > 0.01) setTimeout(show, wait * 1000); else show();
    }).catch((e) => {
      if (s.token !== token) return;
      if (e && e.code === 'stale') {
        // wave 5: dropped from the load queue by a niche switch; the old picture stays and the feed deals the tile
        // again (nothing counted failed)
        // (a turn later, so the switch's own turn-over, which deals every tile, comes first and this one stands down)
        setTimeout(() => {
          if (disposed || s.token !== token) return;
          s.loading = false; s.pendingId = null;
          const next = dfeed.swap(i, 'next');
          if (next) deal(i, next, { dur });
        }, 0);
        return;
      }
      if (e && e.code === 'lowres' && !disposed) {
        // wave 12 (lowres.js): too small for this tile. The old picture stays, the next cut is dealt here (nothing
        // counted failed); the small one stays in the pool for smaller tiles and the flash and pop pictures. After
        // LOWRES.triesPerDeal pass-overs in a row the next one is taken whatever its size, so the tile always fills.
        counts.lowres++;
        s.lowTries = (s.lowTries || 0) + 1;
        const anyway = s.lowTries >= LOWRES.triesPerDeal;
        if (anyway) counts.lowresTaken++;
        setTimeout(() => {
          if (disposed || s.token !== token) return;
          s.loading = false; s.pendingId = null;
          const next = dfeed.swap(i, 'next');
          if (next) deal(i, next, { dur, allowLow: anyway });
          if (anyway) s.lowTries = 0;
        }, 0);
        return;
      }
      if (e && e.code === 'slot' && !disposed) {
        // wave 5: the poster waited its turn for a decoder and ran out: the same item is dealt again, the old
        // picture stays meanwhile, and nothing is counted failed or used up
        counts.slotRetries++;
        setTimeout(() => { if (s.token === token && !disposed) deal(i, cut, { dur }); }, 1000);
        return;
      }
      s.loading = false;
      s.pendingId = null;
      counts.failed++;
      // a picture that will not load is skipped: the feed deals that tile again
      if (!disposed) setTimeout(() => { if (s.token === token) { const next = dfeed.swap(i, "next"); if (next) deal(i, next, { dur }); } }, 1500);
    });
  }

  /** The watched still gets its 1024 px copy, swapped in place. */
  function sharpen(i) {
    const s = slots[i];
    const c = s && s.cur;
    if (!c || c.kind !== 'still' || !c.still || c.still.maxDim >= STILL_MAX || c.sharpening) return;
    c.sharpening = true;
    media.loadStill(c.item, STILL_MAX, { asStill: true }).then((big) => whenUp(big.tex, () => {
      c.sharpening = false;
      if (disposed || s.cur !== c) { big.dispose(); return; }
      const old = c.still;
      c.crop = big.crop || null;
      c.look = c.crop ? { still: true, crop: c.crop } : STILL_LOOK;
      c.aspect = big.innerAspect || big.aspect;
      tiles.replaceCurrent(i, big.tex, c.aspect, c.look);
      c.still = big; c.tex = big.tex;
      c.dispose = () => big.dispose();
      old.dispose();
    })).catch(() => { c.sharpening = false; });
  }

  // ---- the page -------------------------------------------------------------------------
  function dealPage(cuts, originAz, originEl, { wave = true } = {}) {
    counts.waves++;
    const pd = pageDeal(DEAL.waveFadeS);   // wave 6 (lane MOTION): in low motion one cross-fade in place, no wave
    for (let i = 0; i < n; i++) {
      const cut = cuts[i];
      if (!cut) continue;
      const t = tiles.tiles[i].cur;
      const delay = wave && pd.wave ? (angleBetween(t.az, t.el, originAz, originEl) / Math.PI) * DEAL.waveS : 0;
      deal(i, cut, { delay, dur: pd.dur });
    }
    prefetchAt = now() + DEAL.waveS + DEAL.prefetchAfterS;
    dealClock = 0;
  }

  /** Load the next page's pictures ahead (stills, GIFs and posters; nothing live). */
  function prefetchNext() {
    prefetchAt = -1;
    for (const p of prefetched.values()) p.then(release, () => {});
    prefetched.clear();
    const cuts = dfeed.turn('next');
    dfeed.turn('prev');
    for (let k = 0; k < cuts.length; k++) {
      const cut = cuts[k];
      if (!cut || prefetched.has(cut.surfaceKey)) continue;
      const pr = prepare(cut, false, k);
      pr.then(warmUp, () => {});   // wave 6: in the GPU a few a frame before the page turns to it
      prefetched.set(cut.surfaceKey, pr);
    }
  }

  function turnPage(dir, originAz, originEl) {
    const cuts = dfeed.turn(dir === 'prev' ? 'prev' : 'next');
    dealPage(cuts, originAz, originEl);
    return cuts;
  }

  function swap(i, dir) {
    const cut = dfeed.swap(i, dir);
    if (!cut) return null;
    counts.swaps++;
    deal(i, cut, { dur: DEAL.swapFadeS, slide: dir === 'back' ? -1 : 1 });
    // load what the next swap either way would deal, before the stick moves again
    prepareSwaps(i);
    return cut;
  }

  /** The sharp next and back of tile i, ready for the stick; kept while i is the watched tile. */
  function prepareSwaps(i) {
    for (const d of ['next', 'back']) {
      const p = dfeed.peek(i, d);
      if (p && !prefetched.has(p.surfaceKey)) { const pr = prepare(p, true, i); pr.then(warmUp, () => {}); prefetched.set(p.surfaceKey, pr); }
      if (p && i === focused && !focusPre.includes(p.surfaceKey)) focusPre.push(p.surfaceKey);
    }
  }
  /** Lane quest2: the gaze left the tile; the swaps prepared for it that no swap took are released. */
  function dropSwaps() {
    for (const key of focusPre) {
      const pr = prefetched.get(key);
      if (pr) { prefetched.delete(key); pr.then(release, () => {}); }
    }
    focusPre = [];
  }

  function setFocused(i) {
    if (i === focused) return;
    dropSwaps();
    focused = i;
    clipCounts.focusAt = i >= 0 ? now() : -1;
    clipCounts.movingAt = -1;
    clipCounts.watchedMoving = false;
    if (i >= 0) {
      sharpen(i);
      prepareSwaps(i);
    }
  }

  // ---- live video -----------------------------------------------------------------------
  // Wave 3. The decoders, most wanted first, within the slots less the one kept for captures: the watched tile
  // (its own clip played through when it shows a real clip, else the deck's clip claimed to melt into it), the
  // warm tile (the same), the deck's ready clip for the next glance, then the video tiles nearest the view.
  const liveWant = [];
  const isVid = (i) => i >= 0 && i < n && slots[i] && slots[i].cur && slots[i].cur.kind === 'video';
  let meltFor = -1, readyRoom = false;
  function wantedLive() {
    liveWant.length = 0;
    meltFor = -1; readyRoom = false;
    const max = Math.max(1, media.maxDecoders - 1);
    let used = 0;
    const needAt = (i) => (i < 0 || i >= n || !slots[i] ? 'none' : deck ? needOf(slots[i].cur, isClipContent) : (isVid(i) ? 'own' : 'none'));
    const fNeed = needAt(focused);
    if (fNeed === 'own') { liveWant.push(focused); used++; } else if (fNeed === 'melt') { meltFor = focused; used++; }
    if (warm >= 0 && warm !== focused && used < max) {
      const wNeed = needAt(warm);
      if (wNeed === 'own') { liveWant.push(warm); used++; } else if (wNeed === 'melt' && meltFor < 0) { meltFor = warm; used++; }
    }
    if (deck && used < max) { readyRoom = true; used++; }
    // then the video tiles nearest the centre of the view; a live one keeps its place unless another is clearly nearer
    while (used < max) {
      let best = -1, bestA = DEAL.liveViewDeg * DEG;
      for (let i = 0; i < n; i++) {
        if (!isVid(i) || i === meltFor || liveWant.includes(i)) continue;
        let a = angleOf(i);
        if (slots[i].cur.live) a -= DEAL.liveKeepDeg * DEG;
        if (a < bestA) { bestA = a; best = i; }
      }
      if (best < 0) break;
      liveWant.push(best);
      used++;
    }
    return liveWant;
  }

  /** Slot i's decoder is taken away: crossfade back to its book or poster, then let the decoder go. A melted clip
   *  has neither yet: it keeps the frame it was showing as its poster (grabbed now), and the flipbook capture may
   *  give it a book later. */
  function fallBack(i, c) {
    const w = c.live;
    if (c.melted && !c.book && !c.tex) {
      const g = media.grabFrame(w.video);
      if (g) { c.leave = g; c.tex = g.tex; c.aspect = g.aspect * (c.aspectScale || 1); clipCounts.leavePosters++; }
    }
    if (!restTex(c)) {
      // nothing to rest on: the tile is dealt afresh and the clip goes with the outgoing picture
      if (!c.redealing) { c.redealing = true; const next = dfeed.swap(i, 'next'); if (next) deal(i, next, { dur: DEAL.fallbackFadeS }); }
      return;
    }
    c.live = null; slots[i].live = null;
    const showing = c.liveTex && tiles.current(i) === c.liveTex;
    c.liveTex = null;
    if (!showing) { w.retire(); return; }
    counts.fallbacks++;
    media.pauseSoft(w.video);
    tiles.show(i, restTex(c), restAspect(c), { dur: DEAL.fallbackFadeS, look: restLook(c), onDone: () => w.retire() });
  }

  /** The ids on the dome or held by the deck, which the next clip must not repeat. */
  function onDome() {
    exclude.clear();
    for (let i = 0; i < n; i++) {
      const c = slots[i].cur;
      if (c && c.item) exclude.add(c.item.id);
      if (slots[i].pendingId) exclude.add(slots[i].pendingId);
    }
    if (claim) exclude.add(claim.item.id);
    if (deck && deck.ready) exclude.add(deck.ready.item.id);
    return exclude;
  }
  // wave 4: the feed's no-repeat rule keeps everything on the dome off the next deal
  if (dfeed && dfeed.setBusy) dfeed.setBusy(() => (tiles ? onDome() : null));

  /** The claimed clip is moving: it melts into watched tile i as the tile comes forward. */
  function meltIn(i) {
    const s = slots[i], old = s.cur, r = claim;
    claim = null;
    const h = r.handle;
    const d = h.durationSec || r.info.durationSec || 0;
    let leaveRef = null;
    // a clip padded with bars shows only the picture inside them, as a poster would (bars.js), read from the frame
    // it shows now: a bar's edge would be a straight line across the watched tile
    const inner = media.padOf ? media.padOf(h.video) : null;
    const crop = inner ? inner.crop : null;
    if (crop) clipCounts.meltsCropped++;
    const look = crop ? { crop } : null;
    const mc = { kind: 'video', item: r.item, cut: meltCut(r.item, d), tex: null,
      aspect: (h.aspect || 16 / 9) * (inner ? inner.aspectScale : 1), aspectScale: inner ? inner.aspectScale : 1,
      poster: { durationSec: d, startSec: 0 }, crop, look, liveLook: look,
      book: null, bookLook: null, bookJob: null, bookTries: 0, live: h, liveTex: h.tex, melted: true, held: true,
      get leave() { return leaveRef; }, set leave(g) { leaveRef = g; },
      dispose() { if (leaveRef) { leaveRef.dispose(); leaveRef = null; } } };
    if (old && old.live) media.pauseSoft(old.live.video);
    s.cur = mc; s.cut = mc.cut; s.dealtAt = now(); s.live = h;
    tiles.show(i, h.tex, mc.aspect, { dur: DEAL.meltS, look, onDone: () => release(old) });
    deck.shown(r.item);
    deck.note(r.item, { durationSec: d, hasAudio: h.hasAudio });
    clipCounts.melts++;
    if (r.fromReady) clipCounts.meltsFromReady++; else clipCounts.meltsFresh++;
    if (r.fallback) clipCounts.meltsFallback++;
  }

  /** The deck's side of a frame: the claim follows the tile that needs a clip, melts in once it moves, and the
   *  ready clip is kept or let go by the room left for it. */
  function stepClips() {
    if (!deck) return 0;
    let short = 0;
    if (claim && claim.slot !== meltFor) {
      if (meltFor >= 0) claim.slot = meltFor;
      else { deck.giveBack(claim); claim = null; clipCounts.givenBack++; }
    }
    if (!claim && meltFor >= 0) {
      const r = deck.take();
      if (r) { claim = r; claim.fromReady = true; }
      else if (media.gate.canReserve()) {
        const p = deck.pick(onDome());
        const h = p ? media.wakeVideo(p.item, 0, 0) : null;
        if (h) { media.hold(p.item); claim = { handle: h, item: p.item, info: p.info, fallback: p.fallback, fromReady: false }; }
      } else {
        short++;
        if (meltFor === focused && books && books.busy) { books.yieldPartial(); counts.yields++; }
      }
      if (claim) { claim.slot = meltFor; claim.handle.go(); clipCounts.claims++; }
    }
    if (claim) {
      tickLive(claim.handle);
      if (claim.slot === focused && claim.handle.tex && !slots[focused].loading) meltIn(focused);
    }
    if (readyRoom) { if (!deck.ready && !deck.makeReady(onDome())) short++; }
    else if (deck.ready) deck.retireReady();
    deck.frame();
    return short;
  }

  function stepLive() {
    const want = wantedLive();
    let live = 0;
    for (let i = 0; i < n; i++) {
      const s = slots[i];
      const c = s.cur;
      if (!c || !c.live) continue;
      if (!want.includes(i)) { fallBack(i, c); continue; }
      live++;
      // the watched or warm tile plays its real clip through, from where it is
      if ((i === focused || i === warm) && !c.live.through && isClipContent(c)) { c.live.playThrough(); clipCounts.through++; }
      // polish round: a resting tile's clip reaches its texture small (media.js LIVE_CAP), the watched one whole
      if (c.live.cap) c.live.cap(i === focused || i === warm ? 0 : LIVE_CAP.rest);
      tickLive(c.live);
      const lt = c.live.tex;
      const shown = tiles.current(i);
      if (lt && shown !== lt) {
        // into the clip from the book: a short crossfade (in place while another fade runs)
        c.liveTex = lt;
        const asp = c.crop ? c.aspect : (c.live.aspect || c.aspect);
        if (tiles.fading(i)) tiles.replaceCurrent(i, lt, asp, c.liveLook);
        else tiles.show(i, lt, asp, { dur: DEAL.liveFadeS, look: c.liveLook });
      } else if (!lt && c.liveTex && shown === c.liveTex && restTex(c)) {
        // the clip stalled: back to the book until it moves again
        c.liveTex = null;
        tiles.show(i, restTex(c), restAspect(c), { dur: DEAL.liveFadeS, look: restLook(c) });
      }
    }
    // wake at most one a frame, the most wanted first
    for (const i of want) {
      const c = slots[i].cur;
      if (!c || c.live || tiles.fading(i)) continue;
      if (!media.gate.canReserve()) {
        // the watched tile cannot go live because the capture holds the spare slot: the capture gives way
        if (i === focused && books && books.busy) { books.yieldPartial(); counts.yields++; }
        break;
      }
      const through = (i === focused || i === warm) && isClipContent(c);
      const dur = durOf(c);
      const w = media.wakeVideo(c.item, c.melted ? 0 : cutStartSec(c.cut, dur), through ? 0 : c.cut.lenSec);
      if (w) { c.live = w; slots[i].live = w; live++; if (through) clipCounts.through++; }
      break;
    }
    const clipShort = stepClips();
    // how long the watched tile took to show a moving real clip, from the moment the focus landed
    const fc = focused >= 0 && focused < n ? slots[focused].cur : null;
    clipCounts.watchedIsClip = isClipContent(fc);
    clipCounts.watchedMoving = !!(fc && fc.live && fc.liveTex && tiles.current(focused) === fc.liveTex && clipCounts.watchedIsClip);
    if (clipCounts.watchedMoving && clipCounts.movingAt < 0 && clipCounts.focusAt >= 0) {
      clipCounts.movingAt = now();
      clipCounts.lastFocusToMovingMs = Math.round((clipCounts.movingAt - clipCounts.focusAt) * 1000);
      clipCounts.focusToMovingMs.push(clipCounts.lastFocusToMovingMs);
      if (clipCounts.focusToMovingMs.length > 12) clipCounts.focusToMovingMs.shift();
      deck && deck.note(fc.item, { durationSec: fc.live.durationSec, hasAudio: fc.live.hasAudio });
    }
    counts.liveNow = live;
    if (live > counts.livePeak) counts.livePeak = live;
    return want.length - live + clipShort;
  }

  /** Numbers only (never an id or an address): the pool, the deck and the watched tile. */
  function clipStats() {
    const fc = focused >= 0 && focused < n ? slots[focused].cur : null;
    const inf = fc && deck ? deck.infoOf(fc.item) : null;
    const { focusAt, movingAt, ...rest } = clipCounts;
    return { ...rest, focusToMovingMs: clipCounts.focusToMovingMs.slice(), deck: deck ? deck.stats() : null, claimed: !!claim,
      claimSlot: claim ? claim.slot : -1, meltFor,
      watched: fc ? { kind: fc.kind, melted: !!fc.melted, live: !!fc.live, through: !!(fc.live && fc.live.through),
        durationSec: inf ? Math.round(inf.durationSec * 10) / 10 : null, hasAudio: inf ? inf.hasAudio : null,
        playingAt: fc.live ? Math.round(fc.live.video.currentTime * 10) / 10 : null, muted: fc.live ? fc.live.video.muted : null } : null };
  }

  // ---- flipbooks ------------------------------------------------------------------------------
  function showBook(c) {
    let i = -1;
    for (let k = 0; k < n; k++) if (slots[k].cur === c) { i = k; break; }
    if (i < 0) return;
    if (c.live && c.liveTex && tiles.current(i) === c.liveTex) return;   // live now: the book waits as its fallback
    if (tiles.current(i) !== c.tex) return;
    if (tiles.fading(i)) tiles.replaceCurrent(i, c.book.tex, restAspect(c), c.bookLook);
    else tiles.show(i, c.book.tex, restAspect(c), { dur: DEAL.bookFadeS, look: c.bookLook });
  }

  /** Wave 4: book i gives way (the budget): its tile goes back to its poster, and the book may be taken again
   *  later when the tile is in view. */
  function evictBook(i) {
    const c = slots[i] && slots[i].cur;
    if (!c || !c.book) return false;
    const book = c.book;
    c.book = null; c.bookLook = null; c.bookTries = 0;
    const showing = tiles.current(i) === book.tex;
    if (showing && c.tex) tiles.show(i, c.tex, c.aspect, { dur: DEAL.bookFadeS, look: c.look || null, onDone: () => book.dispose() });
    else if (showing) { c.book = book; return false; }   // nothing to rest on: it stays
    else book.dispose();
    pool.evicted++;
    return true;
  }
  const bookList = [];

  function stepBooks(dt, t, liveShort) {
    if (!books) return;
    books.frame(dt);
    if (books.busy || t < bookRetryAt) return;
    // wave 5: with posters waiting, a book may start once a poster has had a decoder since the last such book
    const grants = media.stats.posterGrants | 0;
    const waiting = media.stats.postersWaiting | 0;
    if (!mayStart({ used: media.video.live, max: media.maxDecoders, liveShort, postersWaiting: waiting, bookTurn: grants > turnGrant })) return;
    let m = 0;
    for (let i = 0; i < n; i++) {
      const s = slots[i], c = s.cur;
      if (!c || c.kind !== 'video' || c.book || c.bookJob || c.bookTries >= DEAL.bookTries || !c.poster || s.loading) continue;
      const k = cands[m++];
      k.i = i; k.angle = angleOf(i); k.live = !!c.live;
    }
    if (!m) return;
    // Only the first m are this frame's candidates. The pool is never cut short: shrinking its length and
    // growing it back left holes, and the next, longer list then wrote into an entry that was no longer there.
    const pick = rankBook(cands, undefined, m);
    if (pick < 0) return;
    const c = slots[pick].cur;
    // wave 4: the book is cut to its tile's window and sized for it; past the budget the book furthest behind
    // the head gives way, and a tile that far behind waits for the head to come round
    const patch = patchAt(pick);
    if (patch) {
      const add = cellFor(patch.wDeg, patch.hDeg).bytes;
      const budget = SIZE.bookBudgetMb * 1048576;
      if (books.counters.liveBytes + add > budget) {
        const pickAngle = angleOf(pick);
        bookList.length = 0;
        for (let i = 0; i < n; i++) { const b = slots[i].cur; if (b && b.book) bookList.push({ i, angle: angleOf(i), bytes: b.book.bytes }); }
        const out = pickAngle < SIZE.evictDeg * DEG ? evictFor(bookList, books.counters.liveBytes, add, budget, Math.max(SIZE.evictDeg * DEG, pickAngle + 20 * DEG)) : -1;
        if (out < 0 || !evictBook(out)) { pool.refusedForBudget++; bookRetryAt = t + DEAL.bookRetryS; return; }
      }
    }
    c.bookTries++;
    const job = books.start({
      item: c.item, startSec: cutStartSec(c.cut, durOf(c)), lenSec: c.cut.lenSec, aspect: c.aspect,
      tile: patch ? { pa: patch.pa, wDeg: patch.wDeg, hDeg: patch.hDeg, crop: c.crop || null } : null,
      onDone: (book) => {
        c.bookJob = null;
        if (disposed || c.released) { book.dispose(); return; }
        c.book = book;
        if (book.windowed) c.bookLook = { book: book.look.book, shape: c.aspect };   // its window has the bars cut off already
        else c.bookLook = c.crop ? { book: book.look.book, crop: c.crop } : book.look;
        showBook(c);
      },
      onFail: () => { c.bookJob = null; },
    });
    if (job) { c.bookJob = job; if (waiting > 0) { turnGrant = grants; counts.bookTurns++; } }
    else { c.bookTries--; bookRetryAt = t + DEAL.bookRetryS; }
  }

  // ---- per frame ----------------------------------------------------------------------------
  function frame(dt, depthN) {
    if (!tiles) return;
    const t = now();
    media.frame();
    // GIFs advance on their own clocks; uploads are capped per frame
    let uploads = 0;
    const ms = t * 1000;
    for (let i = 0; i < n; i++) {
      const c = slots[i].cur;
      if (c && c.gif && c.gif.tick(ms) && uploads < DEAL.gifUploadsPerFrame) { c.tex.needsUpdate = true; uploads++; }
    }
    const liveShort = stepLive();
    stepBooks(dt, t, liveShort);
    // the ambient re-deal
    dealClock += dt;
    const every = DEAL.everyShallowS + (DEAL.everyDeepS - DEAL.everyShallowS) * depthN;
    if (dealClock >= every) {
      dealClock = 0;
      let pick = -1, oldest = Infinity;
      for (let i = 0; i < n; i++) {
        const s = slots[i];
        if (i === focused || i === warm || s.loading || tiles.fading(i) || !s.cur) continue;
        if (s.cur.bookJob) continue;   // its flipbook is being taken
        // wave 5: after a preset switch a tile still showing an old niche goes first
        const at = wantedNow(s.cur) ? s.dealtAt : s.dealtAt - 1e6;
        if (at < oldest) { oldest = at; pick = i; }
      }
      if (pick >= 0) { const cut = dfeed.swap(pick, 'next'); if (cut) deal(pick, cut, { dur: DEAL.fadeS }); }
    }
    if (prefetchAt > 0 && t >= prefetchAt) prefetchNext();
    stepSwitch(t);
    topUp(t);
  }

  // ---- wave 5: a preset switch turns the dome over to the preset's niches ----------------------------------------
  // On 'preset' the niches go to media.switchNiches (the pool's first answer for them, about a page, and every item
  // of a niche no longer wanted shed from the media, the feed and the clip deck), then the feed's fresh page is dealt
  // one tile at a time from the gaze outward through the ordinary melt: each tile keeps its old picture until its
  // new one has loaded, so nothing goes blank. Until the page is full the ambient re-deal takes the tiles still
  // showing an old niche first, and the pool is topped up every NICHE.fastTopUpS for NICHE.fastForS.
  const sw = { switches: 0, pictures: 0, pending: 0, same: 0, off: 0, superseded: 0, at: -1, answeredMs: -1, added: 0, shed: 0, dealt: 0, skipped: 0, swapped: 0,
    viewMs: -1, halfMs: -1, fullMs: -1, wantedOnDome: 0, niches: null };
  let fastUntil = -1;
  let lastKeep = (it) => !media.wanted || media.wanted(it);   // what the last switch keeps (stepSwitch counts by it)
  const wantedNow = (c) => !c || !c.item || !media.wanted || media.wanted(c.item);
  function applyPreset(p) {
    if (disposed || !p || !Array.isArray(p.niches) || !media.switchNiches) return;
    sw.pending++;
    media.switchNiches(p.niches, { fill: NICHE.fillPages * Math.max(1, n), waitMs: NICHE.waitMs }).then((r) => {
      sw.pending--;
      takeSwitch(r);
    }, () => { sw.pending--; });
  }
  /** A niche switch's answer, or (lane MINE) a pictures pick's ({ added, shed }, media.setPictures): the dome turns
   *  over to what media.wanted now lets through, the same way for both. */
  function takeSwitch(r) {
    if (disposed || !r) return;
    if (r.same) { sw.same++; return; }
    if (r.superseded) { sw.superseded++; return; }
    if (r.off) { sw.off++; return; }
    if (r.refused) return;
    sw.switches++;
    if (r.pictures) sw.pictures++;
    // a pictures pick keeps what the pick shows (media.showing); a niche switch what its niches want
    const keep = r.pictures && media.showing ? media.showing : media.wanted;
    lastKeep = keep;
    sw.at = now() - r.ms / 1000; sw.answeredMs = r.ms; sw.added = r.added.length; sw.shed = r.shed;
    sw.halfMs = -1; sw.fullMs = -1; sw.viewMs = -1; if (r.niches) sw.niches = r.niches;
    if (r.added.length) dfeed.append(r.added);
    dfeed.retain(keep);
    if (deck) { deck.add(r.added); deck.shed(keep); }
    // a clip claimed for the watched tile from an old niche goes; the deck finds one of the new niches
    if (claim && !keep(claim.item)) { claim.handle.retire(); media.drop(claim.item); claim = null; }
    for (const pr of prefetched.values()) pr.then(release, () => {});
    prefetched.clear();
    prefetchAt = -1;
    // a pictures pick can leave fewer pictures than tiles (a small own folder): then a picture may show twice, so no
    // tile keeps a picture the pick has left out
    const short = !!r.pictures && Array.isArray(media.items) && media.items.length < n;
    turnOver(dfeed.turn('next'), keep, short);
    fastUntil = now() + NICHE.fastForS;
    pool.lastAt = -1e9;
  }
  const order = [];
  function turnOver(cuts, keep = media.wanted, repeats = false) {
    order.length = 0;
    for (let i = 0; i < n; i++) if (cuts[i]) order.push({ i, a: angleOf(i) });
    order.sort((x, y) => x.a - y.a);
    const seen = new Set();
    let k = 0;
    sw.skipped = 0; sw.swapped = 0; sw.why = {};
    const ok = (c) => c && c.asset && c.asset.id && (repeats || !seen.has(c.asset.id)) && keep(c.asset.item);
    for (const o of order) {
      let cut = cuts[o.i];
      // a pool short of a page can hand the same item twice (the feed's forced pick): that tile asks the feed for
      // its next pick under the rule (the tiles dealt so far count as on the dome), else waits for the re-deal
      if (!ok(cut)) {
        const why = !(cut && cut.asset && cut.asset.id) ? 'none' : seen.has(cut.asset.id) ? 'twice' : 'unwanted';
        sw.why[why] = (sw.why[why] || 0) + 1;
        const c2 = dfeed.swap(o.i, 'next');
        if (ok(c2)) { cut = c2; sw.swapped++; } else { sw.skipped++; continue; }
      }
      seen.add(cut.asset.id);
      deal(o.i, cut, { delay: k * NICHE.stepS, dur: DEAL.fadeS });
      k++;
    }
    sw.dealt = k;
    counts.waves++;
  }
  /** Once a frame after a switch: how many tiles show the new niches, settled (no fade running). */
  function stepSwitch(t) {
    if (sw.at < 0 || sw.fullMs >= 0) return;
    let k = 0, inView = 0, viewDone = 0;
    for (let i = 0; i < n; i++) {
      const c = slots[i].cur;
      const done = c && c.item && lastKeep(c.item) && !tiles.fading(i) && !slots[i].loading;
      if (done) k++;
      if (angleOf(i) < NICHE.viewDeg * DEG) { inView++; if (done) viewDone++; }
    }
    sw.wantedOnDome = k;
    if (sw.viewMs < 0 && inView && viewDone >= inView) sw.viewMs = Math.round((t - sw.at) * 1000);
    if (sw.halfMs < 0 && k * 2 >= n) sw.halfMs = Math.round((t - sw.at) * 1000);
    if (k >= n) { sw.fullMs = Math.round((t - sw.at) * 1000); if (prefetchAt < 0) prefetchAt = t + DEAL.prefetchAfterS; }
  }
  const offPreset = dome && typeof dome.on === 'function' ? dome.on('preset', (p) => { try { applyPreset(p); } catch (e) { /* ignore */ } }) : null;
  const offPictures = dome && typeof dome.on === 'function' ? dome.on('pictures', (r) => { try { takeSwitch(r); } catch (e) { /* ignore */ } }) : null;

  /** Wave 4: when the items never dealt fall under SIZE.freshPages pages, the dome pool is asked for more (at most
   *  every SIZE.topUpS), and what it brings joins the feed and the clip deck. */
  function topUp(t) {
    const every = t < fastUntil ? NICHE.fastTopUpS : SIZE.topUpS;   // wave 5: faster for a while after a switch
    if (pool.pending || !media.topUp || !dfeed.append || t - pool.lastAt < every) return;
    pool.lastAt = t;
    const fresh = dfeed.freshCount;
    const low = fresh < SIZE.freshPages * n;
    const st = media.stats && media.stats.pool && media.stats.pool.state;
    // asked every round even when not low, so the server knows the page is still here and keeps its pool alive;
    // `want` only grows the pool when the fresh items run low (wave 5: counted in the niches asked for)
    const want = low && st ? ((st.entriesAsked != null ? st.entriesAsked : st.entries) | 0) + 4 * n : 0;
    pool.pending = true;
    media.topUp(want).then((items) => {
      pool.pending = false;
      if (disposed || !items || !items.length) return;
      pool.added += dfeed.append(items);
      pool.topUps++;
      if (deck) deck.add(items);
    }, () => { pool.pending = false; });
  }

  /** What moves in view (numbers for the probe): the tiles whose centre is within BOOK.viewHalfDeg of the gaze. */
  function motion() {
    const out = { inView: 0, animated: 0, live: 0, book: 0, gif: 0, still: 0, posterOnly: 0, gifStill: 0 };
    if (!tiles) return out;
    for (let i = 0; i < n; i++) {
      const c = slots[i].cur;
      if (!c || angleOf(i) > BOOK.viewHalfDeg * DEG) continue;
      out.inView++;
      const shown = tiles.current(i);
      if (c.kind === 'video') {
        if (c.liveTex && shown === c.liveTex) out.live++;
        else if (c.book && shown === c.book.tex) out.book++;
        else out.posterOnly++;
      } else if (c.kind === 'gif') { if (c.gif && c.gif.animated) out.gif++; else out.gifStill++; }
      else out.still++;
    }
    out.animated = out.live + out.book + out.gif + out.still + out.gifStill;   // a still or a one-frame GIF drifts in its frame
    return out;
  }

  const MB = (b) => Math.round((b / 1048576) * 10) / 10;
  function memStats() {
    const m = media.stats && media.stats.mem ? media.stats.mem : { stills: 0, posters: 0, grabs: 0, gifs: 0 };
    const booksB = books ? books.counters.liveBytes : 0;
    let liveB = 0;
    for (let i = 0; i < n; i++) { const c = slots[i].cur; const v = c && c.live && c.live.video; if (v && c.liveTex) liveB += (v.videoWidth | 0) * (v.videoHeight | 0) * 4; }
    if (claim && claim.handle && claim.handle.video) liveB += (claim.handle.video.videoWidth | 0) * (claim.handle.video.videoHeight | 0) * 4;
    const total = m.stills + m.posters + m.grabs + m.gifs + booksB + liveB;
    return { stills: MB(m.stills), posters: MB(m.posters), grabs: MB(m.grabs), gifs: MB(m.gifs), books: MB(booksB), live: MB(liveB), total: MB(total),
      budgetBooks: SIZE.bookBudgetMb };
  }
  /** Per tile in view: what it shows, its texture's texels over its patch (texels a degree, both ways). */
  function texStats() {
    const out = [];
    for (let i = 0; i < n && tiles; i++) {
      const c = slots[i].cur;
      if (!c || angleOf(i) > BOOK.viewHalfDeg * DEG) continue;
      const p = patchAt(i);
      if (!p) continue;
      const shown = tiles.current(i);
      let kind = c.kind, w = 0, h = 0;
      if (c.liveTex && shown === c.liveTex && c.live && c.live.video) { kind = 'live'; w = c.live.video.videoWidth; h = c.live.video.videoHeight; }
      else if (c.book && shown === c.book.tex) { kind = 'book'; w = c.book.cell ? c.book.cell[0] : 0; h = c.book.cell ? c.book.cell[1] : 0; }
      else if (c.still) { w = c.still.w; h = c.still.h; }
      else if (c.poster && c.poster.tex && c.poster.tex.image) { kind = 'poster'; w = c.poster.tex.image.width; h = c.poster.tex.image.height; }
      else if (c.gif && c.gif.tex && c.gif.tex.image) { w = c.gif.tex.image.width; h = c.gif.tex.image.height; }
      // what the cover fit takes of the texture across the patch (a windowed book's cell is the patch itself)
      const ta = w / Math.max(1, h);
      const windowed = kind === 'book' && c.book.windowed;
      const usedW = windowed ? w : (ta > p.pa ? h * p.pa : w), usedH = windowed ? h : (ta > p.pa ? h : w / p.pa);
      out.push({ i, kind, w, h, wDeg: Math.round(p.wDeg), hDeg: Math.round(p.hDeg), tpd: Math.round((Math.min(usedW / p.wDeg, usedH / p.hDeg)) * 10) / 10 });
    }
    return out;
  }
  /** Wave 4: tiles showing a source another tile shows at the same moment (the whole dome, and both in view), and
   *  a clip held for a melt that also sits on another tile. Numbers only; all three must stay 0. */
  const dupSeen = new Map();
  function dupeStats() {
    dupSeen.clear();
    let dome = 0, view = 0;
    for (let i = 0; i < n && tiles; i++) {
      const c = slots[i].cur;
      if (!c || !c.item) continue;
      const inView = angleOf(i) <= BOOK.viewHalfDeg * DEG;
      const had = dupSeen.get(c.item.id);
      if (had) { dome++; if (inView && had.inView) view++; had.inView = had.inView || inView; }
      else dupSeen.set(c.item.id, { inView });
    }
    const held = claim && dupSeen.has(claim.item.id) ? 1 : 0;
    return { dome, view, held };
  }

  return {
    bind, deal, dealPage, turnPage, swap, setFocused, frame, sharpen,
    setWarm(i) { warm = i; },
    /** Pass 23 (lane PERF): seconds between a live tile's uploads at most; null or a bad value is 30 a second. */
    setLiveStep(s) { const v = Number(s); liveStepS = s != null && v >= 1 / 60 && v <= 1 ? v : 1 / 30; },
    get liveStep() { return liveStepS; },
    /** Pass 23 (lane PERF): hold the live clips (paused, no uploads) or let them go (they play on). */
    setLiveHeld(on) {
      const h = !!on; if (h === liveHeld) return; liveHeld = h;
      if (!h) { for (const v of heldVids) { try { const q = v.play(); if (q && q.catch) q.catch(() => {}); } catch (e) { /* ignore */ } } heldVids.clear(); }
    },
    get liveHeld() { return liveHeld; },
    setGaze(az, el) { gazeAz = az; gazeEl = el; },
    slot: (i) => slots[i],
    /** The live element of slot i, or null (the watched tile's `media` in dome.focus). */
    videoOf(i) { const s = slots[i]; return s && s.cur && s.cur.live && s.cur.live.confirmed ? s.cur.live.video : null; },
    counts,
    motion,
    stats() {
      const kinds = { still: 0, gif: 0, video: 0, empty: 0 };
      let bookTiles = 0;
      for (const s of slots) { if (s.cur) { kinds[s.cur.kind]++; if (s.cur.book) bookTiles++; } else kinds.empty++; }
      const bc = books ? books.counters : null;
      const pad = [];   // numbers only: the padding read of each tile in view (bars.js diagnostics)
      for (let i = 0; i < n && tiles; i++) {
        const c = slots[i].cur;
        if (!c || angleOf(i) > BOOK.viewHalfDeg * DEG) continue;
        const d = (c.poster && c.poster.padDiag) || (c.still && c.still.padDiag) || null;
        pad.push({ i, kind: c.kind, crop: !!c.crop, d });
      }
      return { ...counts, kinds, posters: posters.size, prefetched: prefetched.size, motion: motion(), pad,
        books: bc ? { tiles: bookTiles, started: bc.started, done: bc.done, partial: bc.partial, failed: bc.failed, aborted: bc.aborted,
          frames: bc.frames, mb: Math.round(bc.liveBytes / 1048576 * 10) / 10, peakMb: Math.round(bc.peakBytes / 1048576 * 10) / 10,
          lastMs: bc.lastMs, busy: books.busy } : null,
        clips: clipStats(),
        // wave 4: what the tiles hold on the GPU (MB), each tile's texture against its patch, the no-repeat rule's
        // numbers and the pool's top-ups (numbers only)
        mem: memStats(),
        tex: texStats(),
        variety: dfeed.variety ? dfeed.variety() : null,
        dupes: dupeStats(),
        pool: { ...pool, media: media.stats && media.stats.pool ? { on: media.stats.pool.on, fetched: media.stats.pool.fetched,
          added: media.stats.pool.added, droppedPosters: media.stats.pool.droppedPosters, failed: media.stats.pool.failed,
          server: media.stats.pool.state } : null, src: media.stats ? media.stats.src : null, niches: media.niches || null },
        // wave 3: the fog's look and levels ride here, the shell's only road into __dome.state()
        fog: shell && shell.fogState ? shell.fogState() : null,
        // wave 5: the palette the shell wears and the niche switch's numbers
        theme: shell && shell.themeState ? shell.themeState() : null, niche: { ...sw, niches: sw.niches ? sw.niches.slice() : null } };
    },
    /** Wave 5: the niche switch's numbers (times in ms from the switch to the pool's answer, to half the dome and to
     *  every tile showing the new niches, settled). */
    switchStats() { return { ...sw, niches: sw.niches ? sw.niches.slice() : null }; },
    /** Wave 5: switch to a preset's niches as the 'preset' event would (for the probe and the tests). */
    applyPreset,
    dispose() {
      disposed = true;
      if (offPreset) offPreset();
      if (offPictures) offPictures();
      if (claim) { claim.handle.retire(); media.drop(claim.item); claim = null; }
      if (deck) deck.dispose();
      if (books) books.abort();
      for (const s of slots) { if (s.cur) release(s.cur); s.cur = null; s.token++; }
      for (const p of prefetched.values()) p.then(release, () => {});
      prefetched.clear();
      for (const p of posters.values()) if (p.value) p.value.dispose();
      posters.clear();
    },
  };
}
