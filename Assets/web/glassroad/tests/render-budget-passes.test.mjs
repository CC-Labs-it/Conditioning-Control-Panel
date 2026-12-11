import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { registerHooks } from 'node:module';

const hooks = registerHooks({
  resolve(specifier, context, next) {
    const files = {
      'three': 'build/three.webgpu.min.js',
      'three/webgpu': 'build/three.webgpu.min.js',
      'three/tsl': 'build/three.tsl.min.js',
    };
    const path = files[specifier] || (specifier.startsWith('three/addons/') ? specifier.slice(6) : null);
    return path ? { url: new URL('../vendor/three/' + path, import.meta.url).href, shortCircuit: true } : next(specifier, context);
  },
});

const T = await import('three/webgpu');
const { vec3, vec4, context, texture } = await import('three/tsl');
const { Q, setTier } = await import('../render/quality.js');
const { DEVICE, setDevice } = await import('../render/deviceClass.js');
const { createPost } = await import('../render/post.js');
const { createScreenFx } = await import('../render/screenfx.js');
const { createAfterimageBackdrop } = await import('../render/afterimageBackdrop.js');
const { createRoadMaterial } = await import('../render/materials/road.js');
const { createSkyMaterial } = await import('../render/materials/sky.js');
const { createPalette } = await import('../render/materials/palette.js');
const { buildShadows } = await import('../render/shadows.js');
const { createWaterReflections } = await import('../render/waterReflections.js');
const { buildBoudoirMirrorRoom } = await import('../render/boudoirMirrorRoom.js');
const { createHitCam } = await import('../render/hitCam.js');
const { createBoostRim } = await import('../render/boostRim.js');
const { loadTrack } = await import('../track/load.js');
const { getBoudoirLayout } = await import('../track/boudoir-layout.js');
const { createState, S } = await import('../sim/state.js');
const { SCREEN_LOOK } = await import('../render/items/look.js');
hooks.deregister();

function shaderRenderer(isGlsl = false) {
  return {
    backend: {
      isWebGPUBackend: !isGlsl,
      isWebGLBackend: isGlsl,
      capabilities: { getUniformBufferLimit: () => 65536 },
      get: () => ({}),
      utils: { getTextureSampleData: () => ({ filterable: true, sampleCount: 1 }) },
      device: { limits: { maxSampledTexturesPerShaderStage: 16 } },
    },
    getMRT: () => null,
    getRenderTarget: () => null,
    getOutputRenderTarget: () => null,
    getOutputBufferType: () => T.HalfFloatType,
    getDrawingBufferSize: out => out.set(1280, 720),
    getMaxAnisotropy: () => 1,
    reversedDepthBuffer: false,
    contextNode: context({}),
    shadowMap: { enabled: false },
    lighting: { getNode: () => null },
    debug: { checkShaderErrors: false, diagnostics: { keywords: new Set() } },
    library: new T.StandardNodeLibrary(),
    nodes: { getCacheKey: () => 0 },
    toneMapping: 0,
    outputColorSpace: 'srgb',
    getColorSpace: () => 'srgb',
    hasFeature: () => false,
  };
}

function buildFrag(node, { isVec4 = false, glsl = false } = {}) {
  const m = new T.NodeMaterial();
  m.fragmentNode = isVec4 ? node : vec4(node, 1);
  const renderer = shaderRenderer(glsl);
  const mesh = new T.Mesh(new T.PlaneGeometry(), m);
  const Builder = glsl ? T.GLSLNodeBuilder : T.WGSLNodeBuilder;
  const b = new Builder(mesh, renderer);
  b.scene = new T.Scene();
  b.camera = new T.PerspectiveCamera();
  b.material = m;
  b.build();
  const frag = b.fragmentShader;
  mesh.geometry.dispose();
  m.dispose();
  return frag;
}

const wgslFor = (node, isVec4 = false) => buildFrag(node, { isVec4, glsl: false });

