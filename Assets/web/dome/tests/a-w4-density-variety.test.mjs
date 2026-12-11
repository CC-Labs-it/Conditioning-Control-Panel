// Lane A, wave 4: the denser mosaics, pictures sized to their tiles, windowed flipbooks, the niche seam and the
// no-repeat rule over the FYP feed. Fake items only: no address here is real.
import test from 'node:test';
import assert from 'node:assert/strict';
import { ROOM } from '../core/state.js';
import { computeLayout, BAND_COUNTS, DENSITY_CHOICES, DENSITY_DEFAULT, DEG, bandsOf } from '../shell/layout.js';
import { DRIFT } from '../shell/drift.js';
import { fitSize, texBytes, mergeManifests, itemsOf, DOME_STILLS_ENOUGH, STILL_MAX } from '../feed/media.js';
import { cellFor, windowOf, BOOK, atlasDims } from '../feed/flipbook.js';
import { cleanNiches, readNiches, NICHES_DEFAULT, NICHES_MAX } from '../feed/niches.js';
import { createDomeFeed, historyLen, leastRecent, VARIETY } from '../feed/domeFeed.js';
import { texelsFor, evictFor, SIZE } from '../feed/dealer.js';

const DENSE = ['40', '56', '72'];
const sizeOf = (L) => L.reduce((s, t) => s + t.w * Math.cos(t.el) * t.h, 0) / L.length;

test('the denser mosaics give their counts, more bands, smaller tiles, and still cover the dome with overlap', () => {
  assert.ok(DENSITY_CHOICES.includes(DENSITY_DEFAULT));
  for (const d of ['18', '24', '32', ...DENSE]) assert.ok(DENSITY_CHOICES.includes(d), `density ${d} is offered`);
  let prev = sizeOf(computeLayout('24', ROOM));
  for (const d of DENSE) {
    const L = computeLayout(d, ROOM);
    assert.equal(L.length, Number(d));
    const counts = BAND_COUNTS[d];
    assert.equal(counts.reduce((a, b) => a + b, 0), Number(d));
    assert.equal(bandsOf(d).length, counts.length, 'a band table for every band');
    for (let b = 1; b < counts.length; b++) assert.ok(counts[b] < counts[b - 1], 'fewer tiles per band going up');
    const size = sizeOf(L);
    assert.ok(size < prev, `density ${d}: smaller tiles than the one before`);
    prev = size;
    const low = Math.min(...L.map((t) => (t.el - t.h / 2) / DEG)), high = Math.max(...L.map((t) => (t.el + t.h / 2) / DEG));
    assert.ok(low < -8 && low > -16, `density ${d}: lowest edge ${low}`);
    assert.ok(high > 60 && high < 75, `density ${d}: highest edge ${high}`);
    for (const t of L) {
      assert.ok(t.r >= ROOM.tileNear && t.r <= ROOM.tileFar);
      const band = L.filter((u) => u.band === t.band);
      assert.ok(t.w * band.length > 2 * Math.PI * 1.2, 'each band covers more than its circle: tiles overlap');
    }
    // neighbouring bands overlap in elevation (no sky between them)
    const bands = bandsOf(d);
    for (let b = 1; b < bands.length; b++) assert.ok(bands[b - 1].el + bands[b - 1].h / 2 > bands[b].el - bands[b].h / 2, `bands ${b - 1} and ${b} overlap`);
  }
  assert.ok(DRIFT.bandDegS.length >= 6, 'a turn for every band up to six');
  for (let b = 1; b < DRIFT.bandDegS.length; b++) assert.ok(Math.sign(DRIFT.bandDegS[b]) !== Math.sign(DRIFT.bandDegS[b - 1]), 'neighbouring bands turn opposite ways');
});

