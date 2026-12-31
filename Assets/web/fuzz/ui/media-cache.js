// The host owns the 36-post library. Keep its already-metered files in this
// visit's memory, with only a handful of paused browser players decoded ahead.
import { canUseGifCanvas, createGifCanvas, disposeGifCanvas, isGifCanvas, pauseGifCanvas, resumeGifCanvas } from './gif-canvas.js';

const MAX_FILE = 3 * 1024 * 1024;
const playerLeases = new WeakMap();
const nodeMotionLeases = new WeakMap();

let motionCap = 3;
let videoCap = 2;
let motionSeq = 0;
const motionActive = new Set();

function activeVideoCount() {
  let n = 0;
  for (const e of motionActive) if (e.kind === 'clip') n++;
  return n;
}

function findVictim(priority, evictEqual, onlyClips = false) {
  let victim = null;
  for (const e of motionActive) {
    if (onlyClips && e.kind !== 'clip') continue;
    if (evictEqual ? e.priority > priority : e.priority >= priority) continue;
    if (!victim || e.priority < victim.priority || (e.priority === victim.priority && e.seq < victim.seq)) victim = e;
  }
  return victim;
}

function trimMotionDecoders() {
  while (activeVideoCount() > videoCap) {
    const victim = findVictim(Infinity, true, true);
    if (!victim) break;
    motionActive.delete(victim);
    try { victim.evict?.(); } catch { /* ignore */ }
  }
  while (motionActive.size > motionCap) {
    const victim = findVictim(Infinity, true, false);
    if (!victim) break;
    motionActive.delete(victim);
    try { victim.evict?.(); } catch { /* ignore */ }
  }
}

export function setMotionDecoderCap(cap) {
  const n = Number.isFinite(cap) ? Math.max(1, Math.floor(cap)) : 3;
  if (n === motionCap) return;
  motionCap = n;
  trimMotionDecoders();
}

export function setVideoDecoderCap(cap) {
  const n = Number.isFinite(cap) ? Math.max(1, Math.floor(cap)) : 2;
  if (n === videoCap) return;
  videoCap = n;
  trimMotionDecoders();
}

export function getMotionDecoderCap() { return motionCap; }
export function getVideoDecoderCap() { return videoCap; }
export function activeMotionDecoders() { return motionActive.size; }
export function activeVideoDecoders() { return activeVideoCount(); }

export function canClaimMotion(priority = 2, { evictEqual = true, kind = 'gif' } = {}) {
  if (kind === 'clip' && activeVideoCount() >= videoCap) {
    if (priority <= 1 || !findVictim(priority, evictEqual, true)) return false;
  }
  if (motionActive.size < motionCap) return true;
  if (priority <= 1) return false;
  return Boolean(findVictim(priority, evictEqual, false));
}

export function claimMotionDecoder({ priority = 2, evict = null, evictEqual = true, kind = 'gif' } = {}) {
  if (kind === 'clip') {
    while (activeVideoCount() >= videoCap) {
      if (priority <= 1) return null;
      const victim = findVictim(priority, evictEqual, true);
      if (!victim) return null;
      motionActive.delete(victim);
      try { victim.evict?.(); } catch { /* ignore */ }
    }
  }
  while (motionActive.size >= motionCap) {
    if (priority <= 1) return null;
    const victim = findVictim(priority, evictEqual, false);
    if (!victim) return null;
    motionActive.delete(victim);
    try { victim.evict?.(); } catch { /* ignore */ }
  }
  const entry = { priority, seq: ++motionSeq, evict, kind };
  motionActive.add(entry);
  let live = true;
  return () => {
    if (!live) return;
    live = false;
    motionActive.delete(entry);
  };
}

export function hasMotionFor(node) {
  return Boolean(node && nodeMotionLeases.get(node)?.live);
}

