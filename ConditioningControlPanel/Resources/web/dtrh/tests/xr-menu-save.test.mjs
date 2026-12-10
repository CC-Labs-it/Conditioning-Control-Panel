import test from 'node:test';
import assert from 'node:assert/strict';

/* VR wave 10, lane M: the save side of the headset menu. "skip the tutorial" is one new meta op of the browser
 * stand-in host (webhost/meta.js skip-tutorial): the Cheshire arc is marked done, the scripted first run is no
 * longer dealt (webhost/runConfig.js dealRun), "replay her lessons" (reset-onboarding) brings it all back, and
 * nothing else in the save moves. The host lends the menu its two calls (engine/xr/ui/hostMenu.js), a wake-up
 * reload no longer carries ?autorun=1, and ?autorun=1 still presses FALL IN once the Warren is up. Node only:
 * nothing here says how any of it looks or feels in a headset. */

import { createMetaStore, defaultMeta, STORAGE_KEY, tutorialOpen, TUTORIAL_DONE, TUTORIAL_SKIP_EVENT } from '../webhost/meta.js';
import { dealRun } from '../webhost/runConfig.js';

function memStorage(init) {
  const m = new Map(init ? Object.entries(init) : []);
  return { getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => m.set(k, String(v)), map: m };
}
function store(initMeta) {
  const storage = memStorage(initMeta ? { [STORAGE_KEY]: JSON.stringify({ v: 1, meta: initMeta, settings: null }) } : null);
  const sent = [];
  const logs = [];
  const meta = createMetaStore({ storage, broadcast: (m) => sent.push(m), log: (k, d) => logs.push([k, d]) });
  return { meta, sent, logs, storage };
}
const cmd = (meta, o) => meta.handle(Object.assign({ type: 'meta-command' }, o));
const SKIP_FIELDS = ['tutorialStage', 'forceScriptedRun', 'tutorialSkipped', 'seenWarrenWelcome', 'seenFirstReturn', 'seenIntroGuide'];
const without = (s, keys) => { const o = JSON.parse(JSON.stringify(s)); for (const k of keys) delete o[k]; return o; };

test('skip-tutorial on a first-time save: the arc is done, no scripted run is dealt, and nothing else moves', () => {
  const { meta, sent, storage } = store(null);
  assert.equal(tutorialOpen(meta.state), true, 'a first-time save has the tutorial ahead');
  assert.equal(dealRun(store(null).meta, null).scripted, true, 'without a skip the classroom is dealt');
  const before = JSON.parse(JSON.stringify(meta.state));
  assert.equal(cmd(meta, { op: 'skip-tutorial' }), true);
  const S = meta.state;
  assert.equal(S.tutorialStage, TUTORIAL_DONE, 'the Cheshire arc is done');
  assert.equal(S.tutorialSkipped, true);
  assert.equal(S.forceScriptedRun, false);
  assert.equal(S.seenWarrenWelcome, true);
  assert.equal(S.seenFirstReturn, true);
  assert.equal(S.seenIntroGuide, true, 'the intro primer goes with it');
  assert.deepEqual(without(S, SKIP_FIELDS), without(before, SKIP_FIELDS), 'no descent, wallet, rank, ledger or other flag moved');
  assert.equal(S.runsCompleted, 0, 'progress is not forged');
  assert.equal(tutorialOpen(S), false);
  // saved and broadcast like every accepted op
  assert.equal(sent.at(-1).type, 'meta');
  assert.equal(sent.at(-1).state.tutorialStage, TUTORIAL_DONE);
  assert.equal(JSON.parse(storage.map.get(STORAGE_KEY)).meta.tutorialSkipped, true);
  // the very next FALL IN is an ordinary descent
  const dealt = dealRun(meta, { difficulty: 'Easy', durationSec: 240 });
  assert.equal(dealt.scripted, false);
  assert.equal(dealt.runConfig.scriptedFirstRun, false);
  // nothing left to skip: refused, nothing saved or sent
  const n = sent.length;
  assert.equal(cmd(meta, { op: 'skip-tutorial' }), false);
  assert.equal(sent.length, n);
});

