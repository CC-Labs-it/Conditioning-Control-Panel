// Dressing Room shared quality tiering, dynamic resolution, and GPU lifecycle hygiene.
// Run: node --test Assets/web/dressing/room/tests/quality.test.mjs
import test from 'node:test';
import assert from 'node:assert/strict';
import { existsSync, readFileSync } from 'node:fs';
import {
  resolveDressingQuality,
  applyDeviceProfile,
  shouldEvictUnworn,
  isLinuxWebKit,
  createDressingDynRes,
} from '../../viewer/stage/quality.js';
import { DEVICE, setDevice, setDeviceFlags } from '../../../shared/deviceClass.js';

const read = (p) => readFileSync(new URL(p, import.meta.url), 'utf8').replace(/\r\n/g, '\n');

test('resolveDressingQuality picks high tier on discrete GPUs without forced 2x supersampling on 1x displays', () => {
  const d1 = resolveDressingQuality({ gpu: 'ANGLE (NVIDIA, NVIDIA GeForce RTX 4080, OpenGL)', devicePixelRatio: 1 });
  assert.equal(d1.tier, 'high');
  assert.equal(d1.quality, 'high');
  assert.equal(d1.dprMax, 1);
  assert.equal(d1.shadowMapPx, 2048);
  assert.equal(d1.shadowBlurSamples, 12);
  assert.equal(d1.shadows, true);
  assert.equal(d1.antialias, true);
  assert.equal(d1.hairPasses, 2);
  assert.equal(d1.hairRate, 120);
  assert.equal(d1.evictUnworn, false);

  const d2 = resolveDressingQuality({ gpu: 'NVIDIA GeForce RTX 4080', devicePixelRatio: 2 });
  assert.equal(d2.dprMax, 2);

  const d3 = resolveDressingQuality({ gpu: 'NVIDIA GeForce RTX 4080', devicePixelRatio: 3 });
  assert.equal(d3.dprMax, 2, 'caps HiDPI DPR at 2');

  const ss2 = resolveDressingQuality({ gpu: 'NVIDIA GeForce RTX 4080', devicePixelRatio: 1, search: '?ss=2' });
  assert.equal(ss2.dprMax, 2, 'explicit ?ss=2 opts into 2x supersampling on 1x displays');

  const ss1 = resolveDressingQuality({ gpu: 'NVIDIA GeForce RTX 4080', devicePixelRatio: 2, search: '?ss=1' });
  assert.equal(ss1.dprMax, 1, 'explicit ?ss=1 caps DPR at 1');
});

