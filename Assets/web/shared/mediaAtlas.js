/* shared/mediaAtlas.js - the one GPU Media Atlas: preloaded DataArrayTexture for world screens.
 *
 * Renderer-agnostic: imports bare 'three', which every page's importmap points at either the WebGL build
 * (three.module.min.js) or the WebGPU build (three.webgpu.min.js); both re-export the same core texture classes,
 * so WebGLRenderer and WebGPURenderer upload this texture (and its per-layer updates) the same way.
 *
 * Preloads local library, folder, and CORS-clean desktop cached media into a single
 * THREE.DataArrayTexture (tilePx in 128|256|512, flipY: false, SRGBColorSpace;
 * LinearMipmapLinearFilter + generateMipmaps: true + anisotropy: 4 on hardware GPUs,
 * LinearFilter + generateMipmaps: false + anisotropy: 1 on shmCompositor/swRender).
 * Prefers desktop pre-decoded sheets (atlasRoute: /ccp.media-atlas/, or Racing Thoughts' /ccp.race-atlas/ alias)
 * when available and falls back cleanly
 * to cross-platform blob/ImageDecoder/video-poster decoding on web/phone.
 */
import { DataArrayTexture, SRGBColorSpace, LinearFilter, LinearMipmapLinearFilter, ClampToEdgeWrapping } from 'three';

export const ATLAS_BG = '#15121b';
const BG_R = 0x15, BG_G = 0x12, BG_B = 0x1b, BG_A = 0xff;
const VALID_TILE_PX = [128, 256, 512];

export function snapTilePx(px = 256) {
  const n = Number(px) || 256;
  if (VALID_TILE_PX.includes(n)) return n;
  if (n <= 192) return 128;
  if (n <= 384) return 256;
  return 512;
}

export function atlasTierConfig(tier = 'high', { shmCompositor = false, swRender = false } = {}) {
  const t = String(tier || 'high');
  if (t === 'phone') {
    return { maxLayers: 12, tilePx: swRender ? 128 : 256, maxFps: 10, maxGrid: 4 };
  }
  if (shmCompositor || swRender || t === 'mid') {
    return { maxLayers: 24, tilePx: 256, maxFps: 12, maxGrid: 4 };
  }
  return { maxLayers: 32, tilePx: 512, maxFps: 15, maxGrid: 4 };
}

export const MEDIA_ATLAS_ROUTE = '/ccp.media-atlas/';
export const RACE_ATLAS_ROUTE = '/ccp.race-atlas/';
export const SCROLLLER_CREDIT_MARK = 'via Scrolller';

/** True when rawUrl originates from Scrolller (direct host, relay, ephemeral remote temp copy, or scrolller atlas sub-route). */
export function isScrolllerMediaUrl(rawUrl) {
  if (typeof rawUrl !== 'string' || !rawUrl || /^(blob|data):/i.test(rawUrl)) return false;
  try {
    const u = new URL(rawUrl, globalThis.location?.href || 'https://ccp.assets/');
    const h = u.hostname.toLowerCase();
    if (h === 'scrolller.com' || h.endsWith('.scrolller.com')) return true;
    const p = u.pathname;
    if (p.startsWith('/scrolller-media/')
      || p.startsWith('/ccp.race-scrolller/')
      || p.startsWith('/ccp.media-atlas/scrolller/')
      || p.startsWith('/ccp.race-atlas/scrolller/')) {
      return true;
    }
    const base = (p.split('/').pop() || '').toLowerCase();
    return base.startsWith('ccp_temp_remote_');
  } catch {
    return false;
  }
}

/**
 * Does this entry's picture carry the "via Scrolller" strip? The caller's own word wins: a surface that knows the
 * row came from Scrolller passes `credit` (a blob: lease of a byte-cached Scrolller copy says nothing in its URL).
 * Otherwise the URL decides. An entry with no credit and a non-Scrolller URL (the player's own files) gets none.
 */
export function entryWantsCredit(entry, url = '') {
  if (entry && typeof entry.credit === 'string' && entry.credit) return true;
  return isScrolllerMediaUrl(url || entry?.url || '');
}

function drawScrolllerCreditStrip(ctx, x, y, w, h) {
  if (!ctx || !(w >= 8 && h >= 8)) return;
  const stripH = Math.max(8, Math.min(44, Math.round(h * 0.12)));
  ctx.fillStyle = 'rgba(16, 16, 20, 0.74)';
  ctx.fillRect(x, y + h - stripH, w, stripH);
  if (typeof ctx.fillText !== 'function') return;
  const fontSize = Math.max(6, Math.round(stripH * 0.6));
  ctx.fillStyle = 'rgba(255, 255, 255, 0.94)';
  ctx.font = `600 ${fontSize}px system-ui, "Segoe UI", sans-serif`;
  ctx.textAlign = 'center';
  ctx.textBaseline = 'middle';
  ctx.fillText(SCROLLLER_CREDIT_MARK, x + w * 0.5, y + h - stripH * 0.5, w * 0.88);
}

