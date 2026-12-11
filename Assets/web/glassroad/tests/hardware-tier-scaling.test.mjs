import test from 'node:test';
import assert from 'node:assert/strict';
import { registerHooks } from 'node:module';
import { readFileSync } from 'node:fs';
import { pickTier, isDiscreteGpu, isIntegratedGpu, isSoftwareGpu, setTier, Q } from '../render/quality.js';
import { deviceClass, parseSimProfile, DEVICE, setDevice, setDeviceFlags } from '../render/deviceClass.js';

const moduleUrl = (source) => 'data:text/javascript;base64,' + Buffer.from(source).toString('base64');
const postModule = moduleUrl(`
  import { Q } from ${JSON.stringify(new URL('../render/quality.js', import.meta.url).href)};
  export const createPost = (three, scene, camera, opts) => ({
    three, scene, camera, antialias: Q.antialias, samples: opts?.samples ?? three.msaaSamples,
    setScene() {}, detachScene() {}, dispose() {},
  });
`);
const gpuModule = moduleUrl(`
  export class WebGPURenderer {
    constructor(opts) {
      this.opts = opts;
      this.backend = {
        isWebGPUBackend: !opts.forceWebGL,
        compatibilityMode: !!globalThis.__testCompatMode,
        gl: {
          getExtension() { return null; },
          getParameter() { return globalThis.__testGlRenderer || 'NVIDIA GeForce RTX 4080'; },
        },
      };
      this.info = { render: {} };
    }
    async init() {}
    setDrawingBufferSize(...size) { this.bufferSize = size; }
    getPixelRatio() { return 1; }
    dispose() {}
  }
  export class Group {} export class Mesh {} export class Sprite {} export class PlaneGeometry {}
  export class NodeBuilder { getUniformBufferLimit() { return 65536; } }
`);

const hooks = registerHooks({
  resolve(specifier, context, next) {
    const parent = context.parentURL || '';
    if (parent.endsWith('/render/renderer.js') && specifier === './post.js') return { url: postModule, shortCircuit: true };
    if ((parent.endsWith('/render/renderer.js') || parent.endsWith('/render/instancePrograms.js')) && specifier === 'three/webgpu') {
      return { url: gpuModule, shortCircuit: true };
    }
    return next(specifier, context);
  },
});
const { createRenderer } = await import('../render/renderer.js');
hooks.deregister();

test('pickTier: preserves webgl2 mid fallback without gpu/hw, excludes AMD APUs, promotes verified discrete GPUs', () => {
  assert.equal(pickTier({ webgl2: true }), 'mid');
  assert.equal(pickTier({}), 'high');

  // Generic AMD APUs must NOT be promoted as discrete GPUs.
  for (const apu of ['AMD Radeon Graphics', 'AMD Radeon(TM) Graphics', 'AMD Radeon 610M', '0x1002:0x13c0', 'RADV RAPHAEL_MENDOCINO']) {
    assert.equal(isDiscreteGpu(apu), false, apu + ' is not discrete');
    assert.equal(isIntegratedGpu(apu), true, apu + ' is integrated');
    assert.equal(pickTier({ webgl2: true, gpu: apu }), 'mid', apu + ' picks mid');
  }

  // Verified discrete GPUs pick 'high' even on WebGL2 when !swRender && !shmCompositor.
  for (const dgpu of [
    'NVIDIA GeForce RTX 4080',
    'Intel(R) Arc(TM) A770',
    'AMD Radeon RX 7900 XTX',
    'AMD Radeon Pro W6800',
    'AMD Radeon RX Vega 64',
    'AMD RDNA 3',
    'Apple M3 Max',
  ]) {
    assert.equal(isDiscreteGpu(dgpu), true, dgpu + ' is discrete');
    assert.equal(pickTier({ webgl2: true, gpu: dgpu }), 'high', dgpu + ' picks high on WebGL2');
  }

  // caps.hw discreteGpu, shmCompositor, and swRender flags
  assert.equal(pickTier({ webgl2: true, hw: { discreteGpu: true, swRender: false, shmCompositor: false } }), 'high');
  assert.equal(pickTier({ webgl2: true, hw: { discreteGpu: true, swRender: false, shmCompositor: true } }), 'mid');
  assert.equal(pickTier({ webgl2: false, gpu: 'NVIDIA GeForce RTX 4080', hw: { discreteGpu: true, swRender: true } }), 'phone');
  assert.equal(isSoftwareGpu('Google SwiftShader'), true);
  assert.equal(pickTier({ gpu: 'llvmpipe (LLVM 19.1.0, 256 bits)' }), 'phone');
});

