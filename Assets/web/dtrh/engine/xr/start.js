/* ============================================================================
 * start.js - the headset session's setup after requestSession, with a fallback
 * for each part a PC runtime has been seen to refuse (lane PCVR, 2026-12-10).
 *
 * A tester on desktop Chrome with SteamVR saw the start fail; the trace and the
 * ranked causes are in C:/wt-vr-kit/dome/research/PCVR-START-1208.md. This
 * module covers the ones the page can do something about, without knowing which
 * one hit:
 *
 *   space   the reference space: the one asked for, then the next in
 *           local-floor -> local -> viewer, each asked once before three
 *           asks for it (three's own ask comes after it has made the layer, so a
 *           refusal there could not be retried). 'viewer' follows the head
 *           (the world turns with it), so it is a last resort that at least
 *           shows a picture, and the facts say when it was taken.
 *   layer   three r169 takes the WebXR Layers path (XRWebGLBinding
 *           .createProjectionLayer) whenever session.renderState.layers exists,
 *           which desktop Chrome has from 147. On a PC browser the plain
 *           XRWebGLLayer path is taken from the start (the path desktop Chrome
 *           ran for years); on a standalone headset browser (the Quest's) the
 *           Layers path stays first, and a throw there falls back to
 *           XRWebGLLayer within the same session. ?xrlayer=layers|base forces
 *           one for a test.
 *   scale   a layer refused at the page's framebuffer scale (1.2 in the dome) is
 *           asked again at 1.0.
 *
 * A retry runs only when three threw before it made any layer (its base layer
 * is still null), so the flat page's size and pixel ratio it keeps for the end
 * of the session are never taken from a half set-up session. Everything tried is
 * told back: { space, layer, scale, tries: ['layer projection 1.2: OperationError ...'] }.
 * A start that fails throws the first error (the one the first choice met), with
 * err.xrStep ('space' | 'layer') and err.xrAlso (what the fallbacks met).
 *
 * Pure but for the session and renderer handed in: node tests drive it with stubs.
 * ==========================================================================*/

export const START = Object.freeze({
  spaces: Object.freeze(['local-floor', 'local', 'viewer']),
  baseScale: 1,   // the framebuffer scale a refused layer is asked again at
  maxText: 160,
});

/** A standalone headset's own browser (Quest, Pico, Wolvic, an Android phone), where the Layers path is the tested one. */
export function standaloneBrowser(ua = '') {
  return /OculusBrowser|Quest|Pico|Wolvic|Android|Mobile VR/i.test(String(ua || ''));
}

/** 'layers' or 'base': the knob wins (?xrlayer=layers|base), else Layers on a standalone headset browser, base on a PC. */
export function layerMode(ua = '', knob = null) {
  if (knob === 'layers' || knob === 'base') return knob;
  return standaloneBrowser(ua) ? 'layers' : 'base';
}

/** The reference spaces to ask, the wanted one first: local-floor -> local -> viewer from where it sits in that list. */
export function spaceChain(want = 'local') {
  const i = START.spaces.indexOf(want);
  if (i >= 0) return START.spaces.slice(i);
  return want ? [want, 'viewer'] : START.spaces.slice();
}

/** The layer tries, in order: [{ layers, scale }]. Layers first only in 'layers' mode; the base scale last when lower. */
export function layerPlan(mode = 'base', scale = 1) {
  const s = Number.isFinite(Number(scale)) && Number(scale) > 0 ? Number(scale) : 1;
  const out = [];
  if (mode === 'layers') out.push({ layers: true, scale: s });
  out.push({ layers: false, scale: s });
  if (s > START.baseScale) out.push({ layers: false, scale: START.baseScale });
  return out;
}

const textOf = (err) => {
  let name = 'Error', msg = '';
  try { name = err && err.name ? String(err.name) : 'Error'; } catch (e) { /* none */ }
  try { msg = err && err.message != null ? String(err.message) : String(err); } catch (e) { msg = ''; }
  return `${name}: ${msg}`.replace(/\s+/g, ' ').slice(0, START.maxText);
};
const tag = (err, step, also) => {
  try { if (err && typeof err === 'object') { err.xrStep = step; err.xrAlso = also; } } catch (e) { /* frozen: told without */ }
  return err;
};

/**
 * Make three read no Layers API on this session (session.renderState.layers undefined), so its setSession takes the
 * XRWebGLLayer path. Returns an undo, or null when it could not be done. Tried on the render state itself first (three
 * reads it once, from the state that is current while it sets up), then through a getter on the session.
 */
