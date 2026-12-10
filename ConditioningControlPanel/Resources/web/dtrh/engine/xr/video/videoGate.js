/* ============================================================================
 * engine/xr/video/videoGate.js - how a moving picture reaches a texture in the headset (VR wave 8, lane N).
 *
 * On the real Quest 3 the owner saw broken textures flash briefly whenever a
 * wall card carrying a clip came around. What the page did until now: three.js
 * r169's VideoTexture registers its own requestVideoFrameCallback chain that
 * flags an upload on every presented frame (the spawner's `autoUpdate = false`
 * does nothing in r169, there is no such property), and on top of it the
 * spawner flagged an upload on a timer whatever the decoder was doing. The
 * clips are short loops, so they wrap every few seconds; a wrap is a seek, and
 * on Android a seek flushes the hardware decoder, whose frames are pointers
 * into buffers it recycles. A copy taken in that window reads a buffer that is
 * being reused. This module is the headset tier's answer:
 *
 *   - a texture is uploaded only when a new frame was presented since the last
 *     upload (requestVideoFrameCallback, or the clip's clock when that callback
 *     stays silent in an immersive session), never while the element seeks,
 *     never below HAVE_CURRENT_DATA, never in a looping clip's last moments,
 *     and at most once per rendered frame per video; the upload is made at once,
 *     in the same task as those checks, instead of at some later draw;
 *   - a card wears a still copy of its clip's first frame (its poster) until a
 *     live frame is really in the texture, and goes back to it if the clip
 *     stalls;
 *   - an element retired by its card is paused at once but unloaded only on the
 *     next frame, after its card left the scene, and a live element is never
 *     attached twice;
 *   - one decoder budget for the whole page (shared/quality.js XR_BUDGET.video).
 *
 * The URL flag `vtex` picks the path for a device check: `direct` is exactly
 * the old behaviour (the gate only counts what it sees), `rvfc` (the default)
 * uploads the element straight into the texture behind the gate above, and
 * `canvas` copies each gated frame through a small 2D canvas first. Numbers
 * for the device run go to window.__dtrhVR.video. Loaded only by dynamic
 * import from engine/spawner.js and engine/wallPosters.js on the headset tier,
 * which the desktop app never reaches. Nothing here allocates per frame.
 * ==========================================================================*/

import { XR_BUDGET } from '../../../shared/quality.js';

const V = XR_BUDGET.video;
export const VTEX_PATHS = Object.freeze(['direct', 'rvfc', 'canvas']);
export const VTEX_DEFAULT = 'rvfc';
const PATH_CODE = Object.freeze({ direct: 0, rvfc: 1, canvas: 2 });
const HAVE_CURRENT_DATA = 2;

/** The `vtex` URL flag: direct | rvfc | canvas, anything else is the default. */
export function readVtexFlag(search) {
  let v = null;
  try { v = new URLSearchParams(search || '').get('vtex'); } catch (e) { v = null; }
  return VTEX_PATHS.includes(v) ? v : VTEX_DEFAULT;
}

// ---- the page-wide state: the path, the counters, the decoder slots ----------------------------------------
let PATH = readVtexFlag(typeof location !== 'undefined' ? location.search : '');
/** Proof switch (wave 9b, lane C): ?off=video gives the page no decoder slots, so cards and posters stay
 *  still (a clip the game itself asks for still gets one); the direct path ignores the budget. */
export function readVideoOff(search) {
  let off = '';
  try { off = new URLSearchParams(search || '').get('off') || ''; } catch (e) { off = ''; }
  return off.toLowerCase().split(',').map((s) => s.trim()).includes('video');
}
let MAX = readVideoOff(typeof location !== 'undefined' ? location.search : '') ? 0 : V.maxDecoders;
let used = 0;

