// node --test dome/cut/tests/solid-targets.test.mjs   lane TARGETS (round 4): the shot card's pieces (play/targetShatter.js),
// the box the vertex shader collapses each piece onto, the bubbles' kinds and bursts (play/bubbleLook.js,
// play/targetLook.js), the flash cards' flourish, and THE RULE ABOVE ALL RULES for the look: a card or a bubble hit
// in its first frame, far away, travelling and in its last frame breaks where it was seen. Three.js in node, no browser.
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
const { PLAY, createCut } = await import('../core/contract.js');
const S = await import('../play/targetShatter.js');
const T = await import('../play/targetLook.js');
const { DECK, deckArrays, deckSpec } = await import('../play/deck.js');
const { createCards, DECK_CAP } = await import('../play/cards.js');
const { createBubbles, faceOf, SLOTS } = await import('../play/bubbleLook.js');
const { createPictures } = await import('../play/pictures.js');
const { linkOf } = await import('../play/solidLink.js');
const { KIND_LOOKS, cellOf } = await import('../../air/kinds.js');

const V = (x, y, z) => ({ x, y, z });
const tex = () => new THREE.DataArrayTexture(new Uint8Array(4 * 4 * 4 * 2), 4, 4, 2);
const wait = (ms) => new Promise((r) => setTimeout(r, ms));
const pieces = () => { const o = []; for (let i = 0; i < 16; i++) o.push(S.makePiece()); return o; };

// ---- the pieces ------------------------------------------------------------------------------------------------------
test('the pieces tile the card exactly: every point of the face is in one piece, small ones round the hit, more on a perfect', () => {
  for (const [hx, hy, w] of [[0, 0, 6], [0.7, -0.8, 8], [-0.95, 0.95, 6], [0.3, 0.1, 5]]) {
    const out = pieces();
    const n = S.shardPlan(hx, hy, w, S.seeded(17 + w), 1, out);
    // a hit in a corner leaves the wedges that point off the card empty
    assert.ok(n >= Math.min(w + 1, 5) && n <= 2 * w, `${n} pieces for ${w} wedges`);
    const area = out.slice(0, n).reduce((a, p) => a + p.area, 0);
    assert.ok(Math.abs(area - 4 * S.ASPECT) < 1e-9, 'the areas add up to the face');
    for (let j = 0; j < 40; j++) {
      for (let i = 0; i < 30; i++) {
        const X = -1 + (i + 0.37) / 15, Y = -1 + (j + 0.61) / 20;
        let k = 0;
        for (let q = 0; q < n; q++) if (S.inPiece(X, Y, hx, hy, out[q])) k++;
        assert.equal(k, 1, `point ${X.toFixed(2)},${Y.toFixed(2)} in ${k} pieces`);
      }
    }
    // the inner pieces are the small ones, round the hit
    const inner = out.slice(0, n).filter((p) => p.inner), outer = out.slice(0, n).filter((p) => !p.inner);
    const mean = (l) => l.reduce((a, p) => a + p.area, 0) / Math.max(1, l.length);
    assert.ok(mean(inner) < mean(outer));
  }
  assert.ok(S.wedgesFor(true, 0) > S.wedgesFor(false, 0), 'a perfect breaks into more');
  assert.ok(S.wedgesFor(true, S.SHATTER.busyAt) < S.wedgesFor(false, 0), 'fewer when the air is full');
});

test('each piece\'s box holds the piece with its jag, so collapsing the card onto it loses nothing', () => {
  const out = pieces();
  const hx = 0.25, hy = -0.35;
  const n = S.shardPlan(hx, hy, 8, S.seeded(3), 1, out);
  const TAU = Math.PI * 2;
  for (let q = 0; q < n; q++) {
    const p = out[q];
    // a point in the piece as the shader sees it may sit off the plain wedge by up to half the jag in angle and radius
    for (let j = 0; j < 80; j++) {
      for (let i = 0; i < 60; i++) {
        const X = -1 + (i + 0.5) / 30, Y = -1 + (j + 0.5) / 40;
        const qx = (X - hx) * S.ASPECT, qy = Y - hy;
        const rad = Math.hypot(qx, qy);
        let d = (Math.atan2(qy, qx) - (p.a0 - S.SHATTER.jagA / 2)) % TAU; if (d < 0) d += TAU;
        const inWide = d < p.w + S.SHATTER.jagA && rad >= p.r0 - S.SHATTER.jagR / 2 && rad < p.r1 + S.SHATTER.jagR / 2;
        if (!inWide) continue;
        assert.ok(X >= p.bx0 - 1e-9 && X <= p.bx1 + 1e-9 && Y >= p.by0 - 1e-9 && Y <= p.by1 + 1e-9, `piece ${q} point ${X.toFixed(2)},${Y.toFixed(2)} outside its box`);
      }
    }
  }
});

