import test from 'node:test';
import assert from 'node:assert/strict';
import { createDome, TILT_STEPS } from '../core/state.js';
import { createMenuState, ROWS, GRIP_HOLD_S, nextDepth } from '../menu/state.js';
import { itemsFor, sliderFor } from '../menu/index.js';
import { setControls, getControls } from '../sound/controls.js';

/* The audio menu's state machine (lane C point 7): which hand opens and closes it, which stick it hears, what
 * left / right and the trigger do on each row, and the two-grip surface. Driven with the real dome contract and
 * fake sound controls; nothing here can say how the panel looks in a headset. */

function fakeControls() {
  const calls = [];
  const layers = { lofi: { on: true, level: 0.5, value: 'Ten To One' }, speech: { on: true, level: 0.85, value: 'Sissy' }, binaural: { on: false, level: 0.5, value: '6 Hz' } };
  const clip = { mode: 'under', on: true, level: 0.35 };
  const labels = { under: 'under the mix', duck: 'ducks the mix', solo: 'alone', off: 'off in the picker' };
  return {
    calls, layers, clipState: clip,
    layer: (n) => layers[n],
    toggle: (n) => { calls.push(['toggle', n]); layers[n].on = !layers[n].on; },
    step: (n, d) => calls.push(['step', n, d]),
    clip: () => ({ mode: clip.mode, label: labels[clip.mode], on: clip.on, level: clip.level }),
    stepClip: (d) => { calls.push(['stepClip', d]); clip.mode = d > 0 ? 'duck' : 'solo'; },
    toggleClip: () => { calls.push(['toggleClip']); clip.on = !clip.on; },
    stepClipLevel: (d) => { calls.push(['stepClipLevel', d]); clip.level = Math.round((clip.level + d * 0.05) * 100) / 100; },
  };
}
const press = (m, hand, name = 'a') => { m.onButton({ hand, name, pressed: true }); m.onButton({ hand, name, pressed: false }); };
const R = (id) => ROWS.findIndex((r) => r.id === id);   // wave 5 put the Niche row on top: rows by id, not by place

test('either hand opens it on its side and sets menuHand; the same A or the other hand\'s A closes it', () => {
  const dome = createDome();
  const heard = [];
  dome.on('menu', (h) => heard.push(h));
  const m = createMenuState({ dome });
  press(m, 'left');
  assert.equal(m.open, true); assert.equal(m.hand, 'left'); assert.equal(dome.menuHand, 'left');
  press(m, 'left');
  assert.equal(m.open, false); assert.equal(dome.menuHand, null);
  press(m, 'right');
  assert.equal(dome.menuHand, 'right');
  press(m, 'left');
  assert.equal(m.open, false);
  assert.deepEqual(heard, ['left', null, 'right', null]);
  // B, the stick press and a release never open it
  m.onButton({ hand: 'left', name: 'b', pressed: true });
  m.onButton({ hand: 'left', name: 'stick', pressed: true });
  m.onButton({ hand: 'left', name: 'a', pressed: false });
  assert.equal(m.open, false);
});

test('only the menu hand\'s stick moves it: up and down pick the row and stop at the ends', () => {
  const dome = createDome();
  const m = createMenuState({ dome, controls: () => null });
  m.onStick({ hand: 'right', dir: 'down' });
  assert.equal(m.row, 0, 'closed: no stick reaches it');
  press(m, 'right');
  m.onStick({ hand: 'left', dir: 'down' });
  assert.equal(m.row, 0, 'the other hand is the feed\'s');
  for (let i = 0; i < ROWS.length + 2; i++) m.onStick({ hand: 'right', dir: 'down' });
  assert.equal(m.row, ROWS.length - 1);
  m.onStick({ hand: 'right', dir: 'up' });
  assert.equal(m.row, ROWS.length - 2);
  for (let i = 0; i < ROWS.length + 2; i++) m.onStick({ hand: 'right', dir: 'up' });
  assert.equal(m.row, 0);
  assert.deepEqual(ROWS.map((r) => r.label), ['Niche', 'Lo-fi', 'Speech', 'Binaural', 'Clip sound', 'Clip volume', 'Depth', 'Tilt', 'Motion', 'How it works', 'Leave']);   // wave 6: Motion after Tilt; wave 9: How it works; wave 10: Leave last
});