test('pictures are decoded to the texels their tile needs, never above the source, and books follow the tile size', () => {
  // a 1280 x 853 picture on a patch that needs 360 x 300 texels: the cover fit takes the side that spans it
  const f = fitSize(1280, 853, { w: 360, h: 300 });
  assert.ok(f.w >= 360 && f.h >= 300 && f.k < 1);
  assert.ok(Math.abs(f.h - 300) <= 1 || Math.abs(f.w - 360) <= 1, 'exactly one side is the one the patch needs');
  assert.deepEqual(fitSize(400, 300, { w: 900, h: 900 }).k, 1, 'never upscaled');
  assert.ok(Math.max(fitSize(4000, 3000, { w: 2000, h: 2000 }, 768).w, fitSize(4000, 3000, { w: 2000, h: 2000 }, 768).h) <= 768);
  assert.equal(texBytes(100, 100), 40000);
  assert.ok(Math.abs(texBytes(300, 300, true) - 480000) < 2, 'mipmaps add a third');
  // a 56-density tile needs fewer texels than a 24-density one
  const p24 = { wDeg: 48, hDeg: 50 }, p56 = { wDeg: 30, hDeg: 29 };
  const n24 = texelsFor(p24, SIZE.stillTpd, SIZE.stillMaxLong), n56 = texelsFor(p56, SIZE.stillTpd, SIZE.stillMaxLong);
  assert.ok(n56.w * n56.h < n24.w * n24.h);
  // a windowed book: the cell follows the patch and stays inside the area cap; a small tile gets a small book
  const c24 = cellFor(48, 50), c56 = cellFor(30, 29), c72 = cellFor(22, 21);
  assert.ok(c24.cw * c24.ch <= BOOK.cellAreaMax + 400);
  assert.ok(c72.bytes < c56.bytes && c56.bytes <= c24.bytes);
  assert.ok(Math.abs(c56.cw / c56.ch - 30 / 29) < 0.05, 'the cell has the tile\'s shape');
  // texels a degree against wave 3's 256 x 144 book over the same tile (cover fit kept 144 rows over 50 degrees)
  const old = atlasDims(16 / 9, BOOK.frames);
  assert.ok(c56.ch / 29 > 2 * (old.ch / 50), 'a 56-density book has more than twice the texels a degree');
  // the window is the cover fit's part of the frame, inside the bars
  const w = windowOf(1920, 1080, 1);
  assert.deepEqual([Math.round(w.sx), Math.round(w.sy), Math.round(w.sw), Math.round(w.sh)], [420, 0, 1080, 1080]);
  const barred = windowOf(1000, 1000, 2, [0, 0.25, 1, 0.5]);   // letterboxed: the picture is the middle half
  assert.deepEqual([barred.sx, barred.sy, barred.sw, barred.sh], [0, 250, 1000, 500]);
});

test('the books give way furthest behind the head first, and only past the budget', () => {
  const books = [{ i: 0, angle: 0.2, bytes: 1 }, { i: 1, angle: 2.6, bytes: 1 }, { i: 2, angle: 1.9, bytes: 1 }];
  assert.equal(evictFor(books, 10, 5, 100, 1.4), -2, 'under the budget nothing gives way');
  assert.equal(evictFor(books, 98, 5, 100, 1.4), 1);
  assert.equal(evictFor(books, 98, 5, 100, 2.7), -1, 'nothing far enough behind: none');
});

test('the niche list is one clean value with a default and a URL override', () => {
  assert.deepEqual(cleanNiches(['Hypno', 'nope', 'own', 'hypno', 'goon']), ['hypno', 'own', 'goon']);
  assert.deepEqual(cleanNiches('bimbo, sissy ,x'), ['bimbo', 'sissy']);
  assert.equal(cleanNiches(['own', 'hypno', 'bimbo', 'sissy', 'hentai', 'censored', 'bbc', 'goon', 'amateur', 'relapse']).length, NICHES_MAX);
  assert.deepEqual(readNiches('?niches=goon,beta'), ['goon', 'beta']);
  assert.deepEqual(readNiches('?niches=zzz'), [...NICHES_DEFAULT]);
  assert.deepEqual(readNiches(''), [...NICHES_DEFAULT]);
  assert.ok(NICHES_DEFAULT.includes('own') && NICHES_DEFAULT.length > 3, 'the default widens the owner\'s own niches');
});

