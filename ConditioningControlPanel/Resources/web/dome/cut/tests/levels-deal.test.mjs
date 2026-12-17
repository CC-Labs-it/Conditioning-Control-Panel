// node --test dome/cut/tests/levels-deal.test.mjs   lane LEVELS (round 10): the owner's "keep the bubbles and targets
// slightly closer to the center when they spown" and "we should have 3 levels of difficulty, this one is the first one
// (easy) adapt the levels adding more effects and targets to pop on beat for the other 2 (more hectic the more difficult
// it is)". The places nearer the middle (sync/plan.js spreadBox, sync/deal.js placeInward), the difficulties
// (sync/deal.js dealPlan, planToDeal) and the sync lane mounted in node dealing them at runtime. No browser.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';
import { createCut, makeGrid, DIFFICULTY, PLAY } from '../core/contract.js';
import { spreadBox, spreadPlace, FACE_DEFAULT, SPREAD, inPlanLimit, seedOf, beatsOf, KINDS } from '../sync/plan.js';
import { playFaceDeg } from '../sync/heart.js';
import { tiltFace, FIT_DEFAULT } from '../sync/screenFit.js';   // pass 22: the seated default tilts the face
import { checkLevel } from '../sync/level.js';
import { placeInward, dealPlan, planToDeal, dealStats, goneOf, unsteadyBeats, spreadSeedOf, DEAL } from '../sync/deal.js';

const here = path.dirname(fileURLToPath(import.meta.url));
const read = (id) => JSON.parse(readFileSync(new URL('../levels/' + id + '.json', import.meta.url), 'utf8'));
const IDS = ['113466', '109749', '42488', '39326', '87479', '71851', '113522', '92527', '113553'];
const dist = (a, b) => Math.hypot(a.az - b.az, a.el - b.el);
const beatsOfLevel = (l) => beatsOf(l.grid, l.duration);

function deal(l, difficulty, face = FACE_DEFAULT) {
  const placed = placeInward(l.plan, face, spreadSeedOf(l));
  return { placed, plan: dealPlan({ plan: placed, beats: beatsOfLevel(l), per: l.grid.beatsPerBar || 4, onsets: l.onsets, sure: l.beat.sure, duration: l.duration, difficulty, id: String(l.id), face }) };
}

// ---------------------------------------------------------------- the places nearer the middle
test('the spread keeps a target\'s middle about a quarter of the half spans inside the rim, both shapes', () => {
  assert.equal(SPREAD.inward, 0.22);
  for (const aspect of [9 / 16, 16 / 9]) for (const choice of ['far', 'near']) {
    const f = playFaceDeg(aspect, choice), b = spreadBox(f);   // pass 26: the play field keeps the size a portrait picture had
    assert.ok(b.az <= f.halfAz * (1 - SPREAD.inward) + 1e-9, aspect + ' ' + choice + ' az ' + b.az);
    assert.ok(b.hi <= f.hi - f.halfEl * SPREAD.inward + 1e-9 && b.lo >= Math.min(f.lo + f.halfEl * SPREAD.inward, SPREAD.floorEl + 1e9) - 1e-9);
    assert.ok(b.lo >= SPREAD.floorEl);
  }
});

test('the even sequence still keeps two in a row at least 15 degrees apart, as round 6 pinned', () => {
  for (const seed of [1, 0x0c07, seedOf('spread:113466'), 987654321]) {
    let prev = null, m = Infinity;
    for (let i = 0; i < 400; i++) { const p = { ...spreadPlace(i, seed) }; if (prev) m = Math.min(m, dist(p, prev)); prev = p; }
    assert.ok(m > 15, 'nearest two in a row ' + m.toFixed(1));
  }
});

