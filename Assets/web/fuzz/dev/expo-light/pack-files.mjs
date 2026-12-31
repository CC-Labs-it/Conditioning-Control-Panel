/* dev/expo-light/pack-files.mjs - pure readers and writers for the web Expo pack builder (lane EXPO, 2026-11-30).
 *
 * GLB: the JSON chunk is read and rewritten, the BIN chunk is copied byte for byte (room geometry stays meshopt).
 * WebP / KTX2: only the header is read, for sizes. GPU sizes: what a room costs once its maps sit on a GPU, per target.
 * No file system here: callers hand bytes in, so tests need no pack. */

const GLB_MAGIC = 0x46546c67, JSON_CHUNK = 0x4e4f534a, BIN_CHUNK = 0x004e4942;

const view = (bytes) => new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);

/** { json, bin } from GLB bytes; bin is a subarray (or null). Throws on anything that is not a GLB 2. */
export function readGlb(bytes) {
  const v = view(bytes);
  if (bytes.byteLength < 20 || v.getUint32(0, true) !== GLB_MAGIC || v.getUint32(4, true) !== 2) throw new Error('not a GLB 2 file');
  const jsonLength = v.getUint32(12, true);
  if (v.getUint32(16, true) !== JSON_CHUNK) throw new Error('GLB without a JSON chunk first');
  const json = JSON.parse(new TextDecoder().decode(bytes.subarray(20, 20 + jsonLength)));
  let bin = null, at = 20 + jsonLength;
  if (at + 8 <= bytes.byteLength) {
    const length = v.getUint32(at, true);
    if (v.getUint32(at + 4, true) === BIN_CHUNK) bin = bytes.subarray(at + 8, at + 8 + length);
  }
  return { json, bin };
}

/** GLB bytes from a JSON object and an optional BIN chunk (both padded to 4 bytes as the spec asks). */
export function writeGlb(json, bin = null) {
  const text = new TextEncoder().encode(JSON.stringify(json));
  const jsonPad = (4 - (text.length % 4)) % 4;
  const binLength = bin ? bin.byteLength + ((4 - (bin.byteLength % 4)) % 4) : 0;
  const total = 12 + 8 + text.length + jsonPad + (bin ? 8 + binLength : 0);
  const out = new Uint8Array(total), v = view(out);
  v.setUint32(0, GLB_MAGIC, true); v.setUint32(4, 2, true); v.setUint32(8, total, true);
  v.setUint32(12, text.length + jsonPad, true); v.setUint32(16, JSON_CHUNK, true);
  out.set(text, 20); out.fill(0x20, 20 + text.length, 20 + text.length + jsonPad);
  if (bin) {
    const at = 20 + text.length + jsonPad;
    v.setUint32(at, binLength, true); v.setUint32(at + 4, BIN_CHUNK, true);
    out.set(bin, at + 8);
  }
  return out;
}

/** The image a glTF texture shows: its WebP or KTX2 extension source first, then the plain source. */
export function textureSource(texture) {
  const ext = texture?.extensions || {};
  return ext.EXT_texture_webp?.source ?? ext.KHR_texture_basisu?.source ?? texture?.source;
}

const ROLE_SLOTS = [
  ['normal', (m) => m.normalTexture],
  ['occlusion', (m) => m.occlusionTexture],
  ['emissive', (m) => m.emissiveTexture],
  ['color', (m) => m.pbrMetallicRoughness?.baseColorTexture],
  ['orm', (m) => m.pbrMetallicRoughness?.metallicRoughnessTexture],
  ['clearcoat', (m) => m.extensions?.KHR_materials_clearcoat?.clearcoatTexture],
  ['clearcoatRoughness', (m) => m.extensions?.KHR_materials_clearcoat?.clearcoatRoughnessTexture],
  ['clearcoatNormal', (m) => m.extensions?.KHR_materials_clearcoat?.clearcoatNormalTexture],
];

/** Every external image a model names: [{ uri, roles: Set, alpha }]. alpha: a material that blends or masks shows it. */
export function modelImages(json) {
  const byImage = new Map();
  const note = (texIndex, role, alpha) => {
    const tex = json.textures?.[texIndex];
    const image = json.images?.[textureSource(tex)];
    if (!image?.uri || image.uri.startsWith('data:')) return;
    const e = byImage.get(image.uri) || { uri: image.uri, roles: new Set(), alpha: false };
    e.roles.add(role); if (alpha) e.alpha = true;
    byImage.set(image.uri, e);
  };
  for (const m of json.materials || []) {
    const blends = m.alphaMode === 'BLEND' || m.alphaMode === 'MASK';
    for (const [role, pick] of ROLE_SLOTS) {
      const slot = pick(m);
      if (slot && Number.isInteger(slot.index)) note(slot.index, role, blends && role === 'color');
    }
  }
  /* An image no material slot names still ships: keep it, as colour. */
  for (const image of json.images || []) {
    if (image.uri && !image.uri.startsWith('data:') && !byImage.has(image.uri)) byImage.set(image.uri, { uri: image.uri, roles: new Set(['color']), alpha: false });
  }
  return [...byImage.values()];
}

/** The light pack's model: every external WebP image becomes its KTX2 twin (rename(uri) answers the new uri, or null
 *  to keep the image as it is), textures lose EXT_texture_webp for a plain source, and the extension lists follow. */
