import test from 'node:test';
import assert from 'node:assert/strict';
import { createDome } from '../core/state.js';
import { createMenuState, ROWS, GRIP_HOLD_S, FIRST_ROW, LEAVE_HINT } from '../menu/state.js';
import { itemsFor, panelWordsFor, PANEL_WORDS } from '../menu/index.js';
import { fakeStorage } from './c-fakes.mjs';

test('the middle button and the bottom line say leave on the Leave row, and on / off everywhere else', () => {
  for (const r of ROWS) {
    const w = panelWordsFor(r.id);
    if (r.id === 'leave') {
      assert.equal(w.button, 'leave');
      assert.equal(w.hint.includes('on / off'), false, 'the bottom line never promises on / off over a button that leaves');
      assert.equal(w.hint.includes('trigger leaves'), true);
    } else {
      assert.equal(w.button, PANEL_WORDS.button);
      assert.equal(w.hint, PANEL_WORDS.hint);
    }
  }
});

/* Wave 10, the way out: a Leave row at the bottom of the A menu that leaves on the trigger only, and the grip hold
 * that still leaves from anywhere. Driven with the real dome contract; nothing here can say how the row reads in a
 * headset. */

const press = (m, hand, name = 'a') => { m.onButton({ hand, name, pressed: true }); m.onButton({ hand, name, pressed: false }); };
const LEAVE = ROWS.findIndex((r) => r.id === 'leave');

function counted() {
  const dome = createDome();
  const seen = { surfaced: 0 };
  dome.on('surface', () => seen.surfaced++);
  return { dome, seen };
}

test('Leave is the last row, under How it works, and its line names the trigger and the grip hold', () => {
  assert.equal(LEAVE, ROWS.length - 1);
  assert.equal(ROWS[LEAVE].label, 'Leave');
  assert.equal(ROWS[LEAVE - 1].id, 'howto');
  assert.equal(LEAVE_HINT, 'trigger to leave, or hold both grips anywhere');
  const { dome } = counted();
  const m = createMenuState({ dome });
  press(m, 'right');
  m.select(LEAVE);
  const item = itemsFor(m.view())[LEAVE];
  assert.equal(item.text, 'Leave');
  assert.equal(item.sub, LEAVE_HINT, 'a plain line: no arrows, nothing to step through');
  assert.equal(item.alpha, 1);
  m.select(0);
  assert.equal(itemsFor(m.view())[LEAVE].sub, LEAVE_HINT, 'the same line when another row is picked');
});

test('the trigger on Leave closes the menu and surfaces the dome, once', () => {
  const { dome, seen } = counted();
  const m = createMenuState({ dome });
  press(m, 'left');
  assert.equal(m.trigger(LEAVE), true, 'the ray on the Leave row with the trigger');
  assert.equal(seen.surfaced, 1);
  assert.equal(dome.surfacing, true);
  assert.equal(m.open, false, 'the menu closes as the dome goes');
  assert.equal(dome.menuHand, null);
  press(m, 'left');
  assert.equal(m.open, false, 'nothing opens once the dome surfaces');
  assert.equal(m.toggle(LEAVE), false);
  assert.equal(seen.surfaced, 1);
});

test('a stick push on Leave does nothing, and arriving on it by stick never leaves', () => {
  const { dome, seen } = counted();
  const m = createMenuState({ dome });
  press(m, 'right');
  m.select(LEAVE - 1);
  m.onStick({ hand: 'right', dir: 'down' });
  assert.equal(m.row, LEAVE, 'down from How it works stops on Leave');
  for (let i = 0; i < 5; i++) m.onStick({ hand: 'right', dir: 'down' });
  assert.equal(m.row, LEAVE, 'and stays there: nothing wraps past it');
  const before = m.version;
  m.onStick({ hand: 'right', dir: 'left' });
  m.onStick({ hand: 'right', dir: 'right' });
  assert.equal(m.change(-1), false, 'the panel\'s back button changes nothing');
  assert.equal(m.change(1), false, 'nor its next button');
  assert.equal(m.version, before, 'nothing visible changed');
  assert.equal(seen.surfaced, 0);
  assert.equal(dome.surfacing, false);
  assert.equal(m.open, true);
  // the other hand's stick and a closed menu reach nothing either
  m.onStick({ hand: 'left', dir: 'right' });
  press(m, 'right');
  m.onStick({ hand: 'right', dir: 'right' });
  assert.equal(seen.surfaced, 0);
});

test('the grip hold still leaves with the menu open on Leave, and the first open still lands on Tilt', () => {
  const { dome, seen } = counted();
  const storage = fakeStorage();
  const m = createMenuState({ dome, firstOpen: { storage } });
  press(m, 'right');
  assert.equal(ROWS[m.row].id, FIRST_ROW, 'wave 9: the first open lands on Tilt');
  assert.equal(itemsFor(m.view())[LEAVE].text, 'Leave', 'with Leave at the bottom');
  m.select(LEAVE);
  m.onButton({ hand: 'left', name: 'grip', pressed: true });
  m.onButton({ hand: 'right', name: 'grip', pressed: true });
  for (let i = 0; i < Math.ceil(GRIP_HOLD_S / 0.1) + 1; i++) m.tick(0.1);
  assert.equal(seen.surfaced, 1);
  assert.equal(m.open, false);
});

test('the welcome card says the way out on its fifth line', async () => {
  const { WELCOME_COPY } = await import('../onboard/welcome.js');
  assert.equal(WELCOME_COPY.rules.length, 5);
  assert.deepEqual(WELCOME_COPY.rules[4], { verb: 'grips', text: 'hold both grips to leave' });
  const longest = Math.max(...WELCOME_COPY.rules.slice(0, 4).map((r) => r.verb.length));
  assert.ok(WELCOME_COPY.rules[4].verb.length <= longest, 'the new chip word is no longer than one the card already fits');
});
