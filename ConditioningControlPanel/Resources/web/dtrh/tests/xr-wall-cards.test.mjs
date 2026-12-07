import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

/* The wall pictures in the headset (VR wave 7, lane K): engine/spawner.js and engine/wallPosters.js read the
 * headset's budgets after setQuality ran, deal stills first on the headset, and while a headset presents
 * engine/xr/cards/wallCards.js carries the conveyor cards (a drift that keeps a card in view at any speed
 * scale, an upright seat that turns toward the head, a back plate and a set-back glow). Off the headset the
 * spawner must build and move exactly what it always did. Proven with the vendored three.js (scene graph and
 * math only, no renderer), a fake session, a fake media pool and a seeded Math.random. Nothing here can say
 * how a card looks or feels inside a headset, or how fast the Quest's Wi-Fi delivers a clip. */

const here = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.join(here, '..', '..');
const threeUrl = pathToFileURL(path.join(here, '..', 'vendor', 'three', 'three.module.min.js')).href;
registerHooks({
  resolve(spec, ctx, next) {
    if (spec === 'three') return next(threeUrl, ctx);
    if (spec.startsWith('/dtrh/')) return next(pathToFileURL(path.join(webRoot, spec)).href, ctx);
    return next(spec, ctx);
  },
});
const read = (rel) => fs.readFileSync(path.join(here, '..', rel), 'utf8');

// ---- a small fake page ----
function stubCtx() {
  const noop = () => {};
  return {
    fillStyle: '', strokeStyle: '', globalAlpha: 1, font: '', textAlign: '', textBaseline: '', lineWidth: 1,
    shadowColor: '', shadowBlur: 0, globalCompositeOperation: '', imageSmoothingQuality: '',
    createRadialGradient: () => ({ addColorStop: noop }), createLinearGradient: () => ({ addColorStop: noop }),
    fillRect: noop, beginPath: noop, moveTo: noop, arcTo: noop, arc: noop, closePath: noop, fill: noop, stroke: noop,
    fillText: noop, drawImage: noop, clearRect: noop, measureText: (s) => ({ width: String(s).length * 10 }),
  };
}
class FakeVideo {
  constructor() { this.l = {}; this.readyState = 0; this.paused = true; this.videoWidth = 0; this.videoHeight = 0; this.style = {}; }
  addEventListener(t, f) { (this.l[t] || (this.l[t] = [])).push(f); }
  removeEventListener(t, f) { this.l[t] = (this.l[t] || []).filter((x) => x !== f); }
  fire(t) { for (const f of (this.l[t] || []).slice()) f(); }
  setAttribute() {} removeAttribute() { this.src = ''; }
  load() { if (!this.src) return; setTimeout(() => { this.readyState = 2; this.videoWidth = 640; this.videoHeight = 360; this.fire('loadedmetadata'); this.fire('loadeddata'); }, 1); }
  play() { this.paused = false; return Promise.resolve(); }
  pause() { this.paused = true; }
}
const store = new Map();
globalThis.localStorage = { getItem: (k) => (store.has(k) ? store.get(k) : null), setItem: (k, v) => store.set(k, String(v)), removeItem: (k) => store.delete(k) };
const fakeWindow = new EventTarget();
Object.assign(fakeWindow, { innerWidth: 1280, innerHeight: 720, devicePixelRatio: 1, location: { search: '' } });
globalThis.window = fakeWindow;
globalThis.location = fakeWindow.location;
if (!globalThis.navigator || !globalThis.navigator.userAgent) {
  Object.defineProperty(globalThis, 'navigator', { value: { platform: 'Win32', userAgent: 'node test Chrome' }, configurable: true });
}
globalThis.document = {
  hidden: false,
  createElement: (tag) => (tag === 'canvas' ? { width: 0, height: 0, style: {}, getContext: () => stubCtx() }
    : tag === 'video' ? new FakeVideo() : { style: {}, addEventListener() {}, removeEventListener() {} }),
  createElementNS: () => ({ style: {}, addEventListener() {}, removeEventListener() {} }),
  documentElement: { dataset: {} }, addEventListener() {}, removeEventListener() {}, querySelectorAll: () => [],
};
globalThis.fetch = async () => ({ blob: async () => ({ type: 'image/webp' }), arrayBuffer: async () => new ArrayBuffer(8) });
globalThis.createImageBitmap = async () => ({ width: 1200, height: 900, close() {} });

