/* The end-of-run card never shows in its final place before it drops in (owner, iPhone: "we see for a split second the
 * card ... we shouldnt see it before it drops down in place"). The opener (ui/recap/recap.js) holds the card at opacity 0
 * from its first paint; the intro (ui/recap/intro.js) lets go only in the same task that starts the drop, whose fade
 * fills backwards from 0, and a skip lets go too. The calm path shows the card plainly. */
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createIntro } from '../ui/recap/intro.js';

function fakeCard() {
  const calls = [];
  const box = () => ({ left: 0, top: 0, width: 0, height: 0, right: 0, bottom: 0 });
  const root = {
    style: { opacity: '0' },
    animate(frames, o) { calls.push({ frames, o, opacityNow: root.style.opacity }); return { finish() {}, cancel() {} }; },
    querySelector: () => null, querySelectorAll: () => [], getBoundingClientRect: box,
  };
  const win = { setTimeout: () => 0, clearTimeout() {}, innerHeight: 844, getComputedStyle: () => ({ display: 'grid' }) };
  const doc = { defaultView: win, createElement: () => ({ style: {}, animate: () => ({}) }) };
  const fx = { append() {}, replaceChildren() {} };
  const scroller = { getBoundingClientRect: box };
  let settled = 0;
  const intro = createIntro({ doc, root, scroller, fx, sfx() {}, stars: () => '', poster: null, onSettled: () => { settled++; } });
  return { root, calls, intro, settled: () => settled };
}

test('the held card stays out of sight until the intro starts, then its drop fades it in from 0', () => {
  const { root, calls, intro } = fakeCard();
  assert.equal(root.style.opacity, '0', 'nothing lets go before start');
  intro.start();
  assert.equal(root.style.opacity, '', 'start hands the card back');
  const fade = calls.find((c) => c.frames[0]?.opacity === 0 && c.frames.at(-1)?.opacity === 1);
  assert.ok(fade, 'the sheet fades in as it drops');
  assert.equal(fade.o.delay, 0, 'the fade starts with the drop');
  assert.ok(['backwards', 'both'].includes(fade.o.fill), 'the fade holds its from-state');
});

test('a skip before the intro starts still shows the card', () => {
  const { root, intro, settled } = fakeCard();
  intro.stop(true);
  assert.equal(root.style.opacity, '');
  assert.equal(settled(), 1);
});

test('the opener holds the card before it opens, and the calm path shows it at once', () => {
  const src = readFileSync(new URL('../ui/recap/recap.js', import.meta.url), 'utf8');
  const hold = src.indexOf("if (!calm()) root.style.opacity = '0';");
  assert.ok(hold > 0, 'held at build time');
  assert.ok(hold < src.indexOf('cards.open({'), 'held before the card is appended');
  assert.match(src, /if \(calm\(\)\) \{ root\.classList\.add\('calm'\); root\.style\.opacity = '';/);
});
