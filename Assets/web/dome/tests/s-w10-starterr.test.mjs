import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { createStartWatch, installStartError, renderStartError, browserOf, factsLine, scrub, errorOf, siteBuild,
  START_ERR, START_LINES } from '../core/startError.js';
import { fakeStorage } from './c-fakes.mjs';

/* Wave 10, lane STARTERR: a failed VR start leaves one record on the 2D page; a healthy session never leaves one.
 * Proven with a fake clock, storage and session; nothing here says what Chrome or SteamVR really reject with. */

const here = dirname(fileURLToPath(import.meta.url));
const web = join(here, '..', '..');

const FACTS = { build: 'kit', browser: 'chrome 153', supported: true, gpu: 'ANGLE (NVIDIA, NVIDIA GeForce RTX 3070 Direct3D11 vs_5_0 ps_5_0, D3D11)' };
function rig(facts = FACTS) {
  const clock = { t: 1000 };
  const storage = fakeStorage();
  const shown = [];
  const w = createStartWatch({ now: () => clock.t, storage, facts: () => facts, onChange: (r) => shown.push(r) });
  return { clock, storage, shown, w };
}
const refusal = () => Object.assign(new Error('The specified session configuration is not supported.'), { name: 'NotSupportedError' });
const session = (features = ['viewer', 'local', 'local-floor']) => ({ enabledFeatures: features });

