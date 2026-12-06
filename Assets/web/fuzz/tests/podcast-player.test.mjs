import assert from 'node:assert/strict';
import { test } from 'node:test';
import { mountPodcast, stationOrder, RING, resumeIndex, slotKey, speakerAt } from '../ui/unlocks/podcast-player.js';

function element() {
  return Object.assign(new EventTarget(), {
    style: {}, dataset: {}, classList: { toggle() {} }, setAttribute() {},
  });
}

async function station(t, manifest, store = {}, theme = 'trance') {
  const answer = typeof manifest === 'function' ? manifest : () => manifest;
  t.mock.method(globalThis, 'fetch', async url => { const m = answer(url); return { ok: !!m, json: async () => m }; });
  const streams = [], events = {}, made = [];
  const ctx = {
    item: { id: 'tr_pod' }, state: { order: ['tr_pod'], clock: 0 }, rng: () => 0,
    store: { get: k => store[k], set: (k, v) => { store[k] = v; } },
    css() {}, dock: element, el: () => { const e = element(); made.push(e); return e; }, say() {}, frame() {}, on: (event, f) => { events[event] = f; },
    audio: { stream(path) {
      const el = element();
      const stream = { path, el, stop() {}, setGain(v) { this.gain = v; } };
      streams.push(stream);
      return stream;
    } },
  };
  mountPodcast(ctx, { theme, show: 'Station' });
  await new Promise(resolve => setImmediate(resolve));
  const button = cls => made.find(e => e.className === cls);
  return { streams, events, ctx, store, button, end(stream) { stream.el.dispatchEvent(new Event('ended')); } };
}

test('an opener precedes the episode and an outstanding reaction finishes before the closer and next episode', async t => {
  const row = file => ({ file });
  const s = await station(t, {
    episodes: ['ep1.mp3', 'ep2.mp3'].map(row),
    clips: { opener: [row('hello.mp3')], react_buy: [row('buy.mp3')], closer: [row('bye.mp3')] },
  });
  const names = () => s.streams.map(stream => stream.path.split('/').pop());
  assert.deepEqual(names(), ['hello.mp3']);
  s.end(s.streams[0]);
  s.ctx.state.clock = 61000;
  s.events.buy();
  assert.deepEqual(names(), ['hello.mp3', 'ep1.mp3', 'buy.mp3']);
  assert.ok(s.streams[1].gain < 1);
  s.end(s.streams[1]);
  assert.equal(s.streams.length, 3);
  s.end(s.streams[2]);
  assert.equal(names().at(-1), 'bye.mp3');
  s.end(s.streams[3]);
  assert.equal(names().at(-1), 'ep2.mp3');
  assert.equal(s.store.ep, 1);
  assert.equal(s.store.at, 0);
});

test('a partial manifest with only clips still plays its opener and reacts to a buy', async t => {
  const s = await station(t, { clips: { opener: [{ file: 'start.mp3' }], react_buy: [{ file: 'buy.mp3' }] } });
  s.end(s.streams[0]);
  s.ctx.state.clock = 61000;
  s.events.buy();
  assert.deepEqual(s.streams.map(stream => stream.path), [
    'assets/audio/podcast/trance/start.mp3', 'assets/audio/podcast/trance/buy.mp3',
  ]);
});

test('the station starts on its own show and walks on round the ring of niches', () => {
  assert.deepEqual(stationOrder('sissy').slice(0, 5), ['sissy', 'bimbo', 'goon', 'chastity', 'drone']);
  assert.equal(stationOrder('drone')[0], 'drone');
  assert.deepEqual([...stationOrder('trance')].sort(), [...RING].sort());
});

test('episodes run on into the next show, and next and back move through the whole list', async t => {
  const eps = names => ({ episodes: names.map(file => ({ file })) });
  const s = await station(t, url => {
    if (url.endsWith('waves.json')) return null;
    if (url.includes('/sissy/')) return eps(['s1.mp3', 's2.mp3']);
    if (url.includes('/bimbo/')) return eps(['b1.mp3']);
    return null;
  }, { heard: 1 }, 'sissy');
  const path = () => s.streams.at(-1).path;
  assert.equal(path(), 'assets/audio/podcast/sissy/s1.mp3');
  s.button('pc-step').dispatchEvent(new Event('click'));
  assert.equal(path(), 'assets/audio/podcast/sissy/s2.mp3');
  s.end(s.streams.at(-1));
  assert.equal(path(), 'assets/audio/podcast/bimbo/b1.mp3');
  assert.equal(s.store.ep, 2);
  s.button('pc-step').dispatchEvent(new Event('click'));
  assert.equal(path(), 'assets/audio/podcast/sissy/s1.mp3');
  s.button('pc-step pc-back').dispatchEvent(new Event('click'));
  assert.equal(path(), 'assets/audio/podcast/bimbo/b1.mp3');
});

