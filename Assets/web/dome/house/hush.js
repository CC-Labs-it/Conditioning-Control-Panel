/* ============================================================================
 * dome/house/hush.js - every <video> and <audio> of the page held still while
 * the house is paused, and a sleeping mode's own held until it wakes (lane
 * HOUSE), and since lane SMOOTH (2026-12-10) the sound ducked and the video
 * pictures slowed on the way there.
 *
 * The house pauses videos on the big screen, clips on the walls, the dome's
 * lo-fi and voices: elements that many lanes make and never hand round. So the
 * house watches the one door they all go through, HTMLMediaElement.play: every
 * element that is asked to play is remembered (weakly, so a dropped one is
 * freed), with the mode that asked first (owner(), the keeper's reading of who
 * is calling: 'drift', 'cut' or null for the room), and
 *   freeze()       pauses every remembered element that is playing and holds
 *                  any play() asked for while frozen (the call answers at once
 *                  and the element starts on thaw), so a lane that restarts
 *                  its clip does not undo the pause
 *   thaw()         plays again exactly the elements freeze stopped or held,
 *                  where they stood (a sleeping mode's stay held)
 *   sleep(owner)   the same, for one mode's elements only, while it sleeps
 *   wake(owner)    plays that mode's held elements again (unless frozen)
 * A pause() a lane asks for itself while an element is held lets it go: it is
 * not played again. Frozen in place, never unloaded or wound back.
 *
 * Lane SMOOTH: the pause clock (house/still.js) eases the room to a stop
 * before it freezes, and asks three more things of the hush each frame:
 *   setDuck(g)     the page's sound at g (0..1) of what the lanes and the
 *                  player set. Through two more doors: every AudioNode that
 *                  connects to an AudioContext's destination is given a duck
 *                  gain in front of the destination instead (one per context),
 *                  and an element that plays without Web Audio (one never
 *                  handed to createMediaElementSource) has its volume scaled.
 *                  The volume a lane or the player set is never lost:
 *                  el.volume reads back what was set, and at g = 1 the element
 *                  plays at exactly that volume again; the duck gain is a node
 *                  of its own and never one of the lanes' or the player's
 *                  levels.
 *   setSlow(k)     every remembered element plays at k (0..1] of the rate a
 *                  lane set (el.playbackRate reads the rate it really plays
 *                  at, which the cut game's track clock needs); at k = 1 the
 *                  rate the lane set, exactly.
 *   settleDuck()   the duck gains set to the duck level exactly (setDuck eases
 *                  them, which only comes close).
 *
 * Lane RAYHUM (pass 16): the house's hum (house/hum.js) steps aside whenever
 * another sound plays, and the hush is where every sound passes, so:
 *   others({ except })  { playing, rms }: playing = remembered elements that
 *                  play now, unmuted, at a volume above 0 (wall clips are
 *                  muted and never count); rms = the loudest running
 *                  context's level after its duck gain (an AnalyserNode the
 *                  hush hangs on each duck gain), the context `except` (the
 *                  hum's own) and suspended ones left out.
 *
 * Pass 19 (lane COMET): keep(ctx) leaves one context out of the duck (and so
 *                  out of others()): the menu shots' pops (house/menuShots.js)
 *                  sound in the options and the niche list while the room is
 *                  held; a context kept before its first connect never gets a
 *                  duck gain.
 *
 * installHush({ proto, owner, audioNode, audioCtx }) patches proto.play,
 * proto.pause, proto.volume and proto.playbackRate (HTMLMediaElement.prototype
 * by default; a fake in node tests), AudioNode.prototype.connect / disconnect
 * and AudioContext.prototype.createMediaElementSource once, and returns
 * { freeze(), thaw(), sleep(o), wake(o), setDuck(g), setSlow(k), settleDuck(),
 * frozen, duck, slow, stats(), dispose() }; dispose puts every one back.
 * ==========================================================================*/

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);
const DUCK_TAU_S = 0.03;

/** An accessor property on a prototype chain: { get, set, d } or null. */
function accessorOf(proto, key) {
  for (let p = proto; p; p = Object.getPrototypeOf(p)) {
    const d = Object.getOwnPropertyDescriptor(p, key);
    if (d) return d.get && d.set ? { get: d.get, set: d.set, d } : null;
  }
  return null;
}

