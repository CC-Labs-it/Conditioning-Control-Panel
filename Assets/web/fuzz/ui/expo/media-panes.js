import * as THREE from '../../../vendor/three/three.module.min.js';
import { createMedia } from '../documentary/media.js';
import { needsDomMedia } from '../unlocks/arcade/slot-reel-media.js';
import { createMediaAtlas, MEDIA_ATLAS_ROUTE } from '../../../shared/mediaAtlas.js';
import { isSoftwareGpu } from '../../../shared/quality.js';

const ATLAS_VERT = `
out vec2 vUv;
void main() {
  vUv = uv;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
}
`;

const ATLAS_FRAG = `
precision highp float;
precision highp sampler2DArray;
out vec4 fragColor;
uniform sampler2DArray uAtlas;
uniform float uTime;
uniform float uStill;
uniform float uTilePx;
uniform vec4 uMeta;
uniform float uAspect;
uniform float uPaneAspect;
uniform float uOpacity;
uniform float uRound;
in vec2 vUv;
void main() {
  vec2 uv = vUv - 0.5;
  if (uAspect > uPaneAspect) uv.y *= uAspect / max(uPaneAspect, 0.01);
  else uv.x *= max(uPaneAspect, 0.01) / max(uAspect, 0.01);
  uv += 0.5;
  float mask = 1.0;
  if (uRound > 0.5) {
    float dist = length((vUv - vec2(0.46, 0.53)) * 2.0);
    mask = 1.0 - smoothstep(0.17, 0.72, dist);
    if (mask <= 0.01) discard;
  }
  vec3 rgb;
  if (min(uv.x, uv.y) < 0.0 || max(uv.x, uv.y) > 1.0) {
    rgb = vec3(0.09, 0.141, 0.114);
  } else {
    float cols = max(uMeta.y, 1.0);
    float frames = max(uMeta.z, 1.0);
    float idx = (uStill < 0.5 && frames > 1.5) ? mod(floor(uTime * uMeta.w), frames) : 0.0;
    float col = mod(idx, cols);
    float row = floor(idx / cols);
    float insetScale = 0.5 + clamp(cols - 1.0, 0.0, 1.0);
    float halfTexel = min(0.25, insetScale * cols / max(uTilePx, 1.0));
    vec2 baseUv = vec2(uv.x, 1.0 - uv.y);
    vec2 cellUv = vec2(
      (col + clamp(baseUv.x, halfTexel, 1.0 - halfTexel)) / cols,
      (row + clamp(baseUv.y, halfTexel, 1.0 - halfTexel)) / cols
    );
    rgb = texture(uAtlas, vec3(cellUv, floor(uMeta.x + 0.5))).rgb;
  }
  fragColor = linearToOutputTexel(vec4(rgb, uOpacity * mask));
}
`;

const UNIT = 180;
const CSS = `
.expo-media {position:absolute;inset:0;overflow:hidden;pointer-events:none;perspective-origin:50% 50%}
.expo-media-camera {position:absolute;left:50%;top:50%;width:0;height:0;transform-style:preserve-3d}
.expo-media-face {position:absolute;left:0;top:0;transform-origin:0 0;backface-visibility:hidden;overflow:hidden;pointer-events:none}
.expo-media [hidden] {display:none!important}
.expo-media .td-run-media {position:absolute;inset:0;overflow:hidden;background:#17241d}
.expo-media .td-run-picture {position:absolute;inset:0;width:100%;height:100%;object-fit:contain;background:#17241d}
.expo-media .td-run-credit {position:absolute;bottom:0;left:0;right:0;background:#f5faeced;color:#183d29;padding:4px 8px;text-align:right;font:16px/1.2 Arial,sans-serif}
`;
// Match the museum: CSS has downward-positive Y and pixel-based translations.
const cssMatrix = matrix => matrix.elements.map((value, index) => {
  const row = index % 4, column = Math.floor(index / 4);
  return value * (row === 1 ? -1 : 1) * (column === 1 ? -1 : 1) * (column === 3 && row < 3 ? UNIT : 1);
}).join(',');

/** Display-only panes share the museum's source consent, cache leases, motion cap and credit.
 *  Uses in-scene GPU DataArrayTexture meshes (native Z-buffer occlusion, zero CSS3D churn) for
 *  CORS-clean local/desktop media, falling back to CSS3D DOM panes only for remote tainted URLs. */
