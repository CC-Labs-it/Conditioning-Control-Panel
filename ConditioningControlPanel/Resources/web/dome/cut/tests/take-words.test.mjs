// Lane TAKE (round 5): the words lane places exactly a hand level's words and no others (words/plan.js
// planHandWords), and deals nothing while the owner records a take (cut.recording).
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { PLAY, makeGrid, beatTime, createCut } from '../core/contract.js';
import { planHandWords, planWords, WORDPLAN } from '../words/plan.js';
import { mount } from '../words/index.js';
import { chooseLevel } from '../sync/hand.js';
import { takeToHand, TAKE_FORMAT } from '../take/level.js';
import { CCP_DEFAULT_POOL } from '../../air/words.js';

const level = JSON.parse(readFileSync(new URL('../levels/113466.json', import.meta.url), 'utf8'));
const heard = JSON.parse(readFileSync(new URL('../levels/113466.words.json', import.meta.url), 'utf8')).heard;
const grid = makeGrid(level.grid);
const take = { format: TAKE_FORMAT, video: '113466', length: 134.8, grid: { bpm: grid.bpm, offset: grid.beats[0] },
  taps: [
    { t: 13.55, hand: 'right', button: 'a', az: -6, el: 8 },            // just after "obey"
    { t: beatTime(grid, 60) + 0.12, hand: 'right', button: 'trigger', az: 0, el: 10 },
    { t: 40.2, hand: 'left', button: 'x', az: 90, el: 0 },              // aimed outside the window
    { t: 112.4, hand: 'left', button: 'y', az: 10, el: 40 },
  ] };
const hand = takeToHand({ take, level, heard, pool: ['OBEY', 'DROP'], n: 1 });
const handLevel = chooseLevel({ analysed: level, hand, want: true, id: '113466' }).level;

test('planHandWords: one word for each word press, fully formed on its press, lifting off PLAY.leadS before', () => {
  const words = planHandWords({ words: hand.words, grid, plan: hand.plan, duration: 134.8 });
  assert.equal(words.length, hand.words.length);
  assert.equal(words.length, 3);
  const byText = new Map(words.map((w) => [w.text, w]));
  for (const hw of hand.words) {
    const w = words.find((x) => Math.abs(x.flyAt - (hw.popAt - PLAY.leadS)) < 1e-6);
    assert.ok(w, 'a word lifts off for ' + hw.text);
    assert.equal(w.text, hw.text);
    assert.ok(w.showAt <= w.flyAt + 1e-9 && w.showAt >= 0);
    assert.ok(w.cutAt >= w.flyAt + WORDPLAN.driftS - 1e-6);
    assert.ok(Math.abs(w.az) <= PLAY.spawnAzDeg && w.el >= PLAY.spawnElDeg[0] && w.el <= PLAY.spawnElDeg[1]);
    assert.equal(w.card, null);
    assert.ok(/^w\d+$/.test(w.id));
  }
  // where he aimed inside the window, the word hangs there
  const obey = byText.get('OBEY');
  assert.ok(obey && obey.src === 'heard');
  assert.equal(obey.az, -6); assert.equal(obey.el, 8);
  // a heard word said well before it lifts off shows on the video from the moment it is said; one said as he pressed
  // shows a placed word's two beats ahead (it must lift off before the press it ripens on)
  const [early] = planHandWords({ words: [{ text: 'deeper', popAt: 30, src: 'heard', heardAt: 28.1, strong: true }], grid });
  assert.ok(Math.abs(early.showAt - 28.1) < 1e-9);
  assert.equal(early.text, 'DEEPER');
  const [late] = planHandWords({ words: [{ text: 'deeper', popAt: 30, src: 'heard', heardAt: 29.8 }], grid });
  assert.ok(Math.abs(late.showAt - (30 - PLAY.leadS - WORDPLAN.placedShowBeats * 60 / grid.bpm)) < 1e-9);
  // the plain plan would have made many more
  assert.ok(planWords({ heard, pool: ['OBEY', 'DROP'], grid, level, plan: level.plan, duration: 134.8 }).length > words.length);
  assert.deepEqual(planHandWords({ words: null, grid }), []);
});

async function mounted() {
  const cut = createCut();
  const lane = await mount({ cut, field: null, dome: null, params: new URLSearchParams('') });
  return { cut, lane };
}