/**
 * Derive the desktop atlas URL (pre-decoded sprite/poster tiles) for a media URL, on `route`
 * (/ccp.media-atlas/ by default; WebAssetServer serves /ccp.race-atlas/ as the same handler).
 * Returns null when the URL does not originate from desktop ccp.assets / ccp.race-folder.
 */
export function deriveMediaAtlasUrl(rawUrl, tilePx = 256, { route = MEDIA_ATLAS_ROUTE } = {}) {
  if (typeof rawUrl !== 'string' || !rawUrl || /^(blob|data):/i.test(rawUrl)) return null;
  const px = snapTilePx(tilePx);
  let u;
  try {
    u = new URL(rawUrl, globalThis.location?.href || 'https://ccp.assets/');
  } catch {
    return null;
  }
  const token = u.searchParams.get('ccp_t');
  const suffix = '?px=' + px + (token ? '&ccp_t=' + encodeURIComponent(token) : '');
  const base = u.origin + '/' + String(route || MEDIA_ATLAS_ROUTE).replace(/^\/+|\/+$/g, '') + '/';
  if (u.pathname.startsWith('/ccp.race-folder/')) {
    const rest = u.pathname.slice('/ccp.race-folder/'.length).replace(/^\/+/, '');
    if (!rest) return null;
    return `${base}folder/${rest}${suffix}`;
  }
  if (u.pathname.startsWith('/ccp.tc-folder/')) {
    const rest = u.pathname.slice('/ccp.tc-folder/'.length).replace(/^\/+/, '');
    if (!rest) return null;
    return `${base}tc-folder/${rest}${suffix}`;
  }
  if (u.pathname.startsWith('/ccp.race-scrolller/')) {
    const rest = u.pathname.slice('/ccp.race-scrolller/'.length).replace(/^\/+/, '');
    if (!rest) return null;
    return `${base}scrolller/${rest}${suffix}`;
  }
  if (u.pathname.startsWith('/ccp.assets/')) {
    const rest = u.pathname.slice('/ccp.assets/'.length).replace(/^\/+/, '');
    if (!rest) return null;
    return `${base}assets/${rest}${suffix}`;
  }
  if (u.origin === 'https://ccp.assets') {
    const rest = u.pathname.replace(/^\/+/, '');
    if (!rest) return null;
    return `${base}assets/${rest}${suffix}`;
  }
  return null;
}

/** Racing Thoughts' original name: the same URL on /ccp.race-atlas/. */
export function deriveRaceAtlasUrl(rawUrl, tilePx = 256) {
  return deriveMediaAtlasUrl(rawUrl, tilePx, { route: RACE_ATLAS_ROUTE });
}

function fillCabinetBg(data) {
  for (let i = 0; i < data.length; i += 4) {
    data[i] = BG_R;
    data[i + 1] = BG_G;
    data[i + 2] = BG_B;
    data[i + 3] = BG_A;
  }
}

function inspectRgbaHealth(rgba) {
  if (!rgba || rgba.length < 4) return { meanLuma: 0, maxAlpha: 0, nonBgPixels: 0, channelSpan: 0 };
  const pxCount = rgba.length >> 2;
  const stride = Math.max(1, Math.floor(pxCount / 4096)) * 4;
  let lumaSum = 0;
  let samples = 0;
  let maxAlpha = 0;
  let nonBgPixels = 0;
  let minR = 255, maxR = 0, minG = 255, maxG = 0, minB = 255, maxB = 0;
  for (let i = 0; i < rgba.length; i += stride) {
    const r = rgba[i], g = rgba[i + 1], b = rgba[i + 2], a = rgba[i + 3];
    if (a > maxAlpha) maxAlpha = a;
    if (r < minR) minR = r;
    if (r > maxR) maxR = r;
    if (g < minG) minG = g;
    if (g > maxG) maxG = g;
    if (b < minB) minB = b;
    if (b > maxB) maxB = b;
    if (Math.abs(r - BG_R) > 4 || Math.abs(g - BG_G) > 4 || Math.abs(b - BG_B) > 4) nonBgPixels++;
    lumaSum += 0.2126 * r + 0.7152 * g + 0.0722 * b;
    samples++;
  }
  const channelSpan = samples ? Math.max(maxR - minR, maxG - minG, maxB - minB) : 0;
  return { meanLuma: samples ? lumaSum / samples : 0, maxAlpha, nonBgPixels, channelSpan };
}

function defaultMakeCanvas(doc) {
  return (w, h) => {
    const c = doc?.createElement ? doc.createElement('canvas') : null;
    if (!c) return null;
    c.width = w;
    c.height = h;
    return c;
  };
}

function defaultMakeVideo(doc) {
  return () => {
    const v = doc?.createElement ? doc.createElement('video') : null;
    if (!v) return null;
    v.muted = true;
    v.defaultMuted = true;
    v.playsInline = true;
    v.preload = 'auto';
    v.crossOrigin = 'anonymous';
    return v;
  };
}

