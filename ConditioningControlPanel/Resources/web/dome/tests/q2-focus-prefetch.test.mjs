import test from 'node:test';
import assert from 'node:assert/strict';

/* Lane quest2 (2026-12-12): artefacts in the Hypnodrome on a Quest 2. An emulated Quest 2 soak of Drift (the head
 * turning every few seconds) found the dome's textures climbing from 198 MB to 427 MB in 12 minutes, the stills
 * alone from 56 to 260 MB, 120 of them on 56 tiles. One cause: each time the gaze lands on a tile, setFocused()
 * prepares that tile's next and back swap at the sharp size (1024 px, uploaded ahead) and keeps them until a swap
 * takes them or the next page's prefetch clears the map, so every glance left two sharp stills behind. A swap only
 * ever acts on the watched tile (focus/index.js: the stick swaps model.focused), so the swaps prepared for a tile the
 * gaze has left are released when it moves on; looking back prepares them again, as the first glance did. */

const { createDealer } = await import('../feed/dealer.js');
const { STILL_MAX } = await import('../feed/media.js');

function rig(nTiles = 6) {
  const live = new Map();   // still id -> { want, freed }
  const loads = [];
  let seq = 0;
  const media = {
    hold() {}, drop() {}, pauseSoft() {}, stats: {},
    loadStill: async (item, want) => {
      const id = ++seq;
      const w = typeof want === 'number' ? want : 512;
      loads.push({ item: item.id, want: w });
      live.set(id, { item: item.id, want: w });
      return { tex: { up: 1, dispose() {} }, aspect: 1, w, h: w, maxDim: w, dispose() { live.delete(id); } };
    },
  };
  const tiles = {
    tiles: Array.from({ length: nTiles }, (_, k) => ({ cur: { az: k * 30, el: 0 } })),
    show: (i, t, a, o) => { if (o && o.onDone) o.onDone(); }, current: () => null, fading: () => false, replaceCurrent() {},
    patchOf: () => ({ wDeg: 40, hDeg: 46, pa: 40 / 46 }),
  };
  const cut = (id) => ({ asset: { id, domeKind: 'still', item: { id } }, surfaceKey: 's:' + id });
  // as the real feed: peek answers what a swap would deal now, and a swap moves the tile on to the following one
  const ver = new Map();
  const at = (i, d) => cut('swap-' + i + '-' + d + '-' + (ver.get(i) || 0));
  const dfeed = { turn: () => [], swap: (i, d) => { const c = at(i, d); ver.set(i, (ver.get(i) || 0) + 1); return c; }, peek: at };
  const dealer = createDealer({ media, dfeed, shell: null, dome: null, now: () => 0 });
  dealer.bind(tiles);
  const settle = async () => { for (let k = 0; k < 12; k++) await new Promise((r) => setTimeout(r, 0)); };
  const sharpOf = (pred) => [...live.values()].filter((s) => s.want >= STILL_MAX && pred(s.item)).length;
  return { dealer, live, loads, cut, settle, sharpOf, nTiles };
}

test('a glance leaves no sharp swaps behind: only the watched tile keeps its next and back ready', async () => {
  const r = rig(6);
  r.dealer.dealPage(Array.from({ length: r.nTiles }, (_, k) => r.cut('page-' + k)), 0, 0, { wave: false });
  await r.settle();
  for (let i = 0; i < r.nTiles; i++) { r.dealer.setFocused(i); await r.settle(); }
  const swaps = r.sharpOf((id) => id.startsWith('swap-'));
  assert.equal(swaps, 2, `sharp swaps held after the gaze crossed ${r.nTiles} tiles: ${swaps} (two per glance before the fix)`);
  assert.equal(r.sharpOf((id) => id === 'swap-5-next-0' || id === 'swap-5-back-0'), 2, 'the watched tile keeps both');
  r.dealer.dispose();
});

test('the watched tile still swaps to a picture already prepared, and a tile looked at again is prepared again', async () => {
  const r = rig(4);
  r.dealer.dealPage(Array.from({ length: r.nTiles }, (_, k) => r.cut('page-' + k)), 0, 0, { wave: false });
  await r.settle();
  r.dealer.setFocused(1);
  await r.settle();
  r.dealer.setFocused(2);
  await r.settle();
  r.dealer.setFocused(1);   // back to tile 1: its swaps are prepared again
  await r.settle();
  const before = r.loads.filter((l) => l.item === 'swap-1-next-0').length;
  assert.equal(before, 2, 'prepared on the first glance and again on the second');
  r.dealer.swap(1, 'next');
  await r.settle();
  assert.equal(r.loads.filter((l) => l.item === 'swap-1-next-0').length, before, 'the swap took the prepared picture, no new load');
  r.dealer.dispose();
  await r.settle();
  assert.equal(r.live.size, 0, 'everything is released when the dealer goes');
});
