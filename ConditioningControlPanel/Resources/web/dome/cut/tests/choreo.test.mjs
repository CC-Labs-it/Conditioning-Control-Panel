// node --test dome/cut/tests/choreo.test.mjs   pass 30, lane CHOREO: the owner, "atm the levels we made are quite random,
// even tho they should synch to music". The choreographer (sync/choreo.js) re-chooses a dealt plan's places, types,
// kinds and special cards by the song: figures over the field, the music picking the place, a returning motif getting
// its figures back (mirrored on every second return), the song's shape, types by role. Times never change, choreo=off
// is the pass 29 deal, a hand level from a catalogue track reaches it, a cut-level/3 written by hand is read. No browser.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync, readdirSync } from 'node:fs';
import { DIFFICULTY, DIFFICULTIES, PLAY, makeGrid } from '../core/contract.js';
import { beatsOf, inPlanLimit, KINDS, FACE_DEFAULT, spreadBox } from '../sync/plan.js';
import { planToDeal, placeInward, dealPlan, spreadSeedOf, dealIdOf } from '../sync/deal.js';
import { choreograph, choreoOf, songShape, CHOREO, CHOREO_VERSION, FIGURES } from '../sync/choreo.js';
import { chooseLevel } from '../sync/hand.js';
import { checkLevel } from '../sync/level.js';
import { isLoneCard } from '../core/variants.js';
import { choreoStats } from './choreo-stats.mjs';

const dir = new URL('../levels/', import.meta.url);
const LEVELS = readdirSync(dir).filter((f) => /^\d+\.json$/.test(f)).map((f) => JSON.parse(readFileSync(new URL(f, dir), 'utf8')));
const read = (id) => LEVELS.find((l) => String(l.id) === String(id));
const dealt = (l, d, choreo = '1', forced = null) => planToDeal({ level: l, mode: 'play', difficulty: d, id: String(l.id), forced, choreo }).plan;

test('the version, the knob', () => {
  assert.equal(CHOREO_VERSION, 'choreo/1');
  assert.equal(choreoOf(''), '1');
  assert.equal(choreoOf('?choreo=off'), 'off');
  assert.equal(choreoOf('?a=1&choreo=0'), 'off');
  assert.equal(choreoOf('?choreo=1'), '1');
  assert.ok(FIGURES.length >= 8, 'at least eight figures');
});

test('choreo=off is the pass 29 deal, entry for entry', () => {
  const l = read('39326');
  const placed = placeInward(l.plan, FACE_DEFAULT, spreadSeedOf(l));
  const own = dealPlan({ plan: placed, beats: beatsOf(l.grid, l.duration), per: 4, onsets: l.onsets, sure: l.beat.sure, duration: l.duration, difficulty: 'medium', id: dealIdOf(l) });
  assert.deepEqual(dealt(l, 'medium', 'off'), own);
});

test('times never change, nothing handed in is written, the same plan on every run, an aimed entry is the same object', () => {
  const l = read('113466');
  const beats = beatsOf(l.grid, l.duration);
  const placed = placeInward(l.plan, FACE_DEFAULT, spreadSeedOf(l));
  const plan = dealPlan({ plan: placed, beats, per: 4, onsets: l.onsets, sure: l.beat.sure, duration: l.duration, difficulty: 'hard', id: '113466' });
  plan[5] = { ...plan[5], aim: { az: 3, el: 9 } };
  const before = JSON.stringify(plan);
  const args = { level: l, plan, grid: l.grid, beats, per: 4, duration: l.duration, difficulty: 'hard', id: '113466', face: FACE_DEFAULT };
  const a = choreograph(args), b = choreograph(args);
  assert.equal(JSON.stringify(plan), before, 'the dealt plan is never written');
  assert.deepEqual(a, b);
  assert.equal(a.length, plan.length);
  a.forEach((e, i) => { assert.equal(e.at, plan[i].at); assert.equal(e.popAt, plan[i].popAt); });
  assert.equal(a[5], plan[5], 'his aim is his');
  // a kept card keeps its arrival time; every bubble's flight still ends before the video does
  a.forEach((e, i) => { if (e.type === 'card' && plan[i].type === 'card') assert.equal(e.cards[0].cutAt, plan[i].cards[0].cutAt); });
  assert.equal(a.choreo.version, CHOREO_VERSION);
});

