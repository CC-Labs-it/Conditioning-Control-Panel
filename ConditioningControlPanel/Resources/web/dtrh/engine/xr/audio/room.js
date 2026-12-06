/* ============================================================================
 * engine/xr/audio/room.js - the listening room (?room=sound, VR wave 9, lane S).
 *
 * Nobody on the build side can hear, so every sound mapping of the headset is
 * put in front of the owner's ears here, one labelled panel each, in the
 * parked tube of the Warren (no run starts while the room is open): point,
 * press the trigger on "play" and the mapping plays once; "yes" and "no" keep
 * a vote per mapping in localStorage (ROOM_KEY), mirrored on
 * window.__dtrhVR.votes so the director can read them. The panel "eight at
 * once" is also the HRTF soak: eight placed voices round the head, each
 * re-firing recorded sounds, for twenty seconds, holding all eight panners.
 *
 * Every sound here is a recorded file the game already plays (the bubble pop
 * samples, a drift line, the app's chaos stingers through the sfx router, and
 * a video of the owner's own library for the card); nothing is generated.
 * A panel whose file is missing says so and stays silent.
 *
 * The room is drawn with the UI kit (engine/xr/ui) on a dark backdrop that
 * covers the Warren's own panels behind it and swallows stray presses, so the
 * descent cannot be started from the room. Panels and backdrop live in
 * xr.rigLocked, ease in over 300 ms and are all freed on unmount.
 * ==========================================================================*/

import { createWhisperPath } from './whisper.js';

export const ROOM_KEY = 'dtrh.xr.soundVotes.v1';
export const ROOM_STINGERS = Object.freeze(['golden_pop', 'streak_milestone', 'freeze_shatter', 'defuse_hiss', 'reveal_chime', 'depth_change']);

export const ROOM_MAPPINGS = Object.freeze([
  { id: 'pop-placed', label: 'pop, placed', sub: 'at a bubble ahead and right', kind: 'pop', placed: true },
  { id: 'pop-flat', label: 'pop, flat', sub: 'as the flat page plays it', kind: 'pop', placed: false },
  { id: 'whisper-ear', label: 'whisper at the ear', sub: 'one ear, round behind, the other', kind: 'whisper', placed: true },
  { id: 'whisper-flat', label: 'whisper, flat', sub: 'the same line, as today', kind: 'whisper', placed: false },
  ...ROOM_STINGERS.map((n) => ({ id: 'stinger-' + n, label: 'stinger: ' + n, sub: 'at a bubble ahead and left', kind: 'stinger', name: n, placed: true })),
  { id: 'card', label: 'card audio at the card', sub: 'a video of yours, at the card', kind: 'card', placed: true },
  { id: 'eight', label: 'eight at once', sub: 'round your head for 20 s', kind: 'eight', placed: true },
]);

export const ROOM_LAYOUT = Object.freeze({
  cols: 4, distanceM: 1.25, azStep: 22, rowsEl: [8, -2, -12],
  panel: { w: 960, h: 420 },
  title: { w: 1500, h: 170, el: 18 },
  backdrop: { distanceM: 1.45, azHalf: 62, elTop: 32, elBottom: -30 },   // covers the Warren's descent hole and its menus
  popAt: { az: 25, el: -8, d: 2.4 },        // where a placed pop sounds (a bubble on the field, ahead and right)
  stingerAt: { az: -25, el: -4, d: 2.4 },   // where a placed stinger sounds (a bubble ahead and left)
  cardAt: { az: 60, el: 2, d: 2.6 },        // the card's marker, right of the panels
  eight: { radiusM: 1.5, seconds: 20, gapMinS: 0.6, gapMaxS: 1.5 },
  cardSeconds: 8,
  easeMs: 300,
  renderOrder: 21,
});

const D2R = Math.PI / 180;
const dirPoint = (az, el, d, out = {}) => {
  const a = az * D2R, e = el * D2R;
  out.x = d * Math.cos(e) * Math.sin(a); out.y = d * Math.sin(e); out.z = -d * Math.cos(e) * Math.cos(a);
  return out;
};

