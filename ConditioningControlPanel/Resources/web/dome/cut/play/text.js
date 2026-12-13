/* ============================================================================
 * dome/cut/play/text.js - the points that rise from a hit and the small
 * PERFECT beside them (round 4), in ONE draw.
 *
 * The headset draws only the canvas, so every word is in the scene. The few
 * tokens the game says (the digits, '+', 'x' and PERFECT) are drawn
 * once into one atlas with the kit's own text drawing (dtrh/engine/xr/ui/draw.js
 * drawText: the HUD's shadow, an optional glow), at the kit's texel density, and
 * each glyph on screen is an instance of one quad that turns to face the eye.
 * A string is laid out glyph by glyph from the widths measured when the atlas
 * was drawn. White in the atlas, tinted per glyph, so one atlas serves every
 * colour. Nothing allocates per frame.
 * ==========================================================================*/

import { drawText } from '../../../dtrh/engine/xr/ui/draw.js';

// pass 20 (BUFF): the Rush's buff names, shown small at the hand as a Rush begins (play/buffFx.js drawName)
export const TOKENS = Object.freeze(['0', '1', '2', '3', '4', '5', '6', '7', '8', '9', '+', 'x', 'PERFECT', 'Chain', 'Pierce', 'Stream']);
const ATLAS_W = 1024, ROW_H = 128, PX = 84;

const VERT = /* glsl */`
attribute vec3 aPos;
attribute vec4 aCell;
attribute vec2 aSize;
attribute vec4 aCol;
uniform vec3 uEye;
varying vec2 vUv;
varying vec4 vCol;
void main() {
  vec3 d = normalize(uEye - aPos);
  vec3 r = normalize(cross(vec3(0.0, 1.0, 0.0), d));
  vec3 u = cross(d, r);
  vec3 p = aPos + r * (position.x * aSize.x) + u * (position.y * aSize.y);
  vUv = aCell.xy + (position.xy + 0.5) * aCell.zw;
  vCol = aCol;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(p, 1.0);
}`;
const FRAG = /* glsl */`
uniform sampler2D uAtlas;
varying vec2 vUv;
varying vec4 vCol;
void main() {
  vec4 t = texture2D(uAtlas, vUv);
  float a = t.a * vCol.a;
  if (a < 0.004) discard;
  gl_FragColor = vec4(t.rgb * vCol.rgb, a);
  #include <colorspace_fragment>
}`;

function canvasOf(w, h) {
  if (typeof document !== 'undefined' && document.createElement) { const c = document.createElement('canvas'); c.width = w; c.height = h; return c; }
  return new OffscreenCanvas(w, h);
}