test('every level and difficulty: inside the field, the types\' shares kept, every bubble a kind, a flash with its three cards, a level the page accepts', () => {
  for (const l of LEVELS) for (const d of DIFFICULTIES) {
    const off = dealt(l, d, 'off'), on = dealt(l, d);
    assert.equal(on.length, off.length);
    const cardsOff = off.filter(isLoneCard).length, cardsOn = on.filter(isLoneCard).length;
    assert.ok(cardsOn / on.length >= Math.min(0.65, cardsOff / off.length) - 1e-9, l.id + ' ' + d + ' cards ' + cardsOn + ' of ' + on.length);
    const fOn = on.filter((e) => e.kind === 'flash').length, fOff = off.filter((e) => e.kind === 'flash').length;
    assert.ok(fOn <= fOff && fOn >= 0.45 * fOff, l.id + ' ' + d + ' flash bubbles ' + fOn + ' of the deal\'s ' + fOff + ' (never more: the pools)');
    for (const e of on) {
      assert.ok(inPlanLimit(e.az, e.el), l.id + ' ' + d + ' place ' + e.az + ',' + e.el);
      if (e.type === 'bubble') { assert.ok(KINDS.includes(e.kind)); assert.equal(e.cards.length, e.kind === 'flash' ? 3 : 0); assert.equal(e.variant, undefined); }
      else { assert.equal(e.kind, undefined); assert.equal(e.cards.length, 1); }
    }
    if (d === 'easy') assert.equal(checkLevel({ ...l, plan: on }).ok, true, l.id + ' ' + checkLevel({ ...l, plan: on }).why);
  }
});

test('the figures: every kind is used over the levels, a drop opens with a wall, a break holds the middle', () => {
  const used = new Set();
  let walls = 0, drops = 0, holdsWide = 0, holds = 0;
  for (const l of LEVELS) {
    const P = dealt(l, 'easy');
    for (const e of P) if (e.figure) used.add(e.figure);
    const S = songShape({ level: l, grid: l.grid, beats: beatsOf(l.grid, l.duration), per: 4, duration: l.duration });
    for (const t of S.drops) {
      const first = P.find((e) => e.popAt >= t - 0.3);
      if (!first) continue;
      drops++;
      if (first.figure === 'wall') walls++;
    }
    const box = spreadBox(FACE_DEFAULT);
    for (const e of P) if (e.figure === 'hold') { holds++; if (Math.abs(e.az) > box.az * 0.75) holdsWide++; }
  }
  for (const f of ['stream', 'answer', 'fan', 'stair', 'ring', 'burst', 'wall', 'hold']) assert.ok(used.has(f), 'figure ' + f + ' used');
  assert.ok(walls >= 0.8 * drops, 'drops opening on a wall: ' + walls + ' of ' + drops);
  assert.ok(holdsWide <= 0.25 * holds, 'a break keeps to the middle: ' + holdsWide + ' wide of ' + holds);
});

test('motif memory and the numbers: types come back on returns, the targets still ripen where they did', () => {
  let back = 0, typeBack = 0, n = 0;
  for (const l of LEVELS) {
    const on = choreoStats(l, dealt(l, 'easy'), 'easy'), off = choreoStats(l, dealt(l, 'easy', 'off'), 'easy');
    assert.equal(on.hit40, off.hit40, 'the timing is the deal\'s');
    if (on.returning) { n++; back += on.back; typeBack += on.typeBack; assert.ok(on.typeBack >= off.typeBack - 0.15, l.id + ' types come back'); }
  }
  assert.ok(typeBack / n >= 0.85, 'types back on returns ' + (typeBack / n).toFixed(2));
  assert.ok(back / n >= 0.2, 'places back on returns ' + (back / n).toFixed(2));
});

