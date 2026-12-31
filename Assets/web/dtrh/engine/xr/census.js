/* ============================================================================
 * engine/xr/census.js - what the headset draws, counted (VR wave 9, lane C).
 *
 * Headset tier only: engine/wallPosters.js imports this module dynamically when
 * Q.xr is true, the page is not hosted and it runs in web mode (hostMode ===
 * 'web'), so inside the desktop app it is never fetched and costs nothing.
 *
 * It publishes, refreshed once a second and numbers only:
 *
 *   window.__dtrhVR.gpu = {
 *     calls, triangles, points,   per eye, the mean over the last second's frames
 *     callsPeak,                  per eye, the busiest frame of the last second
 *     views,                      eyes drawn per frame (2 while a session presents, 1 on the flat page)
 *     textures, geometries,       renderer.info.memory
 *     programs,                   compiled shader programs
 *     frames,                     frames in the last second
 *     frameMs: { p50, p95, p99, max },   frame period over the last second, ms
 *     slowFrames,                 frames in the last second that missed the display's deadline (slowMs)
 *     slowTotal,                  the same, counted since the census mounted
 *     displayHz, slowMs,          the rate those are timed against (displayHz(): the rate the session runs at,
 *                                 72 by default since wave 10, the device's own with ?off=rate) and its threshold
 *     frameHist,                  frames of the last second per CENSUS.histMs bucket (the last bucket is open)
 *     families: { <name>: calls } per eye, the biggest CENSUS.maxFamilies, the rest under '(other)'
 *     familyCalls,                the families' sum (compare with calls: the walk is an estimate, see below)
 *     twoPass,                    per eye, the calls that are a transparent double-sided material's second pass
 *     singlePassed,               materials the single-pass governor has switched (see createSinglePass)
 *     walkMs,                     what the once-a-second scene walk itself cost
 *   }
 *
 * How renderer.info counts in a WebXR session (three.js r169, vendor/three):
 * WebGLRenderer.render() resets info once (info.autoReset), culls the scene once
 * against the XR ArrayCamera (whose projection is the union of both eyes), then,
 * because r169 has no multiview, runs renderScene once per view camera, so every
 * object is drawn twice and info.render.calls / triangles / points hold BOTH eyes'
 * sums. This census divides by the view count to report per eye. scene.js calls
 * render() once a frame while presenting; the frame hook below reads info from
 * scene.onAfterRender, which three calls once at the end of every render() with
 * the ArrayCamera, so the numbers are the very frame's.
 *
 * Families: a family tags itself by naming its objects (`xr-ribs`, `xr-dust`,
 * `xr-slab` ...). Once a second, never per frame, the census walks the visible
 * scene, keeps what three would draw (a mesh, points, line or sprite whose
 * material is visible, inside the camera's frustum when it is frustum culled, on
 * a layer the camera sees) and books each under the nearest name on its way up
 * to the scene (its own first). An object with no name anywhere above it is
 * booked as `~<geometry type>/<material type>`. A material array counts one call
 * per group, and a transparent double-sided material without forceSinglePass
 * counts two (r169 draws its back faces, then its front faces; see twoPass). The walk is an estimate of what three drew (it uses the union frustum
 * for both eyes and the transform of the last frame), so `familyCalls` sits close
 * to `calls`, not always on it.
 *
 * The governor: the same walk switches flat transparent double-sided quads to a
 * single pass (createSinglePass), the one budget win this lane found that changes
 * no pixel (wave 9 measurement: 19 of 65 calls per eye at a junction). Its family
 * name is `singlepass`, so ?off=singlepass keeps today's two passes for an A/B on
 * the device; ?off=census turns off the census and the governor together.
 *
 * Cost: the frame hook stores one delta and adds three numbers into running sums;
 * the walk and a sort of at most CENSUS.ringSize numbers run once a second.
 * ==========================================================================*/

export const CENSUS = Object.freeze({
  ringSize: 512,          // frame periods kept (5.7 s at 90 Hz, 7.1 s at 72); a power of two
  refreshMs: 1000,
  displayHz: 90,          // the display rate assumed until the session reports one (wave 10, lane X: see displayHz())
  slowMs: 1000 / 90 * 1.5,   // 16.7 ms at 90 Hz: a frame that missed its deadline (slowMsFor follows the live rate)
  histMs: Object.freeze([11.2, 13.9, 16.7, 22.3, 33.4]),   // 90, 72, 60, 45, 30 Hz periods (a little slack)
  maxFamilies: 24,
});