test('resolveDressingQuality scales down cleanly on iGPU, Linux WebKitGTK SHM, phone, swRender, and ?q=low', () => {
  const igpu = resolveDressingQuality({ gpu: 'AMD Radeon Graphics (radeonsi, raphael_mendocino)', devicePixelRatio: 2 });
  assert.equal(igpu.tier, 'mid');
  assert.equal(igpu.dprMax, 1);
  assert.equal(igpu.shadowMapPx, 1024);
  assert.equal(igpu.shadowBlurSamples, 6);
  assert.equal(igpu.shadows, true);
  assert.equal(igpu.antialias, true);
  assert.equal(igpu.hairPasses, 2);
  assert.equal(igpu.hairRate, 60);
  assert.equal(igpu.evictUnworn, false);

  const webkitUa = 'Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.0 Safari/605.1.15';
  const electronUa = 'Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Electron/33.0.0 Safari/537.36';
  assert.equal(isLinuxWebKit(webkitUa), true);
  assert.equal(isLinuxWebKit(electronUa), false);

  const shm = resolveDressingQuality({ gpu: 'NVIDIA GeForce RTX 4080', ua: webkitUa, devicePixelRatio: 2 });
  assert.equal(shm.tier, 'mid');
  assert.equal(shm.shmCompositor, true);
  assert.equal(shm.quality, 'low');
  assert.equal(shm.dprMax, 1);
  assert.equal(shm.shadowMapPx, 1024);
  assert.equal(shm.shadowBlurSamples, 6);
  assert.equal(shm.antialias, false);
  assert.equal(shm.hairPasses, 1);
  assert.equal(shm.hairRate, 60);
  assert.equal(shm.evictUnworn, true);

  const phone = resolveDressingQuality({ coarse: true, gpu: 'Apple M2', devicePixelRatio: 3 });
  assert.equal(phone.tier, 'phone');
  assert.equal(phone.device, 'phone');
  assert.equal(phone.quality, 'low');
  assert.equal(phone.dprMax, 1);
  assert.equal(phone.shadows, true);
  assert.equal(phone.shadowMapPx, 512);
  assert.equal(phone.antialias, false);
  assert.equal(phone.hairPasses, 1);
  assert.equal(phone.hairRate, 60);
  assert.equal(phone.evictUnworn, true);

  const sw = resolveDressingQuality({ gpu: 'llvmpipe (LLVM 19.1.0, 256 bits)', devicePixelRatio: 2 });
  assert.equal(sw.tier, 'phone');
  assert.equal(sw.swRender, true);
  assert.equal(sw.quality, 'low');
  assert.equal(sw.shadows, false, 'software renderer disables shadows');
  assert.equal(sw.shadowMapPx, 0);
  assert.equal(sw.antialias, false);
  assert.equal(sw.hairPasses, 1);
  assert.equal(sw.hairRate, 60);
  assert.equal(sw.evictUnworn, true);

  const qLow = resolveDressingQuality({ gpu: 'NVIDIA GeForce RTX 4080', search: '?q=low', devicePixelRatio: 2 });
  assert.equal(qLow.tier, 'phone');
  assert.equal(qLow.quality, 'low');
  assert.equal(qLow.shadowMapPx, 512);
  assert.equal(qLow.antialias, false);
  assert.equal(qLow.hairPasses, 1);
  assert.equal(qLow.hairRate, 60);
});

test('resolveDressingQuality pins bake:true to deterministic high quality regardless of GPU or WebKitGTK', () => {
  const webkitUa = 'Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/605.1.15 (KHTML, like Gecko) Safari/605.1.15';
  const baked = resolveDressingQuality({
    bake: true,
    gpu: 'llvmpipe',
    coarse: true,
    ua: webkitUa,
    search: '?q=low&ss=2',
    devicePixelRatio: 2,
  });
  assert.equal(baked.tier, 'high');
  assert.equal(baked.quality, 'high');
  assert.equal(baked.dprMax, 1);
  assert.equal(baked.antialias, true);
  assert.equal(baked.shadows, true);
  assert.equal(baked.shadowMapPx, 2048);
  assert.equal(baked.shadowBlurSamples, 12);
  assert.equal(baked.hairPasses, 2);
  assert.equal(baked.hairRate, 120);
  assert.equal(baked.evictUnworn, false);
  assert.equal(baked.dynRes, false);
});

test('applyDeviceProfile updates shared DEVICE block and shouldEvictUnworn respects phone/SHM memory guard', () => {
  try {
    const shm = applyDeviceProfile(resolveDressingQuality({
      gpu: 'NVIDIA GeForce RTX 4080',
      hw: { shmCompositor: true },
    }));
    assert.equal(DEVICE.name, 'desktop');
    assert.equal(DEVICE.shmCompositor, true);
    assert.equal(DEVICE.swRender, false);
    assert.equal(shouldEvictUnworn(shm), true);

    const phonePinnedHigh = applyDeviceProfile(resolveDressingQuality({
      coarse: true,
      search: '?quality=high',
      gpu: 'NVIDIA GeForce RTX 4080',
    }));
    assert.equal(DEVICE.name, 'phone');
    assert.equal(phonePinnedHigh.tier, 'high');
    assert.equal(shouldEvictUnworn(phonePinnedHigh), true, 'phone memory guard stays active even if pinned to high');

    const desktop = applyDeviceProfile(resolveDressingQuality({ gpu: 'NVIDIA GeForce RTX 4080' }));
    assert.equal(DEVICE.name, 'desktop');
    assert.equal(DEVICE.shmCompositor, false);
    assert.equal(DEVICE.swRender, false);
    assert.equal(shouldEvictUnworn(desktop), false);
  } finally {
    setDevice('desktop');
    setDeviceFlags({ shmCompositor: false, swRender: false });
  }
});

