// Lane WORDS (round 2) and WORDSHOT (round 4): the word plan (words/plan.js) against the contract's cut.words shape,
// the kick it ripens on and the calm-density rules.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync, existsSync } from 'node:fs';
import { PLAY, makeGrid, beatAt, beatCount, createCut } from '../core/contract.js';
import { planWords, wordStats, heardCandidates, kickList, placedKicks, gapBars, sectionAt, cleanPool, pickSpot, seeded, rideHosts, lifeOf,
  WORDPLAN, GAP_BARS } from '../words/plan.js';
import { CCP_DEFAULT_POOL } from '../../air/words.js';

const here = (p) => new URL(p, import.meta.url);
const level = JSON.parse(readFileSync(here('../levels/113466.json'), 'utf8'));
const grid = makeGrid(level.grid);
const plan = level.plan.slice().sort((a, b) => a.at - b.at);
const wordsFile = here('../levels/113466.words.json');

const sectionsFor = (bpm) => {
  const bar = (n) => n * 4 * 60 / bpm;
  return [{ t: bar(0), kind: 'intro', energy: 0.3 }, { t: bar(4), kind: 'build', energy: 0.6 }, { t: bar(12), kind: 'drop', energy: 0.95 },
    { t: bar(20), kind: 'break', energy: 0.3 }, { t: bar(28), kind: 'drop', energy: 0.9 }, { t: bar(36), kind: 'outro', energy: 0.1 }];
};
const isSpot = (w) => WORDPLAN.spots.some(([az, el]) => az === w.az && el === w.el);

function checkShape(words, g, duration, lvl = null) {
  const ids = new Set();
  const kicks = lvl ? kickList(lvl, g) : null;
  for (const w of words) {
    assert.equal(typeof w.id, 'string'); assert.ok(!ids.has(w.id)); ids.add(w.id);
    assert.equal(typeof w.text, 'string'); assert.ok(w.text.length > 0);
    assert.ok(w.showAt <= w.flyAt + 1e-9, 'shows before it lifts off ' + JSON.stringify(w));
    assert.ok(w.src === 'heard' || w.src === 'placed');
    assert.equal(typeof w.strong, 'boolean');
    assert.ok(w.card === null || /^\d+\.\d+$/.test(w.card));
    if (duration != null) assert.ok(w.cutAt <= duration);
    if (w.card) continue;
    const ripe = w.flyAt + PLAY.leadS;
    assert.ok(Math.abs(beatAt(g, ripe).err) < 1e-6, 'it ripens exactly on a beat of the grid ' + JSON.stringify(w));
    if (kicks) assert.ok(kicks.some((k) => Math.abs(k.t - ripe) < 1e-6), 'and on a kick of the level ' + JSON.stringify(w));
    assert.ok(w.cutAt - w.flyAt >= WORDPLAN.driftS - 1e-6, 'drifts slowly ' + JSON.stringify(w));
    assert.ok(isSpot(w), 'hangs on one of the spots ' + JSON.stringify(w));
  }
  for (let i = 1; i < words.length; i++) assert.ok(words[i].showAt >= words[i - 1].showAt, 'sorted by showAt');
  const s = wordStats(words, g);
  assert.ok(s.perBarMax <= 1, 'at most one word ripening in a bar');
  assert.ok(s.maxAir <= WORDPLAN.maxAir, 'at most ' + WORDPLAN.maxAir + ' words on screen at once, got ' + s.maxAir);
}

