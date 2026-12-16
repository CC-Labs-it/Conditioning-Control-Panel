/* Bouncing Button rally (owner pick 2026-11-29, numbers in handoff-1129/tc-phone-cockpit/bounce/NOTES.md). The game
 * plays 'rally'; 'off' is the game before it, and the measured alternatives stay pinned for the measure scripts. */
import { test } from 'node:test';
import assert from 'node:assert/strict';
import * as E from '../sim/economy.js';
import { CONFIG } from '../data/config.js';
import { createJourney } from '../sim/journey.js';
import { createRallyBadge, rallyTag, RALLY_MS } from '../ui/unlocks/basics/rally.js';

const DEFAULT = CONFIG.BOUNCE_TUNE;
const reset = () => E.setBounceTune(DEFAULT);
const near = (a, b, msg) => assert.ok(Math.abs(a - b) <= 1e-9 * Math.max(1, Math.abs(b)), `${msg}: ${a} against ${b}`);
/** A late run: the trunk to the Warp Tunnel and n copies of the Bouncing Button. journey: a Journey run. */
function late(n = 12, journey = false) {
  const s = E.createRun();
  if (journey) createJourney(s);
  E.grant(s, 'tunnel');
  E.grant(s, 'wallpop');
  s.owned.stray = n;
  E.recalc(s);
  return s;
}
/** The share part of one hit: what the rally scales. */
const sharePart = (s) => { const r = E.rates(s); return r.bounce - r.wall; };
const plainPrice = (id) => (E.setBounceTune('off'), E.price(E.createRun(), id));

test('the game plays the rally; off is the game before it, to the last digit', (t) => {
  t.after(reset);
  assert.equal(CONFIG.BOUNCE_TUNE, 'rally');
  assert.equal(E.bounceTune(), CONFIG.BOUNCE_TUNES.rally);
  assert.deepEqual(Object.keys(CONFIG.BOUNCE_TUNES), ['off', 'gentle', 'rally', 'bold']);
  E.setBounceTune('off');
  const s = late();
  const r = E.rates(s);
  assert.equal(r.rally, 1);
  assert.equal(E.copyGrowth(12), 1);
  assert.equal(E.rallyCap(12), 1);
  assert.equal(r.bounce, (s.base.wall + s.base.fps * CONFIG.BOUNCE_PASSIVE_SHARE) * 1, 'the old formula, written out');
  for (const m of [1, 3, 99, NaN]) assert.equal(E.hitAt(r, m), r.bounce, 'a multi means nothing with the rally off');
  const before = s.total, out = {};
  E.wallHit(s, null, s.clock, 'stray', false, 7, out);
  assert.equal(s.total - before, r.bounce, 'a wall hit pays what it paid');
  assert.equal(out.ratio, 1);
  assert.equal(E.price(E.createRun(), 'theme'), Math.round(BY('theme') * CONFIG.PRICE_SCALE));
});
const BY = (id) => E.price(E.createRun(), id) / CONFIG.PRICE_SCALE;

