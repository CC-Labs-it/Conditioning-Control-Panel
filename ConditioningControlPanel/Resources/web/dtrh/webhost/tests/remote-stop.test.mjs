// Lane DESCENT-PANIC (2026-12-11): the CCP app's stop in the Descent (webhost/remoteStop.js) on the house's own
// rules (engine/xr/remote.js). Node only: fake fetch, timers, media elements, audio contexts and page.
import test from 'node:test';
import assert from 'node:assert/strict';
import { installRemoteStop, createMediaDoor, STOP_LINE, LINE_ID } from '../remoteStop.js';
import { createRemote, REMOTE } from '../../engine/xr/remote.js';

const res = (status, body, headers = {}) => ({ status, ok: status >= 200 && status < 300, json: async () => body, headers: { get: (k) => headers[k.toLowerCase()] ?? null } });
const tick = () => new Promise((r) => setTimeout(r, 0));

function memStore() { const m = new Map(); return { getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => m.set(k, String(v)), removeItem: (k) => m.delete(k) }; }
function timers() {
  const q = [];
  return {
    q,
    setTimer: (fn, ms) => { const h = { fn, ms }; q.push(h); return h; },
    clearTimer: (h) => { const i = q.indexOf(h); if (i >= 0) q.splice(i, 1); },
    async run() { const h = q.shift(); await h.fn(); await tick(); return h.ms; },
    next: () => (q[0] ? q[0].ms : null),
  };
}

/** A media element class and an audio context class with the browser's shape, on prototypes the door patches. */
function fakeAudio() {
  class El {
    constructor(name) { this.name = name; this.paused = true; this.plays = 0; }
    play() { this.paused = false; this.plays++; return Promise.resolve(); }
    pause() { this.paused = true; }
  }
  class Ctx {
    constructor() { this.state = 'running'; this.resumes = 0; this.suspends = 0; }
    resume() { this.state = 'running'; this.resumes++; return Promise.resolve(); }
    suspend() { this.state = 'suspended'; this.suspends++; return Promise.resolve(); }
  }
  class Node { constructor(ctx) { this.context = ctx; } connect(d) { return d; } }
  return { El, Ctx, Node };
}

/** The page: an EventTarget window, a body that takes the line, presses the player makes. */
function fakePage() {
  const win = new EventTarget();
  const holds = [];
  win.addEventListener('dtrh:hold', (e) => holds.push(e.detail));
  const kids = [];
  const make = (tag) => {
    const attrs = {};
    return { tagName: tag.toUpperCase(), style: {}, hidden: false, textContent: '', id: '', setAttribute: (k, v) => { attrs[k] = v; }, attrs };
  };
  const doc = { body: { appendChild: (el) => kids.push(el) }, createElement: make, querySelectorAll: () => [] };
  const press = (type = 'pointerdown', trusted = true) => { const e = new Event(type); Object.defineProperty(e, 'isTrusted', { value: trusted }); win.dispatchEvent(e); };
  return { win, doc, holds, kids, press };
}

function rig(answers, { storage = memStore(), presenting = true } = {}) {
  const A = fakeAudio();
  const door = createMediaDoor({ mediaProto: A.El.prototype, ctxProto: A.Ctx.prototype, nodeProto: A.Node.prototype, doc: null });
  const page = fakePage();
  const t = timers();
  const calls = [];
  const fetchFn = async (url, o = {}) => {
    calls.push({ url, method: o.method || 'GET', credentials: o.credentials });
    const a = answers.shift();
    if (a instanceof Error) throw a;
    return a || res(200, { intent: null });
  };
  const session = { presenting, ends: 0 };
  const endSession = () => { if (!session.presenting) return false; session.presenting = false; session.ends++; return true; };
  const rs = installRemoteStop({ win: page.win, doc: page.doc, door, fetchFn, storage, setTimer: t.setTimer, clearTimer: t.clearTimer, endSession });
  // what the Descent plays: the drone and a voice line on elements, a wall clip, the shared context and the VN's own
  const drone = new A.El('drone'), voice = new A.El('voice'), clip = new A.El('clip');
  const bus = new A.Ctx(), vn = new A.Ctx();
  new A.Node(bus).connect({}); new A.Node(vn).connect({});
  drone.play(); voice.play(); clip.play();
  return { A, door, page, t, calls, session, rs, drone, voice, clip, bus, vn, storage };
}

const stopAnswer = (id, reason = 'panic') => res(200, { intent: { id, mode: 'stop', reason, gentle: false, at: '2026-12-11T10:00:00Z' } });

