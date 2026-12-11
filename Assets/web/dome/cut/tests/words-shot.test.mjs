// Lane WORDSHOT (round 4): THE RULE ABOVE ALL RULES for the words. A word is in cut.live.words from the frame it is
// printed on the video to the last frame of its melt, wherever it is, and a shot judged on what the player saw last
// frame breaks it: in its first frame, far away on the video, travelling, hanging, and in its last frame. The play lane
// resolves real shots; here the frame order of main.js is kept (cut.tick, then the play lane's shot on last frame's
// list, then the words lane's frame).
import test from 'node:test';
import assert from 'node:assert/strict';
import { createCut, PLAY } from '../core/contract.js';
import { mount } from '../words/index.js';
import { goneAt, meltAt } from '../words/cursor.js';
import { resolveWordShot, ghostIntent, ghostWants, GHOST_INTENTS } from '../words/devshot.js';

const DT = 1 / 60;
const O = { x: 0, y: 0, z: 0 };

async function setup(params = null) {
  const cut = createCut();
  const h = await mount({ cut, dome: { preset: { id: 'trance', words: ['RELAX', 'DEEPER', 'OBEY', 'SINK'] } }, params });
  h.frame(DT);
  cut.setPhase('play');
  return { cut, h };
}

const listed = (cut, id) => { const L = cut.live.words; for (let i = 0; i < L.n; i++) if (L.list[i].id === id && L.list[i].hw > 0) return L.list[i]; return null; };

/** One frame in main.js's order; shotFn runs where the play lane would (after the tick, before the words lane). */
function step(cut, h, shotFn = null, dt = DT) { cut.tick(dt); if (shotFn) shotFn(); h.frame(dt); }

/** The play lane's shot at a listed word: aim from the seated eye at the box's middle, resolve on the list, emit. */
function shootAt(cut, entry, hand = 'right') {
  const L = Math.hypot(entry.pos.x, entry.pos.y, entry.pos.z);
  const dir = { x: entry.pos.x / L, y: entry.pos.y / L, z: entry.pos.z / L };
  const hit = resolveWordShot(cut.live.words, O, dir);
  if (!hit) return null;
  const e = cut.live.words.list[hit.index];
  const t = cut.time(), j = cut.judge(t);
  cut.emit('wordcut', { id: e.id, text: '', t, err: j.err, onBeat: j.onBeat, point: hit.point, dir, speed: 0, hand, strong: true });
  return e.id;
}

function runUntil(cut, h, cond, limit = 60 * 400) {
  for (let i = 0; i < limit; i++) { if (cond()) return true; step(cut, h); }
  return false;
}

test('an unshot word is listed in every frame from its first to its last, and never outside them', async () => {
  const { cut, h } = await setup();
  const w = cut.words.find((x) => !x.card);
  assert.ok(w, 'a lone word is planned');
  let first = null, last = null, gaps = 0, was = false;
  const passes = [];
  cut.on('wordpass', (e) => passes.push(e.id));
  while (cut.time() < goneAt(w) + 0.5) {
    step(cut, h);
    const t = cut.time();
    const on = !!listed(cut, w.id);
    if (on && first == null) first = t;
    if (on) last = t;
    if (was && !on && t < goneAt(w)) gaps++;
    if (on) assert.ok(t >= w.showAt && t < goneAt(w), 'listed only while on screen, at ' + t);
    was = on;
  }
  assert.ok(first != null && first - w.showAt < DT + 1e-9, 'listed in its first frame (' + first + ' for ' + w.showAt + ')');
  assert.ok(goneAt(w) - last <= DT + 1e-9, 'listed in its last frame (' + last + ' for ' + goneAt(w) + ')');
  assert.equal(gaps, 0, 'never drops out of the list while on screen');
  assert.ok(passes.includes(w.id), 'nobody shot it: it passed as it began to melt');
  h.dispose();
});

