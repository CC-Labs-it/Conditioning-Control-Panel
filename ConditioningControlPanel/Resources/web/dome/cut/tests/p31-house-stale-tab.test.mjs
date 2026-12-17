// Pass 31 (lane HOUSE): the stale tab trap (AGENTS.md "HEADSET TAB GOES STALE AT A DEPLOY"). The cut lanes load lazily
// (house/cutMode.js imports them on the first Session or Play); core/bridge.js is loaded at the house's boot. BLOCKED_LINE
// was added to core/bridge.js after 20247e7406, and stream/panels.js imported it by name, so a tab opened before a deploy
// would fail to load the whole stream lane (no picker, no video). The line is now read through the module namespace.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { COPY } from '../stream/panels.js';
import { BLOCKED_LINE } from '../../core/bridge.js';

const read = (rel) => readFileSync(new URL('../' + rel, import.meta.url), 'utf8');

test('the blocked line is the same words as before', () => {
  assert.equal(COPY.blocked, BLOCKED_LINE);
  assert.ok(COPY.needApp.length > 20);
});

test('stream/panels.js takes no named import from core/bridge.js (a namespace never fails on a missing export)', () => {
  const s = read('stream/panels.js');
  assert.ok(!/import\s*\{[^}]*\}\s*from\s*'\.\.\/\.\.\/core\/bridge\.js'/.test(s), 'a named import from core/bridge.js');
  assert.ok(/import \* as bridgeModule from '\.\.\/\.\.\/core\/bridge\.js';/.test(s));
  assert.ok(/blocked: bridgeModule\.BLOCKED_LINE \|\| NEED_APP,/.test(s), 'a stale bridge.js leaves the needApp words');
});