/** The stored votes { id: { vote, at } } (an empty object when none or unreadable). */
export function readVotes(storage) {
  try {
    const raw = storage ? storage.getItem(ROOM_KEY) : null;
    const o = raw ? JSON.parse(raw) : null;
    return o && typeof o === 'object' ? o : {};
  } catch (e) { return {}; }
}
/** Keep one vote ('yes' | 'no') for a mapping; returns the whole stored set. */
export function writeVote(storage, id, vote, at = new Date().toISOString()) {
  const all = readVotes(storage);
  if (vote !== 'yes' && vote !== 'no') return all;
  all[id] = { vote, at };
  try { if (storage) storage.setItem(ROOM_KEY, JSON.stringify(all)); } catch (e) { /* private mode: the vote lasts the session */ }
  return all;
}
/** The flat view the director reads: { id: 'yes' | 'no' }. */
export function voteMap(all) {
  const out = {};
  for (const k of Object.keys(all || {})) if (all[k] && (all[k].vote === 'yes' || all[k].vote === 'no')) out[k] = all[k].vote;
  return out;
}

/**
 * createSoundRoom({ THREE, kit, xr, space, ctx, out, loadBuffer, router, sources, levels, storage, win, createAudio, rand })
 *   space: engine/xr/audio/space.js (or null: every mapping plays flat)
 *   loadBuffer(url) -> Promise<AudioBuffer|null> for the game's own sample urls
 *   router: webhost/sfxRouter.js (buffer(name), level(name, scale))
 *   sources: { pops: [url], whisper: url|null, video: url|null }
 *   levels: { fx(), voice(), video() } the game's live sliders
 * Returns { mount(parent), unmount(), frame(dt), play(id), vote(id, v), panels, stats() }.
 */