for (const moment of ['first', 'video', 'travelling', 'kick', 'hanging', 'melting', 'last']) {
  test('a word is hit and broken at any moment: ' + moment, async () => {
    const { cut, h } = await setup();
    const w = cut.words.find((x) => !x.card);
    const cuts = [];
    cut.on('wordcut', (e) => cuts.push(e));
    const want = {
      first: () => !!listed(cut, w.id),
      video: () => cut.time() >= (w.showAt + w.flyAt) / 2,
      travelling: () => cut.time() >= (w.flyAt + w.cutAt) / 2,
      kick: () => cut.time() >= w.flyAt + PLAY.leadS,
      hanging: () => cut.time() >= w.cutAt + 1,
      melting: () => cut.time() >= meltAt(w) + 0.3,
      // the frame after its last: the list still holds what the player saw in that last frame
      last: () => cut.time() + DT >= goneAt(w),
    }[moment];
    assert.ok(runUntil(cut, h, want), 'reached the moment');
    const entry = listed(cut, w.id);
    assert.ok(entry, 'listed at that moment (' + moment + ', t ' + cut.time().toFixed(3) + ')');
    const before = h.api.state().shot;
    let hitId = null;
    step(cut, h, () => { hitId = shootAt(cut, entry); });
    if (moment === 'last') assert.ok(cut.time() >= goneAt(w) - 1e-9, 'the shot came after its last frame was drawn');
    assert.equal(hitId, w.id, 'the shot resolves to the word');
    assert.equal(h.api.state().shot, before + 1, 'the words lane broke it');
    assert.equal(listed(cut, w.id), null, 'and it leaves the list at once');
    const ev = cuts[cuts.length - 1];
    assert.ok(ev.point && Number.isFinite(ev.point.x), 'the hit point travels with the event (the shatter starts there)');
    if (moment === 'kick') assert.equal(ev.onBeat, true, 'the shot on its kick is perfect');
    // a second shot at the same place hits nothing: no word is broken twice
    for (let i = 0; i < 3; i++) step(cut, h);
    const again = shootAt(cut, entry);
    assert.ok(again !== w.id);
    h.dispose();
  });
}

test('the far moments count as far: a word printed on the video is more than four metres out when it is shot', async () => {
  const { cut, h } = await setup();
  const w = cut.words.find((x) => !x.card);
  runUntil(cut, h, () => cut.time() >= w.showAt + 0.05);
  const e = listed(cut, w.id);
  assert.ok(Math.hypot(e.pos.x, e.pos.y, e.pos.z) > 4);
  step(cut, h, () => shootAt(cut, e));
  assert.equal(h.api.state().shotOnVideo, 1);
  assert.equal(h.api.state().shotFar, 1);
  h.dispose();
});

test('a shot beside every word hits nothing and changes nothing', async () => {
  const { cut, h } = await setup();
  const w = cut.words.find((x) => !x.card);
  runUntil(cut, h, () => cut.time() >= w.cutAt + 0.5);
  const e = listed(cut, w.id);
  const side = { x: e.pos.x + e.right.x * (e.hw + 1.2), y: e.pos.y, z: e.pos.z + e.right.z * (e.hw + 1.2) };
  const L = Math.hypot(side.x, side.y, side.z);
  assert.equal(resolveWordShot(cut.live.words, O, { x: side.x / L, y: side.y / L, z: side.z / L }), null);
  assert.ok(listed(cut, w.id));
  h.dispose();
});

test('the dev ghost (a probe aid, off unless asked) shoots one word in each of its intents and leaves one in six', async () => {
  assert.deepEqual(GHOST_INTENTS, ['first', 'kick', 'drift', 'hang', 'last', 'leave']);
  assert.equal(ghostIntent(0), 'first'); assert.equal(ghostIntent(5), 'leave'); assert.equal(ghostIntent(7), 'kick');
  const w = { flyAt: 1, cutAt: 4 };
  assert.equal(ghostWants(w, 'first', 0.1, true), true);
  assert.equal(ghostWants(w, 'kick', 1 + PLAY.leadS - 0.01, false), false);
  assert.equal(ghostWants(w, 'kick', 1 + PLAY.leadS, false), true);
  assert.equal(ghostWants(w, 'leave', 100, true), false);
  const { cut, h } = await setup({ get: (k) => (k === 'wordshot' ? 'ghost' : null) });
  const got = [];
  cut.on('wordcut', (e) => got.push(e));
  const lone = cut.words.filter((x) => !x.card);
  const end = goneAt(lone[Math.min(lone.length - 1, 6)]) + 1;
  while (cut.time() < end) step(cut, h);
  const by = h.api.state().dev.byIntent;
  for (const k of ['first', 'kick', 'drift', 'hang', 'last']) assert.ok(by[k] >= 1, 'the ghost shot in ' + k + ': ' + JSON.stringify(by));
  const kicks = got.filter((e) => ghostIntent(cut.words.findIndex((x) => x.id === e.id)) === 'kick');
  assert.ok(kicks.length && kicks.every((e) => e.onBeat), 'its kick shots are perfect');
  assert.ok(h.api.state().passed >= 1, 'it left one to melt');
  h.dispose();
});

test('with no dev knob the words lane never emits a wordcut of its own', async () => {
  const { cut, h } = await setup();
  let n = 0;
  cut.on('wordcut', () => n++);
  while (cut.time() < 120) step(cut, h, null, 1 / 30);
  assert.equal(n, 0);
  assert.ok(h.api.state().shown > 2 && h.api.state().passed > 2);
  h.dispose();
});
