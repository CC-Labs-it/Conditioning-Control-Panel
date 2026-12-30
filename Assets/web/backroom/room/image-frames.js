// Frame decoding for browsers without WebCodecs, including the HTTP phone preview.
// GIF uses the existing MIT omggif reader. WebP follows the RIFF ANMF container:
// https://developers.google.com/speed/webp/docs/riff_container
// Keep one compositing canvas and one frame bitmap, never an unbounded filmstrip.
import { MediaLimitError } from './media-limits.js';
import { GifReader } from '../../dtrh/vendor/omggif/omggif.module.js';
const text = (b, p, n = 4) => String.fromCharCode(...b.subarray(p, p + n));
const u24 = (b, p) => b[p] | b[p + 1] << 8 | b[p + 2] << 16;

const MAX_WORKERS = 2;
const IDLE_TERMINATE_MS = 250;
const workers = [];
let nextJobId = 1;
let idleTimer = null;
let deadWorkerCtor = null;
let hookedTarget = null;

function workerError(message = 'GIF worker unavailable') {
  return Object.assign(new Error(message), { workerUnavailable: true });
}

function canUseWorker() {
  return typeof Worker === 'function'
    && Worker !== deadWorkerCtor
    && typeof OffscreenCanvas === 'function'
    && typeof createImageBitmap === 'function';
}

function totalActiveJobs() {
  let n = 0;
  for (const entry of workers) n += entry.jobs.size;
  return n;
}

function clearIdleTimer() {
  if (idleTimer === null) return;
  clearTimeout(idleTimer);
  idleTimer = null;
}

function scheduleIdleTerminate() {
  if (idleTimer !== null || !workers.length || totalActiveJobs() > 0) return;
  idleTimer = setTimeout(() => {
    idleTimer = null;
    if (totalActiveJobs() === 0) terminateGifWorkers();
  }, IDLE_TERMINATE_MS);
  idleTimer?.unref?.();
}

function ensurePageHideHook() {
  const target = typeof window !== 'undefined' ? window : globalThis;
  if (typeof target?.addEventListener === 'function' && hookedTarget !== target) {
    hookedTarget = target;
    target.addEventListener('pagehide', terminateGifWorkers);
  }
}

function dropWorker(entry, err) {
  const idx = workers.indexOf(entry);
  if (idx >= 0) workers.splice(idx, 1);
  if (!entry.ready) deadWorkerCtor = entry.ctor;
  try { entry.worker.terminate?.(); } catch {}
  for (const job of entry.jobs.values()) {
    job.closed = true;
    if (job.pendingInit) {
      const p = job.pendingInit;
      job.pendingInit = null;
      p.reject(err);
    }
    if (job.pendingDecode) {
      const p = job.pendingDecode;
      job.pendingDecode = null;
      p.reject(err);
    }
  }
  entry.jobs.clear();
}

function acquireWorker() {
  clearIdleTimer();
  ensurePageHideHook();
  let best = null;
  for (const entry of workers) {
    if (!best || entry.jobs.size < best.jobs.size) best = entry;
  }
  if (!best || (best.jobs.size > 0 && workers.length < MAX_WORKERS)) {
    const ctor = Worker;
    let worker;
    try {
      worker = new ctor(new URL('./gif-worker.js', import.meta.url), { type: 'module' });
    } catch (err) {
      deadWorkerCtor = ctor;
      throw workerError(err?.message || 'Worker creation failed');
    }
    const entry = { worker, ctor, jobs: new Map(), ready: false };
    worker.onmessage = (event) => {
      const msg = event?.data;
      if (!msg || typeof msg !== 'object') return;
      const job = entry.jobs.get(msg.id);
      if (!job || job.closed) {
        if (msg.type === 'frame' && msg.bitmap) {
          try { msg.bitmap.close?.(); } catch {}
        }
        return;
      }
      if (msg.type === 'init') {
        entry.ready = true;
        const p = job.pendingInit;
        job.pendingInit = null;
        if (!p) return;
        if (msg.ok) {
          p.resolve({ frameCount: msg.frameCount, width: msg.width, height: msg.height, outW: msg.outW, outH: msg.outH });
        } else if (msg.reason === 'budget') {
          p.reject(new MediaLimitError(msg.error || 'Animation exceeds media budget'));
        } else if (msg.reason === 'unavailable') {
          p.reject(workerError(msg.error || 'Worker canvas unavailable'));
        } else {
          p.reject(new Error(msg.error || 'GIF worker init failed'));
        }
        return;
      }
      if (msg.type === 'frame') {
        const p = job.pendingDecode;
        job.pendingDecode = null;
        if (!p) {
          try { msg.bitmap?.close?.(); } catch {}
          return;
        }
        const bitmap = msg.bitmap;
        try {
          bitmap.displayWidth = msg.width;
          bitmap.displayHeight = msg.height;
          bitmap.duration = msg.durationUs;
        } catch {
          // Non-extensible bitmap fallback; gif-decode checks r.duration and width/height.
        }
        p.resolve({ image: bitmap, duration: msg.durationUs });
        return;
      }
      if (msg.type === 'error') {
        const p = job.pendingDecode || job.pendingInit;
        job.pendingDecode = null;
        job.pendingInit = null;
        p?.reject(new Error(msg.error || 'GIF worker decode failed'));
      }
    };
    worker.onerror = () => {
      dropWorker(entry, workerError('GIF worker crashed'));
    };
    workers.push(entry);
    best = entry;
  }
  return best;
}

