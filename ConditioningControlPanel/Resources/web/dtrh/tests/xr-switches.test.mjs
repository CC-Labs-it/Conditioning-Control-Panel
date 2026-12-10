import test from 'node:test';
import assert from 'node:assert/strict';

/* engine/xr/switches.js: the family switches (?off=) and the owner's cycled options (?opt=) every wave 9 lane
 * shares. Pure logic; nothing here can say how any option looks or feels inside a headset. */

const S = await import('../engine/xr/switches.js');

test('?off= names families, case and spaces forgiven, everything else stays on', () => {
  S._reset('?host=web&off=Dust, ribs');
  assert.equal(S.familyOff('dust'), true);
  assert.equal(S.familyOff('RIBS'), true);
  assert.equal(S.familyOff('lure'), false);
  S._reset('');
  assert.equal(S.familyOff('dust'), false);
});

test('an option starts on its fallback, else its first choice, and ?opt= wins', () => {
  S._reset('');
  assert.equal(S.option('near', ['stream', 'drift', 'rush']), 'stream');
  assert.equal(S.option('card', ['glass', 'gilt', 'block'], 'gilt'), 'gilt');
  S._reset('?opt=near:rush,card:nonsense');
  assert.equal(S.option('near', ['stream', 'drift', 'rush']), 'rush');
  assert.equal(S.option('card', ['glass', 'gilt', 'block'], 'gilt'), 'gilt');
  assert.equal(S.optionValue('near'), 'rush');
  assert.equal(S.optionValue('unknown'), null);
});

test('cycling wraps both ways, tells listeners once per change and lists in registration order', () => {
  S._reset('');
  S.option('near', ['stream', 'drift', 'rush']);
  S.option('spring', ['soft', 'firm']);
  const heard = [];
  const off = S.onOption('near', (v, n) => heard.push(n + '=' + v));
  assert.equal(S.cycleOption('near'), 'drift');
  assert.equal(S.cycleOption('near'), 'rush');
  assert.equal(S.cycleOption('near'), 'stream');
  assert.equal(S.cycleOption('near', -1), 'rush');
  assert.equal(S.setOption('near', 'rush'), 'rush');          // no change, no call
  assert.equal(S.setOption('near', 'sideways'), 'rush');      // unknown choice, no change
  assert.deepEqual(heard, ['near=drift', 'near=rush', 'near=stream', 'near=rush']);
  off();
  S.cycleOption('near');
  assert.equal(heard.length, 4);
  assert.deepEqual(S.listOptions(), [
    { name: 'near', choices: ['stream', 'drift', 'rush'], value: 'stream' },
    { name: 'spring', choices: ['soft', 'firm'], value: 'soft' },
  ]);
});

test('registering twice keeps the live value', () => {
  S._reset('');
  S.option('near', ['stream', 'drift', 'rush']);
  S.cycleOption('near');
  assert.equal(S.option('near', ['stream', 'drift', 'rush']), 'drift');
});

// ---- wave 9b: sliders (additive) ----
const SPEED = { min: 0.5, max: 4, step: 0.25, fallback: 2, label: 'fall speed' };

/** A device's storage for one test, put back afterwards. */
function withStorage(fn) {
  const store = new Map();
  const had = Object.getOwnPropertyDescriptor(globalThis, 'localStorage');
  Object.defineProperty(globalThis, 'localStorage', { configurable: true, writable: true, value: {
    getItem: (k) => (store.has(k) ? store.get(k) : null), setItem: (k, v) => { store.set(k, String(v)); }, removeItem: (k) => { store.delete(k); },
  } });
  try { return fn(store); } finally {
    if (had) Object.defineProperty(globalThis, 'localStorage', had); else delete globalThis.localStorage;
    S._reset('');
  }
}

test('a slider starts on its fallback, ?opt=<name>:<number> wins, and every start value is clamped', () => {
  S._reset('');
  assert.equal(S.range('speed', SPEED), 2);
  assert.equal(S.rangeValue('speed'), 2);
  assert.equal(S.rangeValue('unknown'), null);
  S._reset('?opt=speed:1.5');
  assert.equal(S.range('speed', SPEED), 1.5, '?opt=speed:1.5 works');
  S._reset('?opt=speed:9');
  assert.equal(S.range('speed', SPEED), 4, 'clamped to the top');
  S._reset('?opt=speed:fast');
  assert.equal(S.range('speed', SPEED), 2, 'not a number: the fallback');
  S._reset('');
  assert.equal(S.range('bare', { min: 1, max: 3 }), 1, 'no fallback: min');
  assert.equal(S.range('speed', { ...SPEED, fallback: 2 }), 2);
  assert.equal(S.range('speed', { ...SPEED, fallback: 3 }), 2, 'registering twice keeps the live value');
});

