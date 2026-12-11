/* host/localLibrary.js - "My files": the player's own pictures and clips in place of Scrolller (tester #7, 2026-10-28).
 *
 * The files never leave the device. Each one becomes a blob: object url in this page (nothing is uploaded, nothing
 * goes over the host bridge or the room), and every url is revoked when the pick is replaced, the source changes or
 * the page lets go of it. Only the CHOICE is remembered (MEDIA_SOURCE_KEY); the files are picked again after a reload.
 * While My files is on the race's Scrolller switch is off, so the host fetches nothing from Scrolller.
 *
 * The library has the Scrolller feed's shape (host/scrolllerFeed.js), so the same display-only world screens
 * (render/webMediaScreens.js) and the flash-burst stills take it unchanged; `credit` is '' (no Scrolller label).
 */
import { MAX_FEED_ROWS, isVideo, displayVideo } from './scrolllerFeed.js';
import { DEVICE } from '../render/deviceClass.js';

export const MEDIA_SOURCE_KEY = 'glassroad.mediaSource.v1';
/** At most this many files are shown from one pick, the same cap as a Scrolller feed. */
export const MAX_LIBRARY_FILES = MAX_FEED_ROWS;
export const SOURCES = Object.freeze(['scrolller', 'files', 'off']);
const LABELS = Object.freeze({ scrolller: 'Scrolller', files: 'My files', off: 'Off' });
export const sourceLabel = (mode) => LABELS[mode] || LABELS.off;
/** The Options button steps Scrolller, My files, Off, then round again. */
export const nextSource = (mode) => SOURCES[(SOURCES.indexOf(mode) + 1) % SOURCES.length] || 'scrolller';
/** Where the pictures come from: the local choice wins, else the race's stored Scrolller switch. */
export const sourceMode = ({ files = false, consent = false } = {}) => files ? 'files' : consent ? 'scrolller' : 'off';

const store = () => { try { return globalThis.localStorage || null; } catch { return null; } };
export function loadFilesChoice(storage = store()) {
  try { return storage?.getItem(MEDIA_SOURCE_KEY) === 'files'; } catch { return false; }
}
export function saveFilesChoice(on, storage = store()) {
  try { if (on) storage?.setItem(MEDIA_SOURCE_KEY, 'files'); else storage?.removeItem(MEDIA_SOURCE_KEY); } catch { /* private mode */ }
}

const kindOf = (f) => /^image\//.test(f?.type || '') ? 'image' : /^video\//.test(f?.type || '') ? 'video' : '';
const hasDotSegment = (p) => String(p || '').split(/[\\/]/).some((s) => s.startsWith('.'));
/** The files a pick may use: pictures and clips only, deduped by name + size, at most `max`. A bigger pick is
 *  sampled at random (`rng`) so a folder of hundreds still shows a mix, never only its first files. */
export function pickFiles(list, { max = MAX_LIBRARY_FILES, rng = Math.random } = {}) {
  const seen = new Set(), ok = [];
  for (const f of Array.from(list || [])) {
    if (f?.name?.startsWith('.') || hasDotSegment(f?.webkitRelativePath)) continue;
    const key = (f?.name || '') + ':' + (f?.size || 0);
    if (!kindOf(f) || !(f.size > 0) || seen.has(key)) continue;
    seen.add(key); ok.push(f);
  }
  for (let i = ok.length - 1; i > 0 && ok.length > max; i--) {
    const j = Math.floor(rng() * (i + 1)); [ok[i], ok[j]] = [ok[j], ok[i]];
  }
  return ok.slice(0, Math.max(0, max));
}

/** DESKTOP LIBRARY (`caps.ownMedia.library`): the host's `own-media { v:1, rows:[{ url, kind }] }` answer to
 *  `own-media-list`, the app's own ticked pictures and clips served from its media origin. Only rows on exactly that
 *  one host origin pass (no credentials, no svg), deduped on the whole url, at most `max`, sampled at random like a
 *  big pick. Nothing is requested or sent here; a host without the cap never answers, so the web and phone are unchanged. */
