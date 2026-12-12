import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

/* The Hole gets a body (VR wave 9, lane P): engine/xr/world/ fills the bore in the headset with ribs (real opaque
 * rings every 8 m placed by the tube's own frame at depth), dust (about 1,500 motes round the head, wrapped along
 * the fall axis in the vertex shader) and the lure (a warm light at the vanishing point), wins budget back by hiding
 * the fx sparkles and shrinking the fog sprites, and shows the pop boost as dust streaks instead of rig speed.
 * Proven with the vendored three.js (scene graph and maths only, no renderer), the real tube layout, the real
 * director, fog and switches, and a fake session. Nothing here can say how any of it looks or feels in a headset. */

const here = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.join(here, '..', '..');
const threeUrl = pathToFileURL(path.join(here, '..', '..', 'vendor', 'three', 'three.module.min.js')).href;
registerHooks({
  resolve(spec, ctx, next) {
    if (spec === 'three') return next(threeUrl, ctx);
    if (spec.startsWith('/dtrh/')) return next(pathToFileURL(path.join(webRoot, spec)).href, ctx);
    return next(spec, ctx);
  },
});
const read = (rel) => fs.readFileSync(path.join(here, '..', rel), 'utf8');

const THREE = await import('three');
const SW = await import('../engine/xr/switches.js');
const { buildLoopLayout, RADIUS } = await import('../engine/tunnel.js');
const { createDirector } = await import('../engine/director.js');
const { createFog } = await import('../shared/fog.js');
const R = await import('../engine/xr/world/ribs.js');
const D = await import('../engine/xr/world/dust.js');
const L = await import('../engine/xr/world/lure.js');
const W = await import('../engine/xr/world/index.js');

// a seeded random so the layouts and seeds are the same every run
function seeded(s) { let x = s >>> 0; return () => { x = (x * 1664525 + 1013904223) >>> 0; return x / 4294967296; }; }

function tunnelUniforms() {
  return {
    uBg1: { value: new THREE.Color(0x2b1024) }, uLineColor: { value: new THREE.Color(0xff69b4) },
    uSpiralColor: { value: new THREE.Color(0xe56cc0) }, uFogColor: { value: new THREE.Color(0x220d1e) },
    uFogDensity: { value: 0.02 },
  };
}

function fakeXr() {
  const ls = { start: new Set(), end: new Set(), frame: new Set() };
  const rig = new THREE.Group();
  const head = new THREE.PerspectiveCamera(70, 1, 0.1, 400);
  rig.add(head);
  return {
    presenting: false, rig, head, speedScale: 2.5,
    on(ev, fn) { ls[ev].add(fn); return () => ls[ev].delete(fn); },
    emit(ev, a) { if (ev === 'start') this.presenting = true; if (ev === 'end') this.presenting = false; for (const f of [...ls[ev]]) f(a); },
    count: (ev) => ls[ev].size,
  };
}

function world(opts = {}) {
  const prev = Math.random;
  Math.random = seeded(7);
  const layout = buildLoopLayout();
  Math.random = prev;
  const xr = fakeXr();
  const scene = new THREE.Scene();
  scene.add(xr.rig);
  const tunnel = { material: { uniforms: tunnelUniforms() } };
  const calls = { sparkles: [], fog: [] };
  const fx = { setSparklesShown: (v) => calls.sparkles.push(v) };
  const fog = { setSizeScale: (...a) => calls.fog.push(a) };
  let depth = opts.depth || 100, vein = false, span = null;
  const nav = { getDepth: () => depth, getSpeed: () => 3.5, isInVein: () => vein };
  const junctions = { getBlockedSpan: () => span };
  const director = createDirector({ challenge: false, intensitySource: () => 0 });
  const w = W.mountWorld({ xr, scene, layout, tunnel, fog, fx, nav, director, junctions, renderer: null });
  return {
    w, xr, scene, layout, tunnel, fx, fog, calls, director, nav,
    setDepth: (d) => { depth = d; }, getDepth: () => depth,
    setVein: (v) => { vein = v; }, setSpan: (s) => { span = s; },
    run(seconds, ups = 8.75, dt = 1 / 30) { for (let t = 0; t < seconds; t += dt) { depth += ups * dt; xr.emit('frame', dt); } },
  };
}