test('a slider moves by stops both ways, clamps at its ends and tells listeners once per change', () => {
  S._reset('');
  S.range('speed', SPEED);
  const heard = [];
  const off = S.onRange('speed', (v, n) => heard.push(`${n}=${v}`));
  assert.equal(S.stepRange('speed', 1), 2.25);
  assert.equal(S.stepRange('speed', -1), 2);
  assert.equal(S.setRange('speed', 2.3), 2.3, 'any value between stops (the thumbstick writes those)');
  assert.equal(S.stepRange('speed', 1), 2.5, 'from between stops: the next stop up');
  S.setRange('speed', 2.3);
  assert.equal(S.stepRange('speed', -1), 2.25, 'and the next stop down');
  assert.equal(S.setRange('speed', 2.25), 2.25, 'no change, no call');
  assert.equal(S.setRange('speed', 'nonsense'), 2.25, 'not a number, no change');
  S.setRange('speed', 4);
  assert.equal(S.stepRange('speed', 1), 4, 'the top end holds');
  S.setRange('speed', -3);
  assert.equal(S.rangeValue('speed'), 0.5, 'clamped to the bottom');
  assert.equal(S.stepRange('speed', -1), 0.5);
  assert.deepEqual(heard, ['speed=2.25', 'speed=2', 'speed=2.3', 'speed=2.5', 'speed=2.3', 'speed=2.25', 'speed=4', 'speed=0.5']);
  off();
  S.stepRange('speed', 1);
  assert.equal(heard.length, 8);
  assert.equal(S.setRange('unknown', 1), null);
  assert.equal(S.stepRange('unknown', 1), null);
});

test('sliders list apart from the options, with their stops, and the options list is untouched', () => {
  S._reset('');
  S.option('near', ['stream', 'drift', 'rush']);
  S.range('speed', SPEED);
  assert.deepEqual(S.listOptions(), [{ name: 'near', choices: ['stream', 'drift', 'rush'], value: 'stream' }]);
  assert.deepEqual(S.listRanges(), [{ name: 'speed', label: 'fall speed', min: 0.5, max: 4, step: 0.25, stops: 15, value: 2, fallback: 2 }]);
  const stops = S.listRanges()[0].stops;
  assert.ok(stops >= 12 && stops <= 16, `twelve to sixteen stops (${stops})`);
  S._reset('');
  S.range('odd', { min: 0, max: 1, step: 0.3 });
  assert.equal(S.listRanges()[0].stops, 5, '0, 0.3, 0.6, 0.9 and the end itself');
});

test('a slider value is saved on the device beside the options and comes back on the next page', () => {
  withStorage((store) => {
    S._reset('', { reload: true });
    S.range('speed', SPEED);
    S.option('near', ['stream', 'drift', 'rush']);
    S.setRange('speed', 1.75);
    S.cycleOption('near');
    assert.deepEqual(JSON.parse(store.get('dtrh.xr.ranges.v1')), { speed: 1.75 });
    assert.deepEqual(JSON.parse(store.get('dtrh.xr.options.v1')), { near: 'drift' }, 'the options keep their own save');
    S.setRange('speed', 3, { save: false });
    assert.equal(S.rangeValue('speed'), 3);
    assert.deepEqual(JSON.parse(store.get('dtrh.xr.ranges.v1')), { speed: 1.75 }, 'save: false leaves the device alone');
    S._reset('', { reload: true });
    assert.equal(S.range('speed', SPEED), 1.75, 'the next page starts on the saved value');
    assert.equal(S.option('near', ['stream', 'drift', 'rush']), 'drift');
    S._reset('?opt=speed:1.5', { reload: true });
    assert.equal(S.range('speed', SPEED), 1.5, 'the URL beats the saved value');
    store.set('dtrh.xr.ranges.v1', '{ not json');
    S._reset('', { reload: true });
    assert.equal(S.range('speed', SPEED), 2, 'a broken save: the fallback');
  });
});
