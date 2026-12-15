// Renderer, scene, generated environment, the three-light rig and the ground disc.
import * as THREE from 'three';
import { RoomEnvironment } from 'three/addons/environments/RoomEnvironment.js';
import { resolveDressingQuality, applyDeviceProfile } from './quality.js';

function probeGpuRenderer() {
  try {
    const c = document.createElement('canvas');
    c.width = c.height = 1;
    const gl = c.getContext('webgl2', { antialias: false, powerPreference: 'high-performance' })
      || c.getContext('webgl', { antialias: false, powerPreference: 'high-performance' });
    if (!gl) return '';
    const dbg = gl.getExtension('WEBGL_debug_renderer_info');
    const r = dbg ? gl.getParameter(dbg.UNMASKED_RENDERER_WEBGL) : gl.getParameter(gl.RENDERER);
    gl.getExtension('WEBGL_lose_context')?.loseContext();
    return String(r || '');
  } catch { return ''; }
}

export function createStage(canvas, opts) {
  const coarse = typeof matchMedia === 'function' && matchMedia('(pointer: coarse)').matches;
  const gpu = opts.bake ? '' : (opts.gpuName ?? probeGpuRenderer());
  const profile = resolveDressingQuality({
    search: typeof location !== 'undefined' ? location.search : '',
    gpu,
    coarse,
    ua: typeof navigator !== 'undefined' ? navigator.userAgent : '',
    devicePixelRatio: typeof window !== 'undefined' ? (window.devicePixelRatio || 1) : 1,
    bake: !!opts.bake,
  });
  applyDeviceProfile(profile);
  // Propagate resolved tier into opts before createLook and createAddons read hairPasses/hairRate/quality.
  opts.tier = profile.tier;
  opts.quality = profile.quality;
  opts.hairPasses = profile.hairPasses;
  opts.hairRate = profile.hairRate;

  const renderer = new THREE.WebGLRenderer({
    canvas,
    antialias: profile.antialias,
    alpha: true,
    premultipliedAlpha: true,
    powerPreference: profile.tier === 'phone' ? 'default' : 'high-performance',
    preserveDrawingBuffer: !!opts.shot,
  });
  renderer.setPixelRatio(profile.dprMax);
  renderer.setClearColor(0x000000, 0);
  renderer.outputColorSpace = THREE.SRGBColorSpace;
  const tm = { agx: THREE.AgXToneMapping, aces: THREE.ACESFilmicToneMapping, neutral: THREE.NeutralToneMapping,
    none: THREE.NoToneMapping }[opts.toneMapping] ?? THREE.AgXToneMapping;
  renderer.toneMapping = tm;
  renderer.toneMappingExposure = opts.exposure;
  renderer.shadowMap.enabled = profile.shadows;
  renderer.shadowMap.type = THREE.PCFShadowMap;

  const scene = new THREE.Scene();

  // Generated studio room for reflections and soft ambient light (no downloaded HDRI).
  const pmrem = new THREE.PMREMGenerator(renderer);
  const room = new RoomEnvironment();
  const envRT = pmrem.fromScene(room, 0.035);
  const envTex = envRT.texture;
  room.dispose?.();
  pmrem.dispose();
  scene.environment = envTex;
  scene.environmentIntensity = 0.2;
  // Turn the room a little so its bright panels land as catchlights high in the eyes.
  scene.environmentRotation.set(0, Math.PI * 0.15, 0);

  const rig = new THREE.Group();
  rig.name = '__lightRig';
  scene.add(rig);

  // Key: soft warm white from front, camera-left and above. The only shadow caster.
  const key = new THREE.DirectionalLight(new THREE.Color(1.0, 0.97, 0.94), 2.7);
  key.position.set(1.4, 2.7, 2.6);
  key.castShadow = profile.shadows;
  if (profile.shadows) {
    key.shadow.mapSize.set(profile.shadowMapPx, profile.shadowMapPx);
    key.shadow.blurSamples = profile.shadowBlurSamples;
  }
  key.shadow.camera.left = -1.0; key.shadow.camera.right = 1.0;
  key.shadow.camera.top = 2.1; key.shadow.camera.bottom = -0.2;
  key.shadow.camera.near = 0.5; key.shadow.camera.far = 8;
  key.shadow.bias = -0.0004;
  key.shadow.normalBias = 0.02;
  key.shadow.radius = 5;
  rig.add(key); rig.add(key.target);

  // Fill: cool, low, from the other side.
  const fill = new THREE.DirectionalLight(new THREE.Color(0.72, 0.8, 1.0), 0.28);
  fill.position.set(-2.4, 1.3, 1.8);
  rig.add(fill); rig.add(fill.target);

  // Rim: warm, from behind and above, lights the hair edge and shoulders.
  const rim = new THREE.DirectionalLight(new THREE.Color(1.0, 0.76, 0.56), 2.6);
  rim.position.set(-1.2, 2.8, -2.6);
  rig.add(rim); rig.add(rim.target);

  // Second, softer rim with a pink cast from the other side (the CCP accent).
  const rim2 = new THREE.DirectionalLight(new THREE.Color(1.0, 0.7, 0.82), 0.7);
  rim2.position.set(1.9, 1.7, -2.2);
  rig.add(rim2); rig.add(rim2.target);

  // Cool side fill (the round 1 fill), kept low; the clamshell fill from below is `fill`.
  const side = new THREE.DirectionalLight(new THREE.Color(0.72, 0.8, 1.0), 0.25);
  rig.add(side); rig.add(side.target);

  // Ground: a shadow catcher plus a faint warm disc that fades out.
  // The catcher reaches past her whole shadow: the key comes in about 31 degrees above the floor, so a 1.82 m figure
  // throws her head's shadow about 3 m behind her feet. The old 1.6 m disc cut her shadow at the hips with the disc's
  // rim, which reads as a straight chop on the floor (owner screenshot, 2026-12-10). The shadow now fades out softly
  // between SHADOW_FADE[0] and SHADOW_FADE[1] metres from her feet instead of stopping at an edge.
  const ground = new THREE.Group();
  ground.name = '__ground';
  const shadowMat = new THREE.ShadowMaterial({ color: 0x000000, opacity: 0.42, transparent: true, depthWrite: false });
  shadowMat.onBeforeCompile = (sh) => {
    sh.uniforms.shadowFade = { value: new THREE.Vector2(SHADOW_FADE[0], SHADOW_FADE[1]) };
    sh.vertexShader = 'varying vec2 vGroundXY;\n' + sh.vertexShader.replace('#include <begin_vertex>', '#include <begin_vertex>\n\tvGroundXY = position.xy;');
    sh.fragmentShader = 'uniform vec2 shadowFade;\nvarying vec2 vGroundXY;\n' + sh.fragmentShader.replace(
      'gl_FragColor = vec4( color, opacity * ( 1.0 - getShadowMask() ) );',
      'gl_FragColor = vec4( color, opacity * ( 1.0 - getShadowMask() ) * ( 1.0 - smoothstep( shadowFade.x, shadowFade.y, length( vGroundXY ) ) ) );');
  };
  const shadowDisc = new THREE.Mesh(new THREE.CircleGeometry(SHADOW_FADE[1] + 0.05, 96), shadowMat);
  shadowDisc.rotation.x = -Math.PI / 2;
  shadowDisc.receiveShadow = profile.shadows;
  shadowDisc.visible = profile.shadows;
  shadowDisc.renderOrder = -2;
  const glowDisc = new THREE.Mesh(new THREE.CircleGeometry(1.4, 64),
    new THREE.MeshBasicMaterial({ map: radialTexture(), transparent: true, depthWrite: false, toneMapped: false }));
  glowDisc.rotation.x = -Math.PI / 2;
  glowDisc.position.y = -0.001;
  glowDisc.renderOrder = -3;
  glowDisc.visible = opts.bg !== 'transparent';
  ground.add(glowDisc, shadowDisc);
  scene.add(ground);

  return { renderer, scene, lights: { key, fill, rim, rim2, side, rig, scene }, ground, envTex, envRT, profile };
}