test('simProfile and deviceClass support phone, weak-laptop, igpu, and desktop profiles', () => {
  assert.equal(parseSimProfile('?simProfile=phone').device, 'phone');
  assert.equal(parseSimProfile('?simProfile=weak-laptop').hw.profile, 'low');
  assert.equal(parseSimProfile('?simProfile=igpu').hw.profile, 'desktop-igpu');
  assert.equal(parseSimProfile('?simProfile=desktop').hw.discreteGpu, true);
  assert.equal(parseSimProfile('?simProfile=unknown'), null);

  assert.equal(deviceClass({ simProfile: 'phone' }), 'phone');
  assert.equal(deviceClass({ simProfile: 'weak-laptop' }), 'desktop');
  assert.equal(pickTier({ gpu: 'NVIDIA GeForce RTX 4080', hw: parseSimProfile('?simProfile=phone').hw }), 'phone');
  assert.equal(pickTier({ gpu: 'NVIDIA GeForce RTX 4080', hw: parseSimProfile('?simProfile=weak-laptop').hw }), 'phone');
  assert.equal(pickTier({ gpu: 'NVIDIA GeForce RTX 4080', hw: parseSimProfile('?simProfile=igpu').hw }), 'mid');
  assert.equal(pickTier({ webgl2: true, hw: parseSimProfile('?simProfile=desktop').hw }), 'high');
});

test('createRenderer exposes shmCompositor and msaaSamples, honors ?renderer= override, and handles ?simProfile=phone', async (t) => {
  const prevLoc = globalThis.location;
  const prevGl = globalThis.__testGlRenderer;
  const prevCompat = globalThis.__testCompatMode;
  t.after(() => {
    globalThis.location = prevLoc;
    globalThis.__testGlRenderer = prevGl;
    globalThis.__testCompatMode = prevCompat;
    setTier('high'); setDevice('desktop'); setDeviceFlags({ shmCompositor: false, swRender: false });
  });

  const makeCanvas = () => ({ clientWidth: 1280, clientHeight: 720, getContext: () => ({}) });

  // 1. Desktop RTX 4080 on WebGL2 via ?renderer=webgl2 (with forceRenderer null): high tier + 4x MSAA
  globalThis.location = { search: '?renderer=webgl2', origin: 'https://ccp.game' };
  globalThis.__testGlRenderer = 'NVIDIA GeForce RTX 4080';
  globalThis.__testCompatMode = false;
  const rDesktop = await createRenderer(makeCanvas(), {
    forceRenderer: null,
    hw: { discreteGpu: true, swRender: false, shmCompositor: false, profile: 'desktop-high' },
  });
  assert.equal(rDesktop.backend, 'webgl2');
  assert.equal(rDesktop.tier, 'high');
  assert.equal(rDesktop.shmCompositor, false);
  assert.equal(rDesktop.msaaSamples, 4);
  assert.equal(rDesktop.three.msaaSamples, 4);
  assert.equal(rDesktop.post({}, {}).samples, 4);
  rDesktop.dispose();

  // 2. WebKitGTK SHM compositor: mid tier + 0 MSAA samples + DEVICE.shmCompositor === true + DPR capped at 1.0
  const prevDpr = globalThis.devicePixelRatio;
  globalThis.devicePixelRatio = 1.3;
  globalThis.location = { search: '', origin: 'https://ccp.game' };
  const rShm = await createRenderer(makeCanvas(), {
    forceRenderer: 'webgl2',
    hw: { discreteGpu: true, swRender: false, shmCompositor: true, profile: 'desktop-high' },
  });
  assert.equal(rShm.tier, 'mid');
  assert.equal(rShm.shmCompositor, true);
  assert.equal(DEVICE.shmCompositor, true);
  assert.equal(rShm.msaaSamples, 0);
  assert.equal(rShm.post({}, {}).samples, 0);
  assert.equal(rShm.three.bufferSize[2], 1, 'shmCompositor caps DPR at 1.0 even on 1.3 DPR displays');
  rShm.dispose();
  if (prevDpr === undefined) delete globalThis.devicePixelRatio; else globalThis.devicePixelRatio = prevDpr;

  // 3. ?simProfile=phone simulates phone device, phone tier, and 0 MSAA samples
  globalThis.location = { search: '?simProfile=phone', origin: 'https://ccp.game' };
  const rPhone = await createRenderer(makeCanvas(), { forceRenderer: 'webgl2' });
  assert.equal(rPhone.device, 'phone');
  assert.equal(rPhone.tier, 'phone');
  assert.equal(rPhone.msaaSamples, 0);
  rPhone.dispose();

  // 4. compatMode disables MSAA even on desktop high
  globalThis.location = { search: '', origin: 'https://ccp.game' };
  globalThis.__testCompatMode = true;
  const rCompat = await createRenderer(makeCanvas(), {
    forceRenderer: 'webgl2',
    hw: { discreteGpu: true, swRender: false, shmCompositor: false },
  });
  assert.equal(rCompat.tier, 'high');
  assert.equal(rCompat.msaaSamples, 0);
  rCompat.dispose();
});

test('boot.js telemetry payload includes faces, maxFaces, mediaReady, tier, and backend', () => {
  const boot = readFileSync(new URL('../boot.js', import.meta.url), 'utf8');
  assert.match(boot, /bridge\.telemetry\(\{\s*fps:\s*debug\.fps,\s*\.\.\.renderer\.stats\(\),\s*faces,\s*maxFaces,\s*mediaReady/);
});
