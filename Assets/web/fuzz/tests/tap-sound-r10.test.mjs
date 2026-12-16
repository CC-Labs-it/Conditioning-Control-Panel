// Round ten (the owner on his iPhone: "if I spam it i dont see the rapid clicks on time"): every press up to 12 a second
// and beyond gets its own click, the click overlaps itself up to a small cap and fades its oldest copy past it, and the
// pressed look follows the finger.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createCueBudget, cuePolicy, TAP_VOICES, TAP_GAP_MS, TAP_STEAL_MS } from '../audio/repetition.js';
import { createKit } from '../audio/kit.js';
import { createTapPhrase, TAP_SOUND_GAP_MS } from '../ui/unlocks/basics/tap-feel.js';
import { pressUpDelay, PRESS_MIN_MS, PRESS_TIMER_MS } from '../ui/press-feel.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');
const BURST = Array.from({ length: 36 }, (_, i) => Math.round(i * (1000 / 12)));   // 12 presses a second for three seconds

test('the tap phrase answers every press of a 12 a second burst, slow frames included', () => {
  assert.equal(TAP_SOUND_GAP_MS, 40);
  let real = 0;
  const phrase = createTapPhrase({ real: () => real });
  // the game clock moves once a 100 ms frame (a slow phone), so presses inside one frame read 0 ms apart on it
  const cues = BURST.map((t) => { real = t; return phrase.tap(Math.floor(t / 100) * 100); });
  assert.equal(cues.filter(Boolean).length, 36, 'no press is silent');
  assert.equal(cues.filter((c) => c?.note != null).length, 9, 'the pluck still rides every fourth press');
  // two touches closer than the gap still share one click
  real = 10000; assert.ok(phrase.tap(10000));
  real = 10030; assert.equal(phrase.tap(10000), null);
  // autotaps stay silent
  real = 20000; assert.equal(phrase.tap(20000, true), null);
});

test('the button click: gap, own voices, steal instead of drop', () => {
  assert.deepEqual(cuePolicy('assets/audio/sfx/ui_click.mp3'), { group: 'ui_click.mp3', gap: TAP_GAP_MS, scale: .75, voices: TAP_VOICES, steal: true });
  assert.equal(TAP_GAP_MS, 40); assert.equal(TAP_VOICES, 4); assert.equal(TAP_STEAL_MS, 15);
  assert.equal(cuePolicy('x/tally_tick.mp3').steal, undefined, 'the tally ticks keep their old rule');
  const b = createCueBudget();
  const stopped = [];
  let started = 0, most = 0;
  for (const [i, t] of BURST.entries()) {
    const ticket = b.request('assets/audio/sfx/ui_click.mp3', t);
    assert.ok(ticket, `press ${i} gets a ticket`);
    const release = b.start(ticket, t, () => stopped.push(i));
    assert.equal(typeof release, 'function', `press ${i} starts`);
    started++; most = Math.max(most, b.voices('ui_click.mp3'));
  }
  assert.equal(started, 36, 'nothing dropped at 12 a second');
  assert.equal(most, TAP_VOICES, 'never more than the cap at once');
  assert.deepEqual(stopped, Array.from({ length: 32 }, (_, i) => i), 'past the cap the oldest copy is faded, in order');
  // the tap click never takes one of the four shared slots
  assert.equal(b.live, 0);
});

