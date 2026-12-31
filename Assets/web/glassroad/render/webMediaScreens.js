/* Display-only web pictures stay behind the game canvas. Zero-alpha world faces
 * punch depth-tested windows through it, so scenery still occludes the pictures.
 * These images and clips never become GPU textures or server-side copies.
 *
 * CLIPS & GIF BUDGET (render/mediaBudget.js). Only the nearest visible faces play
 * live video (capped at 4 desktop, 2 shm/phone) or animate GIFs; off-budget GIFs
 * rasterize to static stills via mediaBudget.js and unready/errored slots fall back
 * to ready stills so no billboard ever exposes a dark void. */
import { Group, InstancedMesh, PlaneGeometry, MeshBasicNodeMaterial, Matrix4, Vector3, NoBlending } from 'three/webgpu';
import { vec3, float } from 'three/tsl';
import { isVideo, displayVideo } from '../host/scrolllerFeed.js';
import { createMediaBudget } from './mediaBudget.js';

const ZERO = new Matrix4().makeScale(0, 0, 0);
const ZERO_E = ZERO.elements;
export const OFF_KEEP_S = 5;
export const GENTLE_RATE = .5;
/** Concurrent playing clips by quality tier. */
export const maxPlayingFor = (tier) => tier === 'phone' ? 2 : 4;

/** CSS homogeneous transform for a world rectangle. No per-pixel readback. */
export function panelTransform(slot, camera, width, height, out = new Matrix4()) {
  const { C, X, Y, Z, w, h } = slot;
  out.set(X[0] * w, -Y[0] * h, Z[0], C[0] - X[0] * w / 2 + Y[0] * h / 2,
    X[1] * w, -Y[1] * h, Z[1], C[1] - X[1] * w / 2 + Y[1] * h / 2,
    X[2] * w, -Y[2] * h, Z[2], C[2] - X[2] * w / 2 + Y[2] * h / 2, 0, 0, 0, 1);
  out.premultiply(camera.matrixWorldInverse).premultiply(camera.projectionMatrix);
  const e = out.elements;
  for (const k of [0, 4, 8, 12]) {
    e[k] = (e[k] + e[k + 3]) * width / 2;
    e[k + 1] = (-e[k + 1] + e[k + 3]) * height / 2;
    e[k + 2] = 0;
  }
  e[10] = 1;
  return out;
}

const imgReady = (el) => !!el && !el.error && !!el.complete && el.naturalWidth > 0
  && (el.naturalHeight === undefined || el.naturalHeight > 0);
const videoReady = (v) => !!v && !v.error && v.readyState >= 2
  && (v.videoWidth === undefined || (v.videoWidth > 0 && v.videoHeight > 0));
const cornersInFront = (e) => {
  const w00 = e[15], w10 = e[3] + e[15], w01 = e[7] + e[15], w11 = e[3] + e[7] + e[15];
  return w00 > 1e-3 && w10 > 1e-3 && w01 > 1e-3 && w11 > 1e-3
    && Number.isFinite(e[12]) && Number.isFinite(e[13]);
};

