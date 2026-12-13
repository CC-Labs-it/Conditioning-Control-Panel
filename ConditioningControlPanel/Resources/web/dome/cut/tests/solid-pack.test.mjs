// node --test dome/cut/tests/solid-pack.test.mjs   lane SOLID: the deck's instance packing (play/cards.js) and the
// bubbles' look (play/bubbleLook.js: no face or glyph read inside the film, each bubble's own pictures inside it,
// droplets of film at the pop), with three.js in node and small stand-ins. No browser.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

const webRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..', '..');
registerHooks({ resolve(spec, ctx, next) { return spec.startsWith('/dtrh/') ? { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true } : next(spec, ctx); } });
class Ctx2D { measureText(s) { return { width: String(s).length * 10 }; } getImageData(x, y, w, h) { return { data: new Uint8ClampedArray(w * h * 4) }; } }
for (const m of ['clearRect', 'fillRect', 'fillText', 'drawImage', 'save', 'restore']) Ctx2D.prototype[m] = function () {};
const canvas = (w, h) => ({ width: w, height: h, getContext: () => new Ctx2D() });
globalThis.OffscreenCanvas = class { constructor(w, h) { this.width = w; this.height = h; } getContext() { return new Ctx2D(); } };

const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const { createCards, CARD, DECK_CAP, CARD_OPTION } = await import('../play/cards.js');
const { createBubbles, innerPlace, dropletCount, hitDropletCount, LOOK, SLOTS } = await import('../play/bubbleLook.js');
const { linkOf } = await import('../play/solidLink.js');
const { DROPLETS } = await import('../../../dtrh/engine/xr/field/droplets.js');
const { deckArrays } = await import('../play/deck.js');
const { createCut } = await import('../core/contract.js');

const V = (x, y, z) => ({ x, y, z });
const tex = () => new THREE.DataArrayTexture(new Uint8Array(4 * 4 * 4 * 2), 4, 4, 2);