function makeStillFromCanvas(srcCanvas, aspect, makeCanvas, maxEdge = 256, cellCols = 1) {
  const srcW = srcCanvas.width || 1;
  const srcH = srcCanvas.height || 1;
  const cols = Math.max(1, cellCols | 0);
  const cellW = srcW / cols;
  const cellH = srcH / cols;
  const a = Number.isFinite(aspect) && aspect > 0 ? aspect : 1;
  const k = Math.min(1, maxEdge / Math.max(cellW, cellH, 1));
  const w = Math.max(1, Math.round((a >= 1 ? cellW : cellW * a) * k));
  const h = Math.max(1, Math.round((a >= 1 ? cellH / a : cellH) * k));
  const out = makeCanvas(w, h);
  if (!out) return null;
  const ctx = out.getContext?.('2d', { alpha: false });
  if (!ctx) return null;
  ctx.fillStyle = ATLAS_BG;
  ctx.fillRect(0, 0, w, h);
  ctx.drawImage(srcCanvas, 0, 0, cellW, cellH, 0, 0, w, h);
  return out;
}

function headerNum(headers, name, fallback) {
  const raw = headers?.get?.(name);
  if (raw == null || raw === '') return fallback;
  const n = Number(raw);
  return Number.isFinite(n) ? n : fallback;
}