test('the dome pool joins the manifest, and the inner pool\'s GIF posters leave once it has real stills', () => {
  const inner = { images: [{ name: 'online100:A-1.jpg', url: 'https://example.invalid/1.jpg' }, { name: 'lib.jpg', url: 'https://ccp.assets/images/lib.jpg' }],
    videos: [{ name: 'online100:A-2.mp4', url: 'https://example.invalid/2.mp4' }] };
  const few = { images: [{ name: 'online100:B-9.jpg', url: 'https://example.invalid/9.jpg' }], videos: [{ name: 'online100:B-8.mp4', url: 'https://example.invalid/8.mp4' }] };
  const m1 = mergeManifests(inner, few);
  assert.equal(m1.images.length, 3, 'too few pool stills: the posters stay');
  const many = { images: [], videos: [] };
  for (let k = 0; k < DOME_STILLS_ENOUGH; k++) many.images.push({ name: `online100:C-${k + 10}.jpg`, url: `https://example.invalid/c${k}.jpg` });
  const m2 = mergeManifests(inner, many);
  assert.equal(m2.droppedPosters, 1);
  assert.ok(m2.images.some((e) => e.name === 'lib.jpg'), 'the local library stays');
  assert.equal(itemsOf(m2).filter((it) => it.kind === 'still').length, DOME_STILLS_ENOUGH + 1);
  assert.ok(STILL_MAX >= 1024);
});

// ---- the no-repeat rule ----------------------------------------------------------------------------------------
const pool = (n, { videos = 0.4, long = 0.3 } = {}) => {
  const out = [];
  for (let i = 0; i < n; i++) {
    const v = (i * 7919 % 100) / 100 < videos;
    out.push({ id: `fake/${i}`, kind: v ? 'video' : (i % 4 === 0 ? 'gif' : 'still'), url: `/__media/x${i}`, remote: false, loop: false, pct: 0, _long: v && (i % 10) / 10 < long });
  }
  return out;
};
const ids = (cuts) => cuts.filter(Boolean).map((c) => c.asset.id);
function seeded(seed) { let s = seed >>> 0; return () => { s = (s * 1664525 + 1013904223) >>> 0; return s / 4294967296; }; }

test('one source item on one tile: a page never holds an item twice, even a long clip cut in windows', () => {
  // long clips with their length known: the feed cuts each into several windows
  const items = pool(300).map((it) => (it._long ? { ...it, durationMs: 600000 } : it));
  const f = createDomeFeed({ items, count: 56, rng: seeded(3) });
  let onDome = new Set();
  f.setBusy(() => onDome);
  for (let p = 0; p < 12; p++) {
    const cuts = f.turn('next');
    const got = ids(cuts);
    assert.equal(got.length, 56);
    assert.equal(new Set(got).size, got.length, `page ${p}: no item twice`);
    onDome = new Set(got);
    // swaps on the page never bring an item already on it
    for (let s = 0; s < 10; s++) {
      const slot = (s * 13) % 56;
      const c = f.swap(slot, 'next');
      assert.ok(c);
      assert.ok(!onDome.has(c.asset.id) || c.asset.id === got[slot], 'a swap deals nothing already on the dome');
      onDome.delete(got[slot]); onDome.add(c.asset.id); got[slot] = c.asset.id;
    }
  }
});

test('the history: an item does not come back within the next pages while the pool is big enough', () => {
  const items = pool(400);
  const n = 40;
  const f = createDomeFeed({ items, count: n, rng: seeded(11) });
  let onDome = new Set();
  f.setBusy(() => onDome);
  const lastPage = new Map();
  const H = historyLen(items.length, n);
  assert.equal(H, Math.min(VARIETY.historyPages * n, items.length - 2 * n), 'as long as the pool allows');
  assert.equal(historyLen(5000, 56), VARIETY.historyPages * 56, 'a big pool: historyPages pages');
  const pagesClear = Math.floor(H / n);   // H deals: never back on the next pagesClear - 1 pages
  let early = 0;
  for (let p = 0; p < 9; p++) {
    const got = ids(f.turn('next'));
    for (const id of got) { const at = lastPage.get(id); if (at != null && p - at < pagesClear) early++; lastPage.set(id, p); }
    onDome = new Set(got);
  }
  assert.ok(pagesClear >= 3);
  assert.equal(early, 0, 'nothing back within the history');
  const v = f.variety();
  assert.equal(v.dealt, 9 * n);
  assert.ok(v.distinct >= Math.min(items.length, 9 * n) - 4 * n, `distinct ${v.distinct}`);
  assert.equal(v.recentRepeats, 0);
});