/** 2D: is point p inside triangle a b c (either winding, a hair of slack)? */
function inTri(px, py, a, b, c) {
  const s = (ax, ay, bx, by) => (bx - ax) * (py - ay) - (by - ay) * (px - ax);
  const d1 = s(a[0], a[1], b[0], b[1]), d2 = s(b[0], b[1], c[0], c[1]), d3 = s(c[0], c[1], a[0], a[1]);
  const e = 1e-12;
  return (d1 >= -e && d2 >= -e && d3 >= -e) || (d1 <= e && d2 <= e && d3 <= e);
}

test('collapsed onto a box, the picture and the frame front still cover the whole box, and the picture keeps its uv', () => {
  for (const fin of ['block', 'glass']) {
    const a = deckArrays(fin);
    const d = deckSpec(fin);
    const front = d.front;
    const boxes = [[-0.4, -0.2, 0.3, 0.7], [0.5, -1, 1, -0.3], [-1, 0.8, 1, 1], [-0.2, -0.2, 0.2, 0.2], [0.85, 0.1, 1, 0.6]];
    for (const B of boxes) {
      const bx0 = B[0] * DECK.hw, by0 = B[1] * DECK.hh, bx1 = B[2] * DECK.hw, by1 = B[3] * DECK.hh;
      const tri = { pic: [], frame: [] }, orig = { pic: [], frame: [] };
      for (let t = 0; t < a.index.length; t += 3) {
        const vs = [], os = [];
        let kind = -1, z = 0;
        for (let e = 0; e < 3; e++) {
          const i = a.index[t + e];
          let x = a.anchor[i * 2] * d.picHW + a.position[i * 3], y = a.anchor[i * 2 + 1] * d.picHH + a.position[i * 3 + 1];
          os.push([x, y]);
          x = Math.min(bx1, Math.max(bx0, x)); y = Math.min(by1, Math.max(by0, y));
          if (a.kind[i] === 1) {
            x = Math.min(d.picHW, Math.max(-d.picHW, x)); y = Math.min(d.picHH, Math.max(-d.picHH, y));
            // the uv the vertex shader gives it, and the picture there
            const u = x / d.picHW * 0.5 + 0.5, v = y / d.picHH * 0.5 + 0.5;
            assert.ok(u >= -1e-9 && u <= 1 + 1e-9 && v >= -1e-9 && v <= 1 + 1e-9);
          }
          kind = a.kind[i]; z = a.position[i * 3 + 2];
          vs.push([x, y]);
        }
        if (kind === 1) { tri.pic.push(vs); orig.pic.push(os); }
        else if (Math.abs(z - front) < 1e-9) { tri.frame.push(vs); orig.frame.push(os); }
      }
      const covered = (list, x, y) => list.some((v) => inTri(x, y, v[0], v[1], v[2]));
      let checked = 0;
      for (let j = 1; j < 30; j++) {
        for (let i = 1; i < 30; i++) {
          const x = bx0 + (bx1 - bx0) * i / 30, y = by0 + (by1 - by0) * j / 30;
          // where the whole card shows its face (picture or frame front), the collapsed one shows a face too, anywhere a
          // piece can be: at least BOX_PAD - 1 fine cells inside each box edge that is not the card's own border (the
          // line between picture and frame moves right at a box edge, see targetShatter.js)
          const mx = (S.BOX_PAD - 1) * (2 / 48) * DECK.hw, my = (S.BOX_PAD - 1) * (2 / 64) * DECK.hh;
          const clear = (B[0] <= -1 || x > bx0 + mx) && (B[2] >= 1 || x < bx1 - mx) && (B[1] <= -1 || y > by0 + my) && (B[3] >= 1 || y < by1 - my);
          if (clear && (covered(orig.pic, x, y) || covered(orig.frame, x, y))) {
            checked++;
            assert.ok(covered(tri.pic, x, y) || covered(tri.frame, x, y), `${fin} box ${B} hole at ${x.toFixed(3)},${y.toFixed(3)}`);
          }
          // and inside the picture, well away from the box's edges, it is still the picture
          const inner = x > bx0 + 0.012 && x < bx1 - 0.012 && y > by0 + 0.012 && y < by1 - 0.012;
          if (inner && covered(orig.pic, x, y)) assert.ok(covered(tri.pic, x, y), `${fin} box ${B} picture lost at ${x.toFixed(3)},${y.toFixed(3)}`);
        }
      }
      assert.ok(checked > 120, 'enough of the box checked: ' + checked);
    }
  }
});