/** Whether a node is an AudioContext's own destination (an offline context's is left alone). */
function isLiveDestination(node) {
  const c = node && node.context;
  return !!(c && c.destination === node && typeof c.startRendering !== 'function');
}

export function installHush({ proto = (typeof HTMLMediaElement !== 'undefined' ? HTMLMediaElement.prototype : null), Ref = (typeof WeakRef !== 'undefined' ? WeakRef : null), owner = () => null,
  audioNode = (typeof AudioNode !== 'undefined' ? AudioNode.prototype : null),
  audioCtx = (typeof AudioContext !== 'undefined' ? AudioContext.prototype : null),
  tauS = DUCK_TAU_S } = {}) {
  if (!proto || typeof proto.play !== 'function') {
    return { freeze() {}, thaw() {}, sleep() {}, wake() {}, setDuck() {}, setSlow() {}, settleDuck() {}, keep() {}, get frozen() { return false; }, duck: 1, slow: 1, stats: () => ({ off: true }), dispose() {} };
  }
  const origPlay = proto.play;
  const origPause = typeof proto.pause === 'function' ? proto.pause : null;
  const known = new Set();   // WeakRef (or the element itself without WeakRef)
  const ownerOf = new WeakMap();
  const held = new Set();    // elements to play again on thaw / wake
  const asleep = new Set();  // owners asleep now
  let frozen = false;
  let selfPause = false;
  let duck = 1, slow = 1;
  const counts = { freezes: 0, paused: 0, heldPlays: 0, replayed: 0, sleeps: 0, letGo: 0, ducks: 0, slows: 0, routed: 0 };
  const deref = (r) => (Ref && r instanceof Ref ? r.deref() : r);
  function remember(el) {
    if (ownerOf.has(el)) return;
    let o = null;
    try { o = owner() || null; } catch (e) { o = null; }
    ownerOf.set(el, o);
    known.add(Ref ? new Ref(el) : el);
  }
  const sleeping = (el) => { const o = ownerOf.get(el); return o != null && asleep.has(o); };
  function play(...args) {
    remember(this);
    if (frozen || sleeping(this)) { held.add(this); counts.heldPlays++; return Promise.resolve(); }
    return origPlay.apply(this, args);
  }
  function pause(...args) {
    if (!selfPause && held.delete(this)) counts.letGo++;
    return origPause.apply(this, args);
  }
  proto.play = play;
  if (origPause) proto.pause = pause;

  // ---- lane SMOOTH: the volume and the rate a lane set, kept beside what the element really does ----
  const routed = new WeakSet();          // elements whose sound goes through Web Audio (ducked there)
  const wantVol = new WeakMap();         // element -> the volume a lane or the player set
  const wantRate = new WeakMap();        // element -> the rate a lane set
  const own = { volume: Object.getOwnPropertyDescriptor(proto, 'volume'), playbackRate: Object.getOwnPropertyDescriptor(proto, 'playbackRate') };
  const vol = accessorOf(proto, 'volume');
  const rate = accessorOf(proto, 'playbackRate');
  if (vol) {
    Object.defineProperty(proto, 'volume', {
      configurable: true, enumerable: !!vol.d.enumerable,
      get() { return wantVol.has(this) ? wantVol.get(this) : vol.get.call(this); },
      set(v) {
        vol.set.call(this, v);   // an out-of-range value throws here, as it always did, and is not kept
        wantVol.set(this, vol.get.call(this));
        if (duck !== 1 && !routed.has(this)) vol.set.call(this, wantVol.get(this) * duck);
      },
    });
  }
  if (rate) {
    Object.defineProperty(proto, 'playbackRate', {
      configurable: true, enumerable: !!rate.d.enumerable,
      get() { return rate.get.call(this); },
      set(v) {
        rate.set.call(this, v);
        wantRate.set(this, rate.get.call(this));
        if (slow !== 1) { try { rate.set.call(this, wantRate.get(this) * slow); } catch (e) { /* under the browser's floor: the rate it was set to stands */ } }
      },
    });
  }
  function applyVol(el) {
    if (!vol || routed.has(el)) return;
    if (!wantVol.has(el)) { if (duck === 1) return; wantVol.set(el, vol.get.call(el)); }
    try { vol.set.call(el, duck === 1 ? wantVol.get(el) : wantVol.get(el) * duck); } catch (e) { /* keep going */ }
  }
  function applyRate(el) {
    if (!rate) return;
    if (!wantRate.has(el)) { if (slow === 1) return; wantRate.set(el, rate.get.call(el)); }
    try { rate.set.call(el, slow === 1 ? wantRate.get(el) : wantRate.get(el) * slow); } catch (e) { /* under the browser's floor */ }
  }
  const each = (fn) => { for (const r of [...known]) { const el = deref(r); if (!el) { known.delete(r); continue; } fn(el); } };

  // ---- lane SMOOTH: one duck gain in front of each AudioContext's destination ----
  const duckNodes = new Map();   // context -> GainNode (the contexts are few and live as long as the page)
  const kept = new WeakSet();    // pass 19: contexts left out of the duck
  const meters = new Map();      // lane RAYHUM: context -> { a: AnalyserNode after its duck gain, buf }
  const origConnect = audioNode && typeof audioNode.connect === 'function' ? audioNode.connect : null;
  const origDisconnect = audioNode && typeof audioNode.disconnect === 'function' ? audioNode.disconnect : null;
  const origSource = audioCtx && typeof audioCtx.createMediaElementSource === 'function' ? audioCtx.createMediaElementSource : null;
  function duckFor(ctx) {
    let g = duckNodes.get(ctx);
    if (g) return g;
    g = ctx.createGain();
    g.gain.value = duck;
    origConnect.call(g, ctx.destination);
    duckNodes.set(ctx, g);
    if (typeof ctx.createAnalyser === 'function') {
      try { const a = ctx.createAnalyser(); a.fftSize = 512; origConnect.call(g, a); meters.set(ctx, { a, buf: new Float32Array(a.fftSize) }); } catch (e) { /* no meter: its sound never ducks the hum */ }
    }
    return g;
  }
  function connect(dest, ...rest) {
    if (isLiveDestination(dest) && !kept.has(dest.context) && this !== duckNodes.get(dest.context)) {
      let g = null;
      try { g = duckFor(dest.context); } catch (e) { g = null; }
      if (g) { origConnect.call(this, g, ...rest); return dest; }
    }
    return origConnect.call(this, dest, ...rest);
  }
  function disconnect(...args) {
    const dest = args[0];
    if (isLiveDestination(dest) && duckNodes.has(dest.context) && this !== duckNodes.get(dest.context)) {
      return origDisconnect.call(this, duckNodes.get(dest.context), ...args.slice(1));
    }
    return origDisconnect.apply(this, args);
  }
  function createMediaElementSource(el, ...rest) {
    const node = origSource.call(this, el, ...rest);
    if (el && !routed.has(el)) {
      routed.add(el);
      counts.routed++;
      if (vol && wantVol.has(el)) { try { vol.set.call(el, wantVol.get(el)); } catch (e) { /* fine */ } }   // its duck is the context's now
    }
    return node;
  }
  if (origConnect) audioNode.connect = connect;
  if (origDisconnect) audioNode.disconnect = disconnect;
  if (origSource) audioCtx.createMediaElementSource = createMediaElementSource;

  function stop(match) {
    each((el) => {
      if (!match(el)) return;
      if (!el.paused && !el.ended) {
        selfPause = true;
        try { el.pause(); held.add(el); counts.paused++; } catch (e) { /* keep going */ } finally { selfPause = false; }
      }
    });
  }
  function replay(match) {
    for (const el of [...held]) {
      if (!match(el)) continue;
      held.delete(el);
      try { const p = origPlay.call(el); counts.replayed++; if (p && p.catch) p.catch(() => {}); } catch (e) { /* one refusal never stops the rest */ }
    }
  }

  return {
    freeze() {
      if (frozen) return;
      frozen = true;
      counts.freezes++;
      stop(() => true);
    },
    thaw() {
      if (!frozen) return;
      frozen = false;
      replay((el) => !sleeping(el));
    },
    sleep(o) {
      if (o == null || asleep.has(o)) return;
      asleep.add(o);
      counts.sleeps++;
      stop((el) => ownerOf.get(el) === o);
    },
    wake(o) {
      if (!asleep.delete(o) || frozen) return;
      replay((el) => ownerOf.get(el) === o);
    },
    /** The page's sound at g of what was set (lane SMOOTH): eased on the duck gains, exact on the elements. */
    setDuck(g) {
      g = clamp01(Number(g));
      if (!Number.isFinite(g) || g === duck) return;
      duck = g;
      counts.ducks++;
      each(applyVol);
      for (const [ctx, node] of duckNodes) {
        try { node.gain.setTargetAtTime(g, ctx.currentTime || 0, tauS); } catch (e) { try { node.gain.value = g; } catch (err) { /* fine */ } }
      }
    },
    /** The duck gains set to the duck level exactly (once the ease has come close). */
    settleDuck() {
      for (const [ctx, node] of duckNodes) {
        try { const t = ctx.currentTime || 0; node.gain.cancelScheduledValues(t); node.gain.setValueAtTime(duck, t); } catch (e) { try { node.gain.value = duck; } catch (err) { /* fine */ } }
      }
    },
    /** Every remembered element at k of the rate its lane set (lane SMOOTH); exactly that rate at k = 1. */
    setSlow(k) {
      k = Number(k);
      if (!(k > 0)) k = 1;
      k = Math.min(1, k);
      if (k === slow) return;
      slow = k;
      counts.slows++;
      each(applyRate);
    },
    /** Lane RAYHUM: what else sounds now, for the hum: elements that play aloud, and the loudest context but `except`. */
    others({ except = null } = {}) {
      let playing = 0, rms = 0;
      each((el) => {
        let v = 1;
        try { v = vol ? (wantVol.has(el) ? wantVol.get(el) : vol.get.call(el)) : 1; } catch (e) { v = 1; }
        if (!el.paused && !el.ended && !el.muted && v > 0) playing++;
      });
      for (const [ctx, m] of meters) {
        if (ctx === except || ctx.state !== 'running') continue;
        try {
          m.a.getFloatTimeDomainData(m.buf);
          let s = 0;
          for (let i = 0; i < m.buf.length; i++) s += m.buf[i] * m.buf[i];
          rms = Math.max(rms, Math.sqrt(s / m.buf.length));
        } catch (e) { /* one meter fails, the rest still count */ }
      }
      return { playing, rms };
    },
    /** Pass 19: leave this context out of the duck (call it before the context's first connect). */
    keep(ctx) { if (ctx && typeof ctx === 'object') { kept.add(ctx); counts.kept = (counts.kept || 0) + 1; } },
    get frozen() { return frozen; },
    get duck() { return duck; },
    get slow() { return slow; },
    stats: () => ({ frozen, asleep: [...asleep], known: known.size, held: held.size, duck: +duck.toFixed(3), slow: +slow.toFixed(3), contexts: duckNodes.size, ...counts }),
    dispose() {
      if (proto.play === play) proto.play = origPlay;
      if (origPause && proto.pause === pause) proto.pause = origPause;
      if (duck !== 1) { duck = 1; each(applyVol); }
      if (slow !== 1) { slow = 1; each(applyRate); }
      for (const k of ['volume', 'playbackRate']) {
        if (!(k === 'volume' ? vol : rate)) continue;
        try { if (own[k]) Object.defineProperty(proto, k, own[k]); else delete proto[k]; } catch (e) { /* fine */ }
      }
      if (origConnect && audioNode.connect === connect) audioNode.connect = origConnect;
      if (origDisconnect && audioNode.disconnect === disconnect) audioNode.disconnect = origDisconnect;
      if (origSource && audioCtx.createMediaElementSource === createMediaElementSource) audioCtx.createMediaElementSource = origSource;
      for (const [, node] of duckNodes) { try { node.gain.value = 1; } catch (e) { /* fine */ } }
      held.clear(); known.clear(); asleep.clear(); meters.clear(); frozen = false;
    },
  };
}
