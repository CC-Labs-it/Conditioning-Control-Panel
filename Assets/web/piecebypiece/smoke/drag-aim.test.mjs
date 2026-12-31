/* ============================================================================
 * smoke/drag-aim.test.mjs - a dragged man lands on the square under the
 * cursor tip, the same square the marker lights, whatever spot on him was
 * grabbed and whatever the camera view (ccp-bugs #1621, comment 7656754000).
 *
 *   node --test smoke/drag-aim.test.mjs
 *
 * No browser. The drag maths is replayed over every from/to pair on the
 * board, at four grab heights, in every camera preset of board/camera.js
 * (normal, top, side, opponent) from both seats, plus a few orbits and both
 * zoom ends. A cursor on the screen is a ray from the camera; aiming at a
 * point of a square on the board is the ray through that point. Squares are
 * board/scene.js worldToSquare. Source checks pin board/drag.js to it.
 *
 * The 7.2-7.4.7 maths (hand.js holdOffset + heldAt) is replayed beside it to
 * keep the bug on record: it landed the man nearer the player, worst when he
 * was grabbed high or the camera sat low, and long sideways moves a file short.
 * ==========================================================================*/

import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { crossAt, holdOffset, heldAt, dropAt } from '../board/hand.js';

const src = (path) => readFileSync(new URL(path, import.meta.url), 'utf8');
const DEG = Math.PI / 180;

// board/scene.js, SQUARE = 1
const FILES = 'abcdefgh';
const toWorld = (f, r) => ({ x: f - 3.5, y: 0, z: 3.5 - r });
const toSquare = (x, z) => {
  const f = Math.round(x + 3.5);
  const r = Math.round(3.5 - z);
  return f < 0 || f > 7 || r < 0 || r > 7 ? null : FILES[f] + (r + 1);
};
const name = (f, r) => FILES[f] + (r + 1);

// board/camera.js PRESETS; theta 0 sits on white's side (+z), phi is down from straight up.
const PRESETS = {
  normal: { phi: Math.atan2(9.7, 7), radius: Math.hypot(9.7, 7), target: [0, 0.10, 0] },
  top: { phi: 2.5 * DEG, radius: 12.6, target: [0, 0, 0] },
  side: { phi: 78 * DEG, radius: 11.5, target: [0, 0.12, 0] },
  opponent: { phi: Math.atan2(9.7, 7), radius: Math.hypot(9.7, 7), target: [0, 0.10, 0], turn: Math.PI },
};
function cameraAt({ phi, radius, target, turn = 0 }, seat, scale = 1) {
  const theta = (seat === 'b' ? Math.PI : 0) + turn;
  const r = radius * scale;
  return {
    x: target[0] + Math.sin(theta) * Math.sin(phi) * r,
    y: target[1] + Math.cos(phi) * r,
    z: target[2] + Math.cos(theta) * Math.sin(phi) * r,
  };
}
const VIEWS = [];
for (const [key, p] of Object.entries(PRESETS)) {
  for (const seat of ['w', 'b']) VIEWS.push({ label: `${key} ${seat}`, cam: cameraAt(p, seat) });
}
// the player's own angle: orbits, the lowest camera allowed (phiMax 82), both zoom ends
VIEWS.push({ label: 'orbit 35', cam: cameraAt({ ...PRESETS.normal, turn: 35 * DEG }, 'w') });
VIEWS.push({ label: 'orbit 90', cam: cameraAt({ ...PRESETS.normal, turn: 90 * DEG }, 'w') });
VIEWS.push({ label: 'low 82', cam: cameraAt({ ...PRESETS.side, phi: 82 * DEG }, 'w') });
VIEWS.push({ label: 'zoom in', cam: cameraAt({ ...PRESETS.normal, radius: 5 }, 'w') });
VIEWS.push({ label: 'zoom out fit', cam: cameraAt({ ...PRESETS.side, radius: 18 }, 'w', 1.4) });

const rayThrough = (o, p) => {
  const d = { x: p.x - o.x, y: p.y - o.y, z: p.z - o.z };
  const n = Math.hypot(d.x, d.y, d.z);
  return { x: d.x / n, y: d.y / n, z: d.z / n };
};

// board/drag.js TUNING
const LIFT = 0.52;
const GRABS = [0.1, 0.3, 0.45, 0.75];       // up to grabMax
// spots inside the target square the cursor tip may sit on (centre and near each edge)
const SPOTS = [[0, 0], [0.38, 0], [-0.38, 0], [0, 0.38], [0, -0.38], [0.3, 0.3], [-0.3, -0.3]];

/** The press: the cursor on the side of the man facing the camera, g up his body. */
function pressRay(cam, from, g) {
  const toCam = Math.hypot(cam.x - from.x, cam.z - from.z) || 1;
  const face = { x: from.x + 0.22 * (cam.x - from.x) / toCam, y: g, z: from.z + 0.22 * (cam.z - from.z) / toCam };
  return rayThrough(cam, face);
}

/** 7.2-7.4.7: the hold-plane crossing plus the offset measured at the press. */
function shippedLanding(cam, from, g, now) {
  const holdY = LIFT + g;
  const off = holdOffset(from, cam, pressRay(cam, from, g), holdY);
  const at = heldAt(off, cam, now, holdY);
  return at && toSquare(at.x, at.z);
}

