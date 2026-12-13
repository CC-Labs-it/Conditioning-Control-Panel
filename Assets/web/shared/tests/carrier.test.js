import {test} from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {carrier, desktopHosted} from '../carrier.js';

// fyp/main.js read chrome.webview alone, so on WebKitGTK it never said ready (dev-mode empty state).
test('the string carrier posts out as a string and delivers host frames as message events', () => {
  const sent = [], got = [];
  const g = { invokeCSharpAction: s => sent.push(s) };
  const b = carrier(g);
  assert.equal(desktopHosted(g), true);
  b.addEventListener('message', e => got.push(e.data));
  b.postMessage({ type: 'ready' });
  assert.deepEqual(sent.map(s => JSON.parse(s).type), ['ready']);
  g.__ccpRnPush(JSON.stringify({ type: 'init', assets: [] }));
  g.__ccpRnPush('not json');
  assert.deepEqual(got.map(m => m.type), ['init']);
});

test('WebView2 is returned unchanged and a plain browser has no carrier', () => {
  const webview = { postMessage() {}, addEventListener() {} };
  assert.equal(carrier({ chrome: { webview } }), webview);
  assert.equal(carrier({}), null);
  assert.equal(desktopHosted({}), false);
});

test('two modules on one page share one string carrier, so neither drops the other\'s listeners', () => {
  const got = [];
  const g = { invokeCSharpAction() {} };
  const a = carrier(g), b = carrier(g);
  assert.equal(a, b);
  const onA = e => got.push('a:' + e.data.type);
  a.addEventListener('message', onA);
  b.addEventListener('message', e => got.push('b:' + e.data.type));
  carrier(g);
  g.__ccpRnPush('{"type":"init"}');
  assert.deepEqual(got, ['a:init', 'b:init']);
  g.__ccpRnPush = () => {};   // clobbered by someone else: the next carrier() call takes it back, listeners kept
  carrier(g);
  b.removeEventListener('message', onA);
  g.__ccpRnPush({ type: 'tick' });
  assert.deepEqual(got.slice(2), ['b:tick']);
  assert.notEqual(carrier({ invokeCSharpAction() {} }), a);
});

test('a string carrier stays the carrier when a chrome.webview shim lands later; WebView2 is never wrapped', () => {
  const g = { invokeCSharpAction() {} };
  const s = carrier(g);
  g.chrome = { webview: { postMessage() {}, addEventListener() {} } };
  assert.equal(carrier(g), s);
  const webview = { postMessage() {}, addEventListener() {} };
  const w = { chrome: { webview } };
  assert.equal(carrier(w), webview);
  assert.equal(carrier(w), webview);
  assert.equal(w.__ccpRnPush, undefined);
  assert.equal(carrier(null), null);
  assert.equal(carrier(Object.freeze({ invokeCSharpAction() {} })).postMessage !== undefined, true);
});

test('the For You page takes its bridge from the shared carrier', () => {
  const main = readFileSync(new URL('../../fyp/main.js', import.meta.url), 'utf8');
  assert.match(main, /import \{ carrier \} from '\.\.\/shared\/carrier\.js';/);
  assert.match(main, /const bridge = carrier\(window\);/);
});
