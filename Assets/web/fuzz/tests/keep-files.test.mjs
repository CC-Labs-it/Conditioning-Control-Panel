/* Keep them on this device (T&C 1.0.1, ui/keep-files.js): picked files kept as blobs in IndexedDB on the page's own
 * origin, restored when the pictures card opens, wiped by Forget or by unticking, never uploaded, capped, and never for a
 * host that keeps a folder or hands over its library. A tiny in-memory IndexedDB stands in for the browser's. */
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createKeep, planKeep, KEEP_FLAG, KEEP_CAP_BYTES } from '../ui/keep-files.js';
import { createPictures } from '../ui/pictures.js';
import { pictureRow } from '../ui/picture-card.js';
import { PICTURE_CARD as C } from '../data/content/terms.js';

const read = (name) => readFileSync(new URL('../' + name, import.meta.url), 'utf8');

/* ---- a small IndexedDB: open, one object store with a keyPath, put / getAll / clear, a quota in bytes ---- */
function fakeIdb({ quota = Infinity } = {}) {
  const stores = new Map();
  const later = (fn) => setTimeout(fn, 0);
  const used = () => [...stores.values()].reduce((s, m) => s + [...m.values()].reduce((a, r) => a + (r.size || 0), 0), 0);
  const db = {
    objectStoreNames: { contains: (n) => stores.has(n) },
    createObjectStore(name, { keyPath }) { stores.set(name, new Map()); stores.get(name).keyPath = keyPath; },
    transaction(name) {
      const map = stores.get(name), tx = { oncomplete: null, onerror: null, onabort: null, error: null };
      let failed = false;
      const request = (fn) => { const r = { onsuccess: null, onerror: null }; later(() => { try { r.result = fn(); r.onsuccess?.(); } catch (e) { r.error = e; r.onerror?.(); } }); return r; };
      tx.objectStore = () => ({
        put(rec) { if (used() + (rec.size || 0) > quota) { failed = true; tx.error = new Error('QuotaExceededError'); return request(() => null); } map.set(rec[map.keyPath], rec); return request(() => rec[map.keyPath]); },
        getAll() { return request(() => [...map.values()]); },
        clear() { map.clear(); return request(() => undefined); },
      });
      later(() => later(() => (failed ? tx.onabort?.() : tx.oncomplete?.())));
      return tx;
    },
  };
  return {
    stores,
    open() { const r = { onupgradeneeded: null, onsuccess: null, onerror: null, result: db }; later(() => { r.onupgradeneeded?.(); r.onsuccess?.(); }); return r; },
  };
}
function memStorage() { const m = new Map(); return { getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => m.set(k, String(v)), removeItem: (k) => m.delete(k) }; }
const file = (name, bytes, type = 'image/jpeg') => new File([new Uint8Array(bytes)], name, { type, lastModified: 1700000000000 });

test('planKeep keeps pick order inside the room, passes over a file too big, and never takes a url row', () => {
  const a = file('a.jpg', 40), b = file('b.jpg', 100), c = file('c.gif', 30, 'image/gif');
  const plan = planKeep([a, b, c, { url: 'https://images.scrolller.com/x.jpg', size: 1 }], 80);
  assert.deepEqual(plan.keep.map((f) => f.name), ['a.jpg', 'c.gif']);
  assert.equal(plan.left, 1, 'the url row is not counted: it was never a file of the player');
  assert.equal(plan.bytes, 70);
});

test('nothing is kept until the player ticks, and a reload brings the pick back as files', async () => {
  const idb = fakeIdb(), storage = memStorage();
  const keep = createKeep({ idb, storage, estimate: async () => ({ quota: 1e9, usage: 0 }) });
  assert.equal(keep.on, false);
  assert.deepEqual(await keep.save([file('a.jpg', 10)]), { kept: 0, total: 1, files: [] }, 'off: nothing goes in');
  await keep.setOn(true);
  assert.equal(storage.getItem(KEEP_FLAG), '1');
  const got = await keep.save([file('a.jpg', 10), file('b.mp4', 20, 'video/mp4'), file('notes.txt', 5, 'text/plain')]);
  assert.equal(got.kept, 2);
  assert.equal(got.total, 2, 'only pictures, gifs and videos count');
  /* The page reloads: a new keep on the same origin's store. */
  const again = createKeep({ idb, storage, estimate: async () => ({ quota: 1e9, usage: 0 }) });
  const files = await again.load();
  assert.deepEqual(files.map((f) => [f.name, f.type, f.size, f.lastModified]), [['a.jpg', 'image/jpeg', 10, 1700000000000], ['b.mp4', 'video/mp4', 20, 1700000000000]]);
  assert.ok(files.every((f) => f instanceof File));
  const p = createPictures({ source: 'none' });
  assert.equal(p.replaceOwn(files), 2);
  p.setSource('own');
  p.markOwnKept(true);
  assert.equal(pictureRow(p), C.rowKept.replace('{n}', 2));
});

