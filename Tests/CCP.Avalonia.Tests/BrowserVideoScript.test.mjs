import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import assert from 'node:assert/strict';
const source = readFileSync(process.env.CCP_BROWSER_SCRIPT_SOURCE || new URL('../../CCP.Avalonia/Platform/BrowserVideoSurface.cs', import.meta.url), 'utf8');
const script = source.slice(source.indexOf('"""') + 3, source.lastIndexOf('"""'));
function page(play = () => Promise.resolve(), primary = true, paused = false, strict = false, mediaSession = undefined, blurBackground = false, onDraw = null, rate = 1, fadeMs = 0, extra = {}) {
  let now = 0, nextId = 0, rateAtSrc;
  const timers = new Map(), messages = [], listeners = new Map(), mediaHandlers = new Map(), draws = [], fills = [];
  const video = { paused: false, ended: false, currentTime: 0, duration: 20, readyState: 0, videoWidth: 640, videoHeight: 360, _src: '', loads: 0, play, pause() { this.paused = true; }, removeAttribute(name) { this[name] = ''; }, load() { this.loads++; },
    set src(u) { this._src = u; rateAtSrc = { defaultPlaybackRate: this.defaultPlaybackRate, playbackRate: this.playbackRate }; },
    get src() { return this._src; } };
  const frames = new Map();
  let nextFrame = 0;
  const session = mediaSession === undefined ? { setActionHandler(action, fn) { mediaHandlers.set(action, fn); } } : mediaSession;
  const window = { invokeCSharpAction: s => messages.push(JSON.parse(s)), navigator: session ? { mediaSession: session } : {}, addEventListener: (type, listener, capture) => { const prev = listeners.get(type); listeners.set(type, prev ? { listener: e => { prev.listener(e); listener(e); }, capture: prev.capture && capture } : { listener, capture }); },
    innerWidth: 1000, innerHeight: 800,
    requestAnimationFrame: f => { frames.set(++nextFrame, f); return nextFrame; }, cancelAnimationFrame: id => frames.delete(id) };
  const element = () => {
    const el = { style: {}, dataset: {}, children: [], classes: new Set(), parentNode: null,
      classList: { add: c => el.classes.add(c), remove: c => el.classes.delete(c), toggle: (c, on) => on ? el.classes.add(c) : el.classes.delete(c) },
      append: (...nodes) => nodes.forEach(n => { n.parentNode = el; el.children.push(n); }),
      remove() { if (el.parentNode) el.parentNode.children.splice(el.parentNode.children.indexOf(el), 1); el.parentNode = null; },
      closest: sel => { for (let n = el; n; n = n.parentNode) if (sel === '.attn' && n.className?.split(' ').includes('attn')) return n; return null; },
      getBoundingClientRect: () => ({ width: 200, height: 100 }) };
    return el;
  };
  let canvas = null;
  const ctx = { filter: '', fillStyle: '',
    drawImage(src, x, y, w, h) { if (onDraw) onDraw(); draws.push({ src, x, y, w, h, filter: this.filter }); },
    fillRect(x, y, w, h) { fills.push({ x, y, w, h, filter: this.filter, fillStyle: this.fillStyle }); } };
  const body = Object.assign(element(), { replaceChildren(...nodes) { body.children.length = 0; body.append(...nodes); } });
  const schedule = (f, ms, repeat) => {
    const id = ++nextId;
    timers.set(id, { f, due: now + ms, period: repeat ? ms : 0 });
    return id;
  };
  new Function('c', 'document', 'window', 'performance', 'setTimeout', 'setInterval', 'clearInterval', script)(
    { url: 'http://localhost/video.mp4', volume: primary ? 0.5 : 0, id: 'test', primary, paused, strict, blurBackground, rate, fadeMs, ...extra },
    { body, createElement: tag => tag === 'video' ? video : tag === 'canvas' ? (canvas = Object.assign(element(), { getContext: () => ctx })) : element() },
    window,
    { now: () => now }, (f, ms) => schedule(f, ms, false), (f, ms) => schedule(f, ms, true), id => timers.delete(id));
  return { video, canvas, draws, fills, messages, listeners, body, controls: window.ccpVideo, mediaHandlers,
    stage: body.children.find(n => n.id === 'stage'), rateAtSrc,
    pressMediaKey(action) {
      const h = mediaHandlers.get(action);
      if (typeof h === 'function') { h(); return; }
      if (action === 'pause' || action === 'stop') video.pause();
    },
    frame(ts) { const due = [...frames.values()]; frames.clear(); due.forEach(f => f(ts)); return due.length; },
    targets: () => body.children.find(n => n.id === 'attn').children, advance(ms) {
    const end = now + ms;
    for (;;) {
      const due = [...timers].filter(([, t]) => t.due <= end).sort((a, b) => a[1].due - b[1].due)[0];
      if (!due) break;
      const [id, t] = due;
      now = t.due;
      if (t.period) t.due += t.period; else timers.delete(id);
      t.f();
    }
    now = end;
  } };
}
test('only an interrupted mirror resumes, and a persistent interruption retires it', () => {
  let plays = 0;
  const p = page(async () => { plays++; }, false);
  const interrupt = () => { p.video.pause(); p.video.onpause(); };
  p.video.onplaying();
  interrupt();
  assert.equal(plays, 2);
  p.controls.pause(); interrupt();
  assert.equal(plays, 2);
  p.controls.resume();
  p.video.currentTime = 19.8; interrupt();
  assert.equal(plays, 3);
  p.video.currentTime = 4;
  p.advance(5100);
  for (let i=0; i<6; i++) interrupt();
  assert.equal(plays, 9);
  interrupt();
  assert.equal(p.messages.at(-1).code, 102);
  assert.equal(plays, 9);
  p.controls.stop(); interrupt();
  assert.equal(plays, 9);
  const primary = page(async () => { plays++; });
  primary.video.onplaying(); primary.video.pause(); primary.video.onpause();
  assert.equal(plays, 10);
});
test('no first frame reports file error 101 at ten seconds', () => {
  const p = page();
  p.advance(9999);
  assert.deepEqual(p.messages, []);
  p.advance(1);
  assert.deepEqual(p.messages, [{ type: 'error', code: 101, session: 'test' }]);
});
test('advancing frames keep playback healthy; a ten-second stall reports 100 once', () => {
  const p = page();
  p.video.onplaying();
  for (let frame = 1; frame <= 15; frame++) {
    p.video.currentTime = frame;
    p.advance(1000);
  }
  assert.deepEqual(p.messages.map(m => m.type), ['playing']);
  p.advance(9999);
  assert.equal(p.messages.length, 1);
  p.advance(1);
  assert.equal(p.messages.at(-1).code, 100);
  p.advance(30000);
  assert.equal(p.messages.length, 2);
});
test('pause and end do not count as stalls; resume gets a fresh deadline', () => {
  const p = page();
  p.video.onplaying();
  p.video.paused = true;
  p.advance(30000);
  p.video.paused = false;
  p.video.onplaying();
  p.advance(9999);
  assert.equal(p.messages.filter(m => m.type === 'error').length, 0);
  p.video.ended = true;
  p.video.onended();
  p.advance(30000);
  assert.equal(p.messages.at(-1).type, 'ended');
});
test('media errors retain their code; a rejected start without MediaError stays unclassified', async () => {
  const p = page();
  p.video.error = { code: 4 };
  p.video.onerror();
  assert.equal(p.messages.at(-1).code, 4);
  const rejected = page(() => Promise.reject(new Error('environmental failure')));
  await Promise.resolve();
  assert.equal(rejected.messages.at(-1).code, 0);
});
test('context menu is cancelled before native playback controls appear', () => {
  const p = page();
  let cancelled = false;
  p.listeners.get('contextmenu').listener({ preventDefault() { cancelled = true; } });
  assert.equal(cancelled, true);
});
test('controls pause, resume, seek, and change primary volume', () => {
  let plays = 0;
  const p = page(() => { plays++; return Promise.resolve(); });
  p.controls.pause();
  assert.equal(p.video.paused, true);
  p.controls.resume();
  assert.equal(plays, 2);
  p.controls.seek(2500);
  assert.equal(p.video.currentTime, 2.5);
  p.controls.seek(-1);
  assert.equal(p.video.currentTime, 0);
  p.controls.volume(2);
  assert.equal(p.video.volume, 1);
  assert.equal(p.video.muted, false);
  p.controls.volume(0);
  assert.equal(p.video.muted, true);
});
test('mirror stays muted when volume is changed', () => {
  const p = page(() => Promise.resolve(), false);
  p.controls.volume(1);
  assert.equal(p.video.volume, 0);
  assert.equal(p.video.muted, true);
});
test('a rejected resume reports an error to the host', async () => {
  let plays = 0;
  const p = page(() => ++plays === 1 ? Promise.resolve() : Promise.reject(new Error('resume failed')));
  p.controls.resume();
  await Promise.resolve();
  assert.deepEqual(p.messages.at(-1), { type: 'error', code: 0, session: 'test' });
});
test('pointerdown reports one click in capture phase without cancelling it', () => {
  const p = page();
  let cancelled = false;
  const handler = p.listeners.get('pointerdown');
  assert.equal(handler?.capture, true);
  handler.listener({ preventDefault() { cancelled = true; } });
  assert.deepEqual(p.messages, [{ type: 'click', session: 'test' }]);
  assert.equal(cancelled, false);
});
test('time messages include position, played ranges and pause state', () => {
  const p = page();
  p.video.currentTime = 8.25;
  p.video.paused = true;
  p.video.played = { length: 2, start: i => [1, 7][i], end: i => [3, 8.25][i] };
  p.video.ontimeupdate();
  assert.deepEqual(p.messages.at(-1), { type: 'time', ms: 8250, playedMs: 3250, paused: true, session: 'test' });
});
test('a host pause before the first frame holds the start clock and its AbortError is not a failure', async () => {
  let plays = 0;
  const abort = Object.assign(new Error('interrupted by pause'), { name: 'AbortError' });
  const p = page(() => ++plays === 1 ? Promise.reject(abort) : Promise.resolve());
  p.controls.pause();
  await Promise.resolve();
  p.advance(60000);
  assert.deepEqual(p.messages, []);
  p.controls.resume();
  assert.equal(plays, 2);
  p.advance(9999);
  assert.deepEqual(p.messages, []);
  p.advance(1);
  assert.deepEqual(p.messages, [{ type: 'error', code: 101, session: 'test' }]);
});
test('a page loaded under a host pause stays paused until resumed', () => {
  let plays = 0;
  const p = page(() => { plays++; return Promise.resolve(); }, true, true);
  p.advance(60000);
  assert.equal(plays, 0);
  assert.deepEqual(p.messages, []);
  p.controls.resume();
  assert.equal(plays, 1);
});
test('stop unloads the decoder, stops the watchdog and silences the page', () => {
  const p = page();
  assert.equal(p.video.src, 'http://localhost/video.mp4');
  p.controls.stop();
  assert.equal(p.video.paused, true);
  assert.equal(p.video.src, '');
  assert.equal(p.video.loads, 1);
  p.video.error = { code: 4 };
  p.video.onerror();
  p.advance(60000);
  assert.deepEqual(p.messages, []);
});
test('attention targets render text safely, bounce, and report moves only when asked', () => {
  const p = page();
  p.controls.attentionShow({ id: 'a', text: '<b>good girl</b>', xPct: 0, yPct: 0, vx: -100, vy: 0, reportMotion: true });
  p.controls.attentionShow({ id: 'a', text: 'replaced', xPct: 0, yPct: 0, vx: -100, vy: 0, reportMotion: true });
  const [target] = p.targets();
  assert.equal(p.targets().length, 1);
  assert.equal(target.children[0].children[0].children[0].textContent, 'replaced');
  assert.equal(target.style.transform, 'translate3d(80px,64px,0)');
  p.frame(1000);
  assert.equal(target.style.transform, 'translate3d(80px,64px,0)');
  assert.deepEqual(p.messages.at(-1), { type: 'attentionMove', id: 'a', xPct: 0.08, yPct: 0.08, wPct: 0.2, hPct: 0.125, session: 'test' });
  p.controls.attentionShow({ id: 'quiet', xPct: 1, yPct: 1 });
  p.frame(1100);
  assert.equal(p.messages.filter(m => m.id === 'quiet').length, 0);
  p.controls.attentionHide({ id: 'a' });
  p.controls.attentionHide({ id: 'quiet' });
  assert.equal(p.targets().length, 0);
  assert.equal(p.frame(1200), 1);
  assert.equal(p.frame(1300), 0);
});
test('a target press is reported once, stops there, and waits for the host to hide it', () => {
  const p = page();
  p.controls.attentionShow({ id: '7', text: 'tap' });
  const [target] = p.targets();
  let stopped = 0;
  const press = { target: target.children[0], preventDefault() {}, stopPropagation() { stopped++; } };
  p.listeners.get('pointerdown').listener(press);
  p.listeners.get('pointerdown').listener(press);
  assert.deepEqual(p.messages.filter(m => m.type === 'attentionClick'), [{ type: 'attentionClick', id: '7', session: 'test' }]);
  assert.equal(stopped, 2);
  assert.equal(p.targets().length, 1);
  p.controls.attentionHide({ id: '7', fade: true });
  assert.equal(target.classes.has('gone'), true);
  p.advance(400);
  assert.equal(p.targets().length, 0);
});
test('a host pause freezes attention targets in place until resume', () => {
  const p = page();
  p.controls.attentionShow({ id: 'a', xPct: 0.5, yPct: 0.5 });
  const [target] = p.targets();
  p.controls.pause();
  assert.equal(p.body.classes.has('attn-paused'), true);
  const frozen = target.style.transform;
  assert.equal(p.frame(5000), 0);
  assert.equal(target.style.transform, frozen);
  p.controls.resume();
  assert.equal(p.body.classes.has('attn-paused'), false);
  p.frame(6000);
  assert.notEqual(target.style.transform, frozen);
});
test('a page loaded under a host pause starts with attention frozen', () => {
  const p = page(() => Promise.resolve(), true, true);
  assert.equal(p.body.classes.has('attn-paused'), true);
  p.controls.attentionShow({ id: 'a' });
  assert.equal(p.frame(1000), 0);
});