/* T&C 1.0 (2026-12-01): every show grows from three episodes to six, so the saved index alone would point elsewhere. */
const SIX = { episodes: ['ep1', 'ep2', 'ep3', 'ep4', 'ep5', 'ep6'].map(id => ({ id, file: id + '.mp3' })) };
const sixEach = url => (url.endsWith('waves.json') ? null : SIX);

test('a save from before 1.0 at index 5 resumes the same episode it played then', async t => {
  /* trance's station order is trance, infection, censored, ...; at three a show, index 5 was infection's third. */
  assert.deepEqual(stationOrder('trance').slice(0, 2), ['trance', 'infection']);
  const s = await station(t, sixEach, { heard: 1, ep: 5, at: 42 }, 'trance');
  assert.equal(s.streams.at(-1).path, 'assets/audio/podcast/infection/ep3.mp3');
  assert.equal(s.store.ep, 8, 'the index is rewritten for the new layout');
  assert.equal(s.store.epKey, 'infection/ep3.mp3', 'and the stable key is saved beside it');
});

test('a 1.0 save resumes by its show and file, wherever the index now points', async t => {
  const s = await station(t, sixEach, { heard: 1, ep: 0, epKey: 'censored/ep5.mp3' }, 'trance');
  assert.equal(s.streams.at(-1).path, 'assets/audio/podcast/censored/ep5.mp3');
  s.end(s.streams.at(-1));
  assert.equal(s.store.epKey, 'censored/ep6.mp3', 'the next episode is saved by key too');
  assert.equal(s.store.ep, 17);
});

test('resumeIndex: key first, old index through the three-a-show layout, else the plain index', () => {
  const order = ['a', 'b', 'c'];
  const list = order.flatMap(theme => SIX.episodes.map(e => ({ theme, e })));
  assert.equal(slotKey(list[7]), 'b/ep2.mp3');
  assert.equal(resumeIndex(list, order, {}), 0);
  assert.equal(resumeIndex(list, order, { ep: 0 }), 0);
  assert.equal(resumeIndex(list, order, { ep: 4 }), 7, 'old 4 = b, second episode');
  assert.equal(resumeIndex(list, order, { ep: 8 }), 14, 'old 8 = c, third episode');
  assert.equal(resumeIndex(list, order, { ep: 4, key: 'c/ep6.mp3' }), 17);
  assert.equal(resumeIndex(list, order, { ep: 4, key: 'gone/ep1.mp3' }), 4, 'a key that left keeps the new index');
  const short = [{ theme: 'a', e: { file: 'x.mp3' } }];
  assert.equal(resumeIndex(short, order, { ep: 4 }), 4, 'no such old slot keeps the index (loadEpisode wraps it)');
});

test('speakerAt: a turn inside a longer one never drops the speaker to -1', () => {
  const w = { files: { 'e.mp3': { turns: [[0, 10, 0], [10, 40, 1], [15, 16, 0], [41, 50, 0], [50, 60, 1], [60, 70, 0]] } } };
  assert.equal(speakerAt(w, 'e.mp3', 5), 0);
  assert.equal(speakerAt(w, 'e.mp3', 15.5), 0, 'the nested reaction');
  for (const t of [12, 20, 30, 39.9]) assert.equal(speakerAt(w, 'e.mp3', t), 1, 'the outer turn at ' + t);
  assert.equal(speakerAt(w, 'e.mp3', 40.5), -1, 'a real gap stays silent');
  assert.equal(speakerAt(w, 'e.mp3', 65), 0);
  assert.equal(speakerAt(w, 'e.mp3', 80), -1);
  assert.equal(speakerAt(w, 'missing.mp3', 1), -1);
  assert.equal(speakerAt(null, 'e.mp3', 1), -1);
});
