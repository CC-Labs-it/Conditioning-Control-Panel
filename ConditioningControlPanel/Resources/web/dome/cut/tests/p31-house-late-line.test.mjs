// Pass 31 (lane HOUSE): the waiting card's late or failed line stays readable. Before this pass the line that says the
// run follows the live beat was replaced by the buffering line and the countdown in under a second.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { lineHoldLeft, LIVE_WAIT, WAIT_COPY } from '../stream/livelevel.js';

const read = (rel) => readFileSync(new URL('../' + rel, import.meta.url), 'utf8');

test('the late line is held LIVE_WAIT.lineHoldMs from when it showed, and never longer', () => {
  assert.ok(LIVE_WAIT.lineHoldMs >= 3000, 'long enough to read ' + WAIT_COPY.late.split(' ').length + ' words');
  assert.equal(lineHoldLeft(1000, 1000), LIVE_WAIT.lineHoldMs);
  assert.equal(lineHoldLeft(1000, 1000 + LIVE_WAIT.lineHoldMs - 250), 250);
  assert.equal(lineHoldLeft(1000, 1000 + LIVE_WAIT.lineHoldMs + 5), 0);
  assert.equal(lineHoldLeft(1000, 0), LIVE_WAIT.lineHoldMs, 'a clock that runs back never holds longer than the hold');
  assert.equal(lineHoldLeft(null, 1000), 0, 'no late line, no hold');
  assert.equal(lineHoldLeft(undefined, 1000), 0);
});

test('the stream lane keeps the late line through the buffering and holds the countdown until it was read', () => {
  const s = read('stream/index.js');
  assert.ok(/else \{ load\.set\(\{ heading: '', progress: 0 \}\); lineAt = performance\.now\(\); \}/.test(s), 'the late or failed line notes when it showed');
  assert.ok(/load\.set\(lineAt == null \? \{ title: S\.title, line: COPY\.buffering \} : \{ title: S\.title \}\);/.test(s), 'the buffering line does not replace it');
  const hold = s.indexOf('const holdMs = lineHoldLeft(lineAt, performance.now());');
  assert.ok(hold > 0);
  assert.ok(hold < s.indexOf("cut.setPhase('countdown');"), 'the hold comes before the countdown');
  assert.ok(/await new Promise\(\(r\) => setTimeout\(r, holdMs\)\); if \(run !== S\.run\) return; \}/.test(s), 'a run left during the hold never starts');
  // the line is set only on the late or failed path: a ready or missing level fetches at once as before
  assert.ok(/if \(w\.state === 'ready' \|\| w\.state === 'none'\) load\.set\(\{ heading: '', line: COPY\.fetching, progress: 0 \}\);/.test(s));
});