// ---------------------------------------------------------------- ribs ----

test('rib slots cover the passed ribs and the ones ahead, and a rib keeps its slot while it is in range', () => {
  const sp = R.RIBS.spacing, n = R.RIBS.ahead + R.RIBS.behind;
  const ks = R.ribSlots(100.5);
  assert.equal(ks.length, n);
  assert.ok(ks[0] * sp <= 100.5 && ks[0] * sp > 100.5 - R.RIBS.behind * sp - 1e-9, 'the oldest is a passed rib');
  assert.ok(ks[n - 1] * sp > 100.5 + (R.RIBS.ahead - 1) * sp, 'the newest is far ahead');
  const slotsA = new Map(ks.map((k) => [k, R.slotOf(k, n)]));
  const ks2 = R.ribSlots(100.5 + sp);
  let fresh = 0;
  for (const k of ks2) {
    if (slotsA.has(k)) assert.equal(R.slotOf(k, n), slotsA.get(k));
    else fresh++;
  }
  assert.equal(fresh, 1, 'one spacing of travel recycles exactly one rib');
  // negative depth (nothing travels backwards, but the ring buffer must not break)
  for (const k of R.ribSlots(-30)) assert.ok(R.slotOf(k, n) >= 0 && R.slotOf(k, n) < n);
});

test('every rib is placed and oriented by the tube frame at its depth, also across the loop seam and after a rebase', () => {
  const t = world();
  t.xr.emit('start');
  const ribs = t.w.parts().ribs;
  assert.ok(ribs, 'ribs mounted');
  assert.equal(ribs.mesh.name, 'xr-ribs');
  assert.ok(ribs.mesh.isInstancedMesh && ribs.mesh.material.transparent !== true, 'one instanced opaque draw');
  const m = new THREE.Matrix4(), pos = new THREE.Vector3(), q = new THREE.Quaternion(), s = new THREE.Vector3();
  const z = new THREE.Vector3(), x = new THREE.Vector3(), y = new THREE.Vector3();
  const check = (depth) => {
    t.setDepth(depth);
    t.xr.emit('frame', 1 / 30);
    for (const k of R.ribSlots(depth)) {
      ribs.mesh.getMatrixAt(R.slotOf(k, ribs.count), m);
      m.decompose(pos, q, s);
      m.extractBasis(x, y, z);
      const f = t.layout.frameAtDepth(k * R.RIBS.spacing);
      assert.ok(pos.distanceTo(f.pos) < 1e-3, `rib ${k} sits on the spine at its depth`);
      assert.ok(z.angleTo(f.tangent) < 1e-3, `rib ${k} faces down the tube`);
      assert.ok(y.angleTo(f.normal) < 1e-3, `rib ${k} keeps the tube's up`);
    }
  };
  check(100);
  check(996);            // the loop seam is at 1000
  check(1004.5);
  check(2000 + 3.25);
  // a rebase mutates the layout in place: every rib must move onto the new spine
  const prev = Math.random; Math.random = seeded(99);
  const nl = buildLoopLayout(); Math.random = prev;
  Object.assign(t.layout, { spine: nl.spine, pointAt: nl.pointAt, frameAt: nl.frameAt, frameAtDepth: nl.frameAtDepth });
  check(2000 + 3.25);
  t.xr.emit('end');
  t.w.dispose();
});