function isGifSource(entry, blob) {
  const type = String(blob?.type || entry?.file?.type || '').toLowerCase();
  if (type === 'image/gif') return true;
  const ref = String(entry?.file?.name || entry?.url || '');
  return /\.gif($|[?#])/i.test(ref);
}

export function createMediaAtlas({
  tier = () => 'high',
  shmCompositor = () => false,
  swRender = () => false,
  document: doc = globalThis.document,
  fetch: fetchFn = globalThis.fetch,
  createImageBitmap: bitmapFn = globalThis.createImageBitmap,
  ImageDecoder: DecoderCtor = globalThis.ImageDecoder,
  makeCanvas = defaultMakeCanvas(doc),
  makeVideo = defaultMakeVideo(doc),
  makeImage = () => (typeof Image === 'function' ? new Image() : doc?.createElement?.('img') || null),
  createURL = (b) => URL.createObjectURL(b),
  revokeURL = (u) => { try { URL.revokeObjectURL(u); } catch { /* ignore */ } },
  concurrency = 4,
  timeoutMs = 4000,
  minInitialReady = 6,
  turnS = 7,
  atlasRoute = MEDIA_ATLAS_ROUTE,
} = {}) {
  const readTier = () => (typeof tier === 'function' ? tier() : tier) || 'high';
  const readShm = () => !!(typeof shmCompositor === 'function' ? shmCompositor() : shmCompositor);
  const readSw = () => !!(typeof swRender === 'function' ? swRender() : swRender);

  const isLinuxWebKit = (() => {
    const ua = String(globalThis.navigator?.userAgent || '');
    return /Linux/.test(ua) && /AppleWebKit\//.test(ua) && !/(Chrome|Chromium|Edg|Firefox)\//.test(ua);
  })();
  const isShmOrSw = readShm() || readSw() || isLinuxWebKit;
  const cfg = atlasTierConfig(readTier(), { shmCompositor: isShmOrSw, swRender: readSw() });
  const tilePx = cfg.tilePx;
  const maxLayers = cfg.maxLayers;
  const layerBytes = tilePx * tilePx * 4;

  const data = new Uint8Array(layerBytes * maxLayers);
  fillCabinetBg(data);

  const useMipmaps = !isShmOrSw;
  const texture = new DataArrayTexture(data, tilePx, tilePx, maxLayers);
  texture.flipY = false;
  texture.colorSpace = SRGBColorSpace;
  texture.minFilter = useMipmaps ? LinearMipmapLinearFilter : LinearFilter;
  texture.magFilter = LinearFilter;
  texture.anisotropy = useMipmaps ? 4 : 1;
  texture.wrapS = ClampToEdgeWrapping;
  texture.wrapT = ClampToEdgeWrapping;
  texture.generateMipmaps = useMipmaps;
  texture.clearLayerUpdates?.();
  // Initial full allocation upload MUST leave layerUpdates empty (SPEC Sec 9.1).
  texture.needsUpdate = true;

  let scratch = makeCanvas(tilePx, tilePx);
  let scratchCtx = scratch?.getContext?.('2d', { willReadFrequently: true, alpha: false }) || null;

  let disposed = false;
  let initialUploaded = false;
  let framesSeen = 0;
  let epoch = 0;
  let version = 0;
  let readyLayers = [];
  const layers = new Array(maxLayers).fill(null);
  let stillList = [];
  let sourceEntries = [];
  let rotateQueue = [];
  let rotateCursor = 0;
  let turnTimer = 0;
  let rotating = false;
  let videoQueueTail = Promise.resolve();

  function confirmInitialUpload() {
    initialUploaded = true;
  }

  /**
   * Synchronous rasterize + still extraction (zero awaits inside, so concurrent workers
   * never interleave across scratchCtx fillRect/drawImage/getImageData).
   */
  function rasterizeSync(drawable, w = tilePx, h = tilePx, srcW = drawable.width, srcH = drawable.height, aspect = 1, cellCols = 1, { allowFlat = false, bakeCredit = false } = {}) {
    if (!scratch || !scratchCtx) {
      return { rgba: new Uint8Array(layerBytes), stillCanvas: null, meanLuma: 0, maxAlpha: 255, nonBgPixels: 0, channelSpan: 0 };
    }
    if (scratch.width !== w || scratch.height !== h) {
      scratch.width = w;
      scratch.height = h;
    }
    scratchCtx.fillStyle = ATLAS_BG;
    scratchCtx.fillRect(0, 0, w, h);
    scratchCtx.drawImage(drawable, 0, 0, srcW || w, srcH || h, 0, 0, w, h);
    if (bakeCredit) {
      const cols = Math.max(1, cellCols | 0);
      const cw = w / cols;
      const ch = h / cols;
      for (let r = 0; r < cols; r++) {
        for (let c = 0; c < cols; c++) drawScrolllerCreditStrip(scratchCtx, c * cw, r * ch, cw, ch);
      }
    }
    const raw = scratchCtx.getImageData(0, 0, w, h).data;
    const rgba = raw instanceof Uint8Array ? new Uint8Array(raw) : Uint8Array.from(raw);
    const { meanLuma, maxAlpha, nonBgPixels, channelSpan } = inspectRgbaHealth(rgba);
    if (maxAlpha === 0) throw new Error('zero canvas readback');
    if (!allowFlat && nonBgPixels === 0 && channelSpan < 6) throw new Error('empty canvas readback');
    const stillCanvas = makeStillFromCanvas(scratch, aspect, makeCanvas, 256, cellCols);
    return { rgba, stillCanvas, meanLuma, maxAlpha, nonBgPixels, channelSpan };
  }

  async function fetchWithTimeout(url, ms) {
    if (typeof fetchFn !== 'function') throw new Error('fetch unavailable');
    const ac = typeof AbortController === 'function' ? new AbortController() : null;
    const timer = setTimeout(() => ac?.abort(), ms);
    try {
      return await fetchFn(url, ac ? { signal: ac.signal } : undefined);
    } finally {
      clearTimeout(timer);
    }
  }

  async function decodeImageDimensions(blob) {
    const url = createURL(blob);
    const img = makeImage();
    if (!img) {
      revokeURL(url);
      throw new Error('image unavailable');
    }
    img.crossOrigin = 'anonymous';
    img.decoding = 'async';
    try {
      await new Promise((resolve, reject) => {
        const timer = setTimeout(() => reject(new Error('image probe timeout')), timeoutMs);
        const ok = () => { clearTimeout(timer); resolve(); };
        const fail = () => { clearTimeout(timer); reject(new Error('image probe error')); };
        img.onload = ok;
        img.onerror = fail;
        img.src = url;
        if (typeof img.decode === 'function') img.decode().then(ok, () => {});
        if (img.complete && img.naturalWidth > 0) ok();
      });
      const w = img.naturalWidth || img.width || tilePx;
      const h = img.naturalHeight || img.height || tilePx;
      return { img, url, width: w, height: h, aspect: w / Math.max(1, h) };
    } catch (e) {
      try { img.removeAttribute?.('src'); } catch { /* ignore */ }
      revokeURL(url);
      throw e;
    }
  }

  async function decodeGifFrames(blob, entry, sourceUrl = '') {
    if (typeof DecoderCtor !== 'function') return null;
    const bakeCredit = entryWantsCredit(entry, sourceUrl);
    let decoder = null;
    // Use a per-decode local canvas so concurrent workers never overwrite each other across await boundaries.
    let gifCanvas = makeCanvas(tilePx, tilePx);
    const gifCtx = gifCanvas?.getContext?.('2d', { willReadFrequently: true, alpha: false }) || null;
    if (!gifCanvas || !gifCtx) return null;
    try {
      const buf = await blob.arrayBuffer();
      decoder = new DecoderCtor({ data: buf, type: blob.type || entry?.file?.type || 'image/gif' });
      await decoder.tracks.ready;
      const track = decoder.tracks?.selectedTrack;
      const total = Math.max(1, track?.frameCount | 0);
      if (total <= 1) return null;
      const maxFrames = Math.min(16, total);
      const cols = 4;
      const cellPx = Math.max(1, Math.floor(tilePx / cols));
      gifCtx.fillStyle = ATLAS_BG;
      gifCtx.fillRect(0, 0, tilePx, tilePx);

      let aspect = 1;
      let durationUsSum = 0;
      let sampled = 0;
      for (let slot = 0; slot < maxFrames; slot++) {
        const frameIdx = maxFrames === total ? slot : Math.min(total - 1, Math.floor((slot * total) / maxFrames));
        const res = await decoder.decode({ frameIndex: frameIdx, completeFramesOnly: true });
        const frame = res?.image;
        if (!frame) continue;
        try {
          if (slot === 0) {
            const fw = frame.displayWidth || frame.codedWidth || tilePx;
            const fh = frame.displayHeight || frame.codedHeight || tilePx;
            aspect = fw / Math.max(1, fh);
          }
          const dUs = frame.duration > 10000 ? frame.duration : 100000;
          durationUsSum += dUs;
          const col = slot % cols;
          const row = Math.floor(slot / cols);
          gifCtx.drawImage(frame, col * cellPx, row * cellPx, cellPx, cellPx);
          if (bakeCredit) drawScrolllerCreditStrip(gifCtx, col * cellPx, row * cellPx, cellPx, cellPx);
          sampled++;
        } finally {
          frame.close?.();
        }
      }
      if (!sampled) return null;
      const avgSec = durationUsSum > 0 ? (durationUsSum / sampled) / 1e6 : 0.1;
      const scaleStep = total / sampled;
      const rawFps = 1 / Math.max(0.03, avgSec * scaleStep);
      const fps = Math.max(0.5, Math.min(cfg.maxFps, Math.round(rawFps * 100) / 100));
      const raw = gifCtx.getImageData(0, 0, tilePx, tilePx).data;
      const rgba = raw instanceof Uint8Array ? new Uint8Array(raw) : Uint8Array.from(raw);
      const { maxAlpha, nonBgPixels, channelSpan } = inspectRgbaHealth(rgba);
      if (maxAlpha === 0) throw new Error('zero canvas readback');
      if (nonBgPixels === 0 && channelSpan < 6) throw new Error('empty canvas readback');
      const stillCanvas = makeStillFromCanvas(gifCanvas, aspect, makeCanvas, 256, cols);
      return { rgba, aspect, cols, frames: sampled, fps, stillCanvas, isVideo: false, videoUrl: '' };
    } catch {
      return null;
    } finally {
      try { decoder?.close?.(); } catch { /* ignore */ }
      try { if (gifCanvas) gifCanvas.width = gifCanvas.height = 1; } catch { /* ignore */ }
      gifCanvas = null;
    }
  }

  function seekVideoTo(video, targetSec, ms = 800) {
    return new Promise((resolve) => {
      if (typeof video.addEventListener !== 'function') { resolve(); return; }
      let done = false;
      const finish = () => {
        if (done) return;
        done = true;
        clearTimeout(t);
        video.removeEventListener?.('seeked', finish);
        video.removeEventListener?.('error', finish);
        resolve();
      };
      const t = setTimeout(finish, ms);
      video.addEventListener('seeked', finish, { once: true });
      video.addEventListener('error', finish, { once: true });
      try { video.currentTime = targetSec; } catch { finish(); }
    });
  }

  function decodeVideoPosterSerialized(url, bakeCredit = isScrolllerMediaUrl(url)) {
    const run = () => new Promise((resolve, reject) => {
      const video = makeVideo();
      if (!video) { reject(new Error('video unavailable')); return; }
      let done = false;
      const finish = (err, val) => {
        if (done) return;
        done = true;
        clearTimeout(timer);
        try {
          video.pause?.();
          video.removeAttribute?.('src');
          video.load?.();
        } catch { /* ignore */ }
        if (err) reject(err);
        else resolve(val);
      };
      const timer = setTimeout(() => finish(new Error('video poster timeout')), timeoutMs);
      const grabFrame = async (vw, vh, aspect) => {
        let bmp = null;
        if (typeof bitmapFn === 'function') {
          bmp = await bitmapFn(video, { resizeWidth: tilePx, resizeHeight: tilePx, resizeQuality: 'medium' }).catch(() => null);
        }
        try {
          return rasterizeSync(bmp || video, tilePx, tilePx, bmp ? tilePx : vw, bmp ? tilePx : vh, aspect, 1, {
            allowFlat: true,
            bakeCredit,
          });
        } finally {
          bmp?.close?.();
        }
      };
      const capture = async () => {
        try {
          const vw = video.videoWidth || 16;
          const vh = video.videoHeight || 9;
          if (!(vw > 0 && vh > 0)) throw new Error('empty video dimensions');
          const aspect = vw / vh;
          let best = await grabFrame(vw, vh, aspect);
          const dur = Number.isFinite(video.duration) && video.duration > 0 ? video.duration : 0;
          const isPoor = (b) => b.meanLuma < 12 || (b.nonBgPixels === 0 && b.channelSpan < 6);
          if (isPoor(best) && dur > 0.15) {
            const rawTargets = [Math.min(1.5, Math.max(0.2, dur * 0.1)), dur * 0.25, dur * 0.5];
            const candidates = [];
            for (const sec of rawTargets) {
              const clamped = Math.max(0.05, Math.min(dur - 0.05, sec));
              if (!candidates.some((x) => Math.abs(x - clamped) < 0.05)) candidates.push(clamped);
            }
            for (const sec of candidates) {
              if (done) return;
              await seekVideoTo(video, sec, 800);
              if (done) return;
              const next = await grabFrame(vw, vh, aspect);
              if ((isPoor(best) && !isPoor(next)) || next.meanLuma > best.meanLuma) best = next;
              if (!isPoor(best)) break;
            }
          }
          if (best.nonBgPixels === 0 && best.channelSpan < 6) throw new Error('empty video readback');
          finish(null, { rgba: best.rgba, aspect, cols: 1, frames: 1, fps: 0, stillCanvas: best.stillCanvas, isVideo: true, videoUrl: url });
        } catch (e) {
          finish(e);
        }
      };
      if (video.readyState >= 2 && video.videoWidth > 0) {
        void capture();
        return;
      }
      video.addEventListener?.('loadeddata', () => { void capture(); }, { once: true });
      video.addEventListener?.('error', () => finish(new Error('video error')), { once: true });
      video.onerror = () => finish(new Error('video error'));
      video.src = url;
    });
    const next = videoQueueTail.then(run, run);
    videoQueueTail = next.catch(() => {});
    return next;
  }

  async function decodeImageBlob(blob, entry, sourceUrl = '') {
    const creditUrl = sourceUrl || entry?.url || '';
    if (isGifSource(entry, blob)) {
      const animated = await decodeGifFrames(blob, entry, creditUrl);
      if (animated) return animated;
    }
    const probe = await decodeImageDimensions(blob);
    let bmp = null;
    try {
      if (typeof bitmapFn === 'function') {
        bmp = await bitmapFn(probe.img, { resizeWidth: tilePx, resizeHeight: tilePx, resizeQuality: 'medium' }).catch(() => null);
      }
      const { rgba, stillCanvas } = rasterizeSync(bmp || probe.img, tilePx, tilePx, bmp ? tilePx : probe.width, bmp ? tilePx : probe.height, probe.aspect, 1, {
        bakeCredit: entryWantsCredit(entry, creditUrl),
      });
      return {
        rgba,
        aspect: probe.aspect,
        cols: 1,
        frames: 1,
        fps: 0,
        stillCanvas,
        isVideo: entry.kind === 'video',
        videoUrl: entry.kind === 'video' ? sourceUrl : '',
      };
    } finally {
      bmp?.close?.();
      try { probe.img.removeAttribute?.('src'); } catch { /* ignore */ }
      revokeURL(probe.url);
    }
  }

  async function decodeFromAtlasEndpoint(atlasUrl, rawUrl, entry) {
    const res = await fetchWithTimeout(atlasUrl, timeoutMs);
    if (!res || !res.ok) throw new Error('atlas http ' + (res?.status || 0));
    const frames = Math.max(1, Math.min(16, Math.round(headerNum(res.headers, 'x-atlas-frames', 1))));
    const cols = Math.max(1, Math.min(4, Math.round(headerNum(res.headers, 'x-atlas-cols', frames > 1 ? 4 : 1))));
    const fps = frames > 1 ? Math.max(0.5, Math.min(cfg.maxFps, headerNum(res.headers, 'x-atlas-fps', 10))) : 0;
    const aspect = Math.max(0.1, Math.min(10, headerNum(res.headers, 'x-atlas-aspect', 1)));
    const serverCredited = Boolean(res.headers?.get?.('x-atlas-credit'));
    const bakeCredit = !serverCredited && entryWantsCredit(entry, rawUrl);
    const blob = await res.blob();
    let bmp = null;
    let out;
    try {
      if (typeof bitmapFn === 'function') {
        bmp = await bitmapFn(blob, { resizeWidth: tilePx, resizeHeight: tilePx, resizeQuality: 'medium' }).catch(() => null);
      }
      if (bmp) {
        out = rasterizeSync(bmp, tilePx, tilePx, bmp.width || tilePx, bmp.height || tilePx, aspect, cols, { bakeCredit });
      } else {
        const probe = await decodeImageDimensions(blob);
        try {
          out = rasterizeSync(probe.img, tilePx, tilePx, probe.width, probe.height, aspect, cols, { bakeCredit });
        } finally {
          try { probe.img.removeAttribute?.('src'); } catch { /* ignore */ }
          revokeURL(probe.url);
        }
      }
    } finally {
      bmp?.close?.();
    }
    return {
      rgba: out.rgba,
      aspect,
      cols,
      frames,
      fps,
      stillCanvas: out.stillCanvas,
      isVideo: entry.kind === 'video',
      videoUrl: entry.kind === 'video' ? rawUrl : '',
    };
  }

  async function decodeEntry(entry) {
    let tempUrl = '';
    const rawUrl = entry.url || (entry.file ? (tempUrl = createURL(entry.file)) : '');
    if (!rawUrl && !entry.file) throw new Error('empty media entry');
    let keepTempUrl = false;
    try {
      const atlasUrl = deriveMediaAtlasUrl(rawUrl, tilePx, { route: atlasRoute });
      if (atlasUrl && typeof fetchFn === 'function') {
        try {
          return await decodeFromAtlasEndpoint(atlasUrl, rawUrl, entry);
        } catch {
          // Graceful fallback to raw URL / local blob decode when endpoint is absent or fails.
        }
      }
      if (entry.kind === 'video') {
        let tile = null;
        if (entry.poster) {
          try {
            const pRes = await fetchWithTimeout(entry.poster, timeoutMs);
            if (pRes?.ok) {
              const pBlob = await pRes.blob();
              tile = await decodeImageBlob(pBlob, entry, rawUrl);
            }
          } catch { /* fallback to video element poster capture */ }
        }
        if (!tile) tile = await decodeVideoPosterSerialized(rawUrl, entryWantsCredit(entry, rawUrl));
        if (tempUrl && tile && tile.videoUrl === tempUrl) {
          tile.ownedBlobUrl = tempUrl;
          keepTempUrl = true;
        }
        return tile;
      }
      const blob = entry.file instanceof Blob ? entry.file : await (async () => {
        const res = await fetchWithTimeout(rawUrl, timeoutMs);
        if (!res || !res.ok) throw new Error('media http ' + (res?.status || 0));
        return res.blob();
      })();
      return await decodeImageBlob(blob, entry, rawUrl);
    } finally {
      if (tempUrl && !keepTempUrl) revokeURL(tempUrl);
    }
  }

  function writeLayer(layerIndex, tile, entry) {
    if (disposed || layerIndex < 0 || layerIndex >= maxLayers || !tile?.rgba) return;
    const { meanLuma, maxAlpha, nonBgPixels, channelSpan } = inspectRgbaHealth(tile.rgba);
    const prevOwned = layers[layerIndex]?.ownedBlobUrl || '';
    if (prevOwned && prevOwned !== tile.ownedBlobUrl) revokeURL(prevOwned);
    const offset = layerIndex * layerBytes;
    if (tile.rgba.length === layerBytes) {
      data.set(tile.rgba, offset);
    } else {
      data.set(tile.rgba.subarray(0, Math.min(layerBytes, tile.rgba.length)), offset);
    }
    const empty = maxAlpha > 0 && nonBgPixels === 0 && channelSpan < 6;
    layers[layerIndex] = {
      layer: layerIndex,
      url: entry.url || '',
      kind: entry.kind || 'image',
      aspect: Number.isFinite(tile.aspect) && tile.aspect > 0 ? tile.aspect : 1,
      cols: Math.max(1, tile.cols | 0),
      frames: Math.max(1, tile.frames | 0),
      fps: Math.max(0, Number(tile.fps) || 0),
      stillCanvas: tile.stillCanvas || null,
      isVideo: !!tile.isVideo,
      videoUrl: tile.videoUrl || '',
      credit: entryWantsCredit(entry, entry.url || tile.videoUrl || '') ? 'scrolller' : '',
      ownedBlobUrl: tile.ownedBlobUrl || '',
      meanLuma,
      zero: maxAlpha === 0,
      empty,
      dark: maxAlpha > 0 && meanLuma < 12,
    };
    readyLayers = layers.filter(Boolean);
    stillList = readyLayers.map((l) => l.stillCanvas).filter(Boolean);
    if (initialUploaded) {
      texture.addLayerUpdate(layerIndex);
    }
    texture.needsUpdate = true;
    version++;
  }

  function normalizeEntries(entries) {
    const out = [], seen = new Set();
    for (const item of entries || []) {
      if (!item) continue;
      const kind = item.kind === 'video' ? 'video' : 'image';
      const url = typeof item.url === 'string' ? item.url : '';
      const file = item.file || null;
      const poster = typeof item.poster === 'string' ? item.poster : '';
      // The caller's credit rides with the entry: a blob: lease of a Scrolller copy cannot be told apart by its URL.
      const credit = typeof item.credit === 'string' ? item.credit : '';
      const key = url || (file ? `${file.name}:${file.size}:${file.lastModified}` : '');
      if (!key || seen.has(key)) continue;
      seen.add(key);
      out.push({ url, kind, file, poster, credit });
    }
    return out;
  }

  function clear() {
    epoch++;
    initialUploaded = false;
    framesSeen = 0;
    rotating = false;
    sourceEntries = [];
    rotateQueue = [];
    rotateCursor = 0;
    turnTimer = 0;
    for (const l of layers) if (l?.ownedBlobUrl) revokeURL(l.ownedBlobUrl);
    layers.fill(null);
    readyLayers = [];
    stillList = [];
    fillCabinetBg(data);
    texture.clearLayerUpdates?.();
    texture.needsUpdate = true;
    version++;
  }

  function setSources(entries = []) {
    const list = normalizeEntries(entries);
    clear();
    sourceEntries = list;
    if (!list.length || disposed) {
      return Promise.resolve({ ready: 0, total: 0 });
    }
    const myEpoch = epoch;
    const initialList = list.slice(0, maxLayers);
    rotateQueue = list.slice(maxLayers);
    const targetInitial = Math.min(minInitialReady, initialList.length);
    let nextCursor = 0;
    let initialSettled = false;
    let resolveInitial;
    const initialPromise = new Promise((res) => { resolveInitial = res; });

    const maybeResolve = (force = false) => {
      if (initialSettled) return;
      if (myEpoch !== epoch || disposed || readyLayers.length >= targetInitial || force) {
        initialSettled = true;
        resolveInitial({ ready: readyLayers.length, total: list.length });
      }
    };

    const workerCount = Math.max(1, Math.min(concurrency, initialList.length));
    const workers = Array.from({ length: workerCount }, async () => {
      while (!disposed && myEpoch === epoch) {
        const idx = nextCursor++;
        if (idx >= initialList.length) break;
        const entry = initialList[idx];
        try {
          const tile = await decodeEntry(entry);
          if (disposed || myEpoch !== epoch) {
            if (tile?.ownedBlobUrl) revokeURL(tile.ownedBlobUrl);
            break;
          }
          writeLayer(idx, tile, entry);
          maybeResolve(false);
        } catch {
          // Skip unready/broken entries; progressive layer fill covers remaining slots.
        }
      }
    });
    Promise.all(workers).then(() => maybeResolve(true), () => maybeResolve(true));
    return initialPromise;
  }

  function slotBinding(slotIndex = 0) {
    if (!readyLayers.length) return { layer: 0, aspect: 1, cols: 1, frames: 1, fps: 0 };
    const picked = readyLayers[Math.abs(Math.trunc(slotIndex)) % readyLayers.length];
    return {
      layer: picked.layer,
      aspect: picked.aspect,
      cols: picked.cols,
      frames: picked.frames,
      fps: picked.fps,
    };
  }

  function update(dt = 0) {
    if (disposed || !readyLayers.length) return;
    if (!initialUploaded) {
      framesSeen++;
      if (framesSeen >= 2) initialUploaded = true;
    }
    if (!rotateQueue.length || rotating || !(dt > 0)) return;
    turnTimer += dt;
    if (turnTimer < turnS) return;
    turnTimer = 0;
    const entry = rotateQueue[rotateCursor % rotateQueue.length];
    const targetLayer = rotateCursor % maxLayers;
    rotateCursor++;
    const myEpoch = epoch;
    rotating = true;
    void decodeEntry(entry).then((tile) => {
      if (!disposed && myEpoch === epoch) writeLayer(targetLayer, tile, entry);
      else if (tile?.ownedBlobUrl) revokeURL(tile.ownedBlobUrl);
    }, () => {}).finally(() => { rotating = false; });
  }

  return {
    texture,
    tilePx,
    maxLayers,
    get version() { return version; },
    get ready() { return readyLayers.length > 0; },
    get readyCount() { return readyLayers.length; },
    get totalCount() { return sourceEntries.length; },
    get stillCount() { return stillList.length; },
    get initialUploaded() { return initialUploaded; },
    confirmInitialUpload,
    setSources,
    slotBinding,
    writeLayer,
    stillFor(seed = 0) {
      if (!stillList.length) return null;
      return stillList[Math.abs(Math.trunc(seed)) % stillList.length] || null;
    },
    videoEntries() {
      return readyLayers.filter((l) => l.isVideo && l.videoUrl).map((l) => ({ layer: l.layer, url: l.videoUrl, aspect: l.aspect, credit: l.credit || '' }));
    },
    clear,
    update,
    stats() {
      let populatedLayers = 0, darkLayers = 0, emptyLayers = 0, zeroLayers = 0;
      for (let i = 0; i < maxLayers; i++) {
        const l = layers[i];
        if (!l) continue;
        populatedLayers++;
        if (l.zero) zeroLayers++;
        else if (l.empty) emptyLayers++;
        else if (l.dark) darkLayers++;
      }
      return {
        tilePx,
        maxLayers,
        populatedLayers,
        darkLayers,
        emptyLayers,
        zeroLayers,
        totalEntries: sourceEntries.length,
        initialUploaded,
      };
    },
    dispose() {
      if (disposed) return;
      disposed = true;
      epoch++;
      for (const l of layers) if (l?.ownedBlobUrl) revokeURL(l.ownedBlobUrl);
      texture.dispose();
      if (scratch) { scratch.width = scratch.height = 1; scratch = null; scratchCtx = null; }
      for (const c of stillList) { try { c.width = c.height = 1; } catch { /* ignore */ } }
      stillList = [];
      readyLayers = [];
      layers.fill(null);
    },
  };
}
