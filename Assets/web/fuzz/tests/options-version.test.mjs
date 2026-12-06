/* The Version row in Options and the version on the pause card (ui/options.js, CONTRACT.md 3.3, caps.update): only a
 * host that can check for a newer version gets them; each state of the row; only trusted presses reach the host. */
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { mountOptions, updateCap, versionLine, UPDATE_AUTO_KEY, UPDATE_WAIT_MS } from '../ui/options.js';
import { VERSION_ROW as V } from '../data/content/terms.js';

const read = (name) => readFileSync(new URL('../' + name, import.meta.url), 'utf8');

/* A stand-in page: every id is an element that keeps its listeners, so a test can press it, trusted or not. */
function fakePage() {
  const els = new Map();
  const el = () => {
    const listeners = new Map();
    return { hidden: false, disabled: false, textContent: '', title: '', checked: false, children: [],
      classList: { add() {}, remove() {}, contains() { return false; } },
      addEventListener(type, fn) { if (!listeners.has(type)) listeners.set(type, []); listeners.get(type).push(fn); },
      fire(type, ev) { for (const fn of listeners.get(type) || []) fn(ev); },
      focus() {}, querySelector() { return el(); } };
  };
  const timers = [];
  const win = { setTimeout: (fn, ms) => { timers.push({ fn, ms, live: true }); return timers.length; },
    clearTimeout: (id) => { if (timers[id - 1]) timers[id - 1].live = false; } };
  const doc = { defaultView: win, getElementById: (id) => { if (!els.has(id)) els.set(id, el()); return els.get(id); } };
  return { doc, win, timers, $: (id) => doc.getElementById(id) };
}

function mount(caps, { hosted = true } = {}) {
  const page = fakePage(), sent = [], handlers = new Map();
  mountOptions({ doc: page.doc, win: page.win, caps, hosted, send: (t, f) => sent.push([t, f]),
    on: (t, fn) => { if (!handlers.has(t)) handlers.set(t, []); handlers.get(t).push(fn); return () => {}; } });
  const host = (type, frame) => { for (const fn of handlers.get(type) || []) fn({ type, ...frame }); };
  const press = (id, trusted = true) => page.$(id).fire('click', { isTrusted: trusted });
  const row = () => ({
    shown: !page.$('version-row').hidden,
    current: page.$('version-current').textContent,
    state: page.$('version-state').textContent,
    get: !page.$('version-get').hidden,
    checking: page.$('version-check').disabled,
    auto: page.$('version-auto').checked,
    madeBy: page.$('made-version').hidden ? '' : page.$('made-version-text').textContent,
  });
  return { page, sent, host, press, row, handlers };
}

const CAP = (over = {}) => ({ update: { current: '0.1.3', latest: null, page: 'https://cclabs.app/terms-and-conditioning', auto: true, ...over } });

test('the cap counts only from a host, with a version string', () => {
  assert.deepEqual(updateCap(CAP(), true), { current: '0.1.3', latest: null, auto: true });
  assert.deepEqual(updateCap(CAP({ latest: '0.1.4', auto: false }), true), { current: '0.1.3', latest: '0.1.4', auto: false });
  assert.equal(updateCap(CAP(), false), null, 'a plain browser never');
  assert.equal(updateCap({}, true), null, 'the CCP app and the website send no cap');
  assert.equal(updateCap({ update: true }, true), null);
  assert.equal(updateCap({ update: { current: '' } }, true), null);
  assert.equal(updateCap({ update: { current: 13 } }, true), null);
  assert.equal(updateCap(CAP({ auto: 'yes' }), true).auto, false, 'only a real true is on');
  assert.equal(updateCap(CAP({ latest: 7 }), true).latest, null);
});

test('no cap: no row, no version on the pause card, nothing asked', () => {
  for (const [caps, hosted] of [[{}, true], [CAP(), false], [{ account: true, window: { fullscreen: false } }, true]]) {
    const m = mount(caps, { hosted });
    assert.equal(m.page.$('version-row').hidden, true);
    assert.equal(m.page.$('made-version').hidden, true);
    assert.equal(m.page.$('made-version-text').textContent, '');
    assert.equal(m.handlers.has('update'), false);
    assert.deepEqual(m.sent, []);
  }
  const html = read('index.html');
  assert.ok(html.includes('<div id="version-row" hidden>'), 'the row starts hidden');
  assert.ok(html.includes('<span id="made-version" hidden>'), 'the made-by version starts hidden');
  const madeBy = html.slice(html.indexOf('<p class="made-by inspired-by">'), html.indexOf('</p>', html.indexOf('<p class="made-by inspired-by">')));
  assert.ok(madeBy.includes('id="made-version-text"'), 'the version sits on the second made-by line');
});