test('the words lane deals nothing while recording', async () => {
  const { cut, lane } = await mounted();
  cut.setRecording(true);
  cut.setGrid(level.grid); cut.setLevel(level); cut.setPlan(level.plan);
  cut.setPhase('play');
  lane.frame(0.016);
  assert.equal(cut.words, null);
  assert.equal(lane.api.state().mode, 'recording');
  lane.dispose();
});

// ---- lane OVER (round 8): recording over a level, its words show and fly as in play and break by themselves ----------
import { selfBreakAt } from '../words/index.js';

test('under overdub the words lane deals the level\'s words, lists none as a target, and breaks each by itself on its kick', async () => {
  const { cut, lane } = await mounted();
  cut.setRecording(true); cut.setOverdub(true);
  assert.equal(cut.overdub, true);
  const events = { wordcut: 0, wordpass: 0, wordshow: 0, wordfly: 0, miss: 0, score: 0 };
  for (const k of Object.keys(events)) cut.on(k, () => { events[k]++; });
  cut.setGrid(handLevel.grid); cut.setLevel(handLevel); cut.setPlan(handLevel.plan);
  let clock = 0;
  cut.setClock(() => clock);
  cut.setPhase('play');
  lane.frame(0.016);
  const st0 = lane.api.state();
  assert.equal(st0.mode, 'hand', 'the level\'s own words, as in play');
  assert.equal(st0.overdub, true);
  assert.equal(cut.words.length, hand.words.length);
  // walk the clock over the whole level: every word shows, flies, and breaks itself on its kick; none is ever listed
  const broke = new Map();
  const words = cut.words.slice();
  let listedMax = 0;
  for (clock = 0; clock < 134.8; clock += 1 / 30) {
    cut.tick(1 / 30);
    lane.frame(1 / 30);
    listedMax = Math.max(listedMax, cut.live.words.n);
    const st = lane.api.state();
    if (st.selfBroken > broke.size) for (const w of words) if (!broke.has(w.id) && clock >= selfBreakAt(w)) broke.set(w.id, clock);
  }
  const st = lane.api.state();
  assert.equal(st.selfBroken, words.length, 'every word broke by itself');
  for (const w of words) {
    const at = broke.get(w.id);
    assert.ok(at != null && at - selfBreakAt(w) < 0.05, `${w.text} broke on its kick (${at} against ${selfBreakAt(w)})`);
    assert.ok(Math.abs(selfBreakAt(w) - (w.flyAt + PLAY.leadS)) < 1e-9);
  }
  assert.equal(listedMax, 0, 'no word is a target while nobody shoots');
  assert.equal(events.wordshow, words.length); assert.equal(events.wordfly, words.length);
  assert.equal(events.wordcut, 0); assert.equal(events.wordpass, 0); assert.equal(events.miss, 0); assert.equal(events.score, 0);
  assert.equal(cut.score.score, 0); assert.equal(cut.score.words, 0);
  lane.dispose();
});

test('overdub needs record mode: over=1 alone deals the words as in play and lists them as targets', async () => {
  const { cut, lane } = await mounted();
  cut.setOverdub(true);
  assert.equal(cut.overdub, false, 'the contract keeps overdub to record mode');
  cut.setGrid(handLevel.grid); cut.setLevel(handLevel); cut.setPlan(handLevel.plan);
  lane.frame(0.016);
  assert.equal(lane.api.state().overdub, false);
  lane.dispose();
});

test('the words lane places exactly the hand level\'s words, and the plain plan without one', async () => {
  const { cut, lane } = await mounted();
  cut.setGrid(handLevel.grid); cut.setLevel(handLevel); cut.setPlan(handLevel.plan);
  lane.frame(0.016);
  assert.equal(lane.api.state().mode, 'hand');
  assert.equal(cut.words.length, hand.words.length);
  assert.deepEqual(cut.words.map((w) => w.text).sort(), hand.words.map((w) => w.text).sort());
  cut.setLevel(level); cut.setPlan(level.plan);
  lane.frame(0.016);
  assert.equal(lane.api.state().mode, 'plan');
  const plain = planWords({ heard: [], pool: CCP_DEFAULT_POOL, grid: cut.grid, level, plan: cut.plan, duration: null, seed: 0 });
  assert.equal(cut.words ? cut.words.length : 0, plain.length);
  lane.dispose();
});