export function terminateGifWorkers() {
  clearIdleTimer();
  deadWorkerCtor = null;
  for (const entry of workers.splice(0)) {
    try { entry.worker.terminate?.(); } catch {}
    for (const job of entry.jobs.values()) {
      job.closed = true;
      if (job.pendingInit) {
        const p = job.pendingInit;
        job.pendingInit = null;
        p.reject(workerError('GIF worker terminated'));
      }
      if (job.pendingDecode) {
        const p = job.pendingDecode;
        job.pendingDecode = null;
        p.reject(workerError('GIF worker terminated'));
      }
    }
    entry.jobs.clear();
  }
}

async function workerDecoder(data, type, { maxEdge = 512, signal = null } = {}) {
  const entry = acquireWorker();
  const id = nextJobId++;
  const job = { id, closed: false, pendingInit: null, pendingDecode: null };
  entry.jobs.set(id, job);

  const cleanupJob = () => {
    if (job.closed) return;
    job.closed = true;
    entry.jobs.delete(id);
    try { entry.worker.postMessage({ type: 'close', id }); } catch {}
    if (job.pendingInit) {
      const p = job.pendingInit;
      job.pendingInit = null;
      p.reject(new DOMException('Media load cancelled', 'AbortError'));
    }
    if (job.pendingDecode) {
      const p = job.pendingDecode;
      job.pendingDecode = null;
      p.reject(new Error('Closed or nonsequential image'));
    }
    if (totalActiveJobs() === 0) scheduleIdleTerminate();
  };

  const onAbort = () => cleanupJob();
  signal?.addEventListener('abort', onAbort, { once: true });

  let meta;
  try {
    if (signal?.aborted) throw new DOMException('Media load cancelled', 'AbortError');
    const copy = data instanceof ArrayBuffer ? data.slice(0) : new Uint8Array(data).slice().buffer;
    meta = await new Promise((resolve, reject) => {
      job.pendingInit = { resolve, reject };
      try {
        entry.worker.postMessage({ type: 'init', id, data: copy, mediaType: type, maxEdge }, [copy]);
      } catch (err) {
        job.pendingInit = null;
        reject(workerError(err?.message || 'Worker postMessage failed'));
      }
    });
  } catch (err) {
    signal?.removeEventListener('abort', onAbort);
    cleanupJob();
    throw err;
  }

  let last = -1;
  return {
    tracks: { ready: Promise.resolve(), selectedTrack: { frameCount: meta.frameCount } },
    completed: Promise.resolve(),
    async decode({ frameIndex: i }) {
      if (job.closed || (i !== 0 && i !== last + 1) || job.pendingDecode) {
        throw new Error('Closed or nonsequential image');
      }
      const result = await new Promise((resolve, reject) => {
        job.pendingDecode = { resolve, reject };
        try {
          entry.worker.postMessage({ type: 'decode', id, frameIndex: i });
        } catch (err) {
          job.pendingDecode = null;
          reject(workerError(err?.message || 'Worker postMessage failed'));
        }
      });
      last = i;
      return result;
    },
    close() {
      signal?.removeEventListener('abort', onAbort);
      cleanupJob();
    },
  };
}

