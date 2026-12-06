/* ============================================================================
 * engine/xr/fx/tiles.js - pictures for the headset payload layer: a pool of
 * flat quads, each with its own small canvas texture, and the one loader every
 * headset picture goes through.
 *
 * TEXTURES. Each tile owns one TILE_PX square canvas (512 px, the budget's cap)
 * and one CanvasTexture over it, made once and reused: a new picture is drawn
 * into the canvas fitted to its shape (never larger than 512 on its long side)
 * and the texture's repeat and offset crop to the drawn part, so the GPU texture
 * never changes size and no texture is created per picture. The pool grows on
 * demand up to its cap and a picture that finds no free tile is skipped. When
 * the pool has been idle for a few seconds, and when the session ends, every
 * tile is disposed (the game calls sweep() and dispose()).
 *
 * LAYERS (VR wave 10, lane F). Pooled tiles used to share one radius and one
 * renderOrder, so three sorted overlapping ones by their distance to the eye,
 * and two tiles on the same sphere swapped order whenever the head turned
 * (which showed as flicker on overlapping flashes). A stepped pool gives each
 * slot its own place in the draw order (TILE_LAYER.order per slot, a whole
 * TILE_LAYER.layerOrder per pool `layer`) and a matching small step toward the
 * eye (`tile.near`, metres; the caller draws the tile that much nearer and
 * scales it by tile.keep(dist) so its size in view does not change), so a later
 * slot is always nearer and always drawn later, whatever the head does. The
 * depth test stays on, so a tile is still hidden by a card in front of it.
 * `stepped: false` keeps the old single layer (?off=flashfix).
 *
 * LOADING. Every picture is loaded with crossOrigin = 'anonymous', so a source
 * without CORS (a Scrolller CDN picture before the same-origin pass-through)
 * fails to load instead of tainting a canvas, and its tile is skipped quietly.
 * The video tile follows the same rule and is the only video element the
 * headset layer ever holds; its frames are drawn into its canvas at most 30
 * times a second, so a 1080p clip never uploads at full size.
 * ==========================================================================*/

export const TILE_PX = 512;
export const VIDEO_FRAME_MS = 33;

/**
 * The stepped layering (wave 10): per pool slot, `order` more renderOrder and `distM` metres nearer the eye; a
 * pool's `layer` (0 the payload, 1 the veil) adds `layerOrder` and `layerSlots` slots' worth of distance, so two
 * pools never share a step. All `layerSlots` slots fit under one layerOrder (15 x 0.02 = 0.3 < 0.5), so the payload
 * (16 tiles, 12 to 12.3) and the veil (4 tiles, 12.5 to 12.56) stay under the blackout shell (13) and the words (15).
 */
export const TILE_LAYER = Object.freeze({ order: 0.02, distM: 0.006, layerOrder: 0.5, layerSlots: 16 });

/** The renderOrder and the step toward the eye of slot `slot` of a pool on `layer` (stepped), or the flat pair. */
export function tileLayer(slot, layer = 0, renderOrder = 12, stepped = true) {
  if (!stepped) return { order: renderOrder, near: 0 };
  const s = Math.max(0, slot | 0), l = Math.max(0, layer | 0);
  return {
    order: renderOrder + l * TILE_LAYER.layerOrder + Math.min(s, TILE_LAYER.layerSlots - 1) * TILE_LAYER.order,
    near: (l * TILE_LAYER.layerSlots + s) * TILE_LAYER.distM,
  };
}

function defaultCanvas(w, h) {
  if (typeof document !== 'undefined' && document.createElement) {
    const c = document.createElement('canvas');
    c.width = w; c.height = h;
    return c;
  }
  if (typeof OffscreenCanvas !== 'undefined') return new OffscreenCanvas(w, h);
  throw new Error('xr fx: no canvas available');
}

/** loadImage(url, done(img|null)): one Image per call, CORS-anonymous, null on any failure. */
export function createImageLoader() {
  return function loadImage(url, done) {
    if (!url) { if (done) done(null); return; }
    let settled = false;
    const settle = (v) => { if (settled) return; settled = true; if (done) { try { done(v); } catch (e) { /* ignore */ } } };
    try {
      const img = new Image();
      img.crossOrigin = 'anonymous';
      img.decoding = 'async';
      img.onload = () => settle((img.naturalWidth || img.width) > 0 ? img : null);
      img.onerror = () => settle(null);
      img.src = url;
    } catch (e) { settle(null); }
  };
}

