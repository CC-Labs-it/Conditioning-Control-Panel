import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';
import { setUpSession, hideLayers, layerMode, layerPlan, spaceChain, standaloneBrowser, pickSpace, START } from '../engine/xr/start.js';

/* Lane PCVR (2026-12-10): the start after requestSession falls back where a PC runtime has been seen to refuse
 * (C:/wt-vr-kit/dome/research/PCVR-START-1208.md, causes 2 and 3 and the reference space). Proven with stub sessions
 * that throw where the causes say, and a stand-in for three r169's WebXRManager.setSession that follows the vendored
 * three's own order (pinned below by a scan of the vendored file, so the stand-in cannot drift from it). Nothing here
 * says what SteamVR or desktop Chrome really do; the headless emulator run and the owner's PC run are the rest. */

const here = path.dirname(fileURLToPath(import.meta.url));
const threePath = path.join(here, '..', '..', 'vendor', 'three', 'three.module.min.js');
registerHooks({ resolve(spec, ctx, next) { return spec === 'three' ? next(pathToFileURL(threePath).href, ctx) : next(spec, ctx); } });

const PC_CHROME = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/153.0.0.0 Safari/537.36';
const QUEST = 'Mozilla/5.0 (X11; Linux x86_64; Quest 3) AppleWebKit/537.36 (KHTML, like Gecko) OculusBrowser/41.2.0.12 SamsungBrowser/4.0 Chrome/138.0 VR Safari/537.36';
const named = (name, message) => Object.assign(new Error(message), { name });
// the kit sets the page's scale (setSharp) before it hands the session over, as here
const setUp = (o) => { o.renderer.xr.setFramebufferScaleFactor(o.scale); return setUpSession(o); };

// ---- stubs ------------------------------------------------------------------------------------------------------
// A render state whose `layers` is a prototype getter, as on a platform object: an array when the browser has the
// WebXR Layers API, undefined without it. A new state object after updateRenderState, as the browser hands out.
class RenderState {
  constructor(layersApi, base = null, layers = null) { this._api = layersApi; this.baseLayer = base; this._layers = layers; }
  get layers() { return this._api ? (this._layers || []) : undefined; }
}
class Session {
  constructor({ layersApi = true, refuseSpaces = [], freezeState = false } = {}) {
    this.layersApi = layersApi; this.refuseSpaces = refuseSpaces; this.freezeState = freezeState;
    this._state = new RenderState(layersApi);
    if (freezeState) Object.freeze(this._state);
    this.asked = []; this.ended = false; this.ls = {};
  }
  get renderState() { return this._state; }
  updateRenderState(o) { const s = new RenderState(this.layersApi, o.baseLayer || null, o.layers || null); this._state = this.freezeState ? Object.freeze(s) : s; }
  async requestReferenceSpace(type) {
    this.asked.push(type);
    if (this.refuseSpaces.includes(type)) throw named('NotSupportedError', `The ${type} reference space is not supported.`);
    return { type };
  }
  addEventListener(n, f) { (this.ls[n] ||= new Set()).add(f); }
  removeEventListener(n, f) { if (this.ls[n]) this.ls[n].delete(f); }
  end() { this.ended = true; for (const f of [...(this.ls.end || [])]) f(); return Promise.resolve(); }
}
// What the runtime makes or refuses. XRWebGLLayer refuses scales over maxBaseScale; the projection layer throws `proj`.
function runtime({ proj = null, maxBaseScale = Infinity, baseThrows = null } = {}) {
  const made = [];
  class XRWebGLLayer {
    constructor(session, gl, opts) {
      if (baseThrows) throw baseThrows;
      if (opts.framebufferScaleFactor > maxBaseScale) throw named('OperationError', 'Failed to construct XRWebGLLayer: the framebuffer could not be made at this size.');
      this.framebufferWidth = Math.round(2064 * opts.framebufferScaleFactor); this.scale = opts.framebufferScaleFactor;
      made.push(['base', opts.framebufferScaleFactor]);
    }
  }
  class XRWebGLBinding {
    constructor(session, gl) { this.session = session; }
    createProjectionLayer(opts) {
      if (proj === 'missing') throw new TypeError('h.createProjectionLayer is not a function');
      if (proj) throw proj;
      made.push(['projection', opts.scaleFactor]);
      return { textureWidth: Math.round(2064 * opts.scaleFactor), scale: opts.scaleFactor };
    }
  }
  return { XRWebGLLayer, XRWebGLBinding, made };
}
// three r169's WebXRManager, the parts setSession runs, in its order (vendored file ~422087..423680): save the flat
// size, add listeners, makeXRCompatible unless the context is, pick the layer by renderState.layers === undefined,
// updateRenderState, pixel ratio 1, then requestReferenceSpace(type) and 'sessionstart'.
function fakeRenderer(rt, { xrCompatible = false, failAfterLayer = null } = {}) {
  const r = { pixelRatio: 2, saved: [], compat: 0, setSessions: 0, started: 0 };
  let session = null, base = null, proj = null, scale = 1, type = 'local-floor';
  r.xr = {
    setReferenceSpaceType(t) { type = t; },
    setFramebufferScaleFactor(s) { scale = s; },
    getBaseLayer() { return proj || base; },
    getSession() { return session; },
    get type() { return type; },
    async setSession(s) {
      r.setSessions++;
      session = s;
      if (!xrCompatible) { r.compat++; await Promise.resolve(); }
      r.saved.push(r.pixelRatio);
      if (s.renderState.layers === undefined) {
        base = new rt.XRWebGLLayer(s, {}, { framebufferScaleFactor: scale });
        s.updateRenderState({ baseLayer: base });
      } else {
        const b = new rt.XRWebGLBinding(s, {});
        proj = b.createProjectionLayer({ scaleFactor: scale });
        s.updateRenderState({ layers: [proj] });
      }
      r.pixelRatio = 1;
      if (failAfterLayer) throw failAfterLayer;
      await s.requestReferenceSpace(type);
      r.started++;
    },
  };
  return r;
}

