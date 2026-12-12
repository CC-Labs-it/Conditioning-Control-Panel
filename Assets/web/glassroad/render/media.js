/* render/media.js - the media layer (MEDIA lane, polish 3; MEDIA.md is the slot API and the rules).
 *
 * Where Scrolller media will show: trackside billboards on glass stalks, a halo of screens orbiting
 * over the start/finish, and a glass tunnel lined with screens (tracks/<id>.media.json, fitted by
 * render/mediaMath.js so nothing enters any road stretch). All trap cards and a chosen share of world panels
 * accept host-provided local clips; the others keep animated Loom/placeholders. The renderer never
 * fetches remote media. Shared video textures keep upload cost independent of the face count.
 *
 * Draw cost: the placeholders are a few shared canvases (Q tier: 6 at 256 px, phone 4 at 128 px); every
 * slot showing one is an instance of that program's InstancedMesh, cropped and hue-turned per instance,
 * so the whole layer is about a dozen draws. Canvas uploads share one budget (high 3, mid 2, phone 1),
 * nearest and most overdue first, and only for programs with a slot within drawM. Loom spirals are drawn
 * once and turn in the shader, so they move smoothly at any redraw rate.
 * Each frame: a soft glow border cycling through the spectrum, a dark back plate, and the credit strip
 * along the bottom of the picture (empty until a source with a credit arrives).
 * Gentle: half the motion (placeholder time, halo orbit, Loom turn, hue drift) and half the contrast
 * and border glow. Nothing here changes brightness fast: hue cycles, positions move, luminance holds.
 */
import {
  Group, Mesh, InstancedMesh, PlaneGeometry, CylinderGeometry, BufferGeometry, Float32BufferAttribute,
  InstancedBufferAttribute, CanvasTexture, Texture, DataArrayTexture, SRGBColorSpace, LinearFilter, LinearMipmapLinearFilter, ClampToEdgeWrapping,
  MeshBasicNodeMaterial, AdditiveBlending, DoubleSide, FrontSide, Matrix4, Vector3, Vector4, Color,
} from 'three/webgpu';
import {
  texture, uv, vec2, vec3, float, int, uniform, instancedBufferAttribute, attribute, cos, sin, hue, mix, smoothstep,
  max, min, abs, fract, floor, mod, clamp, pow, fwidth,
} from 'three/tsl';
import { Q } from './quality.js';
import { DEVICE, memoryTier } from './deviceClass.js';   // decoder counts budget on the DEVICE, whatever Quality is pinned
import {
  mediaLook, tierOf, roadSamples, placeBillboard, haloSlots, haloPoseInto, tunnelLayout, spinSafeCrop, fitCover,
  createUploadBudget, urlAllowed, creditText, colourOf, slotColour,
} from './mediaMath.js';
import { createPlaceholder, programFor, spinOf, releaseLoom, PROGRAMS, LOOM_PROGRAMS } from './mediaPlaceholders.js';
import { createSpiralBeatClock } from './spiralBeat.js';
import { selectScrolllerSlots } from './mediaSelection.js';
import { MAX_MEDIA_CLIPS, mediaClipLimit } from './mediaVariety.js';
import { fitMainframeBillboard, moveMainframePanel } from './mainframeMediaMotion.js';
import { tunnelArchGeometry, tunnelArchMaterial } from './tunnelArches.js';
import { screenBodyGeometry, screenBodyMaterial } from './screenBody.js';
import { screenBodySize } from './screenBodyMath.js';
import { createWebMediaScreens, maxPlayingFor } from './webMediaScreens.js';

// the shared colour system (render/spectrum.js); the local ring stays the fallback for a missing hue
import * as SPECTRUM from './spectrum.js';

const LAYOUTS = new Map();
/** Fetch tracks/<id>.media.json once; resolves the layout or null (never rejects). */
export async function loadMediaLayout(trackId) {
  if (LAYOUTS.has(trackId)) return LAYOUTS.get(trackId);
  let data = null;
  try {
    const r = await fetch(new URL('../tracks/' + trackId + '.media.json', import.meta.url));
    if (r.ok) data = await r.json();
  } catch { /* no layout: no media */ }
  LAYOUTS.set(trackId, data);
  return data;
}
if (globalThis.fetch && globalThis.location) await loadMediaLayout('threshold');

const TAU = Math.PI * 2;
const M4 = new Matrix4(), VX = new Vector3(), VY = new Vector3(), VZ = new Vector3(), VP = new Vector3(), EYE = new Vector3();
const SX = new Vector3(), SY = new Vector3(), SZ = new Vector3();
const ZERO = new Matrix4().makeScale(0, 0, 0);

const videoFrames = new WeakMap();
function trackVideoFrame(el) {
  if (!el || typeof el.requestVideoFrameCallback !== 'function') return null;
  let state = videoFrames.get(el);
  if (state) return state;
  state = { hasFrame: false, seq: 0, active: true, handle: 0 };
  const onFrame = () => {
    if (!state.active) return;
    state.hasFrame = true;
    state.seq++;
    try { state.handle = el.requestVideoFrameCallback(onFrame); } catch { state.active = false; }
  };
  videoFrames.set(el, state);
  try { state.handle = el.requestVideoFrameCallback(onFrame); } catch { state.active = false; }
  return state;
}
function untrackVideoFrame(el) {
  const state = el ? videoFrames.get(el) : null;
  if (!state) return;
  state.active = false;
  if (state.handle && typeof el.cancelVideoFrameCallback === 'function') {
    try { el.cancelVideoFrameCallback(state.handle); } catch { /* ignore */ }
  }
  videoFrames.delete(el);
}

function videoHasDims(el) {
  return !!el && !el.error && !el.seeking && el.readyState >= 2 && el.videoWidth > 0 && el.videoHeight > 0;
}

function canUploadSource(el, kind) {
  if (!el || el.error) return false;
  if (kind === 'image') {
    return !!el.complete && el.naturalWidth > 0 && (!('naturalHeight' in el) || el.naturalHeight > 0);
  }
  if (kind === 'video') {
    if (!videoHasDims(el)) return false;
    if (typeof el.requestVideoFrameCallback === 'function') {
      const state = videoFrames.get(el);
      if (state && (!state.hasFrame || el.paused || el.ended)) return false;
    }
    return true;
  }
  return el.width > 0 && el.height > 0;
}

// Facing overlays keep depth testing while remaining distinct at long cross-level views.
function mediaDepthLayer(material, layer = 1) {
  material.polygonOffset = true;
  material.polygonOffsetFactor = -layer;
  material.polygonOffsetUnits = -layer * 2;
  return material;
}