test('the kicks a word ripens on: the level\'s kicks on a grid beat, snapped to it, strong enough; the grid\'s beats with no level', () => {
  const ks = kickList(level, grid);
  assert.ok(ks.length > 40, 'kicks ' + ks.length);
  for (const k of ks) { assert.ok(Math.abs(beatAt(grid, k.t).err) < 1e-9); assert.ok(k.s >= WORDPLAN.kickMin); }
  // every kept kick was heard by the level near that beat
  for (const k of ks) assert.ok(level.onsets.kick.some(([t]) => Math.abs(t - k.t) <= WORDPLAN.onBeatS + 1e-9));
  // a syncopated kick between beats ripens nothing
  const off = level.onsets.kick.filter(([t, s]) => s >= WORDPLAN.kickMin && Math.abs(beatAt(grid, t).err) > 0.15);
  assert.ok(off.length > 10);
  for (const [t] of off) assert.ok(!ks.some((k) => Math.abs(k.t - t) < 0.05));
  const g = makeGrid({ bpm: 120, offset: 0 });
  const gk = kickList(null, g, 0, 4);
  assert.equal(gk.length, 9);
  assert.equal(gk[0].s, 0.9); assert.equal(gk[1].s, 0.6);
});

test('placed words alone: the test level gets a calm plan, every word ripening on a kick', () => {
  const words = planWords({ pool: CCP_DEFAULT_POOL, grid, level, plan, duration: level.duration });
  checkShape(words, grid, level.duration, level);
  const s = wordStats(words, grid);
  assert.ok(s.words >= 3, 'words ' + s.words);   // director: the shooter's plan takes more of the kicks, so placed words alone get fewer
  assert.equal(s.heard, 0);
  for (const w of words) assert.ok(CCP_DEFAULT_POOL.map((x) => x.toUpperCase()).includes(w.text), 'only pool words: ' + w.text);
  for (const w of words) assert.equal(w.strong, true);
  for (const w of words) assert.notEqual(sectionAt(grid.sections, w.flyAt + PLAY.leadS).kind, 'outro');
  for (const w of words) assert.ok(beatCount(grid, w.flyAt + PLAY.leadS + 1e-6) - 1 >= WORDPLAN.openBeats);
  // a placed word is printed a little before it lifts off, so it can be read (and shot) on the video
  for (const w of words.filter((x) => !x.card)) assert.ok(w.flyAt - w.showAt > 0.5);
});

test('the test level with its heard words: kick-led, calm, and the play plan\'s own kicks left to the bubbles where it can', () => {
  if (!existsSync(wordsFile)) return;
  const f = JSON.parse(readFileSync(wordsFile, 'utf8'));
  const words = planWords({ heard: f.heard, pool: CCP_DEFAULT_POOL, grid, level, plan, duration: level.duration, seed: '113466' });
  checkShape(words, grid, level.duration, level);
  const s = wordStats(words, grid);
  assert.ok(s.words >= 8 && s.words <= 30, 'words ' + s.words);
  assert.ok(s.heard >= 6);
});

test('riders: a round 4 lone card carries a word as i.0, a flash bubble\'s cards never do, a round 3 bubble\'s cards still can', () => {
  const p4 = [
    { type: 'bubble', kind: 'flash', at: 9.58, popAt: 10, az: 10, el: 5, cards: [{ cutAt: 12, az: 0, el: 0 }] },
    { type: 'card', at: 13.58, popAt: 14, az: -10, el: 3 },
  ];
  const hosts = rideHosts(p4);
  assert.deepEqual(hosts.map((h) => h.key), ['1.0']);
  assert.equal(hosts[0].at, 13.58);
  const r3 = rideHosts(plan);
  assert.ok(r3.length > 10 && r3.every((h) => /^\d+\.\d+$/.test(h.key)));
  const words = planWords({ pool: CCP_DEFAULT_POOL, grid, level, plan, duration: level.duration });
  const riders = words.filter((w) => w.card);
  assert.ok(riders.length <= Math.ceil(words.length / 4), 'riders ' + riders.length + ' of ' + words.length);
  for (const w of riders) {
    const h = r3.find((x) => x.key === w.card);
    assert.equal(w.flyAt, h.at); assert.equal(w.cutAt, h.cutAt); assert.equal(w.az, h.az); assert.equal(w.el, h.el);
    assert.ok(w.showAt < w.flyAt);
  }
  // a round 4 plan of lone cards on a grid: some word rides one, keyed i.0, lifting off as its card appears
  const g = makeGrid({ bpm: 120, offset: 0, sections: [{ t: 0, kind: 'drop', energy: 0.95 }], source: 'file' });
  const cards = [];
  for (let k = 0; k < 40; k++) cards.push({ type: 'card', at: 6 + k * 3 - PLAY.leadS, popAt: 6 + k * 3, az: 0, el: 0 });
  const ws = planWords({ pool: CCP_DEFAULT_POOL, grid: g, plan: cards, duration: 150 });
  const rid = ws.filter((w) => w.card);
  assert.ok(rid.length >= 1);
  for (const w of rid) { assert.match(w.card, /^\d+\.0$/); assert.equal(w.flyAt, cards[+w.card.split('.')[0]].at); }
});