test('left and right change each row\'s value; the trigger switches a layer on or off', () => {
  const dome = createDome();
  const c = fakeControls();
  const m = createMenuState({ dome, controls: () => c });
  press(m, 'left');
  m.onStick({ hand: 'left', dir: 'down' });            // from the Niche row to Lo-fi
  m.onStick({ hand: 'left', dir: 'right' });           // lofi next
  m.onStick({ hand: 'left', dir: 'left' });            // lofi back
  m.onStick({ hand: 'left', dir: 'down' });
  m.onStick({ hand: 'left', dir: 'right' });           // speech next voice
  m.trigger();                                          // speech off
  m.onStick({ hand: 'left', dir: 'down' });
  m.onStick({ hand: 'left', dir: 'left' });            // binaural previous preset
  m.trigger(R('lofi'));                                 // the ray on the Lo-fi row: picked, then off
  assert.equal(m.row, R('lofi'));
  assert.deepEqual(c.calls, [['step', 'lofi', 1], ['step', 'lofi', -1], ['step', 'speech', 1], ['toggle', 'speech'], ['step', 'binaural', -1], ['toggle', 'lofi']]);
  assert.equal(c.layers.speech.on, false);
  m.select(R('clip'));
  m.change(1);
  m.toggle();
  assert.deepEqual(c.calls.slice(-2), [['stepClip', 1], ['toggleClip']]);
  // Clip volume: left and right step the level, the trigger is the same on / off as Clip sound
  m.select(R('clipvol'));
  m.onStick({ hand: 'left', dir: 'left' });
  m.onStick({ hand: 'left', dir: 'right' });
  m.onStick({ hand: 'left', dir: 'right' });
  m.trigger(R('clipvol'));
  assert.deepEqual(c.calls.slice(-4), [['stepClipLevel', -1], ['stepClipLevel', 1], ['stepClipLevel', 1], ['toggleClip']]);
  assert.equal(c.clipState.level, 0.4);
  // a page without the sound module: the clip rows change nothing
  const bare = createMenuState({ dome: createDome(), controls: () => ({}) });
  bare.onButton({ hand: 'right', name: 'a', pressed: true });
  bare.select(R('clipvol'));
  assert.equal(bare.change(1), false);
  assert.equal(bare.toggle(), false);
});

test('the depth row dials tenths through setDepth and the trigger hands it back to the arc', () => {
  const dome = createDome();
  const m = createMenuState({ dome });
  press(m, 'right');
  m.select(ROWS.findIndex((r) => r.id === 'depth'));
  const before = dome.depth;                           // 0.15 at the start
  m.onStick({ hand: 'right', dir: 'right' });
  assert.equal(dome.depth, nextDepth(before, 1));
  assert.equal(dome.arcRunning, false);
  for (let i = 0; i < 20; i++) m.onStick({ hand: 'right', dir: 'right' });
  assert.equal(dome.depth, 1);
  for (let i = 0; i < 20; i++) m.onStick({ hand: 'right', dir: 'left' });
  assert.equal(dome.depth, 0.1);
  m.trigger();
  assert.equal(dome.arcRunning, true);
  m.trigger();
  assert.equal(dome.arcRunning, false, 'pressed while rising: it holds where it is');
  assert.equal(nextDepth(0.44, 1), 0.5);
  assert.equal(nextDepth(0.15, -1), 0.1);
});

test('the tilt row steps through setTilt within its range and the trigger levels it', () => {
  const dome = createDome();
  const m = createMenuState({ dome });
  press(m, 'left');
  m.select(ROWS.findIndex((r) => r.id === 'tilt'));
  for (let i = 0; i < 9; i++) m.onStick({ hand: 'left', dir: 'right' });
  assert.equal(dome.tiltStep, TILT_STEPS);
  m.onStick({ hand: 'left', dir: 'left' });
  assert.equal(dome.tiltStep, TILT_STEPS - 1);
  m.trigger();
  assert.equal(dome.tiltStep, 0);
});

