// Feedback round 1, item 3 of the T&C phone beta (2026-12-01, owner: "on press only the main button animates on phone"):
// on the phone cockpit a press moves the main button alone. The bouncing copies keep the face they cloned, the Pressed
// flinch keeps its rim but no longer dips the world, and the spiral and tunnel backgrounds take no kick per press. The
// desktop keeps every one of those reactions.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { pressStill } from '../ui/cockpit-rules.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');
const page = (...cls) => ({ body: { classList: { contains: (c) => cls.includes(c) } } });

test('the gate is the phone cockpit and nothing else', () => {
  assert.equal(pressStill(page('phone-cockpit')), true);
  assert.equal(pressStill(page()), false, 'the desktop and the standalone');
  assert.equal(pressStill(page('phone-shell')), false);
  assert.equal(pressStill(null), false);
  assert.equal(pressStill({}), false);
});

test('every press reaction that moved something else asks the gate', () => {
  assert.match(src('../ui/bouncing-art.js'), /if \(kept && pressStill\(button\.ownerDocument\)\) \{ if \(!still\) for \(const \[a, b, what\] of pairs\) if \(what === 'rot'/);
  const fate = src('../ui/unlocks/fate/button.js');
  assert.match(fate, /if \(!still\) ctx\.anim\(ctx\.world,/, 'the world dip waits on the gate');
  assert.match(fate, /flinch\(1, pressStill\(ctx\.world\?\.ownerDocument\)\)/);
  assert.match(src('../ui/unlocks/routes/eyes.js'), /if \(!pressStill\(ctx\.world\?\.ownerDocument\)\) sp\.kick =/);
  assert.match(src('../ui/unlocks/routes/ears.js'), /if \(!pressStill\(ctx\.world\?\.ownerDocument\)\) sp\.kick =/);
  assert.match(src('../ui/unlocks/basics/trunk.js'), /if \(auto \|\| still\(\) \|\| !gl \|\| pressStill\(docOf\(ctx\)\)\) return;/);
});

test('the edited modules still load', async () => {
  for (const p of ['../ui/bouncing-art.js', '../ui/unlocks/fate/button.js', '../ui/unlocks/routes/eyes.js', '../ui/unlocks/routes/ears.js', '../ui/unlocks/basics/trunk.js']) {
    await assert.doesNotReject(import(p), p);
  }
});