test('a piece flies outward from the hit and away from the eye, falls, turns, and is gone at the end of its life', () => {
  const out = pieces();
  const n = S.shardPlan(0.1, 0.2, 8, S.seeded(9), 1, out);
  const base = { c: V(0, 0, -2), r: V(1, 0, 0), u: V(0, 1, 0), f: V(0, 0, 1), s: 0.8, hw: DECK.hw, hh: DECK.hh };
  const oc = V(0, 0, 0), orr = V(0, 0, 0), ou = V(0, 0, 0);
  const at = (p, age) => { const fade = S.pieceAt(p, age, base, 0.1, 0.2, 1, oc, orr, ou); return { fade, c: { ...oc }, r: { ...orr }, u: { ...ou } }; };
  for (let q = 0; q < n; q++) {
    const p = out[q];
    const a0 = at(p, 0), aH = at(p, S.SHATTER.holdS * 0.9), a1 = at(p, 0.3), a2 = at(p, 0.6);
    // the piece's middle, in the field
    const mid = (s) => ({ x: s.c.x + s.r.x * p.gx * DECK.hw * 0.8 + s.u.x * p.gy * DECK.hh * 0.8, y: s.c.y + s.r.y * p.gx * DECK.hw * 0.8 + s.u.y * p.gy * DECK.hh * 0.8, z: s.c.z + s.r.z * p.gx * DECK.hw * 0.8 + s.u.z * p.gy * DECK.hh * 0.8 });
    const m0 = mid(a0), mH = mid(aH), m1 = mid(a1), m2 = mid(a2);
    assert.ok(Math.hypot(mH.x - m0.x, mH.y - m0.y, mH.z - m0.z) < 1e-9, 'it holds still first');
    assert.ok(m1.z < m0.z && m2.z < m1.z, 'away from the eye');
    const outward = (m2.x - m0.x) * p.dx * S.ASPECT + (m2.y - m0.y + 0.5 * S.SHATTER.gravity * (0.6 - S.SHATTER.holdS) ** 2) * p.dy;
    assert.ok(outward > 0, 'outward from the hit');
    assert.ok(Math.abs(a2.r.x * a2.u.x + a2.r.y * a2.u.y + a2.r.z * a2.u.z) < 1e-9, 'it turns rigidly');
    assert.equal(a0.fade, 1);
    assert.ok(a2.fade < 1 && a2.fade > 0, 'burning');
    assert.equal(at(p, S.SHATTER.lifeS).fade, 0, 'gone');
  }
  // never at the face, whatever the hit and the throw, on a card high up, turned and tilted toward the eye: each
  // piece's middle ends its life farther from the eye than it began (it falls with weight, but the throw is away)
  const eye = V(0, 0, 0);
  const c2 = V(0.8, 0.9, -1.6);
  let f2 = V(-c2.x, -c2.y, -c2.z); const fl = Math.hypot(f2.x, f2.y, f2.z); f2 = V(f2.x / fl, f2.y / fl, f2.z / fl);
  let r2 = V(f2.z, 0, -f2.x); const rl = Math.hypot(r2.x, r2.z); r2 = V(r2.x / rl, 0, r2.z / rl);
  const u2 = V(f2.y * r2.z, f2.z * r2.x - f2.x * r2.z, -f2.y * r2.x);
  const tilted = { c: c2, r: r2, u: u2, f: f2, s: 1, hw: DECK.hw, hh: DECK.hh };
  for (let s = 1; s < 40; s++) {
    const o2 = pieces();
    const k = S.shardPlan(Math.sin(s) * 0.9, Math.cos(s * 1.3) * 0.9, 8, S.seeded(s), 1, o2);
    for (let q = 0; q < k; q++) {
      const p = o2[q];
      const distAt = (age) => {
        S.pieceAt(p, age, tilted, 0, 0, 2, oc, orr, ou);
        const mx = oc.x + (orr.x * p.gx * DECK.hw + ou.x * p.gy * DECK.hh), my = oc.y + (orr.y * p.gx * DECK.hw + ou.y * p.gy * DECK.hh), mz = oc.z + (orr.z * p.gx * DECK.hw + ou.z * p.gy * DECK.hh);
        return Math.hypot(mx - eye.x, my - eye.y, mz - eye.z);
      };
      const d0 = distAt(0);
      assert.ok(distAt(0.3) > d0, `piece ${q} of hit ${s} came nearer the eye early on`);
      assert.ok(distAt(S.SHATTER.lifeS - 0.01) > d0, `piece ${q} of hit ${s} ended nearer the eye`);
    }
  }
});