/** Fit a w x h picture inside a box of `box` px on its long side. */
export function fitBox(w, h, box = TILE_PX) {
  const iw = Math.max(1, w || 1), ih = Math.max(1, h || 1);
  const s = Math.min(1, box / Math.max(iw, ih));
  return { w: Math.max(1, Math.round(iw * s)), h: Math.max(1, Math.round(ih * s)) };
}

/**
 * createTilePool({ THREE, max, geometry, alphaMap, createCanvas, renderOrder, depthTest, layer, stepped })
 * acquire() -> a free tile or null; each tile: { mesh, material, texture, active, show(img), slot, near, keep(d), ... }.
 */
export function createTilePool({ THREE, max = 12, geometry = null, alphaMap = null, createCanvas = defaultCanvas,
  renderOrder = 12, depthTest = true, parent = null, layer = 0, stepped = true } = {}) {
  const ownGeo = !geometry;
  const geo = geometry || new THREE.PlaneGeometry(1, 1);
  const tiles = [];

  function makeTile() {
    const slot = tiles.length;
    const lay = tileLayer(slot, layer, renderOrder, stepped);
    const canvas = createCanvas(TILE_PX, TILE_PX);
    const ctx = canvas.getContext('2d');
    const texture = new THREE.CanvasTexture(canvas);
    if ('colorSpace' in texture && THREE.SRGBColorSpace) texture.colorSpace = THREE.SRGBColorSpace;
    const material = new THREE.MeshBasicMaterial({
      map: texture, alphaMap: alphaMap || null, transparent: true, depthWrite: false, depthTest,
      toneMapped: false, fog: false, opacity: 0,
    });
    const mesh = new THREE.Mesh(geo, material);
    mesh.name = 'xr-payload-tile';
    mesh.renderOrder = lay.order;
    mesh.frustumCulled = false;
    mesh.visible = false;
    if (parent) parent.add(mesh);
    const tile = {
      mesh, material, texture, canvas, ctx, active: false, aspect: 1,
      // the slot's layer (wave 10): drawn `near` metres nearer than asked, scaled by keep(dist) to look the same size
      slot, near: lay.near,
      keep(dist) { return dist > lay.near + 1e-3 ? (dist - lay.near) / dist : 1; },
      // per-effect fields the game fills in (no allocation per frame)
      kind: '', born: 0, life: 0, inMs: 0, outMs: 0, az: 0, el: 0, dist: 2, size: 0.5, roll: 0, peak: 1,
      el0: 0, el1: 0, s0: 1, s1: 1, id: 0,
      /** Draw a decoded picture (or a video frame) fitted into the canvas; returns the drawn aspect. */
      show(img, w, h) {
        const f = fitBox(w || img.naturalWidth || img.videoWidth || img.width, h || img.naturalHeight || img.videoHeight || img.height);
        ctx.clearRect(0, 0, TILE_PX, TILE_PX);
        ctx.drawImage(img, 0, 0, f.w, f.h);
        texture.repeat.set(f.w / TILE_PX, f.h / TILE_PX);
        texture.offset.set(0, 1 - f.h / TILE_PX);
        texture.needsUpdate = true;
        tile.aspect = f.w / f.h;
        return tile.aspect;
      },
    };
    tiles.push(tile);
    return tile;
  }

  return {
    tiles,
    get activeCount() { let n = 0; for (let i = 0; i < tiles.length; i++) if (tiles[i].active) n++; return n; },
    /** A free tile (growing the pool up to max), or null when every tile is busy. */
    acquire() {
      for (let i = 0; i < tiles.length; i++) if (!tiles[i].active) { tiles[i].active = true; return tiles[i]; }
      if (tiles.length >= max) return null;
      const t = makeTile();
      t.active = true;
      return t;
    },
    release(tile) {
      if (!tile) return;
      tile.active = false;
      tile.mesh.visible = false;
      tile.material.opacity = 0;
    },
    /** Free every tile's texture and material (the pool is empty again; acquire() regrows it). */
    dispose() {
      for (const t of tiles) {
        if (t.mesh.parent) t.mesh.parent.remove(t.mesh);
        try { t.texture.dispose(); } catch (e) { /* ignore */ }
        try { t.material.dispose(); } catch (e) { /* ignore */ }
      }
      tiles.length = 0;
    },
    disposeGeometry() { if (ownGeo) { try { geo.dispose(); } catch (e) { /* ignore */ } } },
  };
}

/**
 * The one headset video: a muted, CORS-anonymous <video> drawn into a pooled-size canvas.
 * createVideoTile({ THREE, createVideo, createCanvas, geometry, renderOrder, parent })
 * -> { mesh, open(url, onReady, onFail), frame(now), close(), dispose(), playing }
 */