test('a lone word hangs clear of the plan\'s targets that ripen near its arrival, save in the busiest bars', () => {
  const words = planWords({ pool: CCP_DEFAULT_POOL, grid, level, plan, duration: level.duration });
  const targets = plan.flatMap((b) => [{ t: b.popAt, az: b.az, el: b.el }, ...b.cards.map((c) => ({ t: c.cutAt, az: c.az, el: c.el }))]);
  const lone = words.filter((x) => !x.card);
  // director: the shooter's plan fills a drop, so now and then no spot is clear of every target; the nearest thing on
  // the aim wins a shot, so a word hanging near a far target is not a fault, only something to keep rare
  let crowded = 0;
  for (const w of lone) {
    if (targets.some((c) => Math.abs(c.t - w.cutAt) <= WORDPLAN.clearS && Math.hypot((w.az - c.az) / 1.6, w.el - c.el) < WORDPLAN.clearDeg - 1e-9)) crowded++;
  }
  assert.ok(crowded <= Math.ceil(lone.length / 2), 'crowded ' + crowded + ' of ' + lone.length);
});

test('heard words: sure ones lift off before a kick after they are said, a trigger phrase joins, unsure and quiet ones stay', () => {
  const g = makeGrid({ bpm: 120, offset: 0, sections: [{ t: 0, kind: 'drop', energy: 0.95 }], source: 'file' });
  const heard = [
    { t: 6.1, end: 6.4, text: 'deeper', conf: 0.95, sure: true },
    { t: 10.2, end: 10.5, text: 'the', conf: 0.99, sure: true },
    { t: 14.1, end: 14.4, text: 'quiet', conf: 0.9, sure: true },
    { t: 14.5, end: 14.9, text: 'mind', conf: 0.9, sure: true },
    { t: 18.0, end: 18.3, text: 'mumble', conf: 0.3, sure: false },
    { t: 22.0, end: 22.4, text: 'pretty', conf: 0.8, sure: true },
  ];
  const c = heardCandidates(heard, CCP_DEFAULT_POOL);
  assert.deepEqual(c.map((x) => x.text), ['DEEPER', 'QUIET MIND', 'PRETTY']);
  assert.deepEqual(c.map((x) => x.strong), [true, true, false]);
  const words = planWords({ heard, pool: [], grid: g, duration: 60 });
  checkShape(words, g, 60);
  assert.ok(!words.some((w) => w.text === 'QUIET MIND' || w.text === 'THE'));
  assert.ok(words.some((w) => w.text === 'DEEPER') && words.some((w) => w.text === 'PRETTY'));
  const deeper = words.find((w) => w.text === 'DEEPER');
  assert.equal(deeper.showAt, 6.1); assert.equal(deeper.src, 'heard');
  assert.ok(deeper.flyAt >= 6.4 + WORDPLAN.holdS - 1e-9 && deeper.flyAt - 6.1 <= WORDPLAN.maxHoldS + 1e-9);
  // the grid's downbeats are its strong kicks: DEEPER waits for one
  assert.equal(Math.round((deeper.flyAt + PLAY.leadS) / 0.5) % 4, 0);
  const withPool = planWords({ heard, pool: CCP_DEFAULT_POOL, grid: g, duration: 60 });
  assert.ok(withPool.some((w) => w.text === 'QUIET MIND' && w.src === 'heard' && w.strong));
});