test('a rib rises out of the wall and sinks into it again, never in one frame, and sinks in a vein dive or a junction chamber', () => {
  assert.equal(R.stepFade(0, 1, 1 / 90), 1 / 90 / R.RIBS.riseS);
  assert.ok(R.RIBS.riseS >= 0.3 && R.RIBS.sinkS >= 0.3, 'both ways at least 300 ms');
  assert.ok(R.stepFade(1, 0, 0.1) > 0.7, 'a tenth of a second sinks under a third of the way');
  const t = world({ depth: 100 });
  t.xr.emit('start');
  const ribs = t.w.parts().ribs;
  t.xr.emit('frame', 1 / 30);
  assert.ok([...ribs._fades].every((f) => f < 0.05), 'a fresh session starts with every rib in the wall');
  t.run(1.6, 0);
  assert.ok([...ribs._fades].every((f) => f > 0.99), 'risen after their rise time');
  t.setVein(true);
  t.xr.emit('frame', 1 / 30);
  assert.ok([...ribs._fades].every((f) => f > 0.9), 'one frame of a vein dive barely moves them');
  t.run(0.6, 0);
  assert.ok([...ribs._fades].every((f) => f === 0), 'sunk during the dive');
  t.setVein(false);
  t.setSpan({ lo: 130, hi: 170 });
  t.run(1.6, 0);
  const sp = R.RIBS.spacing;
  for (const k of R.ribSlots(t.getDepth())) {
    const f = ribs._fades[R.slotOf(k, ribs.count)];
    const inside = k * sp >= 130 && k * sp <= 170;
    assert.equal(f > 0.99, !inside, `rib at ${k * sp} m ${inside ? 'stays in the wall' : 'is risen'}`);
  }
  t.xr.emit('end');
  t.w.dispose();
});

test('the rib material shares the live tunnel uniform objects (biomes, warmth and fog carry over without copying)', () => {
  const t = world();
  t.xr.emit('start');
  const mu = t.w.parts().ribs.mesh.material.uniforms, tu = t.tunnel.material.uniforms;
  for (const k of ['uBg1', 'uLineColor', 'uSpiralColor', 'uFogColor', 'uFogDensity']) assert.equal(mu[k], tu[k], k);
  assert.equal(t.w.parts().dust.mesh.material.uniforms.uLineColor, tu.uLineColor);
  assert.equal(t.w.parts().lure.mesh.material.uniforms.uLineColor, tu.uLineColor);
  // fully risen, the rib's tube stays inside the painted wall; fully sunk it is behind it
  assert.ok(R.RIBS.wallR - R.RIBS.inset + R.RIBS.tube < RADIUS * Math.cos(Math.PI / 20), 'risen inside the faceted wall');
  assert.ok(mu.uSunk.value - R.RIBS.tube * 0.05 > RADIUS, 'sunk outside the wall');
  t.xr.emit('end');
  t.w.dispose();
});

// ---------------------------------------------------------------- dust ----

test('the dust wrap keeps every mote inside the cylinder, along the fall axis, and never nearer than 0.5 m to the head', () => {
  const { seeds } = D.seedMotes(1500, seeded(3));
  const heads = [[0, 0, 0], [0.2, 0, 0], [-0.15, 0.1, 0.05], [0, -0.3, -0.1], [0.3, 0.3, 0.2]];
  let drawn = 0;
  for (const near of D.NEAR_CHOICES) {
    const nr = D.NEAR[near];
    for (const travel of [0, 0.37, 5.2, 13, 27.49]) {
      for (const h of heads) {
        const p = { rMin: nr.rMin, rMax: D.DUST.rMax, front: D.DUST.front, back: D.DUST.back, travel,
          head: { x: h[0], y: h[1], z: h[2] }, nearFloor: D.DUST.nearFloor, density: D.densityFor(near, 2.5) };
        for (let i = 0; i < 1500; i++) {
          const m = D.moteAt(seeds.subarray(i * 4, i * 4 + 4), p);
          assert.ok(m.along <= D.DUST.front + 1e-9 && m.along >= -D.DUST.back - 1e-9, 'wrapped into the cylinder length');
          assert.ok(Math.hypot(m.x, m.y) <= D.DUST.rMax + 0.03 + 1e-9, 'inside the wall (the shader adds a 3 cm wander)');
          if (m.alpha > 0) {
            drawn++;
            assert.ok(Math.hypot(m.x - h[0], m.y - h[1], m.z - h[2]) >= D.DUST.nearFloor - 1e-9, 'never nearer than 0.5 m');
          }
        }
      }
    }
  }
  assert.ok(drawn > 10000, 'and plenty of them are drawn');
  assert.ok(D.DUST.rMax + 0.03 < RADIUS - 0.3, 'the cylinder stays clear of the ribs and the wall');
  // the shader carries the same floor
  const src = read('engine/xr/world/dust.js');
  assert.match(src, /if \(lh < uNear\) p = uHead/);
  assert.match(src, /a \*= smoothstep\(uNear, uNear \+ 0\.25, length\(p - uHead\)\)/);
});