// ---------------------------------------------------------------- a cut-level/3 written by hand
function fixture3({ kind = 'beat', voice = [], cuts = [] } = {}) {
  // 120 BPM, 4/4, 96 bars (192 s); a kick on every beat, a snare on two and four; phrases of 4 bars, motifs
  // A B A A B A ... ; sections intro, build, drop, break, drop (the finale), outro
  const beatS = 0.5, n = 384, beats = Array.from({ length: n }, (_, i) => Math.round(i * beatS * 1e4) / 1e4);
  const sections = [{ t: 0, kind: 'intro', energy: 0.3 }, { t: 16, kind: 'build', energy: 0.6 }, { t: 32, kind: 'drop', energy: 0.95 },
    { t: 96, kind: 'break', energy: 0.2 }, { t: 128, kind: 'drop', energy: 0.95 }, { t: 184, kind: 'outro', energy: 0.3 }];
  const phrases = [];
  for (let p = 0; p < 24; p++) phrases.push({ t: p * 8, end: (p + 1) * 8, bars: 4, motif: [0, 1, 0, 0][p % 4] });
  const kick = beats.map((t) => [t, 0.9]), snare = beats.filter((_, i) => i % 2 === 1).map((t) => [t + 0.002, 0.8]);
  return {
    format: 'cut-level/3', id: 'fix3', duration: 192, analysis: { bpm: 120, kind, sure_share: 1 },
    grid: { bpm: 120, offset: 0, beats, beatsPerBar: 4, sections, source: 'file' },
    beat: { kick: beats.map(() => 0.9), onset: beats.map(() => 0.5), pan: beats.map(() => 0), bright: beats.map(() => 0.5), sure: beats.map(() => 1) },
    curves: { rate: 20, level: Array(192 * 20).fill(50), kick: [], bass: [], mid: [], high: [] },
    onsets: { kick, snare, hat: [] }, drops: [{ t: 32, bar: 16, strength: 1 }, { t: 128, bar: 64, strength: 1 }], builds: [{ t: 16, end: 32, bars: 8 }],
    marks: { bars: [], phrases: phrases.map((p) => p.t) }, phrases, voice, cuts, key: { tonic: 9, mode: 'minor', sure: 0.4 },
    finale: { t: 128, end: 184 }, gen: { choreo: CHOREO_VERSION, analyse: 'cut-analyze/3' },
    // a plan of its own: a lone card every two beats, each on a kick
    plan: beats.filter((t, i) => i >= 8 && i % 2 === 0 && t < 180).map((t) => ({ type: 'card', at: t - PLAY.leadS, popAt: t, az: 0, el: 10, cards: [{ cutAt: t + 5, az: 0, el: 0 }] })),
  };
}

test('cut-level/3 by hand: its phrases and motifs, its finale, its cuts are read', () => {
  const L = fixture3({ cuts: [[44.0, 0.9]] });
  const S = songShape({ level: L, grid: L.grid, beats: L.grid.beats, per: 4, duration: L.duration });
  assert.equal(S.from.phrases, 'level');
  assert.equal(S.from.finale, 'level');
  assert.deepEqual(S.phrases.slice(0, 4).map((p) => p.motif), [0, 1, 0, 0]);
  const P = planToDeal({ level: L, mode: 'play', difficulty: 'easy', id: 'fix3' }).plan;
  // the cut at 44 s (beat 8 of the phrase from 40) starts a new figure there
  const inPhrase = P.filter((e) => e.popAt >= 40 && e.popAt < 48);
  const before = inPhrase.filter((e) => e.popAt < 44 - 0.01), after = inPhrase.filter((e) => e.popAt >= 44 - 0.01);
  assert.ok(before.length && after.length);
  assert.notEqual(before[before.length - 1].chunk, after[0].chunk, 'a figure starts on the cut');
  // the finale plays its figures at their fullest: wider than the build's
  const box = spreadBox(FACE_DEFAULT);
  const width = (a, z) => { const xs = P.filter((e) => e.popAt >= a && e.popAt < z).map((e) => e.az); return Math.max(...xs) - Math.min(...xs); };
  assert.ok(width(128, 184) >= width(16, 32), 'finale ' + width(128, 184) + ' build ' + width(16, 32));
  assert.ok(width(128, 184) >= box.az * 1.5);
});