export function webpFrames(data) {
  const b = new Uint8Array(data), v = new DataView(data), frames = [];
  if (text(b, 0) !== 'RIFF' || text(b, 8) !== 'WEBP') throw new Error('Not WebP');
  let width = 0, height = 0, background = 'rgba(0,0,0,0)';
  for (let p = 12; p + 8 <= b.length;) {
    const tag = text(b, p), size = v.getUint32(p + 4, true), start = p + 8, end = start + size;
    if (end > b.length) throw new Error('Truncated WebP');
    if (tag === 'VP8X' && size >= 10) { width = u24(b, start + 4) + 1; height = u24(b, start + 7) + 1; }
    if (tag === 'ANIM' && size >= 6) background = `rgba(${b[start + 2]},${b[start + 1]},${b[start]},${b[start + 3] / 255})`;
    if (tag === 'ANMF' && size >= 16) {
      const payload = b.slice(start + 16, end), file = new Uint8Array(payload.length + 30);
      file.set([82,73,70,70], 0); new DataView(file.buffer).setUint32(4, file.length - 8, true);
      file.set([87,69,66,80], 8);
      // Alpha subchunks require an extended header even in a single-frame WebP.
      file.set([86,80,56,88,10,0,0,0,16,0,0,0], 12);
      file.set(b.subarray(start + 6, start + 12), 24); file.set(payload, 30);
      frames.push({ x: u24(b,start)*2, y: u24(b,start+3)*2, width: u24(b,start+6)+1, height: u24(b,start+9)+1,
        delay: u24(b,start+12), disposal: b[start+15]&1, replace: !!(b[start+15]&2), file });
    }
    p = end + (size & 1);
  }
  return { width, height, background, frames };
}

export async function compatMainThreadDecoder(data, type) {
  if (data.byteLength > 32 * 1024 * 1024) throw new MediaLimitError('Image transfer exceeds media budget');
  let gif = null, frames, width, height, background = 'rgba(0,0,0,0)';
  if (type === 'image/gif') {
    gif = new GifReader(new Uint8Array(data)); width = gif.width; height = gif.height;
    frames = Array.from({ length: gif.numFrames() }, (_, i) => ({ ...gif.frameInfo(i), delay: gif.frameInfo(i).delay * 10 }));
  } else if (type === 'image/webp' && typeof createImageBitmap === 'function') {
    ({ width, height, background, frames } = webpFrames(data));
  } else return null;
  if (!frames.length || !width || !height || width * height > 4 * 1024 * 1024 || frames.length > 2000) throw new MediaLimitError('Animation exceeds media budget');
  if (frames.some(f => f.x + f.width > width || f.y + f.height > height)) throw new MediaLimitError('Animation frame exceeds image bounds');
  const canvas = document.createElement('canvas'); canvas.width = width; canvas.height = height;
  const g = canvas.getContext('2d', { willReadFrequently: !!gif });
  let last = -1, restore = null, closed = false;
  function clear(f) {
    g.clearRect(f.x, f.y, f.width, f.height);
    if (!gif) { g.fillStyle = background; g.fillRect(f.x, f.y, f.width, f.height); }
  }
  return {
    tracks: { ready: Promise.resolve(), selectedTrack: { frameCount: frames.length } }, completed: Promise.resolve(),
    async decode({ frameIndex: i }) {
      if (closed || (i !== 0 && i !== last + 1)) throw new Error('Closed or nonsequential image');
      const f = frames[i];
      if (i === 0) { clear({ x:0, y:0, width, height }); restore = null; }
      else {
        const prev = frames[last];
        if (prev.disposal === (gif ? 2 : 1)) clear(prev);
        if (gif && prev.disposal === 3 && restore) g.putImageData(restore, 0, 0);
      }
      restore = gif && f.disposal === 3 ? g.getImageData(0, 0, width, height) : null;
      if (gif) {
        const pixels = g.getImageData(0, 0, width, height);
        gif.decodeAndBlitFrameRGBA(i, pixels.data); g.putImageData(pixels, 0, 0);
      } else {
        const bitmap = await createImageBitmap(new Blob([f.file], { type:'image/webp' }));
        if (closed) { bitmap.close(); throw new Error('Closed image'); }
        if (f.replace) g.clearRect(f.x, f.y, f.width, f.height);
        g.drawImage(bitmap, f.x, f.y); bitmap.close();
      }
      last = i;
      // Match VideoFrame's interface used by decodedSource; canvas is the drawable.
      canvas.displayWidth = width; canvas.displayHeight = height;
      canvas.duration = (f.delay < 20 ? 100 : f.delay) * 1000; canvas.close = () => {};
      return { image: canvas };
    },
    close() { closed = true; restore = null; canvas.width = canvas.height = 1; },
  };
}

export async function compatibilityDecoder(data, type, { maxEdge = 512, signal = null } = {}) {
  if (data.byteLength > 32 * 1024 * 1024) throw new MediaLimitError('Image transfer exceeds media budget');
  if (type !== 'image/gif' && !(type === 'image/webp' && typeof createImageBitmap === 'function')) return null;
  if (signal?.aborted) throw new DOMException('Media load cancelled', 'AbortError');
  if (canUseWorker()) {
    try {
      return await workerDecoder(data, type, { maxEdge, signal });
    } catch (err) {
      if (err?.name === 'AbortError' || err?.name === 'MediaLimitError') throw err;
      if (!err?.workerUnavailable) throw err;
    }
  }
  return await compatMainThreadDecoder(data, type);
}
