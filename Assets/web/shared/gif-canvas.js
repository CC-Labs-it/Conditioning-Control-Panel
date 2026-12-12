/* shared/gif-canvas.js - the one streaming GIF87a/89a LZW (and WebP ANMF) player on <canvas>.
 * Avoids WebKitGTK 2.54.4's BitmapImageSource::workQueue() animated-image thread leak
 * by keeping animated GIF playback completely out of <img> elements. Every page that shows
 * animated GIFs in the DOM on the Linux head imports it from here.
 * Pacing: setGifCanvasLighter(fn) hands in the page's LighterEffects test (T&C: fuzz/ui/perf.js isLighter);
 * while it returns true frames tick at 125 ms instead of 80 ms and decode to a 400 px edge instead of 512. */

let isLighter = () => false;
/** Install the page's LighterEffects predicate; anything but a function restores full pace. */
export function setGifCanvasLighter(fn) { isLighter = typeof fn === 'function' ? fn : () => false; }

const PASS_START = [0, 4, 2, 1];
const PASS_STEP = [8, 8, 4, 2];

const controllers = new WeakMap();
const activeTickers = new Set();
let sharedTickTimer = 0;

function runSharedTick() {
  sharedTickTimer = 0;
  if (!activeTickers.size) return;
  const now = performance.now();
  for (const ticker of [...activeTickers]) {
    try { ticker.tick(now); } catch {}
  }
  if (activeTickers.size) {
    const ms = isLighter() ? 125 : 80;
    sharedTickTimer = setTimeout(runSharedTick, ms);
  }
}

function registerTicker(ticker) {
  activeTickers.add(ticker);
  if (!sharedTickTimer) {
    const ms = isLighter() ? 125 : 80;
    sharedTickTimer = setTimeout(runSharedTick, ms);
  }
}

function unregisterTicker(ticker) {
  activeTickers.delete(ticker);
  if (!activeTickers.size && sharedTickTimer) {
    clearTimeout(sharedTickTimer);
    sharedTickTimer = 0;
  }
}

let bitmapActive = 0;
const bitmapQueue = [];
function withBitmapSlot(fn) {
  return new Promise((resolve, reject) => {
    const start = () => {
      bitmapActive++;
      Promise.resolve().then(fn).then(resolve, reject).finally(() => {
        bitmapActive--;
        const next = bitmapQueue.shift();
        if (next) next();
      });
    };
    if (bitmapActive < 2) start();
    else bitmapQueue.push(start);
  });
}

export const isGifCanvas = (node) => controllers.has(node);
export const activeGifCanvasCount = () => activeTickers.size;

function sameOriginFetchable(doc, url) {
  if (!url) return false;
  try {
    const base = doc?.baseURI || doc?.defaultView?.location?.href || 'http://127.0.0.1/';
    const u = new URL(url, base);
    if (u.protocol === 'blob:' || u.protocol === 'data:') return true;
    return u.origin === new URL(base).origin;
  } catch {
    return false;
  }
}

export function canUseGifCanvas(doc, url) {
  if (!doc || typeof doc.createElement !== 'function') return false;
  if (!sameOriginFetchable(doc, url)) return false;
  const fetchImpl = doc.defaultView?.fetch || globalThis.fetch;
  if (typeof fetchImpl !== 'function') return false;
  try {
    const probe = doc.createElement('canvas');
    const g = probe?.getContext?.('2d');
    return Boolean(g && typeof g.createImageData === 'function' && typeof g.putImageData === 'function' && typeof g.drawImage === 'function');
  } catch {
    return false;
  }
}

const u16 = (b, p) => b[p] | (b[p + 1] << 8);
const u24 = (b, p) => b[p] | (b[p + 1] << 8) | (b[p + 2] << 16);
const ascii = (b, p, n) => String.fromCharCode(...b.subarray(p, p + n));

