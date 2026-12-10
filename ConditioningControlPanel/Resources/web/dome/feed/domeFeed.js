/* ============================================================================
 * dome/feed/domeFeed.js - the desktop FYP's feed, driving the dome (lane A,
 * point 4). No DOM and no three.js: node tests import it bare.
 *
 * fyp/feed.js, fyp/segments.js and fyp/stats.js are imported as they are and
 * never edited, so the desktop page stays byte-identical. The FYP feeds videos
 * and GIFs only; the dome adds stills as a third kind by handing them to the
 * feed as single-segment items of the GIF shape (one whole-item segment, no
 * timeline), which is exactly the shape a still needs, so a still is weighed by
 * the same `1 + 3*score + 1/(1+plays)` and the same cooldowns as everything
 * else. The asset keeps its dome kind beside the feed's type.
 *
 * A dome page is `count` feed tiles taken in order from the feed's compositions
 * (random-layout mosaics of two to four tiles), so a page turn walks the feed the
 * way the desktop pager does: up is the next page, down the previous one while
 * it is still in the feed's window (a fresh page once it has gone). A swap is
 * the feed's own swapTile with its per-tile history (right deals the next cut,
 * left replays the tile's history), and peek() resolves what a swap would deal
 * without dealing it, so the shell can load it before the stick moves.
 *
 * Watch time: report(cut, dwellMs) records a view the way the desktop does, for
 * library items only (Scrolller ids churn and never enter the stats there
 * either). The stats start from the desktop's own fyp_stats.json when the kit
 * server can serve it read-only, merged with the dome's saved copy (the newer
 * record of each segment wins), and are saved only under the dome's own
 * localStorage key, never written back to the desktop file.
 *
 * Wave 4, repetition. The owner: "we should make sure we dont have the same
 * image or gif or fractions of gifs too often - vary it". The FYP feed keeps
 * repeats apart only within one of its small mosaics and over its last couple
 * of dozen picks, and it deals a long clip as several windows, so the same clip
 * could sit on several tiles at once. The dome adds its own rule over every
 * cut the feed hands it, keyed on the SOURCE item (never the window): an item
 * on the dome (setBusy: the dealer's tiles and the clip it holds) is never
 * dealt again until it has left, and an item dealt within the last
 * historyLen() deals (about three pages, less when the pool is too small for
 * that) is not dealt again. A cut that breaks the rule is swapped for the
 * feed's next pick a few times, then for the item dealt longest ago (never
 * dealt first). append() grows the pool as the kit's dome pool tops it up.
 * Swaps keep their own per-tile history, so left replays what that tile
 * really showed.
 * ==========================================================================*/

import { createFeed } from '../../fyp/feed.js';
import * as stats from '../../fyp/stats.js';
import { WHOLE_VIDEO_MAX_SEC, startForSegment, segId as segIdOf, segmentCount, randomClipLenSec, assetIdOf } from '../../fyp/segments.js';

export const STATS_KEY = 'dome.fyp.stats.v1';

/** Wave 4: how far back the no-repeat rule reaches (pages of the dome), and how often a rejected cut is swapped
 *  for the feed's next pick before the dome picks the item dealt longest ago itself. */
export const VARIETY = Object.freeze({ historyPages: 12, retries: 6, backMax: 20 });

/** How many deals back a source item stays blocked: historyPages pages of `count` tiles (wave 4: twelve, so in
 *  practice an item comes back only once the pool has run through), but never so many that the `distinct` items
 *  could not fill a page and the tiles still on the dome without one. Pure. */
export function historyLen(distinct, count, pages = VARIETY.historyPages) {
  return Math.max(0, Math.min(pages * count, distinct - 2 * count));
}

/**
 * The item dealt longest ago among `assets`, never one in `taken` (ids): never dealt first (random among those,
 * the wanted dome kind preferred), else the oldest deal. lastDeal: Map id -> deal number. Pure but for rng.
 */