test('a whole card packs its centre, scale, layer and look, and turns through a small tumble that keeps its frame square', () => {
  const cards = createCards({ THREE, texture: tex() });
  assert.equal(CARD_OPTION.name, 'card');
  assert.ok(['glass', 'gilt', 'block'].includes(cards.finish));
  cards.begin();
  assert.ok(cards.put(V(0.1, 0.2, -0.6), V(1, 0, 0), V(0, 1, 0), V(0, 0, 1), 0.9, 3, 1, 0, 0.5, null));
  assert.equal(cards.end(), 1);
  const g = cards.mesh.geometry;
  assert.equal(g.instanceCount, 1);
  const c = g.getAttribute('aC'), r = g.getAttribute('aR'), u = g.getAttribute('aU'), look = g.getAttribute('aLook'), band = g.getAttribute('aBand');
  assert.deepEqual([c.getX(0), c.getY(0), c.getZ(0), c.getW(0)].map((v) => +v.toFixed(5)), [0.1, 0.2, -0.6, 0.9]);
  assert.deepEqual([look.getX(0), look.getY(0), look.getZ(0), look.getW(0)], [3, 1, 0, 0.5]);
  assert.equal(band.getW(0), 0, 'a whole card, not a piece');
  const R = [r.getX(0), r.getY(0), r.getZ(0)], Uu = [u.getX(0), u.getY(0), u.getZ(0)];
  const len = (a) => Math.hypot(...a), dot = (a, b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
  assert.ok(Math.abs(len(R) - 1) < 1e-5 && Math.abs(len(Uu) - 1) < 1e-5);
  assert.ok(Math.abs(dot(R, Uu)) < 1e-5, 'square');
  // the tumble stays within the Descent's slab turn (16 degrees of yaw, 5 of pitch)
  assert.ok(R[0] > Math.cos(17 * Math.PI / 180) - 1e-6, 'yaw within 16 degrees');
  assert.ok(Uu[1] > Math.cos(6 * Math.PI / 180) - 1e-6, 'pitch within 5 degrees');
  assert.ok(cards.flying.has(3), 'the layer is known to fly this frame');
  cards.dispose();
});

test('round 3 halves are never drawn: a put with a clip is a hit, the card shatters into pieces; the play lane gets at most CARD.cap, the deck room is shared', () => {
  const cards = createCards({ THREE, texture: tex() });
  cards.begin();
  assert.ok(cards.put(V(0, 0, -0.5), V(0, 1, 0), V(-1, 0, 0), V(0, 0, 1), 1, 1, 0.5, 1, 1, [0.6, 0.8, 0.1]));
  const n = cards.end();
  const g = cards.mesh.geometry;
  const band = g.getAttribute('aBand');
  assert.ok(n >= 10, 'pieces, not two halves: ' + n);
  for (let i = 0; i < n; i++) assert.equal(band.getW(i), 1, 'every instance is a piece');
  assert.ok(!cards.flying.has(1), 'a shot card is not a flying card');
  assert.equal(cards.stats().hits, 1);
  assert.equal(cards.stats().fromClip, 1);
  cards.begin();
  let own = 0;
  for (let i = 0; i < 40; i++) if (cards.put(V(0, 0, -1), V(1, 0, 0), V(0, 1, 0), V(0, 0, 1), 1, 0, 1, 0, 0, null)) own++;
  assert.equal(own, CARD.cap);
  let inner = 0;
  for (let i = 0; i < 120; i++) if (cards.putInner(V(0, 0, -3), V(1, 0, 0), V(0, 1, 0), 0.5, 0, 1, 0)) inner++;
  assert.equal(own + inner, DECK_CAP, 'the room is shared');
  const total = cards.end();
  assert.equal(total, DECK_CAP, 'the room is full, never past it');
  cards.dispose();
});

test('a shot card\'s pieces fall with weight and fly away from the eye; a whole card is where the play lane puts it', async () => {
  const cards = createCards({ THREE, texture: tex() });
  const cut = createCut();
  cards.listen(cut);
  cards.begin();
  cards.put(V(0, 0, -0.6), V(1, 0, 0), V(0, 1, 0), V(0, 0, 1), 1, 2, 1, 0, 0, null);
  cards.put(V(0.3, 0, -0.6), V(1, 0, 0), V(0, 1, 0), V(0, 0, 1), 1, 5, 1, 0, 0, null);
  cards.end();
  cut.emit('cut', { id: 'c1', onBeat: false, point: V(0.02, 0.03, -0.6) });
  const frames = [];
  for (let k = 0; k < 5; k++) {
    cards.begin();
    cards.put(V(0, 0, -0.6), V(1, 0, 0), V(0, 1, 0), V(0, 0, 1), 1, 2, 1, 0, 0, null);   // the play lane may keep its record: swallowed
    cards.put(V(0.3, 0, -0.6), V(1, 0, 0), V(0, 1, 0), V(0, 0, 1), 1, 5, 1, 0, 0, null);
    const n = cards.end();
    const g = cards.mesh.geometry;
    const c = g.getAttribute('aC'), look = g.getAttribute('aLook'), band = g.getAttribute('aBand');
    let sy = 0, sz = 0, np = 0, whole = null;
    for (let i = 0; i < n; i++) {
      if (band.getW(i) > 0.5) { sy += c.getY(i); sz += c.getZ(i); np++; assert.equal(look.getX(i), 2, 'the shot card\'s own picture'); }
      else whole = [c.getX(i), c.getY(i), c.getZ(i), look.getX(i)];
    }
    frames.push({ y: sy / np, z: sz / np, np, whole });
    await new Promise((r) => setTimeout(r, 90));
  }
  assert.ok(frames[0].np >= 10);
  assert.ok(frames[4].y < frames[1].y, 'the pieces fall: ' + frames.map((q) => q.y.toFixed(3)).join(' '));
  assert.ok(frames[4].z < frames[0].z - 0.01, 'and fly away from the eye (-z here): ' + frames.map((q) => q.z.toFixed(3)).join(' '));
  for (const f of frames) { assert.equal(f.whole[3], 5); assert.equal(+f.whole[0].toFixed(5), 0.3); assert.equal(f.whole[1], 0); }
  assert.ok(cards.stats().swallowed >= 5, 'the shot card\'s later puts drew nothing');
  cards.dispose();
});

test('the finish can change live: new geometry, the same instance buffers, still one mesh', () => {
  const cards = createCards({ THREE, texture: tex(), finish: 'glass' });
  const before = cards.mesh.geometry;
  const aC = before.getAttribute('aC');
  cards.begin(); cards.put(V(0, 0, -1), V(1, 0, 0), V(0, 1, 0), V(0, 0, 1), 1, 0, 1, 0, 0, null); cards.end();
  cards.setFinish('block');
  assert.equal(cards.finish, 'block');
  assert.notEqual(cards.mesh.geometry, before);
  assert.equal(cards.mesh.geometry.getAttribute('aC'), aC);
  assert.equal(cards.mesh.geometry.instanceCount, 1);
  assert.equal(cards.mesh.geometry.getAttribute('position').count, deckArrays('block').kind.length);
  cards.dispose();
});

test('the inner carousel stays inside the film and turns; droplets follow the Descent count, fewer in low motion', () => {
  const R = 0.26, p = { x: 0, y: 0, z: 0, yaw: 0, s: 0 };
  for (let k = 0; k < 3; k++) {
    innerPlace(k, 3, R, 0.7, p);
    const reach = Math.hypot(p.x, p.y, p.z) + p.s * Math.hypot(CARD.hw, CARD.hh);
    assert.ok(reach < R, 'inside the film: ' + reach.toFixed(3));
    assert.ok(Math.abs(p.yaw) <= LOOK.yawRad + 1e-9);
  }
  const a = innerPlace(0, 2, R, 0, { x: 0, y: 0, z: 0, yaw: 0, s: 0 }), b = innerPlace(0, 2, R, 1, { x: 0, y: 0, z: 0, yaw: 0, s: 0 });
  assert.notEqual(a.x, b.x);
  assert.equal(dropletCount(1), DROPLETS.perPop);
  assert.equal(dropletCount(0.5), Math.ceil(DROPLETS.perPop * 0.6));
  assert.equal(dropletCount(0), 0);
});

/** A stand-in for play/index.js's per-frame bubble writing: the live ones first, the rest cleared. */
function writeBubbles(kit, list, dt) {
  const g = kit.mesh.geometry;
  const bub = g.getAttribute('aBub').array, look = g.getAttribute('aLook').array, tint = g.getAttribute('aTint').array;
  let n = 0;
  for (const b of list) {
    bub.set([b.x, b.y, b.z, b.w], n * 4); look.set([b.a, b.phase, 0, 0], n * 4); tint.set([1, 0.5, 0.8], n * 3); n++;
  }
  for (let k = n; k < look.length / 4; k++) look[k * 4] = 0;
  kit.shared.uTime.value += dt;
}

test('the bubble look reads its faces and glyphs from one-level atlases, shows each bubble its own pictures, and breaks it into droplets at the pop', () => {
  const kit = createBubbles({ THREE, palette: null, createCanvas: canvas, loadImage: (url, cb) => cb(null) });
  // the square's cause is gone: no mip chain in either atlas the film reads inside its branch
  for (const t of [kit.sprites.texture, kit.glyphs.texture]) {
    assert.equal(t.generateMipmaps, false);
    assert.equal(t.minFilter, THREE.LinearFilter);
    assert.equal(t.magFilter, THREE.LinearFilter);
  }
  assert.ok(kit.uniforms.uLabelOn.value > 0.5, 'the glyphs are on');
  assert.equal(kit.uniforms.uHasMap.value, 0, 'no sprite loaded here (the stand-in loader fails), so no face yet');
  const scene = new THREE.Scene(); const field = new THREE.Group(); scene.add(field); field.add(kit.mesh);
  // stand-ins for the pictures and the cards the link would hold
  const lent = new Set();
  const pics = { justLent: [], isLent: (l) => lent.has(l) };
  linkOf(THREE).pictures = pics;
  const inner = [];
  const cards = { flying: new Set(), putInner: (c, r, u, s, layer, fade) => { inner.push({ c: { ...c }, s, layer, fade }); return true; } };
  // frame 1: a bubble is born and lends two pictures
  pics.justLent.push(4, 7); lent.add(4); lent.add(7);
  const b = { x: 0.3, y: 0.4, z: -3.5, w: 0.26 / 0.47, a: 0.4, phase: 0.123 };
  writeBubbles(kit, [b], 0.016);
  kit.solid.fill(cards);
  assert.deepEqual(inner.map((q) => q.layer).sort(), [4, 7], 'its own two pictures inside it');
  for (const q of inner) assert.ok(Math.hypot(q.c.x - b.x, q.c.y - b.y, q.c.z - b.z) < 0.26, 'inside the film');
  // frame 2: another bubble, no new pictures; the first keeps its two
  pics.justLent.length = 0; inner.length = 0;
  const b2 = { x: -0.5, y: 0.2, z: -3.8, w: 0.24 / 0.47, a: 0.2, phase: 0.77 };
  b.a = 1;
  writeBubbles(kit, [b, b2], 0.016);
  kit.solid.fill(cards);
  assert.deepEqual(inner.map((q) => q.layer).sort(), [4, 7]);
  // frame 3: it pops (its pictures fly whole): no inner cards, droplets written into the free slots
  inner.length = 0;
  cards.flying.add(4); cards.flying.add(7);
  writeBubbles(kit, [b, b2], 0.016);
  kit.solid.fill(cards);
  assert.equal(inner.length, 0, 'the cards left with the pop');
  const st = kit.solid.stats();
  assert.equal(st.pops, 1);
  assert.equal(st.drops, hitDropletCount(1, false), 'the film breaks into droplets');
  // frame 4: the play lane no longer draws it: its ghost swells and flares in a free slot, and the droplets are film
  // spheres in slots after it, small, near where it was, fading in
  cards.flying.clear();
  const free = () => {
    const g = kit.mesh.geometry, look = g.getAttribute('aLook').array, bub = g.getAttribute('aBub').array;
    const out = { drops: [], ghosts: [] };
    for (let i = 1; i < SLOTS; i++) {
      if (!(look[i * 4] > 0)) continue;
      const rec = { x: bub[i * 4], y: bub[i * 4 + 1], z: bub[i * 4 + 2], w: bub[i * 4 + 3] };
      (rec.w < 0.1 ? out.drops : out.ghosts).push(rec);
    }
    return out;
  };
  writeBubbles(kit, [b2], 0.05);
  kit.solid.fill(cards);
  const f4 = free();
  assert.equal(f4.ghosts.length, 1, 'its ghost');
  assert.ok(f4.ghosts[0].w > b.w * (kit.seenK || 1), 'swelling');   // pass 24 (BUBBLE): from the seen ball (seenK of the hit ball in 3D)
  assert.ok(f4.ghosts[0].w < b.w * (kit.seenK || 1) * 1.25, 'and only a little (pass 24: a ghost that swelled far read as a big ring)');
  assert.equal(f4.drops.length, hitDropletCount(1, false));
  const R = 0.26;
  for (const d of f4.drops) assert.ok(Math.hypot(d.x - b.x, d.y - b.y, d.z - b.z) < R + 0.1, 'on the film');
  writeBubbles(kit, [b2], 0.05);
  kit.solid.fill(cards);
  const f5 = free();
  const mz = (l) => l.reduce((a, d) => a + d.z, 0) / l.length;
  assert.ok(mz(f5.drops) < mz(f4.drops), 'they fly away from the face (-z here)');
  // past their life they are gone, and so is the ghost
  for (let k = 0; k < 20; k++) { writeBubbles(kit, [b2], 0.1); kit.solid.fill(cards); }
  assert.equal(kit.solid.stats().dropsLive, 0);
  assert.equal(free().ghosts.length, 0);
  kit.dispose();
  assert.equal(linkOf(THREE).bubbles, null);
});