export function retargetImages(json, rename) {
  const out = structuredClone(json);
  const renamed = new Set();
  (out.images || []).forEach((image, i) => {
    const next = image.uri ? rename(image.uri) : null;
    if (!next) return;
    image.uri = next; image.mimeType = 'image/ktx2'; renamed.add(i);
  });
  for (const tex of out.textures || []) {
    const webp = tex.extensions?.EXT_texture_webp;
    if (!webp || !renamed.has(webp.source)) continue;
    tex.source = webp.source;
    delete tex.extensions.EXT_texture_webp;
    if (!Object.keys(tex.extensions).length) delete tex.extensions;
  }
  const stillWebp = (out.textures || []).some((t) => t.extensions?.EXT_texture_webp);
  for (const key of ['extensionsUsed', 'extensionsRequired']) {
    if (!out[key]) continue;
    out[key] = out[key].filter((name) => name !== 'EXT_texture_webp' || stillWebp);
    if (!out[key].length) delete out[key];
  }
  return out;
}

/** { width, height, alpha } from the first bytes of a WebP file (VP8, VP8L or VP8X). */
export function webpSize(bytes) {
  const v = view(bytes), tag = (at) => String.fromCharCode(...bytes.subarray(at, at + 4));
  if (tag(0) !== 'RIFF' || tag(8) !== 'WEBP') throw new Error('not a WebP file');
  const kind = tag(12);
  if (kind === 'VP8 ') return { width: v.getUint16(26, true) & 0x3fff, height: v.getUint16(28, true) & 0x3fff, alpha: false };
  if (kind === 'VP8L') {
    const b = v.getUint32(21, true);
    return { width: (b & 0x3fff) + 1, height: ((b >>> 14) & 0x3fff) + 1, alpha: !!((b >>> 28) & 1) };
  }
  if (kind === 'VP8X') {
    const w = 1 + (bytes[24] | (bytes[25] << 8) | (bytes[26] << 16)), h = 1 + (bytes[27] | (bytes[28] << 8) | (bytes[29] << 16));
    return { width: w, height: h, alpha: !!(bytes[20] & 0x10) };
  }
  throw new Error('unknown WebP chunk ' + kind);
}

/** { width, height, levels, codec: 'etc1s'|'uastc'|'raw', alpha } from a KTX2 header and its data format descriptor. */
export function ktx2Info(bytes) {
  const id = [0xab, 0x4b, 0x54, 0x58, 0x20, 0x32, 0x30, 0xbb, 0x0d, 0x0a, 0x1a, 0x0a];
  if (id.some((b, i) => bytes[i] !== b)) throw new Error('not a KTX2 file');
  const v = view(bytes);
  const vkFormat = v.getUint32(12, true), width = v.getUint32(20, true), height = v.getUint32(24, true);
  const levels = Math.max(1, v.getUint32(40, true)), superScheme = v.getUint32(44, true);
  const dfdOffset = v.getUint32(48, true);
  const model = bytes[dfdOffset + 12], samples = (v.getUint16(dfdOffset + 10, true) - 24) / 16;
  let codec = 'raw', alpha = false;
  if (vkFormat === 0 && model === 163) { codec = 'etc1s'; alpha = samples > 1; }
  else if (vkFormat === 0 && model === 166) {
    codec = 'uastc';
    /* UASTC: one sample, its channel id says RGB (0) or RGBA (3). */
    alpha = (bytes[dfdOffset + 24 + 3] & 0x0f) === 3;
  }
  return { width, height, levels, codec, alpha, superScheme };
}

/** Bytes of one mip chain on a GPU, for a block format of `block` bytes per 4x4 (or 4 bytes a pixel when block is 0). */
export function chainBytes(width, height, block, levels = Infinity) {
  let total = 0, w = width, h = height, n = 0;
  while (n < levels) {
    total += block ? Math.ceil(w / 4) * Math.ceil(h / 4) * block : w * h * 4;
    n++;
    if (w === 1 && h === 1) break;
    w = Math.max(1, w >> 1); h = Math.max(1, h >> 1);
  }
  return total;
}

/** GPU bytes of one map on a target. target: 'apple' (ASTC + ETC2, an iPhone), 'bc' (a desktop browser), 'rgba'
 *  (the WebP path today). The choices mirror ui/expo/basis-transcode.js targetFor. */
export function gpuBytes({ width, height, codec, alpha, levels }, target = 'apple') {
  if (codec === 'webp' || target === 'rgba') return chainBytes(width, height, 0, levels ?? Infinity);
  if (target === 'apple') {
    if (codec === 'uastc') return chainBytes(width, height, 16, levels);    // ASTC 4x4
    return chainBytes(width, height, alpha ? 16 : 8, levels);                // ETC2 RGBA or ETC2 RGB
  }
  if (target === 'bc') return chainBytes(width, height, codec === 'uastc' || alpha ? 16 : 8, levels);   // BC7 / BC3 or BC1
  throw new Error('unknown target ' + target);
}

/** The size a map is encoded at: the longer side at most `cap`, both sides a multiple of 4 and at least 4. */
export function fitSize(width, height, cap) {
  const k = Math.min(1, cap / Math.max(width, height));
  const four = (n) => Math.max(4, Math.round((n * k) / 4) * 4);
  return { width: four(width), height: four(height) };
}
