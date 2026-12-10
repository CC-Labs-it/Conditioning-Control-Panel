// Lane A, wave 5: the headset's poster jam at density 56. A clip's first picture is its page's own picture (no
// decoder), a poster that waits for a decoder takes turns with the books, and a wait that runs out is retried with
// the same item instead of failing the deal.
import test from 'node:test';
import assert from 'node:assert/strict';
import { itemOf, itemsOf, mergeManifests, POSTER_WAIT_MS, DOME_CLIPS_ENOUGH } from '../feed/media.js';
import { mayStart } from '../feed/flipbook.js';

const clip = (name, poster) => ({ name, url: 'https://cdn.scrolller.com/abc/clip-1.mp4', ...(poster ? { poster } : {}) });

test('a pool clip that carries a picture of itself gets a same-origin poster url; others and stills get none', () => {
  const it = itemOf(clip('online100:sub-1.mp4', 'https://cdn.scrolller.com/abc/clip-1.jpg'), false);
  assert.equal(it.kind, 'video');
  assert.ok(it.posterUrl.startsWith('/__remote/'), 'through the no-store pass-through');
  assert.equal(itemOf(clip('online100:sub-1.mp4'), false).posterUrl, undefined);
  assert.equal(itemOf(clip('online100:sub-1.mp4', 'http://cdn.scrolller.com/x.jpg'), false).posterUrl, undefined, 'https only');
  const still = itemOf({ name: 'online100:sub-2.jpg', url: 'https://cdn.scrolller.com/s.jpg', poster: 'https://cdn.scrolller.com/p.jpg' }, true);
  assert.equal(still.posterUrl, undefined, 'a still is its own picture');
  const local = itemOf({ name: 'videos/a.mp4', url: 'https://ccp.assets/videos/a.mp4', poster: 'https://cdn.scrolller.com/p.jpg' }, false);
  assert.equal(local.posterUrl, undefined, 'a library clip is never given a remote picture');
});

test('a post held as a loop and as a clip keeps its picture whichever entry brought it', () => {
  const items = itemsOf({ videos: [
    { name: 'online100:loop:sub-3.mp4', url: 'https://cdn.scrolller.com/l.mp4' },
    { name: 'online100:sub-3.mp4', url: 'https://cdn.scrolller.com/c.mp4', poster: 'https://cdn.scrolller.com/c.jpg' },
  ] });
  assert.equal(items.length, 1);
  assert.equal(items[0].loop, false);
  assert.ok(items[0].posterUrl);
});

test('the inner pool clips, which have no picture, leave once the dome pool brings enough clips that do', () => {
  const inner = { images: [], videos: [
    { name: 'online100:A-1.mp4', url: 'https://cdn.scrolller.com/a.mp4' },
    { name: 'videos/lib.mp4', url: 'https://ccp.assets/videos/lib.mp4' },
  ] };
  const pool = (n, pic) => ({ images: [], videos: Array.from({ length: n }, (_, k) => ({ name: `online100:B-${k + 10}.mp4`,
    url: `https://cdn.scrolller.com/b${k}.mp4`, ...(pic ? { poster: `https://cdn.scrolller.com/b${k}.jpg` } : {}) })) });
  assert.equal(mergeManifests(inner, pool(DOME_CLIPS_ENOUGH - 1, true)).videos.length, DOME_CLIPS_ENOUGH + 1, 'too few: they stay');
  assert.equal(mergeManifests(inner, pool(DOME_CLIPS_ENOUGH * 2, false)).droppedClips, 0, 'clips without pictures do not count');
  const m = mergeManifests(inner, pool(DOME_CLIPS_ENOUGH, true));
  assert.equal(m.droppedClips, 1);
  assert.ok(m.videos.some((e) => e.name === 'videos/lib.mp4'), 'the local library stays');
  assert.ok(itemsOf(m).filter((it) => it.kind === 'video' && it.remote).every((it) => it.posterUrl), 'every remote clip left has its picture');
});

test('books take turns with waiting posters instead of standing aside for all of them', () => {
  assert.equal(mayStart({ used: 0, max: 3, postersWaiting: 4 }), false, 'not its turn');
  assert.equal(mayStart({ used: 0, max: 3, postersWaiting: 4, bookTurn: true }), true, 'its turn');
  assert.equal(mayStart({ used: 2, max: 3, postersWaiting: 4, bookTurn: true }), true, 'the one spare slot');
  assert.equal(mayStart({ used: 3, max: 3, postersWaiting: 4, bookTurn: true }), false, 'never a slot the live tiles hold');
  assert.equal(mayStart({ used: 1, max: 3, liveShort: 2, postersWaiting: 1, bookTurn: true }), false, 'never one the live tiles want');
});

test('a poster waits far longer than wave 4 did before its deal is retried', () => {
  assert.ok(POSTER_WAIT_MS >= 60000, `${POSTER_WAIT_MS} ms`);
});
