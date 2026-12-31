/* The recap's leave confirm (owner 2026-12-01): Renew and New run ask first; Yes goes on, Not yet cancels. */
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { RECAP_SURE, createSure } from '../ui/recap/sure.js';

test('the copy is the approved one', () => {
  assert.deepEqual({ ...RECAP_SURE }, { ask: "You can't come back to this card. Sure?", yes: 'Yes, go on', no: 'Not yet' });
});

test('the first press asks, Yes, go on proceeds, Not yet cancels', () => {
  const s = createSure();
  let went = 0;
  const go = () => { went += 1; };
  assert.equal(s.press(go), false);
  assert.equal(went, 0, 'the first press only asks');
  assert.equal(s.pending, go);
  s.no();
  assert.equal(s.pending, null);
  assert.equal(s.yes(), false, 'nothing waits after Not yet');
  assert.equal(went, 0);
  s.press(go);
  assert.equal(s.yes(), true);
  assert.equal(went, 1);
  assert.equal(s.yes(), false, 'one Yes, one go');
  assert.equal(went, 1);
});

test('the recap wires Renew and New run through the confirm, and shows Next run last', () => {
  const src = readFileSync(new URL('../ui/recap/recap.js', import.meta.url), 'utf8');
  assert.match(src, /renew\.addEventListener\('click', \(\) => \{ if \(hooks\.renew\) askSure\(doRenew\); \}\);/);
  assert.match(src, /newRun\.addEventListener\('click', \(\) => askSure\(doNewRun\)\);/);
  const intro = readFileSync(new URL('../ui/recap/intro.js', import.meta.url), 'utf8');
  assert.match(intro, /\.sort\(last\);\r?\n/);
  const css = readFileSync(new URL('../ui/recap/recap.css', import.meta.url), 'utf8');
  assert.match(css, /#cards \.rr \.rr-poster \{ order: 4;[^}]*\}\s*#cards \.rr \.rr-next \{ order: 5; \}/);
});
