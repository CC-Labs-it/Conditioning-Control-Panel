// Pass 25, lane TARGETS: the barred card and the wild card. The pure rules (barred.js, wild.js, rules.js SPECIAL,
// teach.js's two lines) and the play lane mounted in node: a barred card takes three hits, a bar a hit, each paying a
// card; a hold marks a bar a shot; a wild card darts by its seed, never in the quiet before its beat, and pays 2.5 cards.
import test from 'node:test';
import assert from 'node:assert/strict';
import { BARS, BARRED_LASER, FULL_MASK, barAt, topBar, barsLeft, barFlight, barWords, barRows, rowOf, BAR_WORDS } from '../play/barred.js';
import { WILD, makeDarts, wildPlan, wildSeed, wildGo, dartEase } from '../play/wild.js';
import { SPECIAL, specialMul, pointsFor, SCORE } from '../play/rules.js';
import { TEACH, TEACH_LINES, createTeach } from '../play/teach.js';
import { BARRED } from '../core/variants.js';
import { inPlanLimit } from '../sync/plan.js';
import { stage, mountIt, frames, HAND } from './stage-harness.mjs';

// ---- barred.js ------------------------------------------------------------------------------------------------------
test('three bars cover most of the picture, do not overlap, and each is taken by a hit on it', () => {
  assert.equal(BARS.n, BARRED.hits);
  assert.equal(FULL_MASK, 7);
  let cover = 0;
  for (let i = 0; i < BARS.n; i++) {
    const b = BARS.bands[i];
    assert.ok(b[1] > b[0]);
    if (i) assert.ok(BARS.bands[i - 1][0] > b[1], 'a strip of picture between bars ' + (i - 1) + ' and ' + i);
    cover += b[1] - b[0];
  }
  assert.ok(cover / 2 > 0.7 && cover / 2 < 0.95, 'the bars cover ' + (cover / 2).toFixed(2) + ' of the face');
  assert.equal(barAt(0.6, 7), 0);
  assert.equal(barAt(0, 7), 1);
  assert.equal(barAt(-0.7, 7), 2);
  assert.equal(barAt(0.6, 6), 1, 'the top bar is gone: the nearest one left');
  assert.equal(barAt(0.6, 4), 2);
  assert.equal(barAt(0, 0), -1);
  assert.equal(topBar(7), 0); assert.equal(topBar(6), 1); assert.equal(topBar(4), 2); assert.equal(topBar(0), -1);
  assert.equal(barsLeft(7), 3); assert.equal(barsLeft(5), 2); assert.equal(barsLeft(0), 0);
  assert.ok(BARRED_LASER.everyS * (BARS.n - 1) < 0.5, 'the Laser clears a card in under half a second');
});

test('a knocked bar pops toward the player and to its side, tumbles, falls, shrinks and is gone in half a second', () => {
  const a = barFlight(0, 1, 0.5, 1, 1);
  assert.ok(a.dx === 0 && a.dz === 0, 'where it sat'); assert.equal(a.fade, 1); assert.equal(a.flash, 1); assert.equal(a.done, false);
  const pop = barFlight(BARS.holdS, 1, 0.5, 1, 1, {});
  assert.ok(pop.scale > 1.1, 'it swells where it sat: ' + pop.scale);
  const mid = barFlight(0.25, 1, 0.5, 1, 1, {});
  assert.ok(mid.dz > 0.15, 'toward the player: ' + mid.dz.toFixed(3));
  assert.ok(mid.dx > 0.1, 'to its side: ' + mid.dx.toFixed(3));
  assert.ok(Math.abs(mid.roll) > 0.8 && Math.abs(mid.flip) > 0.6, 'it tumbles');
  const left = barFlight(0.25, -1, 0.5, 1, 1, {});
  assert.ok(left.dx < -0.1 && left.roll * mid.roll < 0, 'the other side, the other way round');
  const late = barFlight(0.46, 1, 0.5, 1, 1, {});
  assert.ok(late.dy < mid.dy, 'weight takes it down');
  assert.ok(late.scale < 0.6 && late.fade < 0.35, 'small and burning out: ' + late.scale.toFixed(2) + ' ' + late.fade.toFixed(2));
  assert.equal(barFlight(BARS.lifeS, 1, 0.5, 1, 1, {}).done, true);
  // nothing jumps between frames (no flicker): a 90 Hz step never moves it more than 4 cm
  let p = barFlight(0, 1, 0.9, 1, 1, {});
  for (let t = 1 / 90; t < BARS.lifeS; t += 1 / 90) {
    const q = barFlight(t, 1, 0.9, 1, 1, {});
    assert.ok(Math.hypot(q.dx - p.dx, q.dy - p.dy, q.dz - p.dz) < 0.04);
    p = q;
  }
  // low motion: a short hop, no tumble
  const low = barFlight(0.25, 1, 0.5, 1, 0, {});
  assert.ok(Math.abs(low.roll) === 0 && Math.abs(low.flip) === 0, 'no tumble');
  assert.ok(low.dz < mid.dz);
});

