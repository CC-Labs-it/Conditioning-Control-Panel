import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import assert from 'node:assert/strict';
const source = readFileSync(process.env.CCP_BROWSER_SCRIPT_SOURCE || new URL('../../CCP.Avalonia/Platform/BrowserVideoSurface.cs', import.meta.url), 'utf8');
const script = source.slice(source.indexOf('"""') + 3, source.lastIndexOf('"""'));
function page(play = () => Promise.resolve(), primary = true, paused = false, extra = {}) {
  let now = 0, nextId = 0;
  const timers = new Map(), messages = [], listeners = new Map();
  const video = { paused: false, ended: false, currentTime: 0, duration: 20, play, pause() { this.paused = true; } };
  const window = { invokeCSharpAction: s => messages.push(JSON.parse(s)), addEventListener: (type, listener) => listeners.set(type, listener) };
  const schedule = (f, ms, repeat) => {
    const id = ++nextId;
    timers.set(id, { f, due: now + ms, period: repeat ? ms : 0 });
    return id;
  };
  new Function('c', 'document', 'window', 'performance', 'setTimeout', 'setInterval', 'clearInterval', script)(
    { url: 'http://localhost/video.mp4', volume: primary ? 0.5 : 0, id: 'test', primary, paused, ...extra },
    { body: { replaceChildren() {} }, createElement: () => video },
    window,
    { now: () => now }, (f, ms) => schedule(f, ms, false), (f, ms) => schedule(f, ms, true), id => timers.delete(id));
  return { video, messages, listeners, controls: window.ccpVideo, advance(ms) {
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
  p.listeners.get('contextmenu')({ preventDefault() { cancelled = true; } });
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

test('loopUntilMs replays a short clip until the minimum and accumulates playedMs', () => {
  let plays = 0;
  const p = page(() => { plays++; return Promise.resolve(); }, true, false, { loopUntilMs: 60000 });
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
  const p = page(() => { plays++; return Promise.resolve(); }, true, false,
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
  const p = page(() => { plays++; return Promise.resolve(); }, true, false,
    { loopUntilMs: 60000, fillUrls: ['http://localhost/b.mp4'] });
  p.video.played = { length: 1, start: () => 0, end: () => 20 }; p.video.currentTime = 20;
  p.controls.pause(); p.video.onended();
  assert.equal(plays, 1); assert.equal(p.video.src, 'http://localhost/video.mp4'); assert.deepEqual(p.messages, []);
  const lp = page(() => { loopPlays++; return Promise.resolve(); }, true, false, { loopUntilMs: 60000 });
  lp.video.played = { length: 1, start: () => 0, end: () => 20 }; lp.video.currentTime = 20;
  lp.controls.pause(); lp.video.onended();
  assert.equal(loopPlays, 1); assert.equal(lp.video.currentTime, 20); assert.deepEqual(lp.messages, []);
});

test('a load error under a host pause is still reported', () => {
  const p = page(() => Promise.resolve(), true, true);
  p.video.error = { code: 4 }; p.video.onerror();
  assert.deepEqual(p.messages, [{ type: 'error', code: 4, session: 'test' }]);
});
