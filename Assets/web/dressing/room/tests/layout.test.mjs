// Where the dressing room's parts sit (../index.html). Run: node --test Assets/web/dressing/room/tests/layout.test.mjs
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const html = readFileSync(new URL('../index.html', import.meta.url), 'utf8');
const span = (id) => { const at = html.indexOf(`id="${id}"`); assert.ok(at > 0, id + ' is on the page'); return at; };
const sectionEnd = (id) => html.indexOf('</section>', span(id));

test('round 3 (Mort): the saved outfit slots sit in the header, between the title and the gap', () => {
  const head = html.indexOf('<header class="s-head">'), headEnd = html.indexOf('</header>', head), slots = span('slots');
  assert.ok(slots > head && slots < headEnd);
  assert.ok(slots > html.indexOf('class="s-title"') && slots < html.indexOf('class="s-gap"', head));
});

test('bug 23: the trying-on card is never on the stage, so it cannot cover her shoes', () => {
  const stage = span('stage'), stageEnd = sectionEnd('stage'), bar = span('buybar');
  assert.ok(!(bar > stage && bar < stageEnd), 'the buy bar is outside the stage section');
  assert.ok(bar < span('rack'), 'the buy bar sits over the rack');
});
