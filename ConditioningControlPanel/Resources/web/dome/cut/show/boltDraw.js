/* ============================================================================
 * dome/cut/show/boltDraw.js - the lightning of show/bolt.js in ONE instanced
 * draw (lane BOLT, round 7). It replaces show/draw.js, which drew the old
 * motes, and keeps its calling shape (createSeamDraw, write(flow)) so
 * show/index.js swaps one import.
 *
 * Every segment of every live bolt is one instance of a small quad from its
 * near end to its far end on the sphere just inside the nearest tiles
 * (bolt.js SEAM_R), turned to face the eye across its own line: a thin hot
 * core and a soft neon glow, a round cap at the near end so the joints of a
 * jagged path meet without gaps or beads. The segments are written once, when
 * a bolt strikes (bolt.js), and only the written range is sent to the GPU
 * then; every frame after that only the clock moves. The shader times each
 * segment from it: dark until the strike's leader reaches it, a fast rise
 * (slower and lower at the dome's low motion), the flash decaying over a few
 * hundred milliseconds, one restroke flicker on a big strike (none at low
 * motion), and a faint ember that fades by the end of its life, after which
 * the instance is folded away outside the view and costs no fill.
 *
 * Colour: the room's neon gradient, cut.tone.a to cut.tone.b (through
 * bolt.js toneColours, crossed over as the tone changes), by each segment's
 * share and moving toward b as it ages; the colour is lifted to full
 * brightness with its hue kept (neon), and only the thin core goes toward
 * white while it flashes, so a strike never whitens the view.
 *
 * Additive, depth tested, never depth written, drawn after the dome's tiles
 * and its near steam and before the lights and the video's picture (the old
 * seams' renderOrder, -44.5). Nothing here allocates per frame.
 * ==========================================================================*/

export const SEAM_ORDER = -44.5;

const VERT = /* glsl */`
attribute vec4 iHead;     // far end xyz, half width (m)
attribute vec4 iTail;     // near end xyz, colour share
attribute vec4 iLook;     // leader time, brightness, decay (negative: restroke), life
uniform float uTime, uLow, uEmber, uWide;
varying vec2 vQ;
varying vec2 vLen;
varying float vEnv, vHue, vHot;
void main() {
  float a = uTime - iLook.x;
  float life = iLook.w;
  if (a < 0.0 || a >= life || iLook.y <= 0.0) {
    // not struck yet, or gone: fold the quad away outside the view (no fill at all)
    gl_Position = vec4(2.0, 2.0, 2.0, 1.0);
    vQ = vec2(0.0); vLen = vec2(0.0, 1.0); vEnv = 0.0; vHue = 0.0; vHot = 0.0;
    return;
  }
  float dec = max(0.01, abs(iLook.z));
  float up = smoothstep(0.0, mix(0.012, 0.07, uLow), a);
  float flash = exp(-a / dec) * mix(1.0, 0.65, uLow);
  float re = iLook.z < 0.0 ? (1.0 - uLow) * 0.45 * exp(-pow((a - 0.1) / 0.022, 2.0)) : 0.0;
  float ember = 0.13 * uEmber * exp(-a / (life * 0.4));   // pass 20 (lane ROOM): the ladder's seams glow longer
  float fin = 1.0 - smoothstep(life * 0.72, life, a);
  vEnv = iLook.y * up * (flash + re + ember) * fin;
  vHot = up * min(1.0, flash + re);
  vHue = clamp(iTail.w + 0.5 * a / life, 0.0, 1.0);

  vec4 h = modelViewMatrix * vec4(iHead.xyz, 1.0);
  vec4 t = modelViewMatrix * vec4(iTail.xyz, 1.0);
  vec3 along = h.xyz - t.xyz;
  float len = length(along);
  vec3 dirA = len > 1e-5 ? along / len : vec3(0.0, 1.0, 0.0);
  vec3 mid = mix(t.xyz, h.xyz, 0.5);
  vec3 across = normalize(cross(dirA, normalize(mid)) + vec3(1e-6, 0.0, 0.0));
  float w = iHead.w * uWide;   // pass 27 (lane CHAIN): wider while a Rush runs (show/rushFire.js seamBoost)
  // position.x 0 .. 1 from a half width behind the near end (its round cap) to the far end; position.y across
  vec3 p = mix(t.xyz - dirA * w, h.xyz, position.x) + across * position.y * w;
  vQ = vec2(position.x * (len + w) - w, position.y);
  vLen = vec2(len, w);
  gl_Position = projectionMatrix * vec4(p, 1.0);
}`;

