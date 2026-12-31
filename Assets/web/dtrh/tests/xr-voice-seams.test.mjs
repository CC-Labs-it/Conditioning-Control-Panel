import test, { mock, afterEach } from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import { setMaxListeners } from 'node:events';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

/* The headset narration seams (VR wave 4, lane G): cheshireVn.js, lessonCard.js, vnPortrait.js and the Ready beat
 * in overlays.js tell a watcher every surface that opens, changes and closes, with the content the DOM gets and
 * the module's own advance verb. Driven here through the REAL modules on a small fake DOM and a fake clock; this
 * proves the seams and that the page still behaves as before, and says nothing about how the lines look or read
 * inside a headset. */

const here = path.dirname(fileURLToPath(import.meta.url));
const read = (rel) => fs.readFileSync(path.join(here, '..', rel), 'utf8');

// ---- fake clock: setTimeout (node:test mock timers), performance.now and requestAnimationFrame ----
let nowMs = 1000;
Object.defineProperty(globalThis, 'performance', { value: { now: () => nowMs }, configurable: true, writable: true });
mock.timers.enable({ apis: ['setTimeout'] });
let rafQ = [];
globalThis.requestAnimationFrame = (f) => { rafQ.push(f); return rafQ.length; };
globalThis.cancelAnimationFrame = () => {};
const flushMicro = () => new Promise((r) => setImmediate(r));
async function advance(ms, step = 8) {
  for (let done = 0; done < ms; done += step) {
    const s = Math.min(step, ms - done);
    nowMs += s;
    mock.timers.tick(s);
    const q = rafQ; rafQ = [];
    for (const f of q) f(nowMs);
    await flushMicro();
  }
}

// ---- a small fake DOM: querySelector hands back one cached child per selector ----
class FakeEl {
  constructor(tag) {
    this.tagName = String(tag).toUpperCase(); this.children = []; this.parentNode = null; this.className = '';
    this.textContent = ''; this.hidden = false; this.listeners = {}; this._q = {}; this.src = '';
    const cls = new Set();
    this.classList = {
      add: (...c) => c.forEach((x) => cls.add(x)), remove: (...c) => c.forEach((x) => cls.delete(x)),
      contains: (c) => cls.has(c), toggle: (c, f) => { const on = f === undefined ? !cls.has(c) : !!f; if (on) cls.add(c); else cls.delete(c); return on; },
    };
    const style = { setProperty(k, v) { style[k] = v; } };
    this.style = style;
  }
  set innerHTML(v) { this._html = v; }
  get offsetWidth() { return 0; }
  get offsetHeight() { return 0; }
  appendChild(c) { c.parentNode = this; this.children.push(c); return c; }
  append(...c) { c.forEach((x) => this.appendChild(x)); }
  remove() { if (this.parentNode) this.parentNode.children = this.parentNode.children.filter((x) => x !== this); this.parentNode = null; }
  removeAttribute() {}
  setAttribute() {}
  querySelector(sel) { return (this._q[sel] ||= new FakeEl('div')); }
  querySelectorAll() { return []; }
  getContext() { return { clearRect() {}, beginPath() {}, arc() {}, fill() {} }; }
  addEventListener(t, f) { (this.listeners[t] ||= []).push(f); }
  removeEventListener(t, f) { this.listeners[t] = (this.listeners[t] || []).filter((x) => x !== f); }
  fire(t, e = {}) { for (const f of this.listeners[t] || []) f(e); }
}
const fakeWindow = new EventTarget();
setMaxListeners(64, fakeWindow);   // every engine adds its capture-phase keydown listener, as on the page
Object.assign(fakeWindow, { innerWidth: 1280, innerHeight: 720,
  setTimeout: (f, ms) => globalThis.setTimeout(f, ms), clearTimeout: (id) => globalThis.clearTimeout(id),
  setInterval: () => 0, clearInterval: () => {} });