/** Numbers only (no address ever lands here): what a device run reads over devtools. */
export const counters = {
  path: PATH_CODE[PATH],  // 0 direct, 1 rvfc, 2 canvas
  live: 0,                // elements holding a decoder now (direct: elements with a source)
  peakLive: 0,
  capRefused: 0,          // a clip not started because the decoder budget was full
  uploads: 0,             // texture uploads made (direct: upload flags the old timer set)
  rvfcFrames: 0,          // presented frames reported by requestVideoFrameCallback
  polledFrames: 0,        // new frames inferred from the clip's clock (the callback was silent)
  skippedNoFrame: 0,      // an upload was due by the old cadence but no new frame existed
  skippedSeeking: 0,
  skippedNotReady: 0,     // below HAVE_CURRENT_DATA
  skippedWrap: 0,         // in a looping clip's last moments, or right after its clock wrapped
  riskySeeking: 0,        // direct only: an upload flagged while the element was seeking
  riskyNotReady: 0,       // direct only: flagged below HAVE_CURRENT_DATA
  riskyNoFrame: 0,        // direct only: flagged with no presented frame since the last flag
  stalls: 0,              // a playing clip that stopped presenting frames
  fallbacks: 0,           // a card that went back to its poster
  posters: 0,
  handoverRefused: 0,     // an element already worn by a live card offered to another
  retired: 0,
};

/** Tests and the device check: choose the path and the budget, zero everything. */
export function resetVideoGate({ path = VTEX_DEFAULT, maxDecoders = V.maxDecoders } = {}) {
  PATH = VTEX_PATHS.includes(path) ? path : VTEX_DEFAULT;
  MAX = maxDecoders;
  used = 0;
  for (const k of Object.keys(counters)) counters[k] = 0;
  counters.path = PATH_CODE[PATH];
}

export const videoPath = () => PATH;

/** Room for one more decoder? (the direct path keeps the old, uncapped behaviour) */
export function canReserve() { return PATH === 'direct' || used < MAX; }

/** Take a decoder slot; null when the budget is full. `force` (a clip the game itself asked for) always gets
 *  one. The token's free() gives it back exactly once. On the direct path the token counts nothing. */
export function reserveSlot(force = false) {
  if (PATH === 'direct') return { free() {} };
  if (!force && used >= MAX) { counters.capRefused++; return null; }
  used++;
  counters.live = used;
  if (used > counters.peakLive) counters.peakLive = used;
  let held = true;
  return {
    free() {
      if (!held) return;
      held = false;
      used = Math.max(0, used - 1);
      counters.live = used;
    },
  };
}

function publish() {
  if (typeof window === 'undefined') return;
  const d = window.__dtrhVR;
  if (d && d.video !== counters) d.video = counters;
}

function unload(video) {
  try { video.pause(); } catch (e) { /* ignore */ }
  try { video.removeAttribute('src'); video.load(); } catch (e) { /* ignore */ }
}

function defaultCanvas(w, h) {
  if (typeof document === 'undefined') return null;
  const c = document.createElement('canvas');
  c.width = w; c.height = h;
  return c;
}

/**
 * createVideoGate({ THREE, upload, now?, createCanvas? })
 *   upload(texture) -> true once that texture's current version is in the GPU (the spawner passes
 *   renderer.initTexture plus a version check; tests pass a fake).
 * -> { path, gated, attach(video, slot), giveBack(slot, video), frame(), flush(), noteDirect(video), counters }
 */
