// node --test dome/cut/tests/title-words.test.mjs   pass 30 (lane FRAMES): words from the playing video's title. Its
// meaningful words (no stop words, 3 to 12 letters, at most six) join the word pool for the word targets, behind the
// level's own trigger words; a catalogue track level (handInfo.from === 'track') flies them where its own words leave
// room; the owner's own take keeps exactly its words. Nothing is written into a level file.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { makeGrid, createCut } from '../core/contract.js';
import { planWords, mergeTitleWords, TITLE_GAP_BARS, TITLE_ROUNDS, cleanPool, titleBehind } from '../words/plan.js';
import { titleWords, titleOf, TITLE } from '../words/title.js';
import { mount } from '../words/index.js';
import { chooseLevel } from '../sync/hand.js';
import { CCP_DEFAULT_POOL } from '../../air/words.js';

const level = JSON.parse(readFileSync(new URL('../levels/113466.json', import.meta.url), 'utf8'));
const grid = makeGrid(level.grid);

test('the title\'s meaningful words: letters only, 3 to 12 of them, no stop word, no repeat, at most six', () => {
  assert.deepEqual(titleWords('PMV - Good Girl Training (Part 2) 4K'), ['GOOD', 'GIRL', 'TRAINING']);
  assert.deepEqual(titleWords("Bambi's Bimbo Brainwash Loop vol.3"), ['BAMBI', 'BIMBO', 'BRAINWASH']);
  assert.deepEqual(titleWords('Sissy Desires'), ['SISSY', 'DESIRES']);
  assert.deepEqual(titleWords('a an ox the and for with'), [], 'short and stop words only');
  assert.deepEqual(titleWords('Extraordinarily Supercalifragilistic Deep'), ['DEEP'], 'over twelve letters never');
  assert.deepEqual(titleWords('Deep deep DEEP trance'), ['DEEP', 'TRANCE'], 'no repeat');
  assert.equal(titleWords('alpha bravo charlie delta echoes foxtrot golfing hotel').length, TITLE.max);
  assert.deepEqual(titleWords('Drop for Cock', new Set(['DROP'])), ['COCK'], 'a word the triggers have stays theirs');
  assert.deepEqual(titleWords('39326'), []);
  assert.deepEqual(titleWords(null), []);
});

test('the title as the house knows it: the track\'s own, else a catalogue track level\'s', () => {
  assert.equal(titleOf({ id: '1', title: 'Sissy Desires' }, null), 'Sissy Desires');
  assert.equal(titleOf({ id: '1', title: '1' }, { handInfo: { from: 'track', title: 'Sissy Desires' } }), 'Sissy Desires');
  assert.equal(titleOf({ id: '1', title: '' }, null), null);
  assert.equal(titleOf(null, null), null);
});

test('no title words: the word plan is exactly the plan of before', () => {
  const base = planWords({ heard: [], pool: CCP_DEFAULT_POOL, grid, level, plan: level.plan, duration: 134.8, seed: 113466 });
  const same = planWords({ heard: [], pool: CCP_DEFAULT_POOL, grid, level, plan: level.plan, duration: 134.8, seed: 113466, extra: [] });
  assert.deepEqual(same, base);
});

test('the placed order: two trigger words, then one title word, round the pool', () => {
  assert.deepEqual(titleBehind(['A', 'B', 'C', 'D', 'E'], ['X', 'Y']), ['A', 'B', 'X', 'C', 'D', 'Y', 'E']);
  assert.deepEqual(titleBehind(['A', 'B', 'C', 'D', 'E', 'F'], ['X']), ['A', 'B', 'X', 'C', 'D', 'X', 'E', 'F', 'X']);
  assert.deepEqual(titleBehind(['A'], ['X', 'Y']), ['A', 'X', 'Y']);
  assert.deepEqual(titleBehind([], ['X']), ['X']);
  assert.deepEqual(titleBehind(['A', 'B'], []), ['A', 'B']);
});

test('title words join the pool behind the trigger words: the level\'s triggers lift off first', () => {
  const tw = ['SISSY', 'DESIRES'];
  const words = planWords({ heard: [], pool: CCP_DEFAULT_POOL, grid, level, plan: level.plan, duration: 134.8, seed: 113466, extra: tw });
  const placed = words.filter((w) => w.src === 'placed').sort((a, b) => a.flyAt - b.flyAt).map((w) => w.text);
  const trig = new Set(cleanPool(CCP_DEFAULT_POOL));
  assert.ok(placed.length >= 3, 'placed words: ' + placed.length);
  assert.ok(trig.has(placed[0]) && trig.has(placed[1]), 'two triggers first: ' + placed.slice(0, 2));
  assert.ok(tw.includes(placed[2]), 'then a title word: ' + placed[2]);
  // the plan without the title places the same number of words on the same kicks
  const base = planWords({ heard: [], pool: CCP_DEFAULT_POOL, grid, level, plan: level.plan, duration: 134.8, seed: 113466 });
  assert.deepEqual(words.map((w) => w.flyAt), base.map((w) => w.flyAt));
});

