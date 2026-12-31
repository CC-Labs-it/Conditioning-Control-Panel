/* Cotton-candy banks and soap bubbles stay fixed in the world, with close parallax.
 * Four shared instanced draws need no extra texture or decoder. */
import { Group, InstancedMesh, SphereGeometry, MeshBasicNodeMaterial, InstancedBufferAttribute, Color } from 'three/webgpu';
import { vec3, normalize, normalWorld, normalView, positionView, positionGeometry, positionLocal, dot, clamp, mix, sin, float, fwidth, smoothstep, uniform, instancedBufferAttribute } from 'three/tsl';

export const THRESHOLD_PINKS = Object.freeze(['#ff91cc', '#fff5fc', '#e60087']);
export function thresholdStoneColour(track, row) {
  const lanes = track.fields?.find(f => f.id === row.field)?.lanes || [0];
  return THRESHOLD_PINKS[Math.max(0, lanes.indexOf(row.x)) % 3];
}

/** Seeded scenery with every puff and its full motion clear of all road decks. */
export function thresholdAtmosphereLayout(track, { phone = false } = {}) {
  if (track.id !== 'threshold') return { clouds: [], bubbles: [] };
  let seed = 28419;
  const rnd = () => ((seed = seed * 16807 % 2147483647) - 1) / 2147483646;
  const samples = [];
  for (let s = 0; s < track.lengthM; s += 10) samples.push(track.frameAt(s));
  const clouds = [], bubbles = [];
  const clear = (p, radius) => samples.every(f => {
    const d = p.map((v, i) => v - f.p[i]);
    if (Math.abs(d.reduce((n, v, i) => n + v * f.t[i], 0)) > radius + 12) return true;
    const up = d.reduce((n, v, i) => n + v * f.n[i], 0);
    return up < -radius - 5 || up > radius + 12 ||
      Math.abs(d.reduce((n, v, i) => n + v * f.b[i], 0)) > f.w / 2 + radius + 3;
  });
  const point = (f, side, up) => f.p.map((v, i) => v + f.b[i] * side + f.n[i] * up);
  const count = phone ? 70 : 150;
  for (let i = 0; i < count; i++) {
    const f = track.frameAt((i + .25) / count * track.lengthM), side = i % 2 ? -1 : 1;
    const close = i % 3 === 0, r = close ? 1.2 + rnd() * 2.3 : 2.5 + rnd() * 5;
    const p = point(f, side * (f.w / 2 + r + (close ? 8 : 18 + rnd() * 70)), close ? 3 + rnd() * 6 : 10 + rnd() * 36);
    if (clear(p, r + 1.5)) bubbles.push({ p, r, phase: rnd() * Math.PI * 2, close });
  }
  const banks = phone ? 30 : 64;
  for (let i = 0; i < banks; i++) {
    const f = track.frameAt((i + .5) / banks * track.lengthM), side = i % 2 ? 1 : -1;
    const r = 5 + rnd() * 5, close = i % 4 === 0;
    const centre = point(f, side * (f.w / 2 + (close ? 22 : 45 + rnd() * 70)), close ? -9 : 18 + rnd() * 38);
    for (let j = 0; j < 5; j++) {
      const size = r * (.65 + rnd() * .5);
      const p = centre.map((v, k) => v + (k === 1 ? (j === 2 ? r * .4 : 0) : (rnd() - .5) * r * 2.3));
      if (clear(p, size * 1.5 + 1.5)) clouds.push({ p, r: size, phase: i * .7, colour: i % 3 });
    }
  }
  return { clouds, bubbles };
}