test('placed inward: times, kinds and cards\' times kept, the places nearer the middle, his aimed ones never moved', () => {
  for (const id of IDS) {
    const l = read(id);
    const P = placeInward(l.plan, FACE_DEFAULT, spreadSeedOf(l));
    assert.equal(P.length, l.plan.length);
    let before = 0, after = 0;
    P.forEach((e, i) => {
      const o = l.plan[i];
      assert.deepEqual([e.type, e.kind, e.at, e.popAt, e.cards.length], [o.type, o.kind, o.at, o.popAt, o.cards.length]);
      e.cards.forEach((c, k) => assert.equal(c.cutAt, o.cards[k].cutAt));
      assert.ok(inPlanLimit(e.az, e.el));
      before += Math.abs(o.az) + Math.abs(o.el - FACE_DEFAULT.el); after += Math.abs(e.az) + Math.abs(e.el - FACE_DEFAULT.el);
    });
    if (id === '113466') assert.ok(after < before, id + ' nearer the middle on average: ' + after.toFixed(0) + ' < ' + before.toFixed(0));
    for (let i = 1; i < P.length; i++) assert.ok(dist(P[i], P[i - 1]) > 8, id + ' two in a row apart');
    assert.equal(checkLevel({ ...l, plan: P }).ok, true, id + ' ' + checkLevel({ ...l, plan: P }).why);
  }
  const aimed = { type: 'bubble', kind: 'spiral', at: 1, popAt: 1.42, az: 30, el: 20, aim: { az: 30, el: 20 }, cards: [] };
  const free = { type: 'card', at: 2, popAt: 2.42, az: 30, el: 35, cards: [{ cutAt: 5, az: 13.5, el: 5.1 }] };
  const out = placeInward([aimed, free], FACE_DEFAULT, 7);
  assert.equal(out[0], aimed, 'his aim is his: the same object');
  assert.notEqual(out[1], free);
  assert.equal(free.az, 30, 'the entry handed in is never written');
  const box = spreadBox(FACE_DEFAULT);
  assert.ok(Math.abs(out[1].az) <= box.az + 0.05 && out[1].el <= box.hi + 0.05);
  assert.equal(out[1].cards[0].cutAt, 5);
});

// ---------------------------------------------------------------- the difficulties
test('pass 25: easy is dealt too; a recorded take and a theater mode keep the plan itself', () => {
  const l = read('113466');
  const { placed, plan } = deal(l, 'easy');
  assert.notEqual(plan, placed);
  assert.ok(plan.length >= 2 * placed.length, 'easy ' + plan.length);
  assert.equal(planToDeal({ level: l, difficulty: 'easy', recording: true }).plan.length, l.plan.length);
  assert.equal(planToDeal({ level: l, difficulty: 'easy', mode: 'watch' }).plan.length, l.plan.length);
});