test('replay her lessons (reset-onboarding) undoes a skip: the classroom is dealt again and the arc starts over', () => {
  const { meta } = store(null);
  cmd(meta, { op: 'skip-tutorial' });
  assert.equal(cmd(meta, { op: 'reset-onboarding' }), true);
  const S = meta.state;
  assert.equal(S.tutorialSkipped, false);
  assert.equal(S.tutorialStage, 0);
  assert.equal(S.forceScriptedRun, true);
  assert.equal(S.seenIntroGuide, false);
  assert.equal(tutorialOpen(S), true, 'the row comes back');
  assert.equal(dealRun(meta, null).scripted, true, 'the scripted classroom is dealt again');
  // the replay can itself be skipped, which drops the pending replay
  const { meta: m2 } = store(Object.assign(defaultMeta(), { runsCompleted: 9, tutorialStage: 6, sparks: 300, gold: 80 }));
  assert.equal(tutorialOpen(m2.state), false, 'a veteran has nothing ahead');
  assert.equal(cmd(m2, { op: 'skip-tutorial' }), false, 'so nothing to skip');
  cmd(m2, { op: 'reset-onboarding' });
  assert.equal(tutorialOpen(m2.state), true, 'a veteran who asked for a replay has it ahead');
  assert.equal(cmd(m2, { op: 'skip-tutorial' }), true);
  assert.equal(m2.state.forceScriptedRun, false);
  assert.equal(m2.state.runsCompleted, 9);
  assert.equal(m2.state.sparks, 300);
  assert.equal(m2.state.gold, 80);
  assert.equal(dealRun(m2, null).scripted, false);
});

test('the skip is climb-only and the save\'s other rules stand', () => {
  // mid-arc (stage 2 after the first descent): the stage only rises
  const { meta } = store(Object.assign(defaultMeta(), { runsCompleted: 1, tutorialStage: 2 }));
  assert.equal(tutorialOpen(meta.state), true);
  assert.equal(cmd(meta, { op: 'skip-tutorial' }), true);
  assert.equal(meta.state.tutorialStage, TUTORIAL_DONE);
  assert.equal(meta.state.runsCompleted, 1);
  // the page cannot reach the web-only field through set-flag, nor lower the stage through set-num
  const { meta: m2 } = store(null);
  assert.equal(cmd(m2, { op: 'set-flag', key: 'tutorialSkipped' }), false);
  assert.equal(m2.state.tutorialSkipped, false);
  cmd(m2, { op: 'skip-tutorial' });
  assert.equal(cmd(m2, { op: 'set-num', key: 'tutorialStage', value: 1 }), false, 'set-num still only climbs');
  assert.equal(m2.state.tutorialStage, TUTORIAL_DONE);
  // a save from before the tutorial (descents, stage 0) is not "ahead": the guide stamps it done on its first read
  assert.equal(tutorialOpen(Object.assign(defaultMeta(), { runsCompleted: 4, tutorialStage: 0 })), false);
  assert.equal(tutorialOpen(null), false);
  // an old save without the field reads it as false (the save is additive)
  const { meta: m3 } = store({ runsCompleted: 0, tutorialStage: 1 });
  assert.equal(m3.state.tutorialSkipped, false);
  assert.equal(TUTORIAL_SKIP_EVENT, 'dtrh:tutorial-skip');
});