test('gentle visuals sets playback rate before src and clamps out-of-range rates to 1', () => {
  const slowed = page(() => Promise.resolve(), true, false, false, undefined, false, null, 0.5, 0);
  assert.deepEqual(slowed.rateAtSrc, { defaultPlaybackRate: 0.5, playbackRate: 0.5 });
  assert.equal(slowed.stage.style.opacity, '');
  assert.equal(slowed.stage.style.transition, '');
  for (const bad of [0, -0.5, 1, 1.5, NaN, undefined]) {
    const normal = page(() => Promise.resolve(), true, false, false, undefined, false, null, bad, 0);
    assert.deepEqual(normal.rateAtSrc, { defaultPlaybackRate: 1, playbackRate: 1 });
  }
});

test('gentle visuals fades the stage in from black on first playing and leaves attention outside the fade', () => {
  const p = page(() => Promise.resolve(), true, false, false, undefined, false, null, 1, 750);
  assert.equal(p.stage.style.opacity, '0');
  assert.equal(p.stage.style.transition, '');
  assert.notEqual(p.body.children.find(n => n.id === 'attn').parentNode, p.stage);
  p.video.onplaying();
  assert.equal(p.stage.style.transition, 'opacity 750ms linear');
  assert.equal(p.stage.style.opacity, '1');
  p.stage.style.transition = 'kept';
  p.video.onplaying();
  p.advance(5000);
  assert.equal(p.stage.style.transition, 'kept');
});

