/* ============================================================================
 * dome/core/startError.js - a failed VR start shows on the 2D entry page
 * (wave 10, lane STARTERR).
 *
 * A tester on desktop Chrome with SteamVR saw the start fail and nothing on the
 * page said why: a failed start only wrote window.__dtrhVR.lastError. From here
 * a failed start leaves one record, shown in index.html's #start-error block (a
 * short plain line, the raw error text, a facts line for a screenshot), kept in
 * sessionStorage so it survives the page's own reload, and returned by
 * window.__dome.boot.startError().
 *
 * What counts, from a start press (Enter VR while no session runs):
 *   refused   requestSession rejected (the kit's onStartError with no session)
 *   setup     a throw while the granted session was set up (onStartError with the session)
 *   context   webglcontextlost on the dome canvas from the press until CONTEXT_GRACE after the first frame
 *   ended     the session started and ended before its first frame
 *   page      an uncaught error or unhandled rejection within PAGE_WINDOW of the press, before the first frame;
 *             withdrawn when the first frame comes (the session proved healthy), joined to any other record
 * Never after a healthy session: a press clears the last record, the first frame clears what a healthy start must
 * not leave (page errors, a record kept from an earlier page), and after the grace nothing is recorded until the next
 * press, so a grip hold, a Leave, a system quit or a headset taken off leave nothing.
 *
 * The facts are numbers and names only: the build (the site's sync stamp, or "kit"), a short browser name and major
 * version, the isSessionSupported answer, the session's enabledFeatures, the GPU string. Addresses are cut from every
 * text kept, so nothing carries a URL or its query.
 *
 * Lane PCVR (2026-12-10): the record also says which start step failed (the kit's err.xrStep: asking for the
 * session, asking for a tracking space, making the headset view), what the kit's fallbacks met (err.xrAlso, joined to
 * the raw text), the XR hints the page can read (record.runtime: whether the browser has the WebXR Layers API, whether
 * the WebGL context is XR compatible, the controllers' first profile names, the blend mode), all on the facts line, and
 * one plain line on what to try (record.hint, the block's data-part="hint"), worded for a PC or a standalone headset.
 * ==========================================================================*/

import { standaloneBrowser } from '../../dtrh/engine/xr/start.js';

export const START_ERR = Object.freeze({
  key: 'dome:startError',
  pageWindowMs: 10000,   // page errors count this long after the press (and only before the first frame)
  contextGraceMs: 5000,  // a context loss counts until this long after the first frame
  maxText: 300,
  maxAlso: 4,
});

/**
 * three r169's own end handler throws this after a setSession that failed before its frame loop had a session (its
 * animation's context is still null when the kit ends the session). It follows every failed setup and says nothing
 * about why, so it is left out of the record. Seen in the emulator run with every layer refused (lane PCVR).
 */
export const THREE_TEARDOWN = /reading 'cancelAnimationFrame'/;

/** The start steps in plain words (the kit's err.xrStep). */
export const START_STEPS = Object.freeze({
  request: 'asking for the session',
  space: 'asking for a tracking space',
  layer: 'making the headset view',
});

/** What to try, by kind (and step for a setup), on a PC and on a standalone headset. One line each, plain. */
export const START_HINTS = Object.freeze({
  pc: Object.freeze({
    refused: 'Make SteamVR the current OpenXR runtime (SteamVR Settings, OpenXR), restart the browser and press Enter VR again.',
    space: 'Restart SteamVR, wait for the headset to show the SteamVR home, then press Enter VR again.',
    layer: 'Close other VR apps, lower the render resolution in SteamVR Settings, Video, then press Enter VR again.',
    setup: 'Restart SteamVR, then press Enter VR again.',
    context: 'On a PC with two graphics chips, set the browser to High performance in Windows Settings, Display, Graphics, then reload this page.',
    ended: 'Restart SteamVR, then press Enter VR again.',
    page: 'Reload this page and press Enter VR again.',
  }),
  headset: Object.freeze({
    refused: 'Close the browser tab, open this page again and press Enter VR.',
    page: 'Reload this page and press Enter VR again.',
  }),
});

