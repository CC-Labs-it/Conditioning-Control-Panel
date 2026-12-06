// Hectic-run round (2026-11-30, handoff-1130/tc-beta-perf lane A): the tap pool (ui/unlocks/basics/fx.js) and the
// trail word sprites (ui/unlocks/basics/word-looks.js stampWord).
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { poolTake, poolGive, TAP_POOL } from '../ui/unlocks/basics/fx.js';
import { stampWord, paintWord } from '../ui/unlocks/basics/word-looks.js';

function layer() {
  const host = {
    kids: [],
    get lastElementChild() { return this.kids[this.kids.length - 1] || null; },
    appendChild(n) { if (n.parentNode) n.remove(); n.parentNode = host; host.kids.push(n); return n; },
  };
  return host;
}
function node(name) {
  const n = {
    name, hidden: false, parentNode: null,
    get previousElementSibling() { const k = n.parentNode?.kids; const i = k ? k.indexOf(n) : -1; return i > 0 ? k[i - 1] : null; },
    remove() { const k = n.parentNode?.kids; if (k) k.splice(k.indexOf(n), 1); n.parentNode = null; },
  };
  return n;
}

test('the tap pool is on by default everywhere', () => {
  assert.equal(TAP_POOL, true);
});

test('a pooled element is hidden when done and taken back, never a new one while one is idle', () => {
  const host = layer();
  let made = 0;
  const make = () => host.appendChild(node('p' + made++));
  const a = poolTake(host, make), b = poolTake(host, make);
  assert.equal(made, 2);
  poolGive(a);
  assert.equal(a.hidden, true);
  assert.equal(host.kids.length, 2, 'it stays in its layer');
  const c = poolTake(host, make);
  assert.equal(c, a);
  assert.equal(c.hidden, false);
  assert.equal(made, 2);
  poolGive(b); poolGive(c);
  poolTake(host, make); poolTake(host, make);
  assert.equal(made, 2);
});

test('an idle element behind something that arrived since is let go, so a reused one never draws under it', () => {
  const host = layer();
  let made = 0;
  const make = () => host.appendChild(node('p' + made++));
  const a = poolTake(host, make);
  poolGive(a);
  const card = host.appendChild(node('card'));
  const b = poolTake(host, make);
  assert.notEqual(b, a);
  assert.equal(a.parentNode, null, 'the stale idle one left the page');
  assert.deepEqual(host.kids.map((n) => n.name), ['card', 'p1']);
  assert.equal(host.lastElementChild, b);
  void card;
});

test('an element whose layer let it go is not kept', () => {
  const host = layer();
  const a = poolTake(host, () => host.appendChild(node('a')));
  a.remove();
  poolGive(a);
  const b = poolTake(host, () => host.appendChild(node('b')));
  assert.notEqual(b, a);
});

test('a trail word is stamped only in the Bold style and only on a real page; otherwise it is painted live', () => {
  const calls = { image: 0, text: 0 };
  const fake = { canvas: null, getTransform: () => ({ a: 2, b: 0 }), drawImage() { calls.image++; }, globalAlpha: 1 };
  const word = { text: 'SINK', size: 12, slot: 0, alpha: 1, colors: { a: '#f0f', b: '#0ff' }, style: 'bold', face: 'sans-serif' };
  assert.equal(stampWord(fake, word), false, 'no page: live');
  assert.equal(stampWord({ ...fake, canvas: { ownerDocument: {} } }, { ...word, style: 'flicker' }), false, 'a moving look: live');
  assert.equal(calls.image, 0);
  // the live painter still answers for every look
  const g = { save() {}, restore() {}, translate() {}, measureText: () => ({ width: 30 }), strokeText() { calls.text++; }, fillText() { calls.text++; } };
  paintWord(g, word);
  assert.equal(calls.text, 2);
});

test('a Bold word stamps its stroke cell and then its fill cell at the word alpha, from one sprite reused', () => {
  const made = [];
  const doc = {
    fonts: { check: () => true },
    createElement() {
      const sg = { setTransform() {}, measureText: () => ({ width: 40 }), strokeText() { sg.ops.push('stroke'); }, fillText() { sg.ops.push('fill'); }, ops: [] };
      const c = { width: 0, height: 0, getContext: () => sg, sg };
      made.push(c);
      return c;
    },
  };
  const draws = [];
  const g = { canvas: { ownerDocument: doc }, globalAlpha: 1, getTransform: () => ({ a: 2, b: 0 }), drawImage(img, sx, sy, sw, sh, dx, dy, dw, dh) { draws.push({ img, sx, alpha: this.globalAlpha, dw, dh, dx, dy }); } };
  const word = { text: 'DROP', size: 16, slot: 1, alpha: .4, colors: { a: '#f0f', b: '#0ff' }, style: 'bold', face: 'sans-serif' };
  assert.equal(stampWord(g, { ...word, x: 100, y: 50 }), true);
  assert.equal(made.length, 1);
  assert.deepEqual(made[0].sg.ops, ['stroke', 'fill']);
  assert.equal(draws.length, 2);
  assert.equal(draws[0].sx, 0);
  assert.ok(draws[1].sx > 0, 'fill cell second');
  assert.ok(draws.every((d) => d.alpha === .4));
  assert.equal(g.globalAlpha, 1, 'alpha put back');
  assert.ok(Math.abs(draws[0].dx + draws[0].dw / 2 - 100) < 1e-9 && Math.abs(draws[0].dy + draws[0].dh / 2 - 50) < 1e-9, 'centred on the word');
  stampWord(g, { ...word, grow: .7 });
  assert.equal(made.length, 1, 'the same sprite at a smaller grow');
  assert.ok(Math.abs(draws[2].dw - draws[0].dw * .7) < 1e-9);
});
