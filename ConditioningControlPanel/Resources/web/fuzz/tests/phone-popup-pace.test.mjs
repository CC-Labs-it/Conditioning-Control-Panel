// Feedback round 2, item C of the T&C phone beta (2026-12-01, owner: "finally make popup question, ads and boxes way more
// rare? About half as often (raise the fuzz here too)"): on the phone cockpit EMI's quiz card, the ad cards and the Mystery
// Boxes come round half as often and each pays twice as much, through one knob. The desktop is unchanged.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { POPUP_PACE, POPUP_IDS, popupPace, popupWaitMs, popupPay, TOY_PACE, toyPace, toyWaitMs, toyPay, toyPaceFor } from '../ui/cockpit-rules.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');

test('one knob: half, those five on the phone only', () => {
  assert.equal(POPUP_PACE, 0.5);
  assert.deepEqual([...POPUP_IDS], ['quiz', 'o_popup', 'o_skip', 'o_emi', 'boxes']);
  for (const id of POPUP_IDS) assert.equal(popupPace(id, true), 0.5, id);
  // owner 2026-12-01: the quiz and the ad cards are half as often on web and desktop too; the boxes stay phone only
  for (const id of ['quiz', 'o_popup', 'o_skip', 'o_emi']) assert.equal(popupPace(id, false), 0.5, id);
  assert.equal(popupPace('boxes', false), 1);
  for (const id of ['mini_slots', 'dispenser', 'toy_box', 'wheel', 'o_video', 'golden']) assert.equal(popupPace(id, true), 1, id);
});

test('the waits double on the phone and stay put elsewhere', () => {
  assert.equal(popupWaitMs(35000, 1), 35000);
  assert.equal(popupWaitMs(35000, POPUP_PACE), 70000, 'Pop-up Ads 35 -> 70 s');
  assert.equal(popupWaitMs(60000, POPUP_PACE), 120000, 'Skip Countdown 60 -> 120 s');
  assert.equal(popupWaitMs(24000, POPUP_PACE), 48000, 'Sponsored Mascot 24 -> 48 s');
  assert.equal(popupWaitMs(48000, POPUP_PACE), 96000, 'a quiz gap 48-66 s -> 96-132 s');
  assert.equal(toyWaitMs(26000, toyPace(true) * popupPace('boxes', true)), 74000, 'Mystery Boxes 37 -> 74 s');
  assert.equal(toyWaitMs(26000, toyPace(false) * popupPace('boxes', false)), 26000, 'desktop boxes unchanged');
});

test('each pays twice as much on the phone, so a minute pays about the same', () => {
  assert.equal(popupPay(40, POPUP_PACE), 80);
  assert.equal(popupPay(40, 1), 40);
  // the context's chain for a box: TOY_PACE, then POPUP_PACE on top
  const box = popupPay(toyPay(70, 'boxes', toyPaceFor('boxes', true)), popupPace('boxes', true));
  assert.ok(Math.abs(box - 70 / TOY_PACE * 2) < 1e-9);
  const before = toyPay(70, 'boxes', TOY_PACE) / toyWaitMs(26000, TOY_PACE), after = box / toyWaitMs(26000, TOY_PACE * POPUP_PACE);
  assert.ok(Math.abs(after / before - 1) < 0.03, 'boxes a minute');
  assert.equal(popupPay(toyPay(70, 'quiz', toyPaceFor('quiz', true)), popupPace('quiz', true)), 140, 'the quiz: only the popup pace');
  assert.equal(popupPay(toyPay(70, 'quiz', toyPaceFor('quiz', false)), popupPace('quiz', false)), 140, 'the quiz pays double off the phone too');
});

test('wired: the quiz gap, three ad cards, the boxes and every pay', () => {
  assert.match(src('../ui/unlocks/extras/quiz.js'), /const nextGap = \(\) => popupWaitMs\(stageGap\(quizStage\(ctx\.has\), ctx\.rng\(\)\) \?\? EVERY_MS \+ ctx\.rng\(\) \* EVERY_JITTER, gapPace\);/);
  const sell = src('../ui/unlocks/routes/sell.js');
  assert.match(sell, /ctx\.every\(popupWaitMs\(35000, popupPace\('o_popup', PHONE_SHELL\)\), pop\)/);
  assert.match(sell, /ctx\.every\(popupWaitMs\(60000, popupPace\('o_skip', PHONE_SHELL\)\), play\)/);
  assert.match(sell, /ctx\.every\(popupWaitMs\(24000, popupPace\('o_emi', PHONE_SHELL\)\), read\)/);
  assert.match(src('../ui/unlocks/basics/side.js'), /ctx\.every\(toyWaitMs\(26000, toyPace\(phoneShell\) \* popupPace\('boxes', phoneShell\)\), due\)/);
  assert.match(src('../ui/context.js'), /popupPay\(toyPay\(amount, item\.id, toyPaceFor\(item\.id, PHONE_SHELL\)\), popupPace\(item\.id, PHONE_SHELL\)\)/);
});