export function createText({ THREE, cap = 160, renderOrder = 42 }) {
  // ---- the atlas: each token once, white, with the kit's shadow
  const canvas = canvasOf(ATLAS_W, ROW_H * 3);
  const g = canvas.getContext('2d');
  const cells = {};
  let x = 0, row = 0;
  for (const t of TOKENS) {
    g.font = `800 ${PX}px system-ui, "Segoe UI", sans-serif`;
    const w = Math.ceil(g.measureText(t).width) + 24;
    if (x + w > ATLAS_W) { x = 0; row++; }
    drawText(g, t, x + w / 2, row * ROW_H + ROW_H / 2, { px: PX, weight: 800, color: '#ffffff', align: 'center',
      glow: 'rgba(255, 255, 255, 0.55)', glowBlur: PX * 0.22, shadow: 'rgba(20, 0, 20, 0.9)' });
    // uv rect (flipY on: v grows upward), and the glyph's advance as a share of its height
    cells[t] = { u: x / ATLAS_W, v: 1 - (row + 1) * ROW_H / canvas.height, du: w / ATLAS_W, dv: ROW_H / canvas.height, aspect: w / ROW_H,
      adv: (w - 24 + PX * 0.06) / ROW_H };
    x += w;
  }
  const tex = new THREE.CanvasTexture(canvas);
  if ('colorSpace' in tex && THREE.SRGBColorSpace) tex.colorSpace = THREE.SRGBColorSpace;
  tex.needsUpdate = true;

  const quad = new THREE.PlaneGeometry(1, 1);
  const geo = new THREE.InstancedBufferGeometry();
  geo.setIndex(quad.index);
  geo.setAttribute('position', quad.getAttribute('position'));
  const inst = (k) => new THREE.InstancedBufferAttribute(new Float32Array(cap * k), k).setUsage(THREE.DynamicDrawUsage);
  const aPos = inst(3), aCell = inst(4), aSize = inst(2), aCol = inst(4);
  geo.setAttribute('aPos', aPos); geo.setAttribute('aCell', aCell); geo.setAttribute('aSize', aSize); geo.setAttribute('aCol', aCol);
  geo.instanceCount = 0;
  const U = { uAtlas: { value: tex }, uEye: { value: new THREE.Vector3() } };
  const mat = new THREE.ShaderMaterial({ uniforms: U, vertexShader: VERT, fragmentShader: FRAG, transparent: true, depthTest: false, depthWrite: false });
  mat.toneMapped = false;
  const mesh = new THREE.Mesh(geo, mat);
  mesh.name = 'cut-text';
  mesh.frustumCulled = false;
  mesh.renderOrder = renderOrder;
  mesh.visible = false;
  let n = 0;
  const digits = new Array(12);
  const rev = new Array(10);
  const DIGITS = TOKENS.slice(0, 10);

  function begin(eye) { n = 0; U.uEye.value.copy(eye); }
  function glyph(t, px, py, pz, h, r, gg, b, a) {
    const c = cells[t];
    if (!c || n >= cap || !(a > 0.004)) return;
    aPos.setXYZ(n, px, py, pz);
    aCell.setXYZW(n, c.u, c.v, c.du, c.dv);
    aSize.setXY(n, c.aspect * h, h);
    aCol.setXYZW(n, r, gg, b, a);
    n++;
  }
  /** The width of a run of tokens at height h (metres). */
  function widthOf(tokens, count, h) { let w = 0; for (let i = 0; i < count; i++) w += (cells[tokens[i]] ? cells[tokens[i]].adv : 0.5) * h; return w; }
  /**
   * A line of tokens centred (align 0), left-aligned (1) or right-aligned (-1) at (px, py, pz), its baseline sideways
   * along the unit vector (sx, sy, sz) (the line's right in the field), height h, colour 0..1.
   */
  function line(tokens, count, px, py, pz, sx, sy, sz, h, r, gg, b, a, align = 0) {
    const W = widthOf(tokens, count, h);
    let o = align === 0 ? -W / 2 : align > 0 ? 0 : -W;
    for (let i = 0; i < count; i++) {
      const c = cells[tokens[i]];
      const adv = (c ? c.adv : 0.5) * h;
      const m = o + adv / 2;
      glyph(tokens[i], px + sx * m, py + sy * m, pz + sz * m, h, r, gg, b, a);
      o += adv;
    }
    return W;
  }
  /** Tokens for a whole number with an optional prefix token ('+' or 'x'); answers how many were written to out. */
  function numberTokens(value, prefix, out = digits) {
    let v = Math.max(0, Math.floor(value)), k = 0, m = 0;
    do { rev[m++] = DIGITS[v % 10]; v = Math.floor(v / 10); } while (v > 0 && m < 10);
    if (prefix) out[k++] = prefix;
    for (let i = m - 1; i >= 0; i--) out[k++] = rev[i];
    return k;
  }
  function end() {
    geo.instanceCount = n;
    mesh.visible = n > 0;
    if (n) { aPos.needsUpdate = true; aCell.needsUpdate = true; aSize.needsUpdate = true; aCol.needsUpdate = true; }
    return n;
  }
  return {
    mesh, begin, glyph, line, numberTokens, widthOf, end, cells,
    get count() { return n; },
    dispose() { if (mesh.parent) mesh.parent.remove(mesh); geo.dispose(); quad.dispose(); mat.dispose(); tex.dispose(); },
  };
}