/** Shared videos get gesture retries and one recovery attempt for a stalled native loop. */
export function createMediaPlayback({ target = globalThis.document, now = () => performance.now() / 1000 } = {}) {
  const videos = new Map();
  let nextId = 1;
  function play(el, v) {
    if (v.pending || el.error) return;
    v.pending = true;
    const failed = e => { v.playError = e?.name || 'PlaybackError'; };
    try {
      Promise.resolve(el.play()).then(() => { v.playError = null; }, failed).finally(() => { v.pending = false; });
    } catch (e) { failed(e); v.pending = false; }
  }
  function resume() {
    for (const [el, v] of videos) if ((el.paused || v.playError) && !v.pending && v.retries < 3) {
      v.retries++; play(el, v);
    }
  }
  function tick() {
    const at = now();
    for (const [el, v] of videos) {
      const seconds = el.currentTime, duration = el.duration;
      const eligible = el.loop && Number.isFinite(duration) && duration > 0 && Number.isFinite(seconds)
        && !el.seeking && !el.error && !el.paused && !el.ended && !v.playError && !v.pending && el.readyState >= 2;
      const delta = seconds - v.watchSeconds;
      if (eligible && v.loopRecoveryPending && delta > 0 && delta <= (at - v.watchSampleAt) * 2 + .25
        && seconds < duration - Math.min(.04, duration / 4)) {
        v.recoveryProgress += delta;
        if (v.recoveryProgress >= Math.min(.1, duration / 4)) v.loopRecoveryPending = false;
      }
      if (!eligible || Math.abs(delta) > .00001) v.watchChangedAt = at;
      v.watchSeconds = seconds; v.watchSampleAt = at;
      const atEnd = duration - seconds >= 0 && duration - seconds <= Math.min(.04, duration / 4);
      if (!eligible || !atEnd || v.loopRecoveryPending || at - v.watchChangedAt < .35) continue;
      // Never loop seek/play repeatedly when a decoder ignores the first recovery.
      v.loopRecoveryPending = true; v.recoveryProgress = 0; v.loopRecoveries++;
      v.lastAdvanceAt = null;
      try { el.currentTime = 0; }
      catch (e) { v.loopRecoveryError = e?.name || 'SeekError'; continue; }
      v.watchSeconds = el.currentTime; v.watchChangedAt = at;
      // The seek is not decoded motion. Only subsequent playback may restore advancing.
      v.previous = el.currentTime; v.sampledAt = at;
      play(el, v);
    }
  }
  const gesture = e => { if (e.isTrusted) resume(); };
  const listen = on => {
    for (const type of ['pointerdown', 'keydown']) target?.[on ? 'addEventListener' : 'removeEventListener']?.(type, gesture, true);
  };
  return {
    retain(el) {
      const current = videos.get(el);
      if (current) { current.refs++; return; }
      if (!videos.size) listen(true);
      const at = now(), seconds = el.currentTime || 0;
      const v = { id: nextId++, refs: 1, pending: false, retries: 0, playError: null,
        previous: seconds, sampledAt: at, lastAdvanceAt: null, advancedS: 0,
        watchSeconds: seconds, watchSampleAt: at, watchChangedAt: at,
        loopRecoveries: 0, loopRecoveryPending: false, loopRecoveryError: null, recoveryProgress: 0 };
      videos.set(el, v); play(el, v);
    },
    release(el) {
      const v = videos.get(el);
      if (v && --v.refs === 0) videos.delete(el);
      if (!videos.size) listen(false);
    },
    resume,
    tick,
    snapshot(elements = [...videos.keys()]) {
      const at = now(), result = [];
      for (const el of new Set(elements)) {
        const v = videos.get(el);
        if (!v) continue;
        const seconds = el.currentTime || 0, duration = Number.isFinite(el.duration) ? el.duration : null;
        let delta = seconds - v.previous;
        if (delta < 0 && el.loop && duration) delta += duration;
        // Ignore seeks. A loop crossing is real progress, even though currentTime decreases.
        if (!el.seeking && delta > 0 && delta <= (at - v.sampledAt) * 2 + .25) {
          v.advancedS += delta; v.lastAdvanceAt = at;
        }
        v.previous = seconds; v.sampledAt = at;
        const error = el.error?.code || null;
        result.push({ id: v.id, slots: v.refs, seconds, duration, readyState: el.readyState || 0,
          paused: !!el.paused, ended: !!el.ended, error, playError: v.playError, pending: v.pending,
          loopRecoveries: v.loopRecoveries, loopRecoveryPending: v.loopRecoveryPending, loopRecoveryError: v.loopRecoveryError,
          advancedS: v.advancedS, advancing: v.lastAdvanceAt !== null && at - v.lastAdvanceAt <= 1.5
            && !el.paused && !el.ended && !error && el.readyState >= 2 });
      }
      return result;
    },
    dispose() { videos.clear(); listen(false); },
  };
}

/** A slot's matrix: picture axes, w x h scale, pushed along its face by `lift`. */
function slotMatrix(sl, out, { w = sl.w, h = sl.h, depth = 1, lift = 0, down = 0 } = {}) {
  VX.set(sl.X[0], sl.X[1], sl.X[2]); VY.set(sl.Y[0], sl.Y[1], sl.Y[2]); VZ.set(sl.Z[0], sl.Z[1], sl.Z[2]);
  out.makeBasis(SX.copy(VX).multiplyScalar(w), SY.copy(VY).multiplyScalar(h), SZ.copy(VZ).multiplyScalar(depth));
  VP.set(sl.C[0], sl.C[1], sl.C[2]).addScaledVector(VZ, lift).addScaledVector(VY, -down);
  out.setPosition(VP);
  return out;
}

function placeholderColours() {
  const secs = ['dawn', 'deep', 'afterglow'], out = [];
  for (let i = 0; i < 12; i++) out.push(slotColour(i, SPECTRUM, secs[i % 3]));
  return out;
}

/** Keep the course's family while giving every real Loom style its own ink. */
export function programPalette(palette, index) {
  if (!palette) return null;
  const ink = new Color(palette[0]).offsetHSL((index - 2.5) * .055, 0, 0);
  const paper = new Color(palette[1]).lerp(ink, .08 + (index % 3) * .06);
  return ['#' + ink.getHexString(), '#' + paper.getHexString()];
}

/** The base border colour for a slot: the spectrum's hue at its s when there is one, else the ring. */
function borderColour(sl, i) {
  try { if (SPECTRUM && typeof SPECTRUM.hueAt === 'function') return colourOf(SPECTRUM.hueAt(sl.s || 0, 0), slotColour(i)); } catch { /* ring */ }
  return slotColour(i);
}

/**
 * createMediaSlots(scene, track, opts) -> { object, slots, setSource, update, dispose, stats }.
 * opts: tier (Q tier name at build, default Q.name), layout (default the fetched tracks/<id>.media.json),
 * samples (road samples), feel (reads gentle.* when update's view does not say), make (canvas factory),
 * scrolllerShare (world media fraction, default .5; trap cards always accept media).
 */