test('the rally in the plain shop: x1 to 1 + 0.25 a copy, climbing while the player is there', (t) => {
  t.after(reset);
  const offShare = (E.setBounceTune('off'), sharePart(late())), offWall = E.rates(late()).wall;
  reset();
  const rw = CONFIG.BOUNCE_TUNES.rally;
  assert.deepEqual([rw.rally, rw.rallyStep, rw.journeyRally, rw.price, CONFIG.RALLY_PRESENT_S, CONFIG.RALLY_TAG_MIN], [0.25, 0.25, 0, 1.07, 3, 1.1]);
  assert.equal(E.rallyCap(0), 1);
  assert.equal(E.rallyCap(4), 2);
  assert.equal(E.rallyCap(12), 4);
  let m = 1;
  const seen = [];
  for (let i = 0; i < 14; i++) seen.push(m = E.rallyStep(m, { cap: 4, present: true }));
  assert.deepEqual(seen.slice(0, 4), [1.25, 1.5, 1.75, 2]);
  assert.equal(seen.at(-1), 4, 'capped at x4 with twelve copies');
  assert.equal(E.rallyStep(1.5, { cap: 4, present: true, corner: true }), 4, 'a corner jumps to the cap');
  assert.equal(E.rallyStep(4, { cap: 4 }), 3.75, 'an absent player lets it sink a step a hit');
  assert.equal(E.rallyStep(1, { cap: 4 }), 1, 'never under x1');
  assert.equal(E.rallyStep(9, { n: 4, present: true }), 2, 'never over the cap, even from a stale value');
  assert.equal(E.rallyStep(NaN, { n: 4, present: true }), 1.25);
  const s = late(), r = E.rates(s);
  /* Round twelve (copy worth): the row's growth lifts the share of every copy by 1.09 per further copy, x2.58 with twelve. */
  const G = (1 + rw.growth) ** 11;
  assert.equal(rw.growth, 0.09);
  near(E.copyGrowth(12), G, 'copy worth with twelve copies');
  assert.equal(r.rally, 4);
  assert.equal(r.wall, offWall, 'the flat wall pay is never multiplied');
  near(r.bounce - r.wall, offShare * G * 4, 'rates().bounce is the full rally');
  near(E.hitAt(r, 1), offWall + offShare * G, 'x1 pays the old hit times the copy worth');
  near(E.hitAt(r, 2.5), offWall + offShare * G * 2.5, 'x2.5');
  near(E.hitAt(r, 40), r.bounce, 'clamped to the cap');
  near(E.hitAt(r, 0), E.hitAt(r, 1), 'clamped to x1');
  const before = s.total;
  E.wallHit(s, null, s.clock, 'stray', false, 3);
  near(s.total - before, offWall + offShare * G * 3, 'wallHit pays hitAt');
});

test('its retune: every plain-shop price x1.07, the Journey never', (t) => {
  t.after(reset);
  const theme = plainPrice('theme'), drop = plainPrice('drop');
  reset();
  assert.equal(E.price(E.createRun(), 'theme'), Math.round(theme * 1.07));
  assert.equal(E.price(E.createRun(), 'drop'), Math.round(drop * 1.07));
  const s = E.createRun();
  createJourney(s);
  assert.equal(E.price(s, 'drop'), drop, 'a Journey run reads the old catalog price');
  assert.equal(createJourney(E.createRun()).price('stray'), 5, 'the first Journey copy still costs 5');
});

/* The Journey keeps the owner's hand balance: journeyRally is 0 (0.15 was measured on 2026-11-29 and broke two pins). */
const JOURNEY_015 = () => E.setBounceTune({ ...CONFIG.BOUNCE_TUNES.rally, journeyRally: 0.15 });

test('in a Journey run the rally is off: it plays byte for byte as before, no badge, no tag', (t) => {
  t.after(reset);
  for (const n of [0, 1, 4, 12]) {
    E.setBounceTune('off');
    const so = late(n, true), ro = E.rates(so), oo = {}, bo = so.total;
    E.wallHit(so, null, so.clock, 'stray', n === 12, 1, oo);
    reset();
    const s = late(n, true), r = E.rates(s), out = {}, b0 = s.total;
    assert.deepEqual(r, ro, n + ' copies: every Journey rate the same as before the rally');
    assert.equal(r.rally, 1);
    assert.equal(E.rallyCap(n, E.bounceTune(), true), 1);
    assert.equal(E.rallyStep(1, { cap: r.rally, present: true, corner: true }), 1, 'nothing to climb or jump to');
    E.wallHit(s, null, s.clock, 'stray', n === 12, E.rallyStep(1, { cap: r.rally, present: true }), out);
    assert.equal(s.total - b0, so.total - bo, 'a wall hit pays to the last digit what it paid');
    assert.equal(out.ratio, 1);
    assert.equal(rallyTag(out.ratio), '', 'no tag on the pop');
    const b = createRallyBadge(fakeCtx(), fakeHost());
    b.show(E.rallyRatio(r, 1), '');
    assert.ok(!b.el.classes.has('on'), 'no badge');
    assert.equal(b.el.anims.length, 0);
  }
  const plain = late();
  assert.equal(E.rates(plain).rally, 4, 'the plain shop keeps its rally');
});

