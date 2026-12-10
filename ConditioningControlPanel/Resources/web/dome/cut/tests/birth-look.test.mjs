// node --test dome/cut/tests/birth-look.test.mjs   round 10, lane BIRTH: the pure part (play/birth.js). A target's birth is
// over in under half a second, pops in and glows, brighter on a kick; only mode 'play' gives births; a bubble flies in
// over the difficulty's whole beats (easy exactly today's 8); the places hung on the picture follow its size.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { PLAY, DIFFICULTY, makeGrid, ONBEAT_S } from '../core/contract.js';
import { BIRTH, birthLook, birthMotes, strengthFor, kickAt, toneRGB, approachBeatsFor, pictureK, towardMiddle, PICTURE_REF } from '../play/birth.js';
import { approachEnd, RIPEN } from '../play/rules.js';
import { faceDeg, SCREEN_CHOICES } from '../sync/heart.js';
import { screenSpot } from '../words/cursor.js';
import { flashSpot } from '../play/stage.js';

test('a birth is over in under half a second; it pops in from nothing with a small overshoot and settles at popTo', () => {
  assert.ok(BIRTH.lifeS < 0.5 && BIRTH.popS < BIRTH.lifeS && BIRTH.glowS < BIRTH.lifeS && BIRTH.ringS < BIRTH.lifeS);
  assert.ok(BIRTH.gatherS < 0.5 && BIRTH.bloomS < 0.5, 'the motes and the bloom are gone inside half a second too');
  const o = birthLook(0, 1, 0);
  assert.equal(o.floor, 0, 'from nothing');
  let most = 0;
  for (let a = 0; a <= BIRTH.popS; a += 0.005) most = Math.max(most, birthLook(a, 1, 0).floor);
  assert.ok(most > BIRTH.popTo && most < BIRTH.popTo * (1 + BIRTH.over) + 1e-9, 'a small overshoot: ' + most);
  assert.ok(Math.abs(birthLook(BIRTH.popS + 0.01, 1, 0).floor - BIRTH.popTo) < 1e-9, 'then holds popTo');
  assert.ok(birthLook(0.05, 1, 0).floor > RIPEN.start * 3, 'big at once, not the slow swell from nothing');
  const end = birthLook(BIRTH.lifeS, 1, 1);
  assert.equal(end.done, true); assert.equal(end.glow, 0); assert.equal(end.ring, 0);
  assert.equal(birthLook(0.1, 0, 1).floor, 0, 'no birth at strength 0');
  assert.ok(birthLook(0.05, 1, 1).glow > birthLook(0.05, 1, 0).glow, 'brighter on a kick');
  assert.ok(birthMotes(1, 1) > birthMotes(1, 0) && birthMotes(0, 1) === 0);
});

test('only mode play gives births; theater modes and a take (over a level too) keep their entrance', () => {
  const c = (mode, recording = false) => ({ mode, recording });
  assert.equal(strengthFor(c('play')), 1);
  for (const m of ['watch', 'bubbles', 'deeper']) assert.equal(strengthFor(c(m)), 0, m);
  assert.equal(strengthFor(c('play', true)), 0, 'recording');
});

test('kickAt: a kick the level knows within ONBEAT_S, or the live kick, the larger', () => {
  const level = { onsets: { kick: [[1, 0.4], [2, 0.9], [3, 0.2]] } };
  assert.equal(kickAt(level, null, 2 + ONBEAT_S * 0.5), 0.9);
  assert.equal(kickAt(level, null, 2.5), 0);
  assert.equal(kickAt(level, { kick: 0.7 }, 2.5), 0.7);
  assert.equal(kickAt(null, null, 1), 0);
});

test('toneRGB: the room tone (linear) as sRGB 0..255, lifted toward white', () => {
  const c = toneRGB({ r: 1, g: 0, b: 0.2 });
  assert.equal(c[0], 255); assert.equal(c[1], 0); assert.ok(c[2] > 255 * 0.2 && c[2] < 255);
  const w = toneRGB({ r: 0, g: 0, b: 0 }, 1);
  assert.deepEqual(w, [255, 255, 255]);
});