export function claimMotionFor(node, priority = 2, evict = null, { evictEqual = true, kind = null } = {}) {
  if (!node) return null;
  const resolvedKind = kind || (node.tagName === 'VIDEO' ? 'clip' : (node.dataset?.kind || 'gif'));
  const cur = nodeMotionLeases.get(node);
  if (cur?.live) {
    cur.entry.priority = Math.max(cur.entry.priority, priority);
    if (evict) cur.entry.evict = evict;
    return cur.release;
  }
  const state = { live: true, entry: null, release: null };
  const release = claimMotionDecoder({ priority, evictEqual, kind: resolvedKind, evict: () => {
    nodeMotionLeases.delete(node);
    state.live = false;
    evict?.();
  } });
  if (!release) return null;
  for (const e of motionActive) state.entry = e;
  state.release = () => {
    if (!state.live) return;
    state.live = false;
    if (nodeMotionLeases.get(node) === state) nodeMotionLeases.delete(node);
    release();
  };
  nodeMotionLeases.set(node, state);
  return state.release;
}

export function releaseMotionFor(node) {
  const cur = node && nodeMotionLeases.get(node);
  if (!cur) return;
  cur.release();
}

export function createPlayer(doc, row, src = row.url) {
  let node;
  if (row.kind === 'clip') {
    node = doc.createElement('video');
    node.muted = node.defaultMuted = node.loop = node.playsInline = true;
    node.setAttribute('muted', '');
    node.setAttribute('playsinline', '');
    node.disablePictureInPicture = true;
    node.preload = 'auto';
  } else if (row.kind === 'gif' && canUseGifCanvas(doc, src)) {
    node = createGifCanvas(doc);
    node.draggable = false;
  } else {
    node = doc.createElement('img');
    node.alt = '';
    node.draggable = false;
    node.decoding = 'async';
  }
  node.dataset.kind = row.kind;
  node.src = src;
  return node;
}

export function mediaReady(node) {
  return node?.tagName === 'VIDEO' ? node.readyState >= 2 && node.videoWidth > 0 :
    Boolean(node?.complete && node.naturalWidth);
}

export function releasePlayer(node) {
  if (!node) return;
  releaseMotionFor(node);
  if (isGifCanvas(node)) {
    disposeGifCanvas(node);
  } else {
    if (node.tagName === 'VIDEO') node.pause();
    node.removeAttribute('src');
    if (node.tagName === 'VIDEO') node.load();
    node.remove();
  }
  playerLeases.get(node)?.();
  playerLeases.delete(node);
}

