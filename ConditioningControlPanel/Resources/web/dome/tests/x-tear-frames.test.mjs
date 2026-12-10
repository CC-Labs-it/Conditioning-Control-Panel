// Lane TEAR: the frame meter's tagged buckets (what the kit's headset frame log sends home), the GPU timer, and the
// two seams boot.js gives the house: the gaze never turns a held room, and the frame log's numbers.
import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { createFrameMeter, createGpuTimer, binOf, PERIOD_BINS, CPU_BINS } from '../core/frames.js';

const here = path.dirname(fileURLToPath(import.meta.url));
const read = (rel) => fs.readFileSync(path.join(here, '..', rel), 'utf8');
const code = (s) => s.replace(/\/\*[\s\S]*?\*\//g, '').replace(/\/\/[^\n]*/g, '');

function runFrames(meter, clk, periods, extras = {}, t0 = 0) {
  let t = t0;
  for (let k = 0; k < periods.length; k++) {
    t += periods[k]; clk.t += periods[k];
    meter.begin(t, true);
    const e = extras[k];
    if (e) { for (const px of e.up || []) meter.upload(px); for (let m = 0; m < (e.mips || 0); m++) meter.mipmap(); if (e.gpu != null) meter.gpu(e.gpu); }
    const cpu = e && e.cpu ? e.cpu : 4;
    clk.t += cpu; meter.end(); clk.t -= cpu;
  }
  return t;
}

test('the bins: a frame on time at 72 Hz, one missed refresh and two land in bins of their own', () => {
  const p = 1000 / 72;
  assert.equal(binOf(PERIOD_BINS, p), 2);
  assert.equal(binOf(PERIOD_BINS, 1000 / 90), 1);
  assert.equal(binOf(PERIOD_BINS, 2 * p), 4);
  assert.equal(binOf(PERIOD_BINS, 3 * p), 5);
  assert.equal(binOf(PERIOD_BINS, 500), PERIOD_BINS.length);
  assert.equal(binOf(CPU_BINS, 3.5), 0);
  assert.equal(binOf(CPU_BINS, 25), 5);
});

test('tagged frames are booked by what the page showed, drained as counts, and nothing is booked untagged', () => {
  const clk = { t: 1000 };
  const meter = createFrameMeter({ now: () => clk.t });
  const p = 1000 / 72;
  let t = runFrames(meter, clk, new Array(20).fill(p));
  assert.deepEqual(meter.drain(), {}, 'untagged frames are in no bucket');
  meter.tag('drift/-/run');
  t = runFrames(meter, clk, new Array(50).fill(p), {}, t);
  meter.tag('drift/-/options');
  const periods = new Array(30).fill(p);
  periods[10] = 2 * p; periods[20] = 3 * p;
  t = runFrames(meter, clk, periods, { 10: { up: [2453100], mips: 1, cpu: 25 }, 11: { gpu: 9.5 }, 12: { gpu: 12.5 } }, t);
  const d = meter.drain();
  assert.deepEqual(Object.keys(d), ['drift/-/run', 'drift/-/options']);
  const run = d['drift/-/run'], opt = d['drift/-/options'];
  assert.equal(run.n, 50); assert.equal(run.period[2], 50); assert.equal(run.up, 0); assert.equal(run.gpu, null); assert.equal(run.cpuMean, 4);
  assert.equal(opt.n, 30);
  assert.equal(opt.period[2], 28); assert.equal(opt.period[4], 1); assert.equal(opt.period[5], 1);
  assert.equal(opt.period.length, PERIOD_BINS.length + 1); assert.equal(opt.cpu.length, CPU_BINS.length + 1);
  assert.equal(opt.cpu[5], 1, 'the frame that carried the upload'); assert.equal(opt.cpuMax, 25);
  assert.equal(opt.periodMax, 41.7);
  assert.equal(opt.up, 1); assert.equal(opt.mpx, 2.453); assert.equal(opt.mips, 1);
  assert.equal(opt.big, 1, 'a whole panel went up'); assert.equal(opt.bigCpu, 25, 'and this is what its frame cost');
  assert.equal(run.big, 0);
  assert.deepEqual(opt.gpu, { n: 2, mean: 11, max: 12.5 });
  assert.deepEqual(meter.drain(), {}, 'a drain starts over');
  meter.tag(null);
  runFrames(meter, clk, new Array(5).fill(p), {}, t);
  assert.deepEqual(meter.drain(), {});
  assert.equal(meter.read({ hz: 72 }).frames.total, 105, 'the meter itself counts every frame as before');
});

test('the GPU timer: one query a frame, read back when ready, dropped on a disjoint, nothing where the context has none', () => {
  assert.equal(createGpuTimer({ getExtension: () => null, createQuery() {} }, {}).ok, false);
  assert.equal(createGpuTimer({ getExtension: () => ({}) }, {}).ok, false, 'WebGL 1 has no query objects');
  const ext = { TIME_ELAPSED_EXT: 1, GPU_DISJOINT_EXT: 2 };
  const got = [];
  let made = 0, disjoint = false;
  const ready = new Set();
  const gl = { QUERY_RESULT_AVAILABLE: 10, QUERY_RESULT: 11, getExtension: (n) => (n === 'EXT_disjoint_timer_query_webgl2' ? ext : null),
    createQuery: () => ({ id: ++made }), beginQuery() {}, endQuery() {}, deleteQuery() {},
    getQueryParameter: (q, what) => (what === 10 ? ready.has(q.id) : q.id * 3e6), getParameter: () => disjoint };
  const timer = createGpuTimer(gl, { gpu: (ms) => got.push(ms) });
  assert.equal(timer.ok, true);
  timer.begin(); timer.end();          // query 1
  timer.begin(); timer.end();          // query 2, 1 not ready yet
  assert.deepEqual(got, []);
  ready.add(1);
  timer.begin(); timer.end();          // reads 1 (3 ms)
  assert.deepEqual(got, [3]);
  disjoint = true; ready.add(2);
  timer.begin(); timer.end();          // 2 was disjoint: dropped
  assert.deepEqual(got, [3]);
  disjoint = false;
  for (let k = 0; k < 10; k++) { timer.begin(); timer.end(); }
  assert.ok(made <= 2 + 4 + 1, 'never more than a few queries wait: ' + made);
});

test('boot: the gaze never turns a held room, and the frame log reads its numbers through the meter', () => {
  const c = code(read('core/boot.js'));
  assert.ok(/turnIn\.gazeOk = calm && !gazeHeld && /.test(c), 'the held flag gates the gaze turn');
  assert.ok(/holdGaze\(on\) \{ gazeHeld = !!on; \}/.test(c));
  assert.ok(!/turnIn\.stickOk = [^;]*gazeHeld/.test(c), 'the stick turn is his own hand and stays');
  assert.ok(/frameTag\(key\) \{ if \(meter\) meter\.tag\(key\); \}/.test(c) && /framesDrain\(\) \{ return meter \? meter\.drain\(\) : \{\}; \}/.test(c));
  assert.ok(c.indexOf('gpuT.begin()') < c.indexOf('renderer.render(scene, cam)') && c.indexOf('renderer.render(scene, cam)') < c.indexOf('gpuT.end()'), 'the timer wraps render');
  assert.ok(/let gpuT = null;/.test(c), 'off until the frame log asks');
});

test('a gaze glide under way is braked when the room is held: at rest in about a third of a second, never a jolt', async () => {
  const { createTurn } = await import('../core/turn.js');
  const c = code(read('core/boot.js'));
  assert.ok(/if \(gazeHeld && turn\.state\.by === 'gaze'\) \{ const k = Math\.exp\(-Math\.max\(0, dt\) \/ HELD_BRAKE_S\); turn\.state\.r1 \*= k; turn\.state\.rate \*= k; \}/.test(c));
  const brake = Number(/const HELD_BRAKE_S = ([0-9.]+);/.exec(c)[1]);
  const fwd = { x: Math.sin(-1.1), y: 0, z: -Math.cos(-1.1) };   // the head well to one side: the gaze turns at its full rate
  const dt = 1 / 72;
  const run = (braked) => {
    const t = createTurn();
    for (let i = 0; i < 72 * 3; i++) t.step(dt, { fwd, gazeOk: true, stickOk: false, mode: 'slow' });
    const rate0 = Math.abs(t.rate), yaw0 = t.yaw;
    assert.ok(rate0 > 0.2, 'gliding: ' + rate0);
    let worst = 0, restAt = -1, last = t.rate;
    for (let i = 0; i < 72 * 3; i++) {
      if (braked && t.state.by === 'gaze') { const k = Math.exp(-dt / brake); t.state.r1 *= k; t.state.rate *= k; }
      t.step(dt, { fwd, gazeOk: false, stickOk: false, mode: 'slow' });
      worst = Math.max(worst, Math.abs(t.rate - last)); last = t.rate;
      if (restAt < 0 && t.rate === 0) restAt = (i + 1) * dt;
    }
    return { rate0, slide: Math.abs(t.yaw - yaw0) * 180 / Math.PI, restAt, worst };
  };
  const plain = run(false), held = run(true);
  assert.ok(held.restAt > 0 && held.restAt < 0.6, 'at rest in ' + held.restAt + ' s');
  assert.ok(held.slide < 2.5 && held.slide < plain.slide / 3, `the room slides ${held.slide.toFixed(2)} deg, not ${plain.slide.toFixed(2)}`);
  assert.ok(held.worst < held.rate0 * 0.2, 'no frame takes more than a fifth of the rate away');
});

test('the house: the gaze is held while paused, and the switches and the log are off on the website', () => {
  const c = code(read('house/main.js'));
  assert.ok(/tearFlags\(typeof location !== 'undefined' \? location\.search : '', \{ site: domeHost\(\)\.base === 'site' \}\)/.test(c));   // lane PAGE: base, so the bridge on the site still counts as the site
  assert.ok(/if \(!tear\.old\) b\.holdGaze\(house\.paused\);/.test(c));
  assert.ok(/if \(flog\.on\) \{[\s\S]*scene\.onBeforeRender = /.test(c), 'the pose check is installed only with the log');
  assert.ok(/tear: \{ hot: !tear\.old, grey: tear\.grey \}/.test(c));
  assert.ok(/mountDoors\(\{[^)]*upload: tear\.old \? null : \(t\) => renderer\.initTexture\(t\)/.test(c), 'the doors screens upload before render');
  // lane DOORS: the screens and their items' quads go through ownquads.js, which sends each picture before render
  assert.ok(/own\.frame\(now, /.test(code(read('house/doors.js'))));
  assert.ok(/send\(p\.mesh\.material\.map\)/.test(code(read('house/ownquads.js'))));
});
