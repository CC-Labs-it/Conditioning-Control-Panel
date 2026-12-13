/* shared/mediaBudget.js - the one active GIF/video DOM budget, pooling, and first-frame rasterization.
 *
 * Keeps WebKitGTK from spawning dozens of concurrent GStreamer playbin3 pipelines or decoding
 * scores of animated GIFs simultaneously on the compositor thread. All 2D canvas rasterization
 * lives here so render/webMediaScreens.js stays free of canvas readback or network calls.
 */

export const MEDIA_BUDGET_TIERS = Object.freeze({
  high: Object.freeze({
    maxAnimGifs: 10,
    maxVideos: 4,
    maxSpareVideos: 2,
    videoSwapCooldownS: 0.4,
    videoOpenGapS: 0.05,
    maxDomPanels: 64,
    stillMaxEdge: 512,
  }),
  mid: Object.freeze({
    maxAnimGifs: 5,
    maxVideos: 4,
    maxSpareVideos: 1,
    videoSwapCooldownS: 0.8,
    videoOpenGapS: 0.15,
    maxDomPanels: 48,
    stillMaxEdge: 448,
  }),
  shm: Object.freeze({
    maxAnimGifs: 2,
    maxVideos: 2,
    maxSpareVideos: 0,
    videoSwapCooldownS: 2.0,
    videoOpenGapS: 0.5,
    maxDomPanels: 36,
    stillMaxEdge: 256,
  }),
  phone: Object.freeze({
    maxAnimGifs: 2,
    maxVideos: 2,
    maxSpareVideos: 0,
    videoSwapCooldownS: 1.5,
    videoOpenGapS: 0.35,
    maxDomPanels: 24,
    stillMaxEdge: 384,
  }),
});

export function mediaBudgetFor({ tier = 'high', shmCompositor = false } = {}) {
  if (tier === 'phone') return MEDIA_BUDGET_TIERS.phone;
  if (shmCompositor) return MEDIA_BUDGET_TIERS.shm;
  return MEDIA_BUDGET_TIERS[tier] || MEDIA_BUDGET_TIERS.high;
}