// ---- the hits on cards: THE RULE ABOVE ALL RULES -------------------------------------------------------------------
function deck() {
  const cut = createCut();
  const field = new THREE.Group();
  const cards = createCards({ THREE, texture: tex(), cut });
  field.add(cards.mesh);
  return { cut, field, cards };
}
const pieceCount = (cards) => { const g = cards.mesh.geometry, b = g.getAttribute('aBand'); let k = 0; for (let i = 0; i < g.instanceCount; i++) if (b.getW(i) > 0.5) k++; return k; };
const R0 = V(1, 0, 0), U0 = V(0, 1, 0), F0 = V(0, 0, 1);

test('a card shot in its very first frame shatters where it was drawn, also when the shot came before its first put', () => {
  // the shot is resolved against what was drawn: the card's first put, then the 'cut' in the same frame's update
  let { cut, cards } = deck();
  cards.begin(); cards.put(V(0.1, 0.3, -4.4), R0, U0, F0, PLAY.cardGrow[0], 3, 1, 0, 0.2, null); cards.end();
  cut.emit('cut', { id: 'c1', onBeat: true, point: V(0.12, 0.33, -4.4) });
  cards.begin(); cards.put(V(0.1, 0.3, -4.45), R0, U0, F0, PLAY.cardGrow[0], 3, 1, 0, 0.2, null); cards.end();
  assert.equal(cards.stats().hits, 1); assert.equal(cards.stats().beatHits, 1);
  assert.ok(pieceCount(cards) >= 2 * S.SHATTER.wedges.on - 2, 'a perfect\'s pieces: ' + pieceCount(cards));
  cards.dispose();
  // the shot arrived before the card was ever put (a race between the update and the deck): it waits for the first put
  ({ cut, cards } = deck());
  cut.emit('cut', { id: 'c2', onBeat: false, point: V(-0.5, 0.2, -4.2) });
  cards.begin(); cards.put(V(-0.5, 0.21, -4.2), R0, U0, F0, PLAY.cardGrow[0], 4, 1, 0, 0.2, null); const n = cards.end();
  assert.equal(cards.stats().hits, 1);
  assert.equal(cards.stats().firstFrameHits, 1);
  assert.equal(n, pieceCount(cards), 'only its pieces drew, never the whole card');
  cards.dispose();
});

test('a card shot far out, travelling, at arm\'s length and in its very last frame (the edge pop) shatters from its drawn pose', async () => {
  const cases = [
    { name: 'far', c: V(0.6, 0.9, -4.6), s: PLAY.cardGrow[0], pop: 0 },
    { name: 'near', c: V(-0.1, -0.05, -0.55), s: 1, pop: 0 },
    { name: 'last frame', c: V(0.05, -0.02, -0.6), s: 1, pop: 0.97 },
  ];
  for (const k of cases) {
    const { cut, cards } = deck();
    cards.begin(); cards.put(k.c, R0, U0, F0, k.s, 6, 1, 0, 0.5, null, k.pop); cards.end();
    // where it was DRAWN (the tumble turns it a little, the edge pop swells it and brings it toward the eye)
    const g = cards.mesh.geometry, c = g.getAttribute('aC'), r = g.getAttribute('aR'), u = g.getAttribute('aU');
    const dc = V(c.getX(0), c.getY(0), c.getZ(0)), dr = V(r.getX(0), r.getY(0), r.getZ(0)), du = V(u.getX(0), u.getY(0), u.getZ(0)), ds = c.getW(0);
    const hx = 0.3, hy = -0.2;
    const hitAt = V(dc.x + (dr.x * hx * DECK.hw + du.x * hy * DECK.hh) * ds, dc.y + (dr.y * hx * DECK.hw + du.y * hy * DECK.hh) * ds, dc.z + (dr.z * hx * DECK.hw + du.z * hy * DECK.hh) * ds);
    cut.emit('cut', { id: k.name, onBeat: false, point: hitAt });
    cards.begin(); cards.end();   // the play lane stopped putting it: the pieces carry on alone
    assert.equal(cards.stats().hits, 1, k.name);
    const sh = g.getAttribute('aShard');
    assert.ok(Math.abs(sh.getX(0) - hx) < 1e-4 && Math.abs(sh.getY(0) - hy) < 1e-4, k.name + ': from the hit point ' + sh.getX(0) + ',' + sh.getY(0));
    assert.ok(Math.abs(c.getZ(0) - dc.z) < 0.05, k.name + ': where it was drawn');
    assert.ok(Math.abs(c.getW(0) - ds) < 1e-6, k.name + ': at the size it was drawn');
    cards.dispose();
  }
  // travelling: it moves every frame; the shot meets it where it is now, and the pieces start there
  const { cut, cards } = deck();
  let z = -4.5;
  for (let f = 0; f < 6; f++) { cards.begin(); cards.put(V(0.2, 0.1, z), R0, U0, F0, 0.7, 2, 1, 0, 0.5, null); cards.end(); z += 0.4; await wait(5); }
  const now = z - 0.4;
  cut.emit('cut', { id: 'trav', onBeat: false, point: V(0.2, 0.1, now) });
  cards.begin(); cards.end();
  const c = cards.mesh.geometry.getAttribute('aC');
  assert.equal(cards.stats().hits, 1);
  assert.ok(Math.abs(c.getZ(0) - now) < 0.05, 'the pieces start where it was last drawn: ' + c.getZ(0).toFixed(3) + ' vs ' + now.toFixed(3));
  cards.dispose();
});

