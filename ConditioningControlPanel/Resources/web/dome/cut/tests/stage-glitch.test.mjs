// node --test dome/cut/tests/stage-glitch.test.mjs   round 11, lane BIRTH: the show cue 'glitch', the HEADS UP PICTURE (the
// glitch bubble's own effect over the view) performed in mode deeper for the entry's span: its ramp, under
// THEATER.bandCap * k, joined by the next, faded on its last 'cueend' and on a seek, a rejoined span never started twice,
// and ONE covering effect at a time with the spiral (the later one waits for the first and is skipped when too little is
// left). The payload's held picture is run frame by frame against a stand-in of the dome's effects. Made-up cues only.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { THEATER, SHOW, SHOW_CUES } from '../core/contract.js';
import { createStage, schedule, playsHere } from '../play/stage.js';
import { createPayload } from '../play/payload.js';
import { stage as harness, mountIt, frames } from './stage-harness.mjs';

const E = (id, at, end, cue, extra = {}) => ({ id, at, end, cue, k: 1, ramp: 0, text: null, pattern: null, ...extra });

function logged() {
  const log = [];
  const s = createStage({
    spiralOn: (o) => log.push(['spiral-on', o.k, o.ramp, o.t]), spiralTo: (k, t) => log.push(['spiral-to', k, t]), spiralOff: (t) => log.push(['spiral-off', t]),
    glitchOn: (o) => log.push(['glitch-on', o.k, o.ramp, o.t, o.end]), glitchTo: (k, t) => log.push(['glitch-to', k, t]), glitchOff: (t) => log.push(['glitch-off', t]),
    beatS: () => 0.5,
  });
  return { s, log };
}

test("'glitch' is a show cue the play lane performs", () => {
  assert.ok(SHOW_CUES.includes('glitch'));
  assert.equal(playsHere(E('g', 1, 3, 'glitch')), true);
});

test('glitch: starts with its ramp, a second one joins it, it fades on the last cueend; a seek ends it; a rejoin never starts it twice', () => {
  const { s, log } = logged();
  s.cue(E('a', 3, 8, 'glitch', { k: 0.6, ramp: 2 }), 3);
  s.cue(E('a', 3, 8, 'glitch', { k: 0.6, ramp: 2 }), 4);   // the same span again (a rejoin)
  s.cue(E('b', 7.5, 11, 'glitch', { k: 0.3 }), 7.5);
  s.cueend(E('a', 3, 8, 'glitch'), 8);
  assert.deepEqual(log.map((l) => l[0]), ['glitch-on', 'glitch-to'], 'one picture held, eased to the new strength, no fade between');
  assert.deepEqual(log[0].slice(1, 3), [0.6, 2], 'its strength and ramp');
  s.cueend(E('b', 7.5, 11, 'glitch'), 11);
  assert.deepEqual(log.at(-1), ['glitch-off', 11]);
  s.cue(E('c', 20, 30, 'glitch'), 20);
  s.clear(22);
  assert.deepEqual(log.at(-1), ['glitch-off', 22], 'a seek fades it');
  const st = s.stats();
  assert.equal(st.glitch, 2); assert.equal(st.glitchJoined, 1); assert.equal(st.band, null);
});