// ---------------- the host: its menu calls, the wake-up reload and ?autorun=1 ----------------
/** createWebHost under a stub browser (the shape of webhost/tests/config.test.mjs bootHost). */
async function withHost(search, fn) {
  const win = new EventTarget();
  const mem = new Map();
  win.localStorage = { getItem: (k) => (mem.has(k) ? mem.get(k) : null), setItem: (k, v) => mem.set(k, String(v)), removeItem: (k) => mem.delete(k) };
  const clicks = [];
  const fall = { click() { clicks.push('fall'); win.dispatchEvent(new CustomEvent('dtrh:feel', { detail: { kind: 'phase', state: 'requesting' } })); } };
  const prev = { window: globalThis.window, location: globalThis.location, fetch: globalThis.fetch, document: globalThis.document,
    nav: Object.getOwnPropertyDescriptor(globalThis, 'navigator') };
  globalThis.window = win;
  globalThis.location = { search, href: `http://127.0.0.1:8782/dtrh/index.html${search}`, reload() {}, replace() {} };
  globalThis.document = { querySelector: (sel) => (sel === '.wr-fall-cap--btn' ? fall : null), addEventListener() {}, removeEventListener() {} };
  Object.defineProperty(globalThis, 'navigator', { configurable: true, value: { serviceWorker: { controller: {}, register: async () => ({}), addEventListener() {} } } });
  globalThis.fetch = async () => ({ ok: false, status: 404, json: async () => null });
  try {
    const { createWebHost } = await import('../webhost/host.js');
    const out = [];
    const host = createWebHost({ deliver: (m) => out.push(m) });
    return await fn({ win, host, out, clicks, dbg: win.__dtrhHost, mem });
  } finally {
    globalThis.window = prev.window; globalThis.location = prev.location; globalThis.fetch = prev.fetch; globalThis.document = prev.document;
    if (prev.nav) Object.defineProperty(globalThis, 'navigator', prev.nav);
  }
}
const warrenUp = (win) => win.dispatchEvent(new CustomEvent('dtrh:feel', { detail: { kind: 'phase', state: 'warren' } }));
const wait = (ms) => new Promise((r) => setTimeout(r, ms));

test('?autorun=1 still presses FALL IN once the Warren is up; without it the player stays in the menu', async () => {
  await withHost('?host=web&autorun=1', async ({ win, clicks, dbg }) => {
    warrenUp(win);
    await wait(900);
    assert.deepEqual(clicks, ['fall'], 'FALL IN pressed once, 600 ms after the Warren');
    assert.equal(dbg.state, 'requesting');
  });
  await withHost('?host=web', async ({ win, clicks, dbg }) => {
    warrenUp(win);
    await wait(900);
    assert.deepEqual(clicks, [], 'nothing pressed: Enter VR lands in the menu');
    assert.equal(dbg.state, 'warren');
  });
});

test('the host lends the menu its calls: the tutorial is ahead, a skip lands in the save and tells the guide', async () => {
  const hm = await import('../engine/xr/ui/hostMenu.js');
  await withHost('?host=web', async ({ win, out, dbg, mem }) => {
    let changes = 0;
    const off = hm.onHostMenu(() => { changes++; });
    assert.ok(hm.hostMenu(), 'a provider is lent');
    assert.equal(hm.tutorialOpen(), true);
    assert.equal(dbg.tutorialOpen, true);
    let heard = 0;
    win.addEventListener(TUTORIAL_SKIP_EVENT, () => { heard++; });
    assert.equal(hm.skipTutorial(), true);
    assert.equal(heard, 1, 'the page event the guide listens for');
    assert.ok(changes >= 1, 'the save broadcast told the menu');
    assert.equal(hm.tutorialOpen(), false);
    assert.equal(hm.skipTutorial(), false, 'a second press has nothing to skip');
    assert.equal(heard, 1);
    assert.equal(JSON.parse(mem.get(STORAGE_KEY)).meta.tutorialSkipped, true, 'the save holds it');
    await wait(10);
    const snap = out.filter((m) => m.type === 'meta').at(-1);
    assert.equal(snap.state.tutorialStage, TUTORIAL_DONE, 'the page gets the stage in its next snapshot');
    off();
  });
});

test('a wake-up reload drops ?autorun=1 and keeps every other part of the address', async () => {
  const { reloadUrl } = await import('../webhost/host.js');
  assert.equal(reloadUrl('http://127.0.0.1:8782/dtrh/index.html?host=web&autorun=1&e2e=1'), 'http://127.0.0.1:8782/dtrh/index.html?host=web&e2e=1');
  assert.equal(reloadUrl('https://cclabs.example/dtrh-vr/index.html?host=web'), 'https://cclabs.example/dtrh-vr/index.html?host=web');
  assert.equal(reloadUrl('not a url'), 'not a url');
  await withHost('?host=web&autorun=1', async ({ win, host }) => {
    const replaced = [];
    globalThis.location.replace = (u) => replaced.push(u);
    host.receive({ type: 'exit-done' });
    await wait(400);
    assert.deepEqual(replaced, ['http://127.0.0.1:8782/dtrh/index.html?host=web']);
    void win;
  });
});