test('gentle visuals reveals the stage at the three-second backstop when playing never arrives', () => {
  const p = page(() => Promise.resolve(), true, false, false, undefined, false, null, 0.75, 500);
  assert.equal(p.stage.style.opacity, '0');
  p.advance(2999);
  assert.equal(p.stage.style.opacity, '0');
  p.advance(1);
  assert.equal(p.stage.style.transition, 'opacity 500ms linear');
  assert.equal(p.stage.style.opacity, '1');
});

test('strict mode blocks media-key pauses while host pause and stop still control playback', () => {
  const actions = ['play', 'pause', 'stop', 'seekbackward', 'seekforward', 'seekto', 'previoustrack', 'nexttrack'];
  let plays = 0;
  const p = page(function () { plays++; this.paused = false; return Promise.resolve(); }, true, false, true);
  p.video.onplaying();
  for (const action of actions) assert.equal(typeof p.mediaHandlers.get(action), 'function');
  p.pressMediaKey('pause');
  p.pressMediaKey('stop');
  assert.equal(p.video.paused, false);
  p.controls.pause();
  assert.equal(p.video.paused, true);
  assert.equal(typeof p.mediaHandlers.get('pause'), 'function');
  p.controls.resume();
  assert.equal(p.video.paused, false);
  assert.equal(plays, 2);
  p.controls.stop();
  assert.equal(p.video.paused, true);
  for (const action of actions) assert.equal(p.mediaHandlers.get(action), null);
  p.advance(30000);
  assert.deepEqual(p.messages.map(m => m.type), ['playing']);
  const mirror = page(() => Promise.resolve(), false, false, true);
  mirror.pressMediaKey('pause');
  assert.equal(mirror.video.paused, false);
});