test('a new pick replaces what was kept; Forget wipes it; unticking forgets too', async () => {
  const idb = fakeIdb(), storage = memStorage();
  const keep = createKeep({ idb, storage, estimate: async () => null });
  await keep.setOn(true);
  await keep.save([file('a.jpg', 10), file('b.jpg', 10)]);
  await keep.save([file('c.jpg', 10)]);
  assert.deepEqual((await keep.load()).map((f) => f.name), ['c.jpg']);
  await keep.add([file('d.gif', 10, 'image/gif')]);
  assert.deepEqual((await keep.load()).map((f) => f.name), ['c.jpg', 'd.gif'], 'a screen\'s Add joins what is kept');
  await keep.forget();
  assert.deepEqual(await keep.load(), []);
  assert.equal(keep.on, true, 'Forget leaves the box ticked: the next pick is kept');
  await keep.save([file('e.jpg', 10)]);
  await keep.setOn(false);
  assert.equal(storage.getItem(KEEP_FLAG), null);
  assert.equal(idb.stores.get('files').size, 0, 'unticked: nothing stays on the device');
  assert.deepEqual(await keep.load(), []);
});

test('the cap and the browser\'s room are kept, and the count of what did not fit comes back', async () => {
  const storage = memStorage();
  const capped = createKeep({ idb: fakeIdb(), storage, estimate: async () => null, cap: 25 });
  await capped.setOn(true);
  const got = await capped.save([file('a.jpg', 10), file('b.jpg', 10), file('c.jpg', 10)]);
  assert.equal(got.kept, 2);
  assert.equal(got.total, 3);
  assert.match(C.keptSome.replace('{k}', got.kept).replace('{n}', got.total), /^Kept 2 of 3\. /);
  /* The browser's own reading of its room beats the cap. */
  const roomy = createKeep({ idb: fakeIdb(), storage, estimate: async () => ({ quota: 50, usage: 30 }) });
  assert.equal((await roomy.save([file('a.jpg', 10), file('b.jpg', 10)])).kept, 1, '(50 - 30) x 0.8 = 16 bytes of room');
  /* A browser that refuses mid-way (quota) keeps what went in before it. */
  const tight = createKeep({ idb: fakeIdb({ quota: 15 }), storage, estimate: async () => null });
  const part = await tight.save([file('a.jpg', 10), file('b.jpg', 10)]);
  assert.equal(part.kept, 1);
  assert.deepEqual((await tight.load()).map((f) => f.name), ['a.jpg']);
  assert.ok(KEEP_CAP_BYTES <= 300 * 1024 * 1024);
});

test('nothing in the keep is ever sent anywhere, and Scrolller rows can never reach it', () => {
  const src = read('ui/keep-files.js');
  assert.ok(!/fetch\(|XMLHttpRequest|sendBeacon|postMessage|WebSocket|scrolller\.com/i.test(src.replace(/\/\*[\s\S]*?\*\//g, '')));
  assert.ok(src.includes('instanceof Blob'), 'only File and Blob objects go in');
  /* The only callers: the card's own pick and a screen's own Add (main.js), never the Scrolller feed. */
  const main = read('main.js');
  assert.ok(!/scrolller[^\n]*keep|keep[^\n]*scrolller/i.test(main.split('\n').filter((l) => /keep/i.test(l)).join('\n')));
});

test('the keep row is only for the plain web page: never beside a folder host or a library host', () => {
  const card = read('ui/picture-card.js');
  assert.ok(card.includes('const keeping = !!keep?.available && !pickFolder && !useLibrary;'));
  const main = read('main.js');
  assert.ok(main.includes('if (ui.options?.canPickFolder || ui.options?.canUseLibrary) return null;'));
  assert.ok(main.includes('keep: keepFiles(),'));
});

test('the new card words follow the house voice', () => {
  for (const k of ['keep', 'keepSub', 'keptSub', 'pickNew', 'forget', 'forgotten', 'keeping', 'keptSome', 'rowKept']) {
    assert.equal(typeof C[k], 'string', k);
    assert.ok(!/[–—!]/.test(C[k]), k + ': no dashes, no exclamation marks');
  }
});
