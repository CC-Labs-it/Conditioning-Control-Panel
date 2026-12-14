/* ============================================================================
 * board/hand.js - the three rules the hand in board/drag.js plays by, kept
 * free of three.js so node can test them (smoke/hand-aim.test.mjs).
 *
 *   isClick       a press whose pointer never travelled is a click, however
 *                 long it was held. A slow, still press used to turn into a
 *                 drag and could play the man one square back (ccp-bugs #1621).
 *   dropAt        where a dragged man stands, and so the square he lands on
 *                 and the square the marker lights: straight over the point
 *                 where the cursor ray meets the board. No grab offset and no
 *                 hold plane, so the answer is the square under the cursor tip
 *                 whatever spot on him was grabbed and whatever the camera
 *                 view. (7.2-7.4.7 cut the ray at the grabbed spot's hold
 *                 height and added the press offset, which landed him up to 3
 *                 ranks nearer the player in the low side view and a file
 *                 short on long sideways moves, ccp-bugs #1621.)
 *   holdOffset /  the 7.2-7.4.7 maths, kept only so smoke/hand-aim.test.mjs
 *   heldAt        can replay the bug next to the fix. board/drag.js no longer
 *                 calls them.
 *   clickTarget   the one answer to "which square does this click mean" while
 *                 a man waits for his square. The lit square and the square a
 *                 click plays both come from here, so a man standing in front
 *                 of the lit square cannot take the click.
 *
 * Points and rays are plain { x, y, z }; a THREE.Vector3 is one.
 * ==========================================================================*/

/** Record the browser's input time, even if its handler ran late. */
export function startPress(ev) {
  return { x: ev.clientX, y: ev.clientY, t: ev.timeStamp, far: 0 };
}

/**
 * Was this press a click? `press` is { x, y, far }, where `far` is the
 * farthest the pointer got from the press point, in client pixels.
 */
export function isClick(press, upX, upY, stillPx) {
  if (!press) return false;
  const far = Math.max(press.far || 0, Math.hypot(upX - press.x, upY - press.y));
  return far <= stillPx;
}

/** Where a ray crosses the level y, or null when it never does. */
export function crossAt(origin, dir, y) {
  if (Math.abs(dir.y) < 1e-9) return null;
  const t = (y - origin.y) / dir.y;
  if (t < 0) return null;
  return { x: origin.x + dir.x * t, y, z: origin.z + dir.z * t };
}

/**
 * The x/z offset from where the press ray meets the hold plane to the man's
 * own square, so that the same ray puts him straight back over it.
 */
export function holdOffset(base, origin, dir, holdY) {
  const p = crossAt(origin, dir, holdY);
  return p ? { x: base.x - p.x, z: base.z - p.z } : { x: 0, z: 0 };
}

/** Where a held man stood for a ray before the fix: hold-plane crossing plus the offset. */
export function heldAt(offset, origin, dir, holdY) {
  const p = crossAt(origin, dir, holdY);
  return p ? { x: p.x + offset.x, z: p.z + offset.z } : null;
}

/**
 * Where a dragged man stands for a ray, in x/z: over the point the ray meets
 * the board (y 0). His square is the square under the cursor tip, the one the
 * marker lights and the one he lands on. Null when the ray never comes down
 * to the board (pointing at the sky); the caller keeps the last answer.
 */
export function dropAt(origin, dir) {
  const p = crossAt(origin, dir, 0);
  return p ? { x: p.x, z: p.z } : null;
}

/**
 * With a man waiting, the square a cursor means. `manSq` is the square of the
 * man the ray hit first (any colour), `boardSq` the square the ray meets at
 * board level; they differ when a man's body covers the square behind him.
 *
 *   - one of your own men answers for himself: a click on him moves the
 *     selection over, and a king's own rook is how he castles;
 *   - a man you may take answers for himself;
 *   - otherwise a legal square on the board answers, even under a man's body;
 *   - otherwise nothing legal is meant, and the click lets the man go.
 */
export function clickTarget(manSq, boardSq, legal, canPick) {
  if (manSq && (canPick(manSq) || legal.includes(manSq))) return manSq;
  if (boardSq && legal.includes(boardSq)) return boardSq;
  return manSq || boardSq || null;
}
