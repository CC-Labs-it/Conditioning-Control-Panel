/* The website's stale tab (ui/stale-check.js, owner 2026-12-01): version.json is read when the tab comes back into view
 * and every 10 minutes, with a cache buster; another version or another stamped tree shows the dot once; a missing or odd
 * file says nothing; hosted builds never start it. */
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { startStaleCheck } from '../ui/stale-check.js';
import { BUILD_TREE } from '../data/build-stamp.js';

const read = (name) => readFileSync(new URL('../' + name, import.meta.url), 'utf8');
const flush = () => new Promise((r) => setTimeout(r, 0));

function page(answer) {
  const listeners = new Map(), calls = [];
  let interval = null;
  const doc = {
    visibilityState: 'visible',
    addEventListener: (t, fn) => listeners.set(t, fn),
    removeEventListener: (t, fn) => { if (listeners.get(t) === fn) listeners.delete(t); },
    show() { this.visibilityState = 'visible'; listeners.get('visibilitychange')?.(); },
    hide() { this.visibilityState = 'hidden'; listeners.get('visibilitychange')?.(); },
    listeners,
  };
  const win = { setInterval: (fn, ms) => { interval = { fn, ms }; return 1; }, clearInterval: () => { interval = null; } };
  const fetchFn = async (url, opts) => { calls.push([url, opts]); return answer(url); };
  return { doc, win, fetchFn, calls, get interval() { return interval; } };
}
const json = (body, ok = true) => ({ ok, json: async () => (typeof body === 'string' ? JSON.parse(body) : body) });

test('the same build stays quiet; a newer version shows the dot once and stops looking', async () => {
  let body = { v: '1.0', tree: 'aaa' };
  const p = page(() => json(body));
  let stale = 0;
  startStaleCheck({ doc: p.doc, win: p.win, fetchFn: p.fetchFn, version: '1.0', tree: 'aaa', onStale: () => stale++, now: () => 42 });
  assert.equal(p.calls.length, 0, 'nothing is read at start');
  assert.equal(p.interval.ms, 600000, 'every 10 minutes');
  p.doc.show(); await flush();
  assert.deepEqual(p.calls[0], ['./version.json?t=42', { cache: 'no-store' }]);
  assert.equal(stale, 0);
  p.doc.hide(); await flush();
  assert.equal(p.calls.length, 1, 'going hidden reads nothing');
  body = { v: '1.1', tree: 'bbb' };
  p.interval.fn(); await flush();
  assert.equal(stale, 1);
  assert.equal(p.interval, null, 'the timer stops');
  assert.equal(p.doc.listeners.size, 0, 'and the visibility listener');
});

test('another stamped tree is stale; an unstamped build compares the version only', async () => {
  let n = 0;
  const p = page(() => json({ v: '1.0', tree: 'bbb' }));
  startStaleCheck({ doc: p.doc, win: p.win, fetchFn: p.fetchFn, version: '1.0', tree: 'aaa', onStale: () => n++ });
  p.doc.show(); await flush();
  assert.equal(n, 1);
  let m = 0;
  const q = page(() => json({ v: '1.0', tree: 'bbb' }));
  startStaleCheck({ doc: q.doc, win: q.win, fetchFn: q.fetchFn, version: '1.0', tree: '', onStale: () => m++ });
  q.doc.show(); await flush();
  assert.equal(m, 0);
  assert.equal(BUILD_TREE, '', 'the repository build is unstamped: the deploy may stamp it');
});

test('a missing, broken or odd file says nothing', async () => {
  for (const answer of [() => json({}, false), () => json('not json'), () => { throw new Error('offline'); }, () => json({ v: 3 }), () => json(null), () => null]) {
    let n = 0;
    const p = page(answer);
    startStaleCheck({ doc: p.doc, win: p.win, fetchFn: p.fetchFn, version: '1.0', onStale: () => n++ });
    p.doc.show(); await flush(); p.interval?.fn(); await flush();
    assert.equal(n, 0);
    assert.ok(p.interval, 'and keeps looking');
  }
});

test('no fetch, no check; stop() ends it', async () => {
  assert.equal(typeof startStaleCheck({ doc: { addEventListener() {} }, win: {}, fetchFn: null, version: '1.0' }), 'function');
  const p = page(() => json({ v: '2.0' }));
  let n = 0;
  const stop = startStaleCheck({ doc: p.doc, win: p.win, fetchFn: p.fetchFn, version: '1.0', onStale: () => n++ });
  stop();
  p.doc.show(); await flush();
  assert.equal(n, 0);
  assert.equal(p.interval, null);
});

test('main.js starts it on the website only and the stale state shows the dot', () => {
  const main = read('main.js');
  assert.match(main, /if \(!bridge\.isHosted\) startStaleCheck\(\{ doc: document, win: window, version: GAME_VERSION, tree: BUILD_TREE, onStale: \(\) => notes\.setStale\(true\) \}\);/);
  assert.match(main, /reload: \(\) => \{ saveLife\(\); leaving = true; location\.reload\(\); \}/, 'Reload stores the save first');
});