function installDomMock(t) {
  const prevDoc = globalThis.document, prevImg = globalThis.Image;
  const ctx2d = new Proxy({}, { get: (_t, prop) => prop === 'createLinearGradient' || prop === 'createRadialGradient' ? () => ({ addColorStop() {} }) : () => {} });
  globalThis.document = {
    createElement: (tag) => ({ tagName: tag.toUpperCase(), width: 0, height: 0, style: {}, getContext: () => ctx2d }),
    createElementNS: (_ns, tag) => ({ tagName: tag.toUpperCase(), style: {}, addEventListener() {}, removeEventListener() {} }),
  };
  globalThis.Image = class { set src(_) {} };
  t.after(() => {
    if (prevDoc === undefined) delete globalThis.document; else globalThis.document = prevDoc;
    if (prevImg === undefined) delete globalThis.Image; else globalThis.Image = prevImg;
  });
}

function mockThree(extra = {}) {
  return {
    _callDepth: 0,
    coordinateSystem: T.WebGLCoordinateSystem,
    shadowMap: { enabled: true },
    xr: { enabled: false },
    autoClear: false,
    getRenderTarget: () => null,
    setRenderTarget() {},
    getMRT: () => null,
    setMRT() {},
    getActiveCubeFace: () => 0,
    getActiveMipmapLevel: () => 0,
    ...extra,
  };
}

function resetEnv() {
  setTier('high');
  setDevice('desktop');
  delete DEVICE.shmCompositor;
  delete DEVICE.swRender;
}