test('a catalogue track level keeps its own words and adds title words two bars clear of them, riding no card', () => {
  const own = [{ id: 'w0', text: 'OBEY', showAt: 20, flyAt: 22, cutAt: 23, az: 0, el: 10, strong: true, src: 'placed', card: null }];
  const title = [
    { id: 'w0', text: 'SISSY', showAt: 20, flyAt: 23, cutAt: 24, az: 5, el: 5, strong: true, src: 'placed', card: null },
    { id: 'w1', text: 'DESIRES', showAt: 40, flyAt: 42, cutAt: 43, az: 5, el: 5, strong: true, src: 'placed', card: null },
    { id: 'w2', text: 'SISSY', showAt: 60, flyAt: 62, cutAt: 63, az: 5, el: 5, strong: true, src: 'placed', card: 'c1' },
  ];
  const out = mergeTitleWords(own, title, grid);
  assert.deepEqual(out.map((w) => w.text), ['OBEY', 'DESIRES']);
  assert.deepEqual(out.map((w) => w.id), ['w0', 'w1']);
  const gapS = TITLE_GAP_BARS * grid.beatsPerBar * 60 / grid.bpm;
  assert.ok(Math.abs(out[1].flyAt - own[0].flyAt) >= gapS);
  // a level with no words of its own: each title word at most TITLE_ROUNDS times, spread over the level
  const many = Array.from({ length: 30 }, (_, i) => ({ id: 'w' + i, text: i % 2 ? 'SISSY' : 'DESIRES', showAt: 10 + i * 6, flyAt: 12 + i * 6, cutAt: 13 + i * 6, az: 0, el: 0, strong: true, src: 'placed', card: null }));
  const capped = mergeTitleWords([], many, grid);
  assert.equal(capped.length, TITLE_ROUNDS * 2);
  assert.ok(capped[0].flyAt < 60 && capped[capped.length - 1].flyAt > 150, 'spread over the level');
});

async function mounted() {
  const cut = createCut();
  const lane = await mount({ cut, field: null, dome: null, params: new URLSearchParams('') });
  return { cut, lane };
}

test('the words lane: the playing video\'s title words fly on an analysed level and on a catalogue track level, never on his own take', async () => {
  // an analysed level
  {
    const { cut, lane } = await mounted();
    cut.setTrack({ id: '113466', title: 'Sissy Desires', duration: 134.8 });
    cut.setGrid(level.grid); cut.setLevel(level); cut.setPlan(level.plan);
    cut.setPhase('play');
    lane.frame(0.016);
    const st = lane.api.state();
    assert.equal(st.mode, 'plan');
    assert.equal(st.titleWords, 2);
    assert.ok(st.titlePlaced > 0, 'title words placed: ' + st.titlePlaced);
    assert.ok(cut.words.some((w) => w.text === 'SISSY' || w.text === 'DESIRES'));
    lane.dispose();
  }
  // a catalogue track level (a hand level made from the track) and the same hand level as his own take
  const handFor = (from) => ({ format: 'cut-hand/1', id: '113466', plan: level.plan, duration: 134.8, grid: level.grid,
    words: [{ text: 'OBEY', popAt: 30, src: 'placed', strong: true }], handInfo: { from, title: from === 'track' ? 'Sissy Desires' : null } });
  for (const from of ['track', 'take']) {
    const pick = chooseLevel({ analysed: level, hand: handFor(from), want: true, id: '113466' });
    const lv = pick.level;
    assert.ok(lv && lv.hand, 'a hand level');
    const { cut, lane } = await mounted();
    cut.setTrack({ id: '113466', title: '113466', duration: 134.8 });   // the picker knew no title: the track level's own is used
    cut.setGrid(lv.grid); cut.setLevel(lv); cut.setPlan(lv.plan);
    cut.setPhase('play');
    lane.frame(0.016);
    const st = lane.api.state();
    assert.equal(st.mode, 'hand');
    const texts = cut.words.map((w) => w.text);
    assert.ok(texts.includes('OBEY'), 'its own word stays');
    if (from === 'track') assert.ok(st.titlePlaced > 0 && texts.some((t) => t === 'SISSY' || t === 'DESIRES'), 'title words on a track level');
    else assert.deepEqual(texts, ['OBEY'], 'his own take: exactly its words');
    lane.dispose();
  }
});