const THREE = await import('three');
// wave 9 (lane O): solid slabs and the held card's spring are families `slabs` and `wobble`; these tests pin
// their off path, wave 7's cards exactly (the on path is proven in tests/xr-slabs.test.mjs)
(await import('../engine/xr/switches.js'))._reset('?off=slabs,wobble');
const quality = await import('../shared/quality.js');
const { createSpawner } = await import('../engine/spawner.js');
const { buildLoopLayout } = await import('../engine/tunnel.js');
const cards = await import('../engine/xr/cards/wallCards.js');
const { CARD_DEPTH } = await import('../engine/xr/depth/cardDepth.js');
const XB = quality.XR_BUDGET.cards;

function seeded(fn) {
  let seed = 4242;
  const real = Math.random;
  Math.random = () => { seed = (seed * 1103515245 + 12345) % 2147483648; return seed / 2147483648; };
  try { return fn(); } finally { Math.random = real; }
}
const tick = () => new Promise((r) => setTimeout(r, 3));

/** A fake pool: n stills, n loops, n clips, deck order random but seeded by the caller. */
function fakeMedia(n = 12) {
  const take = (kind, i) => ({ kind, name: `${kind}-${i}.${kind === 'image' ? 'webp' : 'mp4'}`, acquire: async () => ({ url: `/x/${kind}${i}`, release() {} }) });
  let si = 0, li = 0, ci = 0;
  return {
    hasUserMedia: () => true,
    stats: () => ({ images: n, videos: n, skipped: 0 }),
    draw: () => take('image', si++ % n),
    drawKind: (k) => (k === 'image' ? take('image', si++ % n) : take('video', ci++ % n)),
    drawLoop: () => ({ ...take('loop', li++ % n), kind: 'loop' }),
    loopCount: () => n,
  };
}

/** Run a spawner against a fall at `v` units a second for `seconds`; fake.presenting decides the headset. */
async function fall({ xrLink, v = 10, seconds = 70, media = null, heat = 1, onFrame = null }) {
  const scene = new THREE.Scene();
  const camera = new THREE.PerspectiveCamera(90, 1, 0.1, 400);
  const layout = seeded(() => buildLoopLayout());
  const sp = createSpawner({ scene, layout, media: media || { hasUserMedia: () => false, stats: () => ({ images: 0, videos: 0 }), draw: () => null, drawKind: () => null }, renderer: null, camera, xrLink });
  const dt = 1 / 30;
  let depth = 40;
  sp.reset(depth);   // a descent starts as the game starts one (the run brain calls reset)
  const frames = Math.round(seconds / dt);
  for (let i = 0; i < frames; i++) {
    depth += v * dt;
    const f = layout.frameAtDepth(depth);
    camera.position.copy(f.pos);
    camera.lookAt(f.pos.clone().add(f.tangent));
    camera.updateMatrixWorld(true);
    seeded(() => sp.update(camera, depth, dt, i * dt, heat, 15 + i * dt));   // cards open 3 s in (FIRST_CARD_SEC 18)
    if (onFrame) onFrame({ i, depth, camera, scene, layout, sp });
    if (i % 3 === 0) await tick();   // let the async spawns and decodes land
  }
  return { sp, scene, camera, layout, depth };
}

