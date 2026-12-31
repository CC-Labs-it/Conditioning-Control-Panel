// node --test dome/cut/tests/solid-deck.test.mjs   lane SOLID: the deck card's body (play/deck.js), built from the
// Descent's slab (dtrh/engine/xr/cards/slab.js) at deck size. No browser, no three.js.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { DECK, FINISHES, deckArrays, deckSpec, deckPoint } from '../play/deck.js';
import { SLAB } from '../../../dtrh/engine/xr/cards/slab.js';

const EPS = 1e-6;

test('every finish fills the deck face exactly and is as thick as the finish says', () => {
  assert.deepEqual([...FINISHES], ['glass', 'gilt', 'block']);
  for (const f of FINISHES) {
    const a = deckArrays(f);
    const p = { x: 0, y: 0, z: 0 };
    const mn = { x: 9, y: 9, z: 9 }, mx = { x: -9, y: -9, z: -9 };
    for (let i = 0; i < a.kind.length; i++) {
      deckPoint(a, i, p);
      for (const k of 'xyz') { mn[k] = Math.min(mn[k], p[k]); mx[k] = Math.max(mx[k], p[k]); }
    }
    assert.ok(Math.abs(mx.x - DECK.hw) < EPS && Math.abs(mn.x + DECK.hw) < EPS, f + ' width');
    assert.ok(Math.abs(mx.y - DECK.hh) < EPS && Math.abs(mn.y + DECK.hh) < EPS, f + ' height');
    assert.ok(Math.abs((mx.z - mn.z) - DECK.depth[f]) < EPS, f + ' thickness ' + (mx.z - mn.z));
    const d = deckSpec(f);
    assert.ok(Math.abs(mx.z - d.front) < EPS, f + ' the frame is the front');
    assert.ok(d.front > 0, f + ' the picture sits behind the frame');
    assert.ok(d.picHW > 0 && d.picHW < DECK.hw && d.picHH < DECK.hh, f + ' picture inside its frame');
    // the frame keeps the slab's proportion to the card's width
    assert.ok(Math.abs(d.border - SLAB[f].border * (2 * DECK.hw) / DECK.wallW) < EPS, f + ' border');
  }
});

test('the picture is one fan on the picture plane, its uv covering the picture once', () => {
  for (const f of FINISHES) {
    const a = deckArrays(f);
    let pics = 0, umin = 9, umax = -9, vmin = 9, vmax = -9;
    for (let i = 0; i < a.kind.length; i++) {
      if (a.kind[i] !== 1) continue;
      pics++;
      assert.equal(a.position[i * 3 + 2], 0, 'on the picture plane');
      umin = Math.min(umin, a.uv[i * 2]); umax = Math.max(umax, a.uv[i * 2]);
      vmin = Math.min(vmin, a.uv[i * 2 + 1]); vmax = Math.max(vmax, a.uv[i * 2 + 1]);
    }
    assert.ok(pics > 8);
    assert.ok(umin >= -EPS && umax <= 1 + EPS && vmin >= -EPS && vmax <= 1 + EPS);
    assert.ok(umax - umin > 0.99 && vmax - vmin > 0.99, 'the whole picture');
    assert.equal(a.tris, a.bodyTris + a.picTris);
    for (const ix of a.index) assert.ok(ix < a.kind.length);
    // the picture fan faces the eye (+z): counter-clockwise seen from the front
    const b = a.index.length - a.picTris * 3;
    const q = (i) => deckPoint(a, i, { x: 0, y: 0, z: 0 });
    for (let t = b; t < a.index.length; t += 3) {
      const p0 = q(a.index[t]), p1 = q(a.index[t + 1]), p2 = q(a.index[t + 2]);
      const cz = (p1.x - p0.x) * (p2.y - p0.y) - (p1.y - p0.y) * (p2.x - p0.x);
      assert.ok(cz > -1e-12, 'front facing');
    }
  }
});

// slab.js resamples the picture opening's corners onto the outer ring for the frame's front face, so along the opening's
// front edge the frame and the well meet on the same line with different vertices (no gap, just unshared edges)
test('body and picture close round the card (free edges only where the frame meets the well, and the hidden well floor), so a cut shows a solid inside', () => {
  for (const f of FINISHES) {
    const a = deckArrays(f);
    const key = (i) => { const p = deckPoint(a, i, { x: 0, y: 0, z: 0 }); return [p.x, p.y, p.z].map((v) => Math.round(v * 1e7)).join(','); };
    const z = (i) => deckPoint(a, i, { x: 0, y: 0, z: 0 }).z;
    const uses = new Map();
    for (let t = 0; t < a.index.length; t += 3) {
      for (let e = 0; e < 3; e++) {
        const i0 = a.index[t + e], i1 = a.index[t + (e + 1) % 3];
        const k0 = key(i0), k1 = key(i1);
        if (k0 === k1) continue;
        const k = k0 < k1 ? k0 + '|' + k1 : k1 + '|' + k0;
        const u = uses.get(k) || { n: 0, z: Math.max(z(i0), z(i1)) };
        u.n++; uses.set(k, u);
      }
    }
    const open = [...uses.values()].filter((u) => u.n === 1);
    const d = deckSpec(f);
    const floorZ = Math.min(...open.map((u) => u.z));
    for (const u of open) {
      const ok = Math.abs(u.z - floorZ) < 1e-6 || Math.abs(u.z - d.front) < 1e-6;
      assert.ok(ok, f + ': a free edge off the well floor and the frame front at z ' + u.z);
    }
    assert.ok(floorZ < 0 && floorZ > d.back, f + ': the well floor sits inside the body');
    // no free edge on the sides, the back or the picture
    assert.ok(open.every((u) => u.z > d.back + 1e-6 && Math.abs(u.z) > 1e-7));
  }
});

test('the triangle count per card keeps a full deck in the budget', () => {
  // 64 instances of the heaviest finish stay under 35 thousand triangles
  for (const f of FINISHES) assert.ok(deckArrays(f).tris * 64 < 35000, f + ' ' + deckArrays(f).tris);
});