test('both grips held for 1.2 s surface the dome, open or closed; letting go early does nothing', () => {
  const dome = createDome();
  let surfaced = 0;
  dome.on('surface', () => surfaced++);
  const m = createMenuState({ dome });
  m.onButton({ hand: 'left', name: 'grip', pressed: true });
  for (let i = 0; i < 30; i++) m.tick(0.1);
  assert.equal(surfaced, 0, 'one grip is not enough');
  m.onButton({ hand: 'right', name: 'grip', pressed: true });
  for (let i = 0; i < 10; i++) m.tick(0.1);
  m.onButton({ hand: 'right', name: 'grip', pressed: false });
  m.onButton({ hand: 'right', name: 'grip', pressed: true });
  for (let i = 0; i < 10; i++) m.tick(0.1);
  assert.equal(surfaced, 0, 'the hold starts again after a release');
  press(m, 'right');
  for (let i = 0; i < Math.ceil(GRIP_HOLD_S / 0.1) - 10 + 1; i++) m.tick(0.1);
  assert.equal(surfaced, 1);
  assert.equal(m.open, false, 'surfacing closes the menu');
  press(m, 'left');
  assert.equal(m.open, false, 'nothing opens once the dome surfaces');
});

test('the rows read at a glance: a label, the value with arrows on the picked row, on or off for layers', () => {
  const dome = createDome();
  const c = fakeControls();
  setControls(dome, c);
  assert.equal(getControls(dome), c);
  const m = createMenuState({ dome, controls: () => getControls(dome) });
  press(m, 'right');
  m.select(R('lofi'));
  const items = itemsFor(m.view());
  assert.equal(items.length, 11);   // wave 6: the Motion row; wave 9: How it works; wave 10: Leave
  assert.equal(items[R('niche')].text, 'Niche');
  assert.equal(items[R('niche')].sub, 'not here', 'a page without presets');
  assert.equal(items[R('lofi')].text, 'Lo-fi');
  assert.equal(items[R('lofi')].sub, '‹  Ten To One  ›     on');
  assert.equal(items[R('binaural')].sub, '6 Hz     off');
  assert.ok(items[R('binaural')].alpha < items[R('speech')].alpha, 'a layer that is off reads dimmer');
  assert.equal(items[R('clip')].text, 'Clip sound');
  assert.equal(items[R('clip')].sub, 'under the mix     on');
  assert.equal(items[R('clipvol')].text, 'Clip volume');
  assert.equal(items[R('clipvol')].sub, '35 %');
  assert.deepEqual(sliderFor(m.view()), { value: 0.35, alpha: 1, text: '35 %' });
  m.select(R('clipvol'));
  assert.equal(itemsFor(m.view())[R('clipvol')].sub, '‹  35 %  ›', 'the picked slider row shows its arrows');
  assert.match(items[R('depth')].sub, /^2 of 10 {2}rising$/);
  assert.equal(items[R('tilt')].sub, 'upright');
  // Clip sound off: both clip rows read dimmer, the bar stays but faint
  c.clipState.on = false;
  const offItems = itemsFor(m.view());
  assert.equal(offItems[R('clip')].sub, 'under the mix     off');
  assert.ok(offItems[R('clip')].alpha < items[R('clip')].alpha && offItems[R('clipvol')].alpha < itemsFor(m.view())[R('speech')].alpha);
  assert.deepEqual(sliderFor(m.view()), { value: 0.35, alpha: 0.45, text: '35 %' });
  const none = createMenuState({ dome: createDome(), controls: () => null });
  assert.equal(itemsFor(none.view())[R('lofi')].sub, 'not here');
  assert.equal(itemsFor(none.view())[R('clipvol')].sub, 'not here');
  assert.deepEqual(sliderFor(none.view()), { value: 0, alpha: 0, text: '' });
  setControls(dome, null);
  assert.equal(getControls(dome), null);
});