test('every difficulty keeps every easy entry and adds on the beats, within every limit', () => {
  for (const id of IDS) {
    const l = read(id);
    const beats = beatsOfLevel(l), per = l.grid.beatsPerBar || 4;
    const beatS = (beats[beats.length - 1] - beats[0]) / (beats.length - 1);
    const sizes = [];
    for (const d of ['easy', 'medium', 'hard']) {
      const D = DIFFICULTY[d];
      const { placed, plan } = deal(l, d);
      // the level's own: times, types, kinds and places kept (pass 25: a lone card's float may be slower, a lone card
      // may be special)
      const own = plan.filter((e) => !e.extra);
      // pass 31 (LEVELS): all but an own entry that cannot be gone before the video ends (the deal's slower float may move
      // a lone card's edge, so the kept count is read against the deal's own measure of what it dealt)
      const fits = placed.filter((o) => !!o.aim || goneOf(o, beatS, D.approach) <= l.duration + 1e-6 || own.some((e) => e.popAt === o.popAt && e.at === o.at));
      assert.equal(own.length, fits.length, 'every easy entry kept that can be gone before the end');
      for (const e of own) assert.ok(goneOf(e, beatS, D.approach) <= l.duration + 1e-6 || !!e.aim, id + ' ' + d + ' an own entry past the end');
      own.forEach((e) => { const o = placed.find((x) => x.popAt === e.popAt && x.at === e.at); assert.ok(o, 'kept'); assert.deepEqual([e.type, e.kind, e.az, e.el], [o.type, o.kind, o.az, o.el]); });
      // pass 25 (director): the count is the larger of the multiple and DEAL.perS a second of the video
      const cap = Math.max(Math.round(placed.length * D.targets), Math.round(DEAL.perS[d] * l.duration));
      assert.ok(plan.length <= cap && plan.length > placed.length, id + ' ' + d + ' ' + plan.length + ' of ' + cap);
      for (let i = 1; i < plan.length; i++) assert.ok(plan[i].at >= plan[i - 1].at, 'sorted by at');
      const added = plan.filter((e) => e.extra);
      const fill = added.filter((e) => !e.hole);
      for (const e of added) {
        const n = beats.findIndex((b) => Math.abs(b - e.popAt) < 1e-3);
        const half = beats.findIndex((b, k) => k + 1 < beats.length && Math.abs((b + beats[k + 1]) / 2 - e.popAt) < 1e-3);
        assert.ok(n >= 0 || half >= 0 || e.popAt > beats[beats.length - 1] || e.popAt < beats[0], 'on a beat of the grid or the eighth after one');
        for (const o of plan) if (o !== e) assert.ok(Math.abs(o.popAt - e.popAt) >= beatS / 4 - 1e-3, 'never within a sixteenth');
        assert.ok(Math.abs(e.at - (e.popAt - PLAY.leadS)) < 1e-3);
        assert.ok(inPlanLimit(e.az, e.el));
      }
      // never more than perBar in a bar the fill dealt into (a hole's target answers no bar)
      const barOf = (t) => Math.floor(beats.findIndex((b) => Math.abs(b - t) < beatS / 2 + 1e-6) / per);
      for (const e of fill) if (barOf(e.popAt) >= 0) assert.ok(plan.filter((o) => barOf(o.popAt) === barOf(e.popAt)).length <= D.perBar + 1, 'per bar');
      // the lone cards' share, every kind of bubble, a flash carrying its cards
      assert.ok(plan.filter((e) => e.type === 'card').length / plan.length >= 0.65 - 1e-9, id + ' ' + d + ' cards');
      for (const e of added) if (e.type === 'bubble') assert.ok(KINDS.includes(e.kind) && (e.kind !== 'flash' || e.cards.length === 3));
      // nothing the fill added lands on anything in the air with it
      for (const e of fill) for (const o of plan) {
        if (o === e || o.hole || !(o.at < goneOf(e, beatS, D.approach) && goneOf(o, beatS, D.approach) > e.at)) continue;
        const oa = o.aim ? o.aim : o;
        if (dist(e, oa) < SPREAD.gapDeg - 1e-6) assert.fail(id + ' ' + d + ' too near: ' + dist(e, oa).toFixed(1));
      }
      assert.equal(checkLevel({ ...l, plan }).ok, true, id + ' ' + d + ': ' + checkLevel({ ...l, plan }).why);
      sizes.push(plan.length);
      // the same additions on every run
      assert.deepEqual(deal(l, d).plan, plan);
    }
    assert.ok(sizes[1] > sizes[0], id + ' hard is more hectic than medium');
  }
});

test('kicks come first, then snares, then plain beats', () => {
  // a grid of 64 beats, kicks on the one of each bar, snares on the three, an easy plan of one target every 8 beats
  const beats = Array.from({ length: 64 }, (_, i) => 1 + i * 0.5);
  const onsets = { kick: beats.filter((_, i) => i % 4 === 0).map((t) => [t, 0.9]), snare: beats.filter((_, i) => i % 4 === 2).map((t) => [t, 0.9]) };
  const plan = [];
  for (let n = 4; n < 60; n += 8) plan.push({ type: 'card', at: beats[n] - PLAY.leadS, popAt: beats[n], az: 0, el: 10, cards: [{ cutAt: beats[n] + 3, az: 0, el: 0 }] });
  // pass 25: what closes a hole goes by the hole's middle (a kick a little first); the fill goes by strength
  const out = dealPlan({ plan, beats, onsets, difficulty: 'medium', id: 'kicks', breathe: false });
  const holes = out.filter((e) => e.hole).length;
  const added = out.filter((e) => e.extra && !e.hole).map((e) => beats.indexOf(e.popAt) % 4);
  assert.ok(added.length > 0);
  const firstOther = added.findIndex((k) => k !== 0);
  assert.ok(out.filter((e) => e.extra && !e.hole).length + holes >= 2 * plan.length, 'a lot more');
  assert.ok(added.every((k) => k === 0 || k === 2), 'the holes took the free kicks, then snares before plain beats: ' + added.join(' ') + ' ' + firstOther);
  const hard = dealPlan({ plan, beats, onsets, difficulty: 'hard', id: 'kicks', breathe: false }).filter((e) => e.extra && !e.hole).map((e) => beats.indexOf(e.popAt) % 4);
  assert.ok(!hard.includes(1) || hard.includes(2), 'a plain beat only once a snare has been taken');
});