test('a stop while inside ends the session, silences every element and context, holds the run and says why', async () => {
  const x = rig([res(200, { intent: null }), stopAnswer('s1', 'panic')]);
  await x.t.run(); await x.t.run();
  assert.equal(x.session.ends, 1, 'session.end() at once');
  assert.equal(x.session.presenting, false);
  for (const el of [x.drone, x.voice, x.clip]) assert.equal(el.paused, true, `${el.name} paused`);
  assert.equal(x.door.playing(), 0);
  assert.equal(x.bus.state, 'suspended'); assert.equal(x.vn.state, 'suspended');
  assert.deepEqual(x.page.holds, [{ reason: 'panic' }], 'the descent is held through dtrh:hold');
  assert.equal(x.page.kids.length, 1);
  const line = x.page.kids[0];
  assert.equal(line.id, LINE_ID); assert.equal(line.textContent, STOP_LINE);
  assert.match(line.style.cssText, /opacity:0/, 'the line starts from nothing and fades in (no flash)');
  assert.notEqual(line.style.opacity, '1');
  await new Promise((r) => setTimeout(r, 40));
  assert.equal(line.style.opacity, '1');
  assert.match(line.style.cssText, /transition:opacity 600ms/);
  const s = x.rs.stats();
  assert.equal(s.stops, 1); assert.equal(s.ended, 1); assert.equal(s.lastReason, 'panic'); assert.equal(x.rs.stopped, true);
});

test('while the stop holds, the game asking to play or resume makes no sound; a new context is suspended too', async () => {
  const x = rig([res(200, { intent: null }), stopAnswer('s1', 'user')]);
  await x.t.run(); await x.t.run();
  const before = x.drone.plays;
  await x.drone.play();   // the engine's visibility path restarting the drone
  assert.equal(x.drone.plays, before); assert.equal(x.drone.paused, true);
  await x.bus.resume();
  assert.equal(x.bus.state, 'suspended');
  const late = new x.A.Ctx();
  new x.A.Node(late).connect({});
  assert.equal(late.state, 'suspended', 'a context that starts during the hold is suspended as it connects');
  const st = x.door.stats();
  assert.equal(st.held, true); assert.ok(st.heldPlays >= 1); assert.ok(st.heldResumes >= 1);
});

test("only the player's own press lets the hold go: contexts resume, nothing is played again, the line fades out", async () => {
  const x = rig([res(200, { intent: null }), stopAnswer('s1')]);
  await x.t.run(); await x.t.run();
  x.page.press('pointerdown', false);
  assert.equal(x.door.held, true, 'a scripted event is not the player');
  x.page.press('keydown', true);
  assert.equal(x.door.held, false);
  assert.equal(x.bus.state, 'running'); assert.equal(x.vn.state, 'running');
  assert.equal(x.drone.paused, true, 'the door plays nothing again; the paused descent waits for its own resume');
  assert.equal(x.page.kids[0].style.opacity, '0');
  assert.equal(x.rs.stopped, false);
  await x.drone.play();
  assert.equal(x.drone.paused, false, 'after the release the game plays as before');
});

test('a stop already waiting when the page opens is a note: nothing ends, nothing goes quiet', async () => {
  const x = rig([stopAnswer('old', 'lockdown'), res(200, { intent: null })]);
  await x.t.run(); await x.t.run();
  assert.equal(x.session.ends, 0);
  assert.equal(x.drone.paused, false); assert.equal(x.bus.state, 'running');
  assert.deepEqual(x.page.holds, []);
  assert.equal(x.page.kids.length, 0);
  assert.equal(x.rs.stats().noted, 1);
  assert.equal(x.storage.getItem(REMOTE.lastKey), 'old', 'the next poll asks after it');
  assert.equal(x.calls[1].url, '/api/vr/intent?after=old');
});

test('a stop on the flat page (not inside) still silences, holds and says why', async () => {
  const x = rig([res(200, { intent: null }), stopAnswer('s1', 'lockdown')], { presenting: false });
  await x.t.run(); await x.t.run();
  assert.equal(x.session.ends, 0, 'no session to end');
  assert.equal(x.drone.paused, true);
  assert.deepEqual(x.page.holds, [{ reason: 'lockdown' }]);
  assert.equal(x.rs.stats().ended, 0);
});