export function createExpoMedia(ctx, root, camera, dome, { lite = false, renderer = null } = {}) {
  const doc = root.ownerDocument;
  const pictures = ctx.pictures;
  const canAtlas = !!(typeof THREE.DataArrayTexture === 'function' && THREE.GLSL3
    && (!renderer || !renderer.capabilities || renderer.capabilities.isWebGL2));
  let swRender = false;
  if (canAtlas && renderer?.getContext) {
    try {
      const gl = renderer.getContext();
      const dbg = gl?.getExtension?.('WEBGL_debug_renderer_info');
      if (dbg) swRender = isSoftwareGpu(gl.getParameter(dbg.UNMASKED_RENDERER_WEBGL));
    } catch { /* ignore */ }
  }

  let disposed = false, held = false, mode = 'idle', lastSource = '';
  let atlas = null, atlasMeshes = [], atlasGeom = null, atlasLeases = [], atlasLoading = false;
  const sharedTime = { value: 0 }, sharedStill = { value: 0 }, sharedTilePx = { value: 256 };
  let lastDrawMs = 0;

  // Lazy CSS3D DOM fallback (only constructed if remote CORS-tainted media requires DOM rendering)
  let domFallback = null;
  function ensureDomFallback() {
    if (domFallback) return domFallback;
    const media = createMedia(ctx, { lite });
    const viewport = doc.createElement('div'), view = doc.createElement('div');
    viewport.className = 'expo-media'; view.className = 'expo-media-camera'; viewport.append(view);
    root.insertBefore(viewport, root.children[1] || null); ctx.css(CSS);
    const point = new THREE.Vector3(), normal = new THREE.Vector3(), toEye = new THREE.Vector3();
    const matrix = new THREE.Matrix4(), offset = new THREE.Matrix4(), eye = new THREE.Vector3();
    const reverse = new THREE.Matrix4().makeRotationY(Math.PI);
    let mediaState = '';
    const pauseMedia = on => {
      const state = `${!!on}:${!!ctx.gentle}:${!!ctx.reduced}`;
      if (state !== mediaState) { mediaState = state; media.pause(on); }
    };
    const slots = dome.picturePanes.map((pane, i) => {
      const node = doc.createElement('div'); node.className = 'expo-media-face'; node.hidden = true;
      if (pane.round) {
        node.style.borderRadius = '50%';
        node.style.maskImage = 'radial-gradient(ellipse at 46% 47%, #000 17%, #000c 51%, transparent 72%)';
      }
      node.dataset.expoPicture = String(i); node.style.width = `${pane.width * UNIT}px`;
      node.style.height = `${pane.height * UNIT}px`; view.append(node);
      return { pane, node, unmount: null };
    });
    const visible = object => {
      for (let item = object; item; item = item.parent) if (!item.visible) return false;
      return true;
    };
    function projectedBounds(mesh) {
      const geometry = mesh.geometry; if (!geometry.boundingBox) geometry.computeBoundingBox();
      const box = geometry.boundingBox;
      const result = { left: Infinity, top: Infinity, right: -Infinity, bottom: -Infinity, near: Infinity };
      for (let i = 0; i < 8; i++) {
        point.set(i & 1 ? box.max.x : box.min.x, i & 2 ? box.max.y : box.min.y, i & 4 ? box.max.z : box.min.z);
        point.applyMatrix4(mesh.matrixWorld).applyMatrix4(camera.matrixWorldInverse);
        if (point.z > -camera.near) return null;
        result.near = Math.min(result.near, -point.z); point.applyMatrix4(camera.projectionMatrix);
        result.left = Math.min(result.left, point.x); result.right = Math.max(result.right, point.x);
        result.top = Math.min(result.top, point.y); result.bottom = Math.max(result.bottom, point.y);
      }
      return result;
    }
    function hide(slot, release = false) {
      if (!slot.node.hidden) slot.node.hidden = true;
      if (release) { slot.unmount?.(); slot.unmount = null; }
    }
    domFallback = {
      draw() {
        const active = dome.inside && dome.depth > 0.75;
        if (!active) {
          if (!viewport.hidden) { viewport.hidden = true; slots.forEach(slot => hide(slot, true)); }
          pauseMedia(true); return;
        }
        if (viewport.hidden) viewport.hidden = false;
        camera.updateMatrixWorld(true); eye.setFromMatrixPosition(camera.matrixWorld);
        const focal = root.clientHeight * 0.5 * camera.projectionMatrix.elements[5];
        viewport.style.perspective = `${focal}px`;
        view.style.transform = `translateZ(${focal}px) matrix3d(${cssMatrix(camera.matrixWorldInverse)})`;
        const blockers = dome.mediaOccluders.filter(({ mesh }) => visible(mesh) && mesh.material.opacity > 0.05)
          .map(blocker => ({ ...blocker, bounds: projectedBounds(blocker.mesh) })).filter(blocker => blocker.bounds);
        for (const slot of slots) {
          const { pane, node } = slot;
          offset.makeTranslation(0, 0, pane.offset); matrix.copy(pane.object.matrixWorld).multiply(offset);
          point.setFromMatrixPosition(matrix); normal.set(0, 0, 1).transformDirection(matrix);
          toEye.copy(eye).sub(point);
          if (pane.twoSided && normal.dot(toEye) < 0) {
            matrix.copy(pane.object.matrixWorld).multiply(reverse).multiply(offset);
            normal.negate(); point.setFromMatrixPosition(matrix); toEye.copy(eye).sub(point);
          }
          if (pane.opacity < 0.01 || !visible(pane.object) || normal.dot(toEye) <= 0) { hide(slot); continue; }
          const bounds = { left: Infinity, top: Infinity, right: -Infinity, bottom: -Infinity, far: 0 };
          let inFront = true;
          for (let i = 0; i < 4; i++) {
            point.set((i & 1 ? 1 : -1) * pane.width / 2, (i & 2 ? 1 : -1) * pane.height / 2, 0);
            point.applyMatrix4(matrix).applyMatrix4(camera.matrixWorldInverse);
            if (point.z > -camera.near) { inFront = false; break; }
            bounds.far = Math.max(bounds.far, -point.z); point.applyMatrix4(camera.projectionMatrix);
            bounds.left = Math.min(bounds.left, point.x); bounds.right = Math.max(bounds.right, point.x);
            bounds.top = Math.min(bounds.top, point.y); bounds.bottom = Math.max(bounds.bottom, point.y);
          }
          const occluded = blockers.some(({ owner, bounds: b }) => owner !== pane.object && b.near < bounds.far - 0.02 &&
            b.left < bounds.right && b.right > bounds.left && b.top < bounds.bottom && b.bottom > bounds.top);
          if (!inFront || occluded || bounds.right < -1 || bounds.left > 1 || bounds.bottom < -1 || bounds.top > 1) { hide(slot); continue; }
          if (node.hidden) node.hidden = false;
          node.style.opacity = String(pane.opacity);
          node.style.transform = `matrix3d(${cssMatrix(matrix)}) translate(-50%,-50%)`;
          if (!slot.unmount) slot.unmount = media.mount(node, { id: `expo-picture-${node.dataset.expoPicture}`, kind: 'run-picture' });
        }
        pauseMedia(held || ctx.paused || doc.hidden || !slots.some(slot => !slot.node.hidden));
      },
      pause(on) { pauseMedia(on || ctx.paused || doc.hidden || !dome.inside || !slots.some(slot => !slot.node.hidden)); },
      dispose() { slots.forEach(slot => hide(slot, true)); media.dispose(); viewport.remove(); },
    };
    return domFallback;
  }

  function isCorsClean(url) {
    if (typeof url !== 'string' || !url || needsDomMedia(url)) return false;
    try {
      const u = new URL(url, doc.baseURI || globalThis.location?.href);
      return u.protocol === 'blob:' || u.protocol === 'data:'
        || u.origin === new URL(doc.baseURI || globalThis.location?.href).origin
        || (u.protocol === 'https:' && u.host === 'ccp.assets');
    } catch { return false; }
  }

  function clearAtlasMeshes() {
    for (const item of atlasMeshes) {
      for (const m of item.meshes) { m.removeFromParent(); m.material.dispose(); }
    }
    atlasMeshes = [];
    for (const lease of atlasLeases) { try { lease?.release?.(); } catch { /* ignore */ } }
    atlasLeases = [];
  }

  function buildAtlasMeshes() {
    if (atlasMeshes.length || !atlas) return;
    if (!atlasGeom) atlasGeom = new THREE.PlaneGeometry(1, 1);
    atlasMeshes = dome.picturePanes.map((pane, i) => {
      const mat = new THREE.ShaderMaterial({
        glslVersion: THREE.GLSL3,
        vertexShader: ATLAS_VERT,
        fragmentShader: ATLAS_FRAG,
        transparent: true,
        depthWrite: !pane.round,
        side: pane.round ? THREE.FrontSide : THREE.FrontSide,
        uniforms: {
          uAtlas: { value: atlas.texture },
          uTime: sharedTime,
          uStill: sharedStill,
          uTilePx: sharedTilePx,
          uMeta: { value: new THREE.Vector4(0, 1, 1, 0) },
          uAspect: { value: 1 },
          uPaneAspect: { value: pane.width / Math.max(pane.height, 0.01) },
          uOpacity: { value: 0 },
          uRound: { value: pane.round ? 1 : 0 },
        },
      });
      const front = new THREE.Mesh(atlasGeom, mat);
      front.scale.set(pane.width, pane.height, 1);
      front.position.set(0, 0, pane.offset);
      front.visible = false;
      if (pane.round) front.renderOrder = 1;
      pane.object.add(front);
      const meshes = [front];
      if (pane.twoSided) {
        const back = new THREE.Mesh(atlasGeom, mat);
        back.scale.set(pane.width, pane.height, 1);
        back.position.set(0, 0, -pane.offset);
        back.rotation.y = Math.PI;
        back.visible = false;
        pane.object.add(back);
        meshes.push(back);
      }
      return { pane, mat, meshes, slotIndex: i };
    });
  }

  async function seedAtlas() {
    if (atlasLoading || disposed || !pictures || pictures.source === 'none') return;
    atlasLoading = true;
    const srcTag = pictures.source;
    lastSource = srcTag;
    try {
      const entries = [];
      const seen = new Set();
      let sawRemoteOnly = false;
      const want = Math.max(dome.picturePanes.length, 10);
      for (let i = 0; i < want * 2 && entries.length < want && !disposed; i++) {
        let row = await pictures.next?.({ kind: 'mixed', allowScrolller: true });
        if (!row) row = pictures.dealStill?.({ group: 'documentary', allowScrolller: true });
        if (!row?.url) break;
        let url = row.url;
        let lease = null;
        if (typeof pictures.acquire === 'function') {
          try { lease = await pictures.acquire(row); } catch { lease = null; }
          if (lease?.url) url = lease.url;
        }
        if (disposed) { lease?.release?.(); return; }
        if (!isCorsClean(url)) {
          sawRemoteOnly = true;
          lease?.release?.();
          continue;
        }
        if (seen.has(url)) { lease?.release?.(); continue; }
        seen.add(url);
        if (lease) atlasLeases.push(lease);
        // The lease of a cached Scrolller row is a blob: URL, so the row's own credit travels with the entry and
        // the atlas bakes "via Scrolller" into the layer (the DOM panes drew it as td-run-credit).
        entries.push({ url, kind: row.kind === 'clip' ? 'video' : 'image', credit: row.credit || '' });
      }
      if (disposed || pictures.source !== srcTag) return;
      if (!entries.length) {
        if (sawRemoteOnly) { mode = 'dom'; ensureDomFallback(); }
        return;
      }
      if (!atlas) {
        atlas = createMediaAtlas({
          tier: lite ? 'mid' : 'high',
          swRender,
          atlasRoute: MEDIA_ATLAS_ROUTE,
          minInitialReady: 1,
          turnS: 18,
        });
        sharedTilePx.value = atlas.tilePx;
      }
      const res = await atlas.setSources(entries);
      if (disposed) return;
      if (res && res.ready > 0) {
        buildAtlasMeshes();
        mode = 'atlas';
      } else if (sawRemoteOnly) {
        mode = 'dom';
        ensureDomFallback();
      }
    } finally {
      atlasLoading = false;
    }
  }

  function draw() {
    if (disposed) return;
    const active = dome.inside && dome.depth > 0.75;
    if (!pictures || pictures.source === 'none') {
      if (mode === 'atlas') { for (const item of atlasMeshes) for (const m of item.meshes) m.visible = false; }
      else if (domFallback) domFallback.draw();
      return;
    }
    if (canAtlas && (mode === 'idle' || pictures.source !== lastSource) && active) {
      void seedAtlas();
    } else if (!canAtlas && mode === 'idle' && active) {
      mode = 'dom';
      ensureDomFallback();
    }
    if (mode === 'dom' && domFallback) {
      domFallback.draw();
      return;
    }
    if (mode !== 'atlas' || !atlas || !atlas.ready) return;
    const now = performance.now();
    const dt = lastDrawMs ? Math.min(0.1, (now - lastDrawMs) / 1000) : 0;
    lastDrawMs = now;
    const isStill = held || ctx.paused || ctx.gentle || ctx.reduced || doc.hidden;
    sharedStill.value = isStill ? 1 : 0;
    if (active && !isStill) sharedTime.value += dt;
    if (active) atlas.update(dt);
    for (const item of atlasMeshes) {
      const show = active && item.pane.opacity >= 0.01 && item.pane.object.visible;
      if (show) {
        const b = atlas.slotBinding(item.slotIndex);
        item.mat.uniforms.uMeta.value.set(b.layer, b.cols, b.frames, b.fps);
        item.mat.uniforms.uAspect.value = b.aspect || 1;
        item.mat.uniforms.uOpacity.value = item.pane.opacity;
      }
      for (const m of item.meshes) m.visible = show;
    }
  }

  return {
    draw,
    pause(on) {
      held = !!on;
      sharedStill.value = (held || ctx.paused || ctx.gentle || ctx.reduced || doc.hidden) ? 1 : 0;
      if (domFallback) domFallback.pause(held);
    },
    dispose() {
      if (disposed) return;
      disposed = true;
      clearAtlasMeshes();
      if (atlasGeom) { atlasGeom.dispose(); atlasGeom = null; }
      if (atlas) { atlas.dispose(); atlas = null; }
      if (domFallback) { domFallback.dispose(); domFallback = null; }
    },
  };
}
