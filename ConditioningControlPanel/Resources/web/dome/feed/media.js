/* ============================================================================
 * dome/feed/media.js - the dome's pictures and clips (lane A, point 2), and the
 * `media` object of the shared contract.
 *
 * Source: the kit server's /__media/manifest.json, which is the DtRH page's
 * `manifest` message built the way the app builds it (the owner's library under
 * images/ and videos/, plus, with --media auto, the live Scrolller pool named
 * "online<pct>:[loop:]<sub>-<post>.<ext>"). Every url handed out is same-origin
 * and texture-safe: a library file `https://ccp.assets/<path>` is served at
 * /__media/<path>, and a Scrolller url goes through the kit's no-store
 * pass-through /__remote/<encoded url> (a Scrolller address used directly cannot
 * become a texture: no CORS). Nothing from Scrolller is written anywhere, and no
 * url is logged.
 *
 * Kinds: a library image ending in .gif is a 'gif', any other image a 'still',
 * any video (a library clip, a Scrolller clip or loop) a 'video'.
 *
 * Loaders for the shell: stills at most 1024 px on the long side (512 for an
 * unfocused tile) as an ImageBitmap texture, GIFs through the Back Room's
 * decoder (backroom/room/gif-decode.js) at 320 px, and videos through DtRH's
 * video gate (engine/xr/video/videoGate.js) and its decoder slots: a short-lived
 * element captures a 512 px poster and lets its decoder go, and a tile that is
 * watched or approached wakes into a live element. The slot count is 3, or
 * ?videos=<n> for a device test. Wave 2: the flipbook capture (flipbook.js)
 * borrows makeVideo, unload, startOf and uploadNow, and stands aside while a
 * poster waits for a slot (stats.postersWaiting).
 *
 * Credit: while any Scrolller item is on the dome or held by a lane, the page's
 * one "via Scrolller" mark (dtrh/shared/sourceCredit.js) is held, and
 * engine/xr/credit.js draws it in the headset.
 *
 * Wave 4, grain and repetition. The kit server's dome pool (/__dome/pool.json)
 * adds a wider Scrolller pool from the niches in niches.js (one value a preset
 * can set: media.setNiches), its stills taken from real picture pages rather
 * than the posters of GIF pages the inner pool holds (those posters are dropped
 * once the dome pool has stills of its own), and topUp() fetches what it added
 * since, so the pool keeps growing while pages turn. Pictures are decoded to the
 * size their tile is drawn at (fitSize: the texels a tile's degrees need, as the
 * cover fit takes them), not to one fixed size, so a small tile costs little and
 * a large one is not magnified; stills get mipmaps and some anisotropy. The
 * texture memory each kind holds is counted in stats.mem.
 * ==========================================================================*/

import { decodedSource } from '../../backroom/room/gif-decode.js';
import { imageDimensions, overBudget } from '../../backroom/room/media-limits.js';
import { sourceCredit } from '../../dtrh/shared/sourceCredit.js';
import { createVideoGate, resetVideoGate, counters as videoCounters } from '../../dtrh/engine/xr/video/videoGate.js';
import { findInner, innerUv } from './bars.js';
import { parseHead, CLIP } from './clips.js';
import { readNiches, cleanNiches, NICHES_DEFAULT } from './niches.js';
import { windowOf } from './flipbook.js';
import { domeHost } from '../core/webhost.js';
import { createUploadQueue } from './uploads.js';
import { fitsTile } from './lowres.js';
import { sourceAllows, readAppMedia, picturesOffer, pickValue, readStoredPictures, storePictures, PICTURES } from '../core/mine.js';

/** True for a WebP whose header says it is animated: a RIFF/WEBP file that opens with VP8X, animation flag set. */
export function movingWebp(buf) {
  const b = new Uint8Array(buf, 0, Math.min(21, buf.byteLength));
  if (b.length < 21) return false;
  const at = (p, s) => [...s].every((ch, k) => b[p + k] === ch.charCodeAt(0));
  return at(0, 'RIFF') && at(8, 'WEBP') && at(12, 'VP8X') && (b[20] & 2) !== 0;
}

/* Ship wave (lane TREE): the inner manifest, the dome pool and the pass-through for a Scrolller url are asked of the
 * page's one seam (core/webhost.js), whose defaults are the kit server's own addresses. */
const hostRemote = (url) => domeHost().remote(url);
/** Lane PAGE: an own picture's id when the url is the CCP app's bridge (null on every other host and address). */
const bridgeOwnId = (url) => { try { const h = domeHost(); return typeof h.bridgeOwnId === 'function' ? h.bridgeOwnId(url) : null; } catch (e) { return null; } };

export const STILL_MAX = 1024;
export const STILL_TILE = 512;
export const GIF_MAX = 320;
export const POSTER_MAX = 512;
export const VIDEOS_DEFAULT = 3;
/** Wave 5: how long a poster waits for a decoder before its deal is retried with the same item (wave 4 gave up
 *  after 20 s and the deal failed, burning an item: 103 failed deals of 329 on the headset at density 56). */
export const POSTER_WAIT_MS = 90000;
const LOAD_CONCURRENCY = 4;
/** Wave 4: the inner pool's stills (posters of GIF pages) leave once the dome pool brings this many real ones. */
export const DOME_STILLS_ENOUGH = 40;
/** Wave 5: the inner pool's clips (no picture of their own) leave once the dome pool brings this many that have one. */
export const DOME_CLIPS_ENOUGH = 40;

/**
 * Wave 4: the size to decode a picture of srcW x srcH at so that it covers a patch of need.w x need.h texels the
 * way the tile's cover fit takes it (the picture's side that spans the patch gets exactly the texels it needs),
 * never larger than the source and never longer than maxLong. Returns { w, h, k } (k the scale, at most 1). Pure.
 */
export function fitSize(srcW, srcH, need, maxLong = STILL_MAX) {
  if (!(srcW > 0) || !(srcH > 0)) return { w: 0, h: 0, k: 1 };
  const nw = Math.max(1, need && need.w > 0 ? need.w : maxLong), nh = Math.max(1, need && need.h > 0 ? need.h : maxLong);
  let k = Math.max(nw / srcW, nh / srcH);            // cover: both of the patch's sides are filled
  k = Math.min(k, maxLong / Math.max(srcW, srcH), 1);
  return { w: Math.max(2, Math.round(srcW * k)), h: Math.max(2, Math.round(srcH * k)), k };
}

/**
 * Polish round 2026-12-10 (lane DOME, the owner's "screen tearing ... mostly on movement of the camera"): a live clip
 * on a resting tile reached its texture at the clip's own size, up to 1964 x 1080 seen in the emulator, uploaded with
 * every new frame and sampled with no mipmaps, while the stills and posters beside it are sized to about 12 texels a
 * degree of their tile (SIZE in dealer.js, at most 768). On a 32 x 25 degree resting tile that is about five texels
 * read for every one drawn, which sparkles and crawls as the head moves, and about 2 M texels copied per new frame
 * for a picture drawn at about 400 x 300. A resting tile's clip is now copied through a small canvas at its upload,
 * its long side at most LIVE_CAP.rest; the watched and the warm tile's clip stays whole (it is drawn 54 degrees wide).
 */
export const LIVE_CAP = Object.freeze({ rest: 512 });
/** The size a w x h frame is copied at to keep its long side within maxDim, or null to let it through whole. Pure. */
export function capSize(w, h, maxDim) {
  if (!(maxDim > 0) || !(w > 0) || !(h > 0)) return null;
  const k = maxDim / Math.max(w, h);
  if (k >= 1) return null;
  return [Math.max(2, Math.round(w * k)), Math.max(2, Math.round(h * k))];
}
/**
 * Just before a live clip's texture goes up (the video gate's upload): when its element has a cap in `caps`
 * (element -> { maxDim, canvas, ctx }) and the frame is bigger, the frame is drawn into the element's own small
 * canvas and the texture carries that canvas; otherwise the element itself, whole. The texture keeps the element in
 * userData.domeVideo, so a cap can be lifted (the tile is watched) and set again. counts: { copies, direct, failed }.
 */