/** The hint for a record: the PC table on a PC browser, else the headset's (its page line by default). Pure. */
export function hintFor(kind, step = null, browserUa = '') {
  if (standaloneBrowser(browserUa)) return START_HINTS.headset[kind] || START_HINTS.headset.page;
  const pc = START_HINTS.pc;
  if (kind === 'setup' && (step === 'space' || step === 'layer')) return pc[step];
  return pc[kind] || pc.page;
}

/** What the page can read of the XR runtime at a failure: numbers, yes/no and profile names only. */
export function runtimeOf({ win = null, gl = null, session = null, step = null } = {}) {
  const out = { step: step && START_STEPS[step] ? step : null, layersApi: null, xrContext: null, controllers: null, blend: null };
  try {
    const B = win && win.XRWebGLBinding;
    out.layersApi = typeof B === 'function' ? !!(B.prototype && typeof B.prototype.createProjectionLayer === 'function') : false;
  } catch (e) { out.layersApi = null; }
  try { const a = gl && gl.getContextAttributes ? gl.getContextAttributes() : null; if (a) out.xrContext = a.xrCompatible === true; } catch (e) { /* lost */ }
  try {
    if (session && session.inputSources) {
      const names = [];
      for (const s of session.inputSources) { const p = s && s.profiles && s.profiles[0]; if (p) names.push(scrub(p, 40)); }
      out.controllers = names.slice(0, 2);
    }
  } catch (e) { out.controllers = null; }
  try { if (session && session.environmentBlendMode) out.blend = scrub(session.environmentBlendMode, 20); } catch (e) { /* none */ }
  return out;
}

const yn = (v) => (v === true ? 'yes' : v === false ? 'no' : 'unknown');
/** The runtime half of the facts line, or '' with nothing known. Pure. */
export function runtimeLine(r) {
  if (!r) return '';
  const parts = [];
  if (r.step) parts.push(`failed ${START_STEPS[r.step] || r.step}`);
  parts.push(`layers api ${yn(r.layersApi)}`, `xr context ${yn(r.xrContext)}`);
  if (Array.isArray(r.controllers)) parts.push(`controllers ${r.controllers.length ? r.controllers.join(', ') : 'none'}`);
  if (r.blend) parts.push(`blend ${r.blend}`);
  return parts.join('  ·  ');
}

/** The plain line for each kind (lowercase, like the page's note). */
export const START_LINES = Object.freeze({
  refused: 'vr did not start: the browser refused the session',
  setup: 'vr did not start: the session could not be set up',
  context: 'vr did not start: the graphics context was lost',
  ended: 'vr did not start: the session ended before its first frame',
  page: 'vr did not start: the page hit an error',
});