/**
 * Wave 10 (lane X): the rate the display really runs at, from window.__dtrhVR.rate = { supported, asked, got }
 * (engine/xr/session.js, option `rate`): `got` (what the session reports it runs at: the rate asked for once the device
 * accepts it, and the device's own with ?off=rate, where nothing is asked), else `asked`, else CENSUS.displayHz.
 */
export function displayHz(rate) {
  const ok = (v) => { const n = Number(v); return v != null && Number.isFinite(n) && n >= 20 && n <= 240 ? n : null; };
  if (!rate || typeof rate !== 'object') return CENSUS.displayHz;
  const got = ok(rate.got);
  if (got != null) return got;
  const asked = ok(rate.asked);
  return asked != null ? asked : CENSUS.displayHz;
}
/** A frame that missed its deadline at hz frames a second: half a period late (16.7 ms at 90, 20.8 ms at 72). */
export function slowMsFor(hz) {
  const n = Number(hz);
  return 1000 / (Number.isFinite(n) && n > 0 ? n : CENSUS.displayHz) * 1.5;
}

const round1 = (v) => Math.round(v * 10) / 10;

/** The percentile of the first n numbers of a sorted array (nearest rank). */
export function percentile(sorted, n, p) {
  if (!(n > 0)) return 0;
  const i = Math.min(n - 1, Math.max(0, Math.ceil(p * n) - 1));
  return sorted[i];
}

/** r169 draws a transparent double-sided material in two passes (back faces, then front faces) unless it sets
 *  forceSinglePass: WebGLRenderer renderObject calls renderBufferDirect twice and bumps the material's version
 *  twice a draw. The census books both calls. */
export function twoPass(m) {
  return !!(m && m.transparent === true && m.side === 2 && m.forceSinglePass !== true);
}

const FLAT_GEOMETRY = new Set(['PlaneGeometry', 'CircleGeometry', 'RingGeometry']);

/** The names engine/xr/cards/slab.js gives a solid card's body and its glass band (wave 9, lane O). */
export const SLAB_PARTS = Object.freeze(['xr-slab', 'xr-slab-gloss']);

/** True when the mesh is a part of a solid slab card: it, or a sibling under the same card group, is a slab part
 *  (the card's picture, glow and frame quads sit beside the body in one group). */
export function onSlabCard(o) {
  if (!o) return false;
  if (SLAB_PARTS.includes(o.name)) return true;
  const kids = o.parent && o.parent.children;
  if (!kids) return false;
  for (let i = 0; i < kids.length; i++) if (SLAB_PARTS.includes(kids[i].name)) return true;
  return false;
}

/**
 * A material the single-pass governor may switch: a plain MeshBasicMaterial (no shader of its own, no
 * onBeforeCompile) on one flat plane, circle or ring that is neither instanced, skinned nor morphed. Such a
 * mesh has no surface behind another part of itself, so of r169's two passes one always draws nothing and a
 * single pass lays down exactly the same pixels (proved in the emulator: 21 such materials at a junction, the
 * same frame rendered both ways, 0 of 589,824 pixels different).
 * Every part of a solid slab card (wave 9, lane O) stays out: the slab body sits in the picture's own group,
 * fades with the picture and changes its blending while it draws (slab.js apply), and wave 9's merged build
 * showed black picture faces on slab cards with the governor on and pictures with it off (one sample each way,
 * not reproduced on lane C's tree; see the lane C hand-back). Those cards keep r169's two passes.
 */
export function flatMesh(o, m) {
  if (!o || !o.isMesh || o.isInstancedMesh || o.isSkinnedMesh || !m) return false;
  if (m.transparent !== true || m.side !== 2) return false;
  if (m.type !== 'MeshBasicMaterial' || Object.prototype.hasOwnProperty.call(m, 'onBeforeCompile')) return false;
  const g = o.geometry;
  if (!g || !FLAT_GEOMETRY.has(g.type)) return false;
  const morph = g.morphAttributes;
  if (morph && morph.position && morph.position.length) return false;
  return !onSlabCard(o);
}

/**
 * The family a drawn object belongs to: the nearest name from the object up to (not including) the scene; else,
 * walking up the same way, the game's own tags (wave 9b): a spawner card's record (`userData.rec`, booked as
 * `card-<kind>`, `pickup` for a pickup) or a `userData.type` (`veinmouth`, `walldress`, `powerup`, `poster` ...).
 * Only an object with none of these is booked as `~<geometry type>/<material type>`.
 */
