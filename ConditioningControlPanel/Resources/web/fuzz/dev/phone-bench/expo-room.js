// One Expo room, loaded the way ui/expo/zones.js load() does it: the same GLTFLoader with the meshopt decoder
// (worker for big views, as room-decoder.js), the shared-texture handler with ImageBitmap decode, the baked
// lightmap on uv1, the six probe faces through PMREM, and the same material patches. What it leaves out on
// purpose: door hardware and door leaves, archive bays (fitArchiveBays), exhibits, narration, media panes.
// Keep the material block in step with zones.js when that file changes.
import * as THREE from 'three';
import {GLTFLoader} from 'three/addons/loaders/GLTFLoader.js';
import {MeshoptDecoder} from 'three/addons/libs/meshopt_decoder.module.js';
import {createRoomDecoder} from './game-parts.js';

const faces = ['px', 'nx', 'py', 'ny', 'pz', 'nz'];
const viewFile = def => def.file || def.id + '.glb';
const roomAsset = (def, suffix) => (suffix === '-light.webp' && def.lightFile) ? def.lightFile : (def.assetStem || def.id) + suffix;

/** Every file a room needs, for staging: view, collision, light, six probes, then the textures its view names. */
export function roomFiles(def) {
  return [viewFile(def), def.collision || roomAsset(def, '-collision.glb'), roomAsset(def, '-light.webp'),
    ...faces.map(f => roomAsset(def, '-probe-' + f + '.webp'))];
}

export function glbImageNames(buffer) {
  const v = new DataView(buffer);
  if (v.getUint32(0, true) !== 0x46546c67) return [];
  const len = v.getUint32(12, true);
  const json = JSON.parse(new TextDecoder().decode(new Uint8Array(buffer, 20, len)));
  return (json.images || []).map(i => i.uri).filter(u => /^textures\/[a-f0-9]+\.webp$/.test(u || ''));
}

