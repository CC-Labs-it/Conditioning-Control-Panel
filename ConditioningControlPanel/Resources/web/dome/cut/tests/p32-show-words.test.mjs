// node --test dome/cut/tests/p32-show-words.test.mjs   pass 32 (lane SHOW): "PERFECT", "Chain", "Pierce", "Stream" and
// "Laser" are lowercase everywhere a player reads them (the hit point, the hand label, the board row, the cards, the
// prompts), and the glyph atlas keyed by those tokens still draws every one of them.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { TOKENS } from '../play/text.js';
import { BUFF_NAMES } from '../play/buff.js';
import { TEACH_LINES } from '../play/teach.js';
import { RUSH } from '../core/contract.js';
import { powerRow } from '../hud/board.js';

class Ctx2D {
  constructor() { this.font = ''; }
  measureText(s) { return { width: String(s).length * 40 }; }
}
for (const m of ['clearRect', 'fillRect', 'fillText', 'strokeText', 'drawImage', 'save', 'restore', 'beginPath', 'closePath', 'moveTo', 'lineTo', 'arc', 'arcTo', 'fill', 'stroke', 'clip']) Ctx2D.prototype[m] = function () {};
class FakeCanvas { constructor(w = 1, h = 1) { this.width = w; this.height = h; } getContext() { return new Ctx2D(); } }
globalThis.OffscreenCanvas = FakeCanvas;
const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const { createText } = await import('../play/text.js');

const here = path.dirname(fileURLToPath(import.meta.url));
const OLD = ['PERFECT', 'Chain', 'Pierce', 'Stream', 'Laser'];

test('the tokens and the hand labels are lowercase, and every buff name is a token', () => {
  for (const w of OLD) assert.ok(!TOKENS.includes(w), w);
  for (const w of ['perfect', 'chain', 'pierce', 'stream', 'laser']) assert.ok(TOKENS.includes(w), w);
  assert.deepEqual(Object.values(BUFF_NAMES), ['chain', 'pierce', 'stream', 'laser']);
  for (const k of [...RUSH.buffs, 'laser']) assert.ok(TOKENS.includes(BUFF_NAMES[k]), k);
});

test('the glyph atlas keyed by the tokens still draws each of them, and the prompts\' words still have their cells', () => {
  const t = createText({ THREE });
  for (const w of ['perfect', 'chain', 'pierce', 'stream', 'laser']) {
    const c = t.cells[w];
    assert.ok(c && c.du > 0 && c.dv > 0 && c.adv > 0, w);
  }
  for (const line of Object.values(TEACH_LINES).flat()) for (const w of line.split(' ')) assert.ok(t.cells[w], 'prompt word ' + w);
  t.begin(new THREE.Vector3());
  t.line(['perfect'], 1, 0, 0, -1, 1, 0, 0, 0.1, 1, 1, 1, 1);
  t.line([BUFF_NAMES.pierce], 1, 0, 0, -1, 1, 0, 0, 0.1, 1, 1, 1, 1);
  assert.equal(t.end(), 2, 'both words drawn');
  t.dispose();
});

test('the hit point says "perfect" and the board row names the buff in lowercase', () => {
  const src = readFileSync(path.join(here, '..', 'play', 'index.js'), 'utf8');
  assert.ok(src.includes("const PERFECT = ['perfect'];"));
  assert.ok(!src.includes("['PERFECT']"));
  for (const k of RUSH.buffs) {
    const row = powerRow({ buff: { on: true, kind: k, since: 1, left: 0.5 } }, 2);
    assert.equal(row.name, k);
    assert.equal(row.name, row.name.toLowerCase());
  }
  assert.equal(powerRow({ laser: { on: true, since: 1, until: 3 } }, 2).name, 'laser');
});