test('heard words come first; placed words only fill where the video is quiet', () => {
  const bpm = 128, g = makeGrid({ bpm, offset: 0.2, sections: sectionsFor(bpm), source: 'file' });
  const bar = 4 * 60 / bpm;
  const heard = [];
  for (let i = 12; i < 20; i += 2) heard.push({ t: 0.2 + i * bar + 0.1, end: 0.2 + i * bar + 0.4, text: 'falling', conf: 0.9, sure: true });
  const words = planWords({ heard, pool: CCP_DEFAULT_POOL, grid: g, duration: 40 * bar });
  checkShape(words, g, 40 * bar);
  const s = wordStats(words, g);
  assert.ok(s.heard >= 3, 'heard ' + s.heard);
  const barOf = (w) => Math.floor((beatCount(g, w.flyAt + PLAY.leadS + 1e-6) - 1) / 4);
  for (const w of words.filter((x) => x.src === 'placed')) {
    for (const h of words.filter((x) => x.src === 'heard')) {
      assert.ok(Math.abs(barOf(w) - barOf(h)) >= gapBars(sectionAt(g.sections, w.flyAt + PLAY.leadS), true), 'a placed word keeps the wide gap');
    }
  }
});

for (const bpm of [88, 100, 128, 150, 168]) {
  test('any grid: the density follows the sections and never fills the air, ' + bpm + ' BPM', () => {
    const bar = 4 * 60 / bpm, duration = 40 * bar;
    const g = makeGrid({ bpm, offset: 0.2, sections: sectionsFor(bpm), source: 'file' });
    const heard = [];
    for (let t = 1; t < duration; t += 0.9) heard.push({ t, end: t + 0.3, text: 'sleepy', conf: 0.9, sure: true });   // a video that never stops talking
    const words = planWords({ heard, pool: CCP_DEFAULT_POOL, grid: g, duration });
    checkShape(words, g, duration);
    const perKind = {};
    for (const w of words) { const k = sectionAt(g.sections, w.flyAt + PLAY.leadS).kind; perKind[k] = (perKind[k] || 0) + 1; }
    assert.ok(!perKind.outro, 'no words in the outro');
    assert.ok((perKind.drop || 0) <= 16 / GAP_BARS.drop + 1);
    assert.ok((perKind.break || 0) <= 8 / GAP_BARS.break + 1, 'break ' + perKind.break);
    assert.ok((perKind.drop || 0) > (perKind.break || 0), 'richer in a drop than in a break');
  });
}

test('the free-play pulse grid with no track still gets words, and the same inputs give the same plan', () => {
  const g = makeGrid();
  const a = planWords({ pool: CCP_DEFAULT_POOL, grid: g });
  const b = planWords({ pool: CCP_DEFAULT_POOL, grid: g });
  assert.ok(a.length > 5);
  assert.deepEqual(a, b);
  assert.ok(a.every((w) => w.card === null));
  checkShape(a, g, null);
  assert.deepEqual(planWords({ pool: [], grid: g }), []);
  assert.deepEqual(planWords({}), []);
});

test('helpers: pool cleaning, placed kicks at phrase ends and section starts, spots clear of targets, gaps, lives', () => {
  assert.deepEqual(cleanPool([' relax ', 'RELAX', 'quiet  mind', 3, '']), ['RELAX', 'QUIET MIND']);
  const pk = placedKicks(grid, level, 0, level.duration);
  assert.ok(pk.length > 3);
  for (const k of pk) { assert.ok(k.s >= WORDPLAN.strongKick); assert.ok(k.score > k.s); }
  const r = seeded(7);
  for (let i = 0; i < 20; i++) {
    const s = pickSpot(i, [{ t: i, az: 14, el: 5 }], r, i % 2 ? 8 : -8);
    assert.ok(Math.hypot((s.az - 14) / 1.6, s.el - 5) >= WORDPLAN.clearDeg);
  }
  assert.equal(gapBars({ kind: 'drop' }), 2); assert.equal(gapBars({ kind: 'break' }, true), 16); assert.equal(gapBars({ kind: 'x', energy: 0.2 }), 8);
  const w = { showAt: 1, flyAt: 2, cutAt: 4.5 };
  assert.deepEqual(lifeOf(w), [1, 4.5 + WORDPLAN.hangS + WORDPLAN.meltS]);
});