test('a generous shot a little off the card still breaks it; a shot at nothing breaks nothing and is forgotten', () => {
  const { cut, cards } = deck();
  cards.begin(); cards.put(V(0, 0, -4), R0, U0, F0, 0.5, 1, 1, 0, 0.5, null); cards.put(V(1.2, 0, -4), R0, U0, F0, 0.5, 2, 1, 0, 0.5, null); cards.end();
  // the play lane's cone: a point beside the left card's edge, nearer it than the other
  cut.emit('cut', { id: 'a', onBeat: false, point: V(-DECK.hw * 0.5 - 0.15, 0, -4) });
  cards.begin(); cards.put(V(1.2, 0, -4), R0, U0, F0, 0.5, 2, 1, 0, 0.5, null); cards.end();
  assert.equal(cards.stats().hits, 1);
  const sh = cards.mesh.geometry.getAttribute('aShard');
  assert.ok(sh.getX(1) <= -0.999, 'clamped to the card\'s left edge');
  // a shot far from every card
  cut.emit('cut', { id: 'b', onBeat: false, point: V(0, 3, -4) });
  for (let f = 0; f < 5; f++) { cards.begin(); cards.put(V(1.2, 0, -4), R0, U0, F0, 0.5, 2, 1, 0, 0.5, null); cards.end(); }
  assert.equal(cards.stats().hits, 1);
  assert.equal(cards.stats().unmatched, 1);
  cards.dispose();
});

test('the pieces wear their picture until they are gone: a layer given back while they fly is held (credit kept), then freed; a new card on it is drawn', async () => {
  // pictures.js for real, with the network and the decoder stubbed
  const saved = { fetch: globalThis.fetch, cib: globalThis.createImageBitmap };
  globalThis.fetch = async () => ({ ok: true, blob: async () => ({}) });
  globalThis.createImageBitmap = async () => ({ width: 576, height: 768, close() {} });
  let id = 0;
  const media = { items: [1], released: [], pick: async () => [{ id: 'm' + (++id), url: '/x.jpg' }], release(k) { this.released.push(k); } };
  const { cut, cards } = deck();
  const pics = createPictures({ THREE, media });
  for (let k = 0; k < 6 && pics.ready < 1; k++) { pics.frame(); await wait(5); }
  assert.ok(pics.ready >= 1, 'a picture ready');
  const lent = pics.lend();
  const slot = lent.layer;
  const tick = async (n, put) => { for (let k = 0; k < n; k++) { pics.frame(); cards.begin(); if (put) cards.put(V(0, 0, -1), R0, U0, F0, 1, slot, 1, 0, 0.5, null); cards.end(); await wait(12); } };
  await tick(1, true);
  cut.emit('cut', { id: 'x', onBeat: false, point: V(0, 0, -1) });
  await tick(1, false);
  assert.equal(cards.holds(slot), true, 'its pieces fly');
  // the play lane is done with the card at once: the layer is held, its credit hold kept
  pics.giveBack(slot);
  assert.equal(pics.stats().heldNow, 1);
  assert.ok(!media.released.includes('m1'), 'the "via Scrolller" hold is kept while the pieces show it');
  for (let k = 0; k < 4; k++) { const l = pics.lend(); if (l) assert.notEqual(l.layer, slot, 'never lent again while held'); }
  await tick(Math.ceil(S.SHATTER.lifeS / 0.012) + 20, false);
  assert.equal(cards.holds(slot), false, 'the pieces are gone');
  assert.equal(pics.stats().heldNow, 0, 'and the layer is free');
  assert.ok(media.released.includes('m1'), 'its credit hold let go');
  // a record the play lane still puts for the shot card draws nothing; once the layer is lent anew, its card draws
  cards.begin(); cards.put(V(0, 0, -1), R0, U0, F0, 1, slot, 1, 0, 0.5, null); assert.equal(cards.end(), 0, 'the old card\'s record draws nothing');
  cards.relent(slot);
  cards.begin(); cards.put(V(0, 0, -1), R0, U0, F0, 1, slot, 1, 0, 0.5, null); assert.equal(cards.end(), 1, 'a new card wearing it is drawn');
  cards.dispose(); pics.dispose();
  globalThis.fetch = saved.fetch; globalThis.createImageBitmap = saved.cib;
});