test('a refused requestSession: the line, the name and message, the facts, kept in storage and read back after a reload', () => {
  const { storage, w, shown } = rig();
  w.press();
  w.startError(refusal(), null);
  const r = w.record();
  assert.equal(r.kind, 'refused');
  assert.equal(r.line, START_LINES.refused);
  assert.deepEqual(r.error, { name: 'NotSupportedError', message: 'The specified session configuration is not supported.' });
  assert.equal(r.facts.supported, true);
  assert.equal(r.facts.features, null);
  assert.match(r.factsLine, /^build kit {2}· {2}chrome 153 {2}· {2}supported yes {2}· {2}features no session {2}· {2}gpu ANGLE \(NVIDIA/);
  assert.equal(shown.at(-1).kind, 'refused');
  assert.ok(storage.getItem(START_ERR.key));
  const again = createStartWatch({ storage, facts: () => FACTS });   // the page's own reload
  assert.deepEqual(again.record(), r);
});

test('a throw while the granted session is set up names the session features', () => {
  const { w } = rig();
  w.press();
  w.startError(Object.assign(new Error("Failed to execute 'createProjectionLayer' on 'XRWebGLBinding'"), { name: 'OperationError' }), session());
  w.ended();   // the kit ends the session after the failure: the end of a failed setup adds nothing
  const r = w.record();
  assert.equal(r.kind, 'setup');
  assert.deepEqual(r.facts.features, ['viewer', 'local', 'local-floor']);
  assert.match(r.factsLine, /features viewer, local, local-floor/);
  assert.equal(r.error.name, 'OperationError');
});

test('a context lost around a start is recorded until the grace after the first frame, never after it', () => {
  const a = rig();
  a.w.press();
  a.w.contextLost();
  assert.equal(a.w.record().kind, 'context');
  assert.equal(a.w.record().line, START_LINES.context);
  const b = rig();
  b.w.press(); b.w.started(session()); b.w.frame();
  b.clock.t += START_ERR.contextGraceMs - 1;
  b.w.contextLost();
  assert.equal(b.w.record().kind, 'context');
  const c = rig();
  c.w.press(); c.w.started(session()); c.w.frame();
  c.clock.t += START_ERR.contextGraceMs + 1;
  c.w.contextLost();
  assert.equal(c.w.record(), null);
});

test('a session that ends before its first frame is recorded, with the features it started with', () => {
  const { w } = rig();
  w.press();
  w.started(session(['viewer', 'local']));
  w.ended();
  const r = w.record();
  assert.equal(r.kind, 'ended');
  assert.equal(r.error, null);
  assert.deepEqual(r.facts.features, ['viewer', 'local']);
});

test('page errors in the first seconds: shown, joined to a later failure, withdrawn by the first frame, ignored late', () => {
  const a = rig();
  a.w.press();
  a.w.pageError(new TypeError('h.createProjectionLayer is not a function'));
  assert.equal(a.w.record().kind, 'page');
  a.w.startError(refusal(), null);
  assert.equal(a.w.record().kind, 'refused');
  assert.deepEqual(a.w.record().also, ['TypeError: h.createProjectionLayer is not a function']);
  a.w.pageError('Uncaught later');
  assert.equal(a.w.record().also.length, 2);

  const b = rig();
  b.w.press();
  b.w.pageError(new Error('boom'));
  b.w.started(session());
  b.w.frame();   // the session drew: it was healthy after all
  assert.equal(b.w.record(), null);
  assert.equal(b.storage.getItem(START_ERR.key), null);

  const c = rig();
  c.w.press();
  c.clock.t += START_ERR.pageWindowMs + 1;
  c.w.pageError(new Error('late'));
  assert.equal(c.w.record(), null);
});

test('nothing is recorded after a healthy session: grip hold, Leave, a system quit or the headset taken off', () => {
  const { w, storage, clock } = rig();
  w.press(); w.started(session()); w.frame();
  for (let i = 0; i < 100; i++) { clock.t += 14; w.frame(); }
  clock.t += 60000;
  w.pageError(new Error('a lane threw mid-session'));
  w.ended();          // any way out: the session drew, so its end is healthy
  w.contextLost();    // a loss on the way out
  w.pageError(new Error('after the end'));
  assert.equal(w.record(), null);
  assert.equal(storage.getItem(START_ERR.key), null);
});

test('a record kept from an earlier failure goes with the next press, or at the latest with a healthy first frame', () => {
  const { storage, w } = rig();
  w.press(); w.startError(refusal(), null);
  const reloaded = createStartWatch({ storage, facts: () => FACTS });
  assert.equal(reloaded.record().kind, 'refused');
  reloaded.press();
  assert.equal(reloaded.record(), null);
  const kept = createStartWatch({ storage: (() => { const s = fakeStorage(); s.setItem(START_ERR.key, storage.getItem(START_ERR.key) || JSON.stringify({ kind: 'refused', line: 'x' })); return s; })(), facts: () => FACTS });
  kept.started(session()); kept.frame();   // no press seen (no attempt): nothing changes until one
  assert.ok(kept.record());
  kept.press(); kept.started(session()); kept.frame();
  assert.equal(kept.record(), null);
});

test('without a press nothing counts: page errors, context loss and an end on the flat page leave nothing', () => {
  const { w } = rig();
  w.pageError(new Error('flat page error'));
  w.contextLost();
  w.ended();
  w.startError(refusal(), null);
  assert.equal(w.record(), null);
});

test('the facts carry no personal data: addresses and their queries are cut from every text', () => {
  const { w } = rig({ build: 'https://cclabs.app/dome-vr/DOME-VR-SYNC.json?x=1', browser: 'chrome 153', supported: true,
    gpu: 'ANGLE (Intel, Intel(R) UHD Graphics 620 Direct3D11 vs_5_0 ps_5_0, D3D11)', email: 'someone@example.com', token: 'abc' });
  w.press();
  w.pageError(new Error('fetch failed https://cclabs.app/api/backroom/m?u=https%3A%2F%2Fi.scrolller.com%2Fa.jpg&token=secret'));
  w.startError(refusal(), { enabledFeatures: ['viewer', 'https://evil.example/?q=1'] });
  const r = w.record();
  assert.deepEqual(Object.keys(r.facts).sort(), ['browser', 'build', 'features', 'gpu', 'supported']);
  const all = JSON.stringify(r);
  for (const bad of ['http', 'token', 'secret', 'scrolller', '@', 'example.com', '?x=', 'cclabs.app']) assert.ok(!all.includes(bad), bad);
  assert.ok(r.also[0].includes('<address>'));
  assert.ok(!/[?=&]/.test(r.factsLine.replace(/\(R\)/g, '')));
});

test('scrub, errorOf and browserOf', () => {
  assert.equal(scrub('a\n  b   c'), 'a b c');
  assert.equal(scrub('x'.repeat(400)).length, START_ERR.maxText);
  assert.deepEqual(errorOf(null), { name: 'Error', message: 'unknown error' });
  assert.deepEqual(errorOf('plain'), { name: 'Error', message: 'plain' });
  assert.deepEqual(errorOf({ name: 'AbortError', message: '' }), { name: 'AbortError', message: 'no message' });
  const chrome = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/153.0.8010.36 Safari/537.36';
  assert.equal(browserOf(chrome), 'chrome 153');
  assert.equal(browserOf(chrome + ' Edg/153.0.1.2'), 'edge 153');
  assert.equal(browserOf('Mozilla/5.0 (X11; Linux x86_64; Quest 3) AppleWebKit/537.36 (KHTML, like Gecko) OculusBrowser/41.2.0.12 SamsungBrowser/4.0 Chrome/138.0 VR Safari/537.36'), 'quest browser 41');
  assert.equal(browserOf('Mozilla/5.0 (Windows NT 10.0; rv:140.0) Gecko/20100101 Firefox/140.0'), 'firefox 140');
  assert.equal(browserOf('', { brands: [{ brand: 'Not A(Brand', version: '8' }, { brand: 'Chromium', version: '153' }] }), 'chromium 153');
  assert.equal(browserOf(''), 'unknown browser');
  assert.equal(factsLine({}), 'build unknown  ·  unknown browser  ·  supported unknown  ·  features no session  ·  gpu unknown');
});

function fakeEl() {
  const parts = { line: { textContent: '' }, raw: { textContent: '' }, facts: { textContent: '' } };
  return { hidden: true, parts, querySelector: (s) => parts[/data-part="(\w+)"/.exec(s)[1]] };
}

test('the block: hidden with no record, else the line, the raw error with what joined it, and the facts', () => {
  const el = fakeEl();
  renderStartError(el, null);
  assert.equal(el.hidden, true);
  const { w } = rig();
  w.press(); w.pageError(new Error('first')); w.startError(refusal(), null);
  renderStartError(el, w.record());
  assert.equal(el.hidden, false);
  assert.equal(el.parts.line.textContent, START_LINES.refused);
  assert.equal(el.parts.raw.textContent, 'NotSupportedError: The specified session configuration is not supported.\nError: first');
  assert.equal(el.parts.facts.textContent, w.record().factsLine);
  renderStartError(el, null);
  assert.equal(el.hidden, true);
});

function target() {
  const ls = {};
  return { addEventListener(n, f) { (ls[n] ||= new Set()).add(f); }, removeEventListener(n, f) { ls[n] && ls[n].delete(f); },
    fire(n, e = {}) { for (const f of [...(ls[n] || [])]) f(e); }, count(n) { return ls[n] ? ls[n].size : 0; } };
}
function fakeXr() {
  const ls = { start: new Set(), end: new Set(), frame: new Set() };
  return { on(n, f) { ls[n].add(f); return () => ls[n].delete(f); }, emit(n, a) { for (const f of [...ls[n]]) f(a); } };
}
function fakeWin(fetchImpl = null) {
  const t = target();
  let now = 0;
  return Object.assign(t, { sessionStorage: fakeStorage(), performance: { now: () => now }, tick(ms) { now += ms; },
    navigator: { userAgent: 'Mozilla/5.0 (Windows NT 10.0) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/153.0.0.0 Safari/537.36' },
    location: { href: 'https://site.invalid/dome-vr/dome/index.html?host=web' }, fetch: fetchImpl });
}
const fakeGl = { getExtension: () => ({ UNMASKED_RENDERER_WEBGL: 37446 }), getParameter: (p) => (p === 37446 ? 'ANGLE (AMD, AMD Radeon RX 6800 Direct3D11)' : null), RENDERER: 7937 };

test('the page glue: a press, the kit hook, the canvas and the window feed one record; a healthy run feeds none', async () => {
  const win = fakeWin(), button = target(), canvas = target(), xr = fakeXr(), el = fakeEl();
  let live = null;
  const g = installStartError({ win, canvas, gl: fakeGl, button, xr, getSession: () => live, supported: true, el });
  button.fire('click');                     // Enter VR with no session: a start press
  g.onStartError(refusal(), null);          // what the kit's toggle() hands over
  assert.equal(el.hidden, false);
  assert.equal(g.watch.record().facts.gpu, 'ANGLE (AMD, AMD Radeon RX 6800 Direct3D11)');
  assert.equal(g.watch.record().facts.build, 'kit');
  assert.equal(g.watch.record().facts.browser, 'chrome 153');

  button.fire('click');                     // a second try, which runs
  assert.equal(el.hidden, true);
  live = session();
  xr.emit('start'); xr.emit('frame', 0.014); xr.emit('frame', 0.014);
  win.tick(60000);
  win.fire('error', { error: new Error('mid-session') });
  canvas.fire('webglcontextlost');
  button.fire('click');                     // Exit VR while the session runs: not a start press
  xr.emit('end');
  live = null;
  assert.equal(g.watch.record(), null);
  assert.equal(el.hidden, true);

  button.fire('click');
  win.fire('unhandledrejection', { reason: new Error('rejected early') });
  assert.equal(g.watch.record().kind, 'page');
  canvas.fire('webglcontextlost');
  assert.equal(g.watch.record().kind, 'context');
  assert.deepEqual(g.watch.record().also, ['Error: rejected early']);
  g.dispose();
  assert.equal(button.count('click') + canvas.count('webglcontextlost') + win.count('error') + win.count('unhandledrejection'), 0);
});

test('on the website the build is the sync stamp beside the page, fetched only once a start has failed', async () => {
  const asked = [];
  const fetchImpl = async (url) => { asked.push(url); return { ok: true, json: async () => ({ sourceCommit: 'c3c5e535227f67dfce91c02263ff6b835e2e926b', syncedAt: '2026-12-07T10:06:50.057Z' }) }; };
  assert.equal(await siteBuild(fetchImpl, 'https://site.invalid/dome-vr/dome/index.html?host=web'), 'c3c5e53522 2026-12-07');
  asked.length = 0;
  const win = fakeWin(fetchImpl), button = target(), xr = fakeXr(), el = fakeEl();
  const g = installStartError({ win, button, xr, getSession: () => null, supported: true, site: true, el });
  assert.equal(asked.length, 0);
  button.fire('click');
  g.onStartError(refusal(), null);
  assert.equal(g.watch.record().facts.build, 'site');
  await new Promise((r) => setTimeout(r, 0));
  await new Promise((r) => setTimeout(r, 0));
  assert.deepEqual(asked, ['/dome-vr/DOME-VR-SYNC.json']);
  assert.equal(g.watch.record().facts.build, 'c3c5e53522 2026-12-07');
  assert.match(el.parts.facts.textContent, /^build c3c5e53522 2026-12-07 /);
  assert.equal(await siteBuild(async () => ({ ok: false }), 'https://site.invalid/dome-vr/dome/index.html'), null);
});

test('the kit hook is additive: called only when a page passes it, and the Descent passes none', () => {
  const s = readFileSync(join(web, 'dtrh', 'engine', 'xr', 'session.js'), 'utf8');
  assert.match(s, /sharp = null, onStartError = null \}\) \{/);
  assert.match(s, /note\(err\);\s*\r?\n(?:\s*\/\/.*\r?\n)*\s*if \(typeof onStartError === 'function'\) \{ try \{ onStartError\(err, session\); \} catch \(_\) \{\} \}\s*\r?\n\s*if \(session\) \{ try \{ await session\.end\(\); \} catch \(_\) \{\} \}/);
  const scene = readFileSync(join(web, 'dtrh', 'engine', 'scene.js'), 'utf8');
  assert.ok(!scene.includes('onStartError'));
  const boot = readFileSync(join(web, 'dome', 'core', 'boot.js'), 'utf8');
  assert.match(boot, /onStartError: \(err, s\) => \{ if \(startErr\) startErr\.onStartError\(err, s\); \}/);
  assert.match(boot, /startError\(\) \{ return startErr \? startErr\.watch\.record\(\) : null; \}/);
  const html = readFileSync(join(web, 'dome', 'index.html'), 'utf8');
  assert.match(html, /<div id="start-error" hidden><div data-part="line"><\/div><div data-part="hint" hidden><\/div><div data-part="raw"><\/div><div data-part="facts"><\/div><\/div>/);
  assert.match(html, /#start-error \{[^}]*user-select: text/);
});
