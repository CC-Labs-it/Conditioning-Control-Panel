import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import * as quality from '../quality.js';
import * as device from '../deviceClass.js';
import * as gif from '../gif-canvas.js';
import * as loom from '../loomField.js';
import * as mark from '../scrolllerMark.js';
import * as feed from '../scrolllerFeed.js';
import * as rtQuality from '../../glassroad/render/quality.js';
import * as rtDevice from '../../glassroad/render/deviceClass.js';
import * as rtBudget from '../../glassroad/render/mediaBudget.js';
import * as rtFeed from '../../glassroad/host/scrolllerFeed.js';
import * as budget from '../mediaBudget.js';
import * as arcLoom from '../../arcademy/engine/loom/loomField.js';
import * as dtrhLoom from '../../dtrh/shared/loomField.js';
import * as goonMark from '../../goon/exec/scrolllerMark.js';
import * as intakeMark from '../../intake/core/scrolllerMark.js';
import * as pbpMark from '../../piecebypiece/ramp/scrolllerMark.js';
import * as arcMark from '../../arcademy/provider/scrolllerMark.js';

test('game doors re-export the one shared implementation (same function objects, same live blocks)', () => {
  for (const k of ['pickTier', 'createGovernor', 'createDynRes', 'isDiscreteGpu', 'qualityLanding', 'ORDER', 'GOVERNOR']) assert.equal(rtQuality[k], quality[k], k);
  for (const k of ['DEVICE', 'setDevice', 'memoryTier', 'qualityHint']) assert.equal(rtDevice[k], device[k], k);
  for (const k of ['createMediaBudget', 'mediaBudgetFor', 'MEDIA_BUDGET_TIERS']) assert.equal(rtBudget[k], budget[k], k);
  for (const k of ['SCROLLLER_TTL_MS', 'deviceRows', 'feedRows', 'createScrolllerFeed', 'createHostScrolllerFeed']) assert.equal(rtFeed[k], feed[k], k);
  assert.equal(feed.SCROLLLER_TTL_MS, 24 * 60 * 60 * 1000, 'Scrolller legal TTL stays strictly 24 hours');
  for (const door of [arcLoom, dtrhLoom]) assert.equal(door.createFieldRenderer, loom.createFieldRenderer);
  for (const door of [goonMark, intakeMark, pbpMark, arcMark]) assert.equal(door.createScrolllerMark, mark.createScrolllerMark);
  rtDevice.setDevice('phone');
  assert.equal(device.DEVICE.name, 'phone');
  device.setDevice('desktop');
});

test('the shared quality core picks tiers without any game table, and the game keeps its own knobs', () => {
  assert.equal(quality.pickTier({ override: 'mid', gpu: 'NVIDIA GeForce RTX 4080' }), 'mid');
  assert.equal(quality.pickTier({ override: 'ultra', gpu: 'NVIDIA GeForce RTX 4080' }), 'high');
  assert.equal(quality.pickTier({ gpu: 'llvmpipe (LLVM 19)' }), 'phone');
  assert.equal(quality.pickTier({ gpu: 'AMD Radeon Graphics (radeonsi, raphael_mendocino)' }), 'mid');
  assert.equal(quality.pickTier({ coarse: true, gpu: 'Apple M2' }), 'phone');
  assert.equal('TIERS' in quality, false);
  assert.equal(rtQuality.setTier('mid').name, 'mid');
  rtQuality.setTier('high');
});

test('gif-canvas pace hook takes a predicate and falls back to full pace on anything else', () => {
  const src = readFileSync(new URL('../gif-canvas.js', import.meta.url), 'utf8');
  assert.match(src, /isLighter\(\) \? 125 : 80/);
  assert.doesNotMatch(src, /from '\.\/perf\.js'/, 'the shared player imports nothing game-specific');
  gif.setGifCanvasLighter(() => true);
  gif.setGifCanvasLighter('nope');
  gif.setGifCanvasLighter(null);
  assert.equal(typeof gif.createGifCanvas, 'function');
  assert.equal(gif.parseGif(new Uint8Array([0x47, 0x49, 0x46])), null, 'a truncated header is not a GIF');
});

test('shared pillar sources stay renderer-agnostic and game-free', () => {
  const atlas = readFileSync(new URL('../mediaAtlas.js', import.meta.url), 'utf8');
  assert.match(atlas, /from 'three';/, 'bare three: the page importmap picks the WebGL or WebGPU build');
  assert.doesNotMatch(atlas, /three\/webgpu/);
  assert.match(atlas, /Math\.max\(0\.5,/, 'GIF atlas fps preserves sub-4 slow animations down to 0.5 fps');
  assert.match(atlas, /frame\.duration > 10000 \? frame\.duration : 100000/, 'GIF frame delays <= 10 ms normalize to 100 ms');
  assert.match(atlas, /isLinuxWebKit/, 'Linux WebKitGTK bypasses DataArrayTexture mipmaps');
  for (const f of ['quality.js', 'deviceClass.js', 'mediaBudget.js', 'gif-canvas.js', 'scrolllerFeed.js', 'scrolllerMark.js', 'loomField.js', 'loomSpiral.js']) {
    const s = readFileSync(new URL('../' + f, import.meta.url), 'utf8');
    assert.doesNotMatch(s, /from ['"]three/, f + ' needs no three.js');
    assert.doesNotMatch(s, /from ['"]\.\.\//, f + ' imports nothing outside shared/');
  }
});