test('the dust closes slower than the walls stream, at a capped speed that barely grows with the fall speed', () => {
  for (const near of D.NEAR_CHOICES) {
    const p = D.NEAR[near];
    for (const v of [1, 3.5, 8.75, 16, 40, 64]) assert.ok(D.closingFor(v, near) <= v + 1e-9 && D.closingFor(v, near) <= p.cap + 1e-9);
    assert.ok(D.closingFor(64, near) - D.closingFor(8.75, near) < 1.6, `${near}: four times the speed scale adds little`);
    assert.ok(D.closingFor(8.75, near) < 8.75 * 0.4, `${near}: well under the wall at the default pace`);
  }
  assert.ok(D.closingFor(8.75, 'drift') < D.closingFor(8.75, 'stream') && D.closingFor(8.75, 'stream') < D.closingFor(8.75, 'rush'));
  assert.equal(D.closingFor(0, 'stream'), 0, 'a parked fall parks the dust');
});

test('the near option changes density, inner radius and streaks, and falls with the speed scale; it switches live and eases', () => {
  assert.ok(D.densityFor('drift', 2.5) < D.densityFor('stream', 2.5) && D.densityFor('stream', 2.5) < D.densityFor('rush', 2.5));
  for (const near of D.NEAR_CHOICES) assert.ok(D.densityFor(near, 4) < D.densityFor(near, 2.5) && D.densityFor(near, 2.5) < D.densityFor(near, 1));
  assert.ok(D.stretchFor('rush') > 3 && D.stretchFor('stream') === 1 && D.stretchFor('drift') === 1);
  SW._reset('?host=web');
  const t = world();
  t.xr.emit('start');
  const dust = t.w.parts().dust;
  t.run(4);
  const U = dust.uniforms;
  assert.ok(Math.abs(U.uDensity.value - D.densityFor('stream', 2.5)) < 0.01, 'stream density at the default scale');
  assert.equal(SW.cycleOption('near'), 'drift');
  t.xr.emit('frame', 1 / 30);
  assert.ok(U.uR.value.x < 0.6, 'one frame after the switch the inner radius has barely moved');
  t.run(4);
  assert.ok(Math.abs(U.uR.value.x - 1.0) < 0.02 && Math.abs(U.uDensity.value - D.densityFor('drift', 2.5)) < 0.01, 'drift: from 1 m, sparser');
  SW.setOption('near', 'rush');
  t.run(4);
  assert.ok(U.uStretch.value > 4 && Math.abs(U.uDensity.value - D.densityFor('rush', 2.5)) < 0.01, 'rush: denser, streaked');
  t.xr.speedScale = 4;
  t.run(4);
  assert.ok(Math.abs(U.uDensity.value - D.densityFor('rush', 4)) < 0.01, 'thinner at the top speed scale');
  t.xr.emit('end');
  t.w.dispose();
  SW._reset('');
});