test('the click scheduled at the press: the kit starts it on the audio clock now and fades the oldest past the cap', async () => {
  let clock = 0;
  const sources = [];
  const node = (props = {}) => ({ connect(n) { return n; }, disconnect() {}, ...props });
  globalThis.window = { AudioContext: class {
    constructor(opts) { this.opts = opts; this.state = 'running'; this.currentTime = 0; this.destination = node(); this.baseLatency = .0058; this.outputLatency = .0213; this.sampleRate = 48000; }
    createGain() { return node({ gain: { value: 1, cancelScheduledValues() {}, setTargetAtTime() {}, setValueAtTime() {}, linearRampToValueAtTime() {} } }); }
    createBufferSource() { const s = node({ playbackRate: { value: 1 }, start(at) { this.startedAt = at ?? 'now'; }, stop(at) { this.stopAt = at; } }); sources.push(s); return s; }
    decodeAudioData() { return Promise.resolve({ duration: .48 }); }
    suspend() { return Promise.resolve(); }
    resume() { return Promise.resolve(); }
  } };
  globalThis.fetch = () => Promise.resolve({ ok: true, arrayBuffer: async () => new ArrayBuffer(1) });
  const kit = createKit({ now: () => clock });
  kit.arm();
  await kit.preload('assets/audio/sfx/ui_click.mp3');
  for (let i = 0; i < 6; i++) {
    clock = i * 83;
    const p = kit.play('assets/audio/sfx/ui_click.mp3', { gain: .18 });
    assert.equal(sources.length, i + 1, 'a decoded click starts inside the press itself, before any other tap work');
    await p;
  }
  assert.equal(sources.length, 6, 'six presses, six clicks');
  assert.ok(sources.every((s) => s.startedAt === 'now'), 'each starts at once, never queued later');
  assert.equal(sources[0].stopAt, TAP_STEAL_MS / 1000 + .005, 'the oldest fades out when the fifth arrives');
  assert.equal(sources[1].stopAt, TAP_STEAL_MS / 1000 + .005);
  assert.equal(sources[2].stopAt, undefined);
  assert.deepEqual(kit.latency, { base: 5.8, output: 21.3, state: 'running', rate: 48000 }, 'what the device reports, in ms');
  delete globalThis.window; delete globalThis.fetch;
});

test('the kit asks for the lowest latency and resumes an interrupted context on the press', () => {
  const k = src('../audio/kit.js');
  assert.match(k, /new AC\(\{ latencyHint: 'interactive' \}\)/);
  assert.match(k, /if \(ctx\.state !== 'running' && ctx\.state !== 'closed' && !held\) ctx\.resume\(\)/);
  assert.match(k, /const t2 = ticket\?\.steal && ctx\.state !== 'running' \? \{ \.\.\.ticket, voices: 1 \} : ticket;/, 'while it resumes only one click waits');
  // the press starts the sound and the look on the finger going down
  const app = src('../ui/app.js');
  assert.match(app, /el\.btn\.addEventListener\('pointerdown', down\);/);
  assert.match(src('../ui/engine.js'), /audio\?\.arm\(\);\s+const gain = E\.tap\(run, mods, now, auto, mult\);\s+ui\.pressed\?\.\(\);\s+emit\('tap'/);
});

test('the pressed look comes off when the finger lifts, held long enough to show', () => {
  assert.equal(PRESS_MIN_MS, 40); assert.equal(PRESS_TIMER_MS, 90);
  assert.equal(pressUpDelay(1000, 1010), 30);
  assert.equal(pressUpDelay(1000, 1060), 0);
  assert.equal(pressUpDelay(NaN, 1060), 0);
  // a 12 a second burst with the finger down half of each beat: up for about 40 ms of every 83
  const up = BURST.map((t) => t + 42 + pressUpDelay(t, t + 42));
  assert.ok(up.every((u, i) => i === up.length - 1 || BURST[i + 1] - u >= 40));
  const app = src('../ui/app.js');
  assert.match(app, /el\.btn\.addEventListener\('pointerup', lift\);/);
  // juice (2026-11-30): the lift goes through release(), which drops .down and lets the spring go (ui/juice.js)
  assert.match(app, /const release = \(\) => \{ el\.btn\.classList\.remove\('down'\); mainPress\?\.up\(\); \};/);
  assert.match(app, /downTimer = setTimeout\(release, pressUpDelay\(downAt, win\.performance\.now\(\)\)\);/);
});
