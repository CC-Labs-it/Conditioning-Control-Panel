/* ui/keep-files.js - "Keep them on this device" (T&C 1.0.1, owner 2026-12-02, #tnc-feedback). A browser forgets picked
 * files on reload, and phones reload a tab they put to sleep, so phone players picked their pictures again after every
 * tab-out. Opt in on the pictures card and the picked files are kept as blobs in IndexedDB on the page's own origin
 * (tc.cclabs.app, framed or not), restored when the card opens, wiped by Forget or by unticking.
 *
 * Only for the plain web and phone page: a host that keeps a folder (caps.ownMedia.folder, the standalone) or hands over
 * the app's library (caps.ownMedia.library, CCP) never gets the row, and nothing here runs for it (main.js).
 * Only File and Blob objects from the player's own pick go in. A host's rows and Scrolller rows are urls, never blobs, so
 * they can never be stored (the Scrolller licence: no copy outlives 24 h). Nothing is uploaded: there is no network
 * call in this file. A size cap is kept, and what did not fit is counted so the card can say so. */

import { ownUsable } from './pictures.js';

export const KEEP_DB = 'fuzz.keep-files';
export const KEEP_STORE = 'files';
export const KEEP_FLAG = 'fuzz.keep-files.on';
/** At most this much, and never more than the browser says it has room for (less a margin). */
export const KEEP_CAP_BYTES = 300 * 1024 * 1024;
const ROOM_MARGIN = 0.8;

const isBlob = (f) => typeof Blob === 'function' && f instanceof Blob;

/** Pure: which files go in, in pick order, while their sizes fit in `room` bytes. A file too big is passed over and a
 * smaller one after it can still go in. Anything that is not a blob (a url row) is never kept and never counted. */
export function planKeep(files, room) {
  const keep = [];
  let used = 0, left = 0;
  for (const f of files || []) {
    if (!isBlob(f)) continue;
    const size = Math.max(0, Number(f.size) || 0);
    if (used + size <= room) { keep.push(f); used += size; } else left++;
  }
  return { keep, left, bytes: used };
}

const req = (r) => new Promise((done, fail) => { r.onsuccess = () => done(r.result); r.onerror = () => fail(r.error); });
const txDone = (tx) => new Promise((done, fail) => { tx.oncomplete = () => done(); tx.onerror = tx.onabort = () => fail(tx.error || new Error('aborted')); });

export function createKeep({ idb = globalThis.indexedDB, storage = globalThis.localStorage,
  estimate = () => globalThis.navigator?.storage?.estimate?.(), cap = KEEP_CAP_BYTES } = {}) {
  let db = null, count = 0, bytes = 0;
  const open = () => {
    if (db) return db;
    const r = idb.open(KEEP_DB, 1);
    r.onupgradeneeded = () => { if (!r.result.objectStoreNames.contains(KEEP_STORE)) r.result.createObjectStore(KEEP_STORE, { keyPath: 'i' }); };
    db = req(r);
    db.catch(() => { db = null; });
    return db;
  };
  const readFlag = () => { try { return storage?.getItem(KEEP_FLAG) === '1'; } catch { return false; } };
  const all = async () => {
    const d = await open();
    return (await req(d.transaction(KEEP_STORE, 'readonly').objectStore(KEEP_STORE).getAll())).sort((a, b) => a.i - b.i);
  };
  /** Bytes a pick may still take: the cap less what is kept (`held`), and never past the browser's free room. */
  const room = async (held = 0) => {
    let free = Infinity;
    try { const e = await estimate(); if (e && Number(e.quota) > 0) free = Math.max(0, (Number(e.quota) - (Number(e.usage) || 0)) * ROOM_MARGIN); } catch { /* no reading: the cap alone */ }
    return Math.max(0, Math.min(cap - held, free));
  };
  /** Writes one file per transaction, so a refusal from the browser (quota) keeps what was already in. */
  const putEach = async (list, from) => {
    const d = await open();
    let n = 0;
    for (const f of list) {
      try {
        const tx = d.transaction(KEEP_STORE, 'readwrite');
        tx.objectStore(KEEP_STORE).put({ i: from + n, name: String(f.name || ''), type: String(f.type || ''), size: f.size, lastModified: Number(f.lastModified) || 0, blob: f });
        await txDone(tx);
        n++; bytes += f.size;
      } catch { break; }
    }
    count += n;
    return n;
  };
  const wipe = async () => {
    const d = await open();
    const tx = d.transaction(KEEP_STORE, 'readwrite');
    tx.objectStore(KEEP_STORE).clear();
    await txDone(tx);
    count = 0; bytes = 0;
  };

  return {
    get available() { return !!idb && typeof idb.open === 'function'; },
    /** The player's tick. Kept in localStorage beside the save, so it is there on the next visit. */
    get on() { return readFlag(); },
    /** How many files the store holds, as of the last load or save. */
    get count() { return count; },
    /** Untick = forget: nothing stays on the device once the box says no. */
    async setOn(value) {
      try { if (value) storage?.setItem(KEEP_FLAG, '1'); else storage?.removeItem(KEEP_FLAG); } catch { /* private mode */ }
      if (!value) await this.forget();
    },
    /** The kept files, as File objects (so the own-file deck keys them as before), oldest pick first. [] when off. */
    async load() {
      if (!readFlag() || !this.available) return [];
      try {
        const rows = await all();
        count = rows.length; bytes = rows.reduce((s, r) => s + (r.size || 0), 0);
        return rows.filter((r) => isBlob(r.blob)).map((r) => (typeof File === 'function'
          ? new File([r.blob], r.name, { type: r.type, lastModified: r.lastModified }) : r.blob));
      } catch { return []; }
    },
    /** A new pick replaces what was kept. Answers {kept, total}: total is how many usable files the pick held. */
    async save(files) {
      const usable = ownUsable(files);
      if (!readFlag() || !this.available) return { kept: 0, total: usable.length, files: [] };
      try {
        await wipe();
        const plan = planKeep(usable, await room());
        const kept = await putEach(plan.keep, 0);
        return { kept, total: usable.length, files: plan.keep.slice(0, kept) };
      } catch { return { kept: 0, total: usable.length, files: [] }; }
    },
    /** Files added later (a screen's own Add button) join what is kept, while there is room. */
    async add(files) {
      const usable = ownUsable(files);
      if (!readFlag() || !this.available) return { kept: 0, total: usable.length };
      try {
        const rows = await all();
        count = rows.length; bytes = rows.reduce((s, r) => s + (r.size || 0), 0);
        const plan = planKeep(usable, await room(bytes));
        const next = rows.length ? rows[rows.length - 1].i + 1 : 0;
        return { kept: await putEach(plan.keep, next), total: usable.length };
      } catch { return { kept: 0, total: usable.length }; }
    },
    /** Forget: the whole store goes. */
    async forget() {
      if (!this.available) return;
      try { await wipe(); } catch { /* nothing was kept */ }
    },
  };
}