export function createWebMediaScreens({
  scene,
  slots,
  canvas,
  isVisible = () => true,
  maxPlaying = () => 4,
  tier = () => 'high',
  shmCompositor = () => false,
  poolVideos = undefined,
  budget: passedBudget = null,
  document: doc = globalThis.document,
} = {}) {
  const group = new Group(); group.name = 'web-media-windows';
  const geometry = new PlaneGeometry(1, 1);
  // Opaque ordering and depth writes matter: transparent blending would retain
  // the scene alpha and could show the wrong panel through a nearer cabinet.
  const material = new MeshBasicNodeMaterial({ blending: NoBlending, depthWrite: true });
  material.colorNode = vec3(.11, .07, .12); material.opacityNode = float(0);
  material.polygonOffset = true; material.polygonOffsetFactor = -2; material.polygonOffsetUnits = -4;
  const windows = new InstancedMesh(geometry, material, Math.max(1, slots.length));
  windows.frustumCulled = false;
  // Render after afterimageBackdrop (0.1) and before transparent passes (>= 0.2).
  windows.renderOrder = 0.15;
  group.add(windows); scene?.add(group);
  for (let i = 0; i < windows.count; i++) windows.setMatrixAt(i, ZERO);

  const readTier = () => (typeof tier === 'function' ? tier() : tier) || 'high';
  const readShm = () => !!(typeof shmCompositor === 'function' ? shmCompositor() : shmCompositor);
  const ownsBudget = !passedBudget;
  const budget = passedBudget || createMediaBudget({ tier: readTier, shmCompositor: readShm, document: doc });
  const usePooled = poolVideos !== undefined ? !!poolVideos : (slots.length > 4 || readShm());

  let root = null, feed = null, age = 0, lastTurn = -1;
  const rows = slots.map((slot, index) => ({
    index, slot, panel: null, element: null, image: null, video: null, label: null,
    pooledVideo: null, still: '', clip: '', offFor: 0, dist: 0,
    winOn: false, tx: '', zi: '', disp: '', vDisp: '', iDisp: '', lDisp: '', credit: null,
  }));
  const domPool = [];
  const videoPool = [];
  const matrix = new Matrix4(), eye = new Vector3(), centre = new Vector3(), axis = new Vector3(), clip = new Vector3();
  const bx = new Vector3(), by = new Vector3(), bz = new Vector3();
  const m3d = new Array(16);
  const shown = [];
  const previousStyle = canvas ? { position: canvas.style.position, zIndex: canvas.style.zIndex } : null;
  let motion = null;
  try { motion = doc?.defaultView?.matchMedia?.('(prefers-reduced-motion: reduce)') || null; } catch { motion = null; }

  const pauseAll = () => {
    if (usePooled) {
      for (const vp of videoPool) if (vp.src) { try { vp.el.pause(); } catch { /* gone */ } }
    } else {
      for (const row of rows) if (row.clip) { try { row.video.pause(); } catch { /* gone */ } }
    }
  };
  const onVisibility = () => { if (doc?.hidden) pauseAll(); };
  doc?.addEventListener?.('visibilitychange', onVisibility);

  function makePanelDom(aspectH) {
    const el = doc.createElement('div');
    el.style.cssText = 'position:absolute;left:0;top:0;width:256px;height:' + aspectH + 'px;transform-origin:0 0;overflow:hidden;display:none;background:#221c30';
    const img = doc.createElement('img');
    img.decoding = 'auto';
    img.style.cssText = 'width:100%;height:100%;object-fit:cover;display:block';
    const label = doc.createElement('span'); label.textContent = 'via Scrolller';
    label.style.cssText = 'position:absolute;left:2%;bottom:1%;font:600 12px/1.2 sans-serif;color:white;text-shadow:0 0 2px black';
    let video = null;
    if (!usePooled) {
      video = displayVideo(doc);
      if (video) video.style.cssText = 'width:100%;height:100%;object-fit:cover;display:none';
      el.append(img, video, label);
    } else {
      el.append(img, label);
    }
    root.append(el);
    return {
      el, img, preloadImg: null, preloadUrl: '', video, label,
      slotIdx: -1, heightPx: aspectH, tx: '', zi: '', disp: 'none', iDisp: 'block', lDisp: '', credit: 'via Scrolller',
    };
  }

  function ensureRoot() {
    if (root || !doc || !canvas) return;
    root = doc.createElement('div'); root.setAttribute('aria-hidden', 'true'); root.className = 'gr-web-media';
    root.style.cssText = 'position:fixed;inset:0;overflow:hidden;pointer-events:none;z-index:0;background:#0b0a12';
    canvas.style.position = 'relative'; canvas.style.zIndex = '1';
    canvas.parentNode.insertBefore(root, canvas);
    if (!usePooled) {
      for (const row of rows) {
        const panel = makePanelDom(256 * row.slot.h / row.slot.w);
        row.panel = panel; row.element = panel.el; row.image = panel.img; row.video = panel.video; row.label = panel.label;
      }
      return;
    }
    const lim = budget.limits();
    const panelCap = Math.min(rows.length, lim.maxDomPanels);
    for (let i = 0; i < panelCap; i++) {
      const h = rows[i] ? (256 * rows[i].slot.h / rows[i].slot.w) : 256;
      domPool.push(makePanelDom(h));
    }
    const vidCap = Math.min(Math.max(0, maxPlaying() | 0) || lim.maxVideos, lim.maxVideos);
    for (let i = 0; i < vidCap; i++) {
      const v = displayVideo(doc);
      if (!v) break;
      v.style.cssText = 'width:100%;height:100%;object-fit:cover;display:none';
      videoPool.push({ el: v, src: '', slotIdx: -1, lastSwapAt: -Infinity, freedAt: -Infinity, vDisp: 'none' });
    }
  }

  function writeMatrixZero(i, row) {
    if (!row.winOn) return false;
    windows.setMatrixAt(i, ZERO);
    row.winOn = false;
    return true;
  }

  function writeMatrixSlot(i, row, sl) {
    matrix.makeBasis(bx.set(...sl.X).multiplyScalar(sl.w), by.set(...sl.Y).multiplyScalar(sl.h), bz.set(...sl.Z));
    matrix.setPosition(...sl.C);
    const dst = windows.instanceMatrix.array, base = i * 16, src = matrix.elements;
    let same = row.winOn;
    if (same) {
      for (let k = 0; k < 16; k++) {
        if (Math.abs(dst[base + k] - src[k]) > 1e-6) { same = false; break; }
      }
    }
    if (same) return false;
    windows.setMatrixAt(i, matrix);
    row.winOn = true;
    return true;
  }

  function setPanelDisplay(panel, disp) {
    if (!panel || panel.disp === disp) return;
    panel.disp = disp;
    panel.el.style.display = disp;
  }

  function setImgDisplay(panel, disp) {
    if (!panel || panel.iDisp === disp) return;
    panel.iDisp = disp;
    panel.img.style.display = disp;
  }

  function setVideoDisplay(holder, disp) {
    if (!holder) return;
    if (holder.vDisp === disp) return;
    holder.vDisp = disp;
    const v = holder.el || holder.video;
    if (v) v.style.display = disp;
  }

  function clearVideoElement(v) {
    try { v.pause(); v.removeAttribute('src'); v.removeAttribute('poster'); v.load?.(); } catch { /* gone */ }
  }

  function stripVideosFromPanel(panel, keepEl = null) {
    const kids = panel?.el?.children;
    if (!kids || !kids.length) return;
    for (let j = kids.length - 1; j >= 0; j--) {
      const ch = kids[j];
      if (ch !== panel.img && ch !== panel.label && ch !== keepEl) {
        try { ch.remove?.(); } catch { /* gone */ }
        if (ch.parentNode === panel.el) {
          try { panel.el.removeChild?.(ch); } catch { /* gone */ }
          if (Array.isArray(kids) && kids[j] === ch) kids.splice(j, 1);
        }
      }
    }
  }

  /** Let go of a face's clip: no src, load() frees the decoder. */
  function freeClip(row) {
    if (usePooled) {
      const vp = row.pooledVideo;
      if (!vp) { row.clip = ''; stripVideosFromPanel(row.panel); return; }
      if (vp.slotIdx === row.index) vp.slotIdx = -1;
      setVideoDisplay(vp, 'none');
      if (vp.el.parentNode) { try { vp.el.remove?.(); } catch { /* gone */ } }
      stripVideosFromPanel(row.panel);
      if (vp.src) {
        clearVideoElement(vp.el);
        budget.noteVideoFreed(vp);
      }
      row.pooledVideo = null;
      row.clip = '';
      return;
    }
    if (!row.clip) return;
    clearVideoElement(row.video);
    row.clip = '';
  }

  function detachPooledVideo(row) {
    const vp = row.pooledVideo;
    if (!vp) { stripVideosFromPanel(row.panel); return; }
    if (vp.slotIdx === row.index) vp.slotIdx = -1;
    setVideoDisplay(vp, 'none');
    try { vp.el.pause(); } catch { /* gone */ }
    if (vp.el.parentNode) { try { vp.el.remove?.(); } catch { /* gone */ } }
    stripVideosFromPanel(row.panel);
    row.pooledVideo = null;
    row.clip = '';
  }

  function setStill(row, url) {
    if (row.still === url) return;
    row.still = url;
    const img = row.panel ? row.panel.img : row.image;
    if (!img) return;
    if (url) {
      img.decoding = 'auto';
      img.src = url;
      if (!imgReady(img)) img.decode?.().catch?.(() => {});
    } else {
      img.removeAttribute('src');
    }
  }

  function clearPreload(panel) {
    if (!panel) return;
    if (panel.preloadUrl) {
      panel.preloadUrl = '';
      panel.preloadImg?.removeAttribute?.('src');
    }
  }

  function releasePanel(row) {
    if (!usePooled || !row.panel) return;
    const panel = row.panel;
    setPanelDisplay(panel, 'none');
    setImgDisplay(panel, 'none');
    setStill(row, '');
    clearPreload(panel);
    if (row.pooledVideo?.el?.parentNode === panel.el) {
      try { row.pooledVideo.el.remove?.(); } catch { /* gone */ }
    }
    stripVideosFromPanel(panel);
    panel.slotIdx = -1;
    row.panel = null;
  }

  function acquirePanel(row) {
    if (!usePooled) return row.panel;
    if (row.panel && row.panel.slotIdx === row.index) return row.panel;
    let panel = domPool.find(p => p.slotIdx < 0);
    if (!panel) return null;
    stripVideosFromPanel(panel);
    panel.img.removeAttribute('src');
    clearPreload(panel);
    setImgDisplay(panel, 'none');
    row.still = '';
    panel.slotIdx = row.index;
    const h = 256 * row.slot.h / row.slot.w;
    if (Math.abs(panel.heightPx - h) > 0.1) {
      panel.heightPx = h;
      panel.el.style.height = h + 'px';
    }
    row.panel = panel;
    return panel;
  }

  /** Close a face. `keep` (off-screen for a moment) pauses its clip instead of freeing it. */
  function hide(row, i, keep = false) {
    let changed = writeMatrixZero(i, row);
    if (row.panel) setPanelDisplay(row.panel, 'none');
    else if (row.element) { row.element.style.display = 'none'; }
    if (usePooled) {
      const vp = row.pooledVideo;
      if (keep && vp && vp.src) {
        try { vp.el.pause(); } catch { /* gone */ }
        setVideoDisplay(vp, 'none');
        if (vp.el.parentNode) { try { vp.el.remove?.(); } catch { /* gone */ } }
      } else {
        freeClip(row);
      }
      setStill(row, '');
      releasePanel(row);
    } else {
      if (keep && row.clip) { try { row.video.pause(); } catch { /* gone */ } }
      else freeClip(row);
      setStill(row, '');
    }
    return changed;
  }

  function formatMatrix3d(e) {
    for (let k = 0; k < 16; k++) {
      const v = e[k];
      m3d[k] = (k === 12 || k === 13) ? Math.round(v * 100) / 100 : Math.round(v * 1e5) / 1e5;
    }
    return 'matrix3d(' + m3d.join(',') + ')';
  }

  function pickStillFallback(seed, preferNonGif = false) {
    if (!feed || typeof feed.stillFor !== 'function') return null;
    const scanN = Math.max(24, Math.min(96, (feed.stillCount || 0) + 16));
    let firstGif = null;
    for (let k = 0; k < scanN; k++) {
      const s = feed.stillFor(seed + k);
      if (!imgReady(s)) continue;
      if (!preferNonGif || !budget.isGif(s) || budget.hasStill?.(s)) return s;
      if (!firstGif) firstGif = s;
    }
    return firstGif;
  }

  function resolveStillUrl(candidate, allowGifAnim) {
    if (!candidate) return { url: '', animated: false, frozen: false };
    if (typeof candidate === 'string') return { url: candidate, animated: false, frozen: false };
    if (!imgReady(candidate)) return { url: '', animated: false, frozen: false };
    const r = budget.resolveImage(candidate, { allowAnimate: allowGifAnim });
    if (r.ready) return { url: r.url, animated: r.animated, frozen: !!r.frozen };
    return { url: '', animated: false, frozen: false };
  }

  function resolveOrFallback(candidate, seed, allowGifAnim, maxAnimGifs) {
    if (imgReady(candidate)) {
      const res = resolveStillUrl(candidate, allowGifAnim);
      if (res.url) return res;
    }
    const fb = pickStillFallback(seed, !allowGifAnim);
    if (fb) {
      const fbRes = resolveStillUrl(fb, allowGifAnim);
      if (fbRes.url) return fbRes;
      if (imgReady(fb)) {
        const isGif = budget.isGif(fb);
        if (!isGif || allowGifAnim || maxAnimGifs > 0) {
          return { url: fb.src, animated: isGif, frozen: false };
        }
      }
    }
    if (imgReady(candidate)) {
      return { url: candidate.src, animated: budget.isGif(candidate), frozen: false };
    }
    return { url: '', animated: false, frozen: false };
  }

  function acquirePooledVideo(row, panel, url, poster) {
    let vp = row.pooledVideo;
    if (vp && vp.src === url) {
      stripVideosFromPanel(panel, vp.el);
      if (vp.el.parentNode !== panel.el) panel.el.insertBefore(vp.el, panel.label);
      vp.slotIdx = row.index;
      row.clip = url;
      return vp;
    }
    // Reuse another pooled video already holding this exact URL if available.
    const same = videoPool.find(p => p.src === url && (p.slotIdx < 0 || rows[p.slotIdx]?.offFor > 0));
    if (same) {
      if (vp && vp !== same) detachPooledVideo(row);
      if (same.slotIdx >= 0 && rows[same.slotIdx]) {
        rows[same.slotIdx].pooledVideo = null;
        rows[same.slotIdx].clip = '';
      }
      same.slotIdx = row.index;
      stripVideosFromPanel(panel, same.el);
      panel.el.insertBefore(same.el, panel.label);
      row.pooledVideo = same;
      row.clip = url;
      return same;
    }
    // Find a free or evictable pooled video slot (empty, then longest offscreen).
    if (!vp) {
      vp = videoPool.find(p => !p.src);
      if (!vp) {
        let best = null, bestOff = 0;
        for (const p of videoPool) {
          if (p.slotIdx < 0) { best = p; break; }
          const owner = rows[p.slotIdx];
          if (owner && owner.offFor > bestOff) { best = p; bestOff = owner.offFor; }
        }
        vp = best;
      }
    }
    if (!vp || !budget.canSwapVideo(vp, url)) return null;
    if (vp.slotIdx >= 0 && vp.slotIdx !== row.index && rows[vp.slotIdx]) {
      rows[vp.slotIdx].pooledVideo = null;
      rows[vp.slotIdx].clip = '';
    }
    if (vp.src && vp.src !== url) clearVideoElement(vp.el);
    vp.slotIdx = row.index;
    stripVideosFromPanel(panel, vp.el);
    if (vp.el.parentNode !== panel.el) panel.el.insertBefore(vp.el, panel.label);
    vp.el.preload = 'auto';
    if (poster) vp.el.poster = poster; else vp.el.removeAttribute('poster');
    vp.el.src = url;
    budget.noteVideoOpen(vp, url);
    row.pooledVideo = vp;
    row.clip = url;
    return vp;
  }

  let animGifsCount = 0, frozenGifsCount = 0;

  function update(dt, view = {}) {
    if (!view.paused) age += Math.max(0, dt);
    budget.beginFrame(view.paused ? 0 : dt);
    const camera = view.camera;
    let matrixDirty = false;
    if (!feed || !camera || !canvas || !feed.ready) {
      for (let i = 0; i < rows.length; i++) if (hide(rows[i], i)) matrixDirty = true;
      if (matrixDirty) windows.instanceMatrix.needsUpdate = true;
      animGifsCount = 0; frozenGifsCount = 0;
      return;
    }
    ensureRoot();
    if (!root) return;

    const lim = budget.limits();
    const credit = typeof feed.credit === 'string' ? feed.credit : 'via Scrolller';
    const width = canvas.clientWidth, height = canvas.clientHeight, turn = Math.floor(age / 7);
    const hold = !!view.paused || !!doc?.hidden, rate = (view.gentle || motion?.matches) ? GENTLE_RATE : 1;
    const nearMargin = (camera.near || .1) + 0.5;
    camera.getWorldPosition(eye);
    shown.length = 0;

    for (let i = 0; i < rows.length; i++) {
      const row = rows[i], sl = row.slot;
      centre.set(...sl.C).sub(eye);
      // Near-plane crossing and the back of a cabinet keep their Loom face.
      const facing = centre.dot(axis.set(...sl.Z)) < 0;
      clip.set(...sl.C).applyMatrix4(camera.matrixWorldInverse);
      const nearestZ = clip.z + Math.abs(axis.set(...sl.X).transformDirection(camera.matrixWorldInverse).z) * sl.w / 2
        + Math.abs(axis.set(...sl.Y).transformDirection(camera.matrixWorldInverse).z) * sl.h / 2;
      if (!isVisible(sl) || !facing || nearestZ > -nearMargin || centre.lengthSq() > 700 * 700) {
        row.offFor += Math.max(0, dt);
        if (hide(row, i, row.offFor < OFF_KEEP_S)) matrixDirty = true;
        continue;
      }
      row.offFor = 0; row.dist = centre.length(); shown.push(i);
    }

    // Nearest faces get DOM panels, decoders, and animated GIF slots.
    shown.sort((a, b) => rows[a].dist - rows[b].dist);
    const maxPanels = usePooled ? lim.maxDomPanels : rows.length;
    if (usePooled) {
      for (let k = maxPanels; k < shown.length; k++) {
        const idx = shown[k];
        if (hide(rows[idx], idx, false)) matrixDirty = true;
      }
    }

    let playing = 0, animGifs = 0, frozenGifs = 0;
    const rawCap = Math.max(0, maxPlaying() | 0);
    const cap = usePooled ? Math.min(rawCap, lim.maxVideos) : rawCap;
    const activeShown = Math.min(shown.length, maxPanels);

    for (let k = 0; k < activeShown; k++) {
      const i = shown[k], row = rows[i], sl = row.slot;
      const panel = acquirePanel(row);
      if (!panel) {
        if (writeMatrixZero(i, row)) matrixDirty = true;
        continue;
      }
      if (panel.credit !== credit) {
        panel.credit = credit;
        panel.label.textContent = credit;
        const ld = credit ? '' : 'none';
        if (panel.lDisp !== ld) { panel.lDisp = ld; panel.label.style.display = ld; }
      }

      // Compute homography first so near-plane straddlers (corner w <= 1e-3) never open a dark void.
      panelTransform(sl, camera, width, height, matrix);
      if (!cornersInFront(matrix.elements)) {
        if (hide(row, i, false)) matrixDirty = true;
        continue;
      }

      const src = feed.sourceFor(i + turn);
      const srcUrl = src?.src || src?.url || '';
      if (!src || !srcUrl) {
        if (hide(row, i, false)) matrixDirty = true;
        continue;
      }

      const srcIsVideo = isVideo(src) || src.kind === 'video';
      let face = null;
      let stillUrl = '';

      if (srcIsVideo && playing < cap) {
        let v = null;
        if (usePooled) {
          const vp = acquirePooledVideo(row, panel, srcUrl, src.poster || budget.posterFor(srcUrl) || '');
          if (vp) {
            playing++;
            v = vp.el;
            if (v.playbackRate !== rate) { v.defaultPlaybackRate = rate; v.playbackRate = rate; }
            if (hold) { if (!v.paused) v.pause(); } else if (v.paused) { try { v.play()?.catch?.(() => {}); } catch { /* refused */ } }
            if (videoReady(v)) {
              budget.captureVideoPoster(v, srcUrl);
              face = 'clip';
              setVideoDisplay(vp, 'block');
            } else {
              setVideoDisplay(vp, 'none');
            }
          }
        } else {
          playing++;
          v = row.video;
          if (row.clip !== srcUrl) {
            freeClip(row);
            v.preload = 'auto';
            if (src.poster) v.poster = src.poster;
            v.src = srcUrl; row.clip = srcUrl;
          }
          if (v.playbackRate !== rate) { v.defaultPlaybackRate = rate; v.playbackRate = rate; }
          if (hold) { if (!v.paused) v.pause(); } else if (v.paused) { try { v.play()?.catch?.(() => {}); } catch { /* refused */ } }
          if (videoReady(v)) face = 'clip';
        }
        if (!face) {
          stillUrl = src.poster || budget.posterFor(srcUrl) || '';
          if (!stillUrl) {
            const allowGifAnim = animGifs < lim.maxAnimGifs && !hold && !view.gentle;
            const res = resolveOrFallback(null, i + turn, allowGifAnim, lim.maxAnimGifs);
            stillUrl = res.url;
            if (res.animated) animGifs++; else if (res.frozen) frozenGifs++;
          }
        }
      } else {
        if (usePooled) detachPooledVideo(row);
        else freeClip(row);
        if (srcIsVideo) {
          stillUrl = src.poster || budget.posterFor(srcUrl) || '';
          if (!stillUrl) {
            const allowGifAnim = animGifs < lim.maxAnimGifs && !hold && !view.gentle;
            const res = resolveOrFallback(null, i + turn, allowGifAnim, lim.maxAnimGifs);
            stillUrl = res.url;
            if (res.animated) animGifs++; else if (res.frozen) frozenGifs++;
          }
        } else {
          const allowGifAnim = animGifs < lim.maxAnimGifs && !hold && !view.gentle;
          const res = resolveOrFallback(imgReady(src) ? src : null, i + turn, allowGifAnim, lim.maxAnimGifs);
          stillUrl = res.url;
          if (res.animated) animGifs++; else if (res.frozen) frozenGifs++;
        }
      }

      if (face === 'clip') {
        setStill(row, '');
        clearPreload(panel);
      } else if (!stillUrl) {
        setStill(row, '');
        clearPreload(panel);
      } else if (row.still && imgReady(panel.img) && stillUrl !== row.still && doc?.createElement) {
        if (!panel.preloadImg) {
          panel.preloadImg = doc.createElement('img');
          if (panel.preloadImg) panel.preloadImg.decoding = 'auto';
        }
        if (panel.preloadImg) {
          if (panel.preloadUrl !== stillUrl) {
            panel.preloadUrl = stillUrl;
            panel.preloadImg.decoding = 'auto';
            panel.preloadImg.src = stillUrl;
            if (!imgReady(panel.preloadImg)) panel.preloadImg.decode?.().catch?.(() => {});
          }
          if (imgReady(panel.preloadImg)) {
            setStill(row, stillUrl);
            clearPreload(panel);
          }
        } else {
          setStill(row, stillUrl);
          clearPreload(panel);
        }
      } else {
        setStill(row, stillUrl);
        clearPreload(panel);
      }
      if (!face && row.still && imgReady(panel.img)) face = 'still';

      if (!face) {
        if (writeMatrixZero(i, row)) matrixDirty = true;
        setPanelDisplay(panel, 'none');
        continue;
      }

      if (!usePooled) setVideoDisplay(row, face === 'clip' ? 'block' : 'none');
      else if (row.pooledVideo) setVideoDisplay(row.pooledVideo, face === 'clip' ? 'block' : 'none');
      setImgDisplay(panel, face === 'still' ? 'block' : 'none');

      const e = matrix.elements;
      for (let j = 0; j < 4; j++) { e[j] /= 256; e[j + 4] /= 256 * sl.h / sl.w; }
      const tx = formatMatrix3d(e);
      if (panel.tx !== tx) { panel.tx = tx; panel.el.style.transform = tx; }
      const zi = String(Math.max(1, 100000 - Math.round(row.dist)));
      if (panel.zi !== zi) { panel.zi = zi; panel.el.style.zIndex = zi; }
      setPanelDisplay(panel, 'block');
      if (writeMatrixSlot(i, row, sl)) matrixDirty = true;
    }

    if (usePooled) {
      // Free off-screen or longest-gone pooled videos exceeding spare budget.
      let activeClips = 0;
      for (const vp of videoPool) if (vp.src) activeClips++;
      let spare = activeClips - Math.min(videoPool.length, cap + lim.maxSpareVideos);
      if (spare > 0 || lim.maxSpareVideos === 0) {
        const offscreen = videoPool
          .filter(vp => vp.src && (vp.slotIdx < 0 || rows[vp.slotIdx]?.offFor > 0))
          .sort((a, b) => (rows[b.slotIdx]?.offFor ?? Infinity) - (rows[a.slotIdx]?.offFor ?? Infinity));
        for (const vp of offscreen) {
          const owner = vp.slotIdx >= 0 ? rows[vp.slotIdx] : null;
          if (spare <= 0 && (!owner || owner.offFor < OFF_KEEP_S)) break;
          if (owner) freeClip(owner);
          else { clearVideoElement(vp.el); budget.noteVideoFreed(vp); }
          spare--;
        }
      }
    } else {
      // Paused off-screen clips stay a moment, never more than cap of them: the longest gone go first.
      let spare = rows.filter(r => r.clip).length - cap * 2;
      if (spare > 0) for (const r of rows.filter(x => x.clip && x.offFor > 0).sort((a, b) => b.offFor - a.offFor)) {
        if (spare-- <= 0) break;
        freeClip(r);
      }
    }

    animGifsCount = animGifs;
    frozenGifsCount = frozenGifs;
    lastTurn = turn;
    if (matrixDirty) windows.instanceMatrix.needsUpdate = true;
  }

  return {
    object: group,
    setFeed(value) { feed = value; },
    update,
    stats: () => ({
      faces: usePooled
        ? domPool.filter(p => p.disp === 'block').length
        : rows.filter(r => r.element?.style.display === 'block').length,
      turn: lastTurn,
      clips: usePooled ? videoPool.filter(v => !!v.src).length : rows.filter(r => r.clip).length,
      playing: usePooled
        ? videoPool.filter(v => !!v.src && !v.el.paused).length
        : rows.filter(r => r.clip && r.video && !r.video.paused).length,
      animGifs: animGifsCount,
      frozenGifs: frozenGifsCount,
      pooledVideos: usePooled ? videoPool.length : 0,
      domPanels: usePooled ? domPool.length : rows.length,
    }),
    dispose() {
      for (let i = 0; i < rows.length; i++) hide(rows[i], i, false);
      for (const vp of videoPool) {
        if (vp.src) clearVideoElement(vp.el);
        try { vp.el.remove?.(); } catch { /* gone */ }
      }
      for (const p of domPool) clearPreload(p);
      for (const r of rows) clearPreload(r.panel);
      videoPool.length = 0;
      domPool.length = 0;
      if (ownsBudget) budget.dispose();
      root?.remove(); root = null; feed = null;
      doc?.removeEventListener?.('visibilitychange', onVisibility);
      if (canvas && previousStyle) Object.assign(canvas.style, previousStyle);
      scene?.remove(group); geometry.dispose(); material.dispose();
    },
  };
}