// ---- the choices ------------------------------------------------------------------------------------------------
test('a PC browser takes the XRWebGLLayer path; a standalone headset browser keeps the Layers path first; the knob wins', () => {
  assert.equal(standaloneBrowser(PC_CHROME), false);
  assert.equal(standaloneBrowser(QUEST), true);
  assert.equal(standaloneBrowser('Mozilla/5.0 (Linux; Android 14; Pixel 8) Chrome/138.0 Mobile Safari/537.36'), true);
  assert.equal(layerMode(PC_CHROME), 'base');
  assert.equal(layerMode(PC_CHROME + ' Edg/153.0.0.0'), 'base');
  assert.equal(layerMode(QUEST), 'layers');
  assert.equal(layerMode(PC_CHROME, 'layers'), 'layers');
  assert.equal(layerMode(QUEST, 'base'), 'base');
  assert.equal(layerMode(QUEST, 'nonsense'), 'layers');
  assert.equal(layerMode(''), 'base');
});

test('the plans: spaces local-floor -> local -> viewer from the wanted one; layers, then base, then base at 1.0', () => {
  assert.deepEqual(spaceChain('local-floor'), ['local-floor', 'local', 'viewer']);
  assert.deepEqual(spaceChain('local'), ['local', 'viewer']);
  assert.deepEqual(spaceChain('viewer'), ['viewer']);
  assert.deepEqual(spaceChain('bounded-floor'), ['bounded-floor', 'viewer']);
  assert.deepEqual(layerPlan('layers', 1.2), [{ layers: true, scale: 1.2 }, { layers: false, scale: 1.2 }, { layers: false, scale: 1 }]);
  assert.deepEqual(layerPlan('base', 1.2), [{ layers: false, scale: 1.2 }, { layers: false, scale: 1 }]);
  assert.deepEqual(layerPlan('base', 0.85), [{ layers: false, scale: 0.85 }], 'already under 1.0: nothing lower is tried');
  assert.deepEqual(layerPlan('layers', 1), [{ layers: true, scale: 1 }, { layers: false, scale: 1 }]);
  assert.deepEqual(layerPlan('base', 'x'), [{ layers: false, scale: 1 }]);
  assert.equal(START.baseScale, 1);
});