test('the reserved hand and pull uniforms exist neutral, and tracked hands feed rig-space points', () => {
  SW._reset('');
  const t = world();
  t.xr.emit('start');
  const U = t.w.parts().dust.uniforms;
  assert.equal(U.uHandL.value.w, 0); assert.equal(U.uHandR.value.w, 0); assert.equal(U.uPull.value.w, 0);
  t.run(0.2);
  assert.equal(U.uHandL.value.w, 0, 'no xr.hands: still neutral');
  const left = new THREE.Group(), right = new THREE.Group();
  t.xr.rig.add(left, right);
  left.position.set(-0.3, -0.2, -0.4); right.visible = false;
  t.xr.hands = { left, right };
  t.xr.emit('frame', 1 / 30);
  assert.deepEqual([U.uHandL.value.x, U.uHandL.value.y, U.uHandL.value.z], [-0.3, -0.2, -0.4]);
  assert.ok(U.uHandL.value.w > 0 && U.uHandR.value.w === 0, 'an untracked hand pushes nothing');
  t.w.setPull(0, 0, -1, 0.5);
  assert.equal(U.uPull.value.w, 0.5);
  t.xr.emit('end');
  t.w.dispose();
});

// ---------------------------------------------------------------- lure ----

test('the lure sits on the centreline far ahead through every bend, breathes six times a minute and eases in and out', () => {
  let pulledIn = 0;
  for (let s = 1; s <= 12; s++) {
    const prev = Math.random; Math.random = seeded(s * 31); const layout = buildLoopLayout(); Math.random = prev;
    // the head on the spine, the lure at the distance aheadFor picks: the line between must stay well inside the bore
    const a = new THREE.Vector3(), b = new THREE.Vector3(), c = new THREE.Vector3(), line = new THREE.Line3(), t = new THREE.Vector3();
    for (let d = 0; d < 1000; d += 5) {
      const ahead = L.aheadFor(layout, d, a, b, c);
      if (ahead < L.LURE.ahead) pulledIn++;
      layout.pointAt(d / 1000, a); layout.pointAt((d + ahead) / 1000, b);
      line.set(a, b);
      for (let e = 1; e < ahead; e += 1) {
        layout.pointAt((d + e) / 1000, c);
        const sag = line.closestPointToPoint(c, true, t).distanceTo(c);
        assert.ok(sag < RADIUS - 1.2, `layout ${s} depth ${d}: the line of sight sags ${sag.toFixed(2)} m at ${ahead} m`);
      }
    }
  }
  assert.ok(pulledIn > 0, 'tight bends do pull the light in');
  assert.ok(Math.abs(L.breathAt(0)) < 1e-9 && Math.abs(L.breathAt(5) - 1) < 1e-9 && Math.abs(L.breathAt(10)) < 1e-9);
  assert.equal(60 / L.LURE.periodS, 6);
  const t = world({ depth: 400 });
  t.xr.emit('start');
  const lure = t.w.parts().lure;
  t.xr.emit('frame', 1 / 30);
  const want = new THREE.Vector3();
  t.layout.pointAt((t.getDepth() + lure.ahead()) / 1000, want);
  assert.ok(lure.uniforms.uCenter.value.distanceTo(want) < 1e-6, 'on the spine, down the fall');
  assert.ok(L.LURE.aheads.includes(lure.ahead()), 'the first frame takes its distance at once (under the entry fade)');
  assert.ok(lure.uniforms.uFade.value < 0.05, 'eases in, never appears');
  t.run(2, 0);
  assert.equal(lure.uniforms.uFade.value, 1);
  let last = lure.ahead(), maxStep = 0;
  for (let i = 0; i < 3000; i++) { t.setDepth(t.getDepth() + 0.3); t.xr.emit('frame', 1 / 90); maxStep = Math.max(maxStep, Math.abs(lure.ahead() - last)); last = lure.ahead(); }
  assert.ok(maxStep < 0.3, `the light glides between distances (largest step ${maxStep.toFixed(3)} m a frame)`);
  t.setVein(true);
  t.xr.emit('frame', 1 / 30);
  assert.ok(lure.uniforms.uFade.value > 0.9);
  t.run(0.7, 0);
  assert.equal(lure.uniforms.uFade.value, 0, 'gone during a vein dive');
  assert.ok(L.LURE.inS >= 0.3 && L.LURE.outS >= 0.3);
  assert.equal(lure.mesh.geometry.instanceCount, 3, 'three halos, one draw');
  t.xr.emit('end');
  t.w.dispose();
});