globalThis.window = fakeWindow;
globalThis.document = { createElement: (t) => new FakeEl(t), getElementById: () => null, head: new FakeEl('head'),
  body: new FakeEl('body'), documentElement: new FakeEl('html') };
globalThis.Image = class { constructor() { this.naturalWidth = 0; this.naturalHeight = 0; } set src(v) { this._src = v; } get src() { return this._src; } };

const { createCheshireVn, onCheshireVn } = await import('../game/cheshireVn.js');
const { createLessonCard, onLessonCard } = await import('../game/lessonCard.js');
const { createVnPortrait, onVnPortrait } = await import('../game/vnPortrait.js');
const { createOverlays, onOverlays } = await import('../game/overlays.js');

const made = [];
afterEach(() => { for (const v of made.splice(0)) v.dispose(); });
function makeChesh() {
  const hud = new FakeEl('div');
  const holds = [];
  const vn = createCheshireVn(hud, { haltTunnel: () => {}, duckAudio: (on) => holds.push(on), script: { speaker: 'THE CHESHIRE' } });
  made.push(vn);
  const heard = [];
  vn.observe((type, data) => heard.push([type, data]));
  const root = (cls) => hud.children.find((c) => c.className === cls);
  return { hud, vn, holds, heard, root };
}
const last = (heard, surface) => { for (let i = heard.length - 1; i >= 0; i--) if (heard[i][1].surface === surface) return heard[i]; return null; };

test('the full-stop card opens with its content, types, advances only after its arm, closes and releases the hold', async () => {
  const { vn, holds, heard, root } = makeChesh();
  let resolved = null;
  vn.overlay({ id: 'x', pose: 'lean_fwd', text: 'hold still, kitten.', sub: 'a sub line', prop: 'gold' }).then((v) => { resolved = v; });
  const [type, open] = heard[0];
  assert.equal(type, 'open');
  assert.equal(open.surface, 'overlay');
  assert.equal(open.speaker, 'THE CHESHIRE');
  assert.equal(open.text, 'hold still, kitten.');
  assert.equal(open.sub, 'a sub line');
  assert.equal(open.figure, '/dtrh/assets/vn/cheshire/lean_fwd.webp');
  assert.deepEqual(open.prop, { key: 'gold', img: null, emoji: '🪙', bubble: null });
  assert.equal(open.blocking, true);
  assert.equal(typeof open.advance, 'function');
  assert.deepEqual(holds, [true], 'the card holds the world as before');
  await advance(120);
  const typing = last(heard, 'overlay')[1];
  assert.ok(typing.typed.length > 0 && typing.typed.length < open.text.length, 'the typewriter progress is told');
  assert.equal(open.advance(), false, 'inside the 300 ms arm a press does nothing, as a click does');
  await advance(250);
  assert.equal(open.advance(), true);
  assert.equal(last(heard, 'overlay')[0], 'close');
  assert.equal(open.advance(), false, 'a second press finds nothing to dismiss');
  await advance(20);
  assert.equal(resolved, true);
  assert.deepEqual(vn.snapshot(), []);
  await advance(450);
  assert.deepEqual(holds, [true, false], 'the hold releases 400 ms after the card goes');
  assert.ok(root('cho-root').classList.contains('ch-on') === false);
});

test('a click on the page still dismisses the card the same way', async () => {
  const { vn, heard, root, holds } = makeChesh();
  let resolved = null;
  vn.overlay({ id: 'y', pose: 'base', text: 'click me.' }).then((v) => { resolved = v; });
  await advance(400);
  root('cho-root').fire('pointerdown');
  await advance(20);
  assert.equal(resolved, true);
  assert.equal(last(heard, 'overlay')[0], 'close');
  await advance(450);
  assert.deepEqual(holds, [true, false]);
});