export function parseGif(bytes) {
  if (!(bytes instanceof Uint8Array) || bytes.length < 14) return null;
  const hdr = ascii(bytes, 0, 6);
  if (hdr !== 'GIF87a' && hdr !== 'GIF89a') return null;
  const width = u16(bytes, 6), height = u16(bytes, 8);
  if (!(width > 0 && height > 0 && width <= 8192 && height <= 8192)) return null;
  const packed = bytes[10];
  let p = 13;
  let gctOffset = -1, gctSize = 0;
  if (packed & 0x80) {
    gctSize = 3 * (1 << ((packed & 7) + 1));
    if (p + gctSize > bytes.length) return null;
    gctOffset = p;
    p += gctSize;
  }

  const frames = [];
  let disposal = 0, hasTrans = false, transIndex = 0, delayCs = 10;

  while (p < bytes.length) {
    const code = bytes[p++];
    if (code === 0x3B) break;
    if (code === 0x21) {
      if (p >= bytes.length) break;
      const label = bytes[p++];
      if (label === 0xF9 && p < bytes.length) {
        const blk = bytes[p++];
        if (blk >= 4 && p + blk <= bytes.length) {
          const gp = bytes[p];
          disposal = (gp >> 2) & 7;
          hasTrans = (gp & 1) !== 0;
          delayCs = u16(bytes, p + 1);
          transIndex = bytes[p + 3];
        }
        p += blk;
      }
      while (p < bytes.length) {
        const sub = bytes[p++];
        if (!sub) break;
        p += sub;
      }
    } else if (code === 0x2C) {
      if (p + 9 > bytes.length) break;
      const x = u16(bytes, p), y = u16(bytes, p + 2), w = u16(bytes, p + 4), h = u16(bytes, p + 6);
      const ipacked = bytes[p + 8];
      p += 9;
      let lctOffset = -1, lctSize = 0;
      if (ipacked & 0x80) {
        lctSize = 3 * (1 << ((ipacked & 7) + 1));
        if (p + lctSize > bytes.length) break;
        lctOffset = p;
        p += lctSize;
      }
      if (p >= bytes.length) break;
      const lzwMin = bytes[p++];
      const lzwOffset = p;
      while (p < bytes.length) {
        const sub = bytes[p++];
        if (!sub) break;
        p += sub;
      }
      const lzwEnd = Math.min(p, bytes.length);
      if (w > 0 && h > 0 && lzwMin >= 1 && lzwMin <= 8) {
        const rawMs = delayCs <= 1 ? 100 : delayCs * 10;
        frames.push({
          x, y, w, h,
          interlaced: (ipacked & 0x40) !== 0,
          lctOffset, lctSize, lzwMin, lzwOffset, lzwEnd,
          disposal, hasTrans, transIndex, delayMs: rawMs,
        });
      }
      disposal = 0; hasTrans = false; transIndex = 0; delayCs = 10;
    } else {
      break;
    }
  }
  return frames.length ? { width, height, gctOffset, gctSize, frames } : null;
}

export function decodeFrameLzw(bytes, frame, width, height, gctOffset, gctSize, compData, tables) {
  const cOff = frame.lctOffset >= 0 ? frame.lctOffset : gctOffset;
  const cSize = frame.lctOffset >= 0 ? frame.lctSize : gctSize;
  if (cOff < 0 || !cSize) return;
  const maxColors = (cSize / 3) | 0;

  const { prefix, suffix, stack } = tables;
  const lzwMin = frame.lzwMin;
  const clearCode = 1 << lzwMin;
  const eoiCode = clearCode + 1;
  let codeSize = lzwMin + 1;
  let codeMask = (1 << codeSize) - 1;
  let nextCode = eoiCode + 1;
  let prevCode = -1;
  let firstChar = 0;

  for (let i = 0; i < clearCode; i++) {
    prefix[i] = -1;
    suffix[i] = i;
  }

  let pos = frame.lzwOffset;
  let subRem = 0, bitBuf = 0, bitCnt = 0;
  const readCode = () => {
    while (bitCnt < codeSize) {
      if (subRem === 0) {
        if (pos >= frame.lzwEnd) return -1;
        subRem = bytes[pos++];
        if (subRem === 0) return -1;
      }
      if (pos >= bytes.length) return -1;
      bitBuf |= bytes[pos++] << bitCnt;
      bitCnt += 8;
      subRem--;
    }
    const c = bitBuf & codeMask;
    bitBuf >>>= codeSize;
    bitCnt -= codeSize;
    return c;
  };

  let px = 0, py = 0, pass = 0;
  const fw = frame.w, fh = frame.h, fx = frame.x, fy = frame.y;
  const hasTrans = frame.hasTrans, transIdx = frame.transIndex;
  const interlaced = frame.interlaced;

  const emit = (ci) => {
    if (py >= fh) return;
    if ((!hasTrans || ci !== transIdx) && ci < maxColors) {
      const dx = fx + px, dy = fy + py;
      if (dx >= 0 && dx < width && dy >= 0 && dy < height) {
        const si = cOff + ci * 3;
        const di = (dy * width + dx) * 4;
        compData[di] = bytes[si];
        compData[di + 1] = bytes[si + 1];
        compData[di + 2] = bytes[si + 2];
        compData[di + 3] = 255;
      }
    }
    px++;
    if (px >= fw) {
      px = 0;
      if (!interlaced) py++;
      else {
        py += PASS_STEP[pass];
        while (py >= fh && pass < 3) {
          pass++;
          py = PASS_START[pass];
        }
      }
    }
  };

  while (py < fh) {
    const code = readCode();
    if (code < 0 || code === eoiCode) break;
    if (code === clearCode) {
      codeSize = lzwMin + 1;
      codeMask = (1 << codeSize) - 1;
      nextCode = eoiCode + 1;
      prevCode = -1;
      continue;
    }
    let cur = code, sp = 0;
    if (cur >= nextCode) {
      if (cur > nextCode || prevCode < 0) break;
      stack[sp++] = firstChar;
      cur = prevCode;
    }
    while (cur >= clearCode && sp < 4096) {
      stack[sp++] = suffix[cur];
      cur = prefix[cur];
      if (cur < 0) break;
    }
    if (cur < 0 || sp >= 4096) break;
    firstChar = suffix[cur];
    stack[sp++] = firstChar;
    for (let i = sp - 1; i >= 0; i--) emit(stack[i]);

    if (prevCode >= 0 && nextCode < 4096) {
      prefix[nextCode] = prevCode;
      suffix[nextCode] = firstChar;
      nextCode++;
      if (nextCode === (1 << codeSize) && codeSize < 12) {
        codeSize++;
        codeMask = (1 << codeSize) - 1;
      }
    }
    prevCode = code;
  }
}

