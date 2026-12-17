// Lane GIFDOORS (owner go 2026-12-11): feed/media.js's picker takes a list of kinds (the cards ask for stills and GIFs)
// and leaves out the ids it is told to avoid (no picture on two cards in the air while another is to be had). The real
// media over a stand-in kit answer: a library like the owner's (one still, seven GIFs, three videos), Scrolller off.
import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

const here = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.resolve(here, '..', '..');
registerHooks({
  resolve(spec, ctx, next) {
    if (spec.startsWith('/dtrh/')) return { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true };
    return next(spec, ctx);
  },
});

const { createMedia } = await import('../feed/media.js');
const { createDome } = await import('../core/state.js');
const { resetDomeHost } = await import('../core/webhost.js');
const { fakeStorage } = await import('./c-fakes.mjs');
const THREE = await import('../../dtrh/vendor/three/three.module.min.js');

const images = [{ name: 's0.webp', url: 'https://ccp.assets/images/s0.webp' },
  ...Array.from({ length: 7 }, (_, i) => ({ name: `g${i}.gif`, url: `https://ccp.assets/images/g${i}.gif` }))];
const videos = Array.from({ length: 3 }, (_, i) => ({ name: `v${i}.mp4`, url: `https://ccp.assets/videos/v${i}.mp4` }));
globalThis.window = {};
resetDomeHost();
globalThis.fetch = async (url) => {
  if (url === '/__media/manifest.json') {
    return { ok: true, json: async () => ({ images, videos, web: { source: 'local', consent: false, offline: false,
      scrolllerState: { wanted: false, switchOn: false, reason: 'the app media source is local only' } } }) };
  }
  return { ok: true, json: async () => ({ images: [], videos: [], seq: 1, state: { live: false, switchOn: false, asked: ['hypno'] } }) };
};

test('pick takes a list of kinds and leaves out what it is told to avoid; nothing left is an empty answer', async () => {
  const media = createMedia({ THREE, renderer: {}, search: '?niches=hypno', dome: createDome(), storage: fakeStorage() });
  await media.load();
  assert.equal(media.items.length, 11);
  const kinds = new Set();
  for (let k = 0; k < 60; k++) for (const it of await media.pick({ kind: ['still', 'gif'] })) { kinds.add(it.kind); media.release(it.id); }
  assert.deepEqual([...kinds].sort(), ['gif', 'still'], 'stills and GIFs, never a video');
  const all = media.items.filter((it) => it.kind !== 'video').map((it) => it.id);
  const avoid = new Set(all.slice(0, 7));
  for (let k = 0; k < 20; k++) {
    const [it] = await media.pick({ kind: ['still', 'gif'], avoid });
    assert.equal(it.id, all[7], 'the one picture not avoided');
    media.release(it.id);
  }
  assert.deepEqual(await media.pick({ kind: ['still', 'gif'], avoid: new Set(all) }), [], 'all avoided: nothing');
  const [one] = await media.pick({ kind: 'still' });
  assert.equal(one.kind, 'still', 'a single kind as before');
  media.release(one.id);
  media.dispose();
});
