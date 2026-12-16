// One Expo room, loaded the way ui/expo/zones.js load() does it: the same GLTFLoader with the meshopt decoder
// (worker for big views, as room-decoder.js), the shared-texture handler with ImageBitmap decode, the baked
// lightmap on uv1, the six probe faces through PMREM, and the same material patches. What it leaves out on
// purpose: door hardware and door leaves, archive bays (fitArchiveBays), exhibits, narration, media panes.
// Keep the material block in step with zones.js when that file changes.
// The web pack (dev/expo-light, 2026-11-30) names KTX2 maps and a KTX2 light map: those go through the game's own
// texture decoder (texture-decoder.js), and the decoded figure counts the bytes handed to the GPU.
import * as THREE from 'three';
import {GLTFLoader} from 'three/addons/loaders/GLTFLoader.js';
import {MeshoptDecoder} from 'three/addons/libs/meshopt_decoder.module.js';
import {createRoomDecoder,createTextureDecoder,capsOf} from './game-parts.js';

const faces = ['px', 'nx', 'py', 'ny', 'pz', 'nz'];
const viewFile = def => def.file || def.id + '.glb';
const roomAsset = (def, suffix) => (suffix === '-light.webp' && def.lightFile) ? def.lightFile : (def.assetStem || def.id) + suffix;
const isKtx2 = name => /\.ktx2$/i.test(name);
const GPU_FORMATS = {
  ASTC_4x4: THREE.RGBA_ASTC_4x4_Format, BC7: THREE.RGBA_BPTC_Format, BC1: THREE.RGBA_S3TC_DXT1_Format, BC3: THREE.RGBA_S3TC_DXT5_Format,
  ETC2_RGB: THREE.RGB_ETC2_Format, ETC2_RGBA: THREE.RGBA_ETC2_EAC_Format, RGBA32: THREE.RGBAFormat,
};
/** ?gpu=apple|bc|rgba narrows the formats the bench admits, to look at each transcode on one machine. */
function benchCaps(renderer) {
  const caps = capsOf(renderer.extensions), want = new URLSearchParams(location.search).get('gpu');
  if (want === 'apple') return {astc: caps.astc, etc2: caps.etc2, bptc: false, s3tc: false};
  if (want === 'bc') return {astc: false, etc2: false, bptc: caps.bptc, s3tc: caps.s3tc};
  if (want === 'rgba') return {};
  return caps;
}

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
  return (json.images || []).map(i => i.uri).filter(u => /^textures\/[a-f0-9]+\.(webp|ktx2)$/.test(u || ''));
}

export async function loadRoom({def, base, renderer, scene, camera, compileRoom, lite = true, mark = () => {}, signal}) {
  const zonesURL = new URL('zones/', base).href;
  const stats = {files: 0, bytes: 0, textures: 0, texturePixels: 0, decodedTextureBytes: 0};
  const zone = {id: def.id, images: [], originalMaterials: new Set(), sources: new Map()};
  const sources = new Map();
  const anisotropy = Math.min(lite ? 4 : 8, renderer.capabilities.getMaxAnisotropy());
  const decoder = createRoomDecoder(MeshoptDecoder);
  let textures = null;
  const ktx2 = () => textures ||= createTextureDecoder({caps: benchCaps(renderer)});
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
  async function blocks(name) {
    const data = await (await request(name)).arrayBuffer(); count(data.byteLength);
    const r = await ktx2().decode(data);
    const t = new THREE.CompressedTexture(r.levels, r.width, r.height, GPU_FORMATS[r.format], THREE.UnsignedByteType);
    t.generateMipmaps = false; t.minFilter = r.levels.length > 1 ? THREE.LinearMipmapLinearFilter : THREE.LinearFilter; t.flipY = false;
    t.userData.gpuBytes = r.levels.reduce((n, l) => n + l.data.byteLength, 0); t.userData.format = r.format; t.needsUpdate = true;
    stats.texturePixels += r.width * r.height; (stats.formats ||= {})[r.format] = (stats.formats[r.format] || 0) + 1;
    return t;
  }
  const manager = new THREE.LoadingManager();
  manager.addHandler(/^textures\/[a-f0-9]+\.(webp|ktx2)$/, {
    load(uri, done, _progress, fail) {
      let entry = sources.get(uri);
      if (!entry) {
        const name = uri.slice(zonesURL.length);
        entry = {promise: isKtx2(name)
          ? blocks(name).then(t => { entry.base = t; entry.source = t.source; entry.bytes = t.userData.gpuBytes; stats.textures++; })
          : pixels(name).then(b => { entry.source = new THREE.Source(b); entry.bytes = b.width * b.height * 4 * 4 / 3; stats.textures++; })};
        sources.set(uri, entry);
      }
      entry.promise.then(() => {
        const t = entry.base ? entry.base.clone() : new THREE.Texture(); t.source = entry.source; t.userData.expoSharedSource = true; t.needsUpdate = true; done(t);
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
      (isKtx2(roomAsset(def, '-light.webp'))
        ? blocks(roomAsset(def, '-light.webp')).then(light => { zone.light = light; light.channel = 1; light.colorSpace = THREE.SRGBColorSpace; })
        : image(roomAsset(def, '-light.webp')).then(img => {
          const light = zone.light = new THREE.Texture(img);
          light.channel = 1; light.flipY = false; light.colorSpace = THREE.SRGBColorSpace;
          light.generateMipmaps = true; light.minFilter = THREE.LinearMipmapLinearFilter; light.needsUpdate = true;
        })),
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
    for (const s of sources.values()) if (s.source) stats.decodedTextureBytes += s.bytes;
    stats.decodedTextureBytes += zone.light.userData.gpuBytes || zone.light.image.width * zone.light.image.height * 4 * 4 / 3;
    stats.compressed = !!zone.light.userData.gpuBytes;
    stats.mapCount = maps.size;
    zone.stats = stats;
    zone.dispose = () => {
      zone.view.removeFromParent();
      zone.view.traverse(m => { if (m.isMesh) { m.geometry.dispose(); for (const mat of [m.material].flat()) mat.dispose(); } });
      zone.originalMaterials.forEach(m => m.dispose());
      for (const s of sources.values()) { s.source?.data?.close?.(); }
      zone.light.dispose(); zone.probe.dispose(); zone.environment.dispose();
      for (const img of zone.images) img.close?.();
      decoder.dispose(); textures?.dispose();
    };
    return zone;
  } catch (error) { decoder.dispose(); textures?.dispose(); throw error; }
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