const FRAG = /* glsl */`
uniform vec3 uA, uB;
uniform float uGain;
uniform float uInk;
varying vec2 vQ;
varying vec2 vLen;
varying float vEnv, vHue, vHot;
void main() {
  float len = vLen.x, w = max(vLen.y, 1e-5);
  // distance from the segment's line in half widths: a round cap behind the near end, the far end left open
  // (the next segment's cap covers that joint)
  float dx = vQ.x < 0.0 ? -vQ.x / w : 0.0;
  float d2 = dx * dx + vQ.y * vQ.y;
  float core = exp(-d2 * 26.0);
  float glow = exp(-d2 * 4.0) * 0.38;
  float e = vEnv * uGain;
  float lit = (core * 0.9 + glow) * e;
  if (lit < 0.003) discard;
  vec3 col = mix(uA, uB, vHue);
  col = col / max(max(col.r, col.g), max(col.b, 1e-3));     // neon: full brightness, the hue kept
  vec3 c = col * lit + vec3(core * 0.3 * vHot * e);          // only the thin core goes toward white, while it flashes
  gl_FragColor = vec4(c, 1.0);
  #include <colorspace_fragment>
  // pass 27 (lane CHAIN): the share of what is behind that the bolt covers (0 at rest: light only, as it always was)
  gl_FragColor.a = uInk * clamp(e, 0.0, 1.0) * pow(max(0.0, 1.0 - d2), 2.0);
}`;

/**
 * createSeamDraw({ THREE, parent, centreY, tone, max }) -> { mesh, uniforms, write(flow), stats(), dispose() }.
 * The bolts' colours come from the flow (bolt.js, which reads cut.tone); `tone` (shell.tone) is only the
 * fallback for a flow without one. centreY is unused (the flow places the segments) and kept for the old shape.
 */
export function createSeamDraw({ THREE, parent, tone = null, max = 480 }) {
  const quad = new THREE.InstancedBufferGeometry();
  quad.setAttribute('position', new THREE.Float32BufferAttribute([0, -1, 0, 1, -1, 0, 1, 1, 0, 0, 1, 0], 3));
  quad.setIndex([0, 1, 2, 0, 2, 3]);
  quad.instanceCount = 0;
  const U = {
    uA: { value: new THREE.Color(1, 0.41, 0.71) },
    uB: { value: new THREE.Color(0.62, 0.36, 1) },
    uTime: { value: 0 }, uLow: { value: 0 }, uGain: { value: 1 }, uEmber: { value: 1 }, uWide: { value: 1 }, uInk: { value: 0 },
  };
  if (tone && tone.accent && tone.accent.isColor) U.uA.value.copy(tone.accent);
  const mat = new THREE.ShaderMaterial({
    uniforms: U, vertexShader: VERT, fragmentShader: FRAG, transparent: true, depthWrite: false, depthTest: true,
    blending: THREE.CustomBlending, blendSrc: THREE.OneFactor, blendDst: THREE.OneMinusSrcAlphaFactor, side: THREE.DoubleSide,   // alpha 0 = light only
  });
  mat.toneMapped = false;
  const mesh = new THREE.Mesh(quad, mat);
  mesh.name = 'cut-seams';
  mesh.frustumCulled = false;
  mesh.renderOrder = SEAM_ORDER;
  mesh.visible = false;
  parent.add(mesh);

  let bound = null, attrs = null, peak = 0, uploads = 0;
  function bind(flow) {
    // once: the flow's own typed arrays become the instance attributes (no copy, no allocation after this)
    const A = flow.arrays;
    attrs = [new THREE.InstancedBufferAttribute(A.head, 4), new THREE.InstancedBufferAttribute(A.tail, 4), new THREE.InstancedBufferAttribute(A.look, 4)];
    for (const a of attrs) a.setUsage(THREE.DynamicDrawUsage);
    quad.setAttribute('iHead', attrs[0]); quad.setAttribute('iTail', attrs[1]); quad.setAttribute('iLook', attrs[2]);
    bound = flow;
  }

  /** The frame's clock, colours and motion, and the segments a strike wrote since the last frame. */
  function write(flow) {
    if (bound !== flow) bind(flow);
    const d = flow.dirty;
    if (d.hi > d.lo) {
      for (let k = 0; k < 3; k++) {
        const a = attrs[k];
        if (a.clearUpdateRanges) { a.clearUpdateRanges(); a.addUpdateRange(d.lo * 4, (d.hi - d.lo) * 4); }
        a.needsUpdate = true;
      }
      uploads++;
      d.lo = flow.max; d.hi = 0;
    }
    const used = flow.used;
    quad.instanceCount = used;
    if (used > peak) peak = used;
    U.uTime.value = flow.now;
    const c = flow.colours;
    if (c && c.ready) { U.uA.value.setRGB(c.a.r, c.a.g, c.a.b); U.uB.value.setRGB(c.b.r, c.b.g, c.b.b); }
    const mk = flow.motionK ? flow.motionK() : 1;
    U.uLow.value = Math.max(0, Math.min(1, (1 - mk) / 0.5));
    mesh.visible = used > 0 && flow.lit;
    return used;
  }
  return {
    mesh, uniforms: U, write,
    stats: () => ({ instances: quad.instanceCount, peak, visible: mesh.visible, triangles: quad.instanceCount * 2, uploads, draws: mesh.visible ? 1 : 0 }),
    dispose() { if (mesh.parent) mesh.parent.remove(mesh); quad.dispose(); mat.dispose(); },
  };
}