test('0.15 in the Journey stays measurable (the 2026-11-29 numbers)', (t) => {
  t.after(reset);
  const offShare = (E.setBounceTune('off'), sharePart(late(12, true)));
  JOURNEY_015();
  const s = late(12, true), r = E.rates(s);
  near(r.rally, 1 + 0.15 * 12, 'cap x2.8 with twelve copies');
  near(E.rallyCap(12, E.bounceTune(), true), 2.8, 'rallyCap');
  near(r.bounce - r.wall, offShare * 2.8, 'full rally');
  assert.equal(E.rallyStep(1, { cap: r.rally, present: true, corner: true }), r.rally);
});

test('the multi shown is the honest ratio: pay against the same hit with no rally, jackpot included', (t) => {
  t.after(reset);
  /* late: the share is most of a hit, so the ratio shows, a little under the multi */
  const s = late(), r = E.rates(s), out = {};
  const before = s.total;
  E.wallHit(s, null, s.clock, 'stray', false, 2.5, out);
  near(out.ratio, (s.total - before) / E.hitAt(r, 1), 'paid over x1');
  assert.ok(out.ratio > CONFIG.RALLY_TAG_MIN && out.ratio < 2.5, `late ratio (under the multi: the flat wall pay is not multiplied) ${out.ratio}`);
  near(E.rallyRatio(r, 2.5), out.ratio, 'the badge reads the same number');
  /* early: two copies and almost no per-second pay, so a x1.5 rally barely moves the hit and shows nothing */
  const e = E.createRun();
  E.grant(e, 'stray');
  e.owned.stray = 2; E.recalc(e);
  const re = E.rates(e), oe = {};
  assert.equal(re.rally, 1.5);
  E.wallHit(e, null, e.clock, 'stray', false, 1.5, oe);
  assert.ok(oe.ratio < CONFIG.RALLY_TAG_MIN, `early ratio ${oe.ratio}`);
  assert.equal(rallyTag(oe.ratio), '');
  /* a Corners jackpot counts on both sides (a Journey spec, so measured on the Journey 0.15 row) */
  JOURNEY_015();
  const j = late(12, true), oj = {};
  j.store.journey.specs.spec_rebounds = 'corner';
  const rj = E.rates(j), jp = j.base.fps * 0.2, b0 = j.total;
  E.wallHit(j, null, j.clock, 'stray', true, 2, oj);
  near(j.total - b0, E.hitAt(rj, 2) + jp, 'pay with the jackpot');
  near(oj.ratio, (E.hitAt(rj, 2) + jp) / (E.hitAt(rj, 1) + jp), 'ratio with the jackpot');
});

test('the tag: nothing under x1.1, one decimal, the times sign', () => {
  assert.equal(rallyTag(1), '');
  assert.equal(rallyTag(1.09), '');
  assert.equal(rallyTag(NaN), '');
  assert.equal(rallyTag(1.1), '×1.1');
  assert.equal(rallyTag(2.46), '×2.5');
  assert.equal(rallyTag(4), '×4.0');
});

/** A fake copy element, enough for the badge. */
function fakeHost(gentleClass = false) {
  const kids = [];
  const mk = (tag) => {
    const el = { tag, textContent: '', parentNode: null, attrs: {}, classes: new Set(), anims: [],
      classList: { add: (c) => el.classes.add(c), remove: (c) => el.classes.delete(c), contains: (c) => el.classes.has(c) },
      setAttribute: (k, v) => { el.attrs[k] = v; }, animate: (frames, opts) => { el.anims.push({ frames, opts }); return { finished: Promise.resolve() }; } };
    return el;
  };
  const doc = { createElement: mk, body: { classList: { contains: (c) => gentleClass && c === 'gentle' } } };
  const host = { ownerDocument: doc, kids, append: (el) => { el.parentNode = host; kids.push(el); } };
  return host;
}
const fakeCtx = (still = false) => ({ gentle: still, reduced: false, anim: (el, frames, opts) => el.animate(frames, opts) });