test('the cap at start: the version, the switch, and the made-by line', () => {
  const m = mount(CAP());
  assert.deepEqual(m.row(), { shown: true, current: '0.1.3', state: '', get: false, checking: false, auto: true, madeBy: 'version 0.1.3' });
  assert.equal(m.page.$('version-label').textContent, V.label);
  assert.equal(m.page.$('version-check').textContent, V.check);
  assert.equal(m.page.$('version-auto-label').textContent, V.auto);
  assert.equal(m.page.$('version-auto-sub').textContent, V.autoSub);
  assert.deepEqual(m.sent, [], 'mounting asks the host nothing');

  const found = mount(CAP({ latest: '0.1.4', auto: false }));
  assert.deepEqual(found.row(), { shown: true, current: '0.1.3', state: 'Version 0.1.4 is out.', get: true, checking: false, auto: false, madeBy: 'version 0.1.3' });
  assert.equal(found.page.$('version-get').textContent, V.get);
});

test('each state of the row, from Check now and from the host', () => {
  const m = mount(CAP());
  m.press('version-check');
  assert.deepEqual(m.sent, [['update-check', {}]]);
  assert.equal(m.row().state, V.checking);
  assert.equal(m.row().checking, true);
  m.press('version-check');
  assert.equal(m.sent.length, 1, 'a second press while checking sends nothing');

  m.host('update', { v: 1, ok: true, current: '0.1.3', latest: null });
  assert.equal(m.row().state, V.newest);
  assert.equal(m.row().get, false);
  assert.equal(m.row().checking, false);

  m.press('version-check');
  m.host('update', { v: 1, ok: false, current: '0.1.3', latest: null });
  assert.equal(m.row().state, V.failed);
  assert.equal(m.row().get, false);

  m.press('version-check');
  m.host('update', { v: 1, ok: true, current: '0.1.3', latest: '0.1.4' });
  assert.equal(m.row().state, 'Version 0.1.4 is out.');
  assert.equal(m.row().get, true);
  m.press('version-get');
  assert.deepEqual(m.sent.at(-1), ['update-open', {}]);
  assert.equal(m.sent.filter(([t]) => t === 'update-check').length, 3);

  m.host('update', { v: 1, current: '0.1.3' });
  assert.equal(m.row().state, 'Version 0.1.4 is out.', 'a frame without ok changes nothing');

  /* A check the host started at launch, arriving after init with no press. */
  const later = mount(CAP());
  later.host('update', { v: 1, ok: true, current: '0.1.3', latest: '0.2.0' });
  assert.equal(later.row().state, 'Version 0.2.0 is out.');
  assert.deepEqual(later.sent, []);

  assert.equal(versionLine('', null), '');
  assert.equal(versionLine('found', '1.0.0'), 'Version 1.0.0 is out.');
});

test('a host that never answers Check now leaves the row saying it could not check', () => {
  const m = mount(CAP());
  m.press('version-check');
  const timer = m.page.timers.at(-1);
  assert.equal(timer.ms, UPDATE_WAIT_MS);
  timer.fn();
  assert.equal(m.row().state, V.failed);
  assert.equal(m.row().checking, false);

  const answered = mount(CAP());
  answered.press('version-check');
  answered.host('update', { v: 1, ok: true, current: '0.1.3', latest: null });
  assert.equal(answered.page.timers.at(-1).live, false, 'an answer stops the wait');
});

test('an untrusted press sends nothing', () => {
  const m = mount(CAP({ latest: '0.1.4' }));
  m.press('version-check', false);
  m.press('version-get', false);
  const auto = m.page.$('version-auto');
  auto.checked = false;
  auto.fire('change', { isTrusted: false });
  assert.deepEqual(m.sent, []);
  assert.equal(auto.checked, true, 'a scripted change is put back');
  assert.equal(m.row().state, 'Version 0.1.4 is out.');
});

test('the switch sends set-setting update.auto, and the host answer sets it', () => {
  assert.equal(UPDATE_AUTO_KEY, 'update.auto');
  const m = mount(CAP());
  const auto = m.page.$('version-auto');
  auto.checked = false;
  auto.fire('change', { isTrusted: true });
  assert.deepEqual(m.sent, [['set-setting', { key: 'update.auto', value: false }]]);
  m.host('setting', { key: 'update.auto', value: true });
  assert.equal(auto.checked, true, 'the stored value wins');
  m.host('setting', { key: 'window.fullscreen', value: false });
  assert.equal(auto.checked, true, 'another key leaves the switch alone');
});

test('the draft words keep the house voice and stay in one place', () => {
  for (const line of Object.values(V)) {
    assert.doesNotMatch(line, new RegExp('[!' + String.fromCharCode(0x2013, 0x2014) + ']'), line);
    assert.doesNotMatch(line, /llama|expo|ending/i, line);
  }
  const options = read('ui/options.js');
  assert.ok(!/'Check now'|'Get it'|'Version'/.test(options), 'the words live in data/content/terms.js');
  const contract = read('CONTRACT.md');
  for (const row of ['| `update-check` |', '| `update-open` |', '| `update` | `v:1, ok: bool, current: string, latest: string or null` |', "`key:'update.auto', value: bool`"]) {
    assert.ok(contract.includes(row), row);
  }
  assert.ok(contract.includes('update: { current: string, latest: string|null, page: string, auto: bool }'));
});