test('post.js respects msaaSamples, fallback, compatibilityMode, and uniform-gates aberration/speedBlur/bloom/inset', (t) => {
  t.after(resetEnv);
  const origWarn = console.warn;
  console.warn = () => {};
  t.after(() => { console.warn = origWarn; });

  setTier('high');
  const scene = new T.Scene(), cam = new T.PerspectiveCamera();

  // Default high discrete GPU keeps 4x MSAA
  const pHigh = createPost(mockThree(), scene, cam);
  assert.equal(pHigh.samples, 4);
  pHigh.dispose();

  // Explicit msaaSamples = 0 (shmCompositor / phone) skips 4x MSAA without mutating frozen TIERS
  const pShm = createPost(mockThree({ msaaSamples: 0, shmCompositor: true }), scene, cam);
  assert.equal(pShm.samples, 0);
  pShm.dispose();

  // Compatibility mode always forces 0 samples even if msaaSamples = 4 is passed
  const pCompat = createPost(mockThree({ msaaSamples: 4, backend: { compatibilityMode: true } }), scene, cam);
  assert.equal(pCompat.samples, 0);
  pCompat.dispose();

  // Uniform gating in compiled outputNode WGSL/GLSL and unconditional col/alpha sampling
  const pGate = createPost(mockThree(), scene, cam);
  for (const glsl of [false, true]) {
    const frag = buildFrag(pGate.pipe.outputNode, { isVec4: true, glsl });
    const ifCount = (frag.match(/if \(/g) || []).length;
    assert.ok(ifCount >= 3, `expected uniform gates for aberration, speedBlur, bloom, inset (got ${ifCount})`);
    let depth = 0, inFlow = false, firstTopSample = -1, firstGateIf = -1;
    const lines = frag.split('\n');
    for (let idx = 0; idx < lines.length; idx++) {
      const line = lines[idx];
      if (/\bfn main\b|\bvoid main\b/.test(line)) inFlow = true;
      if (!inFlow) continue;
      if (firstGateIf < 0 && /^\s*if\s*\(\s*\(.*>\s*0\./.test(line)) firstGateIf = idx;
      if (depth === 1 && firstTopSample < 0 && (glsl ? /texture\s*\(/ : /textureSample\s*\(/).test(line)) firstTopSample = idx;
      depth += (line.match(/\{/g) || []).length - (line.match(/\}/g) || []).length;
    }
    assert.ok(firstTopSample >= 0 && firstGateIf > firstTopSample, `${glsl ? 'GLSL' : 'WGSL'} samples scenePass unconditionally at top level before uniform gate if()`);
    // Verify alpha mix reads a top-level (depth 1) vec4 variable, never a branch-only sample
    const mixMatch = frag.match(/mix\(\s*mix\(\s*1\.0,\s*(\w+)\.w,/);
    assert.ok(mixMatch, 'alpha mix expression found');
    const alphaVar = mixMatch[1];
    const assignLine = lines.findIndex(l => new RegExp(`^\\s*${alphaVar}\\s*=`).test(l));
    assert.ok(assignLine >= 0);
    let assignDepth = 0, inAssignFlow = false;
    for (let idx = 0; idx < assignLine; idx++) {
      const l = lines[idx];
      if (/\bfn main\b|\bvoid main\b/.test(l)) inAssignFlow = true;
      if (inAssignFlow) assignDepth += (l.match(/\{/g) || []).length - (l.match(/\}/g) || []).length;
    }
    assert.equal(assignDepth, 1, `${glsl ? 'GLSL' : 'WGSL'} alpha carrier ${alphaVar} must be assigned at top-level depth 1`);
  }
  assert.match(readFileSync(new URL('../render/post.js', import.meta.url), 'utf8'), /vec4\(out\.mul\(alpha\), alpha\)/);
  // BloomNode updateBefore bypasses internal blur passes when u.strength <= 0.001
  assert.ok(pGate.bloomNode);
  pGate.uniforms.strength.value = 0;
  pGate.bloomNode.updateBefore({ renderer: null }); // returns early without touching renderer
  pGate.dispose();
});

test('screenfx.js scales blurTaps and shatterTaps by tier and caches uniform writes when idle', (t) => {
  t.after(resetEnv);
  installDomMock(t);
  const origWarn = console.warn;
  console.warn = () => {};
  t.after(() => { console.warn = origWarn; });

  setTier('high');
  const fxHigh = createScreenFx(mockThree(), null);
  assert.equal(fxHigh.blurTaps, SCREEN_LOOK.blurTaps);
  assert.equal(fxHigh.shatterTaps, SCREEN_LOOK.shatterTaps);
  const frag = wgslFor(vec4(fxHigh.node(texture(new T.DataTexture(new Uint8Array([255, 255, 255, 255]), 1, 1))), 1));
  assert.match(frag, /if \( \( object\.nodeUniform\d+ > 0\.0005 \) \)/);
  // Idle updates do not rewrite theme colors or clock repeatedly
  fxHigh.update({ kind: 'none', k: 0, strength: 0, prevKind: 'none', prevK: 0 }, 0.016, 16 / 9, {}, null, 'threshold');
  assert.equal(fxHigh.uniforms.any.value, 0);
  fxHigh.dispose();

  setTier('mid');
  const fxMid = createScreenFx(mockThree(), null);
  assert.ok(fxMid.blurTaps < SCREEN_LOOK.blurTaps && fxMid.blurTaps >= 4);
  assert.ok(fxMid.shatterTaps < SCREEN_LOOK.shatterTaps && fxMid.shatterTaps >= 3);
  fxMid.dispose();

  setTier('phone');
  const fxPhone = createScreenFx(mockThree(), null);
  assert.ok(fxPhone.blurTaps <= fxMid.blurTaps);
  assert.ok(fxPhone.shatterTaps <= fxMid.shatterTaps);
  fxPhone.dispose();
});

test('afterimageBackdrop.js uses renderOrder 0.1, depthTest true, depthWrite false, radius > 700, and scales mid/phone', (t) => {
  t.after(resetEnv);
  setTier('high');
  const bHigh = createAfterimageBackdrop({ radius: 200, style: 'chromatic-turbulence' });
  assert.equal(bHigh.object.renderOrder, 0.1);
  assert.equal(bHigh.object.material.depthTest, true);
  assert.equal(bHigh.object.material.depthWrite, false);
  assert.ok(bHigh.object.geometry.parameters.radius > 700, 'radius clamped beyond 700 m horizon');
  const highVerts = bHigh.object.geometry.attributes.position.count;
  bHigh.dispose();

  setTier('mid');
  const bMid = createAfterimageBackdrop({ style: 'chromatic-turbulence' });
  assert.ok(bMid.object.geometry.attributes.position.count < highVerts);
  bMid.dispose();

  const bPhone = createAfterimageBackdrop({ phone: true, style: 'chromatic-turbulence' });
  assert.ok(bPhone.object.geometry.attributes.position.count < highVerts);
  bPhone.dispose();
});

test('materials/road.js gates procedural pattern evaluations p0..p4 and keeps fwidth derivatives in uniform control flow', () => {
  const track = loadTrack(JSON.parse(readFileSync(new URL('../tracks/threshold.json', import.meta.url), 'utf8')));
  const road = createRoadMaterial(createPalette(), null, track);
  const frag = wgslFor(vec4(road.material.colorNode, 1), true);
  const branchMatches = frag.match(/if \( \( /g) || [];
  assert.ok(branchMatches.length >= 5, `expected guarded branches for p0..p4 + shatter (got ${branchMatches.length})`);
  let depth = 0, inFlow = false;
  const derivsInIf = [];
  for (const line of frag.split('\n')) {
    if (/\bfn main\b/.test(line)) inFlow = true;
    if (!inFlow) continue;
    if (depth > 1 && /\b(fwidth|dpdx|dpdy)\s*\(/.test(line)) derivsInIf.push(line.trim());
    depth += (line.match(/\{/g) || []).length - (line.match(/\}/g) || []).length;
  }
  assert.deepEqual(derivsInIf, [], 'no fwidth/dpdx/dpdy calls inside any WGSL if() block');
  road.material.dispose();
});

test('materials/sky.js simplifies secondary/fallback layers on mid and phone without altering high', () => {
  const texCalls = [];
  const fakeTex = new T.DataTexture(new Uint8Array([255, 255, 255, 255]), 1, 1);
  const art = {
    tex(id) { texCalls.push(id); return fakeTex; },
  };
  const pal = createPalette('threshold');

  texCalls.length = 0;
  const highSky = createSkyMaterial(pal, art, { quality: 'high' });
  const highFrag = wgslFor(vec4(highSky.material.colorNode, 1));
  const highTexCount = texCalls.length;
  highSky.material.dispose();

  texCalls.length = 0;
  const midSky = createSkyMaterial(pal, art, { quality: 'mid' });
  const midFrag = wgslFor(vec4(midSky.material.colorNode, 1));
  const midTexCount = texCalls.length;
  midSky.material.dispose();

  texCalls.length = 0;
  const phoneSky = createSkyMaterial(pal, art, { quality: 'phone' });
  const phoneFrag = wgslFor(vec4(phoneSky.material.colorNode, 1));
  const phoneTexCount = texCalls.length;
  phoneSky.material.dispose();
  fakeTex.dispose();

  assert.ok(midTexCount < highTexCount, 'mid skips far galaxy haze / 2nd parallax star layer');
  assert.ok(phoneTexCount < midTexCount, 'phone skips parallax star layers');
  assert.ok(phoneFrag.length < highFrag.length);
});

test('shadows.js keeps 2048px on high, drops to 1024px on mid/shmCompositor, and switches to blob on phone/swRender', (t) => {
  t.after(resetEnv);
  const scene = new T.Scene();

  const sHigh = buildShadows(mockThree(), scene, null, { name: 'high', shadows: 'map' });
  assert.equal(sHigh.mode, 'map');
  assert.equal(sHigh.mapSize, 2048);
  assert.equal(sHigh.light.shadow.mapSize.x, 2048);
  sHigh.dispose();

  const sMid = buildShadows(mockThree(), scene, null, { name: 'mid', shadows: 'map' });
  assert.equal(sMid.mode, 'map');
  assert.equal(sMid.mapSize, 1024);
  sMid.dispose();

  const sShm = buildShadows(mockThree({ shmCompositor: true }), scene, null, { name: 'high', shadows: 'map' });
  assert.equal(sShm.mode, 'map');
  assert.equal(sShm.mapSize, 1024);
  sShm.dispose();

  const sSw = buildShadows(mockThree({ swRender: true }), scene, null, { name: 'high', shadows: 'map' });
  assert.equal(sSw.mode, 'blob');
  assert.equal(sSw.mapSize, 0);
  sSw.dispose();

  const sPhone = buildShadows(mockThree(), scene, null, { name: 'phone', shadows: 'blob' });
  assert.equal(sPhone.mode, 'blob');
  assert.equal(sPhone.mapSize, 0);
  sPhone.dispose();
});

test('waterReflections.js keeps 0.16s cadence on high, halves on mid/shmCompositor, and skips on phone', async (t) => {
  t.after(resetEnv);
  for (const [label, opts, expectAt02, expectAt04] of [
    ['high', { quality: 'high' }, 1, 2],
    ['mid', { quality: 'mid' }, 0, 1],
    ['shm', { quality: 'high', shmCompositor: true }, 0, 1],
    ['phone', { quality: 'phone' }, 0, 0],
  ]) {
    let renders = 0;
    const api = mockThree({
      render() { renders++; },
      async compileAsync() {},
    });
    const exclude = new T.Group();
    const ref = createWaterReflections({ scene: {}, renderer: api, exclude, ...opts });
    await ref.warm({ playerPos: [0, 0, 0] });
    renders = 0;
    ref.update(0.2, { playerPos: [1, 0, 0] });
    assert.equal(renders, expectAt02, `${label} at 0.2s`);
    ref.update(0.2, { playerPos: [2, 0, 0] });
    assert.equal(renders, expectAt04, `${label} at 0.4s`);
    ref.dispose();
  }
});

test('boudoirMirrorRoom.js skips off-frustum reflectors, uses 256px + every-2nd-frame on mid/shm, and disables on phone', (t) => {
  t.after(resetEnv);
  const track = loadTrack(JSON.parse(readFileSync(new URL('../tracks/boudoir.json', import.meta.url), 'utf8')));
  const hall = getBoudoirLayout(track).landmarks.find(r => r.id === 'drawer-hall');
  const f = track.frameAt(hall.s0 + 30);

  const makeCamera = (flipAway = false) => {
    const cam = new T.PerspectiveCamera(50, 16 / 9, 0.1, 800);
    cam.position.set(f.p[0] + f.n[0] * 5, f.p[1] + f.n[1] * 5, f.p[2] + f.n[2] * 5);
    const dir = flipAway ? -80 : 80;
    cam.lookAt(new T.Vector3(...f.p).addScaledVector(new T.Vector3(...f.t), dir));
    cam.updateMatrixWorld();
    return cam;
  };
  const makeRenderer = () => {
    let draws = 0, target = null, mrt = null;
    return {
      get draws() { return draws; },
      api: {
        autoClear: false,
        coordinateSystem: T.WebGLCoordinateSystem,
        getDrawingBufferSize: out => out.set(1920, 1080),
        getRenderTarget: () => target,
        getMRT: () => mrt,
        setRenderTarget: v => { target = v; },
        setMRT: v => { mrt = v; },
        render() { draws++; },
      },
    };
  };

  // Off-frustum shutter check on high
  const roomHigh = buildBoudoirMirrorRoom(track);
  const sceneHigh = new T.Scene(); sceneHigh.add(roomHigh.group); sceneHigh.updateMatrixWorld(true);
  const camAway = makeCamera(true);
  const rAway = makeRenderer();
  roomHigh.update(0.1, { camera: camAway, raceTimeS: 1 });
  const frontMat = roomHigh.group.children.find(m => m.material?.name === 'mirror-prismatic-shutter:0').material;
  roomHigh.reflections[2].reflector.updateBefore({ scene: sceneHigh, camera: camAway, renderer: rAway.api, material: frontMat });
  assert.equal(rAway.draws, 0, 'shutter reflector behind camera frustum is skipped');
  roomHigh.dispose();

  // Mid / shmCompositor reduces target to <= 256px and halves frame cadence
  setTier('mid');
  DEVICE.shmCompositor = true;
  const roomMid = buildBoudoirMirrorRoom(track);
  assert.equal(roomMid.diagnostics.maxTexturePx, 256);
  const sceneMid = new T.Scene(); sceneMid.add(roomMid.group); sceneMid.updateMatrixWorld(true);
  const camMid = makeCamera(false);
  const rMid = makeRenderer();
  const captureMid = () => roomMid.reflections.forEach((node, i) => node.reflector.updateBefore({
    scene: sceneMid,
    camera: camMid,
    renderer: rMid.api,
    material: roomMid.group.children.find(m => m.material?.name === (i === 2 ? 'mirror-prismatic-shutter:0' : 'mirror-live-scene:' + (i ? 1 : -1))).material,
  }));
  // Run ticks and confirm every 2nd frame skips wall capture while targets stay <= 256px
  for (let k = 0; k < 4; k++) {
    roomMid.update(0.2, { camera: camMid, raceTimeS: 1 + k * 0.2 });
    captureMid();
  }
  for (const node of roomMid.reflections) {
    for (const rt of node.reflector.renderTargets.values()) {
      assert.ok(rt.width <= 256 && rt.height <= 256);
    }
  }
  assert.ok(rMid.draws > 0 && rMid.draws < 8, `mid/shmCompositor halves cadence (${rMid.draws} draws over 4 ticks)`);
  roomMid.dispose();

  // Phone disables live captures
  setTier('phone');
  delete DEVICE.shmCompositor;
  const roomPhone = buildBoudoirMirrorRoom(track, null, null, { quality: 'phone' });
  const scenePhone = new T.Scene(); scenePhone.add(roomPhone.group); scenePhone.updateMatrixWorld(true);
  const rPhone = makeRenderer();
  roomPhone.update(0.2, { camera: makeCamera(false), raceTimeS: 1 });
  roomPhone.reflections.forEach((node, i) => node.reflector.updateBefore({
    scene: scenePhone,
    camera: makeCamera(false),
    renderer: rPhone.api,
    material: roomPhone.group.children.find(m => m.material?.name === (i === 2 ? 'mirror-prismatic-shutter:0' : 'mirror-live-scene:' + (i ? 1 : -1))).material,
  }));
  assert.equal(rPhone.draws, 0, 'phone disables live reflector passes');
  roomPhone.dispose();
});

test('hitCam.js skips inactive inset and scales target + halves update rate on mid/shmCompositor/phone', (t) => {
  t.after(resetEnv);
  const handlers = new Map();
  const bus = { on(name, fn) { handlers.set(name, fn); return () => handlers.delete(name); } };
  const calls = [];
  const renderer = {
    setInset(v) { calls.push(v); },
  };
  const world = { scene: new T.Scene(), karts: [new T.Group(), new T.Group()] };
  const player = createState(), victim = createState();
  victim[S.posZ] = 50;
  const mainCamera = new T.PerspectiveCamera();
  const baseCtx = {
    racing: true, paused: false, card: false, finished: false, gentle: false,
    racers: [{ view: player, meta: { i: 0 } }, { view: victim, meta: { i: 1 } }],
    player, mainCamera, viewW: 1280, viewH: 720,
  };

  setTier('mid');
  const cam = createHitCam({ bus, feel: null, renderer, world, doc: null });
  // Idle: no redundant setInset calls
  cam.update(0.016, baseCtx);
  assert.equal(calls.length, 0);

  handlers.get('item-hit')({ by: 0, victim: 1, verdict: 'hit', kind: 'pendulum' });
  cam.update(0.016, baseCtx);
  cam.update(0.016, baseCtx);
  cam.update(0.016, baseCtx);
  assert.equal(calls.length, 3);
  assert.equal(calls[0].targetScale, 0.75);
  assert.equal(calls[0].skipRender, false);
  assert.equal(calls[1].skipRender, true);
  assert.equal(calls[2].skipRender, false);
  assert.equal(cam.stats.renders, 2);
  assert.equal(cam.stats.renderSkips, 1);

  // Pausing clears inset immediately
  cam.update(0.016, { ...baseCtx, paused: true });
  assert.equal(calls.at(-1), null);
  cam.dispose();
});

test('boostRim.js uniform-gates streak shader and skips redundant uniform updates when idle', (t) => {
  t.after(resetEnv);
  const rim = createBoostRim();
  const frag = wgslFor(rim.apply(vec3(0.2, 0.3, 0.4)));
  assert.match(frag, /if \( \( object\.nodeUniform\d+ > 0\.001 \) \)/);
  const fxIdle = { speedFeel: 0, speedLines: 0 };
  const view = { enabled: true, off: false, boostKind: 0, motion: 'full', gentle: false, palette: () => ['#ff0088', '#00ffff'] };
  rim.update(fxIdle, 0.016, 16 / 9, view);
  assert.equal(rim.uniforms.level.value, 0);
  // On shmCompositor, layer count scales down to 1 when active
  DEVICE.shmCompositor = true;
  rim.update({ speedFeel: 2, speedLines: 1 }, 0.2, 16 / 9, { ...view, boostKind: 4 });
  assert.equal(rim.uniforms.layers.value, 1);
});