test('cut-level/3 by hand: a returning motif gets its figures back, mirrored on every second return', () => {
  const L = fixture3();
  const P = choreograph({ level: L, plan: L.plan, grid: L.grid, beats: L.grid.beats, per: 4, duration: L.duration, difficulty: 'easy', id: 'fix3', face: FACE_DEFAULT });
  const of = (p) => P.filter((e) => e.phrase === p);
  // motif 0 plays in phrases 0, 2, 3, 6, 7 (4 opens the drop: its own script): 2 is its first return, 3 its second
  // (mirrored), 6 its third, 7 its fourth (mirrored)
  let same = 0, mirrored = 0, pairs = 0;
  for (const [a, b, mir] of [[2, 3, true], [2, 6, false], [6, 7, true], [3, 7, false]]) {
    const A = of(a), B = of(b);
    assert.ok(A.length >= 3 && A.length === B.length, a + '/' + b + ' ' + A.length + ' ' + B.length);
    assert.equal(B[0].back, true);
    assert.equal(B[0].mirror !== A[0].mirror, mir);
    for (let i = 0; i < A.length; i++) {
      pairs++;
      assert.equal(A[i].figure, B[i].figure, 'the same figure');
      assert.equal(A[i].type, B[i].type, 'the same type');
      if (Math.abs(B[i].el - A[i].el) <= 0.5 && Math.abs(B[i].az - (mir ? -A[i].az : A[i].az)) <= 0.5) (mir ? mirrored++ : same++);
    }
  }
  assert.ok(same + mirrored >= 0.7 * pairs, 'places back ' + (same + mirrored) + ' of ' + pairs);
  assert.ok(mirrored > 0 && same > 0);
});

test('cut-level/3 by hand: a spoken video drifts one target at a time round the field; voice spans favour the word bubbles', () => {
  const L = fixture3({ kind: 'spoken', voice: [{ t: 40, end: 60 }] });
  const plan = dealPlan({ plan: L.plan, beats: L.grid.beats, per: 4, onsets: L.onsets, duration: L.duration, difficulty: 'easy', id: 'fix3' });
  const P = choreograph({ level: L, plan, grid: L.grid, beats: L.grid.beats, per: 4, duration: L.duration, difficulty: 'easy', id: 'fix3', face: FACE_DEFAULT });
  assert.ok(P.every((e) => e.figure === 'drift'), 'every figure a drift');
  const inVoice = P.filter((e) => e.type === 'bubble' && e.popAt >= 40 && e.popAt < 60 && e.kind !== 'flash');
  assert.ok(inVoice.length > 0 && inVoice.every((e) => e.kind === 'subliminal'), 'word bubbles in the voice span: ' + inVoice.map((e) => e.kind).join(' '));
});

test('a catalogue track\'s hand level (level=track) over its analysis, and one with no analysis on the live beat, are both choreographed', () => {
  const l = read('39326');
  const hand = { format: 'cut-hand/1', id: '39326', grid: { bpm: l.grid.bpm, offset: l.grid.offset, beatsPerBar: 4 }, plan: l.plan.slice(0, 11).map((e) => ({ ...e, from: 'fill' })),
    words: [], handInfo: { from: 'track' }, sections: [], drops: [] };
  const pick = chooseLevel({ analysed: l, hand, want: true, id: '39326' });
  assert.equal(pick.source, 'hand');
  const on = planToDeal({ level: pick.level, mode: 'play', difficulty: 'easy', id: '39326' });
  const off = planToDeal({ level: pick.level, mode: 'play', difficulty: 'easy', id: '39326', choreo: 'off' });
  assert.equal(on.source, 'level');
  assert.equal(on.plan.length, off.plan.length);
  assert.ok(on.plan.filter((e) => e.figure).length === on.plan.length, 'every entry on a figure');
  assert.notDeepEqual(on.plan.map((e) => [e.az, e.el]), off.plan.map((e) => [e.az, e.el]));
  const bare = chooseLevel({ analysed: null, hand, want: true, id: '39326' });
  assert.equal(bare.level.gridless, true);
  const live = planToDeal({ level: bare.level, mode: 'play', difficulty: 'easy', grid: makeGrid({ bpm: 126, offset: 0.01, source: 'analysis' }), runLen: 99, id: '39326' });
  assert.equal(live.source, 'live');
  assert.ok(live.plan.length > 11 && live.plan.every((e) => e.figure), 'the live deal is choreographed too');
  // the page's own knob: choreo=off in the address reaches the deal when no caller says otherwise
  const was = globalThis.location;
  try {
    globalThis.location = { search: '?choreo=off' };
    assert.deepEqual(planToDeal({ level: pick.level, mode: 'play', difficulty: 'easy', id: '39326' }).plan, off.plan);
  } finally { globalThis.location = was; }
});

