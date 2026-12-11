/* ============================================================================
 * webhost/config.js - where the browser stand-in finds its mounts and sources.
 *
 * The stand-in host (webhost/host.js) was written against the kit server on
 * the owner's PC (C:/wt-vr-kit/dtrh/serve-dtrh.mjs), which answers at the
 * server ROOT: the ccp.* mounts at /__art/, /__media/, /__content/,
 * /__spirals/, /__mod/, the recorded stingers at /__sfx/, the info record at
 * /__kit/dtrh-info.json, the manifest at /__media/manifest.json and the
 * Scrolller pass-through at /__remote/<encoded url>. Those stay the DEFAULT,
 * so the kit keeps working exactly as before with no config at all.
 *
 * A production host (the website's copy at /dtrh-vr/) says something else by
 * setting one global before the game's modules run, from a classic <script>
 * above boot.js:
 *
 *   window.__dtrhWebHostConfig = {
 *     mountBase: '/dtrh-vr',                 // the ccp.* mounts live under it: /dtrh-vr/__art/ ...
 *     sfxBase:   '/dtrh-vr/__sfx/',          // the recorded stingers
 *     info:      () => ({ content: false }), // the info record, in place of fetching it
 *     manifest:  () => Promise<manifest>,    // the manifest, in place of fetching it
 *     remote:    (url) => same-origin path,  // the pass-through for one Scrolller url
 *     onManifest: (fn) => unsubscribe,       // optional: a later manifest (fn(manifest))
 *   };
 *
 * Every value is checked here and a bad one falls back to the kit's, field by
 * field, so a typo can never send a request off the page's own origin. The
 * pass-through is checked per url in remoteMedia.js (a same-origin path or the
 * entry is dropped). Only ever imported by webhost/*, which exists only in web
 * mode, so the desktop app never runs a line of it.
 * ==========================================================================*/

export const CONFIG_GLOBAL = '__dtrhWebHostConfig';

/** The kit server's paths: the default, and the fallback for any bad field. */
export const KIT_DEFAULTS = Object.freeze({
  mountBase: '',
  sfxBase: '/__sfx/',
  infoUrl: '/__kit/dtrh-info.json',
  manifestUrl: '/__media/manifest.json',
  remotePrefix: '/__remote/',
});

/** An absolute path on this origin: one leading slash, never two, no backslash, no dot segment, plain characters
 *  (percent escapes allowed, as the kit's /__remote/<encoded url> needs them). */
const PATH_RE = /^\/(?!\/)[A-Za-z0-9._~%\-/]*$/;
export function isSameOriginPath(p) {
  if (typeof p !== 'string' || !PATH_RE.test(p)) return false;
  return !p.split('/').some((seg) => seg === '.' || seg === '..');
}

/** A mount base is '' (the root) or a same-origin path with no trailing slash and no escapes. */
function cleanBase(v) {
  if (v === '') return '';
  if (!isSameOriginPath(v) || v.includes('%')) return null;
  const s = v.replace(/\/+$/, '');
  return s === '' ? '' : s;
}

/** The kit's pass-through: /__remote/<encoded url>, one path segment. */
export function kitRemote(url) {
  return KIT_DEFAULTS.remotePrefix + encodeURIComponent(String(url));
}

/** A same-origin request target: a path (isSameOriginPath) with an optional query string. */
export function isSameOriginTarget(u) {
  if (typeof u !== 'string') return false;
  const q = u.indexOf('?');
  const path = q < 0 ? u : u.slice(0, q);
  if (!isSameOriginPath(path)) return false;
  return q < 0 || !/[\s#\\]/.test(u.slice(q));
}

/**
 * The resolved config: { mode: 'kit'|'site', mountBase, sfxBase, info(), manifest(), remote(url), onManifest(fn) }.
 * `raw` is the production host's object (window.__dtrhWebHostConfig by default); absent = the kit.
 * info() and manifest() never reject: they resolve to the record, or null.
 */
export function resolveConfig(raw, { fetchJson } = {}) {
  const o = raw && typeof raw === 'object' ? raw : null;
  const base = o ? cleanBase(o.mountBase) : null;
  const mountBase = base === null ? KIT_DEFAULTS.mountBase : base;
  const sfxBase = o && isSameOriginPath(o.sfxBase) && !o.sfxBase.includes('%') && o.sfxBase.endsWith('/') ? o.sfxBase : KIT_DEFAULTS.sfxBase;
  const get = typeof fetchJson === 'function' ? fetchJson : () => Promise.resolve(null);
  const call = (fn, fallbackUrl) => async () => {
    if (o && typeof fn === 'function') {
      try { const v = await fn(); return v && typeof v === 'object' ? v : null; } catch (e) { return null; }
    }
    return get(fallbackUrl);
  };
  const remote = o && typeof o.remote === 'function'
    ? (url) => { try { const p = o.remote(url); return isSameOriginTarget(p) ? p : null; } catch (e) { return null; } }
    : kitRemote;
  const onManifest = o && typeof o.onManifest === 'function'
    ? (fn) => { try { const off = o.onManifest(fn); return typeof off === 'function' ? off : () => {}; } catch (e) { return () => {}; } }
    : () => () => {};
  return {
    mode: o ? 'site' : 'kit',
    mountBase,
    sfxBase,
    info: call(o && o.info, KIT_DEFAULTS.infoUrl),
    manifest: call(o && o.manifest, KIT_DEFAULTS.manifestUrl),
    remote,
    onManifest,
  };
}

/** The config this page runs with: the global a production host set, else the kit's. */
export function webhostConfig(opts) {
  let raw = null;
  try { raw = (typeof window !== 'undefined' && window[CONFIG_GLOBAL]) || null; } catch (e) { raw = null; }
  return resolveConfig(raw, opts);
}