export function createVideoTile({ THREE, createVideo = null, createCanvas = defaultCanvas, geometry = null,
  renderOrder = 16, parent = null, rim = 'rgba(255, 46, 46, 0.85)' } = {}) {
  const canvas = createCanvas(TILE_PX, TILE_PX);
  const ctx = canvas.getContext('2d');
  const texture = new THREE.CanvasTexture(canvas);
  if ('colorSpace' in texture && THREE.SRGBColorSpace) texture.colorSpace = THREE.SRGBColorSpace;
  const ownGeo = !geometry;
  const geo = geometry || new THREE.PlaneGeometry(1, 1);
  const material = new THREE.MeshBasicMaterial({ map: texture, transparent: true, depthWrite: false, depthTest: false,
    toneMapped: false, fog: false, opacity: 0 });
  const mesh = new THREE.Mesh(geo, material);
  mesh.name = 'xr-payload-video';
  mesh.renderOrder = renderOrder;
  mesh.frustumCulled = false;
  mesh.visible = false;
  if (parent) parent.add(mesh);

  let video = null, ready = false, lastDraw = -1e9, box = { w: TILE_PX, h: TILE_PX }, gen = 0;
  const make = createVideo || (() => (typeof document !== 'undefined' ? document.createElement('video') : null));

  function unload() {
    if (!video) return;
    const v = video;
    video = null;
    try { v.pause(); } catch (e) { /* ignore */ }
    try { v.removeAttribute('src'); v.load(); } catch (e) { /* ignore */ }
  }

  const api = {
    mesh, material, texture,
    get ready() { return ready; },
    get video() { return video; },
    get aspect() { return box.w / box.h; },
    /** Start the clip (muted: the DOM card carries the sound). onReady(aspect) once a frame can draw. */
    open(url, onReady, onFail) {
      unload();
      ready = false;
      const my = ++gen;
      const v = make();
      if (!v || !url) { if (onFail) onFail(); return false; }
      video = v;
      try {
        v.crossOrigin = 'anonymous';
        v.muted = true; v.loop = true; v.playsInline = true; v.autoplay = true; v.preload = 'auto';
        v.addEventListener('loadeddata', () => {
          if (my !== gen || video !== v) return;
          box = { w: v.videoWidth || TILE_PX, h: v.videoHeight || TILE_PX };
          const f = fitBox(box.w, box.h);
          box = f;
          texture.repeat.set(f.w / TILE_PX, f.h / TILE_PX);
          texture.offset.set(0, 1 - f.h / TILE_PX);
          ready = true;
          if (onReady) onReady(f.w / f.h);
        });
        v.addEventListener('error', () => { if (my !== gen) return; unload(); ready = false; if (onFail) onFail(); });
        v.src = url;
        const p = v.play && v.play();
        if (p && p.catch) p.catch(() => { /* muted autoplay should be allowed; a refusal leaves the tile dark */ });
      } catch (e) { unload(); if (onFail) onFail(); return false; }
      return true;
    },
    /** Draw the current video frame (at most ~30 a second). No allocation. */
    frame(now) {
      if (!ready || !video || now - lastDraw < VIDEO_FRAME_MS) return false;
      if (video.readyState != null && video.readyState < 2) return false;
      // mid-seek (a loop's wrap is one) the decoder is being flushed: keep the last copy, never clear for it
      if (video.seeking) return false;
      lastDraw = now;
      try {
        ctx.clearRect(0, 0, TILE_PX, TILE_PX);
        ctx.drawImage(video, 0, 0, box.w, box.h);
        // a steady soft rim in the cage's red (the flat card's shake and crackle are not carried over)
        ctx.lineWidth = Math.max(3, Math.round(box.w * 0.012));
        ctx.strokeStyle = rim;
        ctx.strokeRect(ctx.lineWidth / 2, ctx.lineWidth / 2, box.w - ctx.lineWidth, box.h - ctx.lineWidth);
        texture.needsUpdate = true;
        return true;
      } catch (e) { return false; }
    },
    /** The card is over: stop and unload the element (the mesh stays hidden until dispose). */
    close() { gen++; unload(); ready = false; mesh.visible = false; material.opacity = 0; },
    dispose() {
      api.close();
      if (mesh.parent) mesh.parent.remove(mesh);
      try { texture.dispose(); } catch (e) { /* ignore */ }
      try { material.dispose(); } catch (e) { /* ignore */ }
      if (ownGeo) { try { geo.dispose(); } catch (e) { /* ignore */ } }
    },
  };
  return api;
}