// ---------------------------------------------------------------- budget, boost, switches, lifecycle ----

test('the boost: streak keeps the rig speed and lengthens the dust, rig keeps today\'s behaviour, and no game number moves', () => {
  SW._reset('');
  const dir = createDirector({ challenge: false, intensitySource: () => 0 });
  for (let i = 0; i < 40; i++) dir.update(1);   // past the early governor
  const base = dir.getTargetSpeed();
  dir.notePop('treat', 0, 1); dir.notePop('treat', 0, 2);
  const boosted = dir.getTargetSpeed();
  assert.ok(Math.abs(boosted - base - 1.2) < 1e-9, 'the flat page: two pops add their boost as before');
  dir.setBoostAside(true);
  assert.equal(dir.getTargetSpeed(), base, 'aside: the rig keeps its speed');
  assert.ok(Math.abs(dir.getBoost() - 1.2) < 1e-9, 'the boost is still there to be shown');
  dir.setBoostAside(false);
  assert.equal(dir.getTargetSpeed(), boosted);

  const t = world();
  for (let i = 0; i < 40; i++) t.director.update(1);
  t.xr.emit('start');
  const b0 = t.director.getTargetSpeed();
  for (let i = 0; i < 6; i++) t.director.notePop('treat', 0, i);
  assert.equal(t.director.getTargetSpeed(), b0, 'streak (the default): the rig does not speed up');
  t.run(1.5);
  assert.ok(t.w.parts().dust.uniforms.uStretch.value > 1.5, 'the dust streaks instead');
  SW.setOption('boost', 'rig');
  assert.ok(t.director.getTargetSpeed() > b0, 'rig: today\'s behaviour');
  SW.setOption('boost', 'streak');
  t.xr.emit('end');
  assert.ok(t.director.getTargetSpeed() > b0, 'session over: the boost is back on the rig');
  t.w.dispose();
});

test('family switches keep each piece out (and the dust takes its budget wins with it)', () => {
  for (const off of ['ribs', 'dust', 'lure', 'ribs,dust,lure']) {
    SW._reset('?host=web&off=' + off);
    const t = world();
    t.xr.emit('start');
    t.run(0.5);
    const p = t.w.parts();
    const names = [];
    t.scene.traverse((o) => { if (/^xr-(ribs|dust|lure)$/.test(o.name)) names.push(o.name.slice(3)); });
    for (const f of W.FAMILIES) {
      const isOff = off.split(',').includes(f);
      assert.equal(!!p[f], !isOff, `${f} with ?off=${off}`);
      assert.equal(names.includes(f), !isOff, `${f} in the scene with ?off=${off}`);
    }
    const dustOff = off.includes('dust');
    assert.deepEqual(t.calls.sparkles, dustOff ? [] : [false], 'sparkles hidden only for the dust');
    assert.equal(t.calls.fog.length, dustOff ? 0 : 1, 'fog shrunk only for the dust');
    for (let i = 0; i < 40; i++) t.director.update(1);
    const b0 = t.director.getTargetSpeed();
    t.director.notePop('treat', 0, 1);
    assert.equal(t.director.getTargetSpeed() > b0, dustOff, 'no dust, no streaks: the boost stays on the rig');
    t.xr.emit('end');
    t.w.dispose();
  }
  SW._reset('');
});

