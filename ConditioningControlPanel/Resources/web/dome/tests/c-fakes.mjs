/* Small fakes shared by lane C's node tests (dome/tests/c-*.test.mjs): an AudioContext that records what the
 * sound code asks of it, a dome-like xr session object and a plain localStorage. Nothing here can say how anything
 * sounds; it only proves the numbers and the wiring. */

export class FakeParam {
  constructor(v = 0) { this.value = v; this.calls = []; }
  cancelScheduledValues(t) { this.calls.push(['cancel', t]); }
  setValueAtTime(v, t) { this.calls.push(['set', v, t]); this.value = v; }
  linearRampToValueAtTime(v, t) { this.calls.push(['ramp', v, t]); this.target = v; this.until = t; }
  exponentialRampToValueAtTime(v, t) { this.calls.push(['exp', v, t]); this.target = v; this.until = t; }
  setTargetAtTime(v, t, k) { this.calls.push(['target', v, t, k]); this.target = v; }
  /** The last ramp: [to, seconds after `from`]. */
  lastRamp(from = 0) { const r = [...this.calls].reverse().find((c) => c[0] === 'ramp' || c[0] === 'exp'); return r ? [r[1], +(r[2] - from).toFixed(6)] : null; }
}

let nodeId = 0;
export class FakeNode {
  constructor(kind, ctx) { this.kind = kind; this.ctx = ctx; this.id = ++nodeId; this.out = new Set(); this.listeners = {}; }
  connect(n) { this.out.add(n); return n; }
  disconnect(n) { if (n === undefined) this.out.clear(); else this.out.delete(n); }
  addEventListener(t, f) { (this.listeners[t] ||= []).push(f); }
  fire(t) { for (const f of this.listeners[t] || []) f(); if (typeof this['on' + t] === 'function') this['on' + t](); }
}

export function fakeCtx() {
  const made = [];
  const mk = (kind, extra) => { const n = Object.assign(new FakeNode(kind, ctx), extra || {}); made.push(n); return n; };
  const ctx = {
    currentTime: 0, state: 'running', sampleRate: 48000, made,
    destination: new FakeNode('destination'),
    listener: Object.fromEntries(['positionX', 'positionY', 'positionZ', 'forwardX', 'forwardY', 'forwardZ', 'upX', 'upY', 'upZ'].map((k) => [k, new FakeParam(k === 'forwardZ' ? -1 : k === 'upY' ? 1 : 0)])),
    resume() { this.state = 'running'; return Promise.resolve(); },
    createGain: () => mk('gain', { gain: new FakeParam(1) }),
    createDynamicsCompressor: () => mk('compressor', { threshold: new FakeParam(), knee: new FakeParam(), ratio: new FakeParam(), attack: new FakeParam(), release: new FakeParam() }),
    createPanner: () => mk('panner', { positionX: new FakeParam(), positionY: new FakeParam(), positionZ: new FakeParam(), panningModel: 'HRTF' }),
    createStereoPanner: () => mk('stereo', { pan: new FakeParam() }),
    createOscillator: () => mk('osc', { frequency: new FakeParam(440), type: 'sine', started: false, stopped: false, start() { this.started = true; }, stop() { this.stopped = true; } }),
    createChannelMerger: () => mk('merger'),
    createBiquadFilter: () => mk('biquad', { frequency: new FakeParam(350), Q: new FakeParam(1), type: 'lowpass' }),
    createBufferSource: () => mk('buffer', { buffer: null, playbackRate: new FakeParam(1), started: false, start() { this.started = true; }, stop() {} }),
    createMediaElementSource: (el) => mk('media', { el }),
    decodeAudioData: (ab) => Promise.resolve({ duration: 0.3, from: ab }),
  };
  return ctx;
}

/** All nodes of a kind the code made. */
export const madeOf = (ctx, kind) => ctx.made.filter((n) => n.kind === kind);

export function fakeStorage() {
  const m = new Map();
  return { getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => m.set(k, String(v)), removeItem: (k) => m.delete(k), map: m };
}

/** A minimal xr session: on/emit, head and rig with identity matrices. */
export function fakeXr() {
  const ls = {};
  const ident = () => ({ elements: [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1] });
  const xr = {
    presenting: true,
    head: { matrixWorld: ident(), position: { x: 0, y: 0, z: 0 }, quaternion: { x: 0, y: 0, z: 0, w: 1 } },
    rig: { matrixWorld: ident() },
    on(ev, fn) { (ls[ev] ||= new Set()).add(fn); return () => ls[ev].delete(fn); },
    emit(ev, a) { for (const f of [...(ls[ev] || [])]) f(a); },
    count: (ev) => (ls[ev] ? ls[ev].size : 0),
    haptic() { return 0; },
    addRayTarget() { return () => {}; },
  };
  return xr;
}