// ---- cause 2: the Layers path on a PC ---------------------------------------------------------------------------
test('cause 2 on a PC: the browser has the Layers API and its projection layer would fail; the XRWebGLLayer path is taken at once', async () => {
  const rt = runtime({ proj: named('OperationError', "Failed to execute 'createProjectionLayer' on 'XRWebGLBinding'") });
  const r = fakeRenderer(rt), s = new Session({ layersApi: true });
  const got = await setUp({ renderer: r, session: s, want: 'local', scale: 1.2, mode: layerMode(PC_CHROME) });
  assert.deepEqual(rt.made, [['base', 1.2]]);
  assert.equal(got.layer, 'base');
  assert.equal(got.scale, 1.2);
  assert.equal(got.space, 'local');
  assert.deepEqual(got.tries, []);
  assert.equal(r.setSessions, 1);
  assert.equal(r.started, 1);
  assert.ok(Array.isArray(s.renderState.layers), 'the session\'s own render state answers as the browser does again');
});

test('cause 2 on a standalone headset: a projection layer that throws falls back to XRWebGLLayer in the same session', async () => {
  for (const proj of [named('OperationError', 'The compositor could not make the layer.'), named('NotSupportedError', 'Unsupported depth format.'), 'missing']) {
    const rt = runtime({ proj });
    const r = fakeRenderer(rt), s = new Session({ layersApi: true });
    const got = await setUp({ renderer: r, session: s, scale: 1.2, mode: layerMode(QUEST) });
    assert.deepEqual(rt.made, [['base', 1.2]], String(proj));
    assert.equal(got.layer, 'base');
    assert.equal(got.tries.length, 1);
    assert.match(got.tries[0], /^layer projection 1\.2: (OperationError|NotSupportedError|TypeError): /);
    assert.deepEqual(r.saved, [2, 2], 'the flat pixel ratio three keeps for the end of the session is the page\'s both times');
    assert.equal(s.ended, false);
  }
});

test('a standalone headset whose projection layer works keeps it (the Quest path is unchanged)', async () => {
  const rt = runtime();
  const r = fakeRenderer(rt), s = new Session({ layersApi: true });
  const got = await setUp({ renderer: r, session: s, scale: 1.2, mode: layerMode(QUEST) });
  assert.deepEqual(rt.made, [['projection', 1.2]]);
  assert.equal(got.layer, 'projection');
  assert.equal(r.setSessions, 1);
});

test('a browser without the Layers API takes the XRWebGLLayer path in either mode, untouched', async () => {
  for (const mode of ['base', 'layers']) {
    const rt = runtime();
    const r = fakeRenderer(rt), s = new Session({ layersApi: false });
    const got = await setUp({ renderer: r, session: s, scale: 1.2, mode });
    assert.deepEqual(rt.made, [['base', 1.2]]);
    assert.equal(got.layer, 'base');
  }
});

// ---- the framebuffer scale ----------------------------------------------------------------------------------------
test('a layer refused at the page\'s scale is asked again at 1.0', async () => {
  const rt = runtime({ maxBaseScale: 1 });
  const r = fakeRenderer(rt), s = new Session({ layersApi: true });
  const got = await setUp({ renderer: r, session: s, scale: 1.2, mode: 'base' });
  assert.deepEqual(rt.made, [['base', 1]]);
  assert.equal(got.scale, 1);
  assert.equal(got.tries.length, 1);
  assert.match(got.tries[0], /^layer base 1\.2: OperationError/);
});