test('the difficulty runs only in play, never while recording; a video with no analysis goes denser on the live beat', () => {
  const l = read('113466');
  const harder = planToDeal({ level: l, mode: 'play', difficulty: 'hard' }).plan;
  assert.ok(harder.length > l.plan.length);
  for (const [mode, recording] of [['watch', false], ['deeper', false], ['bubbles', false], ['play', true]]) {
    const r = planToDeal({ level: l, mode, recording, difficulty: 'hard' });
    assert.equal(r.plan.length, l.plan.length, mode + ' ' + recording + ': the easy plan');
  }
  // no level: nothing until the live follower has a steady beat, then the planner's plan made denser
  const pulse = makeGrid({ bpm: 100 });
  assert.equal(planToDeal({ level: null, difficulty: 'hard', grid: pulse, runLen: 120 }).plan, null);
  assert.equal(planToDeal({ level: null, difficulty: 'easy', grid: makeGrid({ bpm: 124, source: 'analysis' }), runLen: 120 }).source, 'live', 'pass 25: easy is dealt on the live beat too');
  assert.equal(planToDeal({ level: null, difficulty: 'easy', mode: 'watch', grid: makeGrid({ bpm: 124, source: 'analysis' }), runLen: 120 }).plan, null, 'a theater mode: the play lane\'s own');
  const liveGrid = makeGrid({ bpm: 124, offset: 0.3, source: 'analysis' });
  const med = planToDeal({ level: null, difficulty: 'medium', grid: liveGrid, runLen: 120 });
  const hard = planToDeal({ level: null, difficulty: 'hard', grid: liveGrid, runLen: 120 });
  assert.equal(med.source, 'live');
  assert.ok(hard.plan.length > med.plan.length && med.plan.filter((e) => e.extra).length > 0);
  // a gridless catalogue level: its own plan, denser on the live beat
  const gl = { id: '9', gridless: true, hand: true, handInfo: { from: 'track' }, grid: { bpm: 100, offset: 0, beats: null, beatsPerBar: 4, sections: [] },
    plan: [10, 20, 30, 40, 50].map((t) => ({ type: 'bubble', kind: 'spiral', at: t - PLAY.leadS, popAt: t, az: 0, el: 10, cards: [] })) };
  const g = planToDeal({ level: gl, difficulty: 'hard', grid: liveGrid, runLen: 120 });
  assert.equal(g.source, 'live');
  assert.ok(g.plan.length > 5 && g.plan.filter((e) => !e.extra).length === 5);
  assert.equal(planToDeal({ level: gl, difficulty: 'hard', grid: pulse, runLen: 120 }).plan.length, 5, 'no steady beat yet: as it is');
});

test('the numbers for the nine committed levels (analysed plans) at each difficulty', () => {
  const rows = [];
  for (const id of IDS) {
    const l = read(id);
    const r = ['easy', 'medium', 'hard'].map((d) => dealStats(deal(l, d).plan, beatsOfLevel(l), 4, d));
    assert.ok(r[0].targets < r[1].targets && r[1].targets < r[2].targets);
    assert.ok(r[2].busiestBar <= DIFFICULTY.hard.perBar);
    rows.push(id + ' ' + r.map((s) => s.targets).join('/'));
  }
  assert.equal(rows.length, 9);
});

// ---------------------------------------------------------------- the sync lane mounted, dealing at runtime
const webRoot = path.resolve(here, '..', '..', '..');
class FakeCanvas { constructor(w = 1, h = 1) { this.width = w; this.height = h; } getContext() { return null; } }
globalThis.document = globalThis.document || { createElement: () => new FakeCanvas(), addEventListener() {}, removeEventListener() {} };
globalThis.location = globalThis.location || { search: '', pathname: '/dome/cut/', href: 'http://localhost/dome/cut/' };
registerHooks({ resolve(spec, ctx, next) { return spec.startsWith('/dtrh/') ? { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true } : next(spec, ctx); } });