export function libraryOrigin(origin, pageOrigin = globalThis.location?.origin) {
  if (/^https:\/\/[a-z0-9.-]+$/.test(origin || '')) return origin;
  return origin === pageOrigin && /^http:\/\/127\.0\.0\.1:[0-9]+$/.test(origin || '') ? origin : '';
}
const validRowUrl = (raw, origin) => {
  try {
    const u = new URL(raw);
    return u.origin === origin && !u.username && !u.password && !/\.svg($|[?#])/i.test(u.href) ? u.href : '';
  } catch { return ''; }
};
export function libraryRows(msg, origin, { max = MAX_LIBRARY_FILES, rng = Math.random, pageOrigin = globalThis.location?.origin } = {}) {
  if (!msg || msg.v !== 1 || !Array.isArray(msg.rows) || !libraryOrigin(origin, pageOrigin)) return [];
  const seen = new Set(), ok = [];
  for (const r of msg.rows) {
    if (ok.length >= 1000) break;
    const kind = r?.kind === 'image' || r?.kind === 'video' ? r.kind : '';
    const url = validRowUrl(r?.url, origin);
    if (!kind || !url || seen.has(url)) continue;
    seen.add(url);
    const poster = kind === 'video' && typeof r?.poster === 'string' ? validRowUrl(r.poster, origin) : '';
    ok.push(poster ? { url, kind, poster } : { url, kind });
  }
  for (let i = ok.length - 1; i > 0 && ok.length > max; i--) {
    const j = Math.floor(rng() * (i + 1)); [ok[i], ok[j]] = [ok[j], ok[i]];
  }
  return ok.slice(0, Math.max(0, max));
}

const imageReady = (el) => !!(el && !el.error && el.complete && el.naturalWidth > 0);
const videoReady = (el) => {
  if (!el || el.error) return false;
  if (el.videoWidth === undefined) return el.readyState >= 1;
  return el.readyState >= 1 && el.videoWidth > 0 && el.videoHeight > 0;
};
const loaded = (el) => (isVideo(el) ? videoReady(el) : imageReady(el));

export function createLocalLibrary({ makeImage = () => new Image(), makeVideo = () => displayVideo(),
  createURL = (f) => URL.createObjectURL(f), revokeURL = (u) => URL.revokeObjectURL(u), maxVideoPool = null, lazy = false } = {}) {
  let items = [];   // [{ el, url, file, own, kind, poster }] (own: a host library url, nothing to revoke)
  let posters = []; // optional <img> poster elements for video rows
  let lazyMode = !!lazy;
  let version = 0;
  let cachedEntries = null;
  const poolCap = () => Math.max(1, maxVideoPool ?? (DEVICE.shmCompositor || DEVICE.name === 'phone' ? 2 : 4));
  function clear() {
    for (const { el, url, own } of items) {
      if (el) {
        try {
          if (isVideo(el)) { el.pause?.(); el.removeAttribute('src'); el.removeAttribute('poster'); el.load?.(); }
          else el.removeAttribute('src');
        } catch { /* gone */ }
      }
      if (!own && url) try { revokeURL(url); } catch { /* already revoked */ }
    }
    for (const img of posters) {
      try { img.removeAttribute('src'); } catch { /* gone */ }
    }
    items = [];
    posters = [];
    cachedEntries = null;
    version++;
  }
  const addPoster = (url) => {
    if (!url) return;
    const img = makeImage();
    if (!img) return;
    img.decoding = 'async';
    img.src = url;
    posters.push(img);
  };
  const ready = () => items.map((i) => i.el).filter((el) => el && loaded(el));
  const readyStills = () => [
    ...items.filter((i) => i.kind === 'image' && i.el && imageReady(i.el)).map((i) => i.el),
    ...posters.filter(imageReady),
  ];
  return {
    credit: '',
    /** Replace the pick: the old urls are revoked first. Returns how many files are kept. */
    setFiles(list, opts) {
      clear();
      const useLazy = opts?.lazy ?? lazyMode;
      let liveVideos = 0;
      const cap = poolCap();
      for (const f of pickFiles(list, opts)) {
        const kind = kindOf(f);
        if (useLazy) {
          items.push({ el: null, url: '', file: f, kind, own: false, poster: '' });
          continue;
        }
        const url = createURL(f);
        let el = null;
        if (kind === 'video') {
          if (liveVideos < cap) {
            el = makeVideo();
            if (!el) { try { revokeURL(url); } catch { /* gone */ } continue; }
            el.preload = 'metadata';
            el.src = url;
            liveVideos++;
          }
        } else {
          el = makeImage();
          if (!el) { try { revokeURL(url); } catch { /* gone */ } continue; }
          el.decoding = 'async';
          el.src = url;
        }
        items.push({ el, url, file: f, kind, own: false, poster: '' });
      }
      version++;
      return items.length;
    },
    /** Replace the pick with host library rows (libraryRows): bounded live video pool prevents GStreamer deadlock. */
    setRows(rows, { max = MAX_LIBRARY_FILES, lazy: rowLazy = lazyMode } = {}) {
      clear();
      let liveVideos = 0;
      const cap = poolCap();
      for (const r of Array.from(rows || []).slice(0, Math.max(0, max))) {
        if (typeof r?.url !== 'string' || (r.kind !== 'image' && r.kind !== 'video')) continue;
        const poster = typeof r.poster === 'string' ? r.poster : '';
        if (rowLazy) {
          items.push({ el: null, url: r.url, file: null, own: true, kind: r.kind, poster });
          continue;
        }
        let el = null;
        if (r.kind === 'video') {
          if (poster) addPoster(poster);
          if (liveVideos < cap) {
            el = makeVideo();
            if (!el) continue;
            el.preload = 'metadata';
            if (poster) el.poster = poster;
            el.src = r.url;
            liveVideos++;
          }
        } else {
          el = makeImage();
          if (!el) continue;
          el.decoding = 'async';
          el.src = r.url;
        }
        items.push({ el, url: r.url, file: null, own: true, kind: r.kind, poster });
      }
      version++;
      return items.length;
    },
    clear,
    get isLazy() { return lazyMode; },
    setLazy(on) { lazyMode = !!on; cachedEntries = null; },
    get version() { return version; },
    get entries() {
      return (cachedEntries ||= items.map(({ url, kind, file, poster }) => ({ url, kind, file: file || null, poster })));
    },
    get count() { return items.length; },
    get ready() { return ready().length; },
    get stillCount() { return readyStills().length; },
    get videoPoolSize() { return items.filter((i) => i.el && i.kind === 'video').length; },
    sourceFor(seed = 0) { const r = ready(); return r.length ? r[Math.abs(Math.trunc(seed)) % r.length] : null; },
    stillFor(seed = 0) {
      const r = readyStills();
      return r.length ? r[Math.abs(Math.trunc(seed)) % r.length] : null;
    },
    dispose: clear,
  };
}

/** One feed for the screens and the flash burst that follows the current source (`get` returns a feed or null). */
export function feedSwitch(get) {
  const f = () => get() || null;
  return {
    get credit() { return f()?.credit ?? 'via Scrolller'; },
    get count() { return f()?.count || 0; },
    get ready() { return f()?.ready || 0; },
    get stillCount() { return f()?.stillCount || 0; },
    sourceFor(seed) { return f()?.sourceFor(seed) || null; },
    stillFor(seed) { return f()?.stillFor(seed) || null; },
  };
}

/** Open the device's file picker (call it inside the click). `onFiles` gets the FileList; nothing is read here. */
export function openFilePicker(onFiles, doc = globalThis.document) {
  const input = doc?.createElement?.('input');
  if (!input) return false;
  input.type = 'file'; input.multiple = true; input.accept = 'image/*,video/*';
  input.style.cssText = 'position:fixed;left:-9999px;width:1px;height:1px;opacity:0';
  const done = () => { input.remove?.(); };
  input.addEventListener('change', () => { try { if (input.files?.length) onFiles(input.files); } finally { done(); } }, { once: true });
  input.addEventListener('cancel', done, { once: true });
  doc.body?.append(input);
  input.click();
  return true;
}

async function walkDirectory(dir, out, limit) {
  for await (const entry of dir.values()) {
    if (out.length >= limit) break;
    if (!entry?.name || entry.name.startsWith('.')) continue;
    if (entry.kind === 'directory') {
      await walkDirectory(entry, out, limit);
    } else if (entry.kind === 'file') {
      const file = await entry.getFile();
      if (kindOf(file) && file.size > 0) out.push(file);
    }
  }
}

function openDirectoryInput(onFiles, doc) {
  const input = doc?.createElement?.('input');
  if (!input || !('webkitdirectory' in input)) return false;
  input.type = 'file'; input.webkitdirectory = true; input.multiple = true; input.accept = 'image/*,video/*';
  input.style.cssText = 'position:fixed;left:-9999px;width:1px;height:1px;opacity:0';
  const done = () => { input.remove?.(); };
  input.addEventListener('change', () => {
    try {
      const files = Array.from(input.files || []).filter((f) => !f.name?.startsWith('.') && !hasDotSegment(f.webkitRelativePath));
      if (files.length) onFiles(files);
    } finally { done(); }
  }, { once: true });
  input.addEventListener('cancel', done, { once: true });
  doc.body?.append(input);
  input.click();
  return true;
}

/** Browser/phone folder picker: tries `showDirectoryPicker`, then `<input webkitdirectory>`, else `openFilePicker`. */
export function openFolderPicker(onFiles, { doc = globalThis.document, win = globalThis.window, max = 96 } = {}) {
  if (typeof win?.showDirectoryPicker === 'function') {
    const limit = Math.max(max * 4, 256);
    Promise.resolve(win.showDirectoryPicker({ mode: 'read' })).then(async (dir) => {
      if (!dir) return;
      const out = [];
      await walkDirectory(dir, out, limit);
      if (out.length) onFiles(out);
    }).catch((err) => {
      if (err?.name === 'AbortError') return;
      if (!openDirectoryInput(onFiles, doc)) openFilePicker(onFiles, doc);
    });
    return true;
  }
  return openDirectoryInput(onFiles, doc) || openFilePicker(onFiles, doc);
}