test('cards born at a bubble pop leave with a flourish: shootable and visible from their first frame, a turn and a small overshoot', () => {
  const { cut, cards } = deck();
  cut.emit('pop', { id: 'b1', kind: 'flash', point: V(0.3, 0.6, -4.1), onBeat: true });
  cards.begin(); cards.put(V(0.32, 0.6, -4.2), R0, U0, F0, 0.5, 7, 1, 0, 0.5, null); cards.end();
  assert.equal(cards.stats().flourishes, 1);
  const c = cards.mesh.geometry.getAttribute('aC'), r = cards.mesh.geometry.getAttribute('aR');
  assert.ok(c.getW(0) >= 0.5 * T.TARGET.flourishFrom - 1e-9, 'never smaller than flourishFrom of its size');
  assert.ok(r.getX(0) > 0.9, 'its picture faces the eye in its first frame');
  // a card born far from any pop has none
  cards.begin(); cards.put(V(0.32, 0.6, -4.2), R0, U0, F0, 0.5, 7, 1, 0, 0.5, null); cards.put(V(-2, 0, -4), R0, U0, F0, 0.5, 8, 1, 0, 0.5, null); cards.end();
  assert.equal(cards.stats().flourishes, 1);
  // the look over its life: one turn, an overshoot, settled at the end; none of the turn in low motion
  const L = (a, m) => ({ ...T.flourishLook(a, m) });
  assert.equal(L(0, 1).scale, T.TARGET.flourishFrom);
  let peak = 0; for (let a = 0; a <= T.TARGET.flourishS; a += 0.01) peak = Math.max(peak, L(a, 1).scale);
  assert.ok(peak > 1.05 && peak <= T.TARGET.flourishPeak + 1e-9);
  assert.equal(L(T.TARGET.flourishS, 1).scale, 1); assert.equal(L(T.TARGET.flourishS, 1).flip, 0);
  assert.equal(L(0.1, 0.5).flip, 0);
  cards.dispose();
});

// ---- the bubbles -----------------------------------------------------------------------------------------------------
function writeBubbles(kit, list, dt, baseTint) {
  const g = kit.mesh.geometry;
  const bub = g.getAttribute('aBub').array, look = g.getAttribute('aLook').array, tint = g.getAttribute('aTint').array;
  let n = 0;
  for (const b of list) { bub.set([b.x, b.y, b.z, b.w], n * 4); look.set([b.a, b.phase, 0, 0], n * 4); tint.set(baseTint.map((v) => v * (b.bright || 1)), n * 3); n++; }
  for (let k = n; k < look.length / 4; k++) look[k * 4] = 0;
  kit.shared.uTime.value += dt;
}
function bubbleKit(bubble) {   // pass 23 (BUBBLE): bubble flat for the pass 22 face checks
  const cut = createCut();
  const kit = createBubbles({ THREE, palette: null, createCanvas: canvas, loadImage: (url, cb) => cb(null), cut, bubble });
  const scene = new THREE.Scene(); const field = new THREE.Group(); scene.add(field); field.add(kit.mesh);
  const fx = { bursts: [], burst(b) { this.bursts.push({ ...b }); } };
  linkOf(THREE).fx = fx;
  linkOf(THREE).pictures = { justLent: [], isLent: () => false };
  const cards = { flying: new Set(), putInner: () => true, notePop() { this.pops = (this.pops || 0) + 1; } };
  linkOf(THREE).cards = cards;
  const base = kit.tones().kinds.flash;
  return { cut, kit, fx, cards, base };
}