test('one covering effect at a time: a glitch inside a spiral waits for it and plays what is left; too little left is skipped', () => {
  const { s, log } = logged();
  s.cue(E('sp', 2, 6, 'spiral', { k: 0.5 }), 2);
  s.cue(E('g1', 4, 9, 'glitch', { k: 0.8 }), 4);     // waits, 3 s of it are left when the spiral ends
  s.cue(E('g2', 5, 6.2, 'glitch'), 5);                // waits, but only 0.2 s would be left: skipped
  assert.deepEqual(log.map((l) => l[0]), ['spiral-on'], 'nothing covers twice');
  s.cueend(E('sp', 2, 6, 'spiral'), 6);
  assert.deepEqual(log.map((l) => l[0]), ['spiral-on', 'spiral-off', 'glitch-on', 'glitch-to'], 'the glitch takes the view as the spiral leaves (g2 joined it)');
  const on = log.find((l) => l[0] === 'glitch-on');
  assert.equal(on[3], 6); assert.equal(on[4], 9, 'it runs to its own end');
  s.cueend(E('g2', 5, 6.2, 'glitch'), 6.2);
  s.cueend(E('g1', 4, 9, 'glitch'), 9);
  assert.deepEqual(log.at(-1), ['glitch-off', 9]);
  // a waiting cue whose own end comes first never shows
  const b = logged();
  b.s.cue(E('g', 1, 10, 'glitch'), 1);
  b.s.cue(E('sp', 2, 4, 'spiral'), 2);
  b.s.cueend(E('sp', 2, 4, 'spiral'), 4);
  b.s.cueend(E('g', 1, 10, 'glitch'), 10);
  assert.deepEqual(b.log.map((l) => l[0]), ['glitch-on', 'glitch-off']);
  assert.equal(b.s.stats().coverWaited, 1); assert.equal(b.s.stats().coverSkipped, 1);
  // and one left with less than SHOW.rejoinS when its turn comes is skipped
  const c = logged();
  c.s.cue(E('sp', 1, 5, 'spiral'), 1);
  c.s.cue(E('g', 2, 5 + SHOW.rejoinS * 0.5, 'glitch'), 2);
  c.s.cueend(E('sp', 1, 5, 'spiral'), 5);
  assert.deepEqual(c.log.map((l) => l[0]), ['spiral-on', 'spiral-off']);
  assert.equal(c.s.stats().coverSkipped, 1);
});

test('schedule counts the glitches beside the spirals', () => {
  const r = schedule([E('s', 1, 4, 'spiral'), E('g', 3, 7, 'glitch'), E('g2', 10, 12, 'glitch'), E('g3', 11, 13, 'glitch')]);
  assert.equal(r.spiral, 1); assert.equal(r.glitch, 2); assert.equal(r.glitchJoined, 1); assert.equal(r.coverWaited, 1); assert.equal(r.coverSkipped, 0);
});

// ---- the payload's held picture, against a stand-in of the dome's effects ------------------------------------------
function fakeEffects({ refuse = false } = {}) {
  const sent = [];
  const shell = { uniforms: { uOpacity: { value: 0 } }, setOpacity(v) { this.uniforms.uOpacity.value = v; } };
  const holds = { braindrain: { ch: { to: 0 }, deadline: Infinity } };
  let fired = 0, clock = 0, holdAt = -1;
  const fx = {
    mount() {}, unmount() {}, setWords() {}, setVeil() {}, setPalette() {},
    fire(kind) { fired++; if (refuse) return 'subword'; holdAt = clock + 0.1; return kind; },
    tick(step) {
      clock += step;
      // the dome's own glitch: its hold comes up (a deadline 3.8 s on) once its picture loaded, and it draws at 0.8
      if (holdAt >= 0 && clock >= holdAt) { holds.braindrain.ch.to = 0.8; holds.braindrain.deadline = clock * 1000 + 3800; holdAt = -1; }
      if (holds.braindrain.deadline !== Infinity && clock * 1000 >= holds.braindrain.deadline) { holds.braindrain.ch.to = 0; holds.braindrain.deadline = Infinity; }
      shell.uniforms.uOpacity.value = holds.braindrain.ch.to;
    },
    presenter: { state: { holds }, world: { shells: { braindrain: shell } } },
    source: { send(type, d) { sent.push([type, d && d.kind]); if (type === 'holdEnd') { holds.braindrain.ch.to = 0; holds.braindrain.deadline = Infinity; } } },
  };
  return { fx, shell, holds, sent, fired: () => fired };
}
function payloadWith(f, media = { items: [{ id: 'x' }], pick: async () => [] }) {
  const cut = { time: () => 0, emit() {} };
  const xr = { rig: {}, head: {} };
  return createPayload({ THREE: null, xr, cut, media, factory: () => f.fx });
}