// Where the floor shadow starts fading and where it is gone, in metres from her feet (the ground's centre).
const SHADOW_FADE = [1.7, 3.6];

// Aim the rig at the figure and fit the key's shadow box to it.
// Round 2: beauty clamshell. A big soft key nearly frontal and a little above eye level, a soft fill from below
// (lifts the shadow under chin and nose), the warm rim on the hair kept, the pink rim kept faint.
// Directions and strengths come from LIGHT, which ?tune= can override (keys start with L).
export const LIGHT = {
  Lkey: 2.2, LkeyX: 0.32, LkeyY: 0.62, LkeyZ: 1.0,   // key direction (toward the light), x = camera right
  Lfill: 0.8, LfillY: -0.55,                         // fill from below the camera
  Lside: 0.25,                                        // cool side fill, low
  Lrim: 1.6, Lrim2: 0.45, Lenv: 0.45, Lshadow: 8,
};
export function fitRig(lights, center, height, tune) {
  if (tune) for (const pair of tune.split(',')) {
    const [k, v] = pair.split(':');
    if (k in LIGHT && Number.isFinite(parseFloat(v))) LIGHT[k] = parseFloat(v);
  }
  const L = LIGHT;
  const { key, fill, rim, rim2, side } = lights;
  for (const l of [key, fill, rim, rim2, side]) l?.target.position.copy(center);
  const s = height / 1.82;
  const d = new THREE.Vector3(L.LkeyX, L.LkeyY, L.LkeyZ).normalize().multiplyScalar(3.2 * s);
  key.position.copy(center).add(d);
  key.intensity = L.Lkey;
  key.shadow.radius = L.Lshadow;
  fill.position.set(center.x + 0.05 * s, center.y + L.LfillY * 3 * s, center.z + 3.0 * s);
  fill.intensity = L.Lfill;
  fill.color.setRGB(1.0, 0.94, 0.92);
  if (side) { side.position.set(center.x - 2.2 * s, center.y + 0.3 * s, center.z + 1.6 * s); side.intensity = L.Lside; }
  rim.position.set(center.x - 1.0 * s, center.y + 2.2 * s, center.z - 2.4 * s);
  rim.intensity = L.Lrim;
  rim2.position.set(center.x + 1.8 * s, center.y + 1.2 * s, center.z - 2.4 * s);
  rim2.intensity = L.Lrim2;
  if (lights.scene) lights.scene.environmentIntensity = L.Lenv;
  // The key's shadow box, seen down the key's direction and centred on her middle: wide enough for her arms flung
  // out and tall enough for her arms over her head in a jump on heels (the farthest any room or tube clip reaches is
  // about 0.75 m to a side and 2.3 m up), with room to spare for the soft PCF edge. 2048 texels over 2.2 m keeps a
  // texel near 1 mm, so the wider box costs no sharpness.
  const cam = key.shadow.camera;
  cam.left = -1.1 * s; cam.right = 1.1 * s; cam.top = 1.6 * s; cam.bottom = -1.35 * s;
  cam.near = 0.3; cam.far = 9 * s;
  cam.updateProjectionMatrix();
}

function radialTexture() {
  const c = document.createElement('canvas');
  c.width = c.height = 256;
  const g = c.getContext('2d');
  const grd = g.createRadialGradient(128, 128, 0, 128, 128, 128);
  grd.addColorStop(0, 'rgba(70,48,56,0.55)');
  grd.addColorStop(0.45, 'rgba(52,36,42,0.28)');
  grd.addColorStop(1, 'rgba(30,20,24,0)');
  g.fillStyle = grd;
  g.fillRect(0, 0, 256, 256);
  const t = new THREE.CanvasTexture(c);
  t.colorSpace = THREE.SRGBColorSpace;
  return t;
}