function parseAnimatedWebp(bytes) {
  if (bytes.length < 12 || ascii(bytes, 0, 4) !== 'RIFF' || ascii(bytes, 8, 4) !== 'WEBP') return null;
  let width = 0, height = 0;
  const frames = [];
  for (let p = 12; p + 8 <= bytes.length;) {
    const tag = ascii(bytes, p, 4);
    const size = bytes[p + 4] | (bytes[p + 5] << 8) | (bytes[p + 6] << 16) | (bytes[p + 7] << 24);
    const start = p + 8, end = start + size;
    if (size < 0 || end > bytes.length) break;
    if (tag === 'VP8X' && size >= 10) {
      width = u24(bytes, start + 4) + 1;
      height = u24(bytes, start + 7) + 1;
    } else if (tag === 'ANMF' && size >= 16) {
      const payload = bytes.subarray(start + 16, end);
      const file = new Uint8Array(payload.length + 30);
      file.set([82, 73, 70, 70], 0);
      const total = file.length - 8;
      file[4] = total & 255; file[5] = (total >> 8) & 255; file[6] = (total >> 16) & 255; file[7] = (total >> 24) & 255;
      file.set([87, 69, 66, 80, 86, 80, 56, 88, 10, 0, 0, 0, 16, 0, 0, 0], 8);
      file.set(bytes.subarray(start + 6, start + 12), 24);
      file.set(payload, 30);
      frames.push({
        x: u24(bytes, start) * 2,
        y: u24(bytes, start + 3) * 2,
        w: u24(bytes, start + 6) + 1,
        h: u24(bytes, start + 9) + 1,
        delayMs: Math.max(33, u24(bytes, start + 12) || 100),
        replace: !!(bytes[start + 15] & 2),
        file,
      });
    }
    p = end + (size & 1);
  }
  return width > 0 && height > 0 && frames.length > 1 ? { width, height, frames } : null;
}

function clearRectRgba(data, width, height, x, y, w, h) {
  const x0 = Math.max(0, x), y0 = Math.max(0, y);
  const x1 = Math.min(width, x + w), y1 = Math.min(height, y + h);
  for (let row = y0; row < y1; row++) {
    data.fill(0, (row * width + x0) * 4, (row * width + x1) * 4);
  }
}