test('wall cards: the closing speed keeps a card bigger than 12 degrees for 2 s at the default speed scale', () => {
  // the fall's own pace is 3.5 calm to 16 hot (engine/director.js); the headset default scale is 2.5, the top 4
  for (const pace of [3.5, 8, 16]) {
    const s = cards.secondsAbove(12, pace * 2.5);
    assert.ok(s >= 2, `pace ${pace} x 2.5: ${s.toFixed(2)} s`);
  }
  assert.ok(cards.secondsAbove(12, 16 * 4) >= 1.7, 'still useful at the very top speed');
  assert.equal(cards.driftSpeed(3), 0, 'at a calm pace under closeBase the card does not move at all');
  assert.equal(cards.closingSpeed(3), 3);
  for (let v = 0; v < 80; v += 0.5) {
    assert.ok(cards.closingSpeed(v) <= v + 1e-9 && cards.driftSpeed(v) >= 0, 'a card never runs at the player, never outruns the fall');
    assert.ok(cards.closingSpeed(v + 0.5) >= cards.closingSpeed(v), 'faster falls never close slower');
  }
});

test('wall cards: the headset budgets are the mobile tier the module constants meant', () => {
  assert.equal(XB.maxLive, 8); assert.equal(XB.maxVideos, 2); assert.equal(XB.spawnPerFrame, 1);
  assert.equal(XB.prefetchPool, 5); assert.equal(XB.prefetchInflight, 2); assert.equal(XB.imgMaxDim, 1024);
  assert.equal(XB.gifMaxDim, 320); assert.equal(XB.gifMaxFrames, 24); assert.ok(Math.abs(XB.videoTexInterval - 1 / 20) < 1e-12);
  const P = quality.XR_BUDGET.posters;
  assert.equal(P.poolSize, 12); assert.equal(P.texMaxDim, 256); assert.deepEqual([...P.regionMax], [0, 0, 6, 16, 30]);
  // and both modules read them at create time, only when the headset tier is set
  const sp = read('engine/spawner.js'), wp = read('engine/wallPosters.js');
  assert.ok(/const XC = Q\.xr \? XR_BUDGET\.cards : null;/.test(sp));
  assert.ok(/const XP = Q\.xr \? XR_BUDGET\.posters : null;/.test(wp));
});

test('wall cards: off the headset the conveyor builds and moves exactly what it did, frame for frame', async () => {
  assert.equal(quality.Q.xr, false);
  const snap = (scene) => {
    const out = [];
    scene.updateMatrixWorld(true);
    scene.traverse((o) => { const m = o.material; out.push([o.type, o.name, o.visible, ...o.matrixWorld.elements.map((x) => Math.round(x * 1e6)), m ? [m.opacity, m.color && m.color.getHex()] : null]); });
    return JSON.stringify(out);
  };
  const a = [], b = [];
  await fall({ xrLink: false, v: 9, seconds: 25, onFrame: ({ i, scene }) => { if (i % 15 === 0) a.push(snap(scene)); } });
  await fall({ xrLink: { xr: { presenting: false, on() { return () => {}; } }, createWallCardsXR: cards.createWallCardsXR }, v: 9, seconds: 25,
    onFrame: ({ i, scene }) => { if (i % 15 === 0) b.push(snap(scene)); } });
  assert.ok(a.some((s) => s.includes('"Group"')), 'cards spawned');
  assert.equal(a.length, b.length);
  for (let i = 0; i < a.length; i++) assert.equal(b[i], a[i], `snapshot ${i}`);
});

// ---- from here on the headset tier is set (setQuality is one-way within this process) ----