export function createSoundRoom({ THREE, kit, xr, space, ctx, out, loadBuffer, router, sources = {}, levels = {},
  storage = null, win = null, createAudio = null, rand = Math.random, createCanvas } = {}) {
  const L = ROOM_LAYOUT;
  const group = new THREE.Group();
  group.name = 'xr-sound-room';
  const panels = [];        // { id, panel, play, yes, no, voteText, busy }
  const removers = [];
  const timers = [];        // { at, fn } on the frame clock
  const live = new Set();   // handles and nodes to stop on unmount
  let clock = 0, mounted = false, fadeIn = 0;
  let votes = readVotes(storage);
  const counts = { plays: 0, silent: 0 };
  const lv = (k, d) => { try { const f = levels[k]; return typeof f === 'function' ? Number(f()) : d; } catch (e) { return d; } };

  // ---- the backdrop: a dark board in front of the Warren that swallows stray presses ----
  const b = L.backdrop;
  const yTop = b.distanceM * Math.tan(b.elTop * D2R), yBot = b.distanceM * Math.tan(b.elBottom * D2R);
  const bw = 2 * b.distanceM * Math.tan(b.azHalf * D2R);
  const backGeo = new THREE.PlaneGeometry(bw, yTop - yBot);
  const backMat = new THREE.MeshBasicMaterial({ color: 0x09040f, transparent: true, opacity: 0, depthTest: false, depthWrite: false });
  const backdrop = new THREE.Mesh(backGeo, backMat);
  backdrop.name = 'xr-sound-room-backdrop';
  backdrop.position.set(0, (yTop + yBot) / 2, -b.distanceM);
  backdrop.renderOrder = L.renderOrder - 0.5;
  group.add(backdrop);

  // ---- the title ----
  const title = kit.createPanel({ THREE, width: L.title.w, height: L.title.h, name: 'xr-sound-room-title', background: 'card', renderOrder: L.renderOrder, createCanvas });
  title.add(kit.text({ x: 40, y: 14, w: L.title.w - 80, h: 80, text: 'the listening room', size: 'title', align: 'center' }));
  title.add(kit.text({ x: 40, y: 96, w: L.title.w - 80, h: 60, text: 'aim, press the trigger on play, then vote yes or no', size: 'small', align: 'center', weight: 600 }));
  title.placeAt({ az: 0, el: L.title.el, distanceM: L.distanceM });
  group.add(title.mesh);

  // ---- the card's marker (where card audio sounds) ----
  const marker = kit.createPanel({ THREE, width: 520, height: 300, name: 'xr-sound-room-card', background: 'card', renderOrder: L.renderOrder, createCanvas });
  marker.add(kit.text({ x: 20, y: 40, w: 480, h: 90, text: 'the card', size: 'title', align: 'center' }));
  const markerSub = marker.add(kit.text({ x: 20, y: 150, w: 480, h: 80, text: sources.video ? 'its sound comes from here' : 'no video of yours', size: 'small', align: 'center', weight: 600 }));
  marker.placeAt({ az: L.cardAt.az, el: L.cardAt.el, distanceM: L.cardAt.d });
  group.add(marker.mesh);

  // ---- one panel per mapping ----
  const W = L.panel.w, H = L.panel.h;
  ROOM_MAPPINGS.forEach((m, i) => {
    const col = i % L.cols, row = Math.floor(i / L.cols);
    const panel = kit.createPanel({ THREE, width: W, height: H, name: 'xr-sound-room-panel', background: 'card', renderOrder: L.renderOrder, createCanvas });
    panel.add(kit.text({ x: 36, y: 22, w: W - 72, h: 72, text: m.label, size: 'body' }));
    panel.add(kit.text({ x: 36, y: 98, w: W - 72, h: 56, text: m.sub, size: 'small', weight: 600, alpha: 0.85 }));
    const rec = { id: m.id, m, panel, busy: false };
    rec.play = panel.add(kit.button({ x: 36, y: 176, w: 420, h: 112, label: 'play', primary: true, onPress: () => play(m.id) }));
    rec.yes = panel.add(kit.button({ x: 492, y: 176, w: 200, h: 112, label: 'yes', onPress: () => vote(m.id, 'yes') }));
    rec.no = panel.add(kit.button({ x: 724, y: 176, w: 200, h: 112, label: 'no', onPress: () => vote(m.id, 'no') }));
    rec.voteText = panel.add(kit.text({ x: 36, y: 316, w: W - 72, h: 70, text: '', size: 'small', weight: 600 }));
    const az = (col - (L.cols - 1) / 2) * L.azStep;
    panel.placeAt({ az, el: L.rowsEl[row] == null ? L.rowsEl[L.rowsEl.length - 1] : L.rowsEl[row], distanceM: L.distanceM });
    group.add(panel.mesh);
    panels.push(rec);
  });

  function refreshPanel(rec) {
    const v = votes[rec.id] && votes[rec.id].vote;
    let missing = false;
    if (rec.m.kind === 'card' && !sources.video) missing = true;
    if (rec.m.kind === 'whisper' && !sources.whisper) missing = true;
    rec.play.set({ label: missing ? 'no file' : rec.busy ? 'playing' : 'play', enabled: !missing && !rec.busy });
    rec.yes.set({ primary: v === 'yes' });
    rec.no.set({ primary: v === 'no' });
    rec.voteText.set({ text: v ? 'your vote: ' + v : 'no vote yet' });
  }

  function publishVotes() {
    if (!win) return;
    try {
      const map = voteMap(votes);
      if (win.__dtrhVR) win.__dtrhVR.votes = map;
      win.__dtrhSoundVotes = map;
    } catch (e) { /* ignore */ }
  }

  function vote(id, v) {
    votes = writeVote(storage, id, v);
    const rec = panels.find((p) => p.id === id);
    if (rec) refreshPanel(rec);
    publishVotes();
    return voteMap(votes);
  }

  // ---- playing ----
  const rigPointOf = (spot) => {
    // the spot is laid in rigLocked's frame (where the panels are); rigLocked sits fixed in the rig
    const p = dirPoint(spot.az, spot.el, spot.d);
    const m = xr && xr.rigLocked && xr.rigLocked.matrix && xr.rigLocked.matrix.elements;
    if (!m) return p;
    return { x: m[0] * p.x + m[4] * p.y + m[8] * p.z + m[12], y: m[1] * p.x + m[5] * p.y + m[9] * p.z + m[13], z: m[2] * p.x + m[6] * p.y + m[10] * p.z + m[14] };
  };

  /** Connect node placed at where (or flat), return the handle (or null for flat). */
  function route(node, where, placed, opts) {
    if (placed && space && space.mounted) {
      const h = space.place(node, where, opts);
      if (h) { live.add(h); return h; }
    }
    try { node.connect(out); } catch (e) { /* ignore */ }
    return null;
  }

  function oneShot(buf, level, where, placed, opts = {}) {
    if (!buf || !ctx) return null;
    const src = ctx.createBufferSource();
    src.buffer = buf;
    const g = ctx.createGain();
    g.gain.value = level;
    src.connect(g);
    const h = route(g, where, placed, Object.assign({ level, endsWith: src }, opts));
    live.add(src);
    try { src.addEventListener('ended', () => { live.delete(src); if (h) live.delete(h); }); } catch (e) { /* ignore */ }
    src.start();
    return src;
  }

  const pick = (list) => list[Math.floor(rand() * list.length) % list.length];
  async function popBuffer() {
    const list = (sources.pops || []).filter(Boolean);
    if (!list.length) return null;
    return loadBuffer(pick(list));
  }

  function after(seconds, fn) { timers.push({ at: clock + seconds, fn }); }
  function done(rec, seconds) { after(seconds, () => { rec.busy = false; refreshPanel(rec); }); }

  async function play(id) {
    const rec = panels.find((p) => p.id === id);
    if (!rec || rec.busy || !mounted) return false;
    const m = rec.m;
    rec.busy = true; refreshPanel(rec);
    counts.plays++;
    try {
      if (m.kind === 'pop') {
        const buf = await popBuffer();
        if (!buf) { counts.silent++; done(rec, 0.3); return false; }
        // chaosField's pop: 0.25 x POP_UNDER 0.6 x the effects slider
        oneShot(buf, 0.25 * 0.6 * lv('fx', 0.48), rigPointOf(L.popAt), m.placed);
        done(rec, Math.max(0.6, buf.duration));
        return true;
      }
      if (m.kind === 'stinger') {
        const buf = router ? await router.buffer(m.name) : null;
        if (!buf) { counts.silent++; done(rec, 0.3); return false; }
        // chaosRun's sfx(name) with its default scale: 0.6 x 0.5 x effects, then the app's master volume (ChaosSfx)
        const level = router.level(m.name, 0.6 * 0.5 * lv('fx', 0.48));
        oneShot(buf, level, rigPointOf(L.stingerAt), true);
        done(rec, Math.max(0.6, buf.duration));
        return true;
      }
      if (m.kind === 'whisper') {
        const buf = sources.whisper ? await loadBuffer(sources.whisper) : null;
        if (!buf) { counts.silent++; done(rec, 0.3); return false; }
        const path = space ? createWhisperPath(space.pose) : null;
        if (path) path.newLine(buf.duration);
        if (path) whisperPaths.add(path);
        const src = oneShot(buf, lv('voice', 0.85), path ? (o) => path.point(o) : null, m.placed && !!path, { level: 2, kind: 'whisper' });
        after(buf.duration + 0.2, () => { if (path) whisperPaths.delete(path); });
        done(rec, buf.duration + 0.2);
        return !!src;
      }
      if (m.kind === 'card') return playCard(rec);
      if (m.kind === 'eight') return playEight(rec);
    } catch (e) { counts.silent++; done(rec, 0.3); }
    return false;
  }

  const whisperPaths = new Set();
  let cardEl = null, cardNode = null, cardGain = null, cardHandle = null;
  function playCard(rec) {
    if (!sources.video || !ctx || typeof createAudio !== 'function') { counts.silent++; done(rec, 0.3); return false; }
    try {
      if (!cardEl) {
        cardEl = createAudio(sources.video);
        cardNode = ctx.createMediaElementSource(cardEl);
        cardGain = ctx.createGain();
        cardNode.connect(cardGain);
      }
      cardGain.gain.value = lv('video', 0.45);   // the spawner's level for a card right by the player
      if (cardHandle) { cardHandle.release(false); live.delete(cardHandle); cardHandle = null; }
      try { cardGain.disconnect(); } catch (e) { /* ignore */ }
      cardHandle = route(cardGain, marker.mesh, true, { level: 1, rolloff: 0, kind: 'card' });
      try { cardEl.currentTime = 0; } catch (e) { /* not seekable yet */ }
      const p = cardEl.play(); if (p && p.catch) p.catch(() => { markerSub.set({ text: 'the video would not play' }); });
      after(L.cardSeconds, () => {
        try { cardEl.pause(); } catch (e) { /* ignore */ }
        if (cardHandle) { cardHandle.release(false); live.delete(cardHandle); cardHandle = null; }
        try { cardGain.disconnect(); } catch (e) { /* ignore */ }
      });
      done(rec, L.cardSeconds + 0.2);
      return true;
    } catch (e) { counts.silent++; done(rec, 0.3); return false; }
  }

  // ---- eight at once: the HRTF soak ----
  let eight = null;   // { buses: [{ gain, handle, next }], until, bufs }
  async function playEight(rec) {
    if (!ctx) { done(rec, 0.3); return false; }
    const bufs = [];
    for (const u of (sources.pops || [])) { const bb = await loadBuffer(u); if (bb) bufs.push(bb); }
    if (router) for (const n of ROOM_STINGERS) { const bb = await router.buffer(n); if (bb) bufs.push(bb); }
    if (!bufs.length) { counts.silent++; done(rec, 0.3); return false; }
    const pose = space ? space.pose : { x: 0, y: 0, z: 0 };
    const buses = [];
    for (let k = 0; k < 8; k++) {
      const a = k * Math.PI / 4;
      const where = { x: pose.x + L.eight.radiusM * Math.sin(a), y: pose.y, z: pose.z - L.eight.radiusM * Math.cos(a) };
      const g = ctx.createGain();
      g.gain.value = 1;
      // level 3: the soak outranks a whisper or pop still sounding (they move to panning), so all eight panners are held
      const handle = route(g, where, true, { level: 3, kind: 'soak' });
      buses.push({ gain: g, handle, next: clock + rand() * 0.8 });
    }
    eight = { buses, until: clock + L.eight.seconds, bufs, rec, fired: 0 };
    done(rec, L.eight.seconds + 0.5);
    return true;
  }
  function tickEight() {
    if (!eight) return;
    if (clock >= eight.until) { stopEight(); return; }
    const level = 0.25 * 0.6 * lv('fx', 0.48);
    for (const bus of eight.buses) {
      if (clock < bus.next) continue;
      bus.next = clock + L.eight.gapMinS + rand() * (L.eight.gapMaxS - L.eight.gapMinS);
      const src = ctx.createBufferSource();
      src.buffer = eight.bufs[Math.floor(rand() * eight.bufs.length) % eight.bufs.length];
      const g = ctx.createGain();
      g.gain.value = level;
      src.connect(g); g.connect(bus.gain);
      src.start();
      eight.fired++;
    }
  }
  function stopEight() {
    if (!eight) return;
    for (const bus of eight.buses) {
      if (bus.handle) { bus.handle.release(false); live.delete(bus.handle); }
      try { bus.gain.disconnect(); } catch (e) { /* ignore */ }
    }
    eight = null;
  }

  // ---- lifecycle ----
  function mount(parent) {
    if (mounted) return;
    mounted = true;
    (parent || xr.rigLocked).add(group);
    for (const p of [title, marker, ...panels.map((r) => r.panel)]) { p.setOpacity(0); removers.push(p.bindRays(xr)); }
    removers.push(xr.addRayTarget({ object3D: backdrop, onRay: (e) => !!e && (e.phase === 'down' || e.phase === 'up') }));
    for (const rec of panels) refreshPanel(rec);
    publishVotes();
    fadeIn = 0;
  }

  function frame(dt) {
    if (!mounted) return;
    const d = Math.max(0, Number(dt) || 0);
    clock += d;
    if (fadeIn < 1) {
      fadeIn = Math.min(1, fadeIn + d * 1000 / L.easeMs);
      const a = fadeIn * fadeIn * (3 - 2 * fadeIn);
      backMat.opacity = 0.94 * a;
      for (const p of [title, marker, ...panels.map((r) => r.panel)]) p.setOpacity(a);
    }
    for (let i = timers.length - 1; i >= 0; i--) if (clock >= timers[i].at) { const t = timers.splice(i, 1)[0]; try { t.fn(); } catch (e) { /* ignore */ } }
    for (const p of whisperPaths) p.tick(d);
    tickEight();
    title.update(clock * 1000); marker.update(clock * 1000);
    for (const rec of panels) rec.panel.update(clock * 1000);
  }

  function unmount() {
    if (!mounted) return;
    mounted = false;
    stopEight();
    for (const x of live) {
      try { if (typeof x.release === 'function') x.release(false); else if (typeof x.stop === 'function') x.stop(); } catch (e) { /* ignore */ }
    }
    live.clear();
    if (cardEl) { try { cardEl.pause(); cardEl.removeAttribute('src'); } catch (e) { /* ignore */ } }
    try { if (cardNode) cardNode.disconnect(); if (cardGain) cardGain.disconnect(); } catch (e) { /* ignore */ }
    cardEl = cardNode = cardGain = cardHandle = null;
    for (const r of removers.splice(0)) { try { if (typeof r === 'function') r(); } catch (e) { /* ignore */ } }
    if (group.parent) group.parent.remove(group);
    for (const p of [title, marker, ...panels.map((r) => r.panel)]) p.dispose();
    backGeo.dispose(); backMat.dispose();
    timers.length = 0;
    whisperPaths.clear();
  }

  return {
    mount, unmount, frame, play, vote, panels, group, backdrop,
    get votes() { return voteMap(votes); },
    stats() { return { mounted, plays: counts.plays, silent: counts.silent, eight: eight ? { fired: eight.fired, left: Math.max(0, eight.until - clock) } : null, live: live.size }; },
  };
}