const URL_RE = /\b(?:https?|wss?|blob|data|file):[^\s'")<>]*/gi;

/** A text with every address cut out, trimmed to max. Pure. */
export function scrub(text, max = START_ERR.maxText) {
  let s = String(text == null ? '' : text).replace(URL_RE, '<address>').replace(/\s+/g, ' ').trim();
  if (s.length > max) s = s.slice(0, max - 3) + '...';
  return s;
}

/** { name, message } of anything thrown or rejected, scrubbed. Pure. */
export function errorOf(err) {
  if (err == null) return { name: 'Error', message: 'unknown error' };
  if (typeof err === 'string') return { name: 'Error', message: scrub(err) || 'unknown error' };
  let name = '', message = '';
  try { name = err.name ? String(err.name) : ''; } catch (e) { name = ''; }
  try { message = err.message != null ? String(err.message) : ''; } catch (e) { message = ''; }
  if (!name && !message) { try { message = String(err); } catch (e) { message = 'unknown error'; } }
  return { name: scrub(name || 'Error', 60), message: scrub(message) || 'no message' };
}

/** "Name: message". Pure. */
export const errorText = (e) => (e ? `${e.name}: ${e.message}` : '');

/** A short browser name and major version from the user agent (and userAgentData when there). Pure. */
export function browserOf(ua = '', uaData = null) {
  const s = String(ua || '');
  const pick = [
    [/OculusBrowser\/(\d+)/, 'quest browser'],
    [/Edg\/(\d+)/, 'edge'],
    [/OPR\/(\d+)/, 'opera'],
    [/Firefox\/(\d+)/, 'firefox'],
    [/Chrome\/(\d+)/, 'chrome'],
    [/Version\/(\d+)[^\s]* .*Safari\//, 'safari'],
  ];
  for (const [re, name] of pick) {
    const m = re.exec(s);
    if (m) return `${name} ${m[1]}`;
  }
  try {
    const b = uaData && Array.isArray(uaData.brands) ? uaData.brands.find((x) => x && !/not.?a.?brand/i.test(x.brand || '')) : null;
    if (b) return scrub(`${String(b.brand).toLowerCase()} ${b.version}`, 40);
  } catch (e) { /* none */ }
  return 'unknown browser';
}

/** The session's enabledFeatures as a list, or null when it has none to tell. Pure. */
export function featuresOf(session) {
  try {
    const f = session && session.enabledFeatures;
    if (!f || typeof f.length !== 'number') return null;
    return Array.from(f, (x) => scrub(x, 40)).slice(0, 12);
  } catch (e) { return null; }
}

/** The GPU string from WEBGL_debug_renderer_info, else the plain RENDERER, else null. */
export function gpuOf(gl) {
  if (!gl || typeof gl.getParameter !== 'function') return null;
  try {
    const ext = gl.getExtension && gl.getExtension('WEBGL_debug_renderer_info');
    const v = ext ? gl.getParameter(ext.UNMASKED_RENDERER_WEBGL) : gl.getParameter(gl.RENDERER);
    return v ? scrub(v, 140) : null;
  } catch (e) { return null; }
}

/** The facts line a screenshot needs. Pure. */
export function factsLine(f) {
  const x = f || {};
  const sup = x.supported === true ? 'yes' : (x.supported === false ? 'no' : 'unknown');
  const feats = Array.isArray(x.features) ? (x.features.length ? x.features.join(', ') : 'none') : 'no session';
  return [`build ${x.build || 'unknown'}`, x.browser || 'unknown browser', `supported ${sup}`,
    `features ${feats}`, `gpu ${x.gpu || 'unknown'}`].join('  ·  ');
}

/**
 * createStartWatch({ now, storage, facts, onChange }) -> the watch.
 *   now()      ms clock
 *   storage    a sessionStorage-like object (getItem, setItem, removeItem), or null
 *   facts()    { build, browser, supported, gpu } at the time of a record (features come from the session)
 *   onChange(record|null) each time the shown record changes
 *   runtime(session, step) lane PCVR: the XR hints at the time of a record (runtimeOf), or null
 * Calls: press(), startError(err, session), started(session), frame(), ended(), contextLost(), pageError(err),
 * record(), setBuild(text). Every call is safe at any time.
 */
export function createStartWatch({ now = () => Date.now(), storage = null, facts = () => ({}), onChange = () => {}, runtime = () => null } = {}) {
  let rec = load();
  let origin = rec ? 'earlier' : null;   // where the record came from: 'earlier' (stored), 'this' (this attempt)
  let at = null;                            // the attempt: { press, started, framedAt, session, features }

  function load() {
    try {
      const raw = storage && storage.getItem(START_ERR.key);
      const o = raw ? JSON.parse(raw) : null;
      return o && typeof o === 'object' && o.kind && START_LINES[o.kind] ? o : null;
    } catch (e) { return null; }
  }
  function save() {
    try {
      if (!storage) return;
      if (rec) storage.setItem(START_ERR.key, JSON.stringify(rec)); else storage.removeItem(START_ERR.key);
    } catch (e) { /* storage blocked: shown for this page only */ }
  }
  function tell() { try { onChange(rec); } catch (e) { /* ignore */ } }
  function set(kind, err, session) {
    const e = err ? errorOf(err) : null;
    let f = {};
    try { f = Object.assign({}, facts() || {}); } catch (x) { f = {}; }
    const features = featuresOf(session) || (at ? at.features : null);
    const facts1 = { build: f.build ? scrub(f.build, 40) : null, browser: f.browser ? scrub(f.browser, 40) : null,
      supported: f.supported === true ? true : (f.supported === false ? false : null), features: features || null,
      gpu: f.gpu ? scrub(f.gpu, 140) : null };
    const also = [];
    if (rec && origin === 'this') {   // what was seen before this record joins it
      if (rec.error) also.push(errorText(rec.error));
      for (const a of rec.also || []) also.push(a);
    }
    // lane PCVR: the step the kit was on and what its fallbacks met, the runtime hints, and what to try
    let step = null, rt = null;
    try { step = err && typeof err === 'object' && typeof err.xrStep === 'string' && START_STEPS[err.xrStep] ? err.xrStep : null; } catch (x) { step = null; }
    try { if (err && Array.isArray(err.xrAlso)) for (const a of err.xrAlso) also.push(scrub(a)); } catch (x) { /* none */ }
    try { rt = runtime(session, step) || null; } catch (x) { rt = null; }
    if (rt && step && !rt.step) rt.step = step;
    rec = { kind, line: START_LINES[kind], error: e, also: also.slice(0, START_ERR.maxAlso), facts: facts1,
      factsLine: '', afterPressMs: at ? Math.max(0, Math.round(now() - at.press)) : null,
      step, runtime: rt, hint: hintFor(kind, step, facts1.browser || '') };
    rec.factsLine = fullFacts(rec);
    origin = 'this';
    save(); tell();
  }
  function clear() {
    if (!rec) return;
    rec = null; origin = null;
    save(); tell();
  }
  function armedForPage() { return !!at && at.framedAt == null && now() - at.press <= START_ERR.pageWindowMs; }
  function armedForContext() { return !!at && (at.framedAt == null || now() - at.framedAt <= START_ERR.contextGraceMs); }
  /** A failure owns the record over page errors; a second failure of the same attempt only joins it. */
  function failure(kind, err, session) {
    if (!at) return;
    if (rec && origin === 'this' && rec.kind !== 'page') {
      if (err) { rec.also = [...(rec.also || []), errorText(errorOf(err))].slice(0, START_ERR.maxAlso); save(); tell(); }
      return;
    }
    set(kind, err, session);
  }

  return {
    press() { at = { press: now(), started: false, framedAt: null, features: null }; clear(); },
    startError(err, session) { failure(session ? 'setup' : 'refused', err, session); },
    started(session) {
      if (!at) return;
      at.started = true;
      at.features = featuresOf(session);
    },
    frame() {
      if (!at || at.framedAt != null) return;
      at.framedAt = now();
      if (rec && (origin === 'earlier' || rec.kind === 'page')) clear();
    },
    ended() {
      if (!at) return;
      // only a session that started and never drew; a healthy end, or the end a failed setup causes, adds nothing
      if (at.started && at.framedAt == null) failure('ended', null, null);
    },
    contextLost() { if (armedForContext()) failure('context', null, null); },
    pageError(err) {
      if (!armedForPage()) return;
      if (rec && origin === 'this' && rec.kind !== 'page' && THREE_TEARDOWN.test(errorOf(err).message)) return;
      if (rec && origin === 'this') {
        rec.also = [...(rec.also || []), errorText(errorOf(err))].slice(0, START_ERR.maxAlso);
        save(); tell();
        return;
      }
      set('page', err, null);
    },
    /** The record now (a copy), or null. */
    record() { return rec ? JSON.parse(JSON.stringify(rec)) : null; },
    /** The build, once known (the site's stamp arrives after the record). */
    setBuild(text) {
      if (!rec || !text) return;
      rec.facts.build = scrub(text, 40);
      rec.factsLine = fullFacts(rec);
      save(); tell();
    },
  };
}

/** The whole facts line of a record: the facts, then the runtime half when there is one. Pure. */
export function fullFacts(rec) {
  const a = factsLine(rec && rec.facts), b = runtimeLine(rec && rec.runtime);
  return b ? `${a}  ·  ${b}` : a;
}

/** Fill the #start-error block: hidden with no record, else the line, what to try, the raw error and the facts. */
export function renderStartError(el, rec) {
  if (!el) return;
  const part = (name) => (el.querySelector ? el.querySelector(`[data-part="${name}"]`) : null);
  if (!rec) { el.hidden = true; return; }
  const raw = [rec.error ? errorText(rec.error) : 'no error text', ...(rec.also || [])].join('\n');
  const line = part('line'), err = part('raw'), facts = part('facts');
  if (line) line.textContent = rec.line;
  const hint = part('hint');
  if (hint) { hint.textContent = rec.hint || ''; hint.hidden = !rec.hint; }
  if (err) err.textContent = raw;
  if (facts) facts.textContent = rec.factsLine;
  el.hidden = false;
}

/** The site's sync stamp (/dome-vr/DOME-VR-SYNC.json beside the page's folder): "c3c5e53522 2026-12-07". */
export async function siteBuild(fetchImpl, href) {
  try {
    const url = new URL('../DOME-VR-SYNC.json', href).pathname;
    const r = await fetchImpl(url, { cache: 'no-store' });
    if (!r || !r.ok) return null;
    const j = await r.json();
    const c = j && typeof j.sourceCommit === 'string' ? j.sourceCommit.slice(0, 10) : '';
    const d = j && typeof j.syncedAt === 'string' ? j.syncedAt.slice(0, 10) : '';
    return c ? `${c}${d ? ' ' + d : ''}` : null;
  } catch (e) { return null; }
}

/**
 * The page glue (core/boot.js): the watch on the real window, canvas and session events.
 * { win, canvas, gl, button, xr, getSession, supported, site, el, onRecord } -> { watch, onStartError, dispose }
 * onRecord(record|null) hears each change (lane PCVR: the house's frame log sends a failed start home).
 */
export function installStartError({ win = (typeof window !== 'undefined' ? window : null), canvas = null, gl = null,
  button = null, xr = null, getSession = () => null, supported = null, site = false, el = null, onRecord = null } = {}) {
  let storage = null;
  try { storage = win && win.sessionStorage ? win.sessionStorage : null; } catch (e) { storage = null; }
  const nav = win && win.navigator ? win.navigator : {};
  const gpu = gpuOf(gl);   // read now: a lost context answers nothing
  const browser = browserOf(nav.userAgent, nav.userAgentData);
  let build = site ? null : 'kit';
  const watch = createStartWatch({
    now: () => (win && win.performance ? win.performance.now() : Date.now()),
    storage,
    facts: () => ({ build: build || 'site', browser, supported, gpu }),
    runtime: (session, step) => runtimeOf({ win, gl, session, step }),
    onChange: (rec) => {
      renderStartError(el, rec);
      try { if (typeof onRecord === 'function') onRecord(rec); } catch (e) { /* ignore */ }
      if (rec && site && !build && win && typeof win.fetch === 'function') {
        siteBuild(win.fetch.bind(win), win.location.href).then((b) => { if (b) { build = b; watch.setBuild(b); } });
      }
    },
  });
  renderStartError(el, watch.record());   // a record kept from before the page's reload
  const offs = [];
  const on = (t, name, fn) => { if (t && t.addEventListener) { t.addEventListener(name, fn); offs.push(() => t.removeEventListener(name, fn)); } };
  // a start press: Enter VR while no session runs (the kit's own click listener came first, so a press that ends a
  // session still sees that session here)
  on(button, 'click', () => { if (!getSession()) watch.press(); });
  on(canvas, 'webglcontextlost', () => watch.contextLost());
  on(win, 'error', (e) => watch.pageError(e && (e.error || e.message)));
  on(win, 'unhandledrejection', (e) => watch.pageError(e && e.reason));
  if (xr && typeof xr.on === 'function') {
    offs.push(xr.on('start', () => watch.started(getSession())));
    offs.push(xr.on('frame', () => watch.frame()));
    offs.push(xr.on('end', () => watch.ended()));
  }
  return {
    watch,
    onStartError: (err, session) => watch.startError(err, session),
    dispose() { for (const off of offs) { try { off(); } catch (e) { /* ignore */ } } },
  };
}