export async function loadRoom({def, base, renderer, scene, camera, compileRoom, lite = true, mark = () => {}, signal}) {
  const zonesURL = new URL('zones/', base).href;
  const stats = {files: 0, bytes: 0, textures: 0, texturePixels: 0, decodedTextureBytes: 0};
  const zone = {id: def.id, images: [], originalMaterials: new Set(), sources: new Map()};
  const sources = new Map();
  const anisotropy = Math.min(lite ? 4 : 8, renderer.capabilities.getMaxAnisotropy());
  const decoder = createRoomDecoder(MeshoptDecoder);
  async function request(name) {
    const response = await fetch(zonesURL + name, {signal});
    if (!response.ok) throw Error('HTTP ' + response.status + ' for ' + name);
    return response;
  }
  const count = n => { stats.files++; stats.bytes += n; };
  async function pixels(name) {
    const blob = await (await request(name)).blob(); count(blob.size);
    const bitmap = await createImageBitmap(blob, {colorSpaceConversion: 'none', premultiplyAlpha: 'none'});
    stats.texturePixels += bitmap.width * bitmap.height;
    return bitmap;
  }
  const manager = new THREE.LoadingManager();
  manager.addHandler(/^textures\/[a-f0-9]+\.webp$/, {
    load(uri, done, _progress, fail) {
      let entry = sources.get(uri);
      if (!entry) {
        entry = {promise: pixels(uri.slice(zonesURL.length)).then(b => { entry.source = new THREE.Source(b); stats.textures++; })};
        sources.set(uri, entry);
      }
      entry.promise.then(() => {
        const t = new THREE.Texture(); t.source = entry.source; t.userData.expoSharedSource = true; t.needsUpdate = true; done(t);
      }).catch(fail);
    }
  });
  const loader = new GLTFLoader(manager).setMeshoptDecoder(decoder);
  const bytes = async name => { const b = await (await request(name)).arrayBuffer(); count(b.byteLength); return b; };
  const parse = async data => (await loader.parseAsync(data, zonesURL)).scene;
  const image = async name => { const img = await pixels(name); zone.images.push(img); return img; };
  try {
    const jobs = [
      bytes(viewFile(def)).then(d => { mark('view bytes'); return parse(d); }).then(g => { zone.view = g; mark('view parsed'); }),
      bytes(def.collision || roomAsset(def, '-collision.glb')).then(parse).then(g => { zone.collider = g; }),
      image(roomAsset(def, '-light.webp')).then(img => {
        const light = zone.light = new THREE.Texture(img);
        light.channel = 1; light.flipY = false; light.colorSpace = THREE.SRGBColorSpace;
        light.generateMipmaps = true; light.minFilter = THREE.LinearMipmapLinearFilter; light.needsUpdate = true;
      }),
      ...faces.map((face, i) => image(roomAsset(def, '-probe-' + face + '.webp')).then(img => { (zone.faces ||= [])[i] = img; })),
    ];
    const results = await Promise.allSettled(jobs);
    const failure = results.find(r => r.status === 'rejected');
    if (failure) throw failure.reason;
    mark('files decoded');
    zone.probe = new THREE.CubeTexture(zone.faces);
    zone.probe.colorSpace = THREE.SRGBColorSpace; zone.probe.needsUpdate = true;
    zone.view.userData.reflectionProbe = zone.probe;
    const pmrem = new THREE.PMREMGenerator(renderer);
    zone.environment = pmrem.fromCubemap(zone.probe); pmrem.dispose();
    zone.view.updateMatrixWorld(true);
    // --- material block copied from zones.js load() ---
    const baked = new Map();
    zone.view.traverse(mesh => {
      if (!mesh.isMesh) return;
      const apply = m => {
        for (const key of ['map', 'normalMap', 'roughnessMap', 'metalnessMap', 'aoMap', 'emissiveMap']) if (m[key]) m[key].anisotropy = anisotropy;
        if (!m.isMeshStandardMaterial) return m;
        if (m.alphaTest > 0 && (m.name === 'garden_fern' || m.name === 'garden_calathea')) {
          m.alphaToCoverage = m.name === 'garden_calathea' && renderer.capabilities.maxSamples >= 2;
          m.normalScale.set(Math.sign(m.normalScale.x) * .27, Math.sign(m.normalScale.y) * .27);
        }
        if (m.name === 'garden_soil') m.normalScale.set(Math.sign(m.normalScale.x) * .23, Math.sign(m.normalScale.y) * .23);
        m.envMap = zone.environment.texture;
        m.envMapIntensity = def.dynamicProbeIntensity ?? 2.15;
        if (m.aoMap && m.aoMapIntensity === 1) m.aoMapIntensity = .32;
        if (mesh.userData.lightmap === false || !mesh.geometry.attributes.uv1) return m;
        if (!baked.has(m)) {
          const copy = m.clone(); copy.lightMap = zone.light;
          copy.envMapIntensity = m.name === 'alloy' || m.name === 'utility_silver' ? 1.25 : def.reflectionIntensity ?? .93;
          copy.lightMapIntensity = def.lightIntensity ?? Math.PI;
          zone.originalMaterials.add(m); baked.set(m, copy);
        }
        return baked.get(m);
      };
      mesh.material = Array.isArray(mesh.material) ? mesh.material.map(apply) : apply(mesh.material);
    });
    if (def.id === 'catwalk') {
      const metalwork = new Set();
      zone.view.traverse(mesh => { if (mesh.isMesh) for (const m of [mesh.material].flat()) metalwork.add(m); });
      for (const m of metalwork) {
        m.onBeforeCompile = shader => {
          shader.vertexShader = 'varying vec3 crownLocal;\n' + shader.vertexShader.replace('#include <project_vertex>',
            'crownLocal=(modelMatrix*vec4(transformed,1.)).xyz-vec3(-22.,2.75,-5.);\n#include <project_vertex>');
          shader.fragmentShader = 'varying vec3 crownLocal;\n' + shader.fragmentShader.replace('#include <clipping_planes_fragment>',
            '#include <clipping_planes_fragment>\nif(crownLocal.y>0. && dot(crownLocal,crownLocal)<75.0) discard;');
        };
        m.customProgramCacheKey = () => 'expo-crown-cut';
      }
    }
    // --- end of copied block ---
    // warmGraphics from zones.js: upload maps a few per frame, then compile the room's programs.
    const maps = new Set([zone.light]);
    zone.view.traverse(node => {
      if (node.isMesh) for (const material of [node.material].flat())
        for (const key of ['map', 'normalMap', 'roughnessMap', 'metalnessMap', 'aoMap', 'emissiveMap']) if (material[key]) maps.add(material[key]);
    });
    const nextFrame = () => new Promise(r => document.hidden ? setTimeout(r, 20) : requestAnimationFrame(r));
    let started = performance.now(), n = 0, px = 0;
    for (const texture of maps) {
      renderer.initTexture(texture);
      px += (texture.image?.width || 0) * (texture.image?.height || 0);
      if (++n >= 8 || px >= 512 * 1024 || performance.now() - started > 2) { await nextFrame(); started = performance.now(); n = 0; px = 0; }
    }
    mark('textures uploaded');
    await compileRoom(zone.view, camera, scene);
    mark('programs compiled');
    scene.add(zone.view);
    for (const s of sources.values()) if (s.source) { const d = s.source.data; stats.decodedTextureBytes += d.width * d.height * 4 * 4 / 3; }
    for (const img of [zone.light.image]) stats.decodedTextureBytes += img.width * img.height * 4 * 4 / 3;
    stats.mapCount = maps.size;
    zone.stats = stats;
    zone.dispose = () => {
      zone.view.removeFromParent();
      zone.view.traverse(m => { if (m.isMesh) { m.geometry.dispose(); for (const mat of [m.material].flat()) mat.dispose(); } });
      zone.originalMaterials.forEach(m => m.dispose());
      for (const s of sources.values()) { s.source?.data?.close?.(); }
      zone.light.dispose(); zone.probe.dispose(); zone.environment.dispose();
      for (const img of zone.images) img.close?.();
      decoder.dispose();
    };
    return zone;
  } catch (error) { decoder.dispose(); throw error; }
}