test('wall cards: on the headset the deck deals stills first, a moving picture at most one in four, clips by the flat rule', async () => {
  quality.setQuality('xr');
  assert.equal(quality.Q.xr, true);
  const xr = { presenting: false, on() { return () => {}; } };
  const tube = new Map();   // every card that reached the tube, by kind
  await fall({ xrLink: { xr, createWallCardsXR: cards.createWallCardsXR }, media: fakeMedia(), v: 9, seconds: 90,
    onFrame: ({ scene }) => scene.traverse((o) => {
      const rec = o.userData && o.userData.rec;
      if (rec && o === rec.group && rec.assetName && !tube.has(rec)) tube.set(rec, rec.loopEl ? 'loop' : rec.videoEl ? 'clip' : 'still');
    }) });
  const n = { still: 0, loop: 0, clip: 0 };
  for (const k of tube.values()) n[k]++;
  const all = n.still + n.loop + n.clip;
  assert.ok(all >= 12, `a stream reached the tube (${JSON.stringify(n)})`);
  assert.ok(n.still / all >= 0.6, `stills carry the tube (${JSON.stringify(n)})`);
  assert.ok(n.loop >= 1 && n.loop / all <= 0.3, `a moving picture now and then (${JSON.stringify(n)})`);
  assert.ok(n.clip / all <= 0.2, `clips the minority (${JSON.stringify(n)})`);
  // the first ten cards of a descent are pictures (cardMix.js), on the headset as on the flat page
  const order = [...tube.values()];
  assert.ok(!order.slice(0, 10).includes('clip'), 'no clip among the first ten');
});

test('wall cards: presenting, a card drifts so it is in view above 12 degrees for 2 s, sits off the centreline and turns toward the head', async () => {
  quality.setQuality('xr');
  const xr = { presenting: true, on() { return () => {}; } };
  const seen = new Map();   // rec -> { t12, minDist, seated }
  const head = new THREE.Vector3(), rel = new THREE.Vector3(), fwd = new THREE.Vector3();
  const dt = 1 / 30;
  await fall({ xrLink: { xr, createWallCardsXR: cards.createWallCardsXR }, media: fakeMedia(), v: 40, seconds: 60,
    onFrame: ({ scene, camera, layout, depth }) => {
      camera.getWorldPosition(head); camera.getWorldDirection(fwd);
      scene.traverse((o) => {
        const rec = o.userData && o.userData.rec;
        if (!rec || o !== rec.group || !rec.assetName || !o.visible) return;
        const s = seen.get(rec) || { t12: 0, minDist: 1e9, seated: !!rec.xrSeat, plate: false, upright: true, turned: [], spot: false, kind: rec.loopEl ? "loop" : rec.videoEl ? "clip" : "still", born: rec.depth, bornRel: rec.depth - depth, firstRel: null, late: !rec.contentMat };
        if (rec.isSpotlight) { s.spot = true; seen.set(rec, s); return; }   // a clip on the stage rides with the head by design
        rel.subVectors(o.position, head);
        const d = rel.length();
        if (s.firstRel == null) s.firstRel = Math.round(d);
        const w = o.children[2] ? Math.max(o.children[2].scale.x, o.children[2].scale.y) : 0;
        const ang = 2 * Math.atan(w / 2 / d) * 180 / Math.PI;
        const off = Math.acos(Math.max(-1, Math.min(1, rel.dot(fwd) / d))) * 180 / Math.PI;
        if (ang > 12 && off < 50) s.t12 += dt;
        s.minDist = Math.min(s.minDist, d);
        s.plate = s.plate || o.children.some((c) => c.name === 'xr-card-plate' && c.visible);
        // upright: the card's own up leans the way the tube's up does
        const f = layout.frameAtDepth(rec.depth);
        const up = new THREE.Vector3(0, 1, 0).applyQuaternion(o.quaternion);
        if (up.dot(f.normal) < 0.8) s.upright = false;
        // turned toward the head part of the way, never all the way
        const n = new THREE.Vector3(0, 0, 1).applyQuaternion(o.quaternion);
        if (d > 3 && d < 15 && rel.dot(f.tangent) > 0) s.turned.push(n.angleTo(rel.clone().negate().normalize()));   // approaching (wave 12: a card behind is the fall-away test's)
        seen.set(rec, s);
      });
    } });
  const passed = [...seen.values()].filter((s) => s.minDist < 4);
  assert.ok(passed.length >= 6, `a stream of cards passed (${passed.length} in 60 s at 40 u/s)`);
  // 40 u/s is the default scale (2.5) at the game's hottest pace (16). The camera looks along the spine's
  // tangent here (a head held still), so a card on the outside of a bend leaves the view early: the tube's
  // bends spread the time, the median carries the 2 s and every card keeps a useful look
  const t12s = passed.filter((s) => !s.spot).map((s) => s.t12).sort((a, b) => a - b);
  const median = t12s[(t12s.length - 1) >> 1];
  assert.ok(median >= 2, `median time in view above 12 degrees ${median.toFixed(2)} s`);
  for (const s of passed) {
    assert.ok(s.seated, 'every card spawned while presenting is seated');
    assert.ok(s.bornRel > XB.spawnAhead - XB.gapFar - 2, `born out at the horizon, never near the head (${s.bornRel.toFixed(1)})`);
    if (s.spot) continue;
    assert.ok(s.t12 >= 1.2, `in view above 12 degrees for ${s.t12.toFixed(2)} s (${JSON.stringify({ k: s.kind, min: s.minDist, first: s.firstRel, late: s.late })})`);
    assert.ok(s.minDist > 1.8, `passes at a comfortable distance (${s.minDist.toFixed(2)} m)`);
    assert.ok(s.plate, 'the back plate shows');
    assert.ok(s.upright, 'upright in the tube, never rolled with the head');
    const lo = Math.min(...s.turned), hi = Math.max(...s.turned);
    assert.ok(s.turned.length && lo > 0.005 && hi < 0.6, `turned toward the head but never fully: its edge shows (${lo.toFixed(3)}..${hi.toFixed(3)} rad)`);
  }
});