export function familyOf(obj, scene) {
  for (let o = obj; o && o !== scene; o = o.parent) {
    if (o.name) return o.name;
  }
  for (let o = obj; o && o !== scene; o = o.parent) {
    const u = o.userData;
    if (!u) continue;
    if (u.rec && typeof u.rec === 'object') return u.rec.pickup ? 'pickup' : `card-${u.rec.kind || 'card'}`;
    if (typeof u.type === 'string' && u.type) return u.type;
  }
  const g = obj.geometry, m = Array.isArray(obj.material) ? obj.material[0] : obj.material;
  return `~${(g && g.type) || 'Geometry'}/${(m && m.type) || 'Material'}`;
}

/**
 * The single-pass governor (family `singlepass`): during the census walk, every transparent double-sided
 * MeshBasicMaterial seen on a flat mesh (flatMesh) gets forceSinglePass, which saves one draw call per eye
 * per such object and changes no pixel. A material that also shows up on any other kind of mesh (or on a card
 * that has since become a slab card) is put back, with needsUpdate so three rebuilds its program state at the
 * very next draw, and never touched again. Returns settle(o, m) and the count of materials switched.
 */
export function createSinglePass() {
  const flipped = new WeakSet();
  const refused = new WeakSet();
  let switched = 0;
  function settle(o, m) {
    if (!m || refused.has(m)) return;
    const flat = flatMesh(o, m);
    if (flipped.has(m)) {
      if (!flat) { m.forceSinglePass = false; m.needsUpdate = true; flipped.delete(m); refused.add(m); switched--; }
      return;
    }
    if (flat) {
      if (twoPass(m)) { m.forceSinglePass = true; flipped.add(m); switched++; }
    } else if (m.transparent === true && m.side === 2) {
      refused.add(m);   // seen on something that is not one flat quad: two passes stay
    }
  }
  return { settle, get switched() { return switched; } };
}

const OWN = (o, k) => Object.prototype.hasOwnProperty.call(o, k);
const PLAIN_TYPES = new Set(['MeshBasicMaterial', 'SpriteMaterial', 'PointsMaterial', 'LineBasicMaterial']);

/**
 * A material the zero-alpha skip (family `zeroalpha`, wave 9b) may take out of the draw while its opacity is 0:
 * one of three's plain materials, blended (transparent), writing no depth, normal (1) or additive (2) blending,
 * not premultiplied, no alpha to coverage, no stencil, no shader hook of its own. Drawn at opacity 0 such a
 * material adds nothing to any pixel (its alpha is opacity x texel = 0, and both blend modes then leave the
 * target as it was) and nothing to depth, so not drawing it changes no pixel and saves its call (two with
 * r169's double-sided second pass). An object with its own onBeforeRender is left alone: that hook may be what
 * raises the opacity, and three skips the hook of an object it does not draw.
 */
export function zeroAlphaCandidate(o, m) {
  if (!o || !m || !PLAIN_TYPES.has(m.type)) return false;
  if (m.transparent !== true || m.depthWrite !== false) return false;
  if (m.blending !== 1 && m.blending !== 2) return false;
  if (m.premultipliedAlpha || m.alphaToCoverage || m.stencilWrite) return false;
  if (OWN(m, 'onBeforeCompile') || OWN(m, 'onBeforeRender') || OWN(o, 'onBeforeRender')) return false;
  return true;
}

/**
 * The zero-alpha skip: the census walk offers every drawable's material once a second (consider), and once a
 * frame, before three builds its render lists (scene.onBeforeRender), apply() sets material.visible to
 * opacity > 0 on the materials it holds. A material it stops seeing (gone from the scene, or on an object that
 * no longer qualifies) is made visible again and let go. Nothing else in the game writes material.visible.
 */
export function createZeroAlpha() {
  let held = new Set();
  let next = new Set();
  const refused = new Set();
  let hidden = 0;
  function consider(o, m) {
    if (!m || refused.has(m)) return;
    if (zeroAlphaCandidate(o, m)) next.add(m);
    else { refused.add(m); if (next.delete(m) || held.has(m)) m.visible = true; }
  }
  /** End of a walk: the materials seen this walk become the held set; the rest go back to visible. */
  function settle() {
    for (const m of held) if (!next.has(m)) m.visible = true;
    held = next;
    next = new Set();
    refused.clear();
  }
  function apply() {
    let n = 0;
    for (const m of held) {
      const want = m.opacity > 0;
      if (m.visible !== want) m.visible = want;
      if (!want) n++;
    }
    hidden = n;
  }
  function release() { for (const m of held) m.visible = true; for (const m of next) m.visible = true; held.clear(); next.clear(); }
  return { consider, settle, apply, release, get held() { return held.size; }, get hidden() { return hidden; } };
}

