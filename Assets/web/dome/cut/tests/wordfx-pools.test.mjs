// Lane WORDFX: the fixed pools (words/fx/pools.js): atlas rows keyed by word, records reused, nothing grows.
import test from 'node:test';
import assert from 'node:assert/strict';
import { createRowCache, createRing } from '../words/fx/pools.js';
import { readFileSync } from 'node:fs';

const here = (p) => new URL(p, import.meta.url);

test('a recurring word reuses its painted row', () => {
  const rows = createRowCache(3);
  const a = rows.acquire('SLEEP');
  assert.equal(a.fresh, true);
  rows.release(a.row);
  const b = rows.acquire('SLEEP');
  assert.equal(b.row, a.row);
  assert.equal(b.fresh, false, 'no second paint');
});

test('held rows are never taken; the row released longest ago goes first; a full cache refuses', () => {
  const rows = createRowCache(3);
  const a = rows.acquire('A'), b = rows.acquire('B'), c = rows.acquire('C');
  assert.equal(rows.used(), 3);
  assert.equal(rows.acquire('D').row, -1, 'every row is held');
  rows.release(b.row); rows.release(a.row);
  const d = rows.acquire('D');
  assert.equal(d.row, b.row, 'B was released first');
  assert.equal(d.fresh, true);
  assert.equal(rows.keyOf(d.row), 'D');
  const again = rows.acquire('B');
  assert.equal(again.row, a.row, 'B is painted again in the free row');
  assert.equal(again.fresh, true);
  assert.equal(rows.holds(c.row), 1);
});

test('a trace holds a row past its word', () => {
  const rows = createRowCache(2);
  const a = rows.acquire('DEEP');
  rows.hold(a.row);            // the trace
  rows.release(a.row);         // the word is gone
  assert.equal(rows.holds(a.row), 1);
  const b = rows.acquire('X');
  assert.notEqual(b.row, a.row);
  assert.equal(rows.acquire('Y').row, -1);
  rows.release(a.row);         // the trace is gone
  assert.equal(rows.acquire('Y').row, a.row);
  rows.release(99); rows.release(-1); rows.hold(99);   // out of range is ignored
});

test('the record ring is made once and hands out free items, then the oldest', () => {
  let made = 0;
  const ring = createRing(3, () => ({ n: made++ }));
  assert.equal(made, 3);
  const x = ring.take(), y = ring.take(), z = ring.take();
  assert.equal([x, y, z].every((t) => !t.wasBusy), true);
  assert.equal(ring.busy(), 3);
  const w = ring.take();
  assert.equal(w.wasBusy, true);
  assert.equal(w.item, x.item, 'the oldest is reused');
  ring.free(y.item);
  const v = ring.take();
  assert.equal(v.item, y.item);
  assert.equal(v.wasBusy, false);
  assert.equal(made, 3, 'nothing more was made');
});

test('the frame code makes nothing: no new, no literals inside begin, put and end', () => {
  const src = readFileSync(here('../words/draw.js'), 'utf8');
  const fn = (name) => {
    const i = src.indexOf('function ' + name + '(');
    assert.ok(i > 0, name);
    let depth = 0, j = src.indexOf('{', i);
    const s = j;
    for (; j < src.length; j++) { if (src[j] === '{') depth++; else if (src[j] === '}') { depth--; if (!depth) break; } }
    return src.slice(s, j);
  };
  for (const name of ['begin', 'put', 'end', 'emit', 'shed', 'drawTrace', 'compose']) {
    const body = fn(name);
    assert.ok(!/\bnew\s+[A-Z]/.test(body), name + ' builds no object');
    assert.ok(!/=\s*\[\s*[^\]\s]/.test(body), name + ' builds no array');
  }
  const sparks = readFileSync(here('../words/fx/sparks.js'), 'utf8');
  const step = sparks.slice(sparks.indexOf('function step('), sparks.indexOf('function begin('));
  assert.ok(!/\bnew\s/.test(step), 'the particle step allocates nothing');
});
