// Where the dressing room's parts sit (../index.html). Run: node --test Assets/web/dressing/room/tests/layout.test.mjs
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const html = readFileSync(new URL('../index.html', import.meta.url), 'utf8');
const span = (id) => { const at = html.indexOf(`id="${id}"`); assert.ok(at > 0, id + ' is on the page'); return at; };
const sectionEnd = (id) => html.indexOf('</section>', span(id));

test('avfix-1215 (owner pick B): the On her column sits between her stage and the rack, its list first, then the trying-on box, the saved outfits, Undo and Surprise', () => {
  const head = html.indexOf('<header class="s-head">'), headEnd = html.indexOf('</header>', head);
  const onher = span('onher'), onherEnd = html.indexOf('</aside>', onher);
  assert.ok(!(span('slots') > head && span('slots') < headEnd), 'the saved outfits left the header');
  assert.ok(sectionEnd('stage') < onher && onherEnd < span('rack'), 'stage, On her, rack');
  const order = ['wl', 'buybar', 'slots', 'undo', 'dice'].map(span);
  for (let i = 0; i < order.length; i++) assert.ok(order[i] > onher && order[i] < onherEnd && (i === 0 || order[i] > order[i - 1]), 'in the column, in order');
});

test('avfix-1215 (owner pick B): the camera with Turn and Photo is one bar on the stage, her moves another, named Moves', () => {
  const stage = span('stage'), stageEnd = sectionEnd('stage');
  for (const id of ['camrow', 'actcol']) assert.ok(span(id) > stage && span(id) < stageEnd, id + ' is on the stage');
  assert.match(html, /id="actcol"[^>]*><span class="tagline" aria-hidden="true">Moves<\/span>/);
});

test('bug 23: the trying-on card is never on the stage, so it cannot cover her shoes', () => {
  const stage = span('stage'), stageEnd = sectionEnd('stage'), bar = span('buybar');
  assert.ok(!(bar > stage && bar < stageEnd), 'the buy bar is outside the stage section');
  assert.ok(bar < span('rack'), 'the buy bar sits over the rack');
});