test('every layer refused: the first error is thrown, tagged with the step, with what the fallbacks met', async () => {
  const rt = runtime({ proj: named('OperationError', 'projection refused'), baseThrows: named('InvalidStateError', 'base refused') });
  const r = fakeRenderer(rt), s = new Session({ layersApi: true });
  await assert.rejects(setUp({ renderer: r, session: s, scale: 1.2, mode: 'layers' }), (err) => {
    assert.equal(err.name, 'OperationError');
    assert.equal(err.xrStep, 'layer');
    assert.equal(err.xrAlso.length, 2);
    assert.match(err.xrAlso[0], /^layer base 1\.2: InvalidStateError: base refused/);
    assert.match(err.xrAlso[1], /^layer base 1: InvalidStateError: base refused/);
    return true;
  });
  assert.equal(r.setSessions, 3);
});

test('a throw after three made the layer is never retried: the page would be set up twice', async () => {
  const rt = runtime();
  const r = fakeRenderer(rt, { failAfterLayer: named('InvalidStateError', 'after the layer') }), s = new Session({ layersApi: true });
  await assert.rejects(setUp({ renderer: r, session: s, scale: 1.2, mode: 'layers' }), /after the layer/);
  assert.equal(r.setSessions, 1);
});

test('a session the runtime ends while it is set up is not tried again', async () => {
  const rt = runtime({ proj: named('OperationError', 'gone') });
  const r = fakeRenderer(rt), s = new Session({ layersApi: true });
  const orig = r.xr.setSession;
  r.xr.setSession = async (x) => { try { return await orig(x); } finally { x.end(); } };
  await assert.rejects(setUp({ renderer: r, session: s, scale: 1.2, mode: 'layers' }), (err) => err.xrStep === 'layer');
  assert.equal(r.setSessions, 1);
});

// ---- cause 3: the context made XR compatible up front --------------------------------------------------------------
test('cause 3: with an XR compatible context three never calls makeXRCompatible at Enter VR', async () => {
  const a = fakeRenderer(runtime(), { xrCompatible: true });
  await setUp({ renderer: a, session: new Session(), scale: 1, mode: 'base' });
  assert.equal(a.compat, 0);
  const b = fakeRenderer(runtime(), { xrCompatible: false });
  await setUp({ renderer: b, session: new Session(), scale: 1, mode: 'base' });
  assert.equal(b.compat, 1);
});

// ---- the reference space ----------------------------------------------------------------------------------------
test('the reference space: local refused gives viewer; local-floor refused gives local; each asked before three asks', async () => {
  const r = fakeRenderer(runtime()), s = new Session({ refuseSpaces: ['local'] });
  const got = await setUp({ renderer: r, session: s, want: 'local', scale: 1, mode: 'base' });
  assert.equal(got.space, 'viewer');
  assert.equal(r.xr.type, 'viewer');
  assert.deepEqual(s.asked, ['local', 'viewer', 'viewer'], 'two asks of ours, then three\'s own of the granted one');
  assert.match(got.tries[0], /^space local: NotSupportedError/);
  const s2 = new Session({ refuseSpaces: ['local-floor'] });
  const got2 = await setUp({ renderer: fakeRenderer(runtime()), session: s2, want: 'local-floor', scale: 1, mode: 'base' });
  assert.equal(got2.space, 'local');
  const s3 = new Session({ refuseSpaces: ['local', 'viewer'] });
  const steps = [];
  await assert.rejects(setUp({ renderer: fakeRenderer(runtime()), session: s3, want: 'local', scale: 1, mode: 'base', onStep: (x) => steps.push(x) }), (err) => {
    assert.equal(err.xrStep, 'space');
    assert.match(err.message, /local reference space/);
    assert.equal(err.xrAlso.length, 1);
    return true;
  });
  assert.deepEqual(steps, ['space']);
  await assert.rejects(pickSpace(new Session({ refuseSpaces: ['viewer'] }), ['viewer']), (e) => e.xrStep === 'space');
});

