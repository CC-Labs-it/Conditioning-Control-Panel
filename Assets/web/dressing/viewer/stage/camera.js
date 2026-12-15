// Camera presets (full, portrait, face), smooth moves between them and a slow sway the mouse can take over.
import * as THREE from 'three';
import { OrbitControls } from 'three/addons/controls/OrbitControls.js';

const ease = (t) => t * t * t * (t * (t * 6 - 15) + 10);

export function createCameraRig(canvas, opts) {
  const camera = new THREE.PerspectiveCamera(26, 1, 0.03, 50);
  camera.position.set(0, 1.0, 5);
  const controls = new OrbitControls(camera, canvas);
  controls.enableDamping = true;
  controls.dampingFactor = 0.08;
  controls.enablePan = true;
  controls.screenSpacePanning = true;
  controls.panSpeed = 0.5;
  controls.rotateSpeed = 0.6;
  controls.zoomSpeed = 0.8;
  controls.minDistance = 0.3;
  controls.maxDistance = 7;
  controls.minPolarAngle = Math.PI * 0.18;
  controls.maxPolarAngle = Math.PI * 0.62;

  let presets = {};
  let figure = null;
  let raise = 0; // how far her shoes lift her off her bare-foot height, in metres
  let move = null;
  let idleSince = performance.now();
  let swayOn = opts.orbit;
  let swayAmp = 0;
  let swayT = 0;
  let current = 'full';

  controls.addEventListener('start', () => { move = null; idleSince = Infinity; swayAmp = 0; });
  controls.addEventListener('end', () => { idleSince = performance.now(); });

  // head: world position of the head bone in bare feet; height: figure height in bare feet; ground: floor y.
  function setFigure(f) { figure = f; build(); }
  function build() {
    const { head, height, ground = 0 } = figure;
    const s = height / 1.82;
    const tall = height * 0.935 + raise; // soles to the top of her hair as she stands (1.70 m; `height` counts an updo)
    const face = head.clone().add(new THREE.Vector3(0, 0.085 * s + raise, 0.03 * s));
    const portrait = head.clone().add(new THREE.Vector3(0, 0.03 * s + raise, 0)); // round 2: framed higher, the bun was cut
    // The whole view leaves room for the button bars: about 14 % free over her head, 6 % under her soles.
    const mid = new THREE.Vector3(head.x, ground + tall * 0.55, head.z);
    // CCP room round 3 (Mort): her shoes and boots, from the floor to above the knee, seen a little from above
    const feet = new THREE.Vector3(head.x, ground + 0.22 * s, head.z);
    const fit = (h, fov) => (h / 2) / Math.tan(THREE.MathUtils.degToRad(fov / 2));
    presets = {
      full: { target: mid, dist: fit(tall * 1.25, 26), fov: 26, lift: 0.04 },
      portrait: { target: portrait, dist: fit(0.6 * s, 24), fov: 24, lift: 0.06 },
      face: { target: face, dist: fit(0.36 * s, 22), fov: 22, lift: 0.04 },
      feet: { target: feet, dist: fit(0.72 * s, 24), fov: 24, lift: 0.3 },
    };
    controls.minDistance = 0.25 * s;
    controls.maxDistance = 7 * s;
  }

  // Her shoes changed how high she stands: the framing on screen follows by the same amount, and whatever turn, zoom or
  // pan the player made is kept.
  function setLift(y) {
    if (!figure || Math.abs(y - raise) < 1e-5) return;
    const was = presets[current];
    raise = y;
    build();
    const now = presets[current];
    if (move) { move.to = poseFor(current); return; }
    off.copy(camera.position).sub(controls.target).multiplyScalar(now.dist / was.dist);
    controls.target.add(now.target).sub(was.target);
    camera.position.copy(controls.target).add(off);
  }

  function poseFor(name) {
    const p = presets[name];
    if (!p) return null;
    const dir = new THREE.Vector3(0, Math.sin(p.lift), Math.cos(p.lift));
    return { pos: p.target.clone().addScaledVector(dir, p.dist), target: p.target.clone(), fov: p.fov };
  }

  function go(name, instant = false) {
    const to = poseFor(name);
    if (!to) return;
    current = name;
    // the whole view never sinks to the floor line: from there her shadow is a thread and she seems to float
    controls.maxPolarAngle = Math.PI * (name === 'full' ? 0.52 : 0.62);
    if (instant) {
      camera.position.copy(to.pos); controls.target.copy(to.target); camera.fov = to.fov;
      camera.updateProjectionMatrix(); controls.update(); move = null;
    } else {
      move = { t: 0, dur: 1.1, from: { pos: camera.position.clone(), target: controls.target.clone(), fov: camera.fov }, to };
    }
    swayT = 0; swayAmp = 0; idleSince = performance.now();
  }

  const off = new THREE.Vector3();
  const sph = new THREE.Spherical();

  function update(dt) {
    if (move) {
      move.t = Math.min(1, move.t + dt / move.dur);
      const k = ease(move.t);
      camera.position.lerpVectors(move.from.pos, move.to.pos, k);
      controls.target.lerpVectors(move.from.target, move.to.target, k);
      camera.fov = THREE.MathUtils.lerp(move.from.fov, move.to.fov, k);
      camera.updateProjectionMatrix();
      if (move.t >= 1) move = null;
    } else if (swayOn && performance.now() - idleSince > 3500) {
      // Slow pendulum around wherever the camera rests: about +-14 degrees over 22 s, eased in.
      swayAmp = Math.min(1, swayAmp + dt / 4);
      swayT += dt;
      const w = (Math.PI * 2) / 22;
      const dTheta = THREE.MathUtils.degToRad(14) * swayAmp * w * Math.cos(w * swayT) * dt;
      off.copy(camera.position).sub(controls.target);
      sph.setFromVector3(off);
      sph.theta += dTheta;
      off.setFromSpherical(sph);
      camera.position.copy(controls.target).add(off);
    }
    controls.enabled = !move;
    controls.update();
  }

  // shift: pixels covered on the right (the open panel); the figure is centred in what is left.
  // below: pixels at the bottom of the canvas the presets do not frame (the dressing room's canvas reaches under its
  // button row; avwear-1215): she is framed in the top h - below pixels exactly as on a canvas that tall, and the rest is
  // more of the same picture drawn under it, so her feet are never cut at a line above the bottom when she is zoomed or
  // moved down. A drag turns and pans her as far for a pixel as on that shorter canvas.
  let size = [1, 1], shift = 0, below = 0;
  const rotateSpeed = controls.rotateSpeed, panSpeed = controls.panSpeed;
  function resize(w, h) {
    size = [w, h];
    const px = w > 900 ? shift : 0;
    const fh = Math.max(1, h - below);
    camera.aspect = (w + px) / fh; // the full virtual frame, so pixels stay square
    if (px > 0 || fh < h) camera.setViewOffset(w + px, fh, px, 0, w, h);
    else camera.clearViewOffset();
    camera.updateProjectionMatrix();
    controls.rotateSpeed = rotateSpeed * h / fh;
    controls.panSpeed = panSpeed * h / fh;
  }
  function setShift(px) { shift = px; resize(size[0], size[1]); }
  function setBelow(px) { below = Math.max(0, Number(px) || 0); resize(size[0], size[1]); }

  return {
    camera, controls, setFigure, setLift, go, update, resize, setShift, setBelow,
    current: () => current,
    fullDist: () => presets.full.dist,
    setOrbit(on) { swayOn = on; swayAmp = 0; swayT = 0; },
    orbit: () => swayOn,
    moving: () => !!move,
  };
}