test('each bubble wears its kind: the DtRH face, tint and glyph of the bubble that does the same thing, from the live list', () => {
  const { cut, kit, cards, base } = bubbleKit('flat');
  const kinds = T.KINDS;
  const list = kinds.map((k, i) => ({ x: -1.2 + i * 0.8, y: 0.5, z: -4, w: 0.4 / 0.47, a: 1, phase: 0.1 + i * 0.2, bright: 1.3 }));
  cut.live.bubbles.n = list.length;
  list.forEach((b, i) => { const L = cut.live.bubbles.list[i]; L.id = 'b' + i; L.kind = kinds[i]; L.pos.x = b.x; L.pos.y = b.y + 0.02; L.pos.z = b.z; L.r = 0.4; });
  writeBubbles(kit, list, 0.016, base);
  kit.solid.fill(cards);
  const g = kit.mesh.geometry, look = g.getAttribute('aLook').array, tint = g.getAttribute('aTint').array, lab = g.getAttribute('aLabel').array;
  const tones = kit.tones().kinds;
  const seen = new Set();
  kinds.forEach((k, i) => {
    const row = T.KIND_ROW[k];
    assert.equal(look[i * 4 + 2], cellOf(row), k + ' face cell');
    seen.add(look[i * 4 + 2]);
    // its own tone, times the brightness the play lane gave it (1.3 here)
    const t = tones[row];
    for (let c = 0; c < 3; c++) assert.ok(Math.abs(tint[i * 3 + c] - Math.min(2, t[c] * 1.3)) < 1e-6, k + ' tint');
    assert.equal(lab[i * 4 + 2] > 0, !!KIND_LOOKS[row].label, k + ' glyph');
  });
  assert.equal(seen.size, 4, 'four different faces');
  assert.deepEqual(kit.solid.stats().kindFrom, { live: 4, spawn: 0, rotation: 0, late: 0 });
  // the spiral's face turns
  const spiralSlot = kinds.indexOf('spiral');
  const before = look[spiralSlot * 4 + 3];
  writeBubbles(kit, list, 0.5, base); kit.solid.fill(cards);
  assert.notEqual(look[spiralSlot * 4 + 3], before);
  assert.equal(faceOf('glitch').row, 'glitch');
  kit.dispose();
});

test('a bubble the play lane lists a frame late still wears its own kind from the second frame on', () => {
  const { cut, kit, cards, base } = bubbleKit();
  const b = { x: 0.2, y: 0.4, z: -4.2, w: 0.4 / 0.47, a: 0.03, phase: 0.55 };
  writeBubbles(kit, [b], 0.016, base); kit.solid.fill(cards);   // its first frame: not listed yet, a stand-in face
  cut.live.bubbles.n = 1; Object.assign(cut.live.bubbles.list[0], { id: 'b9', kind: 'glitch' }); Object.assign(cut.live.bubbles.list[0].pos, { x: b.x, y: b.y, z: b.z });
  writeBubbles(kit, [b], 0.016, base); kit.solid.fill(cards);
  assert.equal(kit.solid.kindOf(Math.fround(b.phase)), 'glitch');
  const look = kit.mesh.geometry.getAttribute('aLook').array;
  assert.equal(look[2], cellOf('glitch'), 'the glitch face');
  kit.dispose();
});

test('a bubble shot in its first frame, far, and in its last fading frame bursts from the hit point in its kind; a perfect is richer', () => {
  const { cut, kit, fx, cards, base } = bubbleKit();
  const b = { x: 0.4, y: 0.8, z: -4.6, w: 0.4 / 0.47, a: 0.05, phase: 0.31 };   // its first frame: barely in
  cut.emit('spawn', { id: 'b1', at: 0, popAt: 0.42, point: V(b.x, b.y, b.z), kind: 'glitch' });
  writeBubbles(kit, [b], 0.016, base); kit.solid.fill(cards);
  assert.equal(kit.solid.kindOf(Math.fround(b.phase)), 'glitch', 'from the spawn event');
  cut.emit('pop', { id: 'b1', kind: 'glitch', t: 0.1, err: 0.3, onBeat: false, point: V(b.x - 0.1, b.y, b.z + 0.36), hand: 'right', by: 'shot' });
  assert.equal(fx.bursts.length, 1);
  assert.equal(fx.bursts[0].kind, 'glitch');
  assert.ok(Math.abs(fx.bursts[0].px - (b.x - 0.1)) < 1e-9, 'from the hit point');
  assert.equal(cards.pops, 1, 'the deck is told (a flash bubble\'s cards leave with a flourish)');
  // the last frame: a spiral fading out, shot as it goes
  const c = { x: -0.9, y: 0.2, z: -3.9, w: 0.38 / 0.47, a: 0.02, phase: 0.77 };
  cut.live.bubbles.n = 1; Object.assign(cut.live.bubbles.list[0], { id: 'b2', kind: 'spiral' }); Object.assign(cut.live.bubbles.list[0].pos, { x: c.x, y: c.y, z: c.z });
  writeBubbles(kit, [c], 0.016, base); kit.solid.fill(cards);
  cut.emit('pop', { id: 'b2', kind: 'spiral', onBeat: true, point: V(c.x, c.y, c.z + 0.3), by: 'shot' });
  assert.equal(fx.bursts.length, 2);
  assert.equal(fx.bursts[1].kind, 'spiral'); assert.equal(fx.bursts[1].onBeat, true);
  // a shot whose bubble this look never saw (it was gone the same frame): it still bursts where it was hit
  cut.emit('pop', { id: 'b3', kind: 'subliminal', onBeat: false, point: V(2, 1, -4) });
  assert.equal(fx.bursts.length, 3);
  assert.equal(fx.bursts[2].kind, 'subliminal');
  // the plans: each kind moves its light its own way, a perfect is gold, with a second ring and more of it
  const pats = new Set(T.KINDS.map((k) => T.burstPlan(k, false, 1).pattern));
  assert.equal(pats.size, 4);
  for (const k of T.KINDS) {
    const off = T.burstPlan(k, false, 1), on = T.burstPlan(k, true, 1);
    assert.ok(on.gold && !off.gold && on.rings === 2 && off.rings === 1 && on.motes > off.motes);
    assert.ok(T.burstPlan(k, true, 0.5).motes <= Math.ceil(on.motes / 2) + 1, 'about half in low motion');
  }
  assert.ok(kit.solid.stats().drops > 0);
  kit.dispose();
});

