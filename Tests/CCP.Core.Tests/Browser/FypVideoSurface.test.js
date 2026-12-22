// Run with node --test. Simulate WebKit's delayed metadata and missing seeked events.
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const read = name => fs.readFileSync(path.join(__dirname, '../../../Assets/web/fyp', name), 'utf8');
const script = new vm.Script([read('segments.js'), read('surfaces.js')]
  .join('\n').replace(/^import .* from '\.\/segments\.js';\r?$/m, '').replace(/^export /gm, ''));

function mount(preview = false) {
  let timer;
  const video = Object.assign(new EventTarget(), {
    style: {}, paused: true, plays: 0, readyState: 0, duration: Infinity,
    play() { this.paused = false; this.plays++; return Promise.resolve(); },
    pause() { this.paused = true; }, removeAttribute() {}, load() {},
  });
  const document = {
    hidden: false, body: { classList: { contains: () => false } },
    createElement: tag => tag === 'video' ? video : { dataset: {}, appendChild() {}, remove() {} },
  };
  const ctx = { document, setTimeout(fn) { timer = fn; return 1; }, clearTimeout() { timer = null; } };
  script.runInNewContext(ctx);
  const surface = ctx.createVideoSurface({
    asset: { id: 'a', url: 'clip.mp4' }, lenSec: 25, durKnown: true, k: 3, segId: 'a:3',
  }, { preview, advances: true, autoAdvance: false });
  video.readyState = 1;
  return { video, surface, document, emit: name => video.dispatchEvent(new Event(name)), expire: () => timer?.() };
}

test('live clip waits for the initial seek and loops only its window', () => {
  const h = mount();
  h.emit('loadedmetadata');
  h.video.duration = 900;
  h.emit('durationchange');
  assert.equal(h.video.currentTime, 90);
  assert.equal(h.video.plays, 0);
  h.emit('seeked');
  h.expire();
  assert.equal(h.video.plays, 1);
  assert.equal(h.video.loop, false);
  h.video.currentTime = 116;
  h.emit('timeupdate');
  assert.equal(h.video.currentTime, 90);
});

test('missing duration, missing seeked and repeated seek exceptions all have a fallback', () => {
  for (const failure of ['duration', 'seeked', 'throw']) {
    const h = mount();
    if (failure !== 'duration') h.video.duration = 900;
    if (failure === 'throw') Object.defineProperty(h.video, 'currentTime', { set() { throw Error('not ready'); } });
    h.emit('loadedmetadata');
    h.emit('loadeddata');
    h.expire();
    assert.equal(h.video.plays, 1, failure);
  }
});

test('preview waits for promotion, whole clips loop and hidden or stopped tiles stay paused', () => {
  const h = mount(true);
  h.video.duration = 15;
  h.emit('loadedmetadata');
  assert.equal(h.video.plays, 0);
  h.surface.setPreview(false);
  assert.equal(h.video.plays, 1);
  assert.equal(h.video.loop, true);
  h.surface.setAutoAdvance(true);
  assert.equal(h.video.loop, false);
  h.document.hidden = true;
  h.emit('pause');
  assert.equal(h.video.plays, 1);
  const late = mount();
  late.video.duration = 900;
  late.emit('loadedmetadata');
  late.surface.stop();
  late.emit('seeked');
  late.expire();
  assert.equal(late.video.plays, 0);
});

test('the feed shows the host note about left out files, except in an online only feed', () => {
  const start = read('main.js').match(/^function startFeed\(\) \{[\s\S]*?^\}/m)[0];
  for (const [source, libraryNote, expected] of [['library', 'left out', ['left out']], ['online', 'left out', []], ['library', null, []]]) {
    const notes = [];
    const el = { classList: { add() {}, remove() {} } };
    vm.runInNewContext(`${start}\nstartFeed();`, {
      started: false, feed: {}, settings: { source }, libraryNote, INTRO_EXIT_MS: 0, $: () => el, document: { body: el },
      setTimeout: fn => fn(), applyConfig() {}, scheduleAttention() {}, ensureRemoteBuffer() {}, showFeedNote: text => notes.push(text),
    });
    assert.deepEqual(notes, expected);
  }
});