test('non-strict leaves media keys open and partial or missing mediaSession never breaks playback', () => {
  const normal = page(() => Promise.resolve(), true, false, false);
  assert.equal(normal.mediaHandlers.size, 0);
  normal.pressMediaKey('pause');
  assert.equal(normal.video.paused, true);
  const partialHandlers = new Map();
  const partial = page(() => Promise.resolve(), true, false, true, {
    setActionHandler(action, fn) {
      if (action === 'seekto') throw new TypeError('unsupported');
      partialHandlers.set(action, fn);
    },
  });
  assert.equal(typeof partialHandlers.get('pause'), 'function');
  assert.equal(partialHandlers.size, 7);
  partial.controls.stop();
  assert.equal(partialHandlers.get('pause'), null);
  let played = 0;
  const oldRuntime = page(() => { played++; return Promise.resolve(); }, true, false, true, null);
  assert.equal(played, 1);
  oldRuntime.controls.stop();
  assert.equal(oldRuntime.video.paused, true);
});

test('blurred background stays hidden and never paints when disabled', () => {
  const p = page(() => Promise.resolve(), true, false, false, undefined, false);
  p.video.readyState = 4; p.video.videoWidth = 100; p.video.videoHeight = 200;
  p.advance(1000);
  assert.equal(p.body.classes.has('has-bg'), false);
  assert.equal(p.draws.length, 0);
});