export function createVideoGate({ THREE, upload, now = () => performance.now(), createCanvas = defaultCanvas }) {
  const path = PATH;
  const owners = new WeakMap();   // element -> its live entry
  const retiring = [];            // entries retired this frame, unloaded on the next
  let frameNo = 0;

  // A texture the renderer treats as video (texImage2D on every upload, the sRGB decode in the shader) but
  // which never flags itself: three's VideoTexture would start its own requestVideoFrameCallback chain.
  // Poster and live texture share the flag, so a card switching between them keeps its shader program.
  function videoFlagged(tex) {
    tex.isVideoTexture = true;
    tex.update = () => {};
    tex.colorSpace = THREE.SRGBColorSpace;
    tex.minFilter = THREE.LinearFilter;
    tex.magFilter = THREE.LinearFilter;
    tex.generateMipmaps = false;
    return tex;
  }

  function fit(video, maxDim) {
    const w = video.videoWidth || maxDim, h = video.videoHeight || maxDim;
    const k = Math.min(1, maxDim / Math.max(w, h));
    return [Math.max(2, Math.round(w * k)), Math.max(2, Math.round(h * k))];
  }

  function attach(video, slot) {
    if (!video) return null;
    if (owners.has(video)) {
      counters.handoverRefused++;
      if (slot) slot.free();
      return null;
    }
    const hasRvfc = typeof video.requestVideoFrameCallback === 'function';
    let live = null, lctx = null, lw = 0, lh = 0;
    let poster = null;
    let shown = null, confirmed = false, stalled = false, retired = false;
    let pending = false, rvfcId = 0, lastRvfcAt = -1e9, lastNewAt = now(), lastUploadAt = -1e9, lastSkipAt = -1e9;
    let lastTick = -1, lastCT = -1, wrapHold = 0, wasPlaying = false, playingSince = now();

    function markNew(t) { pending = true; lastNewAt = t; }
    function onFrame() {
      if (retired) return;
      counters.rvfcFrames++;
      const t = now();
      lastRvfcAt = t;
      markNew(t);
      try { rvfcId = video.requestVideoFrameCallback(onFrame); } catch (e) { rvfcId = 0; }
    }
    // a seek (a loop's wrap is one) makes whatever frame was pending a frame from before it
    function onSeeking() { pending = false; }
    if (hasRvfc) { try { rvfcId = video.requestVideoFrameCallback(onFrame); } catch (e) { rvfcId = 0; } }
    video.addEventListener('seeking', onSeeking);
    video.addEventListener('emptied', onSeeking);

    function makePoster() {
      if (poster || video.seeking || !(video.readyState >= HAVE_CURRENT_DATA)) return;
      const [w, h] = fit(video, V.posterMaxDim);
      const c = createCanvas(w, h);
      const x = c && c.getContext && c.getContext('2d');
      if (!x) return;
      try { x.drawImage(video, 0, 0, w, h); } catch (e) { return; }
      poster = videoFlagged(new THREE.CanvasTexture(c));
      counters.posters++;
      if (!shown) shown = poster;
    }

    function ensureLive() {
      if (live) return;
      if (path === 'canvas') {
        [lw, lh] = fit(video, V.canvasMaxDim);
        const c = createCanvas(lw, lh);
        lctx = c && c.getContext ? c.getContext('2d') : null;
        live = videoFlagged(new THREE.CanvasTexture(c));
      } else {
        live = videoFlagged(new THREE.Texture(video));
      }
    }

    function nearEnd() {
      const d = video.duration;
      return !!video.loop && isFinite(d) && d > V.endGuardS * 4 && video.currentTime > d - V.endGuardS;
    }

    const entry = {
      video,
      get poster() { return poster; },
      get live() { return live; },
      /** The texture the card should wear now: the poster until a live frame is confirmed, the poster again
       *  while stalled, null until either exists (the card stays hidden). */
      get shown() { return shown; },
      get confirmed() { return confirmed; },
      get stalled() { return stalled; },
      get retired() { return retired; },
      /** Once a frame per card. interval = seconds between uploads at most (the distance tiers);
       *  playing = the clip is meant to be moving now. Returns true when it uploaded. */
      tick(interval, playing) {
        if (retired || lastTick === frameNo) return false;
        lastTick = frameNo;
        const t = now();
        if (!poster) makePoster();
        if (playing && !wasPlaying) playingSince = t;
        wasPlaying = playing;
        // The clip's clock, read every tick: a wrap (it ran backwards) holds uploads for two ticks, and when the
        // frame callback stays silent (it may never fire inside an immersive session) a clock that moved
        // stands in for a presented frame.
        const ct = video.currentTime;
        const moved = typeof ct === 'number' && ct !== lastCT;
        const wrapped = moved && lastCT >= 0 && ct < lastCT;
        if (moved) lastCT = ct;
        if (wrapped) wrapHold = 2;
        else if (moved && wrapHold <= 0 && playing && (!hasRvfc || t - Math.max(lastRvfcAt, playingSince) > V.rvfcSilentMs)) {
          markNew(t);
          counters.polledFrames++;
        }
        const due = (t - lastUploadAt) >= interval * 1000 - 0.5;
        let did = false;
        if (!pending) {
          if (due && playing && confirmed && (t - lastSkipAt) >= interval * 1000 - 0.5) { counters.skippedNoFrame++; lastSkipAt = t; }
        } else if (due) {
          pending = false;
          if (video.seeking) counters.skippedSeeking++;
          else if (!(video.readyState >= HAVE_CURRENT_DATA)) counters.skippedNotReady++;
          else if (nearEnd() || wrapHold > 0) counters.skippedWrap++;
          else {
            ensureLive();
            let drew = true;
            if (path === 'canvas') {
              try { if (lctx) lctx.drawImage(video, 0, 0, lw, lh); else drew = false; } catch (e) { drew = false; }
            }
            if (drew) {
              const ok = upload(live);
              counters.uploads++;
              lastUploadAt = t;
              did = true;
              if (ok) {
                if (!confirmed || stalled) shown = live;
                confirmed = true;
                stalled = false;
              }
            }
          }
        }
        if (wrapHold > 0) wrapHold--;
        if (playing && !stalled && t - Math.max(lastNewAt, playingSince) > V.stallMs) {
          stalled = true;
          counters.stalls++;
          if (shown === live && poster) { shown = poster; counters.fallbacks++; }
        }
        return did;
      },
      /** The card is done with it: paused now, unloaded on the next frame (its card left the scene first). */
      retire() {
        if (retired) return;
        retired = true;
        pending = false;
        try { video.pause(); } catch (e) { /* ignore */ }
        if (rvfcId && typeof video.cancelVideoFrameCallback === 'function') {
          try { video.cancelVideoFrameCallback(rvfcId); } catch (e) { /* ignore */ }
        }
        video.removeEventListener('seeking', onSeeking);
        video.removeEventListener('emptied', onSeeking);
        entry.retireFrame = frameNo;
        retiring.push(entry);
        counters.retired++;
      },
      /** (internal) the next frame after retire: let the decoder go and free the textures. */
      finish() {
        unload(video);
        if (live) { try { live.dispose(); } catch (e) { /* ignore */ } }
        if (poster) { try { poster.dispose(); } catch (e) { /* ignore */ } }
        if (owners.get(video) === entry) owners.delete(video);
        if (slot) slot.free();
      },
      retireFrame: -1,
    };
    owners.set(video, entry);
    makePoster();
    return entry;
  }

  /** A clip that failed before it reached a card: unload it now and give its slot back. */
  function giveBack(slot, video) {
    if (video) unload(video);
    if (slot) slot.free();
  }

  function drain(all) {
    let k = 0;
    for (let i = 0; i < retiring.length; i++) {
      const e = retiring[i];
      if (all || e.retireFrame < frameNo) e.finish();
      else retiring[k++] = e;
    }
    retiring.length = k;
  }

  // ---- the direct path: the old behaviour, observed ----
  const watched = new Set();
  const watch = new WeakMap();
  function noteDirect(video) {
    if (!video) return;
    let w = watch.get(video);
    if (!w) {
      w = { fresh: true };
      watch.set(video, w);
      watched.add(video);
      if (typeof video.requestVideoFrameCallback === 'function') {
        const f = () => { w.fresh = true; counters.rvfcFrames++; try { video.requestVideoFrameCallback(f); } catch (e) { /* ignore */ } };
        try { video.requestVideoFrameCallback(f); } catch (e) { /* ignore */ }
      } else w.noRvfc = true;
    }
    counters.uploads++;
    if (video.seeking) counters.riskySeeking++;
    if (!(video.readyState >= HAVE_CURRENT_DATA)) counters.riskyNotReady++;
    if (!w.noRvfc && !w.fresh) counters.riskyNoFrame++;
    w.fresh = false;
  }
  function countDirect() {
    let n = 0;
    for (const v of watched) {
      if (v.src || (v.getAttribute && v.getAttribute('src'))) n++;
      else watched.delete(v);
    }
    counters.live = n;
    if (n > counters.peakLive) counters.peakLive = n;
  }

  return {
    path,
    gated: path !== 'direct',
    counters,
    canReserve,
    reserve: reserveSlot,
    attach,
    giveBack,
    noteDirect,
    /** Once at the top of every rendered frame: unload what was retired last frame, publish the numbers. */
    frame() {
      frameNo++;
      if (retiring.length) drain(false);
      if (path === 'direct' && (frameNo % 30) === 0) countDirect();
      publish();
    },
    /** Teardown: unload everything retired, now. */
    flush() { drain(true); },
    get frameNo() { return frameNo; },
  };
}