export function createMediaSlots(scene, track, opts = {}) {
  const M = { ...mediaLook() }, layout = opts.layout || LAYOUTS.get(track.id);
  const palette = opts.placeholderPalette || null;
  if (palette) { M.screenHueRadps = 0; M.borderHueRadps = 0; }
  const buildTier = opts.tier || Q.name, T = tierOf(buildTier, M);
  const group = new Group();
  group.name = 'media';
  const empty = { object: group, slots: [], videoCapacity: 0, setSource: () => false, setDisplayFeed() {}, setAtlasFeed() {}, update() {}, dispose() { if (scene) scene.remove(group); }, stats: () => ({ slots: 0, draws: 0, uploads: 0, atlasFaces: 0 }) };
  if (!layout) { if (scene) scene.add(group); return empty; }
  const samples = opts.samples || roadSamples(track, M.checkStepM);

  // ---- slots: billboards, the halo, the tunnel ----
  const slots = (layout.slots || []).map(slot => ({ ...slot }));
  for (const b of layout.billboards || []) {
    const sl = track.id === 'mainframe' ? fitMainframeBillboard(b, track, samples, M) : placeBillboard(b, track, samples, M);
    if (sl) slots.push(sl); else console.warn('[glassroad/media] billboard ' + b.id + ' found no clear spot');
  }
  const haloSpec = layout.halo || null, haloFrame = haloSpec ? track.frameAt(((haloSpec.f || 0) % 1) * track.lengthM) : null;
  const haloN = haloSpec ? Math.max(3, Math.round((haloSpec.count || 12) * T.haloShare)) : 0;
  let orbit = 0;
  const haloStart = slots.length;
  if (haloSpec) for (const sl of haloSlots(haloSpec, haloFrame, haloN, orbit, M)) slots.push(sl);
  const tun = layout.tunnel ? tunnelLayout(layout.tunnel, track, M, T.tunnelStepMul) : null;
  if (tun) for (const sl of layout.tunnelSlots || tun.slots) slots.push(sl);
  for (const sl of opts.extraSlots || []) slots.push(sl);
  slots.forEach((sl, i) => { sl.program = i; });

  // ---- shared placeholder programs ----
  const P = Math.min(T.programs, PROGRAMS.length), cols = placeholderColours();
  const progs = [];
  for (let p = 0; p < P; p++) {
    const program = LOOM_PROGRAMS[p % LOOM_PROGRAMS.length];
    const ph = createPlaceholder(program, T.loomPx || T.canvasPx, cols, { make: opts.make, animate: false });
    const tex = new CanvasTexture(ph.canvas);
    tex.colorSpace = SRGBColorSpace; tex.anisotropy = 4;
    ph.draw(0);
    progs.push({ ph, tex, spin: uniform(spinOf(program)), warp: 0, slots: [], near: Infinity });
  }
  releaseLoom();
  const budget = createUploadBudget();
  progs.forEach((pg, p) => { pg.src = budget.add({ every: pg.ph.static ? Infinity : 1 / T.placeholderFps, kind: 'program', p, on: !pg.ph.static }); });

  // shared uniforms: time (Gentle slows it), contrast and border gain (Gentle halves them)
  const U = { time: uniform(0), contrast: uniform(1), border: uniform(M.borderGain), rib: uniform(M.ribGain) };

  // slot -> program and per-instance data
  slots.forEach((sl, i) => {
    sl.index = i;
    sl.p = programFor(sl.program ?? i, P);
    sl.hue0 = palette ? 0 : ((i * 2.399) % TAU);
    sl.spinDir = (i % 2 ? -1 : 1) * (sl.frame === 'tunnel' ? 0.7 : 1);
    sl.base = palette ? new Color(palette[0]).toArray() : borderColour(sl, i);
    progs[sl.p].slots.push(sl);
  });

  const plane = new PlaneGeometry(1, 1);
  const owned = [plane];
  const screenMeshes = progs.map((pg) => {
    const n = Math.max(1, pg.slots.length), crop = new Float32Array(n * 4), info = new Float32Array(n * 4);
    pg.slots.forEach((sl, k) => {
      const c = pg.spin.value ? spinSafeCrop(sl.w / sl.h) : fitCover(1, sl.w / sl.h);
      crop.set([c.cx, c.cy, c.sx, c.sy], k * 4);
      info.set([sl.hue0, sl.spinDir, (sl.index * 0.618) % 1, 0], k * 4);
      sl.k = k;
    });
    const m = screenMaterial(texture(pg.tex), instancedBufferAttribute(new InstancedBufferAttribute(crop, 4), 'vec4'),
      instancedBufferAttribute(new InstancedBufferAttribute(info, 4), 'vec4'), pg.spin, pg.warp, U, M, programPalette(palette, progs.indexOf(pg)));
    const im = new InstancedMesh(plane, m, n);
    im.frustumCulled = false; im.name = 'media-' + pg.ph.program;
    if (!pg.slots.length) im.count = 0;
    group.add(im);
    return im;
  });

  // Every image has a closed cabinet and bevelled rim, two shared draws for the entire world.
  const N = slots.length;
  const bSize = new Float32Array(N * 2), bCol = new Float32Array(N * 4);
  slots.forEach((sl, i) => { bSize.set([sl.w, sl.h], i * 2); bCol.set([...sl.base, sl.hue0], i * 4); });
  const borderMat = borderMaterial(instancedBufferAttribute(new InstancedBufferAttribute(bSize, 2), 'vec2'),
    instancedBufferAttribute(new InstancedBufferAttribute(bCol, 4), 'vec4'), U, M);
  const borders = new InstancedMesh(plane, borderMat, Math.max(1, N));
  const cabinetGeometry = screenBodyGeometry(), rimGeometry = screenBodyGeometry(true);
  owned.push(cabinetGeometry, rimGeometry);
  const cabinetStyle = layout.cabinetStyle;
  const backs = new InstancedMesh(cabinetGeometry, screenBodyMaterial(false, cabinetStyle?.body ? { color: cabinetStyle.body } : {}), Math.max(1, N));
  const rims = new InstancedMesh(rimGeometry, screenBodyMaterial(true, cabinetStyle?.rim ? { color: cabinetStyle.rim } : {}), Math.max(1, N));
  if (!cabinetStyle?.rim) slots.forEach((sl, i) => rims.setColorAt(i, new Color(...sl.base).lerp(new Color('#dce1e8'), .45)));
  const stripMat = mediaDepthLayer(new MeshBasicNodeMaterial({ transparent: true, depthWrite: false, side: FrontSide }), 2);
  stripMat.colorNode = vec3(...new Color(M.stripColour).toArray());
  stripMat.opacityNode = float(M.stripAlpha);
  const strips = new InstancedMesh(plane, stripMat, Math.max(1, N));
  borders.name = 'media-border'; backs.name = 'media-back'; rims.name = 'media-bezel'; strips.name = 'media-strip';
  for (const im of [borders, backs, rims, strips]) { im.frustumCulled = false; group.add(im); if (!N) im.count = 0; }
  borders.renderOrder = 2; strips.renderOrder = 3;

  // ---- preloaded GPU media atlas (Approach B) ----
  const worldSlots = [];
  for (const sl of slots) {
    if (sl.frame === 'card') { sl.atlasIndex = -1; continue; }
    sl.atlasIndex = worldSlots.length;
    worldSlots.push(sl);
  }
  const worldCount = Math.max(1, worldSlots.length);
  const atlasCropArr = new Float32Array(worldCount * 4);
  const atlasMetaArr = new Float32Array(worldCount * 4);
  const atlasInfoArr = new Float32Array(worldCount * 4);
  for (let k = 0; k < worldCount; k++) {
    const sl = worldSlots[k];
    atlasCropArr.set([0.5, 0.5, 1, 1], k * 4);
    // Safe defaults [layer=0, cols=1, frames=1, fps=0] so warmAll() never divides by zero.
    atlasMetaArr.set([0, 1, 1, 0], k * 4);
    atlasInfoArr.set([sl ? sl.hue0 : 0, sl ? sl.spinDir : 1, sl ? (sl.index * 0.618) % 1 : 0, 0], k * 4);
  }
  const atlasCropAttr = new InstancedBufferAttribute(atlasCropArr, 4);
  const atlasMetaAttr = new InstancedBufferAttribute(atlasMetaArr, 4);
  const atlasInfoAttr = new InstancedBufferAttribute(atlasInfoArr, 4);
  const placeholderAtlasData = new Uint8Array(2 * 2 * 4);
  for (let i = 0; i < placeholderAtlasData.length; i += 4) {
    placeholderAtlasData[i] = 0x15; placeholderAtlasData[i + 1] = 0x12; placeholderAtlasData[i + 2] = 0x1b; placeholderAtlasData[i + 3] = 0xff;
  }
  const isLinuxWebKit = (() => {
    const ua = String(globalThis.navigator?.userAgent || '');
    return /Linux/.test(ua) && /AppleWebKit\//.test(ua) && !/(Chrome|Chromium|Edg|Firefox)\//.test(ua);
  })();
  const atlasMipmaps = !(DEVICE?.shmCompositor || DEVICE?.swRender || isLinuxWebKit);
  const placeholderAtlasTex = new DataArrayTexture(placeholderAtlasData, 2, 2, 1);
  placeholderAtlasTex.flipY = false;
  placeholderAtlasTex.colorSpace = SRGBColorSpace;
  placeholderAtlasTex.minFilter = atlasMipmaps ? LinearMipmapLinearFilter : LinearFilter;
  placeholderAtlasTex.magFilter = LinearFilter;
  placeholderAtlasTex.anisotropy = atlasMipmaps ? 4 : 1;
  placeholderAtlasTex.wrapS = ClampToEdgeWrapping;
  placeholderAtlasTex.wrapT = ClampToEdgeWrapping;
  placeholderAtlasTex.generateMipmaps = atlasMipmaps;
  placeholderAtlasTex.needsUpdate = true;
  const atlasTexNode = texture(placeholderAtlasTex);
  const atlasTilePx = uniform(256);
  const atlasMat = atlasMaterial(atlasTexNode, instancedBufferAttribute(atlasCropAttr, 'vec4'),
    instancedBufferAttribute(atlasMetaAttr, 'vec4'), instancedBufferAttribute(atlasInfoAttr, 'vec4'), atlasTilePx, U, M);
  const atlasMesh = new InstancedMesh(plane, atlasMat, worldCount);
  atlasMesh.frustumCulled = false;
  atlasMesh.name = 'media-atlas';
  atlasMesh.count = 0;
  group.add(atlasMesh);

  // glass stalks under the billboards
  const bbs = slots.filter((s) => s.stalk);
  let stalks = null;
  if (bbs.length) {
    const cyl = new CylinderGeometry(M.stalkR, M.stalkR * 0.6, 1, 10, 1, true).translate(0, -0.5, 0);
    owned.push(cyl);
    const sm = new MeshBasicNodeMaterial({ transparent: true, depthWrite: false, side: DoubleSide });
    sm.colorNode = vec3(...new Color(M.stalkColour).toArray());
    // clamped: under MSAA the interpolated uv can dip below 0 at an edge and pow() of a negative is NaN,
    // which the bloom chain spread over the whole WebGL2 frame (integrator fix, polish 3)
    sm.opacityNode = pow(max(uv().y, float(0)), float(1.6)).mul(M.stalkAlpha);
    stalks = new InstancedMesh(cyl, sm, bbs.length);
    bbs.forEach((sl, i) => {
      const top = sl.stalk.top, bot = sl.stalk.bottom;
      VY.set(top[0] - bot[0], top[1] - bot[1], top[2] - bot[2]);
      const L = VY.length(); VY.normalize();
      VX.set(1, 0, 0); if (Math.abs(VX.dot(VY)) > 0.9) VX.set(0, 0, 1);
      VZ.crossVectors(VX, VY).normalize(); VX.crossVectors(VY, VZ).normalize();
      M4.makeBasis(VX, SY.copy(VY).multiplyScalar(L), VZ).setPosition(top[0], top[1], top[2]);
      stalks.setMatrixAt(i, M4);
    });
    stalks.frustumCulled = false; stalks.name = 'media-stalk'; group.add(stalks);
  }

  // Textured solid ribs hold the glass canopy; animated inlays travel across their faces.
  let shell = null, ribs = null;
  if (tun) {
    const g = new BufferGeometry();
    g.setAttribute('position', new Float32BufferAttribute(tun.shell.positions, 3));
    g.setAttribute('uv', new Float32BufferAttribute(tun.shell.uvs, 2));
    g.setIndex(tun.shell.indices);
    g.computeBoundingSphere();
    owned.push(g);
    const shm = new MeshBasicNodeMaterial({ transparent: true, depthWrite: false, side: DoubleSide });
    const base = vec3(...new Color(M.shellColour).toArray());
    // lines along the tunnel, each its own drifting hue; the glass between them is a faint tint
    const lane = fract(uv().x.mul(12)), line = smoothstep(0.93, 1, abs(lane.sub(0.5)).mul(2));
    const lineHue = hue(vec3(1, 0.25, 0.7), uv().x.mul(TAU).add(U.time.mul(M.borderHueRadps * 1.5)));
    shm.colorNode = mix(base, lineHue, line);
    shm.opacityNode = mix(float(M.shellAlpha), float(0.28), line).mul(U.contrast.mul(0.5).add(0.5));
    shell = new Mesh(g, shm); shell.renderOrder = 1; shell.name = 'media-tunnel';
    group.add(shell);

    const rg = tunnelArchGeometry(tun, track, layout.tunnel, buildTier === 'phone' ? 18 : 32);
    owned.push(rg);
    const rm = tunnelArchMaterial(U.time, U.contrast, track.id, opts.art);
    ribs = new Mesh(rg, rm); ribs.name = 'media-ribs';
    group.add(ribs);
  }

  // ---- own sources (setSource) and credits ----
  const own = new Map();     // slot index -> { mesh, mat, tex, el, kind, src, credit }
  const playback = createMediaPlayback();
  const persistentSources = new Map(), selected = selectScrolllerSlots(slots, { share: opts.scrolllerShare });
  const blankSource = opts.make ? opts.make(2, 2) : Object.assign(document.createElement('canvas'), { width: 2, height: 2 });
  const blankContext = blankSource.getContext('2d'); blankContext.fillStyle = '#15121b'; blankContext.fillRect(0, 0, 2, 2);
  const sharedVideos = new Map();
  // Fixed image bindings: one material per preallocated video owner, not per face.
  // Only the cover crop varies per draw; a texture never swaps under a compiled sampler.
  const sourceMaterials = new Map();
  function sourceMaterial(tex) {
    let material = sourceMaterials.get(tex);
    if (!material) { material = ownMaterial(tex, U, M); sourceMaterials.set(tex, material); }
    return material;
  }
  function releaseSourceMaterial(tex) {
    sourceMaterials.get(tex)?.dispose(); sourceMaterials.delete(tex);
  }
  // Every owner exists before shader warmup, even on phone. Faces only change a texture binding.
  const sharedPool = Array.from({ length: MAX_MEDIA_CLIPS }, () => {
    // Frames go straight from the <video> into this regular Texture (the vendored WebGL getImage passes
    // HTMLVideoElement through, ../vendor/three/PATCHES.md; WebGPU copies it as an external image). The old 2D
    // canvas hop made Firefox read every decoded frame back to the CPU (~3 ms per drawImage). A regular
    // Texture keeps the warmed sRGB sampler graph (a VideoTexture changes the WebGL shader). No mipmaps.
    // The 2x2 canvas is only the dark placeholder before the first frame and after the last release.
    const canvas = opts.make ? opts.make(2, 2) : Object.assign(document.createElement('canvas'), { width: 2, height: 2 });
    const context = canvas.getContext('2d', { alpha: false });
    context.fillStyle = '#15121b'; context.fillRect(0, 0, 2, 2);
    const tex = new Texture(canvas); tex.colorSpace = SRGBColorSpace;
    tex.minFilter = LinearFilter; tex.generateMipmaps = false; tex.anisotropy = 1; tex.needsUpdate = true;
    const owner = { tex, canvas, el: null, width: 2, height: 2, refs: new Set(), ready: false, uploaded: false, idleDisposed: false, uploads: 0, uploadError: null };
    owner.src = budget.add({ every: 1 / T.videoFps, kind: 'shared-video', owner, on: false });
    return owner;
  });
  const videoCapacity = () => Math.min(sharedPool.length, mediaClipLimit(memoryTier(Q.name)));
  function clearVideoCanvas(owner) {
    // Drop the decoder reference with the GPU allocation; the next clip starts from the dark placeholder.
    owner.tex.image = owner.canvas; owner.width = 2; owner.height = 2;
    owner.uploadError = null;
  }
  let creditTex = null;
  function creditTexture(text) {
    if (creditTex && creditTex.text === text) return creditTex.tex;
    const cv = opts.make ? opts.make(256, 40) : Object.assign(document.createElement('canvas'), { width: 256, height: 40 });
    const g = cv.getContext('2d');
    g.clearRect(0, 0, 256, 40);
    g.fillStyle = 'rgba(255,255,255,0.92)'; g.font = '600 24px system-ui, sans-serif';
    g.textBaseline = 'middle'; g.textAlign = 'left';
    g.fillText(text, 10, 21);
    const tex = new CanvasTexture(cv); tex.colorSpace = SRGBColorSpace;
    if (creditTex) creditTex.tex.dispose();
    creditTex = { text, tex };
    return tex;
  }

  function makeOwnSource(sl, persistent = false) {
    // Selected world faces and cards exist before warmAll, including their credit graphs.
    const tex = new Texture(persistent ? blankSource : null);
    tex.colorSpace = SRGBColorSpace; tex.anisotropy = 4;
    if (persistent) tex.needsUpdate = true;
    const crop = new Vector4(0.5, 0.5, 1, 1), mesh = new Mesh(plane, sourceMaterial(persistent ? sharedPool[0].tex : tex));
    mesh.userData.mediaTex = tex; mesh.userData.mediaCrop = crop;
    mesh.name = persistent ? 'media-' + (sl.frame === 'card' ? 'card' : 'world') + '-source-' + sl.id : 'media-source-' + sl.id;
    mesh.matrixAutoUpdate = false; mesh.frustumCulled = true; mesh.visible = false;
    slotMatrix(sl, mesh.matrix, { lift: 0.01 });
    group.add(mesh);
    const o = { mesh, tex, baseTex: tex, crop, persistent, frame: sl.frame, shared: null,
      el: null, kind: null, ready: false, credit: null, creditOn: false, src: -1, unlisten: null };
    if (persistent) {
      const cv = opts.make ? opts.make(256, 40) : Object.assign(document.createElement('canvas'), { width: 256, height: 40 });
      const ct = new CanvasTexture(cv); ct.colorSpace = SRGBColorSpace;
      o.creditCanvas = cv; o.creditTex = ct;
      const cm = mediaDepthLayer(new MeshBasicNodeMaterial({ map: ct, transparent: true, depthWrite: false }), 3);
      o.credit = new Mesh(plane, cm); o.credit.name = 'media-' + (sl.frame === 'card' ? 'card' : 'world') + '-credit-' + sl.id;
      o.credit.matrixAutoUpdate = false; o.credit.frustumCulled = true; o.credit.renderOrder = 4; o.credit.visible = false;
      group.add(o.credit);
    }
    return o;
  }
  for (const [i, sl] of selected.entries()) {
    const o = makeOwnSource(sl, true);
    o.mesh.userData.mediaTex = sharedPool[i % sharedPool.length].tex;
    o.mesh.material = sourceMaterial(o.mesh.userData.mediaTex);
    persistentSources.set(sl.index, o);
  }

  function retainShared(o, index, el, still = false) {
    let owner = sharedVideos.get(el);
    if (!owner) {
      if (sharedVideos.size >= videoCapacity()) return false;
      owner = sharedPool.find(p => !p.el);
      if (!owner) return false;
      owner.el = el; owner.ready = false; owner.uploaded = false; owner.still = still; owner.stale = true; owner.lastFrameSeq = -1;
      if (!still) trackVideoFrame(el);
      sharedVideos.set(el, owner);
    }
    owner.refs.add(index); o.shared = owner; o.tex = owner.tex; o.mesh.userData.mediaTex = owner.tex;
    o.mesh.material = sourceMaterial(owner.tex);
    return true;
  }
  function releaseShared(o, index) {
    const owner = o.shared;
    if (!owner) return;
    owner.refs.delete(index);
    if (!owner.refs.size) {
      if (!owner.still) untrackVideoFrame(owner.el);
      sharedVideos.delete(owner.el); budget.list[owner.src].on = false;
      if (!owner.idleDisposed) owner.tex.dispose();
      clearVideoCanvas(owner); owner.idleDisposed = true;
      owner.el = null; owner.ready = false; owner.uploaded = false; owner.lastFrameSeq = -1;
    }
    o.shared = null; o.tex = o.baseTex; o.mesh.userData.mediaTex = o.baseTex;
  }

  // ---- placement of every instance (halo slots move, tier changes hide or show) ----
  let shownTier = null;
  let atlasFeed = null, seenAtlasVersion = -1, atlasDirty = false;
  const hidden = (sl) => (sl.frame === 'billboard' && !sl.phone && tierOf(Q.name, M).phoneOnly);
  function placeSlot(sl) {
    const off = hidden(sl), o = own.get(sl.index), stripH = Math.min(sl.h * M.stripShare, sl.w / 7);
    const im = screenMeshes[sl.p];
    const active = !!(o?.ready && (o.shared
      ? (o.shared.uploaded && !o.shared.uploadError && o.shared.tex.image !== o.shared.canvas)
      : (o.tex?.image && o.tex.image !== blankSource)));
    const atlasActive = !!(atlasFeed && atlasFeed.ready && sl.atlasIndex >= 0);
    if (off || active || atlasActive) im.setMatrixAt(sl.k, ZERO); else im.setMatrixAt(sl.k, slotMatrix(sl, M4));
    if (sl.atlasIndex >= 0 && atlasMesh.count > 0) {
      if (!atlasActive || off || active) atlasMesh.setMatrixAt(sl.atlasIndex, ZERO);
      else atlasMesh.setMatrixAt(sl.atlasIndex, slotMatrix(sl, M4));
      atlasDirty = true;
    }
    if (off) { for (const x of [borders, backs, rims, strips]) x.setMatrixAt(sl.index, ZERO); }
    else {
      borders.setMatrixAt(sl.index, slotMatrix(sl, M4, { w: sl.w + M.borderM * 2, h: sl.h + M.borderM * 2, lift: -0.06 }));
      slotMatrix(sl, M4, { depth: screenBodySize(sl).depth });
      backs.setMatrixAt(sl.index, M4); rims.setMatrixAt(sl.index, M4);
      strips.setMatrixAt(sl.index, slotMatrix(sl, M4, { h: stripH, lift: 0.04, down: sl.h / 2 - stripH / 2 }));
    }
    if (o) {
      o.mesh.visible = !off && active;
      slotMatrix(sl, o.mesh.matrix, { lift: 0.01 });
      o.mesh.matrixWorldNeedsUpdate = true;
      if (o.credit) {
        o.credit.visible = !off && active && o.creditOn;
        slotMatrix(sl, o.credit.matrix, { w: stripH * 6.4, h: stripH, lift: 0.06, down: sl.h / 2 - stripH / 2 });
        placeCreditLeft(sl, o.credit, stripH);
        o.credit.matrixWorldNeedsUpdate = true;
      }
    }
  }
  function placeCreditLeft(sl, mesh, stripH) {
    // shift the credit to the strip's left end (picture axis X), a small margin in
    const dx = -(sl.w / 2) + stripH * 3.4;
    mesh.matrix.elements[12] += sl.X[0] * dx; mesh.matrix.elements[13] += sl.X[1] * dx; mesh.matrix.elements[14] += sl.X[2] * dx;
  }
  const flushMeshes = [...screenMeshes, borders, backs, rims, strips];
  function flush() {
    for (const im of flushMeshes) im.instanceMatrix.needsUpdate = true;
    if (atlasDirty && atlasMesh.count > 0) {
      atlasMesh.instanceMatrix.needsUpdate = true;
      atlasDirty = false;
    }
  }
  function placeAll() { for (const sl of slots) placeSlot(sl); flush(); shownTier = Q.name; }
  placeAll();
  if (scene) scene.add(group);

  /**
   * setSource(slotId, { kind: 'image'|'video'|'canvas', url | el, credit }) shows a real source on one
   * slot (null puts the placeholder back). url must be local or same origin (mediaMath.urlAllowed):
   * the host hands a cached copy, never a remote Scrolller url. credit 'scrolller' writes "via Scrolller"
   * on the slot's strip. An explicit el with borrowed:true stays owned by its provider, allowing
   * many faces to share the current tier's limited video decoders. A borrowed image or canvas shares the same
   * prewarmed owners as a STILL: one texture and one material for all its faces, one budgeted upload, no decoder.
   * Returns true when taken.
   */
  function setSource(slotId, src) {
    const sl = slots.find((s) => s.id === slotId);
    if (!sl) return false;
    drop(sl.index);
    if (!src) { placeSlot(sl); flush(); return true; }
    const origin = globalThis.location ? location.origin : '';
    let el = src.el || null;
    if (!el && src.url) {
      if (!urlAllowed(src.url, origin)) { console.warn('[glassroad/media] refused a non-local media url'); placeSlot(sl); flush(); return false; }
      if (src.kind === 'video') el = Object.assign(document.createElement('video'), { muted: true, loop: true, playsInline: true, src: src.url, crossOrigin: 'anonymous' });
      else if (src.kind === 'image') el = Object.assign(new Image(), { crossOrigin: 'anonymous', decoding: 'async', src: src.url });
    }
    if (!el || !['image', 'video', 'canvas'].includes(src.kind)) { placeSlot(sl); flush(); return false; }
    const o = persistentSources.get(sl.index) || makeOwnSource(sl);
    o.el = el; o.kind = src.kind; o.borrowed = !!src.el && src.borrowed === true;
    if ((src.kind === 'video' || o.borrowed) && !retainShared(o, sl.index, el, src.kind !== 'video')) {
      if (!o.borrowed) { try { el.pause?.(); el.removeAttribute?.('src'); el.load?.(); } catch { /* source rejected */ } }
      o.el = null; o.kind = null; o.borrowed = false;
      if (!o.persistent) { group.remove(o.mesh); o.baseTex.dispose(); releaseSourceMaterial(o.baseTex); }
      placeSlot(sl); flush(); return false;
    }
    if (!o.shared) { o.mesh.userData.mediaTex = o.baseTex; o.mesh.material = sourceMaterial(o.baseTex); }
    const { tex, crop } = o;
    const text = creditText(src.credit);
    o.creditOn = !!text;
    if (o.persistent) {
      const g = o.creditCanvas.getContext('2d'); g.clearRect(0, 0, 256, 40);
      g.fillStyle = 'rgba(255,255,255,0.92)'; g.font = '600 24px system-ui, sans-serif';
      g.textBaseline = 'middle'; g.textAlign = 'left'; g.fillText(text, 10, 21);
      o.creditTex.needsUpdate = true;
    } else if (text) {
      const cm = mediaDepthLayer(new MeshBasicNodeMaterial({ map: creditTexture(text), transparent: true, depthWrite: false }), 3);
      o.credit = new Mesh(plane, cm); o.credit.matrixAutoUpdate = false; o.credit.frustumCulled = true; o.credit.renderOrder = 4;
      group.add(o.credit);
    }
    const ready = () => {
      if (own.get(sl.index) !== o || o.el !== el) return;
      const canNow = src.kind === 'video' ? videoHasDims(el) : canUploadSource(el, src.kind);
      if (!canNow) return;
      const w = src.kind === 'image' ? el.naturalWidth : src.kind === 'video' ? el.videoWidth : el.width;
      const h = src.kind === 'image' ? (el.naturalHeight ?? w) : src.kind === 'video' ? el.videoHeight : el.height;
      const c = fitCover(w / h, sl.w / sl.h);
      crop.set(c.cx, c.cy, c.sx, c.sy);
      if (o.shared) {
        if (!o.shared.ready) {
          o.shared.ready = true;
          budget.list[o.shared.src].due = uploadClock;
        }
        // Keep the placeholder until this owner's first budgeted upload, including on phone.
        o.ready = o.shared.uploaded && !o.shared.uploadError;
      } else {
        if (!canUploadSource(el, src.kind)) return;
        // r186 keeps an uploaded regular texture's allocation size until disposal.
        if (o.persistent) tex.dispose();
        tex.image = el; tex.needsUpdate = true;
        o.ready = true;
      }
      placeSlot(sl); flush();
    };
    const onError = () => {
      if (own.get(sl.index) !== o || o.el !== el) return;
      o.ready = false;
      if (!o.shared && o.tex) {
        o.tex.image = blankSource;
        o.tex.needsUpdate = true;
      }
      placeSlot(sl); flush();
    };
    own.set(sl.index, o);
    const event = src.kind === 'image' ? 'load' : 'loadeddata';
    o.unlisten = () => {
      el.removeEventListener?.(event, ready);
      if (src.kind === 'video') el.removeEventListener?.('canplay', ready);
      el.removeEventListener?.('error', onError);
    };
    el.addEventListener?.('error', onError, { once: true });
    if (src.kind === 'image') { if (canUploadSource(el, 'image')) ready(); else el.addEventListener('load', ready, { once: true }); }
    else if (src.kind === 'video') {
      el.addEventListener('loadeddata', ready, { once: true });
      el.addEventListener('canplay', ready, { once: true });
      if (videoHasDims(el)) ready();
      playback.retain(el);
    } else ready();
    if (src.kind !== 'image' && !o.shared) o.src = budget.add({ every: 1 / (src.kind === 'video' ? T.videoFps : T.sourceFps), kind: 'own', slot: sl.index });
    placeSlot(sl); flush();
    return true;
  }
  function drop(i) {
    const o = own.get(i);
    if (!o) return;
    own.delete(i);
    if (o.src >= 0) budget.list[o.src].on = false;
    o.unlisten?.(); o.unlisten = null;
    if (o.kind === 'video' && o.el) playback.release(o.el);
    releaseShared(o, i);
    if (o.kind === 'video' && o.el && !o.borrowed) {
      try { o.el.pause?.(); } catch { /* gone */ }
      try { o.el.removeAttribute?.('src'); o.el.srcObject = null; o.el.load?.(); } catch { /* detached */ }
    }
    if (o.persistent) {
      o.tex.dispose();
      o.tex.image = blankSource; o.tex.needsUpdate = true;
      o.mesh.visible = false; o.credit.visible = false;
      o.el = null; o.kind = null; o.borrowed = false; o.ready = false; o.creditOn = false; o.src = -1;
    } else {
      group.remove(o.mesh); o.tex.dispose(); releaseSourceMaterial(o.tex);
      if (o.credit) { group.remove(o.credit); o.credit.material.dispose(); }
    }
  }

  /** Cover-crop every face of a still owner to its current picture, at the moment its pixels go up. */
  function refitStill(owner) {
    const el = owner.el, w = el.videoWidth || el.naturalWidth || el.width || 1, h = el.videoHeight || el.naturalHeight || el.height || 1;
    for (const i of owner.refs) {
      const o = own.get(i), c = fitCover(w / h, slots[i].w / slots[i].h);
      if (o) { o.el = el; o.crop.set(c.cx, c.cy, c.sx, c.sy); }
    }
  }
  /**
   * Put the next picture on a still owner in place: its faces keep the old pixels until the budgeted upload, so a
   * face never drops to its placeholder between two pictures (that would be a one-frame flicker on Gentle too).
   * Returns false for a clip, an unknown element or one that already has an owner.
   */
  function swapStill(from, to) {
    const owner = sharedVideos.get(from);
    if (!owner?.still || !to || (to !== from && sharedVideos.has(to))) return false;
    sharedVideos.delete(from); sharedVideos.set(to, owner);
    owner.el = to; owner.ready = true; owner.stale = true;
    budget.list[owner.src].due = uploadClock;
    return true;
  }

  /**
   * Put the next source on a borrowed owner in place, a clip on either side of the swap: as swapStill, its faces keep
   * the old pixels until the new source's first decoded frame goes up, so no face shows its placeholder in between.
   */
  function swapSource(from, to, kind) {
    const owner = sharedVideos.get(from);
    if (!owner || !to || to === from || sharedVideos.has(to) || !['video', 'canvas'].includes(kind)) return false;
    sharedVideos.delete(from); sharedVideos.set(to, owner);
    for (const i of owner.refs) {
      const o = own.get(i);
      if (!o) continue;
      o.unlisten?.(); o.unlisten = null;
      if (o.kind === 'video') playback.release(from);
      if (kind === 'video') playback.retain(to);
      o.kind = kind; o.el = to;
    }
    owner.el = to; owner.still = kind !== 'video'; owner.ready = true; owner.stale = true;
    budget.list[owner.src].due = uploadClock;
    return true;
  }

  // ---- per frame ----
  let webScreens = null;
  let clock = 0, uploadClock = 0, uploads = 0, sharedVideoUploads = 0, sharedVideoUploadsTotal = 0;
  const spiralBeat = createSpiralBeatClock();
  const picks = [];
  const haloSlotsOf = haloSpec ? slots.slice(haloStart, haloStart + haloN) : [];
  const flyingSlots = slots.filter(sl => sl.flight);
  const atlasVideoPosterOnly = opts.atlasVideo === false || (() => {
    try { return new URLSearchParams(globalThis.location?.search || '').get('atlasVideo') === 'poster'; }
    catch { return false; }
  })();
  const hybridSlots = new Map();
  const hybridNearest = [];
  const hybridDrop = [];
  let hybridTimer = 0;
  function syncAtlasBindings() {
    if (!atlasFeed || !atlasFeed.ready || !worldSlots.length) return;
    for (let k = 0; k < worldSlots.length; k++) {
      const sl = worldSlots[k];
      const b = atlasFeed.slotBinding(k);
      const c = fitCover(b.aspect || 1, sl.w / Math.max(0.01, sl.h));
      atlasCropArr[k * 4] = c.cx;
      atlasCropArr[k * 4 + 1] = c.cy;
      atlasCropArr[k * 4 + 2] = c.sx;
      atlasCropArr[k * 4 + 3] = c.sy;
      atlasMetaArr[k * 4] = b.layer || 0;
      atlasMetaArr[k * 4 + 1] = Math.max(1, b.cols || 1);
      atlasMetaArr[k * 4 + 2] = Math.max(1, b.frames || 1);
      atlasMetaArr[k * 4 + 3] = Math.max(0, b.fps || 0);
    }
    atlasCropAttr.needsUpdate = true;
    atlasMetaAttr.needsUpdate = true;
  }
  function clearHybridVideos() {
    if (!hybridSlots.size) return;
    for (const idx of hybridSlots.keys()) drop(idx);
    hybridSlots.clear();
  }
  function syncHybridVideos(maxDrawM) {
    const videos = atlasFeed?.videoEntries?.();
    if (atlasVideoPosterOnly || !videos || !videos.length || !atlasFeed?.ready) {
      clearHybridVideos();
      return;
    }
    const cap = Math.max(0, videoCapacity());
    if (!cap) { clearHybridVideos(); return; }
    hybridNearest.length = 0;
    for (let k = 0; k < worldSlots.length; k++) {
      const sl = worldSlots[k];
      if (hidden(sl)) continue;
      const b = atlasFeed.slotBinding(k);
      let vidUrl = '', vidCredit = '';
      for (let j = 0; j < videos.length; j++) {
        if (videos[j].layer === b.layer) { vidUrl = videos[j].url; vidCredit = videos[j].credit || ''; break; }
      }
      if (!vidUrl) continue;
      const d = Math.hypot(sl.C[0] - EYE.x, sl.C[1] - EYE.y, sl.C[2] - EYE.z);
      if (d > maxDrawM) continue;
      if (hybridNearest.length < cap) {
        hybridNearest.push({ sl, url: vidUrl, credit: vidCredit, d });
        if (hybridNearest.length === cap) hybridNearest.sort((a, c) => a.d - c.d);
      } else if (d < hybridNearest[cap - 1].d) {
        hybridNearest[cap - 1].sl = sl;
        hybridNearest[cap - 1].url = vidUrl;
        hybridNearest[cap - 1].credit = vidCredit;
        hybridNearest[cap - 1].d = d;
        hybridNearest.sort((a, c) => a.d - c.d);
      }
    }
    hybridDrop.length = 0;
    for (const idx of hybridSlots.keys()) {
      let keep = false;
      for (let i = 0; i < hybridNearest.length; i++) {
        if (hybridNearest[i].sl.index === idx && hybridSlots.get(idx) === hybridNearest[i].url) { keep = true; break; }
      }
      if (!keep) hybridDrop.push(idx);
    }
    for (let i = 0; i < hybridDrop.length; i++) {
      const idx = hybridDrop[i];
      drop(idx);
      hybridSlots.delete(idx);
      placeSlot(slots[idx]);
    }
    for (let i = 0; i < hybridNearest.length; i++) {
      const item = hybridNearest[i];
      if (hybridSlots.get(item.sl.index) === item.url) continue;
      if (setSource(item.sl.id, { kind: 'video', url: item.url, credit: item.credit || undefined })) {
        hybridSlots.set(item.sl.index, item.url);
      }
    }
  }
  function update(dt, view = {}) {
    if (view.paused) dt = 0;
    playback.tick();
    const feel = opts.feel;
    const gentle = view.gentle ?? (feel ? !!feel.get('gentle.on') : false);
    const scroll = view.scrollMul ?? (gentle ? (feel ? feel.get('gentle.scrollMul') : 0.5) : 1);
    const contrast = view.contrastMul ?? (gentle ? (feel ? feel.get('gentle.contrastMul') : 0.5) : 1);
    clock += dt * scroll * spiralBeat.update(dt, view, gentle);
    uploadClock += dt; // Gentle slows procedural motion, never video playback or its upload cadence.
    U.time.value = clock;
    U.contrast.value = contrast;
    U.border.value = M.borderGain * (gentle ? M.borderGentle : 1);
    U.rib.value = M.ribGain * (gentle ? M.ribGentle : 1);

    const Tl = tierOf(Q.name, M);
    const cam = view.camera;
    if (cam && cam.position) EYE.copy(cam.position); else if (view.eye) EYE.set(view.eye[0], view.eye[1], view.eye[2]);
    if (atlasFeed) {
      atlasFeed.update?.(dt, view);
      if (atlasFeed.ready) {
        if (atlasMesh.count !== worldSlots.length || atlasFeed.version !== seenAtlasVersion) {
          atlasTexNode.value = atlasFeed.texture;
          atlasTilePx.value = atlasFeed.tilePx || 256;
          const wasEmpty = atlasMesh.count === 0;
          atlasMesh.count = worldSlots.length;
          syncAtlasBindings();
          seenAtlasVersion = atlasFeed.version;
          if (wasEmpty) placeAll();
        }
        hybridTimer += dt;
        if (hybridTimer >= 0.5 && dt > 0) {
          hybridTimer = 0;
          syncHybridVideos(Tl.drawM);
        }
      } else if (atlasMesh.count > 0) {
        clearHybridVideos();
        atlasTexNode.value = placeholderAtlasTex;
        atlasMesh.count = 0;
        atlasDirty = false;
        placeAll();
      }
    }

    // the halo orbits (its slot objects are updated in place so ids and indices hold)
    const haloMoved = !!(haloSpec && haloSlotsOf.length && dt > 0 && scroll > 0);
    if (haloMoved) {
      orbit = (orbit + dt * (haloSpec.orbitRadps ?? 0.05) * scroll) % TAU;
      // in place (perf, polish 6): a fresh haloSlots() a frame was steady race garbage
      for (let k = 0; k < haloSlotsOf.length; k++) placeSlot(haloPoseInto(haloSpec, haloFrame, haloN, orbit, k, haloSlotsOf[k]));
    }
    const flyingMoved = !!(flyingSlots.length && dt > 0);
    if (opts.extraSlotsDynamic !== false) for (const sl of opts.extraSlots || []) placeSlot(sl);
    if (flyingMoved) for (const sl of flyingSlots) placeSlot(moveMainframePanel(sl, clock));
    if (shownTier !== Q.name) placeAll(); else if (haloMoved || flyingMoved || (opts.extraSlotsDynamic !== false && opts.extraSlots?.length) || atlasDirty) flush();
    webScreens?.update(dt, view);

    // the shared upload budget: nearest overdue programs and live own sources within drawM
    for (const pg of progs) {
      let d = Infinity;
      for (const sl of pg.slots) if (!own.get(sl.index)?.ready && !hidden(sl)) d = Math.min(d, Math.hypot(sl.C[0] - EYE.x, sl.C[1] - EYE.y, sl.C[2] - EYE.z));
      const x = budget.list[pg.src];
      x.near = d; x.every = pg.ph.static || !(Tl.placeholderFps > 0) ? Infinity : 1 / Tl.placeholderFps;
    }
    for (const [i, o] of own) if (o.src >= 0) { const sl = slots[i]; budget.list[o.src].near = Math.hypot(sl.C[0] - EYE.x, sl.C[1] - EYE.y, sl.C[2] - EYE.z); }
    for (const owner of sharedVideos.values()) {
      const entry = budget.list[owner.src]; entry.near = Infinity; entry.every = 1 / Tl.videoFps;
      // A still goes up once per picture; a clip goes up at the tier's video rate.
      entry.on = owner.ready && dt > 0 && (!owner.still || owner.stale);
      for (const i of owner.refs) {
        const sl = slots[i];
        if (!hidden(sl)) entry.near = Math.min(entry.near, Math.hypot(sl.C[0] - EYE.x, sl.C[1] - EYE.y, sl.C[2] - EYE.z));
      }
    }
    budget.pick(uploadClock, Tl.maxUploads, Tl.drawM, picks);
    uploads = 0; sharedVideoUploads = 0;
    for (const i of picks) {
      const x = budget.list[i];
      if (x.kind === 'program') { const pg = progs[x.p]; if (pg.ph.draw(clock)) { pg.tex.needsUpdate = true; uploads++; } }
      else if (x.kind === 'shared-video') {
        const owner = x.owner;
        if (owner.ready) {
          const el = owner.el, stillKind = 'naturalWidth' in el ? 'image' : 'canvas';
          const width = owner.still ? (el.naturalWidth || el.width || 0) : (el.videoWidth || 0);
          const height = owner.still ? (el.naturalHeight || el.height || 0) : (el.videoHeight || 0);
          // Upload only a decoded frame: a loop seek or stall keeps the last frame, never a black one.
          const copied = canUploadSource(el, owner.still ? stillKind : 'video') && width > 0 && height > 0;
          owner.uploadError = el.error ? 'MediaError' + (el.error.code ? ':' + el.error.code : '') : null;
          if (owner.uploadError && owner.uploaded) {
            owner.uploaded = false;
            clearVideoCanvas(owner);
            owner.tex.needsUpdate = true;
            for (const index of owner.refs) { const o = own.get(index); if (o) { o.ready = false; placeSlot(slots[index]); } }
            flush();
          }
          if (copied && (owner.tex.image !== el || owner.width !== width || owner.height !== height)) {
            // Retain the warmed sampler graph, but release r186's old-size GPU allocation.
            if (!owner.idleDisposed) owner.tex.dispose();
            owner.idleDisposed = true; owner.tex.image = el; owner.width = width; owner.height = height;
          }
          if (copied && (owner.still || owner.stale)) { owner.stale = false; refitStill(owner); }
          const frameState = owner.still ? null : videoFrames.get(el);
          const sameBrowserFrame = !!(frameState && owner.uploaded && owner.lastFrameSeq === frameState.seq);
          if (copied && !sameBrowserFrame) {
            if (!owner.uploaded) {
              owner.uploaded = true;
              for (const index of owner.refs) { const o = own.get(index); if (o) { o.ready = true; placeSlot(slots[index]); } }
              flush();
            }
            if (frameState) owner.lastFrameSeq = frameState.seq;
            owner.idleDisposed = false; owner.tex.needsUpdate = true;
            owner.uploads++; uploads++; sharedVideoUploads++; sharedVideoUploadsTotal++;
          }
        }
      }
      else { const o = own.get(x.slot); if (o && o.ready && canUploadSource(o.el, o.kind)) { o.tex.needsUpdate = true; uploads++; } }
      const due = x.due;
      budget.done(i, uploadClock);
      if (x.kind === 'shared-video') x.due = Math.max(uploadClock, due + x.every);
    }
  }

  function dispose() {
    clearHybridVideos();
    atlasFeed = null;
    webScreens?.dispose(); webScreens = null;
    for (const i of [...own.keys()]) drop(i);
    playback.dispose();
    for (const o of persistentSources.values()) { o.baseTex.dispose(); o.creditTex.dispose(); }
    persistentSources.clear();
    for (const owner of sharedPool) { if (!owner.idleDisposed) owner.tex.dispose(); clearVideoCanvas(owner); }
    for (const pg of progs) pg.tex.dispose();
    placeholderAtlasTex.dispose();
    atlasMat.dispose();
    if (creditTex) creditTex.tex.dispose();
    const pooledMaterials = new Set(sourceMaterials.values());
    group.traverse((o) => { if (o.material && !pooledMaterials.has(o.material)) o.material.dispose(); });
    for (const material of pooledMaterials) material.dispose();
    sourceMaterials.clear();
    for (const g of owned) g.dispose();
    if (scene) scene.remove(group);
  }

  const pub = slots.map((sl) => ({ id: sl.id, frame: sl.frame, kind: sl.kind, s: sl.s, w: sl.w, h: sl.h, side: sl.side || 0, phone: sl.phone,
    get C() { return sl.C; }, get X() { return sl.X; }, get Y() { return sl.Y; }, get Z() { return sl.Z; } }));
  return {
    object: group,
    slots: pub,
    scrolllerShare: opts.scrolllerShare,
    get videoCapacity() { return videoCapacity(); },
    tunnel: tun ? { fromS: tun.fromS, toS: tun.toS } : null,
    setSource,
    swapStill,
    swapSource,
    /** Preloaded GPU DataArrayTexture atlas for world screens (Approach B). */
    setAtlasFeed(nextAtlas = null) {
      if (atlasFeed !== nextAtlas) clearHybridVideos();
      atlasFeed = nextAtlas || null;
      seenAtlasVersion = -1;
      hybridTimer = 1;
      if (atlasFeed && atlasFeed.ready) {
        atlasTexNode.value = atlasFeed.texture;
        atlasTilePx.value = atlasFeed.tilePx || 256;
        atlasMesh.count = worldSlots.length;
        syncAtlasBindings();
        seenAtlasVersion = atlasFeed.version;
      } else {
        atlasTexNode.value = placeholderAtlasTex;
        atlasTilePx.value = 256;
        atlasMesh.count = 0;
        atlasDirty = false;
      }
      placeAll();
    },
    /** Browser feed is display-only. Its images and clips must never enter a GPU texture. */
    setDisplayFeed(feed, canvas = globalThis.document?.getElementById('view')) {
      if (!webScreens && feed) webScreens = createWebMediaScreens({ scene, canvas,
        isVisible: sl => !hidden(sl),
        tier: () => memoryTier(Q.name),
        shmCompositor: () => !!DEVICE?.shmCompositor,
        maxPlaying: () => (DEVICE?.shmCompositor ? 2 : maxPlayingFor(memoryTier(Q.name))),
        slots: selected.filter(sl => ['billboard', 'halo', 'tunnel'].includes(sl.frame)) });
      webScreens?.setFeed(feed);
    },
    resumePlayback: playback.resume,
    update,
    dispose,
    stats: () => {
      const videos = [...own.values()].filter(o => o.kind === 'video'), cards = videos.filter(o => o.frame === 'card');
      const world = videos.filter(o => ['billboard', 'halo', 'tunnel'].includes(o.frame));
      const worldVideoCounts = Object.fromEntries(['billboard', 'halo', 'tunnel'].map(frame => [frame, {
        selected: selected.filter(sl => sl.frame === frame).length, ready: world.filter(o => o.frame === frame && o.ready).length,
      }]));
      let atlasFaces = 0;
      if (atlasFeed?.ready && atlasMesh.count > 0) {
        for (let k = 0; k < worldSlots.length; k++) {
          const sl = worldSlots[k];
          if (hidden(sl)) continue;
          const o = own.get(sl.index);
          const live = !!(o?.ready && (o.shared
            ? (o.shared.uploaded && !o.shared.uploadError && o.shared.tex.image !== o.shared.canvas)
            : (o.tex?.image && o.tex.image !== blankSource)));
          if (!live) atlasFaces++;
        }
      }
      return { slots: slots.length, programs: progs.length, draws: group.children.filter(c => c.visible).length, uploads, canvasPx: T.canvasPx,
        atlasFaces,
        atlas: atlasFeed?.stats?.() || null,
        webPictures: webScreens?.stats() || null,
        readyCardVideos: cards.filter(o => o.ready).length, cardVideoDecoders: new Set(cards.map(o => o.el)).size,
        cardVideoSeconds: cards.map(o => o.el?.currentTime || 0), cardVideoPlayback: playback.snapshot(cards.map(o => o.el)),
        selectedMediaFaces: selected.length, readyMediaVideos: videos.filter(o => o.ready).length,
        selectedWorldVideos: selected.filter(sl => sl.frame !== 'card').length, readyWorldVideos: world.filter(o => o.ready).length,
        worldVideoCounts, mediaVideoDecoders: new Set(videos.map(o => o.el)).size, mediaVideoPlayback: playback.snapshot(videos.map(o => o.el)),
        videoCapacity: videoCapacity(), prewarmedVideoTextures: sharedPool.length,
        sharedVideoTextures: sharedVideos.size, sharedVideoUploads, sharedVideoUploadsTotal,
        stillOwners: [...sharedVideos.values()].filter(o => o.still).length, readyStillFaces: [...own.values()].filter(o => o.shared?.still && o.ready).length,
        sharedVideoCopyErrors: [...sharedVideos.values()].map(o => o.uploadError).filter(Boolean),
        maxMediaUploads: tierOf(Q.name, M).maxUploads, videoUploadFps: tierOf(Q.name, M).videoFps,
      };
    },
  };
}

