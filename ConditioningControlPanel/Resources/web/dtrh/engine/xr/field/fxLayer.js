/* ============================================================================
 * engine/xr/field/fxLayer.js - the field's soft effects on the play shell.
 *
 * On the flat page two layers carry the field's effects: fieldFx.js paints a
 * full-screen 2D canvas (lightning, the Wand's ink, the Bound's threads,
 * Aftermath residue, the vibe trail, rabbit sparkles, biome light pools and
 * ambient weather) and chaosField.js drops DOM bursts, shock rings, hold
 * rings, ripples and the emote rain. In the headset all of them are drawn
 * into ONE small canvas laid on the same shell patch the bubbles use (a grid
 * mesh, additive like the flat 'lighter' and 'screen' blends), fed by the
 * same data: fieldFx's own buffers through its peek() seam and chaosField's
 * effect calls through the port's listen() seam.
 *
 * Calm versions, by the trance rules: no white-hot burst core, no strike
 * flashes, no bolt that re-jitters (a bolt keeps the first shape it had), no
 * random glints; bursts bloom and fade a little slower than on the flat page.
 * The canvas is small (the effects are soft glows, which survive a low
 * resolution) and is uploaded at most maxHz times a second and only while
 * something shows; when the field goes quiet it is cleared once and hidden.
 * Text does not go here (it would blur): see floatText.js.
 * ==========================================================================*/

import { pxToLocal } from './shell.js';

const BURST_CAP = 24, RING_CAP = 24, MOTE_CAP = 36;
const BURST_S = 0.5, SHOCK_S = 0.6;
const DOT = 64;

// burst colours, chaosField burstColor()
function burstRgb(kind) {
  if (kind === 'live') return [138, 255, 170];
  if (kind === 'golden' || kind === 'droplet' || kind === 'heart' || kind === 'prism') return [255, 226, 122];
  return [255, 159, 214];
}
// the variant pop rings (feel-field.css --cf-var-col)
const VAR_RING = { golden: [255, 215, 110, 0.8], heart: [255, 170, 150, 0.75], darter: [255, 200, 240, 0.7],
  tease: [255, 140, 165, 0.6], prism: [190, 225, 255, 0.75] };
// the emote rain's eight feelings, as the hues its CSS filters land on
const EMO_RGB = [[255, 214, 90], [110, 170, 255], [255, 96, 80], [100, 235, 240], [255, 120, 200], [170, 130, 255], [80, 130, 255], [255, 140, 175]];