test('session end frees everything and gives the sparkles, the fog and the boost back; a second session builds afresh', () => {
  SW._reset('');
  const t = world();
  const sceneKids = t.scene.children.length, rigKids = t.xr.rig.children.length;
  const freed = [];
  for (let round = 0; round < 2; round++) {
    t.xr.emit('start');
    const p = t.w.parts();
    for (const f of W.FAMILIES) {
      p[f].mesh.geometry.addEventListener('dispose', () => freed.push(f + ' geometry'));
      p[f].mesh.material.addEventListener('dispose', () => freed.push(f + ' material'));
    }
    assert.equal(t.scene.children.length, sceneKids + 2, 'ribs and lure in the world');
    assert.equal(t.xr.rig.children.length, rigKids + 1, 'dust in the rig');
    t.run(1);
    t.xr.emit('end');
    assert.equal(t.w.parts(), null);
    assert.equal(t.scene.children.length, sceneKids);
    assert.equal(t.xr.rig.children.length, rigKids);
  }
  assert.equal(freed.length, 12, 'three geometries and three materials, twice');
  assert.deepEqual(t.calls.sparkles, [false, true, false, true]);
  assert.deepEqual(t.calls.fog.map((a) => a[0]), [W.FOG_HEADSET.sizeMult, 1, W.FOG_HEADSET.sizeMult, 1]);
  t.w.dispose();
  assert.equal(t.xr.count('start') + t.xr.count('end') + t.xr.count('frame'), 0, 'dispose unhooks the session');
});

test('the seams change nothing when nobody calls them: fog keeps 110 and 420 px, the director keeps its boost', () => {
  const prev = Math.random; Math.random = seeded(5); const layout = buildLoopLayout();
  const fog = createFog({ layout, cardCenters: [], titleCenters: [] }); Math.random = prev;
  const u = fog.mesh.material.uniforms;
  assert.equal(u.uSizeScale.value, 110);
  assert.equal(u.uMaxPx.value, 420);
  fog.setSizeScale(0.5, 64);
  assert.equal(u.uSizeScale.value, 55); assert.equal(u.uMaxPx.value, 64);
  fog.setSizeScale(1);
  assert.equal(u.uSizeScale.value, 110); assert.equal(u.uMaxPx.value, 420);
  fog.dispose();
  assert.match(read('shared/fog.js'), /\(0\.7 \+ 0\.6 \* tw\), uMaxPx\);/);
  const fx = read('engine/fx.js');
  assert.match(fx, /function setSparklesShown\(on\) \{ sparks\.visible = !!on; \}/);
  assert.equal((fx.match(/setSparklesShown/g) || []).length, 2, 'defined and returned, called nowhere in fx.js');
  const dir = read('engine/director.js');
  assert.match(dir, /let boostAside = false;/);
  assert.match(dir, /\(base \+ \(boostAside \? 0 : boost \* boostGate\)\)/);
});

test('nothing of the world is imported when hosted, nor outside the headset tier', () => {
  const scene = read('engine/scene.js');
  const at = scene.indexOf("import('./xr/world/index.js')");
  assert.ok(at > 0, 'scene.js loads the world by dynamic import');
  const guard = scene.lastIndexOf('if (', at);
  assert.match(scene.slice(guard, at), /^if \(xrCore && Q\.xr && !bridge\.isHosted && bridge\.hostMode === 'web'\) \{/);
  assert.equal((scene.match(/xr\/world\//g) || []).length, 1, 'one mount hook');
  // no static import of the world anywhere in the page, and the world imports nothing from the game
  const walk = (dir) => fs.readdirSync(dir, { withFileTypes: true }).flatMap((e) => {
    const p = path.join(dir, e.name);
    if (e.isDirectory()) return ['vendor', 'tests', 'node_modules', 'assets'].includes(e.name) ? [] : walk(p);
    return /\.js$/.test(e.name) ? [p] : [];
  });
  const root = path.join(here, '..');
  for (const f of walk(root)) {
    const src = fs.readFileSync(f, 'utf8');
    if (/engine[\\/]xr[\\/]world[\\/]/.test(f)) {
      assert.doesNotMatch(src, /from '\.\.\/\.\.\/\.\.\/game\//, `${f} stays out of game/`);
      continue;
    }
    assert.doesNotMatch(src, /^import[^;]*xr\/world/m, `${path.relative(root, f)} imports the world statically`);
  }
});