test('the special cards by role: barred where kicks run, the shares as the deal\'s; the variant= switch honoured', () => {
  const l = read('103899');
  for (const d of DIFFICULTIES) {
    const P = dealt(l, d), L = P.filter(isLoneCard);
    const b = P.filter((e) => e.variant === 'barred').length / L.length, w = P.filter((e) => e.variant === 'wild').length / L.length;
    assert.ok(b >= 0.08 && b <= 0.16 + 1e-9 && w >= 0.07 && w <= 0.14, d + ' ' + b.toFixed(3) + ' ' + w.toFixed(3));
  }
  assert.equal(dealt(l, 'easy', '1', 'off').filter((e) => e.variant).length, 0);
  assert.ok(dealt(l, 'easy', '1', 'wild').filter(isLoneCard).every((e) => e.variant === 'wild'));
  assert.ok(CHOREO.barred === 0.12 && CHOREO.wild === 0.1);
});

// ---------------------------------------------------------------- round 2 (the director, after the first hand-back)
test('round 2: a returning phrase gets its figure back as a shape (mirrored on every second return, one whole shift a figure)', () => {
  let n = 0, k = 0, gapSeen = 0, targets = 0;
  for (const l of LEVELS) {
    const r = choreoStats(l, dealt(l, 'easy'), 'easy');
    n += r.ret2; k += (r.shape || 0) * r.ret2; gapSeen += r.gapSeen; targets += r.targets;
  }
  assert.ok(k / n >= 0.5, 'figures back on returns ' + (k / n).toFixed(2) + ' of ' + n);
  assert.ok(gapSeen <= targets * 0.001, 'the gap as the seat sees it: ' + gapSeen + ' of ' + targets);
});

test('round 2: a break holds one slow line of cards through the middle', () => {
  let holds = 0;
  for (const l of LEVELS.slice(0, 16)) {
    const P = dealt(l, 'medium');
    const byG = new Map();
    for (const e of P) if (e.figure === 'hold') { holds++; assert.equal(e.type, 'card', l.id + ' a hold is cards only'); if (e.inFig) assert.ok(Math.abs(e.az) <= CHOREO.holdSway + 0.05, l.id + ' hold az ' + e.az); }
    for (const e of P) if (e.figure === 'hold' && e.inFig) { const g = e.phrase + ':' + e.chunk; if (!byG.has(g)) byG.set(g, []); byG.get(g).push(e); }
  }
  assert.ok(holds > 50);
});