test('a scene tells each line, a press completes the line and the next press moves on, once each', async () => {
  const { vn, heard, holds } = makeChesh();
  let done = null;
  vn.scene([{ id: 'a', pose: 'base', text: 'one.' }, { id: 'b', pose: 'lean_fwd', text: 'two, kitten.' }]).then((v) => { done = v; });
  assert.equal(heard[0][0], 'open');
  assert.equal(heard[0][1].surface, 'scene');
  assert.equal(heard[0][1].blocking, true);
  const advanceVerb = heard[0][1].advance;
  let line = last(heard, 'scene')[1];
  assert.equal(line.text, 'one.');
  assert.equal(line.figure, '/dtrh/assets/vn/cheshire/base.webp');
  await advance(500);
  line = last(heard, 'scene')[1];
  assert.equal(line.typed, 'one.');
  assert.equal(line.done, true);
  assert.equal(advanceVerb(), true, 'the line played out: the press moves on');
  assert.equal(advanceVerb(), false, 'one press, one step: a second press in the same instant does nothing');
  await advance(700);
  line = last(heard, 'scene')[1];
  assert.equal(line.text, 'two, kitten.');
  assert.equal(line.figure, '/dtrh/assets/vn/cheshire/lean_fwd.webp');
  await advance(320);
  assert.equal(advanceVerb(), true, 'a press while typing completes the line');
  await advance(220);
  assert.equal(last(heard, 'scene')[1].typed, 'two, kitten.');
  assert.equal(done, null, 'the scene waits for another press');
  await advance(200);
  assert.equal(advanceVerb(), true);
  await advance(40);
  assert.equal(last(heard, 'scene')[0], 'close');
  assert.equal(done, true);
  await advance(450);
  assert.deepEqual(holds, [true, false]);
});

test('the corner line is told with its content, never holds and closes on its own', async () => {
  const { vn, heard, holds } = makeChesh();
  vn.say({ id: 's', pose: 'base', text: 'a quiet line', prop: 'live' });
  const [type, c] = heard[0];
  assert.equal(type, 'open');
  assert.equal(c.surface, 'say');
  assert.equal(c.text, 'a quiet line');
  assert.equal(c.blocking, false);
  assert.equal(c.advance, undefined, 'nothing to advance: the line never holds the run');
  assert.equal(c.prop.img, '/dtrh/assets/bubbles/bubble.png');
  assert.deepEqual(vn.snapshot().map((s) => s.surface), ['say']);
  await advance(2400 + 600 + 50);
  assert.equal(last(heard, 'say')[0], 'close');
  assert.deepEqual(holds, [], 'a corner line never touches the hold');
});

test('the registry hands watchers the live engine and drops it on dispose', () => {
  const seen = [];
  const off = onCheshireVn((v) => seen.push(v));
  const { vn } = makeChesh();
  assert.equal(seen[seen.length - 1], vn);
  vn.dispose();
  assert.equal(seen[seen.length - 1], null);
  off();
});

test('lesson cards queue: each opens and closes through the seam, the hold spans them and then releases', async () => {
  const hud = new FakeEl('div');
  const holds = [];
  const lc = createLessonCard(hud, { haltTunnel: () => {}, hold: (on) => holds.push(on) });
  const heard = [];
  lc.observe((type, data) => heard.push([type, data]));
  let gone = 0;
  lc.enqueue({ glyph: '🧊', name: 'Freeze', desc: 'everything holds still', flavor: 'shh', accent: '150,210,255', onDismiss: () => gone++ });
  lc.enqueue({ name: 'Second', desc: 'another', kicker: '' });
  assert.equal(heard.length, 1);
  const first = heard[0][1];
  assert.equal(heard[0][0], 'open');
  assert.equal(first.surface, 'lesson');
  assert.equal(first.kicker, 'discovered');
  assert.equal(first.name, 'Freeze');
  assert.equal(first.accent, '150,210,255');
  assert.equal(first.blocking, true);
  await advance(16);
  assert.equal(first.advance(), false, 'inside the arm');
  await advance(300);
  assert.equal(first.advance(), true);
  assert.equal(gone, 1);
  assert.equal(heard[1][0], 'close');
  await advance(470);
  assert.equal(heard[2][0], 'open');
  assert.equal(heard[2][1].name, 'Second');
  assert.equal(heard[2][1].kicker, '', 'an empty kicker stays hidden, as on the page');
  await advance(310);
  hud.children[0].fire('pointerdown');   // the page's own click path still dismisses
  assert.equal(heard[3][0], 'close');
  assert.deepEqual(lc.snapshot(), []);
  await advance(450);
  assert.deepEqual(holds, [true, true, false], 'held by each card as on the page, released once after the last');
  lc.dispose();
});