export function leastRecent(assets, taken, lastDeal, wantKind = null, rng = Math.random) {
  const fresh = [], freshKind = [];
  let old = null, oldAt = Infinity;
  for (const a of assets) {
    if (taken.has(a.id)) continue;
    const at = lastDeal.get(a.id);
    if (at == null) { fresh.push(a); if (wantKind && a.domeKind === wantKind) freshKind.push(a); continue; }
    if (at < oldAt) { oldAt = at; old = a; }
  }
  const list = freshKind.length ? freshKind : fresh;
  if (list.length) return list[Math.floor(rng() * list.length)];
  return old;
}

/** Merge the desktop stats with the dome's own: per segment, the record shown last wins (the dome's on a tie). */
export function mergeStats(desktop, local) {
  const out = Object.create(null);
  const put = (src, preferOnTie) => {
    if (!src || typeof src !== 'object') return;
    for (const [k, v] of Object.entries(src)) {
      if (!v || typeof v.score !== 'number') continue;
      const have = out[k];
      const a = have ? (have.lastShownAt || 0) : -1, b = v.lastShownAt || 0;
      if (!have || b > a || (b === a && preferOnTie)) out[k] = v;
    }
  };
  put(desktop, false);
  put(local, true);
  return out;
}

/** The dome's items as feed assets: a still rides as a single-segment item ('gif' to the feed). */
export function assetsFromItems(items) {
  return items.map((it) => ({
    id: it.id, type: it.kind === 'video' ? 'video' : 'gif', origin: it.remote ? 'online' : 'local',
    width: null, height: null, durationMs: it.durationMs > 0 ? it.durationMs : null, domeKind: it.kind, item: it,
  }));
}

/** The online share the feed's pick-time mix uses: the owner's own ratio carried on the manifest names. */
export function remoteShareOf(items) {
  const remote = items.filter((i) => i.remote);
  if (!remote.length) return 0;
  if (remote.length === items.length) return 1;
  const pct = remote[0].pct;
  return pct > 0 ? Math.min(1, pct / 100) : 0.3;
}

/** The second a cut starts at, once its clip length is known (the desktop surfaces' rule). */
export function cutStartSec(cut, durationSec) {
  if (!(durationSec > 0)) return 0;
  if (durationSec <= WHOLE_VIDEO_MAX_SEC) return 0;
  if (cut.durKnown) return startForSegment(cut.k, durationSec, cut.lenSec);
  return Math.max(0, (durationSec - cut.lenSec) * cut.seed);   // cold: the seed's window
}

/** The length the dwell is scored against (the desktop reports cut.lenSec for GIFs and windowed clips). */
export function clipLenMs(cut) {
  const a = cut.asset;
  if (a.type === 'video' && a.durationMs != null && a.durationMs / 1000 <= WHOLE_VIDEO_MAX_SEC) return a.durationMs;
  return cut.lenSec * 1000;
}

/**
 * createDomeFeed({ items, count, statsSeed?, save? })
 *   save(stats) persists the stats (the dome's localStorage key); statsSeed is the merged start.
 */