const GIF_EXT_RE = /\.gif($|[?#])/i;

export function isGifUrl(url) {
  return typeof url === 'string' && GIF_EXT_RE.test(url);
}

export function isGifSource(src, sniffed = null) {
  if (!src) return false;
  if (src._isGif === true || src.dataset?.mediaKind === 'gif') return true;
  if (src._isGif === false) return false;
  const url = src.src || src.url || '';
  if (isGifUrl(url)) return true;
  if (sniffed && url && sniffed.has(url)) return sniffed.get(url) === true;
  return false;
}

function fitThumbSize(w, h, maxEdge) {
  const nw = Math.max(1, w | 0), nh = Math.max(1, h | 0);
  const scale = Math.min(1, maxEdge / Math.max(nw, nh));
  return { dw: Math.max(1, Math.round(nw * scale)), dh: Math.max(1, Math.round(nh * scale)) };
}

function setBounded(map, key, value, maxEntries) {
  if (map.has(key)) map.delete(key);
  map.set(key, value);
  while (map.size > maxEntries) {
    const oldest = map.keys().next().value;
    map.delete(oldest);
  }
}

export function createMediaBudget({
  tier = 'high',
  shmCompositor = false,
  document: doc = globalThis.document,
  fetchImpl = globalThis.fetch,
  maxStillCache = undefined,
  maxPosterCache = undefined,
  maxCapturesPerTick = 6,
} = {}) {
  const stillCache = new Map();
  const posterCache = new Map();
  const sniffCache = new Map();
  const sniffInFlight = new Set();

  let currentTier = tier;
  let currentShm = !!shmCompositor;
  let clock = 0;
  let lastGlobalOpenAt = -Infinity;
  let capturesThisTick = 0;
  let posterCapturesThisTick = 0;
  let disposed = false;

  let scratchCanvas = null;
  let scratchCtx = null;

  function limits() {
    const t = typeof currentTier === 'function' ? currentTier() : currentTier;
    const shm = typeof currentShm === 'function' ? currentShm() : currentShm;
    return mediaBudgetFor({ tier: t, shmCompositor: !!shm });
  }
  function isLightMode() {
    const t = typeof currentTier === 'function' ? currentTier() : currentTier;
    const shm = typeof currentShm === 'function' ? currentShm() : currentShm;
    return t === 'phone' || !!shm;
  }
  function stillCacheCap() {
    return Number.isFinite(maxStillCache) ? maxStillCache : (isLightMode() ? 32 : 64);
  }
  function posterCacheCap() {
    return Number.isFinite(maxPosterCache) ? maxPosterCache : (isLightMode() ? 24 : 48);
  }

  function ensureCanvas(w, h) {
    if (!doc || typeof doc.createElement !== 'function') return null;
    if (!scratchCanvas) {
      scratchCanvas = doc.createElement('canvas');
      scratchCtx = scratchCanvas?.getContext?.('2d') || null;
    }
    if (!scratchCanvas || !scratchCtx || typeof scratchCtx.drawImage !== 'function' || typeof scratchCanvas.toDataURL !== 'function') {
      return null;
    }
    if (scratchCanvas.width !== w) scratchCanvas.width = w;
    if (scratchCanvas.height !== h) scratchCanvas.height = h;
    return { canvas: scratchCanvas, ctx: scratchCtx };
  }

  function rasterize(el, sw, sh, quality = 0.75) {
    const maxEdge = limits().stillMaxEdge;
    const { dw, dh } = fitThumbSize(sw, sh, maxEdge);
    const surface = ensureCanvas(dw, dh);
    if (!surface) return null;
    try {
      surface.ctx.clearRect(0, 0, dw, dh);
      surface.ctx.drawImage(el, 0, 0, dw, dh);
      let url = '';
      try { url = surface.canvas.toDataURL('image/webp', quality); } catch { url = ''; }
      if (!url || !url.startsWith('data:image/webp')) {
        try { url = surface.canvas.toDataURL('image/jpeg', quality); } catch { url = ''; }
      }
      if (!url || !url.startsWith('data:image/')) url = surface.canvas.toDataURL();
      return url && url.startsWith('data:image/') ? url : null;
    } catch {
      return null;
    }
  }

  function maybeSniffBlob(url) {
    if (disposed || typeof fetchImpl !== 'function' || typeof url !== 'string' || !url.startsWith('blob:')) return;
    if (sniffCache.has(url) || sniffInFlight.has(url)) return;
    sniffInFlight.add(url);
    Promise.resolve()
      .then(() => fetchImpl(url))
      .then(r => (r && r.ok ? r.arrayBuffer() : null))
      .then(buf => {
        if (disposed || !buf) return;
        const b = new Uint8Array(buf, 0, Math.min(6, buf.byteLength));
        const gif = b.length >= 6 && b[0] === 0x47 && b[1] === 0x49 && b[2] === 0x46 && b[3] === 0x38
          && (b[4] === 0x37 || b[4] === 0x39) && b[5] === 0x61;
        setBounded(sniffCache, url, gif, stillCacheCap() * 2);
      })
      .catch(() => { setBounded(sniffCache, url, false, stillCacheCap() * 2); })
      .finally(() => { sniffInFlight.delete(url); });
  }

  function captureImageStill(img) {
    const url = img?.src;
    if (!url) return null;
    const cached = stillCache.get(url);
    if (cached) return cached.failed ? null : cached.stillUrl;
    if (capturesThisTick >= maxCapturesPerTick) return null;
    const nw = img.naturalWidth || 0, nh = img.naturalHeight || nw;
    if (!(nw > 0 && nh > 0) || !img.complete || img.error) return null;
    capturesThisTick++;
    const stillUrl = rasterize(img, nw, nh, 0.75);
    if (!stillUrl) {
      setBounded(stillCache, url, { failed: true, stillUrl: null }, stillCacheCap());
      return null;
    }
    setBounded(stillCache, url, { failed: false, stillUrl }, stillCacheCap());
    return stillUrl;
  }

  function captureVideoPoster(video, url = video?.src) {
    if (!video || !url) return null;
    const cached = posterCache.get(url);
    if (cached) return cached.failed ? null : cached.posterUrl;
    if (posterCapturesThisTick >= 1) return null;
    const vw = video.videoWidth || 0, vh = video.videoHeight || 0;
    if (video.error || !(video.readyState >= 2) || !(vw > 0 && vh > 0)) return null;
    posterCapturesThisTick++;
    const posterUrl = rasterize(video, vw, vh, 0.75);
    if (!posterUrl) {
      setBounded(posterCache, url, { failed: true, posterUrl: null }, posterCacheCap());
      return null;
    }
    setBounded(posterCache, url, { failed: false, posterUrl }, posterCacheCap());
    return posterUrl;
  }

  function posterFor(url) {
    if (!url) return '';
    const cached = posterCache.get(url);
    return cached && !cached.failed ? cached.posterUrl : '';
  }

  function hasStill(img) {
    const url = img?.src;
    if (!url) return false;
    const cached = stillCache.get(url);
    return !!(cached && !cached.failed && cached.stillUrl);
  }

  function resolveImage(img, { allowAnimate = true } = {}) {
    if (!img || !img.src || img.error || !img.complete || !(img.naturalWidth > 0)
      || (img.naturalHeight !== undefined && !(img.naturalHeight > 0))) {
      return { url: '', animated: false, ready: false, gif: false };
    }
    const url = img.src;
    if (url.startsWith('blob:') && !sniffCache.has(url) && img._isGif === undefined) maybeSniffBlob(url);
    const gif = isGifSource(img, sniffCache);
    if (!gif) return { url, animated: false, ready: true, gif: false };

    if (allowAnimate) {
      // On desktop, warm at most 1 still in idle budget; on shm/phone defer until actually evicted.
      if (!isLightMode() && !stillCache.has(url) && capturesThisTick === 0) captureImageStill(img);
      return { url, animated: true, ready: true, gif: true };
    }

    const stillUrl = captureImageStill(img);
    if (stillUrl) return { url: stillUrl, animated: false, ready: true, gif: true, frozen: true };
    return { url: '', animated: false, ready: false, gif: true, taintedOrPending: !!stillCache.get(url)?.failed || capturesThisTick >= maxCapturesPerTick };
  }

  function beginFrame(dt = 0) {
    clock += Math.max(0, dt || 0);
    capturesThisTick = 0;
    posterCapturesThisTick = 0;
  }

  function canSwapVideo(slotEntry, nextUrl) {
    const lim = limits();
    if (!slotEntry) return false;
    if (slotEntry.src === nextUrl) return true;
    const now = clock;
    if (slotEntry.src && (now - slotEntry.lastSwapAt) < lim.videoSwapCooldownS) return false;
    if (!slotEntry.src && Number.isFinite(slotEntry.freedAt) && (now - slotEntry.freedAt) < lim.videoOpenGapS) return false;
    if ((now - lastGlobalOpenAt) < lim.videoOpenGapS) return false;
    return true;
  }

  function noteVideoOpen(slotEntry, url) {
    if (!slotEntry) return;
    slotEntry.src = url;
    slotEntry.lastSwapAt = clock;
    slotEntry.freedAt = -Infinity;
    lastGlobalOpenAt = clock;
  }

  function noteVideoFreed(slotEntry) {
    if (!slotEntry) return;
    slotEntry.src = '';
    slotEntry.freedAt = clock;
  }

  return {
    get clock() { return clock; },
    limits,
    beginFrame,
    setPolicy({ tier: nextTier, shmCompositor: nextShm } = {}) {
      if (nextTier !== undefined) currentTier = nextTier;
      if (nextShm !== undefined) currentShm = nextShm;
    },
    isGif: (src) => isGifSource(src, sniffCache),
    hasStill,
    resolveImage,
    captureVideoPoster,
    posterFor,
    canSwapVideo,
    noteVideoOpen,
    noteVideoFreed,
    stats: () => ({
      stillCached: stillCache.size,
      posterCached: posterCache.size,
      limits: limits(),
    }),
    dispose() {
      disposed = true;
      stillCache.clear();
      posterCache.clear();
      sniffCache.clear();
      sniffInFlight.clear();
      if (scratchCanvas) {
        try { scratchCanvas.width = scratchCanvas.height = 0; } catch { /* gone */ }
      }
      scratchCanvas = null;
      scratchCtx = null;
    },
  };
}