test('the flight: easy flies exactly today (8 beats), medium 7, hard 6; theater modes and a take fly 8', () => {
  assert.equal(approachBeatsFor('easy'), PLAY.approachBeats);
  assert.equal(approachBeatsFor('medium'), Math.round(PLAY.approachBeats * DIFFICULTY.medium.approach));
  assert.equal(approachBeatsFor('hard'), Math.round(PLAY.approachBeats * DIFFICULTY.hard.approach));
  assert.ok(approachBeatsFor('hard') < approachBeatsFor('medium') && approachBeatsFor('medium') < approachBeatsFor('easy'));
  for (const m of ['watch', 'bubbles', 'deeper']) assert.equal(approachBeatsFor('hard', m), PLAY.approachBeats, m);
  assert.equal(approachBeatsFor('hard', 'play', true), PLAY.approachBeats, 'a take is always easy');
  assert.equal(approachBeatsFor('nonsense'), PLAY.approachBeats);
  const grids = [makeGrid({ bpm: 128, offset: 0.13 }), makeGrid({ bpm: 92, beats: Array.from({ length: 300 }, (_, i) => 0.2 + i * 0.66 + (i % 3) * 0.01) }), null];
  for (const g of grids) {
    for (let t = 0.5; t < 120; t += 1.37) {
      assert.equal(approachEnd(g, t, approachBeatsFor('easy')), approachEnd(g, t), 'easy is today at ' + t);
      const step = 60 / ((g && g.bpm) || 100);
      const hard = approachEnd(g, t, approachBeatsFor('hard')) - t;
      assert.ok(hard < approachEnd(g, t) - t && hard >= 0.5 * 6 * step - 1e-9, 'hard is quicker at ' + t);
    }
  }
});

test('the places hung on the picture stay on it, for every shape and screen; as before on the picture they were set on', () => {
  assert.deepEqual(pictureK(null), { az: 1, el: 1 });
  const ref = { halfAz: PICTURE_REF.halfAz, halfEl: PICTURE_REF.halfEl, el: 13 };
  const k1 = pictureK(ref);
  assert.deepEqual(k1, { az: 1, el: 1 });
  assert.deepEqual(towardMiddle(9, 4, 13, k1), { az: 9, el: 4 }, 'unchanged on the picture they were set on');
  const shrunk = faceDeg(9 / 16, 'far');
  const k = pictureK(shrunk);
  assert.ok(Math.abs(k.az - shrunk.halfAz / PICTURE_REF.halfAz) < 1e-9 && k.az < 1, 'the shrunk portrait draws them in: ' + JSON.stringify(k));
  for (const aspect of [9 / 16, 3 / 4, 1, 4 / 3, 16 / 9, 21 / 9]) {
    for (const scr of SCREEN_CHOICES.filter((s) => s !== 'off')) {
      const f = faceDeg(aspect, scr);
      const kk = pictureK(f);
      const inside = (p, what) => {
        assert.ok(Math.abs(p.az) <= f.halfAz, what + ' across, ' + aspect.toFixed(2) + ' ' + scr + ': ' + p.az + ' of ' + f.halfAz);
        assert.ok(p.el >= f.lo && p.el <= f.hi, what + ' up, ' + aspect.toFixed(2) + ' ' + scr + ': ' + p.el + ' in ' + f.lo + '..' + f.hi);
      };
      // a word's first print (words/index.js spotOf): its seeded spot, lowered by the drop, drawn toward the middle
      for (let i = 0; i < 40; i++) {
        const s = screenSpot({ id: 'w' + i, text: 'made up' });
        inside(towardMiddle(s.az, s.el - f.drop, f.el, kk), 'word');
      }
      // a flash card out of the video (play/index.js showCard)
      for (let i = 0; i < 5; i++) { const s = flashSpot(i); inside(towardMiddle(s.az, f.el + s.el * 0.6, f.el, kk), 'flash card'); }
    }
  }
});
