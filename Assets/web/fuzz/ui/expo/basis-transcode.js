/* ui/expo/basis-transcode.js - KTX2 (Basis Universal) maps of the WEB Expo pack, turned into GPU blocks (lane EXPO,
 * 2026-11-30). Shared by the worker (basis-worker.js) and the main-thread fallback (texture-decoder.js), so it imports
 * no Three and touches no page. The desktop pack has no KTX2 file and never loads this.
 *
 *   Which GPU format a map becomes is targetFor: an iPhone (ASTC + ETC2) takes UASTC maps as ASTC 4x4 (1 byte a pixel)
 *   and ETC1S colour maps as ETC2 (half a byte a pixel, one byte with alpha); a desktop browser takes BC7 / BC1 / BC3.
 *   dev/expo-light/pack-files.mjs gpuBytes mirrors these choices for the pack's memory table: change both together.
 *   With no compressed format at all a map is decoded to plain RGBA, so it still shows. */

/** Basis transcoder target ids (basis_universal transcoder_texture_format; three's KTX2Loader.TranscoderFormat). */
export const TF = Object.freeze({ ETC1: 0, ETC2: 1, BC1: 2, BC3: 3, BC7: 7, ASTC_4x4: 10, RGBA32: 13 });

/** The GPU format for one map. codec: 'uastc' | 'etc1s'. caps: { astc, etc2, bptc, s3tc } from the renderer.
 *  Answers { tf, format } where format is one of ASTC_4x4, BC7, BC1, BC3, ETC2_RGB, ETC2_RGBA, RGBA32. */
export function targetFor(codec, alpha, caps = {}) {
  const etc = () => (alpha ? { tf: TF.ETC2, format: 'ETC2_RGBA' } : { tf: TF.ETC1, format: 'ETC2_RGB' });
  const bc = () => (alpha ? { tf: TF.BC3, format: 'BC3' } : { tf: TF.BC1, format: 'BC1' });
  const order = codec === 'uastc'
    ? [['astc', () => ({ tf: TF.ASTC_4x4, format: 'ASTC_4x4' })], ['bptc', () => ({ tf: TF.BC7, format: 'BC7' })], ['etc2', etc], ['s3tc', bc]]
    : [['etc2', etc], ['s3tc', bc], ['bptc', () => ({ tf: TF.BC7, format: 'BC7' })], ['astc', () => ({ tf: TF.ASTC_4x4, format: 'ASTC_4x4' })]];
  for (const [cap, pick] of order) if (caps[cap]) return pick();
  return { tf: TF.RGBA32, format: 'RGBA32' };
}

let module = null;
/** The transcoder, once per realm. wasmUrl: where basis_transcoder.wasm lives; load: (url) => Promise<ArrayBuffer>. */
export function loadBasis({ wasmUrl = new URL('../../vendor/basis/basis_transcoder.wasm', import.meta.url),
  load = (url) => fetch(url).then((r) => { if (!r.ok) throw new Error('Basis transcoder HTTP ' + r.status); return r.arrayBuffer(); }) } = {}) {
  module ||= Promise.all([import('../../vendor/basis/basis_transcoder.module.js'), load(wasmUrl)])
    .then(([{ default: BASIS }, wasm]) => BASIS({ wasmBinary: new Uint8Array(wasm) }))
    .then((M) => { M.initializeBasis(); return M; });
  module.catch(() => { module = null; });
  return module;
}

/** One KTX2 file to GPU blocks: { width, height, format, codec, alpha, levels: [{ data, width, height }] }.
 *  M: the loaded transcoder. bytes: the whole .ktx2 file. Throws on a file it cannot read. */
export function transcodeKtx2(M, bytes, caps) {
  const file = new M.KTX2File(bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes));
  try {
    if (!file.isValid()) throw new Error('Invalid or unsupported KTX2 file');
    const width = file.getWidth(), height = file.getHeight(), levelCount = file.getLevels();
    if (!width || !height || !levelCount || file.getFaces() !== 1 || (file.getLayers() || 1) !== 1) throw new Error('KTX2 file is not a single 2D map');
    const codec = file.isUASTC() ? 'uastc' : 'etc1s', alpha = !!file.getHasAlpha();
    const { tf, format } = targetFor(codec, alpha, caps);
    if (!file.startTranscoding()) throw new Error('KTX2 transcoding did not start');
    const levels = [];
    for (let mip = 0; mip < levelCount; mip++) {
      const info = file.getImageLevelInfo(mip, 0, 0);
      const data = new Uint8Array(file.getImageTranscodedSizeInBytes(mip, 0, 0, tf));
      if (!file.transcodeImage(data, mip, 0, 0, tf, 0, -1, -1)) throw new Error('KTX2 level ' + mip + ' did not transcode');
      levels.push({ data, width: levelCount > 1 ? info.origWidth : info.width, height: levelCount > 1 ? info.origHeight : info.height });
    }
    return { width, height, format, codec, alpha, levels };
  } finally {
    file.close(); file.delete();
  }
}

/** GPU bytes of a transcoded map (what the memory figures count). */
export const levelBytes = (result) => result.levels.reduce((n, l) => n + l.data.byteLength, 0);