function parseRgb(s) {
  if (!s) return null;
  const m = /rgba?\(([\d.]+)\s*,\s*([\d.]+)\s*,\s*([\d.]+)/.exec(s);
  if (m) return [+m[1], +m[2], +m[3]];
  const h = /^#([0-9a-f]{6})$/i.exec(s);
  if (h) { const n = parseInt(h[1], 16); return [(n >> 16) & 255, (n >> 8) & 255, n & 255]; }
  return null;
}

function defaultCanvas(w, h) {
  if (typeof document !== 'undefined' && document.createElement) {
    const c = document.createElement('canvas');
    c.width = w; c.height = h;
    return c;
  }
  if (typeof OffscreenCanvas !== 'undefined') return new OffscreenCanvas(w, h);
  throw new Error('xr field: no canvas available');
}

const ease = (u) => 1 - (1 - u) * (1 - u);

export function createFxLayer({ THREE, createCanvas = defaultCanvas, texW = 768, maxHz = 30, radius, grid = [32, 20], renderOrder = 12 } = {}) {
  let canvas = null, ctx = null, texture = null, geometry = null, W = 0, H = 0, texH = 0, s = 1;
  const material = new THREE.MeshBasicMaterial({
    transparent: true, depthTest: false, depthWrite: false, blending: THREE.AdditiveBlending, toneMapped: false,
  });
  const mesh = new THREE.Mesh(new THREE.BufferGeometry(), material);
  mesh.name = 'xr-field-fx';
  mesh.renderOrder = renderOrder;
  mesh.frustumCulled = false;
  mesh.visible = false;

  const dots = new Map();
  function dotFor(r, g, b) {
    const key = (r << 16) | (g << 8) | b;
    let c = dots.get(key);
    if (c) return c;
    c = createCanvas(DOT, DOT);
    const g2 = c.getContext('2d');
    const gr = g2.createRadialGradient(DOT / 2, DOT / 2, 0, DOT / 2, DOT / 2, DOT / 2);
    gr.addColorStop(0, `rgba(${r},${g},${b},1)`);
    gr.addColorStop(0.32, `rgba(${r},${g},${b},0.62)`);
    gr.addColorStop(1, `rgba(${r},${g},${b},0)`);
    g2.fillStyle = gr;
    g2.fillRect(0, 0, DOT, DOT);
    dots.set(key, c);
    return c;
  }

  const bursts = [], rings = [], motes = [];
  const bolts0 = new WeakMap();   // a bolt keeps the first shape it showed (no re-jitter in a trance)
  let acc = 0, drawn = false, uploads = 0, wantClear = false;

  /** Size the layer to the field's px rectangle (call when the view size changes). */
  function resize(w, h) {
    if (w === W && h === H && canvas) return;
    W = Math.max(1, w); H = Math.max(1, h);
    const newH = Math.max(2, Math.round(texW * H / W));
    if (!canvas || newH !== texH) {
      texH = newH;
      if (texture) texture.dispose();
      canvas = createCanvas(texW, texH);
      ctx = canvas.getContext('2d');
      texture = new THREE.CanvasTexture(canvas);
      if ('colorSpace' in texture && THREE.SRGBColorSpace) texture.colorSpace = THREE.SRGBColorSpace;
      texture.generateMipmaps = false;
      if (THREE.LinearFilter != null) texture.minFilter = THREE.LinearFilter;
      material.map = texture;
      material.needsUpdate = true;
    }
    s = texW / W;
    // the grid patch: the same mapping the bubbles use
    const [nx, ny] = grid;
    const pos = new Float32Array((nx + 1) * (ny + 1) * 3), uv = new Float32Array((nx + 1) * (ny + 1) * 2);
    const idx = [];
    const p = {};
    for (let j = 0; j <= ny; j++) {
      for (let i = 0; i <= nx; i++) {
        const k = j * (nx + 1) + i;
        pxToLocal((i / nx) * W, (j / ny) * H, W, H, p, radius);
        pos[k * 3] = p.x; pos[k * 3 + 1] = p.y; pos[k * 3 + 2] = p.z;
        uv[k * 2] = i / nx; uv[k * 2 + 1] = 1 - j / ny;
        if (i < nx && j < ny) { const a = k, b = k + 1, c = k + nx + 1, d = c + 1; idx.push(a, c, b, b, c, d); }
      }
    }
    if (geometry) geometry.dispose();
    geometry = new THREE.BufferGeometry();
    geometry.setAttribute('position', new THREE.BufferAttribute(pos, 3));
    geometry.setAttribute('uv', new THREE.BufferAttribute(uv, 2));
    geometry.setIndex(idx);
    mesh.geometry = geometry;
    drawn = true; wantClear = true;
  }

  function push(list, cap, rec) {
    if (list.length >= cap) list.shift();
    list.push(rec);
  }

  // ---- what the field's effect calls become ----
  function burst(x, y, kind, size = 110, tint = null) {
    const col = burstRgb(kind);
    const sh = (kind !== 'live' && parseRgb(tint)) || col;
    const sc = kind === 'live' ? 1.3 : (kind === 'golden' || kind === 'droplet' || kind === 'heart' || kind === 'prism') ? 1.2 : 1;
    push(bursts, BURST_CAP, { x, y, size: size * sc, col: sh, age: 0, life: SHOCK_S });
    const vr = VAR_RING[kind];
    if (vr) push(rings, RING_CAP, { x, y, r0: size * 0.46, r1: size * 0.46 * 1.75, life: 0.38, age: 0, col: vr, a: vr[3], w: 2, peakAt: 0.36, from: 0.18 });
  }
  function holdRing(x, y, size, how, t) {
    const a = 0.25 + 0.45 * Math.max(0, Math.min(1, t || 0));
    if (how === 'defused') push(rings, RING_CAP, { x, y, r0: size / 2 * 1.45, r1: size / 2 * 0.62, life: 0.62, age: 0, col: [160, 232, 255], a, w: 2, peakAt: 0.3, from: 0 });
    else push(rings, RING_CAP, { x, y, r0: size / 2, r1: size / 2 * 1.7, life: 0.62, age: 0, col: [160, 232, 255], a, w: 2, peakAt: 0.14, from: 0 });
  }
  function ripple(x, y, r, lifeMs, sonar) {
    push(rings, RING_CAP, { x, y, r0: 5, r1: r, life: Math.max(0.1, (lifeMs || 520) / 1000), age: 0,
      col: sonar ? [235, 245, 255] : [122, 224, 255], a: sonar ? 0.55 : 0.7, w: sonar ? 2 : 3, peakAt: 0, from: 0 });
  }
  function emotes(x, y, count) {
    const n = Math.min(12, Math.max(0, count | 0));
    for (let i = 0; i < n; i++) {
      push(motes, MOTE_CAP, { x, y, dx: (Math.random() * 2 - 1) * 140, fall: 240 + Math.random() * 180,
        life: 0.9 + Math.random() * 0.7, age: 0, col: EMO_RGB[(Math.random() * EMO_RGB.length) | 0], r: 5 + Math.random() * 4 });
    }
  }

  function dot(x, y, r, a, c) {
    if (r <= 0.2 || a <= 0.003) return;
    ctx.globalAlpha = Math.min(1, a);
    ctx.drawImage(dotFor(c[0] | 0, c[1] | 0, c[2] | 0), (x - r) * s, (y - r) * s, r * 2 * s, r * 2 * s);
  }
  function ring(x, y, r, a, c, w) {
    if (r <= 0.5 || a <= 0.003) return;
    ctx.globalAlpha = Math.min(1, a);
    ctx.strokeStyle = `rgb(${c[0]},${c[1]},${c[2]})`;
    ctx.lineWidth = Math.max(1, w * s);
    ctx.beginPath(); ctx.arc(x * s, y * s, r * s, 0, Math.PI * 2); ctx.stroke();
    ctx.globalAlpha = Math.min(1, a * 0.35);
    ctx.lineWidth = Math.max(1, w * 3 * s);
    ctx.stroke();
  }
  function line(pts, w, c, a) {
    if (!pts || pts.length < 2 || a <= 0.003) return;
    ctx.globalAlpha = Math.min(1, a);
    ctx.strokeStyle = `rgb(${c[0]},${c[1]},${c[2]})`;
    ctx.lineWidth = Math.max(1, w * s);
    ctx.lineCap = 'round'; ctx.lineJoin = 'round';
    ctx.beginPath();
    ctx.moveTo(pts[0].x * s, pts[0].y * s);
    for (let i = 1; i < pts.length; i++) ctx.lineTo(pts[i].x * s, pts[i].y * s);
    ctx.stroke();
  }

  function age(list, dt) {
    for (let i = list.length - 1; i >= 0; i--) { list[i].age += dt; if (list[i].age >= (list[i].life || BURST_S)) list.splice(i, 1); }
  }

  function anyOwn() { return bursts.length || rings.length || motes.length; }
  function anyPeek(pk) {
    return !!pk && (pk.bolts.length || pk.residues.length || pk.trail.length || pk.sparkles.length
      || (pk.tethers && pk.tethers.length) || (pk.ink && pk.ink.length) || (pk.beams && pk.beams.length)
      || (pk.ambient && pk.ambient.parts && pk.ambient.parts.length));
  }

  function paint(pk, m) {
    ctx.setTransform(1, 0, 0, 1, 0, 0);
    ctx.globalCompositeOperation = 'source-over';
    ctx.globalAlpha = 1;
    ctx.clearRect(0, 0, texW, texH);
    ctx.globalCompositeOperation = 'lighter';
    if (pk) {
      if (pk.ambient && pk.ambient.parts) {
        const def = pk.ambient.def || {};
        for (const p of pk.ambient.parts) {
          let a = (def.alpha || 0.3) * 0.6;
          if (def.life) a *= Math.sin(Math.PI * Math.max(0, Math.min(1, p.life / (p.total || 1))));
          if (def.shape === 'ring') ring(p.x, p.y, p.size, a, p.col, 1);
          else dot(p.x, p.y, p.size * 2, a, p.col);
        }
      }
      for (const b of pk.beams || []) {
        const c = b.color || [255, 214, 150];
        dot(b.x, b.y, b.r * 1.35, 0.16, c); dot(b.x, b.y, b.r * 0.85, 0.24, c); ring(b.x, b.y, b.r, 0.18, c, 1.5);
      }
      for (const t of pk.tethers || []) {
        const col = t.fraying ? [255, 80, 80] : [200, 180, 255];
        const mx = (t.ax + t.bx) / 2, my = (t.ay + t.by) / 2 + 26;
        ctx.strokeStyle = `rgb(${col[0]},${col[1]},${col[2]})`; ctx.lineCap = 'round';
        ctx.beginPath(); ctx.moveTo(t.ax * s, t.ay * s); ctx.quadraticCurveTo(mx * s, my * s, t.bx * s, t.by * s);
        ctx.globalAlpha = 0.22; ctx.lineWidth = Math.max(1, (t.fraying ? 10 : 8) * s); ctx.stroke();
        ctx.globalAlpha = 0.7; ctx.lineWidth = Math.max(1, (t.fraying ? 3.5 : 2.6) * s); ctx.stroke();
      }
      const res = pk.pal && pk.pal.residue ? pk.pal.residue : [122, 224, 255];
      for (const z of pk.residues) {
        const a = 0.28 * (z.life / (z.total || 1));
        dot(z.x, z.y, z.r, a * 0.9, res); ring(z.x, z.y, z.r, a * 1.2, res, 2);
      }
      const bc = pk.pal && pk.pal.bolt ? pk.pal.bolt : [66, 220, 230], cc = pk.pal && pk.pal.boltCore ? pk.pal.boltCore : [191, 236, 255];
      for (const b of pk.bolts) {
        let pts = bolts0.get(b);
        if (!pts) { pts = b.pts.map((q) => ({ x: q.x, y: q.y })); bolts0.set(b, pts); }
        const t = b.life / (b.total || 1);
        const a = t > 0.4 ? 1 : t / 0.4;
        line(pts, 6.5, bc, 0.3 * a); line(pts, 1.8, cc, 0.6 * a);
        dot(b.ex, b.ey, 12, 0.25 * a, bc);
      }
      const vc = pk.pal && pk.pal.vibe ? pk.pal.vibe : [255, 176, 58], wc = pk.pal && pk.pal.vibeCore ? pk.pal.vibeCore : [255, 233, 160];
      for (const p of pk.trail) {
        const a = p.life / 0.45, rad = 10 * a + 3;
        dot(p.x, p.y, rad * 1.8, 0.22 * a, vc); dot(p.x, p.y, rad, 0.45 * a, vc); dot(p.x, p.y, rad * 0.5, 0.5 * a, wc);
      }
      const ic = pk.pal && pk.pal.ink ? pk.pal.ink : [255, 130, 225], kc = pk.pal && pk.pal.inkCore ? pk.pal.inkCore : [255, 226, 250];
      const clock = pk.clock || 0;
      const ink = pk.ink || [];
      for (let i = 0; i < ink.length; i++) {
        const p = ink[i];
        const a = Math.min(1, (p.lifeMs || 0) / 1400);
        if (a <= 0) continue;
        const sh = 0.8 + 0.2 * Math.sin(clock * 3 - i * 0.9);
        dot(p.x, p.y, 26, 0.1 * a, ic); dot(p.x, p.y, 13, 0.28 * a * sh, ic); dot(p.x, p.y, 6.5, 0.45 * a * sh, kc);
      }
      for (const sp of pk.sparkles) {
        const a = sp.life / 0.5;
        dot(sp.x, sp.y, 7 * a + 2, 0.3 * a, [255, 120, 220]); dot(sp.x, sp.y, 2.5 * a + 1, 0.55 * a, [255, 233, 160]);
      }
    }
    for (const b of bursts) {
      const u = Math.min(1, b.age / BURST_S);
      const r = (b.size * 0.95 / 2) * (m > 0 ? 0.35 + 0.85 * ease(u) : 0.8);
      dot(b.x, b.y, r, 0.4 * (1 - u) * (1 - u), b.col);
      if (m > 0) {
        const v = Math.min(1, b.age / SHOCK_S);
        ring(b.x, b.y, (b.size * 1.9 / 2) * ease(v), 0.28 * (1 - v), b.col, 2);
      }
    }
    for (const g of rings) {
      const u = Math.min(1, g.age / g.life);
      let a;
      if (u < g.from) a = 0;
      else if (g.peakAt > 0 && u < g.peakAt) a = g.a * (u - g.from) / Math.max(0.001, g.peakAt - g.from);
      else a = g.a * (1 - (u - Math.max(g.peakAt, g.from)) / Math.max(0.001, 1 - Math.max(g.peakAt, g.from)));
      const r = m > 0 ? g.r0 + (g.r1 - g.r0) * ease(u) : (g.r0 + g.r1) / 2;
      ring(g.x, g.y, r, a, g.col, g.w);
    }
    for (const e of motes) {
      const u = Math.min(1, e.age / e.life);
      const a = 0.18 * Math.sin(Math.PI * Math.min(1, u * 1.4));
      dot(e.x + e.dx * u, e.y + e.fall * u * u, e.r, a, e.col);
    }
    ctx.globalCompositeOperation = 'source-over';
    ctx.globalAlpha = 1;
  }

  /**
   * One frame: age the layer's own effects and, at most maxHz times a second and only while
   * something shows, repaint and upload. pk = fieldFx.peek() or null; m = motion scale.
   * Returns true when it uploaded this frame.
   */
  function frame(dt, pk, m = 1) {
    if (!canvas) return false;
    age(bursts, dt); age(rings, dt); age(motes, dt);
    const active = anyOwn() || anyPeek(pk);
    acc += dt;
    if (!active) {
      if (drawn || wantClear) {
        ctx.setTransform(1, 0, 0, 1, 0, 0);
        ctx.clearRect(0, 0, texW, texH);
        texture.needsUpdate = true; uploads++;
        drawn = false; wantClear = false;
      }
      mesh.visible = false;
      return false;
    }
    if (acc < 1 / maxHz && drawn) return false;
    acc = 0;
    paint(pk, m);
    texture.needsUpdate = true; uploads++;
    drawn = true; wantClear = false;
    mesh.visible = true;
    return true;
  }

  function clear() { bursts.length = 0; rings.length = 0; motes.length = 0; }

  return {
    mesh, resize, frame, burst, holdRing, ripple, emotes, clear,
    /** The field-wide dim (a detonation subtracts): scales the layer's light. */
    setLight(v) { material.color.setScalar(Math.max(0, Math.min(1, v))); },
    get uploads() { return uploads; },
    get counts() { return { bursts: bursts.length, rings: rings.length, motes: motes.length }; },
    get size() { return { w: texW, h: texH }; },
    dispose() {
      clear();
      if (texture) texture.dispose();
      if (geometry) geometry.dispose();
      mesh.geometry.dispose();
      material.dispose();
      dots.clear();
      texture = null; canvas = null; ctx = null;
    },
  };
}
