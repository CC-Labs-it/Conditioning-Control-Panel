/* ============================================================================
 * engine/xr/field/fxPool.js - the fixed pools behind the headset's field
 * effects (VR wave 7, effects with depth). Pure, no THREE, no DOM; nothing is
 * allocated after creation.
 *
 * createParticlePool(cap): every free-flying mote of the field (the sparks a
 * bolt throws, the sparks of a pop, the emote rain, residue crackle) is one
 * record of ONE pool of fixed size. When it is full the oldest gives way, so
 * the pool can never grow, whatever the field does.
 *
 * createTagger(cap): the field hands some effects over as plain px lists it
 * keeps growing at the end and trimming anywhere (the Wand's ink, the vibe
 * trail, rabbit sparkles). The headset needs a depth for each point, fixed at
 * the moment it appeared (where the ray or the rabbit was then), so a point
 * never jumps in depth later. The tagger walks the list against what it saw
 * last frame (same object, same order) and keeps each point's depth and a
 * small 3D jitter in two preallocated banks.
 * ==========================================================================*/

/** A particle's alpha over its life u (0..1): 0 = quick rise then a long fall, 1 = a soft sine swell. */
export function envelope(kind, u) {
  if (u <= 0 || u >= 1) return 0;
  if (kind === 1) return Math.sin(Math.PI * Math.min(1, u * 1.4));
  return u < 0.12 ? u / 0.12 : (1 - u) * (1 - u) / (0.88 * 0.88);
}

export function createParticlePool(cap) {
  const parts = [];
  for (let i = 0; i < cap; i++) {
    parts.push({ live: false, born: 0, age: 0, life: 1, x: 0, y: 0, z: 0, vx: 0, vy: 0, vz: 0, g: 0, drag: 0,
      size: 0.01, cr: 255, cg: 255, cb: 255, a: 0.5, env: 0, layer: 0 });
  }
  let seq = 0, spawned = 0;

  /** A record to fill (a free one, else the oldest), already marked live and newest. */
  function take() {
    let best = null;
    for (let i = 0; i < cap; i++) {
      const p = parts[i];
      if (!p.live) { best = p; break; }
      if (!best || p.born < best.born) best = p;
    }
    best.live = true; best.born = ++seq; best.age = 0; best.g = 0; best.drag = 0; best.env = 0; best.layer = 0;
    spawned++;
    return best;
  }

  /** Move and age every live particle (gravity pulls -y, drag slows). */
  function step(dt) {
    for (let i = 0; i < cap; i++) {
      const p = parts[i];
      if (!p.live) continue;
      p.age += dt;
      if (p.age >= p.life) { p.live = false; continue; }
      if (p.drag > 0) { const k = Math.max(0, 1 - p.drag * dt); p.vx *= k; p.vy *= k; p.vz *= k; }
      p.vy -= p.g * dt;
      p.x += p.vx * dt; p.y += p.vy * dt; p.z += p.vz * dt;
    }
  }

  function clear() { for (let i = 0; i < cap; i++) parts[i].live = false; }

  return {
    parts, take, step, clear, cap,
    get live() { let n = 0; for (let i = 0; i < cap; i++) if (parts[i].live) n++; return n; },
    get spawned() { return spawned; },
  };
}

export function createTagger(cap) {
  const banks = [0, 1].map(() => ({
    ref: new Array(cap).fill(null), dep: new Float32Array(cap),
    jx: new Float32Array(cap), jy: new Float32Array(cap), jz: new Float32Array(cap), n: 0,
  }));
  let cur = 0, fresh = 0;

  /**
   * Line the tags up with `list` (the field's own array). A point seen before keeps its depth and jitter; a
   * new one asks depthFor(item) and draws its jitter with rand. Returns how many points are tagged (at most cap).
   * Read the tags with dep(i), jx(i), jy(i), jz(i) in list order.
   */
  function sync(list, depthFor, rand = Math.random) {
    const prev = banks[cur], next = banks[cur ^ 1];
    const n = Math.min(cap, list ? list.length : 0);
    let j = 0;
    fresh = 0;
    for (let i = 0; i < n; i++) {
      const it = list[i];
      let k = j;
      while (k < prev.n && prev.ref[k] !== it) k++;
      if (k < prev.n) {
        next.dep[i] = prev.dep[k]; next.jx[i] = prev.jx[k]; next.jy[i] = prev.jy[k]; next.jz[i] = prev.jz[k];
        j = k + 1;
      } else {
        next.dep[i] = depthFor(it);
        next.jx[i] = rand() * 2 - 1; next.jy[i] = rand() * 2 - 1; next.jz[i] = rand() * 2 - 1;
        fresh++;
      }
      next.ref[i] = it;
    }
    for (let i = n; i < next.n; i++) next.ref[i] = null;   // drop references the list no longer holds
    next.n = n;
    for (let i = 0; i < prev.n; i++) prev.ref[i] = null;
    prev.n = 0;
    cur ^= 1;
    return n;
  }

  return {
    sync,
    dep: (i) => banks[cur].dep[i], jx: (i) => banks[cur].jx[i], jy: (i) => banks[cur].jy[i], jz: (i) => banks[cur].jz[i],
    get n() { return banks[cur].n; },
    get fresh() { return fresh; },
    clear() { for (const b of banks) { b.ref.fill(null); b.n = 0; } },
  };
}