test('unseen first: nothing is dealt a second time while more than a page of the pool was never dealt', () => {
  const items = pool(500);
  const n = 56;
  const f = createDomeFeed({ items, count: n, rng: seeded(21) });
  let onDome = new Set();
  f.setBusy(() => onDome);
  for (let p = 0; p < 7; p++) {
    const got = ids(f.turn('next'));
    onDome = new Set(got);
    for (let s = 0; s < 8; s++) { const c = f.swap((s * 7) % n, 'next'); onDome.add(c.asset.id); }
  }
  const v = f.variety();
  assert.ok(v.dealt >= 7 * n + 56);
  assert.equal(v.distinct, v.dealt - v.repeats);
  assert.ok(v.repeats <= Math.max(0, v.dealt - (500 - n)), `repeats ${v.repeats} only once the unseen ran out`);
});

test('a small pool shortens the history instead of blanking tiles, and append grows the pool without moving the dome', () => {
  const items = pool(70);
  const f = createDomeFeed({ items, count: 24, rng: seeded(5) });
  let onDome = new Set();
  f.setBusy(() => onDome);
  assert.equal(historyLen(70, 24), 70 - 48);
  for (let p = 0; p < 6; p++) {
    const got = ids(f.turn('next'));
    assert.equal(got.length, 24, 'every tile dealt');
    assert.equal(new Set(got).size, 24);
    onDome = new Set(got);
  }
  const before = f.cuts().map((c) => c.asset.id).join();
  const added = f.append(pool(200).slice(100).map((it) => ({ ...it, id: it.id + 'b' })));
  assert.equal(added, 100);
  assert.equal(f.poolSize, 170);
  assert.equal(f.cuts().map((c) => c.asset.id).join(), before, 'the page on the dome stays');
  assert.equal(f.append(pool(200).slice(100).map((it) => ({ ...it, id: it.id + 'b' }))), 0, 'known items are not added twice');
  const fresh = f.freshCount;
  assert.ok(fresh >= 100);
  const got = ids(f.turn('next'));
  assert.ok(got.filter((id) => id.endsWith('b')).length > 0, 'the new items are dealt');
});

test('left replays what that tile showed, skipping what is on another tile now', () => {
  const f = createDomeFeed({ items: pool(200), count: 8, rng: seeded(9) });
  let onDome = new Set();
  f.setBusy(() => onDome);
  const first = ids(f.turn('next'));
  onDome = new Set(first);
  const a = f.swap(2, 'next');
  onDome.delete(first[2]); onDome.add(a.asset.id);
  const peek = f.peek(2, 'next');
  const b = f.swap(2, 'next');
  assert.equal(b.asset.id, peek.asset.id, 'a peeked swap deals what it showed');
  onDome.delete(a.asset.id); onDome.add(b.asset.id);
  const back = f.swap(2, 'back');
  assert.equal(back.asset.id, a.asset.id);
  const back2 = f.swap(2, 'back');
  assert.equal(back2.asset.id, first[2]);
});

test('the least recent pick prefers items never dealt, then the oldest deal, never one taken', () => {
  const assets = [{ id: 'a', domeKind: 'still' }, { id: 'b', domeKind: 'video' }, { id: 'c', domeKind: 'video' }];
  const last = new Map([['a', 5], ['b', 2]]);
  assert.equal(leastRecent(assets, new Set(), last, null, () => 0).id, 'c');
  assert.equal(leastRecent(assets, new Set(['c']), last).id, 'b');
  assert.equal(leastRecent(assets, new Set(['a', 'b', 'c']), last), null);
});