test('blurred background cover-fits the video into the tiny canvas, holds when paused, repaints on seek, and clears on error', () => {
  const p = page(() => Promise.resolve(), true, false, false, undefined, true);
  assert.equal(p.body.classes.has('has-bg'), true);
  assert.equal(p.canvas?.id, 'bg');
  assert.deepEqual([p.canvas.width, p.canvas.height], [96, 54]);
  assert.equal(p.stage.children[0], p.canvas);   // both sit inside the gentle-visuals fade stage
  assert.equal(p.stage.children[1], p.video);
  p.advance(320);
  assert.equal(p.draws.length, 0);
  p.video.readyState = 2; p.video.videoWidth = 100; p.video.videoHeight = 200; p.video.currentTime = 1;
  p.advance(160);
  assert.deepEqual(p.draws, [{ src: p.video, x: -6, y: -81, w: 108, h: 216, filter: 'blur(2px) brightness(0.7)' }]);
  p.controls.pause();
  p.advance(640);
  assert.equal(p.draws.length, 1);
  p.controls.seek(5000);
  p.advance(160);
  assert.equal(p.draws.length, 2);
  p.advance(320);
  assert.equal(p.draws.length, 2);
  p.video.error = { code: 3 };
  p.video.onerror();
  assert.deepEqual(p.fills.at(-1), { x: 0, y: 0, w: 96, h: 54, filter: 'none', fillStyle: '#000' });
  p.video.paused = false; p.video.currentTime = 6;
  p.advance(640);
  assert.equal(p.draws.length, 2);
});