test('the sync lane deals the plan at runtime: placed inward on arrival, denser on a harder difficulty, easy again in a theater mode', async () => {
  const level = read('113466');
  const was = { fetch: globalThis.fetch, error: console.error };
  const errors = [];
  console.error = (...a) => { errors.push(a.map((x) => String(x && x.message || x)).join(' ')); };
  globalThis.fetch = async (url) => {
    const u = String(url);
    if (u.includes('/levels/113466.json')) return { ok: true, status: 200, json: async () => JSON.parse(JSON.stringify(level)) };
    return { ok: false, status: 404, json: async () => ({}) };
  };
  try {
    const { mount } = await import('../sync/index.js');
    const cut = createCut();
    let clock = 0;
    cut.setClock(() => clock);
    const h = await mount({ THREE: null, renderer: null, scene: null, world: null, field: null, xr: null, dome: null, media: null, cut, boot: null, shell: null, params: new URLSearchParams('') });
    const plans = [];
    cut.on('plan', (p) => plans.push(p));
    cut.setTrack({ id: '113466', duration: 134.8, capS: null, video: { videoWidth: 360, videoHeight: 640, readyState: 4 }, audio: null });
    for (let i = 0; i < 50 && !cut.plan; i++) await new Promise((r) => setTimeout(r, 5));
    assert.ok(cut.plan, 'the level\'s plan arrived');
    const easy = cut.plan;
    assert.ok(easy.length >= 100, 'pass 25: easy is dealt, ' + easy.length);
    const face = tiltFace(playFaceDeg(360 / 640, 'far'), FIT_DEFAULT);
    const want = placeInward(level.plan, face, spreadSeedOf(level));
    // pass 30 (lane CHOREO): the page deals the choreographed plan (its places follow the song, sync/choreo.js); the
    // knob choreo=off is the deal placed inward as before
    assert.equal(easy.filter((e) => !e.extra).length, want.length, 'every level entry kept');
    assert.deepEqual(easy, planToDeal({ level, mode: 'play', difficulty: 'easy', face, id: '113466' }).plan, 'the choreographed deal on the video\'s own face');
    assert.deepEqual(planToDeal({ level, mode: 'play', difficulty: 'easy', face, id: '113466', choreo: 'off' }).plan.filter((e) => !e.extra).map((e) => [e.az, e.el]),
      want.map((e) => [e.az, e.el]), 'choreo=off: placed inward on the video\'s own face');
    // a run starts: nothing changed, nothing dealt again
    const n0 = plans.length;
    cut.setPhase('countdown'); cut.setPhase('play');
    assert.equal(plans.length, n0, 'an easy run gets the plan it had');
    for (let i = 0; i < 3; i++) { clock += 1 / 60; cut.tick(1 / 60); h.frame(1 / 60); }
    cut.setDifficulty('hard');
    assert.ok(cut.plan.length > 100 && cut.plan.length <= Math.round(50 * DIFFICULTY.hard.targets), 'hard: ' + cut.plan.length);
    assert.equal(h.api.stats().deal.difficulty, 'hard');
    cut.setMode('watch');
    assert.equal(cut.plan.length, 50, 'a theater run deals the easy plan');
    cut.setMode('play');
    cut.setDifficulty('medium');
    assert.ok(cut.plan.length > easy.length, 'medium: ' + cut.plan.length);
    for (let i = 0; i < 3; i++) { clock += 1 / 60; cut.tick(1 / 60); h.frame(1 / 60); }
    h.dispose();
    // the look cannot mount without three.js here (its own try says so); nothing the lane runs may throw
    assert.deepEqual(errors.filter((e) => /\[cut\] (listener|a lane)|is not defined/.test(e)), []);
    assert.ok(errors.every((e) => /the look failed to mount/.test(e)), errors.join(' / '));
  } finally { globalThis.fetch = was.fetch; console.error = was.error; }
});

test('DEAL numbers stay as the log says', () => {
  assert.equal(DEAL.unsteadyBars, 2);
  assert.equal(SPREAD.gapDeg, 8);
});