test('the bars wear the level\'s own triggers, else the default list; three different words a card', () => {
  assert.deepEqual(barWords(null).slice(0, 3), BAR_WORDS.slice(0, 3));
  const own = barWords([{ text: 'good girl' }, { text: 'Drop' }, { text: 'good girl' }, { text: 'a phrase far too long for one bar' }, 'sink']);
  assert.deepEqual(own.slice(0, 3), ['GOOD GIRL', 'DROP', 'SINK']);
  assert.ok(own.length >= 6 && own.length <= BARS.words, 'filled up from the default list: ' + own.length);
  assert.ok(BARS.atlas <= 256, 'the word sheet is no bigger than 256 px');
  assert.ok(BARS.cols * BARS.rows >= BARS.words);
  for (let seq = 0; seq < 9; seq++) {
    const r = barRows(seq, own.length);
    const rows = [rowOf(r, 0), rowOf(r, 1), rowOf(r, 2)];
    assert.equal(new Set(rows).size, 3, 'three different words');
    assert.ok(rows.every((x) => x >= 0 && x < own.length));
  }
  assert.notEqual(barRows(0, 6), barRows(1, 6), 'neighbouring cards differ');
});

// ---- wild.js --------------------------------------------------------------------------------------------------------
const ENTRY = { type: 'card', at: 10, popAt: 12.4, az: 12, el: 6 };
test('a wild card\'s darts are the same on every run, quick with brief pauses, inside the plan\'s limits', () => {
  const A = makeDarts(), B = makeDarts();
  const n = wildPlan(A, wildSeed(ENTRY), ENTRY.at, ENTRY.popAt, 17, ENTRY.az, ENTRY.el, inPlanLimit);
  assert.equal(wildPlan(B, wildSeed(ENTRY), ENTRY.at, ENTRY.popAt, 17, ENTRY.az, ENTRY.el, inPlanLimit), n);
  assert.deepEqual(Array.from(A.d), Array.from(B.d), 'seeded by the entry alone');
  assert.ok(n >= 6 && n <= WILD.max, 'darts: ' + n);
  assert.notDeepEqual(Array.from(A.d), Array.from((() => { const C = makeDarts(); wildPlan(C, wildSeed({ ...ENTRY, az: 13 }), 10, 12.4, 17, 13, 6, inPlanLimit); return C; })().d), 'another entry darts another way');
  let prevEnd = -Infinity, pa = 0, pe = 0, turns = 0, lastAng = null;
  for (let i = 0; i < n; i++) {
    const t = A.d[i * 4], dur = A.d[i * 4 + 1], az = A.d[i * 4 + 2], el = A.d[i * 4 + 3];
    assert.ok(dur >= WILD.dartS[0] - 1e-9 && dur <= WILD.dartS[1] + 1e-9, 'a dart lasts ' + dur.toFixed(3));
    if (i) {
      const pause = t - prevEnd;
      assert.ok(pause >= WILD.pauseS[0] - 1e-9, 'a pause of ' + pause.toFixed(3));
      if (!(prevEnd < ENTRY.popAt && t > ENTRY.popAt)) assert.ok(pause <= WILD.pauseS[1] + 1e-9, 'brief: ' + pause.toFixed(3));
    }
    // never under way in the quiet before the ripening beat, nor before the edge
    assert.ok(t + dur <= ENTRY.popAt - WILD.quietS + 1e-9 || t >= ENTRY.popAt, 'dart ' + i + ' keeps the quiet before the beat');
    assert.ok(t + dur <= 17 - WILD.quietS + 1e-9, 'and before the edge');
    assert.ok(Math.abs(az) <= WILD.reachAz + 1e-9 && Math.abs(el) <= WILD.reachEl + 1e-9, 'inside its box');
    assert.ok(inPlanLimit(ENTRY.az + az, ENTRY.el + el), 'inside the plan\'s limits');
    const ang = Math.atan2(el - pe, az - pa);
    if (lastAng != null && Math.abs(Math.atan2(Math.sin(ang - lastAng), Math.cos(ang - lastAng))) > 0.5) turns++;
    lastAng = ang; pa = az; pe = el; prevEnd = t + dur;
  }
  assert.ok(turns >= n / 3, 'it changes direction: ' + turns + ' turns in ' + n + ' darts');
});