test('blurred background paint failure falls back to black without failing playback', () => {
  const p = page(() => Promise.resolve(), true, false, false, undefined, true, () => { throw new Error('tainted'); });
  p.video.readyState = 4; p.video.videoWidth = 100; p.video.videoHeight = 200;
  p.advance(160);
  assert.equal(p.body.classes.has('has-bg'), false);
  assert.deepEqual(p.fills.at(-1), { x: 0, y: 0, w: 96, h: 54, filter: 'none', fillStyle: '#000' });
  assert.deepEqual(p.messages, []);
  p.advance(640);
  assert.equal(p.fills.length, 1);
});


test('loopUntilMs replays a short clip until the minimum and accumulates playedMs', () => {
  let plays = 0;
  const p = page(() => { plays++; return Promise.resolve(); }, true, false, false, undefined, false, null, 1, 0, { loopUntilMs: 60000 });
  p.video.played = { length: 1, start: () => 0, end: () => 20 };
  p.video.currentTime = 20; p.video.onended();
  assert.equal(plays, 2); assert.equal(p.video.currentTime, 0); assert.deepEqual(p.messages, []);
  p.video.currentTime = 5; p.video.ontimeupdate();
  assert.equal(p.messages.at(-1).playedMs, 25000);
  p.video.currentTime = 20; p.video.onended();
  assert.equal(plays, 3); assert.equal(p.messages.filter(m => m.type === 'ended').length, 0);
  p.video.currentTime = 20; p.video.onended();
  assert.equal(plays, 3); assert.equal(p.messages.at(-2).type, 'time'); assert.equal(p.messages.at(-2).playedMs, 60000);
  assert.equal(p.messages.at(-1).type, 'ended');
});

test('fillUrls steps through planned clips, suppresses fill meta, and ends cleanly on fill error', () => {
  let plays = 0;
  const p = page(() => { plays++; return Promise.resolve(); }, true, false, false, undefined, false, null, 1, 0,
    { loopUntilMs: 60000, fillUrls: ['http://localhost/b.mp4', 'http://localhost/c.mp4'] });
  p.video.played = { length: 1, start: () => 0, end: () => 25 };
  p.video.currentTime = 25; p.video.onended();
  assert.equal(p.video.src, 'http://localhost/b.mp4'); assert.equal(plays, 2);
  p.video.duration = 15; p.video.onloadedmetadata();
  assert.equal(p.messages.filter(m => m.type === 'meta').length, 0);
  p.video.currentTime = 20; p.video.onended();
  assert.equal(p.video.src, 'http://localhost/c.mp4'); assert.equal(plays, 3);
  p.video.error = { code: 4 }; p.video.onerror();
  assert.deepEqual(p.messages.map(m => m.type), ['time', 'ended']);
});

test('stop (host pause) during loop or fill suppresses replay, next src, and ended', () => {
  let plays = 0, loopPlays = 0;
  const p = page(() => { plays++; return Promise.resolve(); }, true, false, false, undefined, false, null, 1, 0,
    { loopUntilMs: 60000, fillUrls: ['http://localhost/b.mp4'] });
  p.video.played = { length: 1, start: () => 0, end: () => 20 }; p.video.currentTime = 20;
  p.controls.pause(); p.video.onended();
  assert.equal(plays, 1); assert.equal(p.video.src, 'http://localhost/video.mp4'); assert.deepEqual(p.messages, []);
  const lp = page(() => { loopPlays++; return Promise.resolve(); }, true, false, false, undefined, false, null, 1, 0, { loopUntilMs: 60000 });
  lp.video.played = { length: 1, start: () => 0, end: () => 20 }; lp.video.currentTime = 20;
  lp.controls.pause(); lp.video.onended();
  assert.equal(loopPlays, 1); assert.equal(lp.video.currentTime, 20); assert.deepEqual(lp.messages, []);
});

test('a load error under a host pause is still reported', () => {
  const p = page(() => Promise.resolve(), true, true);
  p.video.error = { code: 4 }; p.video.onerror();
  assert.deepEqual(p.messages, [{ type: 'error', code: 4, session: 'test' }]);
});
