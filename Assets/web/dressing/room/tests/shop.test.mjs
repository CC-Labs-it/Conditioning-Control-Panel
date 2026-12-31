// The room's shop (../shop.js) against a fake host that answers like the Prize Counter relay.
// Run: node --test Assets/web/dressing/room/tests/shop.test.mjs
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

globalThis.fetch = async (u) => ({ ok: true, json: async () => JSON.parse(readFileSync(fileURLToPath(u), 'utf8')) });
const { createShop } = await import('../shop.js');

const ROWS = [{ id: 'av3d.wear.zara-top', priceSp: 120 }, { id: 'av3d.wear.zara-bottom', priceSp: 120 }];
function fakeHost(server) {
  const listeners = [], sent = [];
  return {
    sent,
    addEventListener: (t, f) => listeners.push(f),
    postMessage: (m) => {
      sent.push(m);
      if (m.type !== 'request') return;
      const body = server(m.op, m.body);
      queueMicrotask(() => listeners.forEach((f) => f({ data: { type: 'reply', reqId: m.reqId, body } })));
    },
  };
}
const stateBody = (goal) => ({ ok: true, sp: 50, tier: 1, catalogVersion: 'v', week: 'w', prizes: { grants: [] },
  tabs: [{ id: 'av3d', shelves: [{ rows: ROWS.map((r) => ({ ...r, sale: 'on' })) }] }], ...(goal === undefined ? {} : { goal }) });

test('round 3 (SOD): Save for this puts her piece on the Prize Counter goal, the one list, and the room reads it back', async () => {
  let goal = 'fx.bubble.spiral';
  const host = fakeHost((op, body) => {
    if (op === 'shop-goal') { goal = body.itemId; return stateBody(goal); }
    return stateBody(goal);
  });
  const shop = createShop(host);
  await shop.ready;
  await shop.refresh();
  assert.equal(shop.savesFor, true);
  assert.equal(shop.goalId(), null);
  assert.equal(shop.goalElsewhere, true);         // the counter's own row: the button says it replaces that
  const r = await shop.saveFor('w:zara_top');
  assert.deepEqual(r, { ok: true });
  assert.deepEqual(host.sent.filter((m) => m.op === 'shop-goal').map((m) => m.body), [{ itemId: 'av3d.wear.zara-top' }]);
  assert.equal(goal, 'av3d.wear.zara-top');
  assert.equal(shop.goalId(), 'w:zara_top');
  assert.equal(shop.goalElsewhere, false);
  assert.deepEqual(await shop.saveFor('w:not_a_piece'), { ok: false, reason: 'unknown_item' });
});

test('a host with no saving-for list shows no button, and a refused goal keeps the old one', async () => {
  const shop = createShop(fakeHost((op) => (op === 'shop-goal' ? { ok: false, reason: 'unavailable' } : stateBody(undefined))));
  await shop.ready;
  await shop.refresh();
  assert.equal(shop.savesFor, false);
  const r = await shop.saveFor('w:zara_top');
  assert.equal(r.ok, false);
  assert.equal(r.reason, 'unavailable');
  assert.equal(shop.goalId(), null);
});