test('a wild card stands still between darts and in the quiet before its beat; a refused landing is mirrored or skipped', () => {
  const W = makeDarts();
  const n = wildPlan(W, wildSeed(ENTRY), ENTRY.at, ENTRY.popAt, 17, ENTRY.az, ENTRY.el, inPlanLimit);
  let began = 0, last = null, still = 0, moved = 0, big = 0;
  for (let t = ENTRY.at; t < 17; t += 1 / 90) {
    if (wildGo(W, t)) began++;
    if (t > ENTRY.popAt - WILD.quietS && t < ENTRY.popAt) assert.equal(W.moving, false, 'still in the quiet at ' + t.toFixed(3));
    if (last) { const d = Math.hypot(W.az - last.az, W.el - last.el); if (d < 1e-9) still++; else moved++; if (d > 2.5) big++; }
    last = { az: W.az, el: W.el };
  }
  assert.equal(began, n, 'every dart began once');
  assert.ok(still > moved * 1.2, 'more pause than dart: ' + still + ' still, ' + moved + ' moving');
  assert.equal(big, 0, 'no frame moves it more than 2.5 degrees (a dart is a quick move, not a jump)');
  assert.equal(dartEase(0), 0); assert.equal(dartEase(1), 1); assert.ok(dartEase(0.5) > 0.8, 'off at once, landing softly');
  // every landing refused: the card stays where it is
  const R = makeDarts();
  wildPlan(R, wildSeed(ENTRY), ENTRY.at, ENTRY.popAt, 17, ENTRY.az, ENTRY.el, inPlanLimit);
  for (let t = ENTRY.at; t < 17; t += 1 / 30) { wildGo(R, t, () => false); assert.equal(R.az, 0); assert.equal(R.el, 0); assert.equal(R.moving, false); }
  // the slow-mo: the offset is a pure function of the field's time, so a field that stands still holds the card
  const S = makeDarts();
  wildPlan(S, wildSeed(ENTRY), ENTRY.at, ENTRY.popAt, 17, ENTRY.az, ENTRY.el, inPlanLimit);
  const mid = S.d[0] + S.d[1] / 2;
  wildGo(S, mid); const a0 = S.az, e0 = S.el;
  for (let i = 0; i < 50; i++) wildGo(S, mid);
  assert.equal(S.az, a0); assert.equal(S.el, e0);
});

