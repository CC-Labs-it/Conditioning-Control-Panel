// Lane A, wave 5: a preset's niches. The media switch asks the pool for the new niches and sheds the items of the
// niches no longer wanted (never the owner's library, never when the pool is off), an unknown niche is skipped,
// the feed's next page is all of the new niches with the no-repeat history kept, and the clip deck lets the old
// niches' clips go. What the turn-over looks like on the dome is shown by the probe's frames, not here.
import test from 'node:test';
import assert from 'node:assert/strict';
import { wantedBy, sameNiches, createMedia } from '../feed/media.js';
import { cleanNiches } from '../feed/niches.js';
import { createDomeFeed } from '../feed/domeFeed.js';
import { createClipDeck } from '../feed/clipDeck.js';
import { NICHE } from '../feed/dealer.js';

const THREE = await import('../../dtrh/vendor/three/three.module.min.js');
function seeded(seed) { let s = seed >>> 0; return () => { s = (s * 1664525 + 1013904223) >>> 0; return s / 4294967296; }; }
const remote = (niche, i, kind = 'still') => ({ id: `${niche}/${i}`, kind, url: `/__remote/x-${niche}-${i}`, remote: true, loop: false, pct: 0, niche });

test('who is wanted: the library always, a pool item by its niche, an untagged pool item only under own', () => {
  const asked = new Set(['goon', 'relapse']);
  assert.equal(wantedBy({ id: 'a', remote: false }, ['goon'], asked), true, 'the owner\'s own files stay');
  assert.equal(wantedBy({ id: 'b', remote: true, niche: 'goon' }, ['goon'], asked), true);
  assert.equal(wantedBy({ id: 'c', remote: true, niche: 'hypno' }, ['goon'], asked), false);
  assert.equal(wantedBy({ id: 'd', remote: true }, ['goon'], asked), false, 'the inner pool is the owner\'s own niches');
  assert.equal(wantedBy({ id: 'd', remote: true }, ['own', 'goon'], asked), true);
  // `own` expands on the server: an item of one of the owner's niches is wanted by the server's reading
  assert.equal(wantedBy({ id: 'e', remote: true, niche: 'bimbo' }, ['own'], new Set(['bimbo'])), true);
  assert.ok(sameNiches(['a', 'b'], ['b', 'a']) && !sameNiches(['a'], ['a', 'b']));
});

test('a niche the catalog does not have is skipped without an error', () => {
  assert.deepEqual(cleanNiches(['goon', 'nosuchniche', 'relapse', 42, null]), ['goon', 'relapse']);
});

function fakePool() {
  const asks = [];
  let seq = 0;
  const entry = (niche, i) => ({ name: `online0:${niche}-${i}.jpg`, url: `https://example.invalid/${niche}/${i}.jpg`, niche });
  globalThis.fetch = async (url) => {
    asks.push(url);
    if (url.startsWith('/__media/manifest.json')) return { ok: true, json: async () => ({ images: [{ name: 'lib.jpg', url: '/__media/lib.jpg' }], videos: [] }) };
    const q = new URLSearchParams(url.split('?')[1]);
    const list = cleanNiches(q.get('niches'));
    const images = [];
    for (const n of list) for (let i = 0; i < 30; i++) images.push(entry(n, i));
    seq += images.length;
    return { ok: true, json: async () => ({ images, videos: [], seq, state: { live: true, asked: list, entries: images.length, entriesAsked: images.length } }) };
  };
  return asks;
}

test('the media switch asks for the new niches, sheds the old ones and keeps the library', async () => {
  const asks = fakePool();
  const media = createMedia({ THREE, renderer: {}, search: '?niches=hypno,cosplay' });
  await media.load();
  assert.ok(media.items.some((it) => it.niche === 'hypno'));
  assert.ok(media.items.some((it) => !it.remote), 'the library item is in');
  const r = await media.switchNiches(['goon', 'relapse', 'notaniche'], { fill: 56, waitMs: 8000 });
  assert.deepEqual(r.niches, ['goon', 'relapse']);
  assert.equal(r.added.length, 60);
  assert.equal(r.shed, 60, 'the hypno and cosplay items left');
  assert.ok(media.items.every((it) => !it.remote || ['goon', 'relapse'].includes(it.niche)));
  assert.ok(media.items.some((it) => !it.remote), 'the library item stayed');
  const last = asks[asks.length - 1];
  assert.match(last, /niches=goon%2Crelapse/);
  assert.match(last, /since=0/);
  assert.match(last, /fill=56/);
  assert.equal((await media.switchNiches(['relapse', 'goon'])).same, true, 'the same niches: nothing to do');
  assert.equal(asks.length, 3, 'and no request for it');
});

