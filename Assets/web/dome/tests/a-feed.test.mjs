// Lane A: the media items, the FYP feed driving the dome (stills as a third kind), swaps with history,
// page turns, watch time and the stats merge. Fake items only: no address here is real.
import test from 'node:test';
import assert from 'node:assert/strict';
import { itemOf, itemsOf, readVideosKnob } from '../feed/media.js';
import { createDomeFeed, mergeStats, assetsFromItems, remoteShareOf, cutStartSec, clipLenMs } from '../feed/domeFeed.js';

const fakeItems = (n) => {
  const out = [];
  for (let i = 0; i < n; i++) {
    const kind = i % 3 === 0 ? 'video' : (i % 5 === 0 ? 'gif' : 'still');
    out.push({ id: `${kind === 'video' ? 'videos' : 'images'}/f${i}.${kind === 'video' ? 'mp4' : kind === 'gif' ? 'gif' : 'jpg'}`, kind, url: `/__media/x${i}`, remote: false, loop: false, pct: 0 });
  }
  return out;
};

test('manifest entries become same-origin items of the three kinds', () => {
  const lib = itemOf({ name: 'a b.jpg', url: 'https://ccp.assets/images/a%20b.jpg' }, true);
  assert.deepEqual([lib.id, lib.kind, lib.url, lib.remote], ['images/a b.jpg', 'still', '/__media/images/a%20b.jpg', false]);
  assert.equal(itemOf({ name: 'g.gif', url: 'https://ccp.assets/images/g.gif' }, true).kind, 'gif');
  assert.equal(itemOf({ name: 'v.mp4', url: 'https://ccp.assets/videos/v.mp4' }, false).kind, 'video');
  const rem = itemOf({ name: 'online30:loop:Sub-123.mp4', url: 'https://example.invalid/x/123.mp4' }, false);
  assert.ok(rem.url.startsWith('/__remote/'));
  assert.equal(decodeURIComponent(rem.url.slice('/__remote/'.length)), 'https://example.invalid/x/123.mp4');
  assert.deepEqual([rem.id, rem.remote, rem.loop, rem.pct, rem.kind], ['scrolller/Sub-123', true, true, 30, 'video']);
  assert.equal(itemOf({ name: 'online30:x.jpg', url: 'http://plain.invalid/x.jpg' }, true), null, 'a remote url must be https');
  assert.equal(itemOf({ name: 'x', url: 'file:///c/x.jpg' }, true), null);
  const all = itemsOf({ images: [{ name: 'a', url: 'https://ccp.assets/images/a.jpg' }, { name: 'a', url: 'https://ccp.assets/images/a.jpg' }], videos: [] });
  assert.equal(all.length, 1, 'distinct by id');
  assert.equal(readVideosKnob('?videos=6'), 6);
  assert.equal(readVideosKnob('?videos=99'), 3);
  assert.equal(readVideosKnob(''), 3);
});

test('stills ride the feed as single-segment items and keep their dome kind', () => {
  const a = assetsFromItems(fakeItems(9));
  assert.equal(a.find((x) => x.domeKind === 'still').type, 'gif');
  assert.equal(a.find((x) => x.domeKind === 'video').type, 'video');
  assert.equal(remoteShareOf([{ remote: false }, { remote: true, pct: 40 }]), 0.4);
  assert.equal(remoteShareOf([{ remote: true, pct: 40 }]), 1);
  assert.equal(remoteShareOf([{ remote: false }]), 0);
});

test('a page fills every slot, stills included, and up turns to a new page while down comes back', () => {
  const f = createDomeFeed({ items: fakeItems(120), count: 24 });
  const first = f.turn('next');
  assert.equal(first.length, 24);
  assert.ok(first.every(Boolean));
  const kinds = new Set(first.map((c) => c.asset.domeKind));
  assert.ok(kinds.has('still') && kinds.has('video'), 'stills and videos on one page');
  const second = f.turn('next');
  assert.equal(f.pageIndex, 1);
  assert.notDeepEqual(second.map((c) => c.segId), first.map((c) => c.segId));
  const back = f.turn('prev');
  assert.equal(f.pageIndex, 0);
  assert.deepEqual(back.map((c) => c.segId), first.map((c) => c.segId));
  f.setCount(32);
  assert.equal(f.turn('next').length, 32);
});

test('a swap deals the next cut and left replays the history; peek tells what a swap will deal', () => {
  const f = createDomeFeed({ items: fakeItems(90), count: 18 });
  f.turn('next');
  const was = f.cutAt(3);
  const peeked = f.peek(3, 'next');
  const got = f.swap(3, 'next');
  assert.equal(got.surfaceKey, peeked.surfaceKey, 'the peeked cut is the one installed');
  assert.notEqual(got.segId, was.segId);
  const back = f.swap(3, 'back');
  assert.equal(back.segId, was.segId, 'left goes back to what was there');
});

test('watch time is scored for library items only, the desktop way', () => {
  const items = fakeItems(30);
  items.push({ id: 'scrolller/Sub-1', kind: 'still', url: '/__remote/x', remote: true, loop: false, pct: 30 });
  const saved = [];
  const f = createDomeFeed({ items, count: 6, save: (s) => saved.push(s) });
  f.turn('next');
  // The deal is random, so slot 0 is sometimes the Scrolller item: take the first library cut on the page.
  const cut = [0, 1, 2, 3, 4, 5].map((i) => f.cutAt(i)).find((c) => c && c.asset && c.asset.origin !== 'online');
  assert.ok(cut, 'a page of six holds at least one library cut');
  assert.equal(f.plays(cut.segId), 0);
  assert.equal(f.report(cut, 30000), true);
  assert.equal(f.plays(cut.segId), 1);
  const remoteCut = { asset: { origin: 'online', type: 'gif' }, segId: 'scrolller/Sub-1:0', lenSec: 30 };
  assert.equal(f.report(remoteCut, 30000), false);
  f.flush();
  assert.ok(saved.length >= 1 && saved.at(-1)[cut.segId], 'saved through the dome\'s own save');
});

test('the stats merge keeps the record shown last; a clip window starts the desktop way', () => {
  const m = mergeStats({ 'a:0': { score: 0.2, plays: 3, lastShownAt: 10 }, 'b:0': { score: 0.9, plays: 1, lastShownAt: 50 } },
    { 'a:0': { score: 0.7, plays: 4, lastShownAt: 20 }, 'b:0': { score: 0.1, plays: 2, lastShownAt: 40 }, bad: { plays: 1 } });
  assert.equal(m['a:0'].score, 0.7);
  assert.equal(m['b:0'].score, 0.9);
  assert.equal(m.bad, undefined);
  const cut = { k: 2, durKnown: true, lenSec: 30, seed: 0.5, asset: { type: 'video', durationMs: null } };
  assert.equal(cutStartSec(cut, 200), 60);
  assert.equal(cutStartSec(cut, 40), 0, 'a short clip plays whole');
  assert.equal(cutStartSec({ ...cut, durKnown: false }, 200), 85);
  assert.equal(clipLenMs(cut), 30000);
  assert.equal(clipLenMs({ ...cut, asset: { type: 'video', durationMs: 20000 } }), 20000);
});