test('lesson registry hands watchers the live card engine', () => {
  const seen = [];
  const off = onLessonCard((c) => seen.push(c));
  const lc = createLessonCard(new FakeEl('div'), {});
  assert.equal(seen[seen.length - 1], lc);
  lc.dispose();
  assert.equal(seen[seen.length - 1], null);
  off();
});

test('the Ready beat has its own events, rings no extra count event, and resumes the run as before', async () => {
  const ov = createOverlays(new FakeEl('div'));
  const heard = [];
  ov.observe((type, data) => heard.push([type, { ...data }]));
  const feel = [];
  const onFeel = (e) => feel.push(e.detail);
  fakeWindow.addEventListener('dtrh:feel', onFeel);
  const ticks = [];
  let resumed = 0;
  ov.showReadyGo(() => resumed++, { onTick: (b) => ticks.push(b) });
  assert.deepEqual(heard[0], ['open', { surface: 'ready', text: 'Ready? :3', go: false }]);
  assert.deepEqual(ov.snapshot(), [{ surface: 'ready', text: 'Ready? :3', go: false }]);
  await advance(900);
  assert.deepEqual(heard[1], ['change', { surface: 'ready', text: 'GO!', go: true }]);
  await advance(460);
  assert.deepEqual(heard[2], ['close', { surface: 'ready' }]);
  assert.equal(resumed, 1);
  assert.deepEqual(ticks, ['ready', 'GO!'], 'the host ticks are the same two as before');
  assert.equal(feel.length, 0, 'no dtrh:feel count event: the GO chord rings once in the desktop app');
  // a countdown cutting in closes a Ready beat that is still up
  ov.showReadyGo(() => resumed++);
  ov.hideCountdown();
  assert.equal(heard[heard.length - 1][0], 'close');
  fakeWindow.removeEventListener('dtrh:feel', onFeel);
  const seen = [];
  const off = onOverlays((o) => seen.push(o));
  assert.equal(seen[0], ov);
  ov.dispose();
  assert.equal(seen[seen.length - 1], null);
  off();
});

test('the portrait beat is still switched off (VN_BEATS_DISABLED) and its seam stays quiet', async () => {
  const seen = [];
  const off = onVnPortrait((v) => seen.push(v));
  const vn = createVnPortrait(new FakeEl('div'), {});
  assert.equal(seen[seen.length - 1], vn);
  const heard = [];
  vn.observe((type, data) => heard.push([type, data]));
  assert.equal(await vn.beat('intro1'), false);
  assert.deepEqual(heard, []);
  assert.deepEqual(vn.snapshot(), []);
  vn.dispose();
  assert.equal(seen[seen.length - 1], null);
  off();
});

test('inside the desktop app no headset code is imported: each seam loads xrVoice.js only when not hosted', () => {
  for (const rel of ['game/cheshireVn.js', 'game/lessonCard.js', 'game/vnPortrait.js', 'game/overlays.js']) {
    const src = read(rel);
    assert.match(src, /import \{ isHosted \} from '\.\.\/bridge\.js';/, rel);
    assert.match(src, /if \(isHosted \|\| headsetVoiceLoad\) return;/, rel);
    assert.match(src, /import\('\.\/xrVoice\.js'\)/, rel);
    assert.doesNotMatch(src, /^import .*(xrVoice|engine\/xr)/m, `${rel} has no static import of headset code`);
  }
});
