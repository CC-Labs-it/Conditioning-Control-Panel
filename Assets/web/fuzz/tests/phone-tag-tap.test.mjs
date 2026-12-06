// The phone cockpit's tag tap (toybox lane, 2026-11-30, handoff-1130/tc-phone-beta/toybox). The owner on the beta: "i went
// to click the toy box icon, had the red icon next to the bubble, tho nothing happened (no toy box opened)". Seen in
// WebKit: with the Dispenser or Mini Slots open on the glass, a tap on the red Toy Box tag reached the tag, and the open
// queue put the Toy Box first in line and opened nothing; its 9.5 s window is shorter than one untouched toy's 8 s plus
// the breath, so it closed in the line. A tap now opens the tapped toy at once, over whatever stands on the glass.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createOpenQueue, FOLD_MS, OPEN_BREATH_MS, TAG_ORDER } from '../ui/cockpit-rules.js';
import { BOX_WINDOW } from '../ui/unlocks/arcade/toy-box-model.js';

test('a tap on any tag in TAG_ORDER opens it at once while another one stands open', () => {
  for (const tapped of TAG_ORDER) {
    const q = createOpenQueue();
    for (const id of TAG_ORDER) q.ready(id);
    const first = q.step(0).opened;
    assert.ok(first, 'auto mode opened the first in line');
    if (first === tapped) continue;
    assert.equal(q.request(tapped, 100), true, tapped + ' opens on the tap');
    assert.equal(q.open, tapped);
    assert.ok(!q.line.includes(tapped), 'and is out of the line');
  }
});

test('the Toy Box tapped while the Dispenser is open opens inside its window, not after it', () => {
  const q = createOpenQueue();
  q.ready('dispenser'); q.step(0);
  q.ready('toy_box');
  assert.equal(q.request('toy_box', 500), true);
  assert.equal(q.open, 'toy_box');
  // the old rule waited for the Dispenser to fold untouched and a breath: past the box's whole window
  assert.ok(FOLD_MS + OPEN_BREATH_MS > BOX_WINDOW * 1000 - 1500, 'the line was too slow for the box');
});

test('a tap during the breath after a fold opens at once, and the folded toy waits its turn behind it', () => {
  const q = createOpenQueue();
  q.ready('wheel'); q.step(0);
  q.close('wheel', 1000);
  q.ready('boxes');
  assert.equal(q.request('mini_slots', 1100), true, 'no breath for a tap');
  q.ready('wheel');
  assert.deepEqual(q.line, ['boxes', 'wheel']);
  assert.equal(q.step(1100 + FOLD_MS).closed, 'mini_slots', 'an untouched tapped toy still folds');
});

test('the page opens the tapped toy, folds the one on the glass and puts a ready folded one back in line', () => {
  const src = readFileSync(new URL('../ui/cockpit.js', import.meta.url), 'utf8');
  const body = /function tapTag\(s\) \{([\s\S]*?)\n  \}/.exec(src)?.[1] || '';
  assert.match(body, /if \(!queue\.request\(idOf\(s\), now\(\)\)\) return;\s*openToy\(s\);/, 'a tap that the queue takes always opens');
  assert.match(body, /prev\.ckKind === 'timed'[\s\S]*queue\.ready\(idOf\(prev\)/, 'the folded ready toy rejoins the line');
  assert.match(src, /function openToy\(s\) \{\s*if \(openS && openS !== s\) closeOpen\(openS\);/, 'opening folds whatever stood on the glass');
  // the tag's own release opens it (a finger tap brings no click on a surface the dock moves)
  assert.match(src, /t\.addEventListener\('pointerup', \(ev\) => \{[\s\S]*?tapTag\(s\);/);
});