test('the badge: in, climb, jump, sink, out, one-shot moves on transform and opacity only', () => {
  const host = fakeHost(), b = createRallyBadge(fakeCtx(), host);
  assert.equal(b.el.attrs['aria-hidden'], 'true');
  b.show(1.05);
  assert.equal(b.el.anims.length, 0, 'nothing under x1.1');
  b.show(1.25, 'climb');
  assert.equal(b.el.textContent, '×1.3');
  assert.ok(b.el.classes.has('on'));
  b.show(1.5, 'climb'); b.show(4, 'jump'); b.show(3.75, 'sink'); b.show(3.75, '');
  b.show(1.0, 'sink');
  assert.ok(!b.el.classes.has('on'), 'gone under x1.1');
  const durations = b.el.anims.map((a) => a.opts.duration);
  assert.deepEqual(durations, [RALLY_MS.in, RALLY_MS.climb, RALLY_MS.jump, RALLY_MS.sink, RALLY_MS.out]);
  for (const a of b.el.anims) {
    assert.ok(!a.opts.iterations || a.opts.iterations === 1, 'never a loop');
    for (const f of a.frames) for (const k of Object.keys(f)) assert.ok(['transform', 'opacity', 'offset'].includes(k), k);
  }
  /* the art redraw wipes the copy's children: keep() puts the badge back */
  host.kids.length = 0; b.el.parentNode = null;
  b.keep();
  assert.equal(b.el.parentNode, host);
});

test('the badge is instant under Gentle (setting or body.gentle) and reduced motion', () => {
  for (const [ctx, host] of [[fakeCtx(true), fakeHost()], [fakeCtx(false), fakeHost(true)], [{ ...fakeCtx(), reduced: true }, fakeHost()]]) {
    const b = createRallyBadge(ctx, host);
    b.show(2, 'climb'); b.show(4, 'jump'); b.show(1, 'sink');
    assert.equal(b.el.anims.length, 0);
    assert.ok(!b.el.classes.has('on'));
  }
});

test('gentle and bold stay measurable', (t) => {
  t.after(reset);
  const offShare = (E.setBounceTune('off'), sharePart(late())), offPrice = E.price(E.createRun(), 'drop');
  E.setBounceTune('gentle');
  near(E.copyGrowth(12), 1.06 ** 11, 'gentle growth');
  near(sharePart(late()), offShare * 1.06 ** 11, 'gentle share');
  E.setBounceTune('bold');
  const r = E.rates(late());
  near(r.bounce - r.wall, offShare * 1.15 ** 11 * 4, 'bold full rally');
  assert.equal(E.price(E.createRun(), 'drop'), Math.round(offPrice * 1.4));
});

test('a Bouncing Word (owner e_bounce) is never scaled or multiplied', (t) => {
  t.after(reset);
  const s = late(), r = E.rates(s), before = s.total;
  E.wallHit(s, null, s.clock, 'e_bounce', false, 4);
  assert.equal(s.total - before, r.wall);
});

test('the copies on the page carry the rally through the engine', async () => {
  const { readFileSync } = await import('node:fs');
  const basics = readFileSync(new URL('../ui/unlocks/basics.js', import.meta.url), 'utf8');
  assert.match(basics, /rallyStep\(rally, \{ cap: rt\.rally, present: present\(\), corner \}\)/);
  assert.match(basics, /ctx\.wallHit\(\{[^}]*multi: rally, out \}\)/);
  assert.match(basics, /rallyTag\(out\.ratio\)/);
  assert.match(basics, /if \(!auto\) pressedAt = ctx\.state\.clock/);
});