// ---- the points and the teaching -------------------------------------------------------------------------------------
test('special targets pay more: a card for each bar, two and a half cards for a wild card', () => {
  assert.equal(SPECIAL.barredBar, 1);
  assert.equal(SPECIAL.wild, 2.5);
  assert.equal(specialMul('barred'), 1); assert.equal(specialMul('wild'), 2.5); assert.equal(specialMul(null), 1);
  assert.equal(BARRED.hits * SPECIAL.barredBar * SCORE.card, 3 * SCORE.card, 'three cards in all');
});

test('each special card gets one line at the hand until the player has broken one, then never again on that device', () => {
  for (const id of ['barred', 'wild']) {
    for (const line of TEACH_LINES[id]) {
      assert.equal(line, line.toLowerCase(), 'lowercase');
      assert.ok(!/[!—–-]/.test(line), 'no exclamation mark, no dash: ' + line);
      assert.ok(!/\bit\b/.test(line), 'names the thing');
    }
  }
  assert.ok(TEACH_LINES.barred[0].includes('barred card') && TEACH_LINES.barred[0].includes('three hits'));
  assert.ok(TEACH_LINES.wild[0].includes('wild card') && TEACH_LINES.wild[0].includes('more points'));
  const mem = new Map();
  const store = { getItem: (k) => (mem.has(k) ? mem.get(k) : null), setItem: (k, v) => mem.set(k, v), removeItem: (k) => mem.delete(k) };
  const view = { allowed: true, ready: false, on: false, charge: 0, flat: false };
  const run = (t, s) => { let id = null; for (let i = 0; i < Math.round(s * 60); i++) id = t.step(1 / 60, view); return id; };
  const t = createTeach({ mode: 'on', store });
  assert.equal(run(t, 0.5), null);
  t.onSpecial('barred');
  assert.equal(run(t, 1), 'barred');
  assert.ok(t.alpha > 0.9);
  assert.equal(run(t, TEACH.buffS + 1), null, 'the line falls after its time');
  t.onSpecial('barred');
  assert.equal(run(t, 1), 'barred', 'the next barred card shows the line again: nothing was broken yet');
  t.onSpecialDone('barred');
  assert.equal(run(t, 1), null, 'broken: the line falls');
  t.onSpecial('barred');
  assert.equal(run(t, 1), null, 'and never comes back');
  t.onSpecial('wild');
  assert.equal(run(t, 1), 'wild');
  // another session on the same device
  const t2 = createTeach({ mode: 'on', store });
  assert.equal(t2.counts.special.barred, 1);
  t2.onSpecial('barred');
  assert.equal(run(t2, 1), null);
  t2.onSpecial('wild');
  assert.equal(run(t2, 1), 'wild', 'the wild card was never broken: its line still shows');
});

// ---- the play lane, mounted in node ------------------------------------------------------------------------------------
const PLAN = [{ type: 'card', at: 1.0, popAt: 1.42, az: 0, el: 2 }];
function listen(s) {
  const ev = { bar: [], mark: [], release: [], markpop: [] };
  for (const k of Object.keys(ev)) s.cut.on(k, (e) => ev[k].push({ ...e, now: s.cut.time() }));
  return ev;
}
const barY = (c, y) => ({ x: c.x + c.ux * y * c.hh, y: c.y + c.uy * y * c.hh, z: c.z + c.uz * y * c.hh });