export function capUpload(tex, caps, counts, makeCanvas) {
  const img = tex && tex.image;
  const v = (tex && tex.userData && tex.userData.domeVideo) || (img && img.tagName === 'VIDEO' ? img : null);
  const c = v ? caps.get(v) : null;
  if (!c) return false;
  if (!tex.userData) tex.userData = {};
  tex.userData.domeVideo = v;
  const size = capSize(v.videoWidth, v.videoHeight, c.maxDim);
  if (!size || !makeCanvas) { if (tex.image !== v) tex.image = v; counts.direct++; return false; }
  if (!c.canvas) { c.canvas = makeCanvas(); c.ctx = c.canvas.getContext('2d'); }
  if (c.canvas.width !== size[0] || c.canvas.height !== size[1]) { c.canvas.width = size[0]; c.canvas.height = size[1]; }
  try { c.ctx.drawImage(v, 0, 0, size[0], size[1]); tex.image = c.canvas; counts.copies++; return true; }
  catch (e) { tex.image = v; counts.failed++; return false; }
}

/** Bytes a w x h RGBA texture holds on the GPU, a third more with its mipmaps. Pure. */
export const texBytes = (w, h, mips = false) => Math.round((w | 0) * (h | 0) * 4 * (mips ? 4 / 3 : 1));

/**
 * Wave 4: the inner manifest and the dome pool's answer as ONE manifest. The inner pool's remote stills (posters
 * of GIF pages, the grainiest pictures on the dome) are left out once the pool brings `enough` real stills of
 * its own; everything else is kept, and itemsOf() keeps each post once. Pure.
 */
export function mergeManifests(inner, pool, enough = DOME_STILLS_ENOUGH, clipsEnough = DOME_CLIPS_ENOUGH) {
  const images = Array.isArray(inner && inner.images) ? inner.images : [];
  const videos = Array.isArray(inner && inner.videos) ? inner.videos : [];
  const pImages = Array.isArray(pool && pool.images) ? pool.images : [];
  const pVideos = Array.isArray(pool && pool.videos) ? pool.videos : [];
  const online = (e) => !!(e && typeof e.name === 'string' && ONLINE_RE.test(e.name));
  const dropPosters = pImages.length >= enough;
  // wave 5: the inner pool's Scrolller clips carry no picture of themselves, so each one's poster needs a video
  // decoder; once the dome pool brings enough clips that do, they leave the dome the way its posters of GIF pages do
  const dropClips = pVideos.filter((e) => e && typeof e.poster === 'string').length >= clipsEnough;
  return {
    images: [...pImages, ...(dropPosters ? images.filter((e) => !online(e)) : images)],
    videos: [...(dropClips ? videos.filter((e) => !online(e)) : videos), ...pVideos],
    droppedPosters: dropPosters ? images.filter(online).length : 0,
    droppedClips: dropClips ? videos.filter(online).length : 0,
  };
}

const ONLINE_RE = /^online(\d{0,3}):/i;
const LOOP_RE = /(^|:)loop:/i;
const ASSETS = 'https://ccp.assets/';

/**
 * Wave 5: is an item wanted under a niche list? A library item (the owner's own files) always is; a dome pool item
 * is when its niche is among `asked` (the server's own reading of the list, `own` expanded to the owner's niches);
 * a Scrolller item without a niche (the inner pool, built from the owner's own niches) is when the list names
 * `own`. Pure.
 */
export function wantedBy(item, list, asked) {
  if (!item) return false;
  if (!item.remote) return true;
  if (item.niche) return asked && asked.size ? asked.has(item.niche) : list.includes(item.niche) || list.includes('own');
  return list.includes('own');
}

/** Wave 5: two niche lists name the same niches (order aside). Pure. */
export const sameNiches = (a, b) => a.length === b.length && a.every((x) => b.includes(x));

/** ?videos=<n>: decoder slots for a device test (1..8), else the default 3. */
export function readVideosKnob(search) {
  let n = NaN;
  try { n = parseInt(new URLSearchParams(search || '').get('videos'), 10); } catch (e) { n = NaN; }
  return n >= 1 && n <= 8 ? n : VIDEOS_DEFAULT;
}

