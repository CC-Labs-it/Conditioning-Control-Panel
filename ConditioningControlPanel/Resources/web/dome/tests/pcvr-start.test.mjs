import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { createStartWatch, installStartError, renderStartError, runtimeOf, runtimeLine, hintFor, fullFacts,
  START_HINTS, START_STEPS, START_LINES } from '../core/startError.js';
import { createFrameLog, tearFlags } from '../house/framelog.js';
import { fakeStorage } from './c-fakes.mjs';

/* Lane PCVR (2026-12-10): a failed VR start on the flat page now names the start step, what the kit's fallbacks met,
 * the XR hints the page can read, and one line on what to try; the house's frame log sends the record home; the dome
 * asks for the headset before it makes the renderer and, with one offered, makes the context XR compatible. Proven with
 * fakes; nothing here says what SteamVR or Chrome really answer. */

const here = dirname(fileURLToPath(import.meta.url));
const web = join(here, '..', '..');
const code = (s) => s.replace(/\/\*[\s\S]*?\*\//g, '').replace(/\/\/[^\n]*/g, '');
const PC = 'chrome 153', QUEST = 'quest browser 41';
const FACTS = { build: 'kit', browser: PC, supported: true, gpu: 'ANGLE (NVIDIA, NVIDIA GeForce RTX 3070 Direct3D11 vs_5_0 ps_5_0, D3D11)' };
const named = (name, message, extra = {}) => Object.assign(new Error(message), { name }, extra);

function rig(facts = FACTS, rt = null) {
  const w = createStartWatch({ now: () => 1000, storage: fakeStorage(), facts: () => facts,
    runtime: rt || ((session, step) => ({ step, layersApi: true, xrContext: true, controllers: session ? ['oculus-touch-v3'] : null, blend: session ? 'opaque' : null })) });
  return w;
}

test('a layer step failure: the step, the fallbacks\' errors joined to the raw text, the runtime hints and what to try', () => {
  const w = rig();
  w.press();
  const err = named('OperationError', "Failed to execute 'createProjectionLayer' on 'XRWebGLBinding'", {
    xrStep: 'layer', xrAlso: ['layer base 1.2: InvalidStateError: refused', 'layer base 1: InvalidStateError: refused'] });
  w.startError(err, { enabledFeatures: ['viewer', 'local'] });
  const r = w.record();
  assert.equal(r.kind, 'setup');
  assert.equal(r.step, 'layer');
  assert.deepEqual(r.also, ['layer base 1.2: InvalidStateError: refused', 'layer base 1: InvalidStateError: refused']);
  assert.equal(r.hint, START_HINTS.pc.layer);
  assert.match(r.factsLine, /gpu ANGLE \(NVIDIA[^·]*·  failed making the headset view  ·  layers api yes  ·  xr context yes  ·  controllers oculus-touch-v3  ·  blend opaque$/);
  assert.deepEqual(Object.keys(r.facts).sort(), ['browser', 'build', 'features', 'gpu', 'supported'], 'the facts keep their shape; the hints sit beside them');
});

test('a refusal at requestSession on a PC: the OpenXR runtime hint; on the headset: its own line', () => {
  const w = rig();
  w.press();
  w.startError(named('NotSupportedError', 'The specified session configuration is not supported.', { xrStep: 'request' }), null);
  const r = w.record();
  assert.equal(r.kind, 'refused');
  assert.equal(r.step, 'request');
  assert.equal(r.hint, START_HINTS.pc.refused);
  assert.match(r.factsLine, /failed asking for the session  ·  layers api yes  ·  xr context yes$/, 'no session: no controllers, no blend');
  const q = rig({ ...FACTS, browser: QUEST });
  q.press();
  q.startError(named('NotSupportedError', 'no', { xrStep: 'request' }), null);
  assert.equal(q.record().hint, START_HINTS.headset.refused);
});

test('the hints: one per kind and setup step on a PC, plain words, no em-dash or exclamation mark, the headset falls back to its page line', () => {
  assert.equal(hintFor('setup', 'space', PC), START_HINTS.pc.space);
  assert.equal(hintFor('setup', 'layer', PC), START_HINTS.pc.layer);
  assert.equal(hintFor('setup', null, PC), START_HINTS.pc.setup);
  assert.equal(hintFor('context', null, PC), START_HINTS.pc.context);
  assert.equal(hintFor('ended', null, PC), START_HINTS.pc.ended);
  assert.equal(hintFor('page', null, PC), START_HINTS.pc.page);
  assert.equal(hintFor('nonsense', null, PC), START_HINTS.pc.page);
  assert.equal(hintFor('context', null, QUEST), START_HINTS.headset.page);
  for (const table of Object.values(START_HINTS)) for (const line of Object.values(table)) {
    assert.ok(!/[–—!]/.test(line), line);
    assert.ok(/\.$/.test(line), line);
    assert.ok(line.length <= 140, line);
  }
  for (const k of Object.keys(START_LINES)) assert.ok(hintFor(k, null, PC));
  assert.deepEqual(Object.keys(START_STEPS), ['request', 'space', 'layer']);
});

test('runtimeOf reads what the page can: the Layers API, an XR compatible context, the controllers\' first profiles, the blend mode', () => {
  class XRWebGLBinding { createProjectionLayer() {} }
  const win = { XRWebGLBinding };
  const gl = { getContextAttributes: () => ({ xrCompatible: true }) };
  const session = { inputSources: [{ profiles: ['oculus-touch-v3', 'generic-trigger'] }, { profiles: ['oculus-touch-v3'] }, { profiles: [] }], environmentBlendMode: 'opaque' };
  assert.deepEqual(runtimeOf({ win, gl, session, step: 'layer' }),
    { step: 'layer', layersApi: true, xrContext: true, controllers: ['oculus-touch-v3', 'oculus-touch-v3'], blend: 'opaque' });
  assert.deepEqual(runtimeOf({ win: {}, gl: { getContextAttributes: () => ({}) } }),
    { step: null, layersApi: false, xrContext: false, controllers: null, blend: null });
  assert.equal(runtimeOf({ win: { XRWebGLBinding: function () {} } }).layersApi, false, 'a binding with no projection layer is no Layers API');
  assert.equal(runtimeOf({ gl: { getContextAttributes: () => { throw new Error('lost'); } } }).xrContext, null);
  assert.equal(runtimeOf({ step: 'bogus' }).step, null);
  assert.equal(runtimeLine(null), '');
  assert.equal(runtimeLine({ layersApi: null, xrContext: false, controllers: [] }), 'layers api unknown  ·  xr context no  ·  controllers none');
  const viaUrl = runtimeOf({ session: { inputSources: [{ profiles: ['https://evil.example/?q=1'] }] } });
  assert.ok(!JSON.stringify(viaUrl).includes('evil'), 'a profile that is an address is cut');
});

test('the block shows the hint under the line; a record from before this lane (no hint) leaves the hint hidden', () => {
  const parts = { line: { textContent: '' }, hint: { textContent: '', hidden: true }, raw: { textContent: '' }, facts: { textContent: '' } };
  const el = { hidden: true, querySelector: (s) => parts[/data-part="(\w+)"/.exec(s)[1]] };
  const w = rig();
  w.press();
  w.startError(named('OperationError', 'x', { xrStep: 'layer' }), {});
  renderStartError(el, w.record());
  assert.equal(el.hidden, false);
  assert.equal(parts.hint.hidden, false);
  assert.equal(parts.hint.textContent, START_HINTS.pc.layer);
  renderStartError(el, { kind: 'refused', line: START_LINES.refused, error: null, also: [], factsLine: 'f' });
  assert.equal(parts.hint.hidden, true);
  assert.equal(fullFacts({ facts: {}, runtime: null }), 'build unknown  ·  unknown browser  ·  supported unknown  ·  features no session  ·  gpu unknown');
});

test('the page glue reads the hints from the real window and context, and tells onRecord each change', () => {
  const ls = {};
  const target = () => ({ addEventListener(n, f) { (ls[n] ||= new Set()).add(f); }, removeEventListener(n, f) { ls[n] && ls[n].delete(f); } });
  class XRWebGLBinding { createProjectionLayer() {} }
  const win = Object.assign(target(), { sessionStorage: fakeStorage(), performance: { now: () => 5 }, XRWebGLBinding,
    navigator: { userAgent: 'Mozilla/5.0 (Windows NT 10.0) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/153.0.0.0 Safari/537.36' } });
  const gl = { getExtension: () => null, getParameter: () => 'ANGLE', RENDERER: 1, getContextAttributes: () => ({ xrCompatible: true }) };
  const button = target();
  const told = [];
  const g = installStartError({ win, gl, button, getSession: () => null, supported: true, onRecord: (r) => told.push(r ? r.kind : null) });
  for (const f of ls.click) f();
  g.onStartError(named('NotSupportedError', 'refused', { xrStep: 'request' }), null);
  const r = g.watch.record();
  assert.equal(r.runtime.layersApi, true);
  assert.equal(r.runtime.xrContext, true);
  assert.equal(r.hint, START_HINTS.pc.refused);
  assert.deepEqual(told, ['refused']);
  for (const f of ls.click) f();
  assert.deepEqual(told, ['refused', null]);
  g.dispose();
});

test('the frame log sends a failed start home as its own line at once; never on the website or without ?frames=1', async () => {
  const sent = [];
  const post = async (body) => { sent.push(JSON.parse(body)); return 204; };
  const boot = { turnState: () => ({ yaw: 0 }), xrInfo: () => ({}), framesDrain: () => ({}), frameTag() {}, gpuTimer: () => false };
  const rec = { kind: 'setup', step: 'layer', error: { name: 'OperationError', message: "Failed to execute 'createProjectionLayer' on 'XRWebGLBinding'." },
    also: ['layer base 1.2: InvalidStateError: refused'], factsLine: 'build kit', hint: START_HINTS.pc.layer, line: START_LINES.setup, afterPressMs: 812,
    facts: { browser: 'chrome 153', supported: true, gpu: 'ANGLE (NVIDIA, NVIDIA GeForce RTX 3070 Direct3D11 vs_5_0 ps_5_0, D3D11)' },
    runtime: { step: 'layer', layersApi: true, xrContext: true, controllers: ['oculus-touch-v3'], blend: 'opaque' } };
  const on = createFrameLog({ flags: tearFlags('?frames=1&t=pc1'), boot, state: () => ({}), post });
  on.startError(rec);
  await new Promise((r) => setTimeout(r, 0));
  assert.equal(sent.length, 1);
  // labels only: the kit server keeps numbers, true/false and 32 plain characters with no dot and no colon
  assert.deepEqual(sent[0], { v: 1, t: 'pc1', seq: 0, kind: 'start-error', start: { kind: 'setup', step: 'layer', name: 'OperationError',
    message: 'Failed to execute createProjecti', browser: 'chrome 153', supported: true, layersApi: true, xrContext: true,
    controllers: ['oculus-touch-v3'], blend: 'opaque', gpu: 'ANGLE NVIDIA NVIDIA GeForce RTX', also: ['layer base 1 2 InvalidStateError'], afterPressMs: 812 } });
  const walk = (v) => (typeof v === 'string' ? assert.match(v, /^[A-Za-z0-9 _/|+-]{0,32}$/) : v && typeof v === 'object' ? Object.values(v).forEach(walk) : null);
  walk(sent[0]);
  createFrameLog({ flags: tearFlags('?frames=1', { site: true }), boot, state: () => ({}), post }).startError(rec);
  createFrameLog({ flags: tearFlags(''), boot, state: () => ({}), post }).startError(rec);
  on.startError(null);
  await new Promise((r) => setTimeout(r, 0));
  assert.equal(sent.length, 1);
  const house = readFileSync(join(web, 'dome', 'house', 'main.js'), 'utf8');
  assert.match(house, /b\.onStartRecord\(\(rec\) => \{ if \(rec\) flog\.startError\(rec\); \}\)/);
});

test('boot asks for the headset before it makes the renderer, and makes the context XR compatible only with one offered', () => {
  const c = code(readFileSync(join(web, 'dome', 'core', 'boot.js'), 'utf8'));
  const probe = c.indexOf('await session.probeHeadset()'), ctx = c.indexOf('xrContext(canvas, offered);'), rend = c.indexOf('new THREE.WebGLRenderer(');
  assert.ok(probe > 0 && probe < ctx && ctx < rend, 'probe, then the context, then the renderer');
  assert.equal((c.match(/probeHeadset\(/g) || []).length, 1);
  assert.match(c, /onRecord: \(rec\) => \{ for \(const fn of recordFns\)/);
  assert.match(c, /start: startPath\(dbg && dbg\.xrStart, renderer\.getContext\(\)\)/);
  // the attributes three r169 asks for with this renderer's options (alpha true at the context, antialias, high
  // performance), so three gets this same context back and its own alpha handling is unchanged
  assert.match(c, /XR_CONTEXT = Object\.freeze\(\{ alpha: true, depth: true, stencil: false, antialias: true, premultipliedAlpha: true,\s*preserveDrawingBuffer: false, powerPreference: 'high-performance', failIfMajorPerformanceCaveat: false, xrCompatible: true \}\)/);
  assert.match(c, /new THREE\.WebGLRenderer\(\{ canvas, antialias: true, alpha: false, powerPreference: 'high-performance' \}\)/);
});

test('the three pages carry the hint part in their error block', () => {
  for (const rel of ['index.html', 'house/index.html', 'cut/index.html']) {
    const html = readFileSync(join(web, 'dome', rel), 'utf8');
    assert.match(html, /<div data-part="line"><\/div><div data-part="hint" hidden><\/div><div data-part="raw"><\/div>/, rel);
    assert.match(html, /#start-error \[data-part="hint"\]\[hidden\] \{ display: none; \}/, rel);
    assert.match(html, /#start-error \[data-part="raw"\] \{[^}]*white-space: pre-wrap/, rel);
  }
});

test('three\'s own teardown error after a failed setup is left out; a real page error still joins', () => {
  const w = rig();
  w.press();
  w.startError(named('OperationError', 'refused', { xrStep: 'layer' }), {});
  w.pageError(new TypeError("Cannot read properties of null (reading 'cancelAnimationFrame')"));
  assert.deepEqual(w.record().also, []);
  w.pageError(new Error('a lane threw'));
  assert.deepEqual(w.record().also, ['Error: a lane threw']);
  const p = rig();
  p.press();
  p.pageError(new TypeError("Cannot read properties of null (reading 'cancelAnimationFrame')"));
  assert.equal(p.record().kind, 'page', 'alone, before any failure, it is still shown');
});