export function hideLayers(session) {
  if (!session) return null;
  let rs = null;
  try { rs = session.renderState; } catch (e) { rs = null; }
  if (!rs || rs.layers === undefined) return () => {};
  try {
    Object.defineProperty(rs, 'layers', { value: undefined, configurable: true, enumerable: false, writable: true });
    if (session.renderState.layers === undefined) return () => { try { delete rs.layers; } catch (e) { /* ignore */ } };
    try { delete rs.layers; } catch (e) { /* ignore */ }
  } catch (e) { /* a sealed state: the session's getter below */ }
  try {
    let get = null;
    for (let p = Object.getPrototypeOf(session); p && !get; p = Object.getPrototypeOf(p)) {
      const d = Object.getOwnPropertyDescriptor(p, 'renderState');
      if (d && typeof d.get === 'function') get = d.get;
    }
    if (!get) return null;
    Object.defineProperty(session, 'renderState', { configurable: true, get() {
      const real = get.call(session);
      return new Proxy(real, { get(t, k) { if (k === 'layers') return undefined; const v = Reflect.get(t, k, t); return typeof v === 'function' ? v.bind(t) : v; } });
    } });
    if (session.renderState.layers === undefined) return () => { try { delete session.renderState; } catch (e) { /* ignore */ } };
    try { delete session.renderState; } catch (e) { /* ignore */ }
  } catch (e) { /* not possible here */ }
  return null;
}

/** Ask each space in the chain until one is granted: { type, tries }; throws the first refusal when none is. */
export async function pickSpace(session, chain) {
  const tries = [];
  if (!session || typeof session.requestReferenceSpace !== 'function') return { type: chain[0], tries };   // nothing to ask: three asks
  let first = null;
  for (const type of chain) {
    try {
      await session.requestReferenceSpace(type);
      return { type, tries };
    } catch (err) {
      if (!first) first = err;
      tries.push(`space ${type}: ${textOf(err)}`);
    }
  }
  throw tag(first || new Error('no reference space'), 'space', tries.slice(1));
}

/**
 * setUpSession({ renderer, session, want, scale, mode, onStep }) -> { space, layer, scale, tries }
 *   renderer   three's WebGLRenderer (renderer.xr: setReferenceSpaceType, setFramebufferScaleFactor, setSession,
 *              getBaseLayer)
 *   want       the reference space the page is built for ('local' in the dome and the Descent)
 *   scale      the framebuffer scale the page asks for (and has already set on renderer.xr)
 *   mode       'layers' | 'base' (layerMode)
 *   onStep     told 'space', then 'layer', as each part starts
 */
export async function setUpSession({ renderer, session, want = 'local', scale = 1, mode = 'base', onStep = () => {} } = {}) {
  const x = renderer.xr;
  let ended = false;
  const onEnd = () => { ended = true; };
  try { session.addEventListener('end', onEnd); } catch (e) { /* none */ }
  try {
    try { onStep('space'); } catch (e) { /* ignore */ }
    const sp = await pickSpace(session, spaceChain(want));
    x.setReferenceSpaceType(sp.type);
    const tries = sp.tries.slice();
    try { onStep('layer'); } catch (e) { /* ignore */ }
    const plan = layerPlan(mode, scale);
    let first = null;
    for (const a of plan) {
      if (ended) break;
      const undo = a.layers ? () => {} : hideLayers(session);
      if (a.scale !== scale && typeof x.setFramebufferScaleFactor === 'function') x.setFramebufferScaleFactor(a.scale);   // the page set its own
      try {
        await x.setSession(session);
        const base = typeof x.getBaseLayer === 'function' ? x.getBaseLayer() : null;
        const layer = base && base.textureWidth != null ? 'projection' : 'base';
        return { space: sp.type, layer, scale: a.scale, tries, hidden: !a.layers ? !!undo : null };
      } catch (err) {
        if (!first) first = err;
        tries.push(`layer ${a.layers ? 'projection' : 'base'} ${a.scale}: ${textOf(err)}`);
        const made = typeof x.getBaseLayer === 'function' ? x.getBaseLayer() : null;
        if (made) break;   // three got past the layer: a retry would set the page up twice
      } finally {
        if (undo) undo();
      }
    }
    const firstLayer = tries.findIndex((t) => t.startsWith('layer '));
    throw tag(first || new Error('the session ended while it was set up'), 'layer', tries.filter((_, i) => i !== firstLayer));
  } finally {
    try { session.removeEventListener('end', onEnd); } catch (e) { /* none */ }
  }
}