test('variant=barred: a lone card takes three hits, a bar a hit, each paying a card and feeding the streak', async () => {
  const s = stage('variant=barred&flow=off');
  const ev = listen(s);
  s.cut.setPlan(PLAN);
  const h = await mountIt(s);
  await frames(s, h, 1.6);
  let c = h.api.targets().cards[0];
  assert.ok(c, 'the card is up');
  assert.equal(c.variant, 'barred');
  assert.equal(c.bars, 3);
  assert.equal(h.api.stats().deck.bars, 3, 'three bars are drawn on the card (three more instances of the one draw)');
  // hit 1 on the top bar
  h.api.fireAt(barY(c, 0.63), 'right', HAND);
  await frames(s, h, 0.4);
  assert.equal(ev.bar.length, 1);
  assert.equal(ev.bar[0].bar, 0, 'the bar the shot met');
  assert.equal(ev.bar[0].left, 2);
  assert.equal(s.events.cut.length, 0, 'the card stands');
  c = h.api.targets().cards[0];
  assert.equal(c.bars, 2);
  assert.equal(h.api.stats().deck.barsOff, 1, 'one bar popped off');
  assert.equal(s.cut.score.combo, 1, 'a bar is a hit for the streak');
  assert.equal(s.cut.score.cuts, 0, 'but not a card');
  const p1 = s.cut.score.score;
  assert.ok(p1 === pointsFor('cut', false, 1) || p1 === pointsFor('cut', true, 1), 'a bar pays a card: ' + p1);
  // hit 2 on the bottom bar
  h.api.fireAt(barY(c, -0.63), 'right', HAND);
  await frames(s, h, 0.4);
  assert.equal(ev.bar.length, 2);
  assert.equal(ev.bar[1].bar, 2);
  assert.equal(h.api.targets().cards[0].bars, 1);
  // hit 3: the last bar leaves and the card breaks with it
  c = h.api.targets().cards[0];
  h.api.fireAt(c, 'right', HAND);
  await frames(s, h, 0.4);
  assert.equal(ev.bar.length, 2);
  assert.equal(s.events.cut.length, 1, 'the third hit breaks the card');
  assert.equal(s.events.cut[0].variant, 'barred');
  assert.equal(h.api.targets().cards.length, 0);
  assert.equal(s.cut.score.combo, 3);
  assert.equal(s.cut.score.cuts, 1, 'one card');
  assert.equal(h.api.stats().deck.barsOff, 3, 'all three bars left the card');
  assert.equal(h.api.stats().deck.hits, 1, 'and the card shattered once');
  assert.equal(s.events.miss.length, 0);
  assert.equal(h.api.stats().special.brokeBarred, 1);
  h.dispose();
});

test('a barred card takes a shot for every bar left at once, and no more', async () => {
  const s = stage('variant=barred&flow=off');
  const ev = listen(s);
  s.cut.setPlan(PLAN);
  const h = await mountIt(s);
  await frames(s, h, 1.6);
  const c = h.api.targets().cards[0];
  for (let i = 0; i < 4; i++) { h.api.fireAt(c, i & 1 ? 'left' : 'right', HAND); await frames(s, h, 1 / 60); }
  assert.deepEqual(s.events.shot.map((e) => !!e.hit), [true, true, true, false], 'three shots fly at it, the fourth goes past');
  await frames(s, h, 0.6);
  assert.equal(ev.bar.length, 2);
  assert.equal(s.events.cut.length, 1);
  h.dispose();
});

test('a barred card that reaches the edge with bars left is one miss', async () => {
  const s = stage('variant=barred&flow=off');
  s.cut.setPlan(PLAN);
  const h = await mountIt(s);
  await frames(s, h, 1.6);
  h.api.fireAt(h.api.targets().cards[0], 'right', HAND);
  await frames(s, h, 12);
  assert.equal(s.events.cut.length, 0);
  assert.equal(s.events.miss.filter((m) => m.kind === 'card').length, 1);
  h.dispose();
});