export function createDomeFeed({ items, count, statsSeed = null, save = null, rng = Math.random }) {
  let rawStats = null;       // lane MINE: the stats object as the last save handed it over (keepLibraryStats)
  stats.init(statsSeed, (s) => { rawStats = s; if (save) save(s); });
  /** Lane MINE: a pictures pick of Scrolller only takes the player's library out of the pool for a while, and the
   *  feed's reset would prune its stats with it (fyp/feed.js configure); they are put back as they were. */
  function keepLibraryStats(fn) {
    stats.flush();
    const held = rawStats ? Object.entries(rawStats).filter(([k]) => !assetIdOf(k).startsWith('scrolller/')) : [];
    const r = fn();
    let back = 0;
    if (rawStats) for (const [k, v] of held) if (!(k in rawStats)) { rawStats[k] = v; back++; }
    if (back) stats.flush();
    return r;
  }
  const feed = createFeed(() => 1);
  const assets = assetsFromItems(items);
  feed.configure(assets, true, 'random', remoteShareOf(items));
  let n = Math.max(1, count | 0);
  const pages = [];          // { refs: [{ compKey, tileIdx, cut, back: [], peek }] }
  let at = -1;               // the page on the dome
  let nextComp = 0;          // index into feed.comps of the first composition no page has used

  // wave 4: the no-repeat rule, keyed on the source item
  const lastDeal = new Map();   // item id -> the deal number it was last dealt at
  let dealNo = 0, keySeq = 0;
  let busy = () => null;        // the ids on the dome now (setBusy)
  const variety = { dealt: 0, distinct: 0, repeats: 0, recentRepeats: 0, retries: 0, picked: 0, forced: 0, backs: 0, appended: 0, shed: 0 };
  const taken = new Set();
  // wave 5: how many items now in the pool have been dealt (lastDeal also remembers items a niche switch shed, so
  // its size is no longer the count of seen items in the pool)
  let seenInPool = 0;
  const countSeen = () => { seenInPool = 0; for (const a of assets) if (lastDeal.has(a.id)) seenInPool++; };

  const compByKey = (key) => feed.comps.find((c) => c.key === key) || null;
  const alive = (page) => page && page.refs.every((r) => !!r.cut || !!compByKey(r.compKey));

  function takenNow(extra) {
    taken.clear();
    const b = busy();
    if (b) for (const id of b) taken.add(id);
    if (extra) for (const id of extra) taken.add(id);
    return taken;
  }
  const blockedFor = () => historyLen(assets.length, n);
  // while more than a page of the pool was never dealt, only those are dealt: nothing comes back before the pool
  // has run through (the owner: "still too repetitive"); after that the history and the oldest deal rule
  const unseenOnly = () => assets.length - seenInPool > n;
  const passes = (cut, tk, H) => {
    if (!cut || !cut.asset) return false;
    const id = cut.asset.id;
    if (tk.has(id)) return false;
    const last = lastDeal.get(id);
    if (last == null) return true;
    return !unseenOnly() && dealNo - last >= H;
  };
  /** A cut of `asset` the way the feed would cut it: one window of a long clip, the whole of anything else. */
  function cutFor(asset) {
    const durSec = asset.durationMs != null ? asset.durationMs / 1000 : undefined;
    let k = 0, durKnown = asset.type !== 'video';
    if (asset.type === 'video' && durSec != null) {
      durKnown = true;
      if (durSec > WHOLE_VIDEO_MAX_SEC) k = Math.floor(rng() * segmentCount(durSec));
    }
    return { surfaceKey: `dome-${++keySeq}`, asset, k, segId: segIdOf(asset.id, k), durKnown, lenSec: randomClipLenSec(rng), seed: rng() };
  }
  /** The rule over a cut the feed offered for `ref`: swapped for the feed's next pick a few times, then for an
   *  item never dealt, else the item dealt longest ago. Never null when the pool has anything off the dome. */
  function guarded(ref, cut, tk) {
    const H = blockedFor();
    let c = cut, tries = 0;
    // with unseen items to spare the feed's picks are mostly seen ones: two tries, then an unseen pick
    const maxTries = unseenOnly() ? 2 : VARIETY.retries;
    while (!passes(c, tk, H) && tries < maxTries && ref && compByKey(ref.compKey)) {
      c = feed.swapTile(ref.compKey, ref.tileIdx, 'next');
      tries++; variety.retries++;
    }
    if (passes(c, tk, H)) return c;
    const a = leastRecent(assets, tk, lastDeal, cut && cut.asset ? cut.asset.domeKind : null, rng);
    if (a) { variety.picked++; return cutFor(a); }
    variety.forced++;   // everything in the pool is on the dome: the feed's cut stands
    return c || cut;
  }
  function mark(cut) {
    if (!cut || !cut.asset) return;
    const id = cut.asset.id;
    const last = lastDeal.get(id);
    variety.dealt++;
    if (last == null) { variety.distinct++; seenInPool++; }
    else { variety.repeats++; if (dealNo - last < 2 * n) variety.recentRepeats++; }
    lastDeal.set(id, ++dealNo);
  }

  function build() {
    const refs = [];
    let guard = 0;
    while (refs.length < n && guard++ < 64) {
      if (nextComp >= feed.comps.length) {
        const before = feed.comps.length;
        const { appended, trimmed } = feed.extend();
        nextComp = Math.max(0, nextComp - trimmed);
        if (!appended && feed.comps.length === before - trimmed) break;
        if (!appended) break;
      }
      const comp = feed.comps[nextComp++];
      if (!comp) break;
      for (let t = 0; t < comp.tiles.length && refs.length < n; t++) refs.push({ compKey: comp.key, tileIdx: t, cut: null, back: [], peek: null });
    }
    // wave 4: every cut of the new page passes the rule against the dome and the page so far
    const onPage = [];
    for (const ref of refs) {
      const offered = cutFromComp(ref);
      const c = guarded(ref, offered, takenNow(onPage));
      ref.cut = c;
      if (c) { onPage.push(c.asset.id); mark(c); }
    }
    return { refs };
  }

  function cutFromComp(ref) {
    const comp = ref && compByKey(ref.compKey);
    const tile = comp && comp.tiles[ref.tileIdx];
    return tile ? tile.cut : null;
  }
  function cutOf(ref) { return ref ? (ref.cut || cutFromComp(ref)) : null; }
  /** A fresh cut for a slot, under the rule (a peek resolves it once and the swap installs that same cut). */
  function freshFor(ref) {
    return guarded(ref, compByKey(ref.compKey) ? feed.swapTile(ref.compKey, ref.tileIdx, 'next') : null, takenNow(null));
  }

  return {
    get count() { return n; },
    get pageIndex() { return at; },
    get pageCount() { return pages.length; },
    get candidateCount() { return feed.candidateCount; },
    feed,
    /** The page the dome should show after a turn: dir 'next' | 'prev' | 'first'. Returns the cuts. */
    turn(dir = 'next') {
      if (dir === 'prev' && at > 0 && alive(pages[at - 1])) at -= 1;
      else if (dir === 'next' && at + 1 < pages.length && alive(pages[at + 1])) at += 1;
      else { pages.length = Math.max(0, at + 1); pages.push(build()); at = pages.length - 1; }
      return this.cuts();
    },
    /** The cuts of the page on the dome, one per slot (null where the pool ran dry). */
    cuts() {
      const p = pages[at];
      const out = new Array(n).fill(null);
      if (!p) return out;
      for (let i = 0; i < n; i++) out[i] = cutOf(p.refs[i]);
      return out;
    },
    cutAt(slot) { const p = pages[at]; return p ? cutOf(p.refs[slot]) : null; },
    /** Swap one slot: 'next' deals fresh under the no-repeat rule, 'back' replays what that tile showed before
     *  (skipping anything now on another tile). Returns the new cut or null. */
    swap(slot, dir) {
      const p = pages[at];
      const ref = p && p.refs[slot];
      if (!ref) return null;
      const was = cutOf(ref);
      let cut = null;
      if (dir === 'back') {
        const tk = takenNow(null);
        while (ref.back.length && !cut) { const c = ref.back.pop(); if (!tk.has(c.asset.id)) cut = { ...c, surfaceKey: `dome-${++keySeq}` }; }
        if (cut) { ref.cut = cut; ref.peek = null; variety.backs++; lastDeal.set(cut.asset.id, ++dealNo); return cut; }
      }
      const pk = ref.peek && ref.peek.for === (was && was.surfaceKey) ? ref.peek.cut : null;
      cut = pk && passes(pk, takenNow(null), blockedFor()) ? pk : freshFor(ref);
      if (!cut) return null;
      if (was) { ref.back.push(was); if (ref.back.length > VARIETY.backMax) ref.back.shift(); }
      ref.cut = cut; ref.peek = null;
      mark(cut);
      return cut;
    },
    /** What swap(slot, dir) would deal, without dealing it. */
    peek(slot, dir) {
      const p = pages[at];
      const ref = p && p.refs[slot];
      if (!ref) return null;
      const was = cutOf(ref);
      if (dir === 'back' && ref.back.length) return ref.back[ref.back.length - 1];
      if (!ref.peek || ref.peek.for !== (was && was.surfaceKey)) ref.peek = { for: was && was.surfaceKey, cut: freshFor(ref) };
      return ref.peek.cut;
    },
    /** A different number of slots (the density option): the next turn builds pages of the new size. */
    setCount(c) { n = Math.max(1, c | 0); },
    /** Wave 4: the ids on the dome now (the dealer's tiles and the clip it holds), which the rule keeps off. */
    setBusy(fn) { busy = typeof fn === 'function' ? fn : () => null; },
    /** Wave 4: new items from the dome pool join the pool where the feed picks, without moving the dome. */
    append(newItems) {
      const known = new Set(assets.map((a) => a.id));
      const fresh = assetsFromItems((newItems || []).filter((it) => it && it.id && !known.has(it.id)));
      if (!fresh.length) return 0;
      feed.append(fresh);       // first: the feed was configured with this very array and keeps its own copy from here
      assets.push(...fresh);
      for (const a of fresh) if (lastDeal.has(a.id)) seenInPool++;   // an item a switch shed that came back
      variety.appended += fresh.length;
      return fresh.length;
    },
    /**
     * Wave 5, a niche switch: only the items `keep(item)` wants stay in the pool. The feed is configured afresh from
     * them (new compositions, so the next page is of the new niches), the pages behind and ahead are dropped, and
     * the no-repeat history is kept (an item shown before a switch is still not shown again soon after a switch
     * back). The owner's library items are unwanted only when the player's pictures pick is Scrolller (lane MINE),
     * and their stats are kept through the reset then (keepLibraryStats). Returns how many left.
     */
    retain(keep) {
      const kept = assets.filter((a) => keep(a.item || a));
      const gone = assets.length - kept.length;
      if (gone) {
        assets.length = 0;
        for (const a of kept) assets.push(a);
        countSeen();
        keepLibraryStats(() => feed.configure(assets.slice(), true, 'random', remoteShareOf(assets.map((a) => a.item).filter(Boolean))));
        variety.shed += gone;
      }
      pages.length = 0; at = -1;
      if (gone) nextComp = 0;   // the feed's compositions were made afresh
      return gone;
    },
    /** Items in the pool never dealt yet (the dealer tops the pool up when these run low). */
    get freshCount() { return Math.max(0, assets.length - seenInPool); },
    get poolSize() { return assets.length; },
    /** Numbers only: deals, distinct items, repeats (recent: within two pages), and how the rule got its way. */
    variety() { return { ...variety, pool: assets.length, fresh: Math.max(0, assets.length - seenInPool), history: blockedFor() }; },
    /** One view of a cut, scored the desktop's way; library items only. */
    report(cut, dwellMs) {
      if (!cut || !(dwellMs > 0)) return false;
      if (cut.melt || !cut.segId) return false;   // wave 3: a clip melted into the watched tile is not a feed cut
      if (cut.asset.origin === 'online') return false;
      stats.recordView(cut.segId, dwellMs, clipLenMs(cut));
      return true;
    },
    /** A clip's length or size became known: improves later picks without moving the dome. */
    noteMeta(asset, meta) {
      if (!asset || !meta) return;
      if (meta.durationMs != null) asset.durationMs = meta.durationMs;
      if (meta.width != null) { asset.width = meta.width; asset.height = meta.height; }
      feed.noteAssetMeta();
    },
    flush() { stats.flush(); },
    score: (segId) => stats.segmentScore(segId),
    plays: (segId) => stats.segmentPlays(segId),
    statCount: () => stats.statCount(),
  };
}
