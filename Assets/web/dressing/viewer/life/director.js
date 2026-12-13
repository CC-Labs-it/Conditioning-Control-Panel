// Lane LIFE: body clip director. Decides WHEN body clips play: one looping idle at a time with slow cross-fades to
// another idle every 15 to 40 s, gestures and emote clips on request (fade in, fade back to the idle), a held pose,
// a sit state. Clips come from lane RETARGET's `build/anims/index.json` + `<id>.glb` (or from options), are loaded
// lazily and trimmed to our bones. The page works exactly as before when there is no index: then the manifest's
// pose (pose_relaxed, played by lane STAGE) stays the base and nothing here touches the mixer.
//
// Weights are set by hand every frame (no three.js fades), and the STAGE pose action gets 1 minus the sum of ours,
// so the mix always adds up to one. Bones a clip does not key are filled from the pose clip, so a partial clip never
// lets the arms fall back to the A-pose.

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);

export function createDirector({ THREE, model, manifest = {}, mixer, boneNames, rand, opts = {}, animsBase }) {
  const rr = (a, b) => a + (b - a) * rand();
  const entries = new Map(); // id -> { id, kind, loop, duration, label, file, internal }
  const ready = new Map(); // id -> prepared AnimationClip
  const loading = new Map(); // id -> Promise
  const recs = []; // { id, kind, action, w, target, fade, role, t, dur }
  let state = 'stand';
  let held = null; // id of a held pose or dance
  let idleSet = null; // explicit list of idle ids, null = every idle of the current state
  let nextSwitch = rr(15, 40);
  let wantSwitch = false;
  let enabled = !!mixer;
  let fidgetsOn = opts.fidgets !== false;
  let nextFidget = rr(6, 12);
  let fidgetNext = null;
  let lastFidget = null;
  let fidgetPool = null; // ids a mood prefers (lane ACT's acting.json), null = every clip marked fidget
  // lane CLEAN marks clips in index.json; a "bad" one is never picked on its own (a Motion button may still play it)
  const isBad = (id) => { const e = entries.get(id); return !!(e && e.quality === 'bad'); };

  // the pose STAGE plays (pose_relaxed): we fade it under our clips and back
  const anims = model.animations || (model.userData && model.userData.animations) || opts.animations || [];
  const poseInfo = (manifest.clips || []).find((c) => c.name === 'pose_relaxed') || (manifest.clips || []).find((c) => c.kind === 'pose');
  const poseClip = poseInfo ? anims.find((a) => a.name === poseInfo.name) : null;
  const poseAction = () => (poseClip && mixer ? mixer.existingAction(poseClip) : null);
  for (const c of manifest.clips || []) {
    if (anims.find((a) => a.name === c.name)) entries.set(c.name, { id: c.name, kind: c.kind || 'pose', loop: c.kind !== 'gesture' && c.kind !== 'emote', label: c.label || c.name, internal: true });
  }

  function splitName(n) { try { const p = THREE.PropertyBinding.parseTrackName(n); return [p.nodeName, p.propertyName]; } catch { const i = n.lastIndexOf('.'); return [n.slice(0, i), n.slice(i + 1)]; } }
  function prepare(clip, e) {
    const c = clip.clone();
    c.name = e.id;
    c.tracks = c.tracks.filter((tr) => { const [node, prop] = splitName(tr.name); return boneNames.has(node) && prop !== 'scale'; });
    if (e.inPlace === false) {
      // no root travel: pin the pelvis to its first frame in the floor plane
      for (const tr of c.tracks) {
        const [node, prop] = splitName(tr.name);
        if (node === 'pelvis' && prop === 'position') { const x0 = tr.values[0], z0 = tr.values[2]; for (let i = 0; i < tr.values.length; i += 3) { tr.values[i] = x0; tr.values[i + 2] = z0; } }
      }
    }
    if (poseClip && !e.internal) {
      const have = new Set(c.tracks.map((t) => t.name));
      for (const tr of poseClip.tracks) {
        if (have.has(tr.name)) continue;
        const [node, prop] = splitName(tr.name);
        if (prop === 'scale' || !boneNames.has(node)) continue;
        const n = tr.getValueSize();
        c.tracks.push(new tr.constructor(tr.name, [0], Array.from(tr.values.slice(0, n))));
      }
    }
    c.duration = clip.duration;
    return c;
  }
  function addEntry(x) {
    if (!x || !x.id) return;
    entries.set(x.id, { loop: x.kind === 'idle' || x.kind === 'sit' || x.kind === 'dance' || x.kind === 'pose', label: x.id, ...x });
  }
  // clips handed in by the page
  if (Array.isArray(opts.clipIndex)) opts.clipIndex.forEach(addEntry);
  if (Array.isArray(opts.clips)) {
    for (const clip of opts.clips) {
      if (!entries.has(clip.name)) addEntry({ id: clip.name, kind: 'gesture' });
      ready.set(clip.name, prepare(clip, entries.get(clip.name)));
    }
  }
  const indexReady = (async () => {
    if (Array.isArray(opts.clipIndex) || !enabled) return [...entries.values()];
    try {
      const r = await fetch(animsBase + 'index.json', { cache: 'no-store' });
      if (r.ok) { const j = await r.json(); (Array.isArray(j) ? j : j.clips || []).forEach(addEntry); }
    } catch {}
    return [...entries.values()];
  })();

  let GLTFLoaderP = null;
  function loader() {
    if (!GLTFLoaderP) {
      GLTFLoaderP = opts.GLTFLoader ? Promise.resolve(opts.GLTFLoader)
        : import('three/addons/loaders/GLTFLoader.js').catch(() => import('../../../vendor/three/addons/loaders/GLTFLoader.js')).then((m) => m.GLTFLoader);
    }
    return GLTFLoaderP;
  }
  function load(id) {
    if (ready.has(id)) return Promise.resolve(ready.get(id));
    if (!loading.has(id)) {
      loading.set(id, (async () => {
        const e = entries.get(id);
        if (!e) throw new Error('no clip ' + id);
        let clip = null;
        if (e.internal) clip = anims.find((a) => a.name === id);
        else if (opts.loadClip) clip = await opts.loadClip(e);
        else { const L = await loader(); const g = await new L().loadAsync(new URL(e.file || id + '.glb', animsBase).href); clip = g.animations[0]; }
        if (!clip) throw new Error('clip has no animation: ' + id);
        const c = prepare(clip, e);
        ready.set(id, c);
        return c;
      })().catch((err) => { console.warn('[life] clip load failed', id, err && err.message); loading.delete(id); throw err; }));
    }
    return loading.get(id);
  }
  const loadAll = async () => { await indexReady; await Promise.all([...entries.keys()].map((id) => load(id).catch(() => null))); };

  // ---- actions
  function start(id, role, fade, span) {
    const clip = ready.get(id), e = entries.get(id);
    const action = mixer.clipAction(clip);
    // lane TRANCE: an act may hold a looping clip over the idle (span.loop, the whole clip repeats) until it is stopped
    const loop = role === 'base' ? e.loop !== false : !!(span && span.loop);
    action.reset();
    action.setLoop(loop ? THREE.LoopRepeat : THREE.LoopOnce, loop ? Infinity : 1);
    action.clampWhenFinished = true;
    action.enabled = true;
    action.setEffectiveTimeScale(1);
    action.setEffectiveWeight(0);
    if (role === 'base' && e.kind === 'idle' && loop) action.time = rand() * clip.duration; // do not start every idle on frame 0
    // a one-shot clip can name where its acting starts and ends ("in" / "out" seconds), so it does not stand still first
    // (lane ACT's acting.json may pick its own span of the clip: span.from / span.to)
    const sIn = loop && role === 'overlay' ? 0 : span && span.from != null ? span.from : e.in;
    const sOut = loop && role === 'overlay' ? null : span && span.to != null ? span.to : e.out;
    const tIn = role === 'overlay' && sIn > 0 ? Math.min(sIn, clip.duration) : 0;
    const tOut = role === 'overlay' && sOut > tIn ? Math.min(sOut, clip.duration) : clip.duration;
    if (tIn > 0) action.time = tIn;
    action.play();
    const r = { id, kind: e.kind, action, w: 0, target: 1, fade: Math.max(0.05, fade), role, t: 0, dur: Math.max(0.2, tOut - tIn), t0: tIn, run: ++runs,
      out: span && span.out != null ? span.out : null,
      // settle: the clip stops at its end ("to") and holds that frame while it fades into the idle, so a cut made at a
      // landing reads as standing up from it instead of the clip moving on underneath the fade
      settle: !!(span && span.settle),
      held: role === 'overlay' && loop };
    recs.push(r);
    return r;
  }
  let runs = 0; // every start gets a number, so lane ACT can tell two runs of one clip apart
  let baseR = null; // the current base, also while it is dipped under a gesture
  const baseRec = () => baseR;
  const overlayRec = () => recs.find((r) => r.role === 'overlay' && r.target > 0) || null;
  function release(r, fade) { if (r) { r.target = 0; r.fade = Math.max(0.05, fade); if (r.role === 'base') r.role = 'old'; } }

  function candidates() {
    const all = [...entries.values()].filter((e) => !e.internal);
    const kind = state === 'sit' ? 'sit' : 'idle';
    let c = all.filter((e) => e.kind === kind && e.quality !== 'bad');
    if (idleSet && idleSet.length) { const s = c.filter((e) => idleSet.includes(e.id)); if (s.length) c = s; }
    return c.map((e) => e.id);
  }
  function wantedBase() {
    if (held === '__pose') return null;
    if (held) return held;
    const c = candidates();
    if (!c.length) return null;
    const cur = baseRec();
    if (cur && c.includes(cur.id) && !wantSwitch) return cur.id;
    const others = cur ? c.filter((id) => id !== cur.id) : c;
    const pool = others.length ? others : c;
    return pool[Math.floor(rand() * pool.length)];
  }
  let pendingBase = null;
  function switchBase(id, fade) {
    const cur = baseRec();
    if (cur && cur.id === id) return true;
    if (!ready.has(id)) { pendingBase = id; load(id).catch(() => {}); return false; }
    pendingBase = null;
    // the same clip cannot run twice: drop a fading copy of it first
    for (let i = recs.length - 1; i >= 0; i--) if (recs[i].id === id) { recs[i].action.stop(); recs.splice(i, 1); }
    release(cur, fade);
    const r = start(id, 'base', fade);
    baseR = r;
    if (overlayRec()) r.target = 0; // keep it under a running gesture; it comes back when that ends
    nextSwitch = rr(15, 40); wantSwitch = false;
    return true;
  }

  function update(dt, off = false) {
    if (!enabled) return;
    const cur = baseRec();
    if (off) { for (const r of recs) { r.target = 0; r.fade = 0.6; } } // body layer switched off: fade to the pose
    else {
    // base: keep the wanted one running, cycle idles
    if (!held && cur && (cur.kind === 'idle' || cur.kind === 'sit')) {
      nextSwitch -= dt;
      if (nextSwitch < 4 && !pendingBase) { /* warm the next clip */ for (const id of candidates()) if (!ready.has(id)) { load(id).catch(() => {}); break; } }
      if (nextSwitch <= 0 && candidates().length > 1) wantSwitch = true;
    }
    // fidgets: now and then one acted clip (hair tuck, look around) plays over the idle on its own
    if (fidgetsOn && state === 'stand' && !held && cur && cur.kind === 'idle') {
      if (overlayRec()) nextFidget = Math.max(nextFidget, 6);
      else {
        nextFidget -= dt;
        if (!fidgetNext) {
          let pool = fidgetPool ? fidgetPool.map((id) => entries.get(id)).filter((e) => e && e.id !== lastFidget && !isBad(e.id)) : [];
          if (!pool.length) pool = [...entries.values()].filter((e) => e.fidget && e.id !== lastFidget && !isBad(e.id));
          if (pool.length) { fidgetNext = pool[Math.floor(rand() * pool.length)].id; load(fidgetNext).catch(() => { fidgetNext = null; }); }
        }
        if (nextFidget <= 0 && fidgetNext && ready.has(fidgetNext)) {
          playOverlay(fidgetNext, 0.5);
          lastFidget = fidgetNext; fidgetNext = null; nextFidget = rr(9, 22);
        }
      }
    }
    if (!overlayRec()) {
      const want = pendingBase || wantedBase();
      if (want && (!cur || cur.id !== want)) switchBase(want, cur ? 1.0 : 1.2);
      else if (!want && cur) { release(cur, 1.0); baseR = null; } // nothing wanted any more: back to the pose
      else if (cur && cur.target === 0) { cur.target = 1; cur.fade = 0.4; }
    }
    }
    // overlays: run once, fade back to the base before the end
    for (const r of recs) {
      if (r.role !== 'overlay') continue;
      r.t += dt;
      const out = r.out != null ? Math.min(r.out, r.settle ? r.out : r.dur * 0.5) : Math.min(0.45, r.dur * 0.3);
      if (r.settle && r.t >= r.dur && !r.action.paused) { r.action.time = r.t0 + r.dur; r.action.paused = true; }
      if (!off && r.target > 0 && !r.held && r.t >= (r.settle ? r.dur : r.dur - out)) {
        release(r, out);
        if (baseR) { baseR.target = 1; baseR.fade = out; }
      }
    }
    // weights
    let sum = 0;
    for (let i = recs.length - 1; i >= 0; i--) {
      const r = recs[i];
      const step = dt / r.fade;
      r.w = r.target > r.w ? Math.min(r.target, r.w + step) : Math.max(r.target, r.w - step);
      if (r.w <= 0 && r.target <= 0 && (r !== baseR || off)) { r.action.stop(); recs.splice(i, 1); if (r === baseR) baseR = null; continue; }
      r.action.setEffectiveWeight(r.w);
      sum += r.w;
    }
    if (sum > 1) { for (const r of recs) r.action.setEffectiveWeight(r.w / sum); sum = 1; }
    const pa = poseAction();
    if (pa) { pa.enabled = true; pa.setEffectiveWeight(clamp01(1 - sum)); }
  }

  function playOverlay(id, fadeIn = 0.3, span = null) {
    if (!ready.has(id)) return 0;
    for (let i = recs.length - 1; i >= 0; i--) if (recs[i].id === id && recs[i] !== baseR) { recs[i].action.stop(); recs.splice(i, 1); }
    for (const r of recs) if (r.role === 'overlay') release(r, fadeIn);
    if (baseR) { baseR.target = 0; baseR.fade = fadeIn; }
    const r = start(id, 'overlay', fadeIn, span);
    return r.dur;
  }
  // lane ACT: a one-shot chosen by acting.json, over the idle. span = { from, to, fade, out } in clip seconds.
  // Refuses a clip CLEAN marked bad. Returns the length that will play, 0 when nothing plays (not loaded yet: it
  // starts loading, so the next call works).
  function playBody(id, span = {}) {
    const e = entries.get(id);
    if (!e || !enabled || isBad(id) || e.internal) return 0;
    if (state !== 'stand' || held) return 0;
    if (!ready.has(id)) { load(id).catch(() => {}); return 0; }
    return playOverlay(id, span.fade != null ? span.fade : 0.3, span);
  }

  // ---- public
  function playClip(id) {
    const e = entries.get(id);
    if (!e || !enabled) return Promise.resolve(false);
    const go = () => {
      if (e.internal) { held = '__pose'; for (const r of recs) release(r, 0.8); baseR = null; return true; } // back to STAGE's pose
      if (e.kind === 'gesture' || e.kind === 'emote') return playOverlay(id) > 0;
      if (e.kind === 'sit') { state = 'sit'; held = null; return switchBase(id, 1.0); }
      if (e.kind === 'idle') { state = 'stand'; held = null; return switchBase(id, 1.0); }
      held = id; // pose or dance: held until something else is asked for
      return switchBase(id, 0.8);
    };
    if (ready.has(id) || e.internal) return Promise.resolve(go());
    return load(id).then(go).catch(() => false);
  }
  function setIdleSet(ids) { idleSet = Array.isArray(ids) && ids.length ? ids.slice() : null; held = null; const c = baseRec(); if (c && !candidates().includes(c.id)) wantSwitch = true; return candidates(); }
  function setState(s) {
    if (s !== 'stand' && s !== 'sit') return false;
    const has = [...entries.values()].some((e) => e.kind === (s === 'sit' ? 'sit' : 'idle'));
    if (s === 'sit' && !has) { console.warn('[life] no sit clip yet'); return false; }
    state = s; held = null; wantSwitch = true;
    return true;
  }
  // an emote clip whose id is the emote's name: returns its length, 0 when there is none (or not loaded yet)
  function playForEmote(name) {
    const e = entries.get(name);
    if (!e || (e.kind !== 'emote' && e.kind !== 'gesture') || !enabled) return 0;
    if (!ready.has(name)) { load(name).catch(() => {}); return 0; }
    return playOverlay(name, 0.25);
  }
  const bodyWeight = () => clamp01(recs.reduce((s, r) => s + r.w, 0));
  const overlayWeight = (id) => { const r = recs.find((x) => x.role === 'overlay' && (!id || x.id === id)); return r ? r.w : 0; };
  // every one-shot still on screen (fading ones too): id, weight, seconds since it started, clip time, length
  const overlays = () => recs.filter((r) => r.role === 'overlay' && (r.w > 0 || r.target > 0)).map((r) => ({ id: r.id, w: r.w, t: r.t, clipT: r.held ? r.action.time : r.t0 + r.t, dur: r.dur, live: r.target > 0, run: r.run, held: !!r.held }));
  // lane TRANCE: end a held (looping) overlay, or any live one, and bring the idle back
  function stopOverlay(fade = 0.8) {
    let n = 0;
    for (const r of recs) if (r.role === 'overlay' && r.target > 0) { release(r, fade); n++; }
    if (n && baseR) { baseR.target = 1; baseR.fade = fade; }
    return n > 0;
  }

  return {
    update, playClip, setIdleSet, setState, playForEmote, playBody, bodyWeight, overlayWeight, overlays, stopOverlay, load, loadAll, indexReady, isBad,
    has: (id) => entries.has(id),
    isReady: (id) => ready.has(id),
    setFidgetPool(ids) { fidgetPool = Array.isArray(ids) && ids.length ? ids.slice() : null; if (fidgetNext && fidgetPool && !fidgetPool.includes(fidgetNext)) fidgetNext = null; return fidgetPool; },
    get state() { return state; },
    setFidgets(on) { fidgetsOn = !!on; return fidgetsOn; },
    list() { return [...entries.values()].map(({ id, kind, label, loop, duration, group, fidget, quality, note }) => ({ id, kind, label: label || id, loop: !!loop, duration: duration || (ready.get(id) && ready.get(id).duration) || null, group: group || null, fidget: !!fidget, quality: quality || null, note: note || null })); },
    info() { return { state, held, base: baseRec() && baseRec().id, overlay: overlayRec() && overlayRec().id, weights: recs.map((r) => `${r.id}:${r.w.toFixed(2)}`), nextSwitch: +nextSwitch.toFixed(1) }; },
    dispose() { for (const r of recs) r.action.stop(); recs.length = 0; baseR = null; for (const c of ready.values()) { try { mixer.uncacheClip(c); } catch {} } const pa = poseAction(); if (pa) pa.setEffectiveWeight(1); enabled = false; },
  };
}