test('wall cards: dressing is the power-up parts (plate in the frame colour, glow set back), and the session end gives the flat card back', async () => {
  quality.setQuality('xr');
  let endFn = null;
  const xr = { presenting: true, on(ev, fn) { if (ev === 'end') endFn = fn; return () => {}; } };
  let checked = 0, eased = 0;
  const r = await fall({ xrLink: { xr, createWallCardsXR: cards.createWallCardsXR }, media: fakeMedia(), v: 20, seconds: 30,
    onFrame: ({ scene }) => scene.traverse((o) => {
      const rec = o.userData && o.userData.rec;
      if (!rec || o !== rec.group || !rec.xrSeat || !o.visible || rec.isSpotlight) return;
      const plate = o.children.find((c) => c.name === 'xr-card-plate');
      assert.ok(plate && plate.geometry.type === 'BoxGeometry', 'a seated card has its back plate');
      assert.ok(Math.abs(plate.geometry.parameters.depth - CARD_DEPTH.thickness) < 1e-12, 'thickness');
      assert.equal(plate.material.color.getHex(), new THREE.Color(o.children[1].material.color.getHex()).multiplyScalar(CARD_DEPTH.plateShade).getHex(), 'the plate is the frame colour in shadow');
      assert.equal(o.children[0].position.z, CARD_DEPTH.glowBackZ, 'the glow sits a real depth behind');
      const c = o.children[2];
      assert.ok(Math.max(c.scale.x, c.scale.y) > 2.52 && c.scale.x <= XB.cardW + 1e-9 && c.scale.y <= XB.cardMaxH + 1e-9, 'larger than the flat card, within the headset size');
      if (rec.xrSeat.fade >= 1) { eased++; assert.equal(c.material.color.getHex(), 0xffffff, 'full light after the ease-in'); }
      else assert.ok(c.material.color.r < 1, 'still lighting up');
      checked++;
    }) });
  assert.ok(checked > 100 && eased > 50, `seated cards were checked (${checked}, ${eased} eased in)`);
  let card = null;
  r.scene.traverse((o) => { const rec = o.userData && o.userData.rec; if (!card && rec && o === rec.group && rec.xrSeat) card = o; });
  assert.ok(card, 'a seated card is up when the session ends');
  xr.presenting = false;
  endFn();
  assert.equal(card.children.some((c) => c.name === 'xr-card-plate'), false, 'plate removed');
  assert.equal(card.children[0].position.z, -0.06, 'glow back at its flat depth');
  assert.equal(card.userData.rec.xrSeat, null);
  r.sp.dispose();
});