export function createThresholdAtmosphere(track, options = {}) {
  const layout = thresholdAtmosphereLayout(track, options), object = new Group(); object.name = 'threshold-pink-atmosphere';
  const geometry = new SphereGeometry(1, 16, 10), colour = new Color(), white = new Color('#fff5fc');
  // Rounded scallops stay inside the original unit sphere and its tested road clearance.
  const cloudGeometry = new SphereGeometry(1, options.phone ? 16 : 24, options.phone ? 10 : 14);
  const vertices = cloudGeometry.attributes.position;
  for (let i = 0; i < vertices.count; i++) {
    const x = vertices.getX(i), y = vertices.getY(i), z = vertices.getZ(i);
    const lobe = .94 + .06 * Math.sin(x * 8 + z * 3) * Math.sin(y * 7 - z * 4);
    vertices.setXYZ(i, x * lobe, y * lobe, z * lobe);
  }
  cloudGeometry.computeVertexNormals();
  const cloudDriftData = new Float32Array(Math.max(1, layout.clouds.length) * 2);
  for (let i = 0; i < layout.clouds.length; i++) {
    const row = layout.clouds[i];
    cloudDriftData[i * 2] = row.phase;
    cloudDriftData[i * 2 + 1] = 1.2 / (row.r * .7);
  }
  const aCloudDrift = instancedBufferAttribute(new InstancedBufferAttribute(cloudDriftData, 2), 'vec2');
  const uCloudTime = uniform(0), uCloudAmp = uniform(1);
  const clouds = new MeshBasicNodeMaterial({ color: '#ffffff' });
  clouds.positionNode = positionLocal.add(vec3(0, sin(uCloudTime.add(aCloudDrift.x)).mul(uCloudAmp).mul(aCloudDrift.y), 0));
  const p = positionGeometry, lamp = dot(normalize(normalWorld), normalize(vec3(-.4, .85, .35)));
  const grainPhase = p.x.mul(47).add(sin(p.z.mul(19)).mul(2)).add(p.y.mul(31));
  const grain = sin(grainPhase).mul(float(1).sub(smoothstep(.5, 1.5, fwidth(grainPhase))));
  const whorl = sin(p.x.mul(9).add(sin(p.z.mul(6)).mul(2)).add(p.y.mul(7)));
  clouds.colorNode = vec3(1).mul(clamp(lamp.mul(.22).add(.79).add(whorl.mul(.035)).add(grain.mul(.015)), .5, 1.05));
  const soap = new MeshBasicNodeMaterial({ transparent: true, depthWrite: false });
  const rim = dot(normalize(normalView), normalize(positionView.negate())).abs().oneMinus();
  const pink = new Color('#ffb2dd'), pearl = new Color('#fff7fe'), lilac = new Color('#c7b5ff'), ice = new Color('#b5ffe9');
  const film = sin(rim.mul(18).add(normalWorld.y.mul(2))).mul(.5).add(.5);
  const cool = mix(vec3(lilac.r, lilac.g, lilac.b), vec3(ice.r, ice.g, ice.b), film);
  const tint = mix(vec3(pink.r, pink.g, pink.b), cool, film.mul(.65));
  soap.colorNode = mix(tint, vec3(pearl.r, pearl.g, pearl.b), rim.pow(7).mul(.8));
  soap.opacityNode = rim.pow(2).mul(.5).add(.025);
  const glint = new MeshBasicNodeMaterial({ color: '#fff7fe', transparent: true, opacity: .72, depthWrite: false });
  const mistPaint = new MeshBasicNodeMaterial({ color: '#f586c9', transparent: true, opacity: .13, depthWrite: false });
  const cloudMesh = new InstancedMesh(cloudGeometry, clouds, layout.clouds.length);
  const bubbleMesh = new InstancedMesh(geometry, soap, layout.bubbles.length);
  const glints = new InstancedMesh(geometry, glint, layout.bubbles.length * 2);
  const mistRows = layout.clouds.filter((_, i) => i % 6 === 0), mist = new InstancedMesh(geometry, mistPaint, mistRows.length);
  cloudMesh.name = 'pink-cloud-banks'; bubbleMesh.name = 'floating-soap-bubbles'; glints.name = 'bubble-glints';
  mist.name = 'pink-mist-banks'; object.add(cloudMesh, bubbleMesh, glints, mist);
  layout.clouds.forEach((row, i) => cloudMesh.setColorAt(i, colour.set(THRESHOLD_PINKS[row.colour]).lerp(white, .32)));

  const writeBaseMatrix = (arr, i, px, py, pz, sx, sy, sz) => {
    const b = i * 16;
    arr[b] = sx; arr[b + 1] = 0; arr[b + 2] = 0; arr[b + 3] = 0;
    arr[b + 4] = 0; arr[b + 5] = sy; arr[b + 6] = 0; arr[b + 7] = 0;
    arr[b + 8] = 0; arr[b + 9] = 0; arr[b + 10] = sz; arr[b + 11] = 0;
    arr[b + 12] = px; arr[b + 13] = py; arr[b + 14] = pz; arr[b + 15] = 1;
  };
  const cloudArr = cloudMesh.instanceMatrix.array;
  for (let i = 0; i < layout.clouds.length; i++) {
    const row = layout.clouds[i];
    writeBaseMatrix(cloudArr, i, row.p[0], row.p[1], row.p[2], row.r * 1.4, row.r * .7, row.r);
  }
  cloudMesh.instanceMatrix.needsUpdate = true;

  const bubbleCount = layout.bubbles.length, bBase = new Float32Array(bubbleCount * 5);
  const bubbleArr = bubbleMesh.instanceMatrix.array, glintArr = glints.instanceMatrix.array;
  for (let i = 0; i < bubbleCount; i++) {
    const row = layout.bubbles[i], j = i * 5;
    bBase[j] = row.p[0]; bBase[j + 1] = row.p[1]; bBase[j + 2] = row.p[2]; bBase[j + 3] = row.r; bBase[j + 4] = row.phase;
    writeBaseMatrix(bubbleArr, i, row.p[0], row.p[1], row.p[2], row.r, row.r, row.r);
    writeBaseMatrix(glintArr, i * 2, row.p[0] - row.r * .32, row.p[1] + row.r * .62, row.p[2] - row.r * .62, row.r * .11, row.r * .2, row.r * .045);
    writeBaseMatrix(glintArr, i * 2 + 1, row.p[0] + row.r * .43, row.p[1] - row.r * .47, row.p[2] + row.r * .71, row.r * .065, row.r * .11, row.r * .035);
  }

  const mistCount = mistRows.length, mBase = new Float32Array(mistCount * 5), mistArr = mist.instanceMatrix.array;
  for (let i = 0; i < mistCount; i++) {
    const row = mistRows[i], j = i * 5;
    mBase[j] = row.p[0]; mBase[j + 1] = row.p[1] - row.r * .35; mBase[j + 2] = row.p[2]; mBase[j + 3] = row.r; mBase[j + 4] = row.phase;
    writeBaseMatrix(mistArr, i, mBase[j], mBase[j + 1], mBase[j + 2], row.r * 1.4, row.r * .25, row.r);
  }

  let time = 0, disposed = false, appliedQuiet = false, sinceBubble = 0, sinceMist = 0;
  function placeBubbles(quiet = false) {
    const bPhase = time * .38;
    for (let i = 0; i < bubbleCount; i++) {
      const j = i * 5, r = bBase[j + 3], b = i * 16;
      let bx = bBase[j], by = bBase[j + 1];
      if (!quiet) {
        const ph = bPhase + bBase[j + 4];
        by += Math.sin(ph) * 1.1;
        bx += Math.cos(ph * .7) * .45;
      }
      bubbleArr[b + 12] = bx; bubbleArr[b + 13] = by;
      const g0 = i * 32, g1 = g0 + 16;
      glintArr[g0 + 12] = bx - r * .32; glintArr[g0 + 13] = by + r * .62;
      glintArr[g1 + 12] = bx + r * .43; glintArr[g1 + 13] = by - r * .47;
    }
    bubbleMesh.instanceMatrix.needsUpdate = true;
    glints.instanceMatrix.needsUpdate = true;
  }
  function placeMist(quiet = false) {
    const mPhase = time * .16;
    for (let i = 0; i < mistCount; i++) {
      const j = i * 5, b = i * 16;
      mistArr[b + 13] = mBase[j + 1] + (quiet ? 0 : Math.sin(mPhase + mBase[j + 4]) * 1.2);
    }
    mist.instanceMatrix.needsUpdate = true;
  }
  function place(quiet = false) {
    uCloudTime.value = time * .16;
    uCloudAmp.value = quiet ? 0 : 1;
    placeBubbles(quiet);
    placeMist(quiet);
    appliedQuiet = quiet;
    sinceBubble = 0;
    sinceMist = 0;
  }
  place(false);
  for (const mesh of [cloudMesh, bubbleMesh, glints, mist]) { mesh.computeBoundingSphere(); mesh.boundingSphere.radius += 4; }
  return { object, layout,
    update(dt, view = {}) {
      if (disposed || view.paused) return;
      const quiet = !!(view.gentle || view.reducedMotion);
      if (quiet && appliedQuiet) return;
      const step = Math.max(0, Math.min(.1, dt));
      if (!quiet) time += step;
      uCloudTime.value = time * .16;
      uCloudAmp.value = quiet ? 0 : 1;
      const flipQuiet = quiet !== appliedQuiet;
      sinceBubble += step; sinceMist += step;
      if (flipQuiet || sinceBubble >= 1 / 30) { placeBubbles(quiet); sinceBubble = 0; }
      if (flipQuiet || sinceMist >= 1 / 15) { placeMist(quiet); sinceMist = 0; }
      appliedQuiet = quiet;
    },
    reset() { time = 0; place(false); },
    dispose() {
      if (disposed) return; disposed = true; object.removeFromParent();
      for (const mesh of [cloudMesh, bubbleMesh, glints, mist]) mesh.dispose();
      geometry.dispose(); cloudGeometry.dispose(); clouds.dispose(); soap.dispose(); glint.dispose(); mistPaint.dispose();
    },
  };
}