/** The placeholder screen: per-instance crop and hue, the program's turn or warp, a slow breathing zoom, Gentle contrast. */
function screenMaterial(tex, crop, info, spin, warp, U, M, palette = null) {
  const m = mediaDepthLayer(new MeshBasicNodeMaterial({ side: FrontSide }));
  const ang = spin.mul(U.time).mul(info.y);
  const breathe = float(1).sub(sin(U.time.mul(TAU * M.breatheHz).add(info.z.mul(TAU))).mul(0.5).add(0.5).mul(M.breatheAmp));
  const off = uv().sub(0.5).mul(crop.zw).mul(breathe);
  const c = cos(ang), s = sin(ang);
  let tuv = crop.xy.add(vec2(off.x.mul(c).sub(off.y.mul(s)), off.x.mul(s).add(off.y.mul(c))));
  if (warp) {
    // a slow lava warp (mirrored edges): position only, so no brightness steps
    const w = U.time.mul(0.35).add(info.z.mul(TAU));
    tuv = tuv.add(vec2(sin(tuv.y.mul(5.1).add(w)), cos(tuv.x.mul(4.3).sub(w.mul(0.8)))).mul(warp));
  }
  let col = hue(tex.sample(tuv).rgb, info.x.add(U.time.mul(M.screenHueRadps)));
  if (palette) {
    const low = vec3(...new Color(palette[0]).toArray()), high = vec3(...new Color(palette[1]).toArray());
    col = mix(low, high, smoothstep(.12, .8, col.dot(vec3(.2126, .7152, .0722))));
  }
  m.colorNode = mix(vec3(0.42, 0.36, 0.48), col, U.contrast).mul(M.screenGain);
  return m;
}

