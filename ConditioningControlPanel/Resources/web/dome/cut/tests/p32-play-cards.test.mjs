// Pass 32, lane PLAY, changes 3 and 5. Change 3 (the owner's pick "nudge overlapping cards apart"): every card is
// pushed (layer % 4) * 2 mm along its own ray from the player, so two cards on one spot sit on two surfaces; the aim
// point and the hit area move no more than that. Change 5 (the owner: "lets also make the cards overall bigger by
// 10 % (the targets)"): every flying card target is drawn 10 % larger, and its hit area, bars, glow and cut halves
// with it (all read the card's scale); bubbles, the small cards inside a flash bubble and every texture are unchanged.
import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { PLAY } from '../core/contract.js';
import { CARD_GROW, NUDGE, nudgeM } from '../play/rules.js';
import { stage, mountIt, frames, HAND } from './stage-harness.mjs';

const here = path.dirname(fileURLToPath(import.meta.url));
const src = fs.readFileSync(path.join(here, '..', 'play', 'index.js'), 'utf8');

test('the nudge: 0, 2, 4 and 6 mm by the picture layer, never more than 6 mm', () => {
  assert.deepEqual([0, 1, 2, 3, 4, 5, 21].map((l) => Math.round(nudgeM(l) * 1e6) / 1e6), [0, 0.002, 0.004, 0.006, 0, 0.002, 0.002]);
  assert.equal(NUDGE.stepM, 0.002); assert.equal(NUDGE.steps, 4);
  for (let l = 0; l < 64; l++) assert.ok(nudgeM(l) <= 0.006 + 1e-12);
  assert.equal(nudgeM(-1), 0.002, 'a bad layer still answers a small push');
  assert.equal(nudgeM(NaN), 0);
});

test('two cards dealt on one spot sit on one ray, apart by their nudges, and a shot at either takes it', async () => {
  const s = stage('variant=off&flow=off');
  s.cut.setPlan([{ type: 'card', at: 1.0, popAt: 2.4, az: 6, el: 4 }, { type: 'card', at: 1.0, popAt: 2.4, az: 6, el: 4 }]);
  const h = await mountIt(s);
  await frames(s, h, 1.6);   // both ripen far out, on their entry's own place
  const C = h.api.targets().cards;
  assert.equal(C.length, 2);
  const [a, b] = C;
  assert.notEqual(a.layer % 4, b.layer % 4, 'two layers in a row differ by their share: ' + a.layer + ', ' + b.layer);
  const la = Math.hypot(a.x, a.y, a.z), lb = Math.hypot(b.x, b.y, b.z);
  const cx = (a.y * b.z - a.z * b.y), cy = (a.z * b.x - a.x * b.z), cz = (a.x * b.y - a.y * b.x);
  assert.ok(Math.hypot(cx, cy, cz) / (la * lb) < 1e-3, 'one ray from the player');
  const want = Math.abs(nudgeM(a.layer) - nudgeM(b.layer));
  assert.ok(Math.abs(Math.abs(la - lb) - want) < 2e-3, 'apart along the ray by the nudges: ' + Math.abs(la - lb) + ' against ' + want);
  assert.ok(Math.abs(la - lb) > 1e-3, 'not on one surface');
  h.api.fireAt(a, 'right', HAND);
  await frames(s, h, 0.6);
  assert.equal(s.events.cut.length, 1, 'the nudged card is hit where it is drawn');
  h.dispose();
});

test('a card is drawn and hit 10 % larger: its half height at the edge is 1.1 times PLAY.cardHalfH', async () => {
  assert.equal(CARD_GROW, 1.1);
  const s = stage('variant=off&flow=off');
  s.cut.setPlan([{ type: 'card', at: 1.0, popAt: 1.42, az: 0, el: 2 }]);
  const h = await mountIt(s);
  let top = 0, edgeAt = 0;
  for (let i = 0; i < 400; i++) {
    await frames(s, h, 1 / 60);
    const c = h.api.targets().cards[0];
    if (!c) continue;
    edgeAt = c.edgeAt;
    if (s.cut.time() < c.edgeAt) top = Math.max(top, c.hh);
    else break;
  }
  assert.ok(edgeAt > 0);
  const want = PLAY.cardHalfH * CARD_GROW;
  assert.ok(Math.abs(top - want) / want < 0.03, 'half height at the edge: ' + top + ' against ' + want);
  assert.ok(top > PLAY.cardHalfH * 1.06, 'larger than the old card');
  h.dispose();
});

test('the grow lives in the card\'s scale (the hit box, the deck\'s draw, bars, glow, halves read it); bubbles and the stage cards do not grow', () => {
  assert.ok(/c\.scale = deckScale\(share\) \* CARD_GROW;/.test(src), 'placeCard grows every flying card');
  assert.equal((src.match(/CARD_GROW/g) || []).length, 3, 'the import, the birth pop, placeCard and nothing else');
  assert.ok(/aimBox\(o, d, c\.pos, c\.r, c\.u, CARD\.hw \* c\.scale, CARD\.hh \* c\.scale/.test(src), 'the hit box reads the card\'s scale');
  assert.ok(/c\.scale = deckScale\(STAGE\.flashShare\[0\]/.test(src), 'a performance\'s flash card keeps its own size');
  assert.ok(!/b\.scale = [^\n]*CARD_GROW/.test(src), 'no bubble grows');
});