function extOf(url) {
  const clean = String(url).split(/[?#]/)[0];
  const dot = clean.lastIndexOf('.');
  return dot >= 0 ? clean.slice(dot + 1).toLowerCase() : '';
}

/** A manifest entry ({ name, url }) as a dome item, or null when it cannot be served same-origin. Pure but for
 *  `pass`, the pass-through for a Scrolller url (the seam's; the kit's /__remote/<encoded url> by default). */
export function itemOf(entry, isImage, pass = hostRemote) {
  if (!entry || typeof entry.url !== 'string') return null;
  const name = typeof entry.name === 'string' ? entry.name : '';
  const url = entry.url;
  const m = ONLINE_RE.exec(name);
  const remote = !!m;
  const loop = remote && LOOP_RE.test(name);
  const ext = extOf(url);
  let id, same;
  if (remote) {
    if (!/^https:\/\//i.test(url)) return null;
    same = pass(url);
    if (!same) return null;   // a host that cannot route it: never handed on with its CDN url
    const stem = name.replace(ONLINE_RE, '').replace(LOOP_RE, '').replace(/\.[a-z0-9]{1,5}$/i, '');
    id = 'scrolller/' + stem;
  } else if (url.startsWith(ASSETS)) {
    const rel = url.slice(ASSETS.length);
    same = '/__media/' + rel;
    try { id = decodeURIComponent(rel); } catch (e) { id = rel; }   // the desktop FYP's asset id: the path under the assets root
  } else if (url.startsWith('/')) {
    same = url; id = url;
  } else if ((id = bridgeOwnId(url))) {
    same = url;   // lane PAGE: an own picture on the CCP app's bridge (core/webhost.js), by its opaque id
  } else return null;
  const kind = isImage ? (ext === 'gif' ? 'gif' : 'still') : 'video';
  const it = { id, kind, url: same, remote, loop, pct: m && m[1] ? Math.max(0, Math.min(100, parseInt(m[1], 10))) : (remote ? 100 : 0) };
  // wave 5: a clip of the dome pool carries a picture of itself (its page's own picture), fetched as a picture for
  // its tile's first frame so the poster needs no video decoder (capturePoster)
  if (remote && kind === 'video' && typeof entry.poster === 'string' && /^https:\/\//i.test(entry.poster)) { const p = pass(entry.poster); if (p) it.posterUrl = p; }
  // wave 5: the niche the dome pool fetched it for (a preset switch sheds the niches no longer wanted)
  if (remote && typeof entry.niche === 'string' && /^[a-z0-9_-]{1,24}$/i.test(entry.niche)) it.niche = entry.niche.toLowerCase();
  return it;
}

/** Every usable item of a manifest, distinct by id. Pure. A post the kit holds both as a loop and as a clip
 *  (its clip kind takes Scrolller's GIF pages too) is kept once, as a clip. */
export function itemsOf(manifest) {
  const out = [], seen = new Map();
  const add = (list, isImage) => {
    for (const e of (Array.isArray(list) ? list : [])) {
      const it = itemOf(e, isImage);
      if (!it) continue;
      const had = seen.get(it.id);
      if (had) { if (had.loop && !it.loop && had.kind === it.kind) had.loop = false; if (!had.posterUrl && it.posterUrl) had.posterUrl = it.posterUrl; continue; }
      seen.set(it.id, it);
      out.push(it);
    }
  };
  add(manifest && manifest.images, true);
  add(manifest && manifest.videos, false);
  return out;
}

/** Whether an element carries sound, from what Chromium (webkitAudioDecodedByteCount), Firefox (mozHasAudio)
 *  or the spec (audioTracks) tell: true, false, or null while it cannot tell. Pure over the element's fields. */
export function elementHasAudio(v) {
  if (!v) return null;
  if (typeof v.mozHasAudio === 'boolean') return v.mozHasAudio;
  if (v.audioTracks && typeof v.audioTracks.length === 'number') return v.audioTracks.length > 0;
  if (typeof v.webkitAudioDecodedByteCount === 'number') {
    if (v.webkitAudioDecodedByteCount > 0) return true;
    return v.currentTime > 1.5 && v.readyState >= 3 ? false : null;
  }
  return null;
}

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
function once(el, ev, ms) {
  return new Promise((resolve, reject) => {
    let timer = 0;
    const done = (ok) => { clearTimeout(timer); el.removeEventListener(ev, onEv); el.removeEventListener('error', onErr); ok ? resolve() : reject(new Error('media ' + ev + ' failed')); };
    const onEv = () => done(true), onErr = () => done(false);
    el.addEventListener(ev, onEv); el.addEventListener('error', onErr);
    timer = setTimeout(() => done(false), ms);
  });
}

/** Wave 3, from lane C: while the sound lane fades a clip out it marks the element `data-dome-sound` (held or
 *  fading, about 460 ms after focus leaves). whenQuiet(v, run) runs at once on an unmarked element and otherwise
 *  once the mark is gone, or after waitMs, so a mark left behind cannot hold a decoder slot for ever (the slot stays
 *  counted meanwhile, so the decoder ceiling holds). pauseSoft(v) pauses only an unmarked element. Pure: step() is
 *  called once a frame, now() is injectable. */
export const SOUND_WAIT_MS = 1500;
export const soundMarked = (v) => !!(v && v.hasAttribute && v.hasAttribute('data-dome-sound'));
export function createSoundWait({ now = () => performance.now(), waitMs = SOUND_WAIT_MS, onWait = null } = {}) {
  const queue = [];   // { v, since, run }
  const call = (run) => { try { run(); } catch (e) { /* ignore */ } };
  return {
    whenQuiet(v, run) {
      if (!soundMarked(v)) { run(); return; }
      if (onWait) onWait();
      queue.push({ v, since: now(), run });
    },
    pauseSoft(v) { if (!v || soundMarked(v)) return; try { v.pause(); } catch (e) { /* ignore */ } },
    step() {
      if (!queue.length) return;
      const t = now();
      for (let k = 0; k < queue.length;) {
        const w = queue[k];
        if (soundMarked(w.v) && t - w.since < waitMs) { k++; continue; }
        queue.splice(k, 1);
        call(w.run);
      }
    },
    flush() { for (const w of queue.splice(0)) call(w.run); },
    get waiting() { return queue.length; },
  };
}

export function createMedia({ THREE, renderer, search = (typeof location !== 'undefined' ? location.search : ''), dome = null,
  storage = (typeof localStorage !== 'undefined' ? localStorage : null) }) {
  const maxDecoders = readVideosKnob(search);
  resetVideoGate({ maxDecoders });
  // polish round (lane DOME): a resting tile's live clip is copied through a small canvas at its upload (clipCap)
  const caps = new WeakMap();
  const capCounts = { copies: 0, direct: 0, failed: 0 };
  const makeCanvas = typeof document !== 'undefined' ? () => document.createElement('canvas') : null;
  function uploadNow(tex) {
    capUpload(tex, caps, capCounts, makeCanvas);
    tex.needsUpdate = true;
    try { renderer.initTexture(tex); } catch (e) { return false; }
    const p = renderer.properties && renderer.properties.get(tex);
    return !!p && p.__version === tex.version;
  }
  const gate = createVideoGate({ THREE, upload: uploadNow });
  // wave 6 (lane FRAMES): new pictures reach the GPU a few a frame, before render, never inside it (uploads.js)
  const uploads = createUploadQueue({
    upload: (tex) => renderer.initTexture(tex),
    isUploaded: (tex) => { const p = renderer.properties && renderer.properties.get(tex); return !!p && p.__version === tex.version; },
  });
  let items = [];
  const byKind = { still: [], gif: [], video: [] };
  // lane MINE (core/mine.js): the pictures choice in force (scrolller | mine | both, null = everything) and the items
  // it holds back, kept so a switch back brings them again without asking anyone; `app` is what the kit read of the
  // CCP app's media settings at load
  let source = null;
  let parked = [];
  let app = { appSource: null, scrolller: { allowed: false, why: 'none' } };
  const holds = new Map();            // credit holds by item id (counted)
  let loading = 0;
  const waiters = [];
  const stats = { stills: 0, gifs: 0, posters: 0, wakes: 0, failures: 0, maxDecoders, postersWaiting: 0, padded: 0, padDiag: [],
    // wave 5: posters taken as pictures, those that fell back to a decoder, the peak queue for a decoder, the
    // decoder grants posters had (the books take turns with them), and the long waits that ran out
    posterPictures: 0, posterPictureFailed: 0, postersWaitingPeak: 0, posterGrants: 0, posterSlotWaits: 0,
    heads: 0, headReads: 0, headFailed: 0, headMs: 0, grabs: 0, soundWaits: 0,
    // wave 12 (slow fill): stills a browser would not resize and the dome drew down itself, and how GIFs decode here
    // ('native' = WebCodecs ImageDecoder off the main thread, 'script' = every frame in JavaScript on the main thread)
    resizeIgnored: 0, gifDecoder: typeof ImageDecoder === 'function' ? 'native' : 'script',
    // wave 4: the GPU bytes each kind holds now (books are counted by the flipbook capture), and the sources' sizes
    mem: { stills: 0, posters: 0, grabs: 0, gifs: 0 },
    src: { stills: { n: 0, longSum: 0, under720: 0, under1080: 0, over: 0 }, videos: { n: 0, shortSum: 0, under480: 0, under720: 0, over: 0 } },
    pool: { on: false, seq: 0, fetched: 0, added: 0, droppedPosters: 0, droppedClips: 0, topUps: 0, failed: 0, state: null },
    pictures: { switches: 0, refused: 0, parkedDropped: 0 } };
  const maxAniso = (() => { try { return renderer.capabilities.getMaxAnisotropy(); } catch (e) { return 1; } })();
  function noteSrc(kind, w, h) {
    if (!(w > 0) || !(h > 0)) return;
    if (kind === 'still') {
      const s = stats.src.stills, L = Math.max(w, h);
      s.n++; s.longSum += L;
      if (L < 720) s.under720++; else if (L < 1080) s.under1080++; else s.over++;
    } else {
      const s = stats.src.videos, S = Math.min(w, h);
      s.n++; s.shortSum += S;
      if (S < 480) s.under480++; else if (S < 720) s.under720++; else s.over++;
    }
  }
  const memAdd = (kind, n) => { stats.mem[kind] = Math.max(0, stats.mem[kind] + n); };
  stats.clipCap = capCounts;   // polish round: resting clips copied small, uploads let through whole, copies refused
  // wave 12 (lowres.js): the source sizes of the stills read so far, by item id, so the dealer can pass over a
  // picture too small for a tile without fetching it again; the oldest go first past SIZES_KEPT
  stats.lowres = 0;
  const sizes = new Map();
  const SIZES_KEPT = 3000;
  function noteSize(item, w, h) {
    if (!item || item.id == null) return;
    if (sizes.has(item.id)) sizes.delete(item.id);
    sizes.set(item.id, [w, h]);
    if (sizes.size > SIZES_KEPT) sizes.delete(sizes.keys().next().value);
  }

  /** Wave 12: a bitmap drawn down to w x h on a canvas, as a new bitmap (null when the page has no canvas to do it). */
  async function drawnDown(bmp, w, h) {
    try {
      const c = typeof OffscreenCanvas !== 'undefined' ? new OffscreenCanvas(w, h) : document.createElement('canvas');
      c.width = w; c.height = h;
      const g = c.getContext('2d');
      g.imageSmoothingEnabled = true;
      if ('imageSmoothingQuality' in g) g.imageSmoothingQuality = 'high';
      g.drawImage(bmp, 0, 0, w, h);
      return await createImageBitmap(c);
    } catch (e) { return null; }
  }

  // ---- the padding round a clip's picture (bars.js), read once from a small grey copy of its poster ----------
  let grey = null, lastDiag = null;
  function padding(src) {
    try {
      const sw = src.videoWidth || src.width, sh = src.videoHeight || src.height;
      const w = 160, h = Math.max(16, Math.min(320, Math.round(160 * sh / Math.max(1, sw))));
      if (!grey) grey = document.createElement('canvas');
      grey.width = w; grey.height = h;
      const g = grey.getContext('2d', { willReadFrequently: true });
      g.drawImage(src, 0, 0, w, h);
      const px = g.getImageData(0, 0, w, h).data;
      const lum = new Uint8Array(w * h);
      for (let i = 0, j = 0; j < lum.length; i += 4, j++) lum[j] = (px[i] * 77 + px[i + 1] * 150 + px[i + 2] * 29) >> 8;
      const diag = {};
      const inner = innerUv(findInner(lum, w, h, diag), w, h);
      if (stats.padDiag.length < 40) stats.padDiag.push({ w, h, found: !!inner, xLine: diag.xLine || null, yLine: diag.yLine || null });
      lastDiag = { found: !!inner, xPeak: diag.xPeak || null, yPeak: diag.yPeak || null };
      return inner;
    } catch (e) { return null; }
  }

  // ---- the credit -----------------------------------------------------------------
  function hold(item) {
    if (!item || !item.remote) return;
    const n = (holds.get(item.id) || 0) + 1;
    holds.set(item.id, n);
    if (n === 1) sourceCredit.hold('dome:' + item.id);
  }
  function drop(item) {
    if (!item || !item.remote) return;
    const n = (holds.get(item.id) || 0) - 1;
    if (n <= 0) { holds.delete(item.id); sourceCredit.drop('dome:' + item.id); } else holds.set(item.id, n);
  }

  // ---- a small gate on concurrent loads ------------------------------------------------
  // wave 5: a niche switch drops the loads still queued for the old niches (dropQueued), so the new page's pictures
  // are not fetched behind a page nobody will see; a dropped load rejects with code 'stale'
  async function slot() {
    while (loading >= LOAD_CONCURRENCY) await new Promise((r, j) => waiters.push({ r, j }));
    loading++;
  }
  function unslot() { loading--; const w = waiters.shift(); if (w) w.r(); }
  function dropQueued() {
    const out = waiters.splice(0);
    for (const w of out) { const e = new Error('stale load'); e.code = 'stale'; w.j(e); }
    return out.length;
  }

  function texOpts(tex, mips = false) {
    tex.colorSpace = THREE.SRGBColorSpace;
    tex.generateMipmaps = !!mips;
    tex.minFilter = mips ? THREE.LinearMipmapLinearFilter : THREE.LinearFilter;
    tex.magFilter = THREE.LinearFilter;
    // wave 4: a still on an upper band is seen at a slant; a little anisotropy keeps it from going to mush there
    if (mips) tex.anisotropy = Math.max(1, Math.min(4, maxAniso || 1));
    return tex;
  }

  /** A still: { tex, aspect, w, h, maxDim, dispose() }. want is the long side's cap (a number, the wave 3 way) or
   *  wave 4's { w, h, maxLong }: the texels the tile it goes on needs (fitSize), so it is decoded at that size. */
  async function loadStill(item, want = STILL_TILE, { asStill = false } = {}) {
    const need = typeof want === 'number' ? null : want;
    const maxDim = typeof want === 'number' ? want : Math.min(STILL_MAX, (want && want.maxLong) || STILL_MAX);
    await slot();
    try {
      const res = await fetch(item.url, { credentials: 'same-origin' });
      if (!res.ok) throw new Error('still ' + res.status);
      const type = (res.headers.get('content-type') || '').split(';')[0].trim() || 'image/jpeg';
      const buf = await res.arrayBuffer();
      // a WebP can move like a GIF (ccp-bugs #2042), which only its header tells: it plays through loadGif instead,
      // and from here on it counts as a GIF for every pick
      if (!item.held && !asStill && movingWebp(buf)) {
        item.kind = 'gif';
        item.moves = true;
        rekind();
        const e = new Error('a moving webp');
        e.code = 'moves';
        throw e;
      }
      let dims = null;
      try { dims = imageDimensions(buf, type); } catch (e) { dims = null; }
      const blob = new Blob([buf], { type });
      const opts = { imageOrientation: 'flipY' };
      let win = null;   // wave 4: only the part of the picture the tile's cover fit shows is decoded
      if (dims && dims[0] > 0 && dims[1] > 0) {
        noteSrc('still', dims[0], dims[1]);
        noteSize(item, dims[0], dims[1]);
        // wave 12 (lowres.js): a picture too small for the tile it was dealt to is not decoded for it
        if (need && need.deg && !need.allowLow && !fitsTile(dims[0], dims[1], need.deg)) {
          stats.lowres++;
          const e = new Error('still too small for its tile');
          e.code = 'lowres';
          throw e;
        }
        if (need && need.pa > 0) {
          const wv = windowOf(dims[0], dims[1], need.pa);
          if (wv.sw < dims[0] - 2 || wv.sh < dims[1] - 2) win = { sx: Math.round(wv.sx), sy: Math.round(wv.sy), sw: Math.max(2, Math.round(wv.sw)), sh: Math.max(2, Math.round(wv.sh)) };
        }
        const sw = win ? win.sw : dims[0], sh = win ? win.sh : dims[1];
        const f = need ? fitSize(sw, sh, need, maxDim) : { k: Math.min(1, maxDim / Math.max(sw, sh)) };
        const k = f.k;
        if (k < 1) Object.assign(opts, { resizeWidth: Math.max(2, Math.round(sw * k)), resizeHeight: Math.max(2, Math.round(sh * k)), resizeQuality: 'high' });
      }
      let bmp = win ? await createImageBitmap(blob, win.sx, win.sy, win.sw, win.sh, opts) : await createImageBitmap(blob, opts);
      if (!dims) noteSrc('still', bmp.width, bmp.height);
      const cap = need && !dims ? fitSize(bmp.width, bmp.height, need, maxDim) : null;
      if (Math.max(bmp.width, bmp.height) > maxDim + 1 || (cap && cap.k < 0.98)) {   // no header dimensions: decode, then resize
        const k = cap ? cap.k : maxDim / Math.max(bmp.width, bmp.height);
        const tw = Math.max(2, Math.round(bmp.width * k)), th = Math.max(2, Math.round(bmp.height * k));
        const small = await createImageBitmap(bmp, { resizeWidth: tw, resizeHeight: th, resizeQuality: 'high' });
        bmp.close(); bmp = small;
      }
      // wave 12: a browser that ignores the resize options (some Gecko builds) hands back the whole picture, which
      // would then go to the GPU at full size with its mipmaps; it is drawn down to the size asked for instead
      const wantW = opts.resizeWidth || 0, wantH = opts.resizeHeight || 0;
      if (wantW && (bmp.width > wantW + 1 || bmp.height > wantH + 1)) {
        const fixed = await drawnDown(bmp, wantW, wantH);
        if (fixed) { bmp.close(); bmp = fixed; stats.resizeIgnored++; }
      }
      const tex = texOpts(new THREE.Texture(bmp), true);
      tex.flipY = false;   // flipped when the bitmap was made
      tex.needsUpdate = true;
      stats.stills++;
      const bytes = texBytes(bmp.width, bmp.height, true);
      memAdd('stills', bytes);
      const inner = padding(bmp);   // a screenshot of a padded clip carries the same bars
      if (inner) {
        stats.padded++;
        // this bitmap was made upside down (flipY above) and is uploaded as it is: its window reads the other way up
        inner.crop = [inner.crop[0], 1 - inner.crop[1] - inner.crop[3], inner.crop[2], inner.crop[3]];
      }
      const aspect = bmp.width / bmp.height;
      let freed = false;
      // a windowed still's whole picture has another shape: the watched tile is sized by that (tiles.js look.shape)
      const shape = win ? dims[0] / dims[1] : 0;
      return { kind: 'still', tex, aspect, w: bmp.width, h: bmp.height, maxDim, bytes, windowed: !!win, shape,
        crop: inner ? inner.crop : null, innerAspect: inner ? aspect * inner.aspectScale : aspect, padDiag: lastDiag,
        dispose() { if (freed) return; freed = true; memAdd('stills', -bytes); tex.dispose(); try { bmp.close(); } catch (e) { /* ignore */ } } };
    } catch (e) { if (e.code !== 'moves') stats.failures++; throw e; }
    finally { unslot(); }
  }

  /** What loadStill makes of an item, or the moving picture (kind 'gif') when its file turns out to be one. A file
   *  the decoder refuses (too large, or no decoder here) stays the still it always was. */
  async function loadPicture(item, want = STILL_TILE, maxFps = 20) {
    if (item.kind !== 'gif') {   // a feed asset keeps calling it a still after the first look
      try { return await loadStill(item, want); }
      catch (e) { if (!e || e.code !== 'moves') throw e; }
    }
    try { return await loadGif(item, maxFps); }
    catch (e) {
      if (!item.moves || (e && e.code === 'stale')) throw e;   // a niche switch dropped it: the dealer deals again
      // refused for good: a still from now on. A transfer that broke shows its first picture this once
      if (overBudget(e) || (e && e.message === 'gif not decodable')) { item.held = true; item.moves = false; item.kind = 'still'; rekind(); }
      return loadStill(item, want, { asStill: true });
    }
  }

  /** A GIF decoded at 320 px: { tex, aspect, animated, tick(now), dispose() }; tick() reports a new frame. */
  async function loadGif(item, maxFps = 20) {
    await slot();
    let src = null;
    try {
      let fresh = false;
      src = await decodedSource(item.url, { maxEdge: GIF_MAX, maxFps, onFrame: () => { fresh = true; } });
      if (!src || !src.canvas) throw new Error('gif not decodable');
      const tex = texOpts(new THREE.CanvasTexture(src.canvas));
      stats.gifs++;
      const bytes = texBytes(src.canvas.width, src.canvas.height);
      memAdd('gifs', bytes);
      let freed = false;
      return {
        kind: 'gif', tex, aspect: src.canvas.width / Math.max(1, src.canvas.height), animated: !!src.animated,
        tick(now) { if (src.animated) src.tick(now, false); if (fresh) { fresh = false; return true; } return false; },
        dispose() { if (freed) return; freed = true; memAdd('gifs', -bytes); try { src.dispose(); } catch (e) { /* ignore */ } tex.dispose(); },
      };
    } catch (e) {
      stats.failures++;
      try { if (src && src.dispose) src.dispose(); } catch (err) { /* ignore */ }
      throw e;
    } finally { unslot(); }
  }

  function makeVideo(url) {
    const v = document.createElement('video');
    if (/^https:\/\//i.test(url)) v.crossOrigin = 'anonymous';   // lane PAGE: an own clip on the PC's bridge (CORS)
    v.muted = true; v.defaultMuted = true; v.playsInline = true; v.preload = 'auto';
    v.setAttribute('playsinline', ''); v.setAttribute('muted', '');
    v.src = url;
    return v;
  }
  function unload(v) { try { v.pause(); } catch (e) { /* ignore */ } try { v.removeAttribute('src'); v.load(); } catch (e) { /* ignore */ } }

  // a live element the sound lane is fading out is not paused, wound back or unloaded until it is done (createSoundWait)
  const soundWait = createSoundWait({ onWait: () => { stats.soundWaits++; } });
  const { whenQuiet, pauseSoft } = soundWait;

  /** Where a clip's window starts once its length is known: the feed's segment start, or the seed's place. */
  function startOf(cutStart, durationSec) {
    if (!(durationSec > 0)) return 0;
    const s = Math.max(0, Math.min(durationSec - 0.3, cutStart || 0));
    return s < 0.4 && durationSec > 4 ? 0.4 : s;   // past a black first frame
  }

  /** Wave 5: a clip's poster from its page's own picture (item.posterUrl), fetched and decoded as a picture at the
   *  size its tile needs, through the load gate and no video decoder. The same shape as a captured poster, with
   *  durationSec 0 (the clip's length comes from its head read or its flipbook) and `picture: true`. */
  async function pictureFrame(item, need) {
    await slot();
    try {
      const res = await fetch(item.posterUrl, { credentials: 'same-origin' });
      if (!res.ok) throw new Error('poster picture ' + res.status);
      const type = (res.headers.get('content-type') || '').split(';')[0].trim() || 'image/jpeg';
      if (!/^image\//i.test(type)) throw new Error('poster picture is not a picture');
      const bmp = await createImageBitmap(new Blob([await res.arrayBuffer()], { type }));
      try {
        const w0 = bmp.width || 16, h0 = bmp.height || 9;
        const k = need ? fitSize(w0, h0, need, POSTER_MAX).k : Math.min(1, POSTER_MAX / Math.max(w0, h0));
        const c = document.createElement('canvas');
        c.width = Math.max(2, Math.round(w0 * k)); c.height = Math.max(2, Math.round(h0 * k));
        const g = c.getContext('2d');
        g.imageSmoothingQuality = 'high';
        g.drawImage(bmp, 0, 0, c.width, c.height);
        const tex = texOpts(new THREE.CanvasTexture(c));
        stats.posters++; stats.posterPictures++;
        const bytes = texBytes(c.width, c.height);
        memAdd('posters', bytes);
        const inner = padding(c);
        if (inner) stats.padded++;
        let freed = false;
        return { tex, aspect: w0 / h0, w: w0, h: h0, durationSec: 0, startSec: 0, picture: true,
          crop: inner ? inner.crop : null, innerAspect: inner ? (w0 / h0) * inner.aspectScale : w0 / h0, padDiag: lastDiag,
          dispose() { if (freed) return; freed = true; memAdd('posters', -bytes); tex.dispose(); c.width = c.height = 1; } };
      } finally { try { bmp.close(); } catch (e) { /* ignore */ } }
    } finally { unslot(); }
  }

  /** A poster of one frame (at most 512 px on its long side; wave 4: the size its tile needs, `need` as fitSize
   *  takes it), taken through a decoder slot that is given back at once: { tex, aspect, w, h, durationSec,
   *  dispose() }. pickStart(durationSec) chooses the second. */
  async function capturePoster(item, pickStart, need = null) {
    // wave 5: the clip's own picture first, fetched as a picture: no decoder at all (the headset's jam, BRIEF-W5)
    if (item.posterUrl && !item.posterBad) {
      try { return await pictureFrame(item, need); } catch (e) {
        if (e && e.code === 'stale') throw e;   // dropped by a niche switch: not the picture's fault
        item.posterBad = true; stats.posterPictureFailed++;
      }
    }
    let token = null;
    const until = performance.now() + POSTER_WAIT_MS;
    stats.postersWaiting++;   // the flipbook capture takes turns with a waiting poster (feed/flipbook.js mayStart)
    if (stats.postersWaiting > stats.postersWaitingPeak) stats.postersWaitingPeak = stats.postersWaiting;
    try {
      while (!(token = gate.reserve(false))) {
        // wave 5: a poster waits its turn for a long while; if even that runs out the deal is retried with the same
        // item (err.code 'slot', dealer.js), never failed and never re-dealt with another
        if (performance.now() > until) { stats.posterSlotWaits++; const err = new Error('poster waited for a decoder'); err.code = 'slot'; throw err; }
        await sleep(200);
      }
      stats.posterGrants++;
    } finally { stats.postersWaiting--; }
    const v = makeVideo(item.url);
    try {
      await once(v, 'loadedmetadata', 9000);
      const dur = v.duration;
      const at = startOf(pickStart ? pickStart(dur) : 0, dur);
      if (at > 0.01) { v.currentTime = at; await once(v, 'seeked', 7000); }
      if (v.readyState < 2) await once(v, 'loadeddata', 7000);
      const w0 = v.videoWidth || 16, h0 = v.videoHeight || 9;
      noteSrc('video', v.videoWidth, v.videoHeight);
      const k = need ? fitSize(w0, h0, need, POSTER_MAX).k : Math.min(1, POSTER_MAX / Math.max(w0, h0));
      const c = document.createElement('canvas');
      c.width = Math.max(2, Math.round(w0 * k)); c.height = Math.max(2, Math.round(h0 * k));
      c.getContext('2d').drawImage(v, 0, 0, c.width, c.height);
      const tex = texOpts(new THREE.CanvasTexture(c));
      stats.posters++;
      const bytes = texBytes(c.width, c.height);
      memAdd('posters', bytes);
      const inner = padding(c);
      if (inner) stats.padded++;
      let freed = false;
      return { tex, aspect: w0 / h0, w: w0, h: h0, durationSec: isFinite(dur) ? dur : 0, startSec: at,
        crop: inner ? inner.crop : null, innerAspect: inner ? (w0 / h0) * inner.aspectScale : w0 / h0, padDiag: lastDiag,
        dispose() { if (freed) return; freed = true; memAdd('posters', -bytes); tex.dispose(); c.width = c.height = 1; } };
    } catch (e) { stats.failures++; throw e; }
    finally { unload(v); token.free(); }
  }

  /** A live, muted, looping element through the gate, playing [startSec, startSec + lenSec) (lenSec 0: the whole
   *  clip, looping only when it ends), or null when every decoder slot is taken. held: loaded but not playing
   *  until go() (wave 3: the clip kept ready for the next glance).
   *  { video, tex, confirmed, stalled, aspect, durationSec, hasAudio, tick(), go(), hold(), playThrough(), retire() } */
  function wakeVideo(item, startSec, lenSec, { held = false } = {}) {
    if (!gate.canReserve()) return null;
    const token = gate.reserve(false);
    if (!token) return null;
    const v = makeVideo(item.url);
    v.loop = true;
    const entry = gate.attach(v, token);   // a refused attach frees the slot itself
    if (!entry) { unload(v); return null; }
    let start = 0, end = Infinity, wantLen = lenSec, holding = !!held;
    v.addEventListener('loadedmetadata', () => {
      const d = v.duration;
      start = startOf(startSec, d);
      end = wantLen > 0 && isFinite(d) && d > start + wantLen + 1 ? start + wantLen : Infinity;
      if (start > 0.01) { try { v.currentTime = start; } catch (e) { /* ignore */ } }
    }, { once: true });
    v.addEventListener('timeupdate', () => { if (v.currentTime > end) { try { v.currentTime = start; } catch (e) { /* ignore */ } } });
    if (!holding) { const p = v.play(); if (p && p.catch) p.catch(() => {}); }
    stats.wakes++;
    let retired = false;
    const h = {
      item, video: v,
      get tex() { return entry.live && entry.confirmed && !entry.stalled ? entry.live : null; },
      get confirmed() { return entry.confirmed && !entry.stalled; },
      get aspect() { return v.videoWidth && v.videoHeight ? v.videoWidth / v.videoHeight : 0; },
      get durationSec() { return isFinite(v.duration) && v.duration > 0 ? v.duration : 0; },
      get through() { return end === Infinity; },
      get held() { return holding; },
      /** What the element itself says about sound, once it has decoded some: true, false or null (cannot tell). */
      get hasAudio() { return elementHasAudio(v); },
      /** Polish round: the longest side this clip reaches its texture at (0 = its own size); the dealer caps a
       *  resting tile's clip at LIVE_CAP.rest and lets the watched one through whole. Read at each upload. */
      cap(maxDim = 0) {
        const m = maxDim > 0 ? maxDim : 0;
        const c = caps.get(v);
        if (c) c.maxDim = m; else if (m > 0) caps.set(v, { maxDim: m, canvas: null, ctx: null });
      },
      get capped() { const c = caps.get(v); return c ? c.maxDim : 0; },
      tick(interval = 1 / 30) {
        if (retired) return;
        entry.tick(interval, !v.paused);
        if (!holding && v.paused && v.readyState >= 2) { const q = v.play(); if (q && q.catch) q.catch(() => {}); }
      },
      go() { if (retired || !holding) return; holding = false; const q = v.play(); if (q && q.catch) q.catch(() => {}); },
      /** Stop and wind back to its start, kept loaded (a claim given back). */
      hold() {
        if (retired) return;
        holding = true;
        whenQuiet(v, () => {
          if (retired || !holding) return;
          try { v.pause(); } catch (e) { /* ignore */ }
          try { if (v.readyState >= 1) v.currentTime = start; } catch (e) { /* ignore */ }
        });
      },
      /** From here on the whole clip, looping only when it ends. */
      playThrough() { wantLen = 0; end = Infinity; },
      retire() { if (retired) return; retired = true; whenQuiet(v, () => entry.retire()); },
    };
    return h;
  }

  /** Wave 3: the bars round a live element's picture, read from the frame it shows now (a melted clip has no
   *  poster to read them from): { crop, aspectScale } or null (no bars, or no frame yet). */
  function padOf(v) {
    if (!v || !(v.readyState >= 2) || v.seeking || !v.videoWidth) return null;
    const inner = padding(v);
    if (inner) stats.padded++;
    return inner;
  }

  /** The frame an element shows now, as a still at most POSTER_MAX px ({ tex, aspect, w, h, dispose() }), or null. */
  function grabFrame(v) {
    try {
      if (!v || !(v.readyState >= 2) || v.seeking) return null;
      const w0 = v.videoWidth || 0, h0 = v.videoHeight || 0;
      if (!w0 || !h0) return null;
      const k = Math.min(1, POSTER_MAX / Math.max(w0, h0));
      const c = document.createElement('canvas');
      c.width = Math.max(2, Math.round(w0 * k)); c.height = Math.max(2, Math.round(h0 * k));
      c.getContext('2d').drawImage(v, 0, 0, c.width, c.height);
      const tex = texOpts(new THREE.CanvasTexture(c));
      stats.grabs++;
      const bytes = texBytes(c.width, c.height);
      memAdd('grabs', bytes);
      let freed = false;
      return { tex, aspect: w0 / h0, w: w0, h: h0, dispose() { if (freed) return; freed = true; memAdd('grabs', -bytes); tex.dispose(); c.width = c.height = 1; } };
    } catch (e) { return null; }
  }

  // ---- a clip's head: its length and whether it carries sound, read without a decoder (clips.js) ----------
  async function readRange(url, from, n) {
    const res = await fetch(url, { headers: { Range: `bytes=${from}-${from + n - 1}` }, credentials: 'same-origin', cache: 'no-store' });
    if (!(res.ok || res.status === 206) || !res.body) throw new Error('head ' + res.status);
    const reader = res.body.getReader();
    const parts = [];
    let got = 0;
    while (got < n) { const r = await reader.read(); if (r.done) break; parts.push(r.value); got += r.value.length; }
    try { await reader.cancel(); } catch (e) { /* ignore */ }
    const b = new Uint8Array(Math.min(got, n));
    let o = 0;
    for (const p of parts) { const take = Math.min(p.length, b.length - o); b.set(p.subarray(0, take), o); o += take; if (o >= b.length) break; }
    return b;
  }
  /** { durationSec, hasAudio, read } of a video item, held in memory only; read false when nothing could be read. */
  async function readHead(item) {
    const t0 = performance.now();
    stats.heads++;
    try {
      let info = parseHead(await readRange(item.url, 0, CLIP.headBytes), 0);
      stats.headReads++;
      if (info && !info.found && info.moovAt > 0 && info.moovAt < 1e12) {
        info = parseHead(await readRange(item.url, info.moovAt, CLIP.moovBytes), info.moovAt);
        stats.headReads++;
      }
      stats.headMs += performance.now() - t0;
      if (!info || !info.found) { stats.headFailed++; return { durationSec: 0, hasAudio: null, read: false }; }
      return { durationSec: info.durationSec || 0, hasAudio: info.hasAudio, read: true };
    } catch (e) { stats.headFailed++; return { durationSec: 0, hasAudio: null, read: false }; }
  }

  // ---- the contract object -------------------------------------------------------------
  const picked = new Map();   // id -> count (lanes' picks)
  function weightedFrom(list, n) {
    const out = [];
    const used = new Set();
    for (let tries = 0; out.length < n && tries < n * 8 && list.length; tries++) {
      const it = list[Math.floor(Math.random() * list.length)];
      if (used.has(it.id) && used.size < list.length) continue;
      used.add(it.id);
      out.push(it);
    }
    return out;
  }

  // ---- wave 4: the dome pool (the kit's /__dome/pool.json), from the niches in niches.js ------------------
  // wave 5: the preset's niches when the page has a preset and the address names none (?niches= wins)
  let niches = readNiches(search);
  let hasAddressNiches = false;
  try { hasAddressNiches = !!new URLSearchParams(search || '').get('niches'); } catch (e) { hasAddressNiches = false; }
  if (!hasAddressNiches && dome && dome.preset && Array.isArray(dome.preset.niches)) {
    const c = cleanNiches(dome.preset.niches);
    if (c.length) niches = c;
  }
  const ids = new Set();
  let asked = new Set();      // wave 5: the niches the server read the list as (`own` expanded), from its last answer
  let gen = 0;                // wave 5: bumped by every niche switch; an answer to an older list is not added
  // ship wave: the seam asks the kit's /__dome/pool.json exactly as before (core/webhost.js poolQuery), or the host
  async function fetchPool(since, want, first = null) {
    return domeHost().pool({ niches, since, want, fill: first ? first.fill : null, wait: first ? first.wait : null });
  }
  function notePool(p) {
    stats.pool.fetched++;
    if (p && p.state) {
      stats.pool.state = p.state;
      if (Array.isArray(p.state.asked)) asked = new Set(p.state.asked.map((x) => String(x).toLowerCase()));
    }
    if (p && p.seq > stats.pool.seq) stats.pool.seq = p.seq;
  }
  const nicheOk = (it) => wantedBy(it, niches, asked);
  const wanted = (it) => nicheOk(it) && sourceAllows(source, it);
  let showingIds = null;   // lane MINE: the ids in `items`, made on demand by media.showing and dropped on any change
  const rekind = () => { showingIds = null; for (const k of Object.keys(byKind)) byKind[k] = items.filter((it) => it.kind === k); };
  function addItems(list) {
    const fresh = list.filter((it) => !ids.has(it.id) && nicheOk(it));
    const shown = [];
    for (const it of fresh) {
      ids.add(it.id);
      if (sourceAllows(source, it)) { items.push(it); byKind[it.kind].push(it); shown.push(it); showingIds = null; } else parked.push(it);   // lane MINE
    }
    return shown;
  }
  /** Wave 5: drop every item the niche list no longer wants (the feed and the clip deck are told by the dealer).
   *  Lane MINE: an item the pictures choice holds back is parked, not dropped; a parked one of an old niche goes. */
  function shed() {
    const keep = items.filter(wanted);
    const gone = items.length - keep.length;
    const parkedBefore = parked.length;
    for (const it of parked) if (!nicheOk(it)) ids.delete(it.id);
    parked = parked.filter(nicheOk);
    if (!gone) return 0;
    for (const it of items) {
      if (wanted(it)) continue;
      if (nicheOk(it)) parked.push(it); else ids.delete(it.id);
    }
    items = keep;
    rekind();
    stats.pictures.parkedDropped += Math.max(0, parkedBefore - parked.length);
    return gone;
  }
  const ownCount = () => items.filter((it) => !it.remote).length + parked.filter((it) => !it.remote).length;
  const remoteCount = () => items.filter((it) => it.remote).length + parked.filter((it) => it.remote && nicheOk(it)).length;
  const isSite = () => { try { return !domeHost().ownFiles; } catch (e) { return false; } };
  const offerNow = () => picturesOffer({ own: ownCount(), remote: remoteCount(), app, site: isSite() });
  let toppingUp = null;
  // lane OWNLATE: the manifest load() read (its web block is where the app's media reading starts), whether the PC's
  // own pictures were in it, and a count bumped by every syncOwn so an answer that came after a newer change is not used
  let loadedM = null;
  let pcIn = false;
  let ownGen = 0;
  /** Lane OWNLATE: an own picture of the CCP app's bridge (core/webhost.js bridgeOwnId gives these ids). */
  const isPcItem = (it) => !!it && !it.remote && typeof it.id === 'string' && it.id.startsWith('pc/');
  /** Lane OWNLATE: the app's media reading for the manifest load() read, the PC's web block laid over it (or not). */
  function readApp(pcWeb) {
    const base = loadedM && typeof loadedM === 'object' && loadedM.web && typeof loadedM.web === 'object' ? loadedM.web : {};
    const web = { ...base, ...(pcWeb && typeof pcWeb === 'object' ? pcWeb : {}) };
    const all = items.concat(parked);
    const pcts = all.filter((it) => it.remote && it.pct > 0 && it.niche == null).map((it) => it.pct);
    return readAppMedia({ web }, stats.pool.state, { site: isSite(), remote: all.filter((it) => it.remote).length, remotePct: pcts.length ? Math.max(...pcts) : null });
  }

  const media = {
    /** Fetch the manifest, and (wave 4) the dome pool's first answer. Returns the counts. */
    async load() {
      // wave 12 (slow fill on a Quest 2): the manifest and the pool's first answer are asked for together, not one
      // after the other, so the first page waits for the slower of the two round trips instead of both
      const host0 = domeHost();
      const withPc = host0.base === 'site' && host0.mode === 'bridge';   // lane OWNLATE: the PC's own pictures asked for now
      const mP = host0.manifest();
      const poolP = fetchPool(0, 0).then((p) => { notePool(p); return p; }, () => { stats.pool.failed++; return null; });
      const m = await mP;
      const pool = await poolP;
      loadedM = m; pcIn = withPc; ownGen++;
      const on = !!(pool && pool.state && pool.state.live);
      stats.pool.on = on;
      const merged = on ? mergeManifests(m, pool) : m;
      if (on) { stats.pool.droppedPosters = merged.droppedPosters; stats.pool.droppedClips = merged.droppedClips; }
      let all = itemsOf(merged);
      // lane MINE: the library the kit stepped aside for "online" (web.own) is still the player's own pictures
      const ownLib = m && m.web && m.web.own;
      if (ownLib) { const have = new Set(all.map((it) => it.id)); for (const it of itemsOf(ownLib)) if (!have.has(it.id)) { all.push(it); have.add(it.id); } }
      const pcts = all.filter((it) => it.remote && it.pct > 0 && it.niche == null).map((it) => it.pct);
      app = readAppMedia(m, pool && pool.state, { site: isSite(), remote: all.filter((it) => it.remote).length, remotePct: pcts.length ? Math.max(...pcts) : null });
      source = null; parked = [];
      items = all;
      source = pickValue(readStoredPictures(storage), offerNow());
      items = all.filter((it) => sourceAllows(source, it));
      parked = all.filter((it) => !sourceAllows(source, it));
      ids.clear();
      for (const it of all) ids.add(it.id);
      rekind();
      return media.counts();
    },
    /** Wave 4: ask the dome pool for what it added since the last answer (and that it should grow to `want`
     *  entries). Resolves to the new items (already in media.items), or [] when there is nothing new. */
    topUp(want = 0) {
      if (!stats.pool.on) return Promise.resolve([]);
      if (source === 'mine') return Promise.resolve([]);   // lane MINE: no Scrolller asks while only the player's own show
      if (toppingUp) return toppingUp;
      const g = gen;
      toppingUp = fetchPool(stats.pool.seq, want).then((p) => {
        if (g !== gen) return [];   // asked for the niches before a switch: the switch's own answer covers it
        notePool(p);
        stats.pool.topUps++;
        const fresh = addItems(itemsOf(p));
        stats.pool.added += fresh.length;
        return fresh;
      }, () => { stats.pool.failed++; return []; }).finally(() => { toppingUp = null; });
      return toppingUp;
    },
    /** Wave 4, the seam a preset uses: the niches the dome pulls (catalog ids, `own` = the owner's own; unknown ids
     *  are skipped, none left is the default). The next top-up asks for them; nothing is shed here (switchNiches
     *  does that). Returns the list in force. */
    setNiches(list) { const c = cleanNiches(list); niches = c.length ? c : NICHES_DEFAULT.slice(); gen++; return niches.slice(); },
    get niches() { return niches.slice(); },
    /** Wave 5: is this item wanted under the niches in force. */
    wanted,
    /**
     * Wave 5, a preset switch: the new niches, the pool's first answer for them (about `fill` entries, waiting at
     * most `waitMs`), and every item of a niche no longer wanted shed. Resolves to { niches, added, shed, ms } or
     * { same: true } when the list names the niches already in force, { off: true } when the dome pool is off
     * (nothing is shed: the dome keeps what it has), or { superseded: true } when another switch came first.
     */
    async switchNiches(list, { fill = 0, waitMs = 8000 } = {}) {
      const c = cleanNiches(list);
      const next = c.length ? c : NICHES_DEFAULT.slice();
      if (sameNiches(next, niches)) return { same: true, niches: niches.slice() };
      niches = next;
      const g = ++gen;
      stats.pool.switches = (stats.pool.switches || 0) + 1;
      // lane MINE: while only the player's own pictures show, a niche switch asks Scrolller for nothing (the top-ups
      // ask for the new niches once the player lets Scrolller back in)
      if (source === 'mine') { shed(); return { same: true, niches: niches.slice() }; }
      if (!stats.pool.on) return { off: true, niches: niches.slice() };
      const t0 = performance.now();
      let p = null;
      try { p = await fetchPool(0, 0, { fill, wait: waitMs }); } catch (e) { stats.pool.failed++; }
      if (g !== gen) return { superseded: true };
      if (p) notePool(p);
      const added = p ? addItems(itemsOf(p)) : [];
      stats.pool.added += added.length;
      // shed only once the new niches have brought something: a pool that answered nothing leaves the dome as it is
      const gone = added.length || items.some((it) => it.remote && it.niche && wanted(it)) ? shed() : 0;
      // the loads still waiting are the old page's (its prefetch, its re-deals): the new page goes first
      const dropped = gone ? dropQueued() : 0;
      stats.pool.staleDropped = (stats.pool.staleDropped || 0) + dropped;
      return { niches: niches.slice(), added, shed: gone, dropped, ms: Math.round(performance.now() - t0) };
    },
    counts() {
      return { items: items.length, stills: byKind.still.length, gifs: byKind.gif.length, videos: byKind.video.length,
        remote: items.filter((i) => i.remote).length };
    },
    /** Lane MINE: is this item among the ones the dome may show now (the pictures pick's set; feed/dealer.js keeps
     *  these through a pick, where a niche switch keeps media.wanted). */
    showing(it) { return !!it && sourceAllows(source, it) && (showingIds || (showingIds = new Set(items.map((x) => x.id)))).has(it.id); },
    /** Lane MINE: the pictures row's state: { value, offer, own, remote, appSource } (counts only). */
    pictures() { return { value: source, offer: offerNow(), own: ownCount(), remote: remoteCount(), appSource: app.appSource }; },
    /**
     * Lane MINE: the player's pictures pick (scrolller | mine | both), stored on this headset. The items it holds back
     * are parked, the ones it lets through again come back; the dome is told through its 'pictures' event with the
     * same { added, shed } a niche switch gives, so the dealer turns the walls over at once (feed/dealer.js) and Play's
     * cards draw from the new set on their next pick. A choice not offered is refused ({ refused: true }).
     */
    setPictures(choice, { save = true } = {}) {
      if (!PICTURES.includes(choice)) return { refused: true };
      const off = offerNow();
      if (!off.choices[choice].on) { stats.pictures.refused++; return { refused: true, why: off.choices[choice].why }; }
      if (save) storePictures(storage, choice);
      if (choice === source) return { same: true, pictures: choice };
      source = choice;
      // only the source moves here: an item the niches hold back stays as it was (load() keeps every item it was
      // handed; the next niche switch sheds what its niches do not want, parked items included)
      const back = parked.filter((it) => sourceAllows(source, it));
      const out = items.filter((it) => !sourceAllows(source, it));
      parked = parked.filter((it) => !sourceAllows(source, it)).concat(out);
      items = items.filter((it) => sourceAllows(source, it)).concat(back);
      rekind();
      const gone = out.length;
      const dropped = gone ? dropQueued() : 0;
      stats.pictures.switches++;
      const r = { pictures: choice, added: back, shed: gone, dropped, ms: 0 };
      if (dome && typeof dome.emit === 'function') { try { dome.emit('pictures', r); } catch (e) { /* a listener never stops the pick */ } }
      return r;
    },
    /**
     * Lane OWNLATE: the CCP app's bridge came on (or went) after load(). On the website the manifest load() read had
     * none of the PC's own pictures when the bridge was not on yet (it turns on at the Enter press or the trust step),
     * so they are asked for once here, when it is on, and join the pictures as load() would have given them: the
     * pictures row offers my media (and both) at once and a stored pick of mine or both takes effect. When the bridge
     * goes, the PC's own pictures leave and the pick falls back as for any pick no longer offered. The dome hears a
     * change through its 'pictures' event, as for a pick. Nothing on the kit (it already is the PC). Resolves
     * { pictures, added, shed, dropped, own } when the set moved, { same: true } when there was nothing to do, or
     * { superseded: true } when a newer change came first.
     */
    async syncOwn() {
      let h = null;
      try { h = domeHost(); } catch (e) { h = null; }
      if (!h || h.base !== 'site') return { same: true };
      const on = h.mode === 'bridge';
      if (on === pcIn) return { same: true };
      pcIn = on;
      const g = ++ownGen;
      let pc = null;
      if (on) {
        try { pc = h.bridge && typeof h.bridge.manifest === 'function' ? await h.bridge.manifest() : null; } catch (e) { pc = null; }
        if (g !== ownGen) return { superseded: true };
        if (!pc) { pcIn = false; stats.pictures.ownFailed = (stats.pictures.ownFailed || 0) + 1; return { same: true }; }
      }
      const fresh = pc ? itemsOf(pc).concat(itemsOf(pc.web && pc.web.own)).filter(isPcItem) : [];
      const before = new Set(items.map((it) => it.id));
      let all = items.concat(parked);
      if (!on) { for (const it of all) if (isPcItem(it)) ids.delete(it.id); all = all.filter((it) => !isPcItem(it)); }
      const have = new Set(all.map((it) => it.id));
      for (const it of fresh) if (!have.has(it.id)) { all.push(it); have.add(it.id); ids.add(it.id); }
      // the app's reading and the pick as load() makes them: the counts over every item, then the stored pick while
      // offered, else the default that mirrors the app
      source = null; parked = []; items = all;
      app = readApp(pc ? pc.web : null);
      source = pickValue(readStoredPictures(storage), offerNow());
      items = all.filter((it) => sourceAllows(source, it));
      parked = all.filter((it) => !sourceAllows(source, it));
      rekind();
      const added = items.filter((it) => !before.has(it.id));
      const now = new Set(items.map((it) => it.id));
      let shed = 0;
      for (const id of before) if (!now.has(id)) shed++;
      const dropped = shed ? dropQueued() : 0;
      stats.pictures.own = { on, pc: fresh.length, shown: items.filter((it) => !it.remote).length };
      // `pictures` is truthy even with no pick in force, so the dealer keeps what media.showing lets through
      const r = { pictures: source || 'all', added, shed, dropped, ms: 0, own: ownCount() };
      if ((added.length || shed) && dome && typeof dome.emit === 'function') { try { dome.emit('pictures', r); } catch (e) { /* a listener never stops this */ } }
      return r;
    },
    /** Lane OWNLATE: whether the PC's own pictures (the CCP app's bridge on the website) are among the items. */
    get pcOn() { return pcIn; },
    get items() { return items; },
    /** The lanes' picker: [{ id, kind, url, posterUrl, remote }], same-origin and texture-safe. Holds the
     *  Scrolller credit for every remote item until release(id). posterUrl is the item itself for a still or a
     *  GIF and null for a video (its first frame is the poster; decode it through a <video>). Lane GIFDOORS: kind
     *  may be a list (['still', 'gif']), and avoid (a Set of ids) leaves those out: [] when nothing else is left. */
    async pick({ kind = 'any', count = 1, avoid = null } = {}) {
      let list = kind === 'any' ? items : Array.isArray(kind) ? kind.flatMap((k) => byKind[k] || []) : (byKind[kind] || []);
      // a WebP found to move still serves whoever paints one picture of it, as before it was looked at
      if (kind === 'still') list = list.concat(byKind.gif.filter((it) => it.moves));
      if (avoid && avoid.size) list = list.filter((it) => !avoid.has(it.id));
      return weightedFrom(list, Math.max(1, count | 0)).map((it) => {
        picked.set(it.id, (picked.get(it.id) || 0) + 1);
        hold(it);
        return { id: it.id, kind: it.kind, url: it.url, posterUrl: it.kind === 'video' ? null : it.url, remote: it.remote };
      });
    },
    release(id) {
      const n = picked.get(id) || 0;
      if (!n) return;
      if (n <= 1) picked.delete(id); else picked.set(id, n - 1);
      const it = items.find((x) => x.id === id);
      if (it) drop(it);
    },
    // ---- for the shell (lane A) ----
    /** Wave 12: a still's source size as read when it was last loaded, [w, h], or null. */
    sizeOf(item) { return (item && sizes.get(item.id)) || null; },
    hold, drop, loadStill, loadPicture, loadGif, capturePoster, wakeVideo, grabFrame, readHead, pauseSoft, padOf,
    gate, maxDecoders, stats,
    // ---- for the flipbook capture (feed/flipbook.js) ----
    makeVideo, unload, startOf, uploadNow, THREE,
    video: videoCounters,
    /** Wave 6: the upload queue (uploads.js): ready(tex, fn) before a tile shows a new texture, warm(tex) ahead. */
    uploads,
    /** Once a frame: the gate unloads what was retired last frame and publishes its numbers; the queue uploads. */
    frame() { soundWait.step(); gate.frame(); uploads.frame(); },
    dispose() { soundWait.flush(); gate.flush(); uploads.flush(); for (const id of [...holds.keys()]) sourceCredit.drop('dome:' + id); holds.clear(); },
  };
  return media;
}
