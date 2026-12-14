// node --test dome/cut/tests/p31-levels-choreo-tail.test.mjs   pass 31, lane LEVELS: the choreographer never turns a
// bubble of the deal into a card whose float to the edge runs into the last PLAN.tailS of the video. A break's or an
// outro's hold (sync/choreo.js, "cards only, no bubbles among them") once made every target of the hold a card even
// where a card's float no longer fits before the end (113594 and 90699 on hard, a landscape picture), so the card was
// still in the air when the video ended. Where the float does not fit, the deal's own bubble stays.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync, readdirSync } from 'node:fs';
import { DIFFICULTY } from '../core/contract.js';
import { PLAN } from '../sync/plan.js';
import { planToDeal, goneOf, beatsOf } from '../sync/deal.js';
import { checkLevel } from '../sync/level.js';
import { playFaceDeg } from '../sync/heart.js';
import { tiltFace, FIT_DEFAULT } from '../sync/screenFit.js';

const dir = new URL('../levels/', import.meta.url);
const read = (id) => checkLevel(JSON.parse(readFileSync(new URL(id + '.json', dir), 'utf8'))).level;
const FACES = [tiltFace(playFaceDeg(9 / 16, 'far'), FIT_DEFAULT), tiltFace(playFaceDeg(16 / 9, 'far'), FIT_DEFAULT)];

/** The targets choreo=1 leaves in the air into the video's last PLAN.tailS that the deal (choreo=off) had gone in time. */
function lateOnes(l, difficulty, face) {
  const beats = beatsOf(l.grid, l.duration);
  const beatS = (beats[beats.length - 1] - beats[0]) / (beats.length - 1);
  const ap = DIFFICULTY[difficulty].approach, lastEnd = l.duration - PLAN.tailS;
  const on = planToDeal({ level: l, mode: 'play', difficulty, face, id: String(l.id), choreo: '1' }).plan;
  const off = planToDeal({ level: l, mode: 'play', difficulty, face, id: String(l.id), choreo: 'off' }).plan;
  assert.equal(on.length, off.length);
  const out = [];
  on.forEach((e, i) => { const g1 = goneOf(e, beatS, ap), g0 = goneOf(off[i], beatS, ap); if (g1 > lastEnd + 1e-6 && g1 > g0 + 1e-6) out.push({ popAt: e.popAt, was: off[i].type, now: e.type, gone: g1, figure: e.figure }); });
  return out;
}

test('the two levels where a hold\'s card ran into the end: every difficulty, both pictures', () => {
  for (const id of ['113594', '90699']) {
    const l = read(id);
    for (const d of Object.keys(DIFFICULTY)) for (const f of FACES) assert.deepEqual(lateOnes(l, d, f), [], id + ' ' + d + ' ' + f.halfAz.toFixed(1));
  }
});

test('no pool level on hard, both pictures, has a choreographed target in the air into the end', () => {
  const ids = readdirSync(dir).filter((f) => /^\d+\.json$/.test(f)).map((f) => f.replace('.json', ''));
  assert.ok(ids.length >= 48);
  for (const id of ids) {
    const l = read(id);
    for (const f of FACES) assert.deepEqual(lateOnes(l, 'hard', f), [], id + ' ' + f.halfAz.toFixed(1));
  }
});