test('wall cards: presenting, the stream keeps its spacing at any heat: no burst of cards born together', async () => {
  quality.setQuality('xr');
  for (const heat of [0, 1]) {
    const xr = { presenting: true, on() { return () => {}; } };
    const births = [];
    const seenRecs = new Set();
    await fall({ xrLink: { xr, createWallCardsXR: cards.createWallCardsXR }, media: fakeMedia(), v: 40, seconds: 40, heat,
      onFrame: ({ i, scene }) => scene.traverse((o) => {
        const rec = o.userData && o.userData.rec;
        if (rec && o === rec.group && rec.xrSeat && !seenRecs.has(rec)) { seenRecs.add(rec); births.push(i / 30); }
      }) });
    assert.ok(births.length >= 4, `cards were born (${births.length})`);
    const gaps = births.slice(1).map((t, k) => t - births[k]);
    const want = (heat ? XB.gapNear : XB.gapFar) - 4;   // the gap less its jitter, in the cards' own frame
    const minGap = Math.min(...gaps);
    assert.ok(minGap >= want / cards.closingSpeed(40) * 0.9, `heat ${heat}: births at least ${(want / cards.closingSpeed(40)).toFixed(1)} s apart (closest ${minGap.toFixed(2)} s)`);
  }
});

test('wall cards: ahead of a junction chamber a card eases to a stop and fades out, never drifting into its span', async () => {
  quality.setQuality('xr');
  const xr = { presenting: true, on() { return () => {}; } };
  let span = null, faded = 0, removedNear = 0;
  const live = new Set();
  await fall({ xrLink: { xr, createWallCardsXR: cards.createWallCardsXR }, media: fakeMedia(), v: 40, seconds: 26,
    onFrame: ({ i, depth, scene, sp }) => {
      if (i === 30 * 12) { span = { lo: depth + 120, hi: depth + 200 }; sp.setBlockedSpan(span); }
      if (!span) return;
      const now = new Set();
      scene.traverse((o) => {
        const rec = o.userData && o.userData.rec;
        if (!rec || o !== rec.group || !rec.xrSeat || rec.isSpotlight) return;
        now.add(rec);
        assert.ok(rec.depth <= span.lo - 2 + 1e-6, 'never inside the chamber span');
        if (rec.depth > span.lo - 8 && rec.contentMat) {   // the last half of its 12-unit easing stretch
          assert.ok(rec.contentMat.opacity <= 0.6, `fading as it nears the gate (${rec.contentMat.opacity.toFixed(2)})`);
          faded++;
        }
      });
      for (const r of live) if (!now.has(r) && r.depth > depth) removedNear++;   // left ahead of the head: faded out
      live.clear(); for (const r of now) live.add(r);
    } });
  assert.ok(faded > 0 && removedNear > 0, `cards faded out at the gate and left (${faded} faded frames, ${removedNear} retired)`);
});

