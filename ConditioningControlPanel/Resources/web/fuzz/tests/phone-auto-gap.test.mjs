// Feedback round 2, item D of the T&C phone beta (2026-12-01, owner: "We should also try to space games and things like
// the popup ads/questions/boxes so they dont compete, if one is on, we add a 5 sec cooldown to the next so we pace
// ourself (tldr one auto open each 4-5 sec or more, never less, so we got a few secs to recover)"): on the phone cockpit
// one gate spaces every auto open (timed toys, the pile's cards, Mystery Boxes). A tap always opens at once.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { AUTO_GAP_MS, AUTO_HOLD_MAX_MS, createAutoGate, createOpenQueue } from '../ui/cockpit-rules.js';
import { createPile } from '../ui/pile.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');
const clock = () => { let t = 0; return { now: () => t, set: (v) => { t = v; } }; };

test('one knob: 5 s', () => {
  assert.equal(AUTO_GAP_MS, 5000);
  assert.ok(AUTO_HOLD_MAX_MS >= 60000);
});

test('the gate: shut while one is open, then 5 s after it closed or opened, whichever is later', () => {
  const c = clock(), g = createAutoGate({ now: c.now });
  assert.equal(g.can(), true);
  g.opened('a');
  c.set(10000); assert.equal(g.can(), false, 'nothing while one is open');
  assert.equal(g.waitMs(), Infinity);
  g.closed('a');
  c.set(14999); assert.equal(g.can(), false); assert.equal(g.waitMs(), 1);
  c.set(15000); assert.equal(g.can(), true, '5 s after the close');
  g.opened('b'); g.closed('b');   // shown for a moment: still 5 s from its opening
  c.set(19999); assert.equal(g.can(), false);
  c.set(20000); assert.equal(g.can(), true);
  g.closed('never-opened'); assert.equal(g.can(), true, 'a close of nothing changes nothing');
  g.opened('lost');
  c.set(20000 + AUTO_HOLD_MAX_MS); assert.equal(g.can(), true, 'a lost close never jams it');
});

/* The cockpit's line and the pile's line, both asking the one gate the way ui/cockpit.js and ui/pile.js do. */
function page() {
  const c = clock(), gate = createAutoGate({ now: c.now });
  const toys = createOpenQueue({ foldMs: 60000, breathMs: 0 }), pile = createPile({ breathMs: 0 });
  const log = [];
  let toyHeld = null, cardHeld = null;
  const step = (t) => {
    c.set(t);
    const { opened } = toys.step(t, { canOpen: () => !toys.open && gate.can() });
    if (opened) { gate.opened('toy:' + opened); toyHeld = 'toy:' + opened; log.push([opened, t]); }
    const ok = gate.can();
    const p = pile.step(t, (it) => it.kind !== 'card' || ok || it.asked);
    if (p.opened) { p.opened.asked = false; log.push([p.opened.key, t]); }
    const card = pile.active?.kind === 'card' ? pile.active : null;
    if (card !== cardHeld) { if (cardHeld) gate.closed(cardHeld); if (card) gate.opened(card); cardHeld = card; }
  };
  const closeToy = (t) => { c.set(t); const id = toys.open; toys.close(id, t); gate.closed(toyHeld); toyHeld = null; };
  return { c, gate, toys, pile, log, step, closeToy };
}

test('two things due 1 s apart open at least 5 s apart, and nothing opens while another is open', () => {
  const p = page();
  p.toys.ready('toy_box');
  p.step(0);
  assert.deepEqual(p.log, [['toy_box', 0]]);
  p.toys.ready('dispenser');
  const quiz = { key: 'quiz', kind: 'card' };
  p.pile.add(quiz);
  for (let t = 1000; t <= 12000; t += 250) p.step(t);
  assert.equal(p.log.length, 1, 'the open Toy Box keeps both out, however long');
  p.closeToy(12000);
  for (let t = 12250; t <= 40000; t += 250) {
    p.step(t);
    const last = p.log[p.log.length - 1];
    if (t - last[1] === 2000) {   // each is played or answered 2 s after it opened
      if (p.toys.open) p.closeToy(t);
      else if (p.pile.active === quiz) { p.pile.drop(quiz, t); p.step(t); }
    }
    if (p.toys.open || p.pile.active) {
      const opens = p.log.filter(([, at]) => at === t).length;
      assert.ok(opens <= 1, 'one at a time');
    }
  }
  const times = p.log.map(([, t]) => t);
  assert.equal(p.log.length, 3, `${JSON.stringify(p.log)}`);
  assert.ok(times[1] - 12000 >= AUTO_GAP_MS, 'the first after the close waits the gap');
  assert.ok(times[2] - (times[1] + 2000) >= AUTO_GAP_MS, 'the next waits the gap after that one closed');
  assert.ok(times[2] - times[1] >= AUTO_GAP_MS, 'never less than 5 s apart');
});

test('things due 1 s apart with nothing open: the second waits 5 s after the first, deferred, not dropped', () => {
  const p = page();
  p.toys.ready('wheel');
  p.step(0);
  p.closeToy(0);   // shown and gone at once: the gap still counts from its opening
  p.toys.ready('mini_slots');
  for (let t = 1000; t <= 10000; t += 250) p.step(t);
  assert.deepEqual(p.log.map(([id]) => id), ['wheel', 'mini_slots']);
  assert.ok(p.log[1][1] - p.log[0][1] >= AUTO_GAP_MS);
});

test('a tap opens at once, gap or no gap, and then holds the gate', () => {
  const p = page();
  p.toys.ready('dispenser');
  p.step(0);
  p.closeToy(500);
  // the player taps a toy's tag in the gap: the cockpit's request path never asks the gate
  assert.equal(p.gate.can(), false);
  assert.equal(p.toys.request('toy_box', 1000), true);
  p.gate.opened('toy:toy_box');
  // and asks for a card by its chip: it opens at once
  const ad = { key: 'ad', kind: 'card', asked: true };
  p.pile.add(ad);
  p.step(1250);
  assert.equal(p.pile.active, ad, 'an asked card is not held back');
  const quiz = { key: 'quiz', kind: 'card' };
  p.pile.drop(ad, 1500); p.step(1500);
  p.pile.add(quiz); p.step(1750);
  assert.equal(p.pile.active, null, 'an unasked one waits while the tapped toy is open');
});

test('wired: the cockpit, the pile, the app and the boxes ask the one gate', () => {
  const ck = src('../ui/cockpit.js');
  assert.match(ck, /import \{ autoGate \} from '\.\/auto-gate\.js';/);
  assert.match(ck, /shell\?\.open !== 'shop' && \(!gate \|\| gate\.can\(\)\); \} \}\);/);
  assert.match(ck, /const cur = openS\?\.ckOpen \? 'toy:' \+ idOf\(openS\) : null;/);
  const pile = src('../ui/pile.js');
  assert.match(pile, /const mayOpen = \(it\) => ready\(it\) && \(it\.kind !== 'card' \|\| gateOk \|\| it\.asked\) && /);   // lane P adds the quiz room's retry after it
  assert.match(pile, /it\.asked = true;/);
  assert.match(src('../ui/app.js'), /gone: \(\) => cockpit\.popupGone\(\), gate: autoGate,/);
  const side = src('../ui/unlocks/basics/side.js');
  assert.match(side, /if \(key\) gate\?\.opened\(key\);/);
  assert.match(side, /if \(key\) gate\?\.closed\(key\); \};/);
  assert.match(side, /if \(gate\.can\(\)\) \{ drop\(\); return; \}/);
  assert.match(src('../ui/auto-gate.js'), /export const autoGate = createAutoGate\(/);
});