test('the real light layer\'s bursts by kind stay in their pools and never throw a mote at the face', async () => {
  const { createCardFx } = await import('../play/cardFx.js');
  const fx = createCardFx({ THREE });
  const eye = V(0, 0, 0);
  const B = V(0.6, 1.1, -3.8);
  const L = Math.hypot(B.x, B.y, B.z), f = V(-B.x / L, -B.y / L, -B.z / L);   // from the bubble toward the eye
  for (const k of T.KINDS) {
    fx.begin(1 / 72);
    fx.burst({ x: B.x, y: B.y, z: B.z, R: 0.35, px: B.x + f.x * 0.35, py: B.y + f.y * 0.35, pz: B.z + f.z * 0.35, kind: k, tint: [0.5, 0.6, 1], onBeat: true, m: 1, eye });
    let n = 0;
    for (const p of fx.parts.parts) {
      if (!p.live) continue;
      n++;
      const toward = p.vx * f.x + p.vy * f.y + p.vz * f.z;
      assert.ok(toward <= 1e-9, k + ': a mote toward the face ' + toward.toFixed(3));
    }
    assert.ok(n >= T.burstPlan(k, true, 1).motes, k + ' motes ' + n);
    fx.end();
    for (const p of fx.parts.parts) p.live = false;
  }
  assert.deepEqual(fx.stats().kinds, { subliminal: 1, spiral: 1, glitch: 1, flash: 1 });
  fx.dispose();
});

test('budget: a busy moment (three cards shot at once, a full deck) stays within the deck\'s room and the triangle budget', () => {
  const { cut, cards } = deck();
  cards.begin();
  for (let i = 0; i < 8; i++) cards.put(V(-1 + i * 0.3, 0, -3), R0, U0, F0, 0.6, i, 1, 0, 0.5, null);
  cards.end();
  for (let i = 0; i < 3; i++) cut.emit('cut', { id: 'k' + i, onBeat: true, point: V(-1 + i * 0.3, 0, -3) });
  cards.begin();
  for (let i = 3; i < 8; i++) cards.put(V(-1 + i * 0.3, 0, -3), R0, U0, F0, 0.6, i, 1, 0, 0.5, null);
  const n = cards.end();
  assert.equal(cards.stats().hits, 3);
  assert.ok(n <= DECK_CAP);
  const pieces = pieceCount(cards);
  assert.ok(pieces <= S.SHATTER.cap, 'pieces ' + pieces);
  // the base drew 2 halves a cut card; each piece is one more card's triangles
  const tris = deckArrays('block').tris;
  assert.ok((pieces - 6) * tris <= 40000, 'more triangles than the base at the busiest: ' + (pieces - 6) * tris);
  // the rest shot too, all perfect, at once: the oldest give way, the pieces never pass the cap
  for (let i = 3; i < 8; i++) cut.emit('cut', { id: 'k' + i, onBeat: true, point: V(-1 + i * 0.3, 0, -3) });
  cards.begin(); cards.end();
  assert.equal(cards.stats().hits, 8);
  assert.ok(cards.stats().piecesPeak <= S.SHATTER.cap, 'peak ' + cards.stats().piecesPeak);
  cards.dispose();
});
