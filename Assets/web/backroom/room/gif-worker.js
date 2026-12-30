// Off-main-thread GIF (and animated WebP) decoder worker for WebKitGTK and browsers without ImageDecoder.
// Reuses the vendored omggif reader and transfers resized ImageBitmaps back to the main thread.
import { GifReader } from '../../dtrh/vendor/omggif/omggif.module.js';
import { webpFrames } from './image-frames.js';

const MAX_BYTES = 32 * 1024 * 1024;
const MAX_PIXELS = 4 * 1024 * 1024;
const MAX_FRAMES = 2000;
const DEFAULT_MAX_EDGE = 512;

function clearRectRgba(rgba, width, x, y, w, h) {
  for (let row = y; row < y + h; row++) {
    const start = (row * width + x) * 4;
    rgba.fill(0, start, start + w * 4);
  }
}

export function createGifWorkerRuntime({
  postMessage: post,
  OffscreenCanvas: CanvasCtor = globalThis.OffscreenCanvas,
  createImageBitmap: createBitmap = globalThis.createImageBitmap,
  Blob: BlobCtor = globalThis.Blob,
} = {}) {
  const jobs = new Map();

  function closeJob(id) {
    const job = jobs.get(id);
    if (!job) return;
    jobs.delete(id);
    job.prevSnap = null;
    job.rgba = null;
    job.rgbaImage = null;
    if (job.workCanvas) job.workCanvas.width = job.workCanvas.height = 1;
    if (job.outCanvas) job.outCanvas.width = job.outCanvas.height = 1;
  }

  async function handleInit(msg) {
    const { id, data, mediaType, maxEdge } = msg;
    try {
      if (!data || data.byteLength > MAX_BYTES) {
        post({ type: 'init', id, ok: false, reason: 'budget', error: 'Image transfer exceeds media budget' });
        return;
      }
      if (typeof CanvasCtor !== 'function' || typeof createBitmap !== 'function') {
        post({ type: 'init', id, ok: false, reason: 'unavailable', error: 'OffscreenCanvas or createImageBitmap unavailable' });
        return;
      }

      let reader = null;
      let frames, width, height, background = 'rgba(0,0,0,0)';
      if (mediaType === 'image/gif') {
        reader = new GifReader(new Uint8Array(data));
        width = reader.width;
        height = reader.height;
        frames = Array.from({ length: reader.numFrames() }, (_, i) => {
          const info = reader.frameInfo(i);
          return { ...info, delay: info.delay * 10 };
        });
      } else if (mediaType === 'image/webp' && typeof BlobCtor === 'function') {
        ({ width, height, background, frames } = webpFrames(data));
      } else {
        post({ type: 'init', id, ok: false, reason: 'unsupported', error: 'Unsupported media type' });
        return;
      }

      if (!frames.length || !width || !height || width * height > MAX_PIXELS || frames.length > MAX_FRAMES) {
        post({ type: 'init', id, ok: false, reason: 'budget', error: 'Animation exceeds media budget' });
        return;
      }
      if (frames.some((f) => f.x + f.width > width || f.y + f.height > height)) {
        post({ type: 'init', id, ok: false, reason: 'budget', error: 'Animation frame exceeds image bounds' });
        return;
      }

      const edge = Math.max(1, Number(maxEdge) || DEFAULT_MAX_EDGE);
      const scale = Math.min(1, edge / Math.max(width, height));
      const outW = Math.max(1, Math.round(width * scale));
      const outH = Math.max(1, Math.round(height * scale));

      const workCanvas = new CanvasCtor(width, height);
      const workCtx = workCanvas.getContext('2d');
      if (!workCtx) {
        post({ type: 'init', id, ok: false, reason: 'unavailable', error: 'OffscreenCanvas 2D context unavailable' });
        return;
      }
      const outCanvas = outW !== width || outH !== height ? new CanvasCtor(outW, outH) : null;
      const outCtx = outCanvas ? outCanvas.getContext('2d') : null;
      if (outCanvas && !outCtx) {
        post({ type: 'init', id, ok: false, reason: 'unavailable', error: 'OffscreenCanvas output context unavailable' });
        return;
      }

      const rgbaImage = reader
        ? (typeof workCtx.createImageData === 'function'
          ? workCtx.createImageData(width, height)
          : { width, height, data: new Uint8ClampedArray(width * height * 4) })
        : null;

      jobs.set(id, {
        reader,
        width,
        height,
        background,
        frames,
        rgbaImage,
        rgba: rgbaImage ? rgbaImage.data : null,
        prevSnap: null,
        workCanvas,
        workCtx,
        outCanvas,
        outCtx,
        outW,
        outH,
        last: -1,
      });

      post({ type: 'init', id, ok: true, frameCount: frames.length, width, height, outW, outH });
    } catch (err) {
      closeJob(id);
      post({ type: 'init', id, ok: false, reason: 'parse', error: err?.message || 'GIF worker init failed' });
    }
  }

  async function handleDecode(msg) {
    const { id, frameIndex } = msg;
    const job = jobs.get(id);
    if (!job) {
      post({ type: 'error', id, frameIndex, error: 'Closed or nonsequential image' });
      return;
    }
    if (frameIndex < 0 || frameIndex >= job.frames.length || (frameIndex !== 0 && frameIndex !== job.last + 1)) {
      post({ type: 'error', id, frameIndex, error: 'Closed or nonsequential image' });
      return;
    }
    try {
      const f = job.frames[frameIndex];
      if (job.reader) {
        if (frameIndex === 0) {
          job.rgba.fill(0);
          job.prevSnap = null;
        } else {
          const prev = job.frames[job.last];
          if (prev.disposal === 2) clearRectRgba(job.rgba, job.width, prev.x, prev.y, prev.width, prev.height);
          else if (prev.disposal === 3 && job.prevSnap) job.rgba.set(job.prevSnap);
        }
        job.prevSnap = f.disposal === 3 ? new Uint8ClampedArray(job.rgba) : null;
        job.reader.decodeAndBlitFrameRGBA(frameIndex, job.rgba);
        job.last = frameIndex;
        job.workCtx.putImageData(job.rgbaImage, 0, 0);
      } else {
        if (frameIndex === 0) {
          job.workCtx.clearRect(0, 0, job.width, job.height);
          job.workCtx.fillStyle = job.background;
          job.workCtx.fillRect(0, 0, job.width, job.height);
        } else {
          const prev = job.frames[job.last];
          if (prev.disposal === 1) {
            job.workCtx.clearRect(prev.x, prev.y, prev.width, prev.height);
            job.workCtx.fillStyle = job.background;
            job.workCtx.fillRect(prev.x, prev.y, prev.width, prev.height);
          }
        }
        const part = await createBitmap(new BlobCtor([f.file], { type: 'image/webp' }));
        if (!jobs.has(id)) {
          try { part?.close?.(); } catch {}
          return;
        }
        try {
          if (f.replace) job.workCtx.clearRect(f.x, f.y, f.width, f.height);
          job.workCtx.drawImage(part, f.x, f.y);
        } finally {
          try { part?.close?.(); } catch {}
        }
        job.last = frameIndex;
      }

      let targetCanvas = job.workCanvas;
      if (job.outCanvas) {
        job.outCtx.clearRect(0, 0, job.outW, job.outH);
        job.outCtx.drawImage(job.workCanvas, 0, 0, job.outW, job.outH);
        targetCanvas = job.outCanvas;
      }
      const bitmap = await createBitmap(targetCanvas);
      if (!jobs.has(id)) {
        try { bitmap?.close?.(); } catch {}
        return;
      }
      const durationUs = (f.delay < 20 ? 100 : f.delay) * 1000;
      post({
        type: 'frame',
        id,
        frameIndex,
        bitmap,
        width: job.outW,
        height: job.outH,
        durationUs,
      }, [bitmap]);
    } catch (err) {
      post({ type: 'error', id, frameIndex, error: err?.message || 'GIF worker decode failed' });
    }
  }

  function onMessage(msg) {
    if (!msg || typeof msg !== 'object') return;
    if (msg.type === 'init') return handleInit(msg);
    if (msg.type === 'decode') return handleDecode(msg);
    if (msg.type === 'close') closeJob(msg.id);
  }

  return {
    onMessage,
    get activeJobs() { return jobs.size; },
    dispose() {
      for (const id of [...jobs.keys()]) closeJob(id);
    },
  };
}

if (typeof self !== 'undefined' && typeof window === 'undefined' && typeof document === 'undefined' && typeof self.postMessage === 'function') {
  const runtime = createGifWorkerRuntime({
    postMessage: (msg, transfer) => self.postMessage(msg, transfer),
  });
  self.onmessage = (event) => { void runtime.onMessage(event.data); };
}