test('in a hold each shot marks one bar: three marks on one barred card, taken in order on the release', async () => {
  const s = stage('variant=barred');
  const ev = listen(s);
  s.cut.flowDev({ charge: true });
  s.cut.setPlan(PLAN);
  const h = await mountIt(s);
  await frames(s, h, 1.5);
  assert.ok(h.api.squeeze('right'));
  const c = h.api.targets().cards[0];
  assert.equal(c.variant, 'barred');
  for (let i = 0; i < 4; i++) { h.api.fireAt(c, 'right', HAND); await frames(s, h, 1 / 60); }
  assert.equal(ev.mark.length, 3, 'three marks on the one card');
  assert.equal(new Set(ev.mark.map((m) => m.id)).size, 3, 'each mark has its own id');
  assert.equal(s.events.shot[3].hit, null, 'the fourth shot goes past');
  assert.equal(ev.bar.length + s.events.cut.length, 0, 'nothing leaves in the hold');
  await frames(s, h, 6);
  assert.equal(ev.markpop.length, 3);
  assert.equal(ev.bar.length, 2, 'two bars on the release');
  assert.ok(ev.bar.every((b) => b.by === 'still'));
  assert.equal(s.events.cut.length, 1, 'then the card');
  assert.equal(s.events.cut[0].by, 'still');
  assert.ok(ev.bar[0].now <= ev.bar[1].now && ev.bar[1].now <= s.events.cut[0].now, 'in order');
  assert.equal(h.api.stats().still.fx.held, 0, 'nothing hangs any more');
  h.dispose();
});

test('variant=wild: the card darts off its own way and back by its seed, is hit where it really is, and pays 2.5 cards', async () => {
  const run = async () => {
    const s = stage('variant=wild&flow=off');
    s.cut.setPlan([{ type: 'card', at: 1.0, popAt: 3.0, az: 4, el: 6 }]);
    const h = await mountIt(s);
    const seen = [];
    let darting = 0;
    for (let i = 0; i < 120; i++) {
      await frames(s, h, 1 / 30);
      const c = h.api.targets().cards[0];
      if (!c) continue;
      seen.push([Math.round(c.offAz * 1000) / 1000, Math.round(c.offEl * 1000) / 1000]);
      if (c.darting) darting++;
    }
    return { s, h, seen, darting };
  };
  const a = await run(), b = await run();
  assert.deepEqual(a.seen, b.seen, 'the same darts on every run');
  assert.ok(a.seen.some((o) => Math.hypot(o[0], o[1]) > 4), 'it leaves its own way by degrees');
  assert.ok(a.darting > 3 && a.darting < a.seen.length / 2, 'quick moves, mostly pauses: ' + a.darting + ' of ' + a.seen.length);
  assert.ok(a.h.api.stats().special.trail > 0, 'a dart leaves particles');
  const c = a.h.api.targets().cards[0];
  assert.equal(c.variant, 'wild');
  assert.ok(c.darts >= 4, 'darts dealt: ' + c.darts);
  a.h.api.fireAt(c, 'right', HAND);
  await frames(a.s, a.h, 0.5);
  assert.equal(a.s.events.cut.length, 1, 'a shot at its real place takes it');
  assert.equal(a.s.events.cut[0].variant, 'wild');
  const j = a.s.events.cut[0].onBeat;
  assert.equal(a.s.cut.score.score, Math.round(pointsFor('cut', j, 1) * SPECIAL.wild), 'two and a half cards');
  assert.equal(a.h.api.stats().special.brokeWild, 1);
  a.h.dispose(); b.h.dispose();
});

test('variant=off and a plain deal: no special card, the lane is the base\'s', async () => {
  const s = stage('variant=off&flow=off');
  s.cut.setPlan([{ type: 'card', at: 1.0, popAt: 1.42, az: 0, el: 2, variant: 'barred' }]);
  const h = await mountIt(s);
  await frames(s, h, 1.6);
  assert.equal(h.api.targets().cards[0].variant, null);
  h.dispose();
  const s2 = stage('flow=off');
  s2.cut.setPlan([{ type: 'card', at: 1.0, popAt: 1.42, az: 0, el: 2, variant: 'wild' }, { type: 'card', at: 1.0, popAt: 1.42, az: 20, el: 2 }]);
  const h2 = await mountIt(s2);
  await frames(s2, h2, 1.6);
  const cs = h2.api.targets().cards;
  assert.deepEqual(cs.map((c) => c.variant).sort(), [null, 'wild'], 'the deal\'s own entry.variant is read');
  h2.dispose();
});