test('the payload holds the heads up picture for its span, under bandCap * k, rising over its ramp, and fades it on washOff', async () => {
  const f = fakeEffects();
  const p = payloadWith(f);
  await p.ready;
  assert.equal(p.washOn({ k: 0.6, ramp: 2, cap: THEATER.bandCap }), true);
  const cap = THEATER.bandCap * 0.6;
  let most = 0, at1 = 0;
  for (let i = 1; i <= 60 * 12; i++) {
    p.frame(1 / 60, true);
    const v = f.shell.uniforms.uOpacity.value;
    most = Math.max(most, v);
    if (i === 60) at1 = v;
  }
  assert.ok(most <= cap + 1e-9, 'never over the cap: ' + most + ' > ' + cap);
  assert.ok(at1 > 0 && at1 <= cap * 0.5 + 1e-6, 'half way up its ramp at one second: ' + at1);
  assert.ok(Math.abs(f.shell.uniforms.uOpacity.value - cap) < 1e-6, 'held at the cap after 12 s, well past the dome own 3.8 s');
  assert.equal(f.holds.braindrain.deadline, Infinity); assert.ok(f.holds.braindrain.ch.to > 0);
  p.washTo(0.3);
  for (let i = 0; i < 60 * 4; i++) p.frame(1 / 60, true);
  assert.ok(f.shell.uniforms.uOpacity.value <= THEATER.bandCap * 0.3 + 0.01, 'eased to the joined strength');
  p.washOff();
  assert.deepEqual(f.sent.slice(-2), [['holdEnd', 'braindrain'], ['glitchEnd', undefined]]);
  const w = p.stats().wash;
  assert.equal(w.on, false); assert.equal(w.fired, 1); assert.equal(w.ended, 1); assert.equal(w.joined, 1); assert.equal(w.held, false);
  p.dispose();
});

test('no picture in the pool, or the comfort guard turning it into a word: it does not show', async () => {
  const empty = fakeEffects();
  const p = payloadWith(empty, { items: [], pick: async () => [] });
  await p.ready;
  assert.equal(p.washOn({ k: 1 }), false);
  assert.equal(empty.fired(), 0);
  const word = fakeEffects({ refuse: true });
  const q = payloadWith(word);
  await q.ready;
  assert.equal(q.washOn({ k: 1 }), false);
  assert.equal(q.stats().wash.refused, 1);
  p.dispose(); q.dispose();
});

test('deeper, mounted: a glitch cue runs through the play lane frame by frame with nothing thrown, and a seek ends it', async () => {
  const s = harness('');
  const errors = [];
  const origErr = console.error;
  console.error = (...a) => { errors.push(a.join(' ')); };
  try {
    s.cut.setMode('deeper');
    const h = await mountIt(s);
    s.cut.setShow([E('g', 1, 4, 'glitch', { k: 0.5, ramp: 1 }), E('sp', 2, 3, 'spiral', { k: 0.5 })]);
    await frames(s, h, 2.5);
    let st = h.api.stats();
    assert.equal(st.stage.glitch, 1, 'the glitch began');
    assert.equal(st.stage.coverWaited, 1, 'the spiral inside it waited');
    assert.ok(st.stage.band && st.stage.band.kind === 'glitch');
    await frames(s, h, 2);
    st = h.api.stats();
    assert.equal(st.stage.band, null, 'it ended on its cueend');
    assert.equal(st.stage.coverSkipped, 1, 'the spiral never got its turn');
    assert.equal(s.cut.score.score, 0);
    h.dispose();
  } finally { console.error = origErr; }
  assert.deepEqual(errors.filter((e) => /threw/.test(e)), [], 'no lane frame or listener threw');
});
