/* An unlock's ctx.el list lets go of nodes that have left the page (T&C soak 2026-12-11). With the whole pile on, every
 * unlock kept up to 2048 removed nodes (feed tiles, the Wall's fades) alive until its list passed 2048, and Chromium's object
 * heap grew about 30 MB a minute from that alone. The list now sweeps once it has doubled since the last sweep, and a swept
 * node that is put back on the page still leaves with the unlock. */
import { test } from 'node:test';
import assert from 'node:assert/strict';
import * as E from '../sim/economy.js';
import { createEngine } from '../ui/engine.js';
import { createLife } from '../sim/save.js';

/* Just enough DOM for ctx.el: an element knows its parent, and is on the page while its parent chain reaches the page. */
function fakeDoc() {
  const make = (tag) => {
    const e = {
      tag, parent: null, kids: new Set(), dataset: {}, style: { cssText: '' },
      get isConnected() { return this === page || !!this.parent?.isConnected; },
      appendChild(c) { c.parent?.kids.delete(c); c.parent = this; this.kids.add(c); return c; },
      remove() { this.parent?.kids.delete(this); this.parent = null; },
    };
    return e;
  };
  const page = make('page');
  return { page, doc: { createElement: make } };
}

function engineWith(id) {
  const { page, doc } = fakeDoc();
  let ctx = null;
  const ui = { doc, buttonFor: () => ({}), layer: () => page };
  const g = createEngine({ run: E.createRun(), life: createLife(), ui, registry: { [id]: { mount(c) { ctx = c; return {}; } } } });
  assert.equal(g.mount(id), true);
  return { g, page, ctx: () => ctx, scope: () => g.scopes.get(id) };
}

test('ctx.el lets go of nodes that left the page long before 2048 of them pile up', () => {
  const k = engineWith('v_wall');
  const box = k.ctx().el('div', '', null, k.page);
  for (let i = 0; i < 3000; i++) k.ctx().el('div', '', null, box).remove();   // a wall tile's fade: made, shown, gone
  const held = k.scope().els.size;
  assert.ok(held <= 130, `the unlock still holds ${held} nodes, almost all of them off the page`);
  assert.ok(k.scope().els.has(box), 'what is still on the page stays listed');
});

test('a swept node that comes back to the page still leaves with the unlock', () => {
  const k = engineWith('v_wall');
  const box = k.ctx().el('div', '', null, k.page);
  const back = k.ctx().el('div', '', null, box);
  back.remove();
  for (let i = 0; i < 500; i++) k.ctx().el('div', '', null, box).remove();
  assert.equal(k.scope().els.has(back), false, 'the removed node was swept');
  box.appendChild(back);   // the unlock puts it back on the page
  const live = k.ctx().el('div', '', null, box);
  k.g.unmount('v_wall');
  assert.equal(box.isConnected, false);
  assert.equal(back.parent, null, 'the swept node is taken off the page with the rest');
  assert.equal(live.parent, null);
});