/** The fix: over the point the cursor ray meets the board. The press does not enter. */
function fixedLanding(cam, from, g, now) {
  const at = dropAt(cam, now);
  return at && toSquare(at.x, at.z);
}

/** Replay every from/to pair, grab height and spot in one view. */
function replay(view, landing, { spots = SPOTS, grabs = GRABS } = {}) {
  const out = { total: 0, right: 0, misses: [] };
  for (let f = 0; f < 8; f++) for (let r = 0; r < 8; r++) {
    const from = toWorld(f, r);
    for (let F = 0; F < 8; F++) for (let R = 0; R < 8; R++) {
      if (F === f && R === r) continue;
      const to = toWorld(F, R);
      for (const g of grabs) for (const [dx, dz] of spots) {
        const tip = { x: to.x + dx, y: 0, z: to.z + dz };
        const lands = landing(view.cam, from, g, rayThrough(view.cam, tip));
        out.total++;
        if (lands === name(F, R)) out.right++;
        else if (out.misses.length < 3) out.misses.push(`${name(f, r)}->${name(F, R)} grab ${g} lands ${lands}`);
      }
    }
  }
  return out;
}

test('every camera view: the man lands on the square under the cursor tip, from every square, at every grab height', () => {
  let total = 0;
  for (const view of VIEWS) {
    const r = replay(view, fixedLanding);
    total += r.total;
    assert.equal(r.right, r.total, `${view.label}: ${r.total - r.right} of ${r.total} off, e.g. ${r.misses.join('; ')}`);
  }
  assert.equal(total, VIEWS.length * 64 * 63 * GRABS.length * SPOTS.length);
});

test('the bug on record: the 7.2-7.4.7 maths missed in the normal and side views, nearer the player', () => {
  const centre = { spots: [[0, 0]] };
  const normal = replay(VIEWS.find((v) => v.label === 'normal w'), shippedLanding, { ...centre, grabs: [0.45] });
  const side = replay(VIEWS.find((v) => v.label === 'side w'), shippedLanding, { ...centre, grabs: [0.45] });
  assert.ok(normal.right / normal.total < 0.6, `normal view, grab 0.45: ${normal.right}/${normal.total} right`);
  assert.ok(side.right / side.total < 0.2, `side view, grab 0.45: ${side.right}/${side.total} right`);
  // grabbed high, aimed straight up the board from the player's side: it fell short
  const cam = VIEWS.find((v) => v.label === 'side w').cam;
  const lands = shippedLanding(cam, toWorld(4, 1), 0.75, rayThrough(cam, toWorld(4, 5)));
  assert.notEqual(lands, 'e6');
  assert.ok(Number(lands[1]) < 6, `e2->e6 in the side view landed ${lands}, not short`);
  // a long sideways move landed a file short
  const n = VIEWS.find((v) => v.label === 'normal w').cam;
  const side7 = shippedLanding(n, toWorld(0, 3), 0.75, rayThrough(n, toWorld(7, 3)));
  assert.notEqual(side7, 'h4', `a4->h4 landed ${side7}`);
  // ... and the fix lands both
  assert.equal(fixedLanding(cam, toWorld(4, 1), 0.75, rayThrough(cam, toWorld(4, 5))), 'e6');
  assert.equal(fixedLanding(n, toWorld(0, 3), 0.75, rayThrough(n, toWorld(7, 3))), 'h4');
});

test('dropAt: the board crossing, or nothing when the ray points at the sky', () => {
  const cam = { x: 0, y: 7.1, z: 9.7 };
  const p = dropAt(cam, rayThrough(cam, { x: 1.2, y: 0, z: -2.3 }));
  assert.ok(Math.abs(p.x - 1.2) < 1e-9 && Math.abs(p.z + 2.3) < 1e-9);
  assert.equal(dropAt(cam, { x: 0, y: 0.2, z: -0.98 }), null);
  assert.equal(dropAt(cam, { x: 1, y: 0, z: 0 }), null);
  assert.deepEqual(dropAt(cam, { x: 0, y: -1, z: 0 }), { x: 0, z: 9.7 });
  assert.deepEqual(crossAt(cam, { x: 0, y: -1, z: 0 }, 0), { x: 0, y: 0, z: 9.7 });
});

test('board/drag.js: one aim answers the marker and the drop', () => {
  const drag = src('../board/drag.js');
  assert.match(drag, /import \{[^}]*\bdropAt\b[^}]*\} from '\.\/hand\.js'/);
  assert.doesNotMatch(drag, /holdOffset\(|heldAt\(/, 'no grab offset, no hold plane');
  assert.match(drag, /const p = dropAt\(ray\.ray\.origin, ray\.ray\.direction\);/, 'aim() cuts the ray with the board');
  assert.match(drag, /aimed\.set\(p\.x, p\.z\);/);
  assert.match(drag, /return worldToSquare\(aimed\.x, aimed\.y\);/, 'overSquare() reads the unclamped aim');
  // the marker (onDown, onMove, update) and the drop (onUp) all read overSquare() after aim()
  assert.equal((drag.match(/overSquare\(\)/g) || []).length, 5, 'defined once, used by onDown, onMove, onUp, update');
  assert.match(drag, /aim\(ev\);\s*const to = overSquare\(\);/, 'the drop is the aimed square');
});