// ---- hiding the Layers API from three ----------------------------------------------------------------------------
test('hideLayers: on the render state itself, through the session when the state is sealed, undone after', () => {
  const s = new Session({ layersApi: true });
  const undo = hideLayers(s);
  assert.equal(s.renderState.layers, undefined);
  undo();
  assert.deepEqual(s.renderState.layers, []);

  const f = new Session({ layersApi: true, freezeState: true });
  const undo2 = hideLayers(f);
  assert.equal(typeof undo2, 'function');
  assert.equal(f.renderState.layers, undefined);
  assert.equal(f.renderState.baseLayer, null, 'every other field reads through');
  undo2();
  assert.deepEqual(f.renderState.layers, []);
  assert.ok(!Object.prototype.hasOwnProperty.call(f, 'renderState'));

  const none = new Session({ layersApi: false });
  assert.equal(typeof hideLayers(none), 'function');
  assert.equal(hideLayers(null), null);
});

test('a sealed render state on a PC still reaches the XRWebGLLayer path', async () => {
  const rt = runtime({ proj: named('OperationError', 'never asked') });
  const r = fakeRenderer(rt), s = new Session({ layersApi: true, freezeState: true });
  const got = await setUp({ renderer: r, session: s, scale: 1.2, mode: 'base' });
  assert.equal(got.layer, 'base');
  assert.deepEqual(rt.made, [['base', 1.2]]);
});

// ---- what the stand-in rests on, and the kit's wiring --------------------------------------------------------------
test('the shared three r186.1 still decides as the stand-in does', () => {
  const s = fs.readFileSync(threePath, 'utf8');
  assert.ok(s.includes('!0!==g.xrCompatible&&await t.makeXRCompatible()'), 'makeXRCompatible only without an XR compatible context');
  assert.ok(s.includes('if(m&&void 0!==r.renderState.layers&&"createProjectionLayer"in XRWebGLBinding.prototype){'), 'the layer path respects renderState.layers === undefined');
  assert.ok(s.includes('f=new XRWebGLLayer(r,t,n),r.updateRenderState({baseLayer:f})'));
  assert.ok(s.includes('d=this.getBinding(),u=d.createProjectionLayer(s)'));
  assert.ok(s.includes('i=await r.requestReferenceSpace(o)'), 'three asks the reference space after it made the layer');
  assert.ok(s.includes('this.getBaseLayer=function(){return null!==u?u:f}'));
  assert.ok(s.includes('null!==f&&(e.setRenderTargetFramebuffer(S,f.framebuffer)'), 'the frame loop draws to the base layer whenever one exists');
});

test('the kit: toggle() sets the session up through start.js and tags the failed step; ?xrlayer= is a knob', async () => {
  const src = fs.readFileSync(path.join(here, '..', 'engine', 'xr', 'session.js'), 'utf8');
  assert.match(src, /import \{ setUpSession, layerMode \} from '\.\/start\.js';/);
  assert.match(src, /await setUpSession\(\{ renderer, session, want: 'local', scale,/);
  assert.match(src, /mode: layerMode\(navigator\.userAgent, knobs && knobs\.layer\)/);
  assert.match(src, /if \(err && typeof err === 'object' && !err\.xrStep\) err\.xrStep = step;/);
  assert.ok(!/renderer\.xr\.setSession\(session\)/.test(src), 'three\'s setSession is only called from start.js');
  const S = await import('../engine/xr/session.js');
  assert.equal(S.readKnobs('?xrlayer=layers').layer, 'layers');
  assert.equal(S.readKnobs('?xrlayer=base').layer, 'base');
  assert.equal(S.readKnobs('?xrlayer=x').layer, null);
  assert.equal(S.readKnobs('').layer, null);
});

test('the page\'s own scale is not set again; a session stub without requestReferenceSpace leaves the space to three', async () => {
  const calls = [];
  const rt = runtime({ maxBaseScale: 1 });
  const r = fakeRenderer(rt);
  const set0 = r.xr.setFramebufferScaleFactor;
  r.xr.setFramebufferScaleFactor = (v) => { calls.push(v); set0(v); };
  r.xr.setFramebufferScaleFactor(1.2);
  await setUpSession({ renderer: r, session: new Session(), scale: 1.2, mode: 'base' });
  assert.deepEqual(calls, [1.2, 1], 'the page set 1.2 once; only the fallback scale is set here');
  assert.deepEqual(await pickSpace({}, ['local', 'viewer']), { type: 'local', tries: [] });
});