function copyRectRgba(data, width, height, x, y, w, h) {
  const x0 = Math.max(0, x), y0 = Math.max(0, y);
  const x1 = Math.min(width, x + w), y1 = Math.min(height, y + h);
  const rw = Math.max(0, x1 - x0), rh = Math.max(0, y1 - y0);
  const out = new Uint8ClampedArray(rw * rh * 4);
  for (let row = 0; row < rh; row++) {
    const srcStart = ((y0 + row) * width + x0) * 4;
    out.set(data.subarray(srcStart, srcStart + rw * 4), row * rw * 4);
  }
  return { x0, y0, rw, rh, out };
}

function restoreRectRgba(data, width, snap) {
  if (!snap) return;
  const { x0, y0, rw, rh, out } = snap;
  for (let row = 0; row < rh; row++) {
    data.set(out.subarray(row * rw * 4, (row + 1) * rw * 4), ((y0 + row) * width + x0) * 4);
  }
}

export function createGifCanvas(doc, initialSrc = '') {
  const canvas = doc.createElement('canvas');
  const win = doc.defaultView || globalThis;
  const fetchImpl = win.fetch || globalThis.fetch;
  const g = canvas.getContext('2d', { willReadFrequently: true }) || canvas.getContext('2d');

  let currentSrc = '';
  let complete = false;
  let naturalW = 0, naturalH = 0;
  let disposed = false, paused = false, evicted = false;
  let seenConnected = canvas.isConnected === true;
  const createdAt = performance.now();
  let abortCtrl = null, loadSeq = 0;

  let gifData = null, gifMeta = null;
  let compCanvas = null, compCtx = null, compImg = null, prevSnap = null;
  let webpMeta = null, webpBusy = false;
  let frameIndex = 0, nextFrameAt = 0;

  const tables = {
    prefix: new Int16Array(4096),
    suffix: new Uint8Array(4096),
    stack: new Uint8Array(4096),
  };

  const ticker = {
    tick(now) {
      if (disposed || paused || evicted) return;
      if (canvas.isConnected === true) {
        seenConnected = true;
      } else if (canvas.isConnected === false && (seenConnected || now - createdAt > 15000)) {
        // Detached from DOM without explicit disposeGifCanvas: release buffers and stop ticking.
        disposeSelf();
        return;
      }
      if (now + 4 < nextFrameAt) return;
      const tickFloor = isLighter() ? 125 : 80;
      if (gifMeta && gifMeta.frames.length > 1) {
        frameIndex = (frameIndex + 1) % gifMeta.frames.length;
        const wait = paintGifFrame(frameIndex);
        nextFrameAt = now + Math.max(tickFloor, wait);
      } else if (webpMeta && webpMeta.frames.length > 1 && !webpBusy) {
        const seq = loadSeq;
        frameIndex = (frameIndex + 1) % webpMeta.frames.length;
        nextFrameAt = now + Math.max(tickFloor, webpMeta.frames[frameIndex]?.delayMs || 100);
        void paintWebpFrame(frameIndex, seq);
      }
    },
  };

  function clearTimerOnly() {
    unregisterTicker(ticker);
  }

  function releaseWorkBuffers() {
    clearTimerOnly();
    gifData = null;
    gifMeta = null;
    webpMeta = null;
    webpBusy = false;
    compImg = null;
    prevSnap = null;
    if (compCanvas) {
      try { compCanvas.width = compCanvas.height = 0; } catch {}
      compCanvas = null;
      compCtx = null;
    }
  }

  function clearAll() {
    loadSeq++;
    if (abortCtrl) { try { abortCtrl.abort(); } catch {} abortCtrl = null; }
    releaseWorkBuffers();
    complete = false;
    naturalW = 0;
    naturalH = 0;
    frameIndex = 0;
    try { canvas.width = canvas.height = 0; } catch {}
  }

  function emit(type) {
    try { canvas.dispatchEvent(new Event(type)); } catch {}
  }

  function sizeDisplay(w, h) {
    const maxEdge = isLighter() ? 400 : 512;
    const scale = Math.min(1, maxEdge / Math.max(w, h));
    const dw = Math.max(1, Math.round(w * scale));
    const dh = Math.max(1, Math.round(h * scale));
    if (canvas.width !== dw || canvas.height !== dh) {
      canvas.width = dw;
      canvas.height = dh;
    }
    naturalW = dw;
    naturalH = dh;
    return { dw, dh };
  }

  function paintGifFrame(idx) {
    if (!gifMeta || !gifData || !compCtx || !compImg) return 100;
    const { width, height, gctOffset, gctSize, frames } = gifMeta;
    const f = frames[idx];
    if (idx === 0) {
      compImg.data.fill(0);
      prevSnap = null;
    } else {
      const prev = frames[idx - 1];
      if (prev.disposal === 2) clearRectRgba(compImg.data, width, height, prev.x, prev.y, prev.w, prev.h);
      else if (prev.disposal === 3 && prevSnap) { restoreRectRgba(compImg.data, width, prevSnap); prevSnap = null; }
    }
    if (f.disposal === 3) prevSnap = copyRectRgba(compImg.data, width, height, f.x, f.y, f.w, f.h);
    decodeFrameLzw(gifData, f, width, height, gctOffset, gctSize, compImg.data, tables);
    compCtx.putImageData(compImg, 0, 0);
    const { dw, dh } = sizeDisplay(width, height);
    g.clearRect(0, 0, dw, dh);
    g.drawImage(compCanvas, 0, 0, dw, dh);
    return Math.max(isLighter() ? 125 : 80, f.delayMs);
  }

  function scheduleNextGif() {
    clearTimerOnly();
    if (canvas.isConnected === true) seenConnected = true;
    if (disposed || paused || evicted || !gifMeta || gifMeta.frames.length <= 1) return;
    const f = gifMeta.frames[frameIndex];
    const wait = Math.max(isLighter() ? 125 : 80, f?.delayMs || 100);
    nextFrameAt = performance.now() + wait;
    registerTicker(ticker);
  }

  async function paintWebpFrame(idx, seq) {
    if (!webpMeta || webpBusy || disposed || paused || evicted || seq !== loadSeq) return 100;
    const f = webpMeta.frames[idx];
    webpBusy = true;
    try {
      const bmp = await withBitmapSlot(() => createImageBitmap(new Blob([f.file], { type: 'image/webp' })));
      if (disposed || paused || evicted || !webpMeta || seq !== loadSeq) { bmp.close?.(); return 100; }
      const { dw, dh } = sizeDisplay(webpMeta.width, webpMeta.height);
      const sx = dw / webpMeta.width, sy = dh / webpMeta.height;
      if (idx === 0) g.clearRect(0, 0, dw, dh);
      if (f.replace) g.clearRect(f.x * sx, f.y * sy, f.w * sx, f.h * sy);
      g.drawImage(bmp, f.x * sx, f.y * sy, f.w * sx, f.h * sy);
      bmp.close?.();
      return Math.max(isLighter() ? 125 : 80, f.delayMs);
    } catch {
      return 100;
    } finally {
      webpBusy = false;
    }
  }

  function scheduleNextWebp(seq) {
    clearTimerOnly();
    if (canvas.isConnected === true) seenConnected = true;
    if (disposed || paused || evicted || !webpMeta || seq !== loadSeq) return;
    const f = webpMeta.frames[frameIndex];
    const wait = Math.max(isLighter() ? 125 : 80, f?.delayMs || 100);
    nextFrameAt = performance.now() + wait;
    registerTicker(ticker);
  }

  async function loadUrl(url) {
    const seq = ++loadSeq;
    if (abortCtrl) { try { abortCtrl.abort(); } catch {} }
    releaseWorkBuffers();
    evicted = false;
    complete = false;
    frameIndex = 0;
    if (!url) return;

    const ctrl = new AbortController();
    abortCtrl = ctrl;
    try {
      const res = await fetchImpl(url, { signal: ctrl.signal, credentials: 'same-origin' });
      if (!res?.ok || disposed || seq !== loadSeq) { if (!disposed && seq === loadSeq) emit('error'); return; }
      const buf = new Uint8Array(await res.arrayBuffer());
      if (disposed || seq !== loadSeq) return;

      const parsed = parseGif(buf);
      if (parsed) {
        gifData = buf;
        gifMeta = parsed;
        compCanvas = doc.createElement('canvas');
        compCanvas.width = parsed.width;
        compCanvas.height = parsed.height;
        compCtx = compCanvas.getContext('2d', { willReadFrequently: true }) || compCanvas.getContext('2d');
        compImg = compCtx.createImageData(parsed.width, parsed.height);
        frameIndex = 0;
        paintGifFrame(0);
        if (parsed.frames.length <= 1) releaseWorkBuffers();
        complete = true;
        emit('load');
        if (!paused && !evicted && parsed.frames.length > 1) scheduleNextGif();
        return;
      }

      const webp = typeof createImageBitmap === 'function' ? parseAnimatedWebp(buf) : null;
      if (webp) {
        webpMeta = webp;
        frameIndex = 0;
        await paintWebpFrame(0, seq);
        if (disposed || evicted || seq !== loadSeq) return;
        complete = true;
        emit('load');
        if (!paused && !evicted) scheduleNextWebp(seq);
        return;
      }

      // Still image (PNG/JPEG/static WebP) fallback onto canvas without retaining an animated <img>
      if (typeof createImageBitmap === 'function') {
        const bmp = await withBitmapSlot(() => createImageBitmap(new Blob([buf])));
        if (disposed || seq !== loadSeq) { bmp.close?.(); return; }
        const { dw, dh } = sizeDisplay(bmp.width, bmp.height);
        g.clearRect(0, 0, dw, dh);
        g.drawImage(bmp, 0, 0, dw, dh);
        bmp.close?.();
        complete = true;
        emit('load');
        return;
      }

      const Img = win.Image;
      if (typeof Img !== 'function') { emit('error'); return; }
      const img = new Img();
      await new Promise((resolve, reject) => {
        img.onload = resolve;
        img.onerror = reject;
        img.src = url;
      });
      if (disposed || seq !== loadSeq || !(img.naturalWidth > 0)) { img.removeAttribute?.('src'); return; }
      const { dw, dh } = sizeDisplay(img.naturalWidth, img.naturalHeight);
      g.clearRect(0, 0, dw, dh);
      g.drawImage(img, 0, 0, dw, dh);
      img.removeAttribute?.('src');
      complete = true;
      emit('load');
    } catch (err) {
      if (err?.name !== 'AbortError' && !disposed && seq === loadSeq) emit('error');
    } finally {
      if (abortCtrl === ctrl) abortCtrl = null;
    }
  }

  const origGetAttr = canvas.getAttribute?.bind(canvas);
  const origSetAttr = canvas.setAttribute?.bind(canvas);
  const origRemAttr = canvas.removeAttribute?.bind(canvas);

  Object.defineProperties(canvas, {
    src: {
      configurable: true,
      get() { return currentSrc; },
      set(v) {
        const next = v == null ? '' : String(v);
        if (!next) { currentSrc = ''; clearAll(); return; }
        currentSrc = next;
        origSetAttr?.('src', next);
        void loadUrl(next);
      },
    },
    complete: { configurable: true, get() { return complete; } },
    naturalWidth: { configurable: true, get() { return naturalW; } },
    naturalHeight: { configurable: true, get() { return naturalH; } },
  });

  canvas.getAttribute = (name) => (name === 'src' ? (currentSrc || null) : origGetAttr?.(name) ?? null);
  canvas.setAttribute = (name, val) => {
    if (name === 'src') { canvas.src = val; return; }
    origSetAttr?.(name, val);
  };
  canvas.removeAttribute = (name) => {
    if (name === 'src') {
      currentSrc = '';
      origRemAttr?.('src');
      clearAll();
      return;
    }
    origRemAttr?.(name);
  };

  function disposeSelf() {
    if (disposed) return;
    disposed = true;
    currentSrc = '';
    clearAll();
    controllers.delete(canvas);
    try { canvas.remove?.(); } catch {}
  }

  controllers.set(canvas, {
    pause() {
      paused = true;
      clearTimerOnly();
    },
    evict() {
      evicted = true;
      paused = true;
      if (!complete && abortCtrl) { try { abortCtrl.abort(); } catch {} abortCtrl = null; }
      releaseWorkBuffers();
    },
    resume() {
      if (disposed) return;
      paused = false;
      if (evicted) {
        evicted = false;
        if (currentSrc) void loadUrl(currentSrc);
        return;
      }
      if (gifMeta && gifMeta.frames.length > 1) scheduleNextGif();
      else if (webpMeta && webpMeta.frames.length > 1) scheduleNextWebp(loadSeq);
    },
    dispose: disposeSelf,
  });

  if (initialSrc) canvas.src = initialSrc;
  return canvas;
}

export function pauseGifCanvas(node) { controllers.get(node)?.pause(); }
export function evictGifCanvas(node) { controllers.get(node)?.evict(); }
export function resumeGifCanvas(node) { controllers.get(node)?.resume(); }
export function disposeGifCanvas(node) { controllers.get(node)?.dispose(); }