/** A walkable spot near the middle of the room: cast down on the collision mesh over a grid in the room's bounds. */
export function standingSpot(def, collider) {
  const [x0, y0, z0, x1, y1, z1] = def.bounds;
  const cx = (x0 + x1) / 2, cz = (z0 + z1) / 2, ray = new THREE.Raycaster(), down = new THREE.Vector3(0, -1, 0);
  collider.updateMatrixWorld(true);
  let best = null, bestD = Infinity;
  for (let i = 0; i <= 16; i++) for (let j = 0; j <= 16; j++) {
    const x = x0 + (x1 - x0) * (.15 + .7 * i / 16), z = z0 + (z1 - z0) * (.15 + .7 * j / 16);
    ray.set(new THREE.Vector3(x, y1 - .2, z), down); ray.far = y1 - y0 + 1;
    const hit = ray.intersectObject(collider, true).find(h => h.face && h.face.normal.clone().transformDirection(h.object.matrixWorld).y > .8);
    if (!hit) continue;
    // Need head room: nothing within 2.2 m above the floor point.
    ray.set(hit.point.clone().add(new THREE.Vector3(0, .05, 0)), new THREE.Vector3(0, 1, 0)); ray.far = 2.2;
    if (ray.intersectObject(collider, true).length) continue;
    const d = Math.hypot(x - cx, z - cz);
    if (d < bestD) { bestD = d; best = hit.point.clone(); }
  }
  return best ? best.setY(best.y + 1.6) : new THREE.Vector3(cx, Math.max(y0, 0) + 1.6, cz);
}