test('a switch drops the loads still queued for the old page, so the new page is fetched first', async () => {
  fakePool();
  const pool = globalThis.fetch;
  globalThis.fetch = (url, o) => (url.startsWith('/__remote/') || url.startsWith('/__media/lib') ? new Promise(() => {}) : pool(url, o));
  const media = createMedia({ THREE, renderer: {}, search: '?niches=hypno' });
  await media.load();
  const olds = media.items.filter((it) => it.niche === 'hypno').slice(0, 7);
  const results = olds.map((it) => media.loadStill(it).then(() => 'ok', (e) => e.code || 'error'));
  await new Promise((r) => setTimeout(r, 10));
  const r = await media.switchNiches(['goon']);
  assert.equal(r.dropped, 3, 'four loads run, three were waiting');
  const settled = await Promise.race([Promise.all(results.slice(4)), new Promise((res) => setTimeout(() => res('hung'), 200))]);
  assert.deepEqual(settled, ['stale', 'stale', 'stale']);
  assert.equal(media.stats.pool.staleDropped, 3);
});

test('with the pool off a switch sheds nothing and asks nothing', async () => {
  const asks = [];
  globalThis.fetch = async (url) => { asks.push(url); if (url.startsWith('/__media/')) return { ok: true, json: async () => ({ images: [{ name: 'online0:a.jpg', url: 'https://example.invalid/a.jpg' }], videos: [] }) }; return { ok: false, status: 404 }; };
  const media = createMedia({ THREE, renderer: {}, search: '' });
  await media.load();
  const before = media.items.length;
  const r = await media.switchNiches(['goon']);
  assert.equal(r.off, true);
  assert.equal(media.items.length, before);
  assert.equal(asks.length, 2, 'the manifest and the first pool ask only');
});

test('a preset in the dome state picks the first niches when the address names none', async () => {
  const asks = fakePool();
  const media = createMedia({ THREE, renderer: {}, search: '', dome: { preset: { id: 'goon', niches: ['goon', 'relapse', 'hentai'] } } });
  assert.deepEqual(media.niches, ['goon', 'relapse', 'hentai']);
  await media.load();
  assert.match(asks[1], /niches=goon%2Crelapse%2Chentai/);
  const m2 = createMedia({ THREE, renderer: {}, search: '?niches=bimbo', dome: { preset: { id: 'goon', niches: ['goon'] } } });
  assert.deepEqual(m2.niches, ['bimbo'], 'the address wins');
});

test('the feed keeps only the new niches, deals them from the next page, and keeps its history', () => {
  const items = [];
  for (let i = 0; i < 120; i++) items.push(remote('hypno', i));
  for (let i = 0; i < 4; i++) items.push({ id: `lib/${i}`, kind: 'still', url: `/__media/l${i}`, remote: false, loop: false, pct: 0 });
  const f = createDomeFeed({ items, count: 24, rng: seeded(4) });
  const first = f.turn('next').filter(Boolean).map((c) => c.asset.id);
  const fresh = [];
  for (let i = 0; i < 80; i++) fresh.push(remote('goon', i));
  f.append(fresh);
  const keep = (it) => !it.remote || it.niche === 'goon';
  const gone = f.retain(keep);
  assert.equal(gone, 120);
  assert.equal(f.poolSize, 84);
  for (let p = 0; p < 3; p++) {
    const ids = f.turn('next').filter(Boolean).map((c) => c.asset.id);
    assert.equal(ids.length, 24, 'a full page');
    assert.ok(ids.every((id) => id.startsWith('goon/') || id.startsWith('lib/')), 'nothing of the old niche');
    assert.equal(new Set(ids).size, ids.length);
  }
  // back to hypno: the items shown before the switch are still remembered as dealt
  f.append(items.slice(0, 120));
  f.retain((it) => !it.remote || it.niche === 'hypno');
  const back = f.turn('next').filter(Boolean).map((c) => c.asset.id);
  const repeats = back.filter((id) => first.includes(id) && id.startsWith('hypno/'));
  assert.equal(repeats.length, 0, 'unseen first still holds across a switch');
  assert.ok(f.variety().shed >= 120);
});

test('the clip deck lets the old niches\' clips go, its ready clip included', () => {
  const vids = [remote('hypno', 1, 'video'), remote('hypno', 2, 'video'), remote('goon', 1, 'video')];
  let retired = 0;
  const media = { items: vids, gate: { canReserve: () => true }, hold() {}, drop() {},
    wakeVideo: () => ({ retire() { retired++; }, hold() {}, tick() {} }) };
  const deck = createClipDeck({ media, now: () => 0, rng: seeded(1) });
  deck.giveBack({ handle: media.wakeVideo(), item: vids[0], info: deck.infoOf(vids[0]), fallback: false });
  assert.equal(deck.ready.item.id, 'hypno/1');
  assert.equal(deck.shed((it) => it.niche === 'goon'), 2);
  assert.equal(deck.ready, null);
  assert.equal(retired, 1);
  assert.equal(deck.infoOf(vids[0]), null);
  assert.ok(deck.infoOf(vids[2]));
});

test('the switch asks about a page and waits a few seconds at most; the fast top-up does not outrun the server', () => {
  assert.equal(NICHE.fillPages, 1);
  assert.ok(NICHE.waitMs <= 10000);
  assert.ok(NICHE.stepS * 56 <= 4, 'a dense page turns over within a few seconds');
  assert.ok(NICHE.fastTopUpS >= 2 && NICHE.fastForS <= 60);
});
