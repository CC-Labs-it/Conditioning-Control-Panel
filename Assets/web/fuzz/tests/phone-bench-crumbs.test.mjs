// The phone bench's breadcrumb trail and its crash presets (crash lane, 2026-11-29): a tab iOS kills prints its last
// five seconds under "TAB DIED", as plain text the owner pastes into chat.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { crumbText, pushTrail, diedLines, probeLine, TRAIL_KEEP, TRAIL_PRINT } from '../dev/phone-bench/crumbs.js';
import { RUNS, CRASH_SPLITS } from '../dev/phone-bench/presets.js';

const sample = (over = {}) => ({ t: 50, ev: 'tr_head>prop', open: 'mini_slots', cards: 0, cv: '3/20', mpx: 0.87, mpxAll: 3.05, bigMpx: 0.84,
  anims: 36, vids: 1, nodes: 1514, gap: 96, ro: 37, roTop: 'tr_head:div.dk-b*37', zw: 74, zc: 37, zcTop: 'tr_head:div.dk-b*37', zoom: [0, 1], err: '', ...over });

test('one reading is one plain line with every fact the brief asks for', () => {
  const l = crumbText(sample({ err: 'ResizeObserver loop completed' }), 23);
  assert.ok(!l.includes('\n'));
  for (const bit of ['+23s', 'ev tr_head>prop', 'open mini_slots', 'cards 0', 'canvas 3/20 0.87Mpx', 'anims 36', 'video 1', 'dom 1514', 'gap 96ms',
    'ro 37 (tr_head:div.dk-b*37)', 'zoom 37/74', 'err ResizeObserver loop completed']) assert.ok(l.includes(bit), bit);
  assert.equal(crumbText(null, 4), '+4s no probe');
});

test('the trail keeps the last eight and a dead run prints the last five, oldest first', () => {
  let trail = [];
  for (let i = 0; i < 12; i++) trail = pushTrail(trail, 'line ' + i);
  assert.equal(TRAIL_KEEP, 8); assert.equal(TRAIL_PRINT, 5);
  assert.deepEqual(trail, ['line 4', 'line 5', 'line 6', 'line 7', 'line 8', 'line 9', 'line 10', 'line 11']);
  assert.deepEqual(diedLines(trail), ['  last: line 7', '  last: line 8', '  last: line 9', '  last: line 10', '  last: line 11']);
  assert.deepEqual(diedLines(undefined), []);
});

test('a live run gets one probe line', () => {
  const l = probeLine([sample(), sample({ ro: 120, zc: 3, gap: 400, err: 'x' })]);
  assert.equal(l, ' probe ro max 120/s total 157 | zoom changes max 37/s total 40 | longest gap 400ms | err x');
  assert.equal(probeLine([]), '');
});

test('the bench keeps the trail through its heartbeat and prints it under TAB DIED', () => {
  const s = readFileSync(new URL('../dev/phone-bench/bench.js', import.meta.url), 'utf8');
  assert.ok(s.includes('trail: live.trail || [], soak: live.soak || []'));
  assert.ok(s.includes('...diedLines(r.trail)'));
  assert.ok(s.includes('trail: c.trail || []'));
  assert.ok(s.includes('gw.__tcProbe?.sample?.()'));
  const host = readFileSync(new URL('../dev/phone-bench/game-host.js', import.meta.url), 'utf8');
  assert.ok(host.includes('if (framed || window.__tcProbeForce)'));
});

test('run R has its crash splits beside it, each one switch, all on the phone cockpit', () => {
  const ids = RUNS.map((r) => r.id);
  assert.deepEqual(ids.slice(0, 7), ['R', 'Rg', 'Ra', 'Rf', 'Rt', 'Rz', 'Rs']);
  for (const x of CRASH_SPLITS) {
    const run = RUNS.find((r) => r.id === x.id);
    assert.equal(run.real, true); assert.equal(run.edition, 'small'); assert.equal(run.seconds, 120);
    assert.equal(run.qs['phone-shell'], 1);
    for (const k of Object.keys(x.qs)) assert.ok(k.startsWith('heat-ck'), k);
    assert.ok(!/[!–—]/.test(run.label), run.label);
  }
});