test('the plan goes through the contract as cut.words', () => {
  const cut = createCut();
  let told = null;
  cut.on('words', (w) => { told = w; });
  cut.setWords(planWords({ pool: CCP_DEFAULT_POOL, grid, level, plan, duration: level.duration }));
  assert.ok(Array.isArray(cut.words) && cut.words.length > 0 && told === cut.words);
});

test('the test video\'s words file is cut-words/1', { skip: !existsSync(wordsFile) }, () => {
  const f = JSON.parse(readFileSync(wordsFile, 'utf8'));
  assert.equal(f.format, 'cut-words/1');
  assert.equal(f.id, '113466');
  assert.ok(Array.isArray(f.heard) && Array.isArray(f.notes) && f.source);
  for (const h of f.heard) {
    assert.ok(Number.isFinite(h.t) && Number.isFinite(h.end) && h.end >= h.t && h.t >= 0 && h.end <= level.duration + 1);
    assert.equal(typeof h.text, 'string'); assert.ok(h.conf >= 0 && h.conf <= 1);
    assert.equal(typeof h.sure, 'boolean');
    if (h.sure) assert.ok(h.conf >= WORDPLAN.sure);
  }
});

test('a trigger phrase said word by word becomes one target, a long one never flies, a repeated hook ranks higher', () => {
  const pool = ['SINK DEEPER', 'GOOD GIRL', 'TURN YOUR BRAIN OFF NOW'];
  const heard = [
    { t: 1.0, end: 1.3, text: 'sink', conf: 0.9, sure: true }, { t: 1.4, end: 1.7, text: 'deeper', conf: 0.9, sure: true },
    { t: 1.8, end: 2.0, text: 'now', conf: 0.9, sure: true },
    { t: 4.0, end: 4.2, text: 'turn', conf: 0.9, sure: true }, { t: 4.3, end: 4.5, text: 'your', conf: 0.9, sure: true },
    { t: 4.6, end: 4.9, text: 'brain', conf: 0.9, sure: true }, { t: 5.0, end: 5.2, text: 'off', conf: 0.9, sure: true },
    { t: 5.3, end: 5.5, text: 'now', conf: 0.9, sure: true },
    { t: 8.0, end: 8.4, text: 'extraordinarily', conf: 0.99, sure: true },
    { t: 9.0, end: 9.3, text: 'pink', conf: 0.7, sure: true }, { t: 9.5, end: 9.8, text: 'pink', conf: 0.7, sure: true },
    { t: 10.0, end: 10.3, text: 'pink', conf: 0.7, sure: true }, { t: 11.0, end: 11.3, text: 'soft', conf: 0.7, sure: true },
  ];
  const c = heardCandidates(heard, pool);
  const texts = c.map((x) => x.text);
  assert.ok(texts.includes('SINK DEEPER'));
  assert.ok(!texts.some((x) => x.startsWith('TURN YOUR')), 'a phrase too long to fit is not joined');
  assert.ok(!texts.includes('EXTRAORDINARILY'), 'a word too long to fit never flies');
  const pink = c.find((x) => x.text === 'PINK'), soft = c.find((x) => x.text === 'SOFT');
  assert.ok(pink.score > soft.score, 'a hook said three times ranks above a word said once');
  assert.ok(c.find((x) => x.text === 'SINK DEEPER').score > pink.score, 'a trigger phrase ranks first');
  const g = makeGrid({ bpm: 120, offset: 0, sections: [{ t: 0, kind: 'drop', energy: 0.95 }], source: 'file' });
  for (const w of planWords({ pool, grid: g, duration: 120 })) assert.ok(w.text.length <= WORDPLAN.maxChars);
});
