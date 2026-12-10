// Lane TONE (round 6): the sync lane's tone in force (sync/tone.js createToneRoom), stepped at the eye time as the
// sync lane does every frame. cut.tone is written in place, a new section begins a new tone with one 'tone' payload,
// k crosses 0..1 over about two beats as a smooth fade, and a and b run from the colours shown to the section's pair.
import test from 'node:test';
import assert from 'node:assert/strict';
import { createCut } from '../core/contract.js';
import { createToneRoom, crossK, toneSequence, WHEEL_LIN, TONE, lum, seedOf } from '../sync/tone.js';
import { sectionState } from '../sync/level.js';

const BEAT = 0.5;
const SECTIONS = [{ t: 0, kind: 'intro', energy: 0.3 }, { t: 8, kind: 'drop', energy: 0.95 }, { t: 16, kind: 'break', energy: 0.2 }];
const near = (x, y, eps = 1e-6) => Math.abs(x - y) <= eps;
const same = (c, d, eps = 1e-6) => near(c.r, d.r, eps) && near(c.g, d.g, eps) && near(c.b, d.b, eps);

/** The sync lane's frame loop in small: the section at the eye time, then the tone. */
function run(cut, room, from, to, dt, onTone) {
  const sec = { index: -1, kind: 'intro', energy: 0, since: 0, until: Infinity, next: null };
  for (let t = from; t <= to + 1e-9; t += dt) {
    sectionState(SECTIONS, t, sec);
    const ev = room.step(sec.index, t, BEAT);
    if (ev && onTone) onTone(ev, t);
  }
}

test('crossK: 0 as the tone begins, about half after one beat, 1 after two, a smooth fade with no jump', () => {
  assert.equal(TONE.crossBeats, 2);
  assert.equal(crossK(0, BEAT), 0);
  assert.ok(near(crossK(BEAT, BEAT), 0.5, 1e-9));
  assert.equal(crossK(2 * BEAT, BEAT), 1);
  assert.equal(crossK(10, BEAT), 1);
  let last = 0;
  for (let s = 0.01; s <= 2 * BEAT; s += 0.01) {
    const k = crossK(s, BEAT);
    assert.ok(k >= last - 1e-12 && k - last < 0.04, `no step at ${s.toFixed(2)} s`);
    last = k;
  }
  assert.ok(crossK(0.05, BEAT) < 0.05, 'it eases in: the first frames barely move');
  assert.equal(crossK(-1, BEAT), 1, 'a step back past the start (a seek) is simply there');
});

test('a section begins a tone: one payload, cut.tone written in place, k crossing over two beats', () => {
  const cut = createCut();
  const a0 = cut.tone.a, b0 = cut.tone.b;
  const pink = { a: { ...cut.tone.a }, b: { ...cut.tone.b } };
  const room = createToneRoom(cut.tone);
  room.setSections(SECTIONS, seedOf('x'));
  const seq = toneSequence(SECTIONS, seedOf('x'));
  const events = [];
  run(cut, room, 0, 7.9, 1 / 72, (e, t) => events.push({ ...e, at: t }));
  assert.equal(events.length, 1, 'the first section, once');
  assert.equal(events[0].index, 0);
  assert.ok(same(events[0].a, WHEEL_LIN[seq[0]].a) && same(events[0].b, WHEEL_LIN[seq[0]].b), 'the payload carries the section\'s pair');
  assert.notEqual(events[0].a, WHEEL_LIN[seq[0]].a, 'a copy, not the wheel\'s own object');
  assert.equal(cut.tone.a, a0, 'the same objects, written in place');
  assert.equal(cut.tone.b, b0);
  assert.equal(cut.tone.index, 0);
  assert.equal(cut.tone.k, 1);
  assert.ok(same(cut.tone.a, WHEEL_LIN[seq[0]].a), 'settled on the section\'s pair');
  assert.ok(!same(pink.a, WHEEL_LIN[seq[0]].a), 'and away from the pink it began on');

  // the drop at 8 s: k crosses over two beats, a and b move from the first tone to the second the whole way
  const A = WHEEL_LIN[seq[0]], B = WHEEL_LIN[seq[1]];
  const seen = [];
  const sec = { index: -1 };
  for (let t = 7.99; t <= 9.2; t += 1 / 90) {
    sectionState(SECTIONS, t, sec);
    const ev = room.step(sec.index, t, BEAT);
    if (ev) seen.push(ev);
    if (t >= 8) {
      const u = (t - cut.tone.since) / (2 * BEAT);
      if (u < 0.999) {
        assert.ok(cut.tone.k < 1, `still crossing at ${t.toFixed(3)}`);
        // between the two pairs: each channel lies between the old and the new
        for (const ch of ['r', 'g', 'b']) {
          const lo = Math.min(A.a[ch], B.a[ch]) - 1e-9, hi = Math.max(A.a[ch], B.a[ch]) + 1e-9;
          assert.ok(cut.tone.a[ch] >= lo && cut.tone.a[ch] <= hi);
        }
      }
    }
  }
  assert.equal(seen.length, 1);
  assert.equal(seen[0].index, 1);
  assert.ok(near(cut.tone.since, 8, 1 / 90 + 1e-9), 'since is the eye time it began');
  assert.equal(cut.tone.k, 1);
  assert.ok(same(cut.tone.a, B.a) && same(cut.tone.b, B.b));
});

test('the crossing takes about two beats at any tempo, and the same level gives the same tones again', () => {
  for (const beatS of [0.4, 0.47, 0.6]) {
    const cut = createCut();
    const room = createToneRoom(cut.tone);
    room.setSections([{ t: 0, kind: 'intro', energy: 0.4 }], 1);
    let done = null;
    for (let t = 0; t < 3; t += 1 / 120) { room.step(0, t, beatS); if (done == null && cut.tone.k >= 1) done = t; }
    assert.ok(Math.abs(done - 2 * beatS) < 0.02, `beat ${beatS}: crossed in ${done.toFixed(3)} s`);
  }
  const runOnce = () => {
    const cut = createCut(), room = createToneRoom(cut.tone), out = [];
    room.setSections(SECTIONS, seedOf('113466'));
    run(cut, room, 0, 20, 1 / 60, (e) => out.push(lum(e.a).toFixed(6) + lum(e.b).toFixed(6)));
    return out;
  };
  assert.deepEqual(runOnce(), runOnce());
});

test('a seek back fades too, new sections start a new sequence, and before any section the tone is left alone', () => {
  const cut = createCut();
  const room = createToneRoom(cut.tone);
  const pink = { ...cut.tone.a };
  room.setSections(SECTIONS, 3);
  assert.equal(room.step(-1, 0, BEAT), null);
  assert.ok(same(cut.tone.a, pink), 'the stand-in pink until a section begins');
  run(cut, room, 0, 17, 1 / 60);
  assert.equal(cut.tone.index, 2);
  const ev = room.step(0, 3, BEAT);
  assert.equal(ev.index, 0, 'a seek back into the first section is a new tone');
  assert.equal(cut.tone.k, 0, 'and it fades in from what is shown');
  assert.equal(room.setSections(SECTIONS, 3), false, 'the same sections: nothing new');
  assert.equal(room.setSections(SECTIONS.slice(), 3), true, 'a new song');
  assert.equal(cut.tone.index, -1, 'the section in force is forgotten');
  assert.equal(room.step(5, 1, BEAT), null, 'an index past the sections is ignored');
});
