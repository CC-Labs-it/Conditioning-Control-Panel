import {test} from 'node:test';
import assert from 'node:assert/strict';
import {createLinuxScale, linuxGameRenderer} from '../../../shared/linux-render.js';
import {createRenderBudget} from '../render-budget.js';
import {createQuality} from '../../shared/quality.js';

const gtk = {userAgent: 'Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/605.1.15 Safari/605.1.15'};
const frame = 1000 / 30;

test('very slow Linux frames activate the existing lighter casino effects only in Auto', () => {
  for (const mode of ['auto','full']) {
    const q = createQuality(gtk);
    q.setMode(mode);
    // Close the first 5 s window exactly on the frame that trips it.
    for (let i=0; i<17; i++) q.sample(300,frame,true);
    assert.equal(q.performance, mode === 'auto');
    for (let i=0; i<1499; i++) q.sample(20,frame,true);
    assert.equal(q.performance, mode === 'auto');
    q.sample(20,frame,true);
    assert.equal(q.performance, false);
  }
});

test('only desktop Linux WebKit and the Linux game shell use this policy', () => {
  assert.ok(linuxGameRenderer(gtk));
  assert.ok(linuxGameRenderer({userAgent:'Linux x86_64 Chrome/120.0 Electron/30.0'}));
  for (const userAgent of ['Windows Chrome/120.0 Electron/30.0','Linux Android AppleWebKit/605.1',
    'Linux AppleWebKit/605.1 Chrome/120.0', 'Linux Firefox/104.1', '']) {
    assert.equal(linuxGameRenderer({userAgent}), false);
  }
});

test('software rendering over 250 ms lowers the budget, with recovery after sustained headroom', () => {
  const b = createLinuxScale();
  for (let i=0; i<6; i++) assert.equal(b.sample(300,frame),false);
  assert.ok(b.sample(300,frame));
  assert.equal(b.scale,.8);
  for (let i=0; i<70; i++) b.sample(300,frame);
  assert.equal(b.scale,.65);
  for (let i=0; i<499; i++) b.sample(20,frame);
  assert.equal(b.scale,.65);
  assert.ok(b.sample(20,frame));
  assert.equal(b.scale,.8);
  for (let i=0; i<500; i++) b.sample(20,frame);
  assert.equal(b.scale,1);
});

test('loading, isolated stalls and resume pauses leave resolution alone', () => {
  const b = createLinuxScale();
  for (const ms of [800, 900, 600, 5000, 400, 0, NaN, 350]) b.sample(ms,frame);
  for (let i=0; i<500; i++) assert.equal(b.sample(i%100===0 ? 600 : frame,frame),false);
  assert.equal(b.scale,1);
});

test('Back Room honours full quality and retains the original non-Linux behavior', () => {
  const b = createRenderBudget(gtk,2), other = createRenderBudget({},2);
  for (let i=0; i<16; i++) { b.sample(290,frame); other.sample(290,frame); }
  assert.ok(b.dpr(1000,620)<other.dpr(1000,620));
  assert.ok(b.sample(290,frame,'full'));
  for (let i=0; i<16; i++) assert.equal(b.sample(290,frame,'full'),false);
  assert.equal(b.dpr(1000,620),1.25);
  assert.equal(other.dpr(1000,620),1.25);
});

test('transient wall-media bursts do not step down createLinuxScale or render budget DPR', () => {
  const s = createLinuxScale();
  for (let i = 0; i < 20; i++) {
    assert.equal(s.sample(300, frame, { transient: true }), false);
  }
  assert.equal(s.scale, 1);

  const b = createRenderBudget(gtk, 2);
  const initial = b.dpr(1000, 620);
  for (let i = 0; i < 20; i++) {
    assert.equal(b.sample(290, frame, 'auto', { mediaBusy: true }), false);
  }
  assert.equal(b.dpr(1000, 620), initial);

  // Sustained non-transient slow frames still step down and later recover.
  for (let i = 0; i < 16; i++) b.sample(290, frame, 'auto');
  assert.ok(b.dpr(1000, 620) < initial);
  for (let i = 0; i < 1000; i++) b.sample(20, frame, 'auto');
  assert.equal(b.dpr(1000, 620), initial);
});
