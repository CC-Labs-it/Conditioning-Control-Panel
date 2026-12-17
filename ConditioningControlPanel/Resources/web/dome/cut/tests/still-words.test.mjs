// Pass 20, lane STILL: the words lane in a Stillness (contract ROUND 12). A word flies on the field's clock, and a word
// the play lane marked is held: it stays listed and never melts nor leaves until its mark pops; then it goes on as before.
import test from 'node:test';
import assert from 'node:assert/strict';
import { createCut } from '../core/contract.js';
import { mount } from '../words/index.js';
import { meltAt } from '../words/cursor.js';

const DT = 1 / 60;
const listed = (cut, id) => { const L = cut.live.words; for (let i = 0; i < L.n; i++) if (L.list[i].id === id && L.list[i].hw > 0) return L.list[i]; return null; };

test('a marked word is held listed past its melt until its pop, and melts only after', async () => {
  const cut = createCut();
  cut.flowDev({ charge: true });
  const h = await mount({ cut, dome: { preset: { id: 'trance', words: ['RELAX', 'DEEPER', 'OBEY', 'SINK'] } }, params: null });
  h.frame(DT);
  cut.setPhase('play');
  const w = cut.words.find((x) => !x.card);
  assert.ok(w, 'a lone word is planned');
  const passes = [], pops = [];
  cut.on('wordpass', (e) => passes.push({ id: e.id, t: cut.time(), afterPop: pops.length > 0 }));
  cut.on('markpop', (e) => pops.push({ id: e.id, t: cut.time() }));
  const step = () => { cut.tick(DT); h.frame(DT); };
  // close to its melt, on the field's clock
  for (let i = 0; i < 60 * 400 && cut.fieldTime() < meltAt(w) - 0.3; i++) step();
  assert.ok(listed(cut, w.id), 'listed before its melt');
  assert.ok(cut.stillStart('right'));
  assert.ok(cut.mark({ type: 'word', id: w.id, hand: 'right', point: { x: 0, y: 0, z: -2 } }));
  let gaps = 0;
  for (let i = 0; i < 60 * 12 && !pops.length; i++) { step(); if (!listed(cut, w.id)) gaps++; }
  assert.equal(pops.length, 1, 'its mark popped');
  assert.ok(cut.time() > meltAt(w), 'the song went past its melt meanwhile');
  assert.equal(gaps, 0, 'listed in every frame of its hold');
  assert.equal(passes.filter((p) => p.id === w.id && !p.afterPop).length, 0, "no melt while marked");
  // nobody broke it (no play lane here): it goes on and melts
  for (let i = 0; i < 60 * 6; i++) step();
  assert.equal(passes.filter((p) => p.id === w.id).length, 1, 'it melts after its pop');
  h.dispose();
});

test('the words fly on the field\'s clock: at rest it is the song\'s, in a hold it falls behind', async () => {
  const cut = createCut();
  cut.flowDev({ charge: true });
  const h = await mount({ cut, dome: { preset: { id: 'trance', words: ['RELAX', 'DEEPER'] } }, params: null });
  h.frame(DT);
  cut.setPhase('play');
  const flown = [];
  cut.on('wordfly', (e) => flown.push({ id: e.id, t: cut.time(), f: cut.fieldTime() }));
  for (let i = 0; i < 60 * 3; i++) { cut.tick(DT); h.frame(DT); }
  assert.ok(cut.stillStart('right'));
  for (let i = 0; i < 60 * 60 && flown.length < 4; i++) { cut.tick(DT); h.frame(DT); }
  assert.ok(flown.length >= 2, 'words flew');
  for (const f of flown) {
    const w = cut.words.find((x) => x.id === f.id);
    assert.ok(f.f >= w.flyAt - 1e-9 && f.f - w.flyAt < 0.05, 'lifted off on the field\'s clock: ' + (f.f - w.flyAt).toFixed(3));
  }
  h.dispose();
});