test('the house picks (drift, session, play) are not the Descent\'s: ignored, nothing stops', async () => {
  const x = rig([res(200, { intent: null }), res(200, { intent: { id: 'p1', mode: 'play', track: '113466', difficulty: 'hard', gentle: false } })]);
  await x.t.run(); await x.t.run();
  assert.equal(x.rs.stats().ignored, 1);
  assert.equal(x.drone.paused, false); assert.equal(x.session.ends, 0);
});

for (const [status, dead] of [[401, 'signed-out'], [404, 'no-routes']]) {
  test(`a ${status} stops polling silently and the page plays on`, async () => {
    const x = rig([res(status, { error: 'x' })]);
    await x.t.run();
    assert.equal(x.t.q.length, 0, 'no further poll is scheduled');
    assert.equal(x.rs.remote.dead, dead);
    assert.equal(x.calls.length, 1);
    assert.equal(x.drone.paused, false); assert.equal(x.page.kids.length, 0);
    x.rs.stop('panic');   // the door still works if anything else ever calls it
    assert.equal(x.drone.paused, true);
  });
}

test('backs off on errors and refusals (doubling, capped at 30 s), waits a 429 out, an answer brings back 2 s', async () => {
  const boom = new Error('offline');
  const x = rig([res(429, { retry_after: 7 }), boom, boom, res(500, {}), boom, boom, res(503, {}), res(200, { intent: null })]);
  assert.equal(x.t.next(), 0, 'the first poll at once');
  await x.t.run();
  const waits = [];
  for (let i = 0; i < 8; i++) { waits.push(x.t.next()); await x.t.run(); }
  assert.deepEqual(waits, [7000, 4000, 8000, 16000, 30000, 30000, 30000, 2000]);
});

test('the Descent never posts a heartbeat (the route has no Descent place); polls carry the cookie', async () => {
  const x = rig([res(200, { intent: null }), res(200, { intent: null })]);
  await x.t.run(); await x.t.run(); await x.t.run();
  assert.ok(x.calls.length >= 3);
  assert.ok(x.calls.every((c) => c.method === 'GET' && c.url.startsWith('/api/vr/intent')), 'no POST /api/vr/headset');
  assert.ok(x.calls.every((c) => c.credentials === 'same-origin'));
  assert.equal(x.rs.remote.stats().beats, 0);
});

test('createRemote with heartbeat on still beats (the house), off never does', async () => {
  for (const heartbeat of [true, false]) {
    const calls = [];
    const t = timers();
    const r = createRemote({ heartbeat, setTimer: t.setTimer, clearTimer: t.clearTimer, fetchFn: async (url, o = {}) => { calls.push(o.method || 'GET'); return res(200, { intent: null, ok: true }); } });
    r.start();
    await tick();
    r.nudge();
    await tick();
    assert.equal(calls.includes('POST'), heartbeat);
    r.stop();
  }
});

test('the door forwards untouched while open and puts the prototypes back on uninstall', async () => {
  const A = fakeAudio();
  const play = A.El.prototype.play, resume = A.Ctx.prototype.resume, connect = A.Node.prototype.connect;
  const door = createMediaDoor({ mediaProto: A.El.prototype, ctxProto: A.Ctx.prototype, nodeProto: A.Node.prototype, doc: null });
  assert.equal(door.install(), true);
  const el = new A.El('x');
  await el.play();
  assert.equal(el.paused, false); assert.equal(door.playing(), 1);
  door.uninstall();
  assert.equal(A.El.prototype.play, play); assert.equal(A.Ctx.prototype.resume, resume); assert.equal(A.Node.prototype.connect, connect);
  assert.equal(createMediaDoor({ mediaProto: null }).install(), false, 'no media elements (node): nothing patched');
});

test('the seams the stop uses: scene.js holds the run on dtrh:hold off the desktop only, session.js offers xr.end()', async () => {
  const { readFileSync } = await import('node:fs');
  const scene = readFileSync(new URL('../../engine/scene.js', import.meta.url), 'utf8');
  assert.match(scene, /if \(!bridge\.isHosted\) window\.addEventListener\('dtrh:hold', onRemoteHold\);/);
  assert.match(scene, /window\.removeEventListener\('dtrh:hold', onRemoteHold\);/);
  assert.match(scene, /setGamePaused\(true, true\);/);
  const { xr } = await import('../../engine/xr/session.js').catch(() => ({ xr: null }));
  if (xr) assert.equal(xr.end(), false, 'no session installed: nothing to end');
  const host = readFileSync(new URL('../host.js', import.meta.url), 'utf8');
  assert.match(host, /installRemoteStop\(\{ storage, record \}\)/);
});