/**
 * createCensus({ THREE, renderer, scene, now?, singlePass?, zeroAlpha?, hideFamily? })
 * Returns { frame(camera), before(), refresh(), gpu, dispose() }; mountCensus wires it to the page.
 * `THREE` needs Frustum and Matrix4 (only the walk uses them). `singlePass` (a createSinglePass()) runs the
 * governor inside the same once-a-second walk; `zeroAlpha` (a createZeroAlpha()) is offered every material there.
 * `hideFamily(name)` true = that family is switched off for a device proof (?off=<family>): the walk moves its
 * drawables to layer 31, which no camera draws.
 * `rate()` (wave 10, lane X) answers the session's { supported, asked, got } or null: slow frames are timed against
 * displayHz(rate()), read once a second in refresh() (and once at creation), never per frame.
 */
export function createCensus({ THREE, renderer, scene, now = () => performance.now(), singlePass = null, zeroAlpha = null, hideFamily = null,
  rate = null }) {
  let hz = CENSUS.displayHz, slowMs = CENSUS.slowMs;
  function readRate() {
    let r = null;
    try { r = typeof rate === 'function' ? rate() : null; } catch (e) { r = null; }
    hz = displayHz(r);
    slowMs = slowMsFor(hz);
  }
  readRate();
  const ring = new Float32Array(CENSUS.ringSize);
  const mask = CENSUS.ringSize - 1;
  const sorted = new Float32Array(CENSUS.ringSize);
  let head = 0, inWindow = 0, last = -1, drawn = 0;
  let callsSum = 0, trisSum = 0, pointsSum = 0, callsPeak = 0, views = 1, slowTotal = 0;
  // render(): the main-thread time three spends inside render() (culling, sorting, state, the draw calls),
  // from scene.onBeforeRender to scene.onAfterRender; the rest of a frame period is the game's script, the
  // browser and the wait for the GPU
  const renderRing = new Float32Array(CENSUS.ringSize);
  let renderHead = 0, renderIn = 0, renderStart = -1;
  const hidden = new WeakSet();
  const hiddenNames = new Set();
  const HIDE_LAYER = 31;
  let camera = null;
  const frustum = THREE && THREE.Frustum ? new THREE.Frustum() : null;
  const projView = THREE && THREE.Matrix4 ? new THREE.Matrix4() : null;

  const gpu = {
    calls: 0, triangles: 0, points: 0, callsPeak: 0, views: 1,
    textures: 0, geometries: 0, programs: 0,
    frames: 0, frameMs: { p50: 0, p95: 0, p99: 0, max: 0 }, slowFrames: 0, slowTotal: 0, displayHz: hz, slowMs: round1(slowMs),
    frameHist: CENSUS.histMs.map(() => 0).concat(0),
    families: {}, familyCalls: 0, twoPass: 0, singlePassed: 0, walkMs: 0,
    renderMs: { p50: 0, p95: 0 }, zeroAlpha: 0, hiddenFamilies: [],
  };

  /** Once a frame, right before render() builds its lists (scene.onBeforeRender). */
  function before() {
    renderStart = now();
    if (zeroAlpha) zeroAlpha.apply();
  }

  /** Once a frame, right after render(): the frame period and this frame's draw totals. */
  function frame(cam) {
    const t = now();
    if (renderStart >= 0) {
      renderRing[renderHead] = t - renderStart;
      renderHead = (renderHead + 1) & mask;
      if (renderIn < CENSUS.ringSize) renderIn++;
      renderStart = -1;
    }
    if (last >= 0) {
      const d = t - last;
      ring[head] = d;
      head = (head + 1) & mask;
      if (inWindow < CENSUS.ringSize) inWindow++;
      if (d > slowMs) slowTotal++;
    }
    last = t;
    const r = renderer && renderer.info && renderer.info.render;
    if (r) {
      drawn++;
      callsSum += r.calls; trisSum += r.triangles; pointsSum += r.points;
      if (r.calls > callsPeak) callsPeak = r.calls;
    }
    if (cam) {
      camera = cam;
      views = cam.isArrayCamera && cam.cameras && cam.cameras.length ? cam.cameras.length : 1;
    }
  }

  function walk() {
    const fam = new Map();
    let total = 0, second = 0;
    if (!scene || typeof scene.traverseVisible !== 'function') return { fam, total, second };
    let cull = false;
    if (camera && frustum && projView && camera.projectionMatrix && camera.matrixWorldInverse) {
      projView.multiplyMatrices(camera.projectionMatrix, camera.matrixWorldInverse);
      frustum.setFromProjectionMatrix(projView);
      cull = true;
    }
    const camLayers = camera && camera.layers;
    scene.traverseVisible((o) => {
      if (!(o.isMesh || o.isPoints || o.isLine || o.isSprite)) return;
      const mat = o.material;
      if (!mat) return;
      if (singlePass) {
        if (Array.isArray(mat)) { for (const m of mat) singlePass.settle(o, m); }
        else singlePass.settle(o, mat);
      }
      if (zeroAlpha && !Array.isArray(mat)) zeroAlpha.consider(o, mat);   // multi-material meshes are never taken
      if (hideFamily && !hidden.has(o) && o.layers && typeof o.layers.set === 'function') {
        const f = familyOf(o, scene);
        if (hideFamily(f)) { o.layers.set(HIDE_LAYER); hidden.add(o); hiddenNames.add(f); }
      }
      if (hidden.has(o)) return;
      if (camLayers && o.layers && typeof o.layers.test === 'function' && !o.layers.test(camLayers)) return;
      let n = 0, extra = 0;
      if (Array.isArray(mat)) {
        const groups = o.geometry && o.geometry.groups;
        if (groups && groups.length) {
          for (const g of groups) { const m = mat[g.materialIndex]; if (m && m.visible !== false) { n++; if (twoPass(m)) extra++; } }
        } else if (mat[0] && mat[0].visible !== false) { n = 1; if (twoPass(mat[0])) extra++; }
      } else {
        if (mat.visible === false) return;
        n = 1;
        if (twoPass(mat)) extra = 1;
      }
      if (!n) return;
      if (cull && o.frustumCulled) {
        try {
          const inView = o.isSprite ? frustum.intersectsSprite(o) : frustum.intersectsObject(o);
          if (!inView) return;
        } catch (e) { /* an object three could not bound either: count it */ }
      }
      const k = familyOf(o, scene);
      fam.set(k, (fam.get(k) || 0) + n + extra);
      total += n + extra;
      second += extra;
    });
    return { fam, total, second };
  }

  /** Once a second: publish the last second's numbers into `gpu` (and return it). */
  function refresh() {
    const frames = inWindow;
    const v = Math.max(1, views);
    if (drawn > 0) {
      gpu.calls = Math.round(callsSum / drawn / v);
      gpu.triangles = Math.round(trisSum / drawn / v);
      gpu.points = Math.round(pointsSum / drawn / v);
    }
    gpu.callsPeak = Math.round(callsPeak / v);
    gpu.views = v;
    // the frame periods of this window, newest first round the ring
    for (let i = 0; i < frames; i++) sorted[i] = ring[(head - 1 - i + CENSUS.ringSize) & mask];
    const win = sorted.subarray(0, frames);
    win.sort();
    gpu.frames = frames;
    gpu.frameMs.p50 = round1(percentile(win, frames, 0.5));
    gpu.frameMs.p95 = round1(percentile(win, frames, 0.95));
    gpu.frameMs.p99 = round1(percentile(win, frames, 0.99));
    gpu.frameMs.max = round1(frames ? win[frames - 1] : 0);
    let slow = 0;
    for (let b = 0; b < gpu.frameHist.length; b++) gpu.frameHist[b] = 0;
    for (let i = 0; i < frames; i++) {
      const d = win[i];
      if (d > slowMs) slow++;
      let b = 0;
      while (b < CENSUS.histMs.length && d >= CENSUS.histMs[b]) b++;
      gpu.frameHist[b]++;
    }
    gpu.slowFrames = slow;
    gpu.slowTotal = slowTotal;
    gpu.displayHz = hz;
    gpu.slowMs = round1(slowMs);
    readRate();   // the next second is timed against the rate the session reports now (a live `rate` pick, a frameratechange)
    const mem = renderer && renderer.info && renderer.info.memory;
    if (mem) { gpu.textures = mem.textures | 0; gpu.geometries = mem.geometries | 0; }
    const progs = renderer && renderer.info && renderer.info.programs;
    gpu.programs = progs ? progs.length | 0 : 0;

    const rn = renderIn;
    for (let i = 0; i < rn; i++) sorted[i] = renderRing[(renderHead - 1 - i + CENSUS.ringSize) & mask];
    const rwin = sorted.subarray(0, rn);
    rwin.sort();
    gpu.renderMs.p50 = round1(percentile(rwin, rn, 0.5));
    gpu.renderMs.p95 = round1(percentile(rwin, rn, 0.95));
    renderIn = 0;

    const t0 = now();
    const { fam, total, second } = walk();
    if (zeroAlpha) { zeroAlpha.settle(); gpu.zeroAlpha = zeroAlpha.hidden; }
    if (hiddenNames.size !== gpu.hiddenFamilies.length) gpu.hiddenFamilies = [...hiddenNames];
    const list = [...fam.entries()].sort((a, b) => b[1] - a[1] || (a[0] < b[0] ? -1 : 1));
    const out = {};
    let rest = 0;
    list.forEach(([k, n], i) => { if (i < CENSUS.maxFamilies) out[k] = n; else rest += n; });
    if (rest) out['(other)'] = rest;
    gpu.families = out;
    gpu.familyCalls = total;
    gpu.twoPass = second;
    gpu.singlePassed = singlePass ? singlePass.switched : 0;
    gpu.walkMs = round1(now() - t0);

    // the next window starts now
    inWindow = 0; drawn = 0; callsSum = 0; trisSum = 0; pointsSum = 0; callsPeak = 0;
    return gpu;
  }

  function dispose() { camera = null; if (zeroAlpha) zeroAlpha.release(); }

  return { frame, before, refresh, gpu, dispose };
}