export function createMediaCache(onAvailable, doc = globalThis.document, fetchFile = globalThis.fetch) {
  const entries = new Map(), retired = new Set();
  let active = false, queued = false, clock = 0;
  const wake = () => {
    if (queued || !active || !doc) return;
    queued = true;
    queueMicrotask(() => { queued = false; if (active) fill(); });
  };
  function releaseBytes(entry) {
    if (entry.blobUrl) URL.revokeObjectURL(entry.blobUrl);
    entry.blobUrl = null;
    retired.delete(entry);
  }
  function detach(entry) {
    entry.stopWaiting?.();
    const node = entry.node;
    entry.node = null;
    return node;
  }
  function remove(entry, force) {
    entry.job?.abort();
    const node = detach(entry);
    if (node) releasePlayer(node);
    if (!force && entry.leases && entry.blobUrl) retired.add(entry);
    else releaseBytes(entry);
  }
  async function download(entry) {
    const job = new AbortController();
    entry.job = job;
    const timer = setTimeout(() => job.abort(), 10000);
    try {
      const reply = await fetchFile(entry.row.url, {signal:job.signal, credentials:'same-origin', mode:'same-origin', cache:'no-store', redirect:'error'});
      if (!reply.ok || Number(reply.headers.get('content-length')) > MAX_FILE) throw Error('Media unavailable');
      const bytes = await reply.blob();
      if (!bytes.size || bytes.size > MAX_FILE) throw Error('Media size outside the host limit');
      if (!job.signal.aborted && entries.get(entry.row.url) === entry) entry.blobUrl = URL.createObjectURL(bytes);
    } catch {
      // Keep the approved host URL as a fallback on a transfer failure.
      if (active && job.signal.reason !== 'paused' && entries.get(entry.row.url) === entry) entry.fetchFailed = true;
    } finally {
      clearTimeout(timer);
      entry.job = null;
      if (entries.get(entry.row.url) === entry && (entry.blobUrl || entry.fetchFailed)) onAvailable();
      wake();
    }
  }
  function prepare(entry) {
    const node = createPlayer(doc, entry.row, entry.blobUrl || entry.row.url);
    entry.node = node;
    const event = entry.row.kind === 'clip' ? 'loadeddata' : 'load';
    const stop = () => {
      clearTimeout(timer);
      node.removeEventListener(event, ready);
      node.removeEventListener('error', failed);
      entry.stopWaiting = null;
    };
    const ready = () => { stop(); if (entry.cacheBytes && isGifCanvas(node)) pauseGifCanvas(node); wake(); };
    const failed = () => {
      stop(); entry.node = null; entry.decodeFailed = true;
      releasePlayer(node); wake();
    };
    const timer = setTimeout(failed, 9000);
    node.addEventListener(event, ready, {once:true});
    node.addEventListener('error', failed, {once:true});
    entry.stopWaiting = stop;
    if (mediaReady(node)) ready();
  }
  function fill() {
    const list = [...entries.values()];
    let downloads = list.filter(e => e.job).length;
    let decodes = list.filter(e => e.stopWaiting).length;
    const used = {photos:0, motion:0};
    for (const e of list) if (e.node) used[e.row.kind === 'picture' ? 'photos' : 'motion']++;
    // Prioritize unused entries within each kind when replacing a consumed player.
    list.sort((a,b) => a.last - b.last);
    for (const e of list) {
      if (e.cacheBytes && !e.blobUrl) {
        if (!e.fetchFailed && !e.job && downloads < 2) { downloads++; void download(e); }
        continue;
      }
      const photo = e.row.kind === 'picture', group = photo ? 'photos' : 'motion';
      const photoCap = e.cacheBytes ? 2 : 1;
      const groupMotionCap = e.cacheBytes ? 4 : 0;
      if (!e.node && !e.decodeFailed && decodes < 2 && used[group] < (photo ? photoCap : groupMotionCap)) {
        used[group]++; decodes++; prepare(e);
      }
    }
  }
  function acquire(row) {
    const entry = entries.get(row.url);
    if (!entry?.blobUrl) return {url:row.url,release() {}};
    entry.leases++;
    let live = true;
    return {url:entry.blobUrl, release() {
      if (!live) return;
      live = false;
      if (--entry.leases === 0 && retired.has(entry)) releaseBytes(entry);
    }};
  }
  return {
    update(rows, cacheBytes = false) {
      const urls = new Set(rows.map(row => row.url));
      for (const [url,e] of entries) if (!urls.has(url)) { entries.delete(url); remove(e,false); }
      for (const row of rows) if (!entries.has(row.url)) {
        entries.set(row.url,{row,cacheBytes,leases:0,last:0,node:null,job:null,blobUrl:null});
      }
      wake();
    },
    setActive(on) {
      active = on && Boolean(doc);
      if (active) wake();
      else for (const e of entries.values()) {
        e.job?.abort('paused');
        if (e.node) releasePlayer(detach(e));
      }
    },
    clear() {
      for (const e of entries.values()) remove(e,true);
      for (const e of retired) releaseBytes(e);
      entries.clear();
    },
    prepared(url) { return mediaReady(entries.get(url)?.node); },
    available(url) {
      const e = entries.get(url);
      return !active || !e?.cacheBytes || Boolean(e.blobUrl || e.fetchFailed);
    },
    acquire,
    take(row, owner) {
      const entry = entries.get(row.url);
      const lease = acquire(row);
      const node = entry && detach(entry) || createPlayer(owner, row, lease.url);
      if (isGifCanvas(node)) resumeGifCanvas(node);
      if (entry) entry.last = ++clock;
      playerLeases.set(node, lease.release);
      wake();
      return node;
    },
  };
}