test('createDressingDynRes scales down on sustained slow frames, ignores paused gaps, and avoids DPR thrashing', () => {
  const applied = [];
  const ctl = createDressingDynRes({ baseDpr: 2, onDpr: (v) => applied.push(v) });

  // Inactive / paused frames are ignored and do not downscale.
  for (let t = 100; t < 3000; t += 40) assert.equal(ctl.sample(t, false), null);
  assert.deepEqual(applied, []);

  // Steady 60 fps active frames never downscale or thrash setPixelRatio.
  let t = 1000;
  for (let i = 0; i < 120; i++) {
    t += 16.6;
    ctl.sample(t, true);
  }
  assert.deepEqual(applied, []);
  assert.equal(ctl.dpr, 2);

  // Simulated pause gap (5 seconds) followed by reset on resume: no bogus downscale.
  ctl.reset();
  t += 5000;
  ctl.sample(t, true);
  for (let i = 0; i < 65; i++) {
    t += 16.6;
    ctl.sample(t, true);
  }
  assert.deepEqual(applied, []);

  // Sustained slow frames (~33 ms = 30 fps) over >1 s window trigger one smooth DPR step down.
  for (let i = 0; i < 40; i++) {
    t += 33.4;
    ctl.sample(t, true);
  }
  assert.ok(applied.length >= 1, 'sustained slow frames step DPR down');
  assert.ok(ctl.dpr < 2 && ctl.dpr >= 1.2, 'scaled DPR stays in expected range: ' + ctl.dpr);
  const afterDown = applied.length;
  // Resetting without a scale preserves current DPR without redundant onDpr call.
  ctl.reset();
  assert.equal(applied.length, afterDown);
});

test('Phase C GPU lifecycle hygiene: pmrem disposed, no DRACOLoader, MeshoptDecoder on addons, no __dbg leaks, context-loss & dispose wired', () => {
  const env = read('../../viewer/stage/env.js');
  const boot = read('../boot.js');
  const addons = read('../../viewer/addons/addons.js');
  const bake = read('../../bake/bake.js');
  const room = read('../room.js');

  assert.match(env, /pmrem\.dispose\(\);/);
  assert.match(env, /opts\.tier = profile\.tier;\n\s*opts\.quality = profile\.quality;\n\s*opts\.hairPasses = profile\.hairPasses;\n\s*opts\.hairRate = profile\.hairRate;/);

  for (const [name, src] of [['boot.js', boot], ['bake.js', bake]]) {
    assert.doesNotMatch(src, /DRACOLoader/, name + ' drops dead DRACOLoader');
  }
  assert.match(addons, /import \{ MeshoptDecoder \} from 'three\/addons\/libs\/meshopt_decoder\.module\.js';/);
  assert.match(addons, /loader\.setMeshoptDecoder\(MeshoptDecoder\);/);
  assert.match(addons, /evictUnworn/);
  assert.match(addons, /opts\.hairRate \?\?/);

  assert.doesNotMatch(boot, /__dbgA|__dbgB/, 'no production debug leaks on window');
  assert.match(boot, /webglcontextlost/);
  assert.match(boot, /webglcontextrestored/);
  assert.match(boot, /addEventListener\('pagehide'/);
  assert.match(boot, /function dispose\(\)/);
  assert.match(boot, /shadowRT\.dispose\(\)/);
  assert.match(boot, /renderer\.dispose\(\)/);
  assert.match(boot, /createDressingDynRes\(/);

  assert.match(room, /st\.shouldEvictUnworn\?\.\(\)/);
  assert.match(room, /st\.addons\.evictUnworn\?\.\(\)/);
  assert.match(bake, /\bbake:\s*true\b/, 'bake.js stays pinned to deterministic high quality');
  assert.equal(existsSync(new URL('../../bake/life/', import.meta.url)), false);
});
