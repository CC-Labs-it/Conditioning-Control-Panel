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