test('round 2: a figure\'s cards arrive at the edge as one formation (a single scale for the group)', () => {
  const l = read('113466');
  const P = dealt(l, 'easy');
  const byG = new Map();
  for (const e of P) if (e.type === 'card' && e.figure && e.figure !== 'hold') { const g = e.phrase + ':' + e.chunk; if (!byG.has(g)) byG.set(g, []); byG.get(g).push(e); }
  let checked = 0;
  for (const L of byG.values()) {
    if (L.length < 3) continue;
    const ratios = [];
    for (let j = 1; j < L.length; j++) {
      const da = L[j].az - L[0].az, de = L[j].el - L[0].el, ea = L[j].cards[0].az - L[0].cards[0].az, ee = L[j].cards[0].el - L[0].cards[0].el;
      if (Math.abs(de) > 5) ratios.push(ee / de);
      if (Math.abs(da) > 5) ratios.push(ea / da);
    }
    if (ratios.length < 2) continue;
    checked++;
    const lo = Math.min(...ratios), hi = Math.max(...ratios);
    assert.ok(lo > 0 && hi - lo <= 0.06, 'one scale for the group: ' + ratios.map((x) => x.toFixed(2)).join(' '));
  }
  assert.ok(checked >= 5, 'groups checked ' + checked);
});

test('round 3: every figure carries one fig number (1 to 255), different from any figure in the air with it; choreo=off carries none', async () => {
  const { cleanEntry } = await import('../play/rules.js');
  for (const l of LEVELS) for (const d of DIFFICULTIES) {
    for (const e of dealt(l, d, '0')) assert.equal(e.fig, undefined, 'choreo=off has no fig');
    const P = dealt(l, d);
    const span = new Map();
    for (const e of P) {
      if (e.figure == null) continue;
      assert.ok(Number.isInteger(e.fig) && e.fig >= 1 && e.fig <= 255, 'a figure entry has its number');
      assert.equal(cleanEntry(e).fig, e.fig, 'the play lane keeps it');
      const g = e.phrase + ':' + e.chunk;
      const s = span.get(g) || { fig: e.fig, a: Infinity, z: -Infinity };
      assert.equal(s.fig, e.fig, 'one number a figure');
      s.a = Math.min(s.a, e.at); s.z = Math.max(s.z, e.popAt);
      span.set(g, s);
    }
    const L = [...span.values()];
    for (let i = 0; i < L.length; i++) for (let j = i + 1; j < L.length; j++) {
      if (L[i].a < L[j].z && L[j].a < L[i].z) assert.notEqual(L[i].fig, L[j].fig, 'two figures in the air together differ');
    }
  }
});

test('round 3: a fig is a whole number 1 to 255 or dropped, and a figure\'s bow is one deterministic bow in today\'s range', async () => {
  const { cleanEntry, figureBow, figureSalt, FLIGHT } = await import('../play/rules.js');
  for (const bad of [0, -1, 256, 1.5, '3', null]) assert.equal('fig' in cleanEntry({ type: 'card', popAt: 5, az: 0, el: 0, fig: bad }), false, 'dropped: ' + bad);
  assert.equal(cleanEntry({ type: 'card', popAt: 5, az: 0, el: 0, fig: 7 }).fig, 7);
  assert.equal('fig' in cleanEntry({ type: 'card', popAt: 5, az: 0, el: 0 }), false, 'no fig field on a plain target');
  const salt = figureSalt('39326');
  assert.equal(figureSalt('39326'), figureSalt(39326));
  let pos = 0;
  for (let f = 1; f <= 255; f++) {
    const b = figureBow(f, salt);
    assert.equal(b, figureBow(f, salt), 'deterministic');
    assert.ok(Math.abs(b) >= FLIGHT.bowM * 0.4 - 1e-12 && Math.abs(b) <= FLIGHT.bowM * 0.8 + 1e-12, 'size in range');
    if (b > 0) pos++;
  }
  assert.ok(pos > 90 && pos < 165, 'both signs used: ' + pos);
});

test('round 3: the play lane bows a figure card from figureBow without a random call, any other card as before', () => {
  const src = readFileSync(new URL('../play/index.js', import.meta.url), 'utf8');
  const i = src.indexOf('function spawnCard(');
  const body = src.slice(i, src.indexOf('\n  }', i));
  assert.match(body, /if \(e\.fig\) \{[^\n]*c\.bow = figureBow\(e\.fig, figSaltNow\); \}/);
  assert.match(body, /else c\.bow = \(\(cardSeq & 1\) \? 1 : -1\) \* FLIGHT\.bowM \* \(0\.4 \+ 0\.4 \* rand\(\)\);/);
});