/** Fixed image per video owner, shared by every borrowing face; only crop varies per draw. */
function ownMaterial(tex, U, M) {
  const m = mediaDepthLayer(new MeshBasicNodeMaterial({ side: FrontSide }));
  const crop = uniform(new Vector4(0.5, 0.5, 1, 1)).onObjectUpdate(({ object }) => object.userData.mediaCrop);
  const tuv = crop.xy.add(uv().sub(0.5).mul(crop.zw));
  m.colorNode = mix(vec3(0.42, 0.36, 0.48), texture(tex, tuv).rgb, U.contrast).mul(M.screenGain);
  return m;
}

/** Instanced DataArrayTexture billboard shader (WGSL + GLSL safe, flipY = false, top-down sprite cells). */
export function atlasMaterial(atlasTexNode, crop, meta, info, tilePxUniform, U, M) {
  const m = mediaDepthLayer(new MeshBasicNodeMaterial({ side: FrontSide }));
  const baseUv = crop.xy.add(vec2(uv().x.sub(0.5), float(1).sub(uv().y).sub(0.5)).mul(crop.zw));
  const cols = max(meta.y, float(1));
  const frames = max(meta.z, float(1));
  const idx = mod(floor(U.time.mul(meta.w).add(info.z.mul(frames))), frames);
  const col = mod(idx, cols);
  const row = floor(idx.div(cols));
  // 0.5 texel inset for 1x1 stills; 1.5 texels for multi-cell GIF sheets so higher mip levels never bleed across cells.
  const insetScale = float(0.5).add(min(float(1), max(float(0), cols.sub(1))));
  const halfTexel = min(float(0.25), insetScale.mul(cols).div(max(tilePxUniform, float(1))));
  const cellUv = vec2(
    col.add(clamp(baseUv.x, halfTexel, float(1).sub(halfTexel))).div(cols),
    row.add(clamp(baseUv.y, halfTexel, float(1).sub(halfTexel))).div(cols),
  );
  const sampled = atlasTexNode.sample(cellUv).depth(int(meta.x.add(0.5)));
  m.colorNode = mix(vec3(0.42, 0.36, 0.48), sampled.rgb, U.contrast).mul(M.screenGain);
  return m;
}

/** The glow border: a bright rim at the picture edge falling off over borderM, hue cycling per slot. */
function borderMaterial(size, col, U, M) {
  const m = new MeshBasicNodeMaterial({ transparent: true, depthWrite: false, blending: AdditiveBlending, side: DoubleSide });
  const B = M.borderM, full = size.add(B * 2);
  const p = uv().sub(0.5).mul(full);
  const d = max(abs(p.x).sub(size.x.mul(0.5)), abs(p.y).sub(size.y.mul(0.5)));
  const outside = smoothstep(B, 0, d).pow(2.2), rim = smoothstep(-0.35, 0, d).mul(smoothstep(0.25, 0, d));
  const pixel = max(fwidth(d), float(.002));
  const glow = max(outside.mul(0.85), rim).mul(smoothstep(pixel.negate(), pixel, d));
  m.colorNode = hue(col.xyz, col.w.add(U.time.mul(M.borderHueRadps))).mul(glow).mul(U.border);
  return m;
}