/**
 * mountCensus({ THREE, renderer, scene, win?, familyOff? })
 * Hooks scene.onAfterRender (chaining whatever was there), refreshes once a
 * second into win.__dtrhVR.gpu, and returns { census, dispose() }. Returns null
 * when ?off=census names it. Also hooks scene.onBeforeRender (the render() clock and the zero-alpha skip,
 * ?off=zeroalpha turns the skip off). Any other name in ?off= that is a census family (tunnel, ribbons, fog,
 * sparkles, junction-door, card-image ...) is taken out of the draw for a device proof.
 */
export function mountCensus({ THREE, renderer, scene, win = (typeof window !== 'undefined' ? window : null), familyOff = null }) {
  if (!renderer || !scene) return null;
  if (familyOff && familyOff('census')) return null;
  const singlePass = familyOff && familyOff('singlepass') ? null : createSinglePass();
  const zeroAlpha = familyOff && familyOff('zeroalpha') ? null : createZeroAlpha();
  const hideFamily = familyOff ? (name) => familyOff(name) : null;
  // wave 10 (lane X): slow frames follow the rate the session runs at (engine/xr/session.js publishes it); the
  // single-pass governor itself times nothing (it switches by a material's shape alone), so it needs no rate
  const rate = () => (win && win.__dtrhVR ? win.__dtrhVR.rate || null : null);
  const census = createCensus({ THREE, renderer, scene, singlePass, zeroAlpha, hideFamily, rate });
  const prev = scene.onAfterRender;
  const hook = function (r, s, cam, ...rest) {
    census.frame(cam);
    if (typeof prev === 'function') return prev.call(this, r, s, cam, ...rest);
    return undefined;
  };
  scene.onAfterRender = hook;
  const prevBefore = scene.onBeforeRender;
  const hookBefore = function (...a) {
    census.before();
    if (typeof prevBefore === 'function') return prevBefore.apply(this, a);
    return undefined;
  };
  scene.onBeforeRender = hookBefore;
  const publish = () => {
    try {
      census.refresh();
      const dbg = win && win.__dtrhVR;
      if (dbg && dbg.gpu !== census.gpu) dbg.gpu = census.gpu;
    } catch (e) { /* the census never breaks the page */ }
  };
  const timer = win && typeof win.setInterval === 'function' ? win.setInterval(publish, CENSUS.refreshMs) : null;
  let gone = false;
  return {
    census,
    dispose() {
      if (gone) return;
      gone = true;
      if (timer != null && win && typeof win.clearInterval === 'function') win.clearInterval(timer);
      if (scene.onAfterRender === hook) scene.onAfterRender = prev;
      if (scene.onBeforeRender === hookBefore) scene.onBeforeRender = prevBefore;
      census.dispose();
      const dbg = win && win.__dtrhVR;
      if (dbg && dbg.gpu === census.gpu) delete dbg.gpu;
    },
  };
}