test('wall cards: the headset parts reach the spawner only by a dynamic import that the desktop app never runs', () => {
  const src = read('engine/spawner.js');
  assert.ok(!/from '\.\/xr\//.test(src), 'no static import of a headset module');
  assert.ok(/else if \(xrLink == null && !isHosted && XC\) \{/.test(src), 'the import waits behind isHosted and the headset tier');
  assert.equal((src.match(/import\('\.\/xr\/cards\/wallCards\.js'\)/g) || []).length, 1);
  const wc = read('engine/xr/cards/wallCards.js');
  assert.ok(/import \{ addCardDepth, CARD_DEPTH \} from '\.\.\/depth\/cardDepth\.js'/.test(wc), 'reuses the wave 6 card depth parts');
});

// ---- wave 12: pictures fall away behind (an admin: "watch them fall away behind") ----
test('wall cards: a still picture that passes keeps falling away behind, facing the head, fading out by 24 units; clips leave at 6', async () => {
  quality.setQuality('xr');
  const { BEHIND, behindFade } = cards;
  assert.equal(behindFade(0), 1); assert.equal(behindFade(BEHIND.keepM - BEHIND.fadeM), 1);
  assert.ok(behindFade(BEHIND.keepM - BEHIND.fadeM / 2) > 0.2 && behindFade(BEHIND.keepM - BEHIND.fadeM / 2) < 0.8);
  assert.equal(behindFade(BEHIND.keepM), 0);
  const xr = { presenting: true, on() { return () => {}; } };
  const seen = new Map();
  const head = new THREE.Vector3(), rel = new THREE.Vector3();
  let maxLinger = 0, maxAhead = 0;
  await fall({ xrLink: { xr, createWallCardsXR: cards.createWallCardsXR }, media: fakeMedia(), v: 40, seconds: 60,
    onFrame: ({ scene, camera, depth, sp }) => {
      camera.getWorldPosition(head);
      let linger = 0, ahead = 0;
      scene.traverse((o) => {
        const rec = o.userData && o.userData.rec;
        if (!rec || o !== rec.group || !rec.assetName || !rec.xrSeat || rec.isSpotlight) return;
        const past = depth - rec.depth;
        if (past > XB.despawnBehind) linger++;
        if (past < 0) ahead++;
        const s = seen.get(rec) || { kind: rec.loopEl ? 'loop' : rec.videoEl ? 'clip' : rec.gifAnim ? 'gif' : 'still', maxPast: -1e9, faceBack: [], opAt: [] };
        s.maxPast = Math.max(s.maxPast, past);
        if (past > XB.despawnBehind + 1 && o.visible) {
          rel.subVectors(head, o.position).normalize();
          s.faceBack.push(new THREE.Vector3(0, 0, 1).applyQuaternion(o.quaternion).dot(rel));
          s.opAt.push([past, rec.contentMat ? rec.contentMat.opacity : 1]);
        }
        seen.set(rec, s);
      });
      maxLinger = Math.max(maxLinger, linger);
      maxAhead = Math.max(maxAhead, ahead);
    } });
  const stills = [...seen.values()].filter((s) => s.kind === 'still' && s.maxPast > 0);
  const moving = [...seen.values()].filter((s) => (s.kind === 'clip' || s.kind === 'loop') && s.maxPast > 0);
  assert.ok(stills.length >= 6, `stills passed (${stills.length})`);
  const fell = stills.filter((s) => s.maxPast > XB.despawnBehind + 4);
  assert.ok(fell.length >= stills.length / 2, `most stills fell away behind (${fell.length} of ${stills.length})`);
  for (const s of stills) assert.ok(s.maxPast <= BEHIND.keepM + 2, `gone by ${BEHIND.keepM} behind (${s.maxPast.toFixed(1)})`);
  for (const s of fell) {
    for (const f of s.faceBack) assert.ok(f > 0.3, `faces back toward the head (${f.toFixed(2)})`);
    for (const [past, op] of s.opAt) if (past > BEHIND.keepM - 1) assert.ok(op < 0.2, `faded near the end (${op.toFixed(2)} at ${past.toFixed(1)})`);
  }
  for (const s of moving) assert.ok(s.maxPast <= XB.despawnBehind + 2, `a moving picture leaves at the old line (${s.maxPast.toFixed(1)})`);
  assert.ok(maxLinger <= BEHIND.maxLinger, `at most ${BEHIND.maxLinger} linger (${maxLinger})`);
  assert.ok(maxAhead <= XB.maxLive, `the cards ahead keep the live budget (${maxAhead})`);
});
