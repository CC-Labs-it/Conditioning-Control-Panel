/* dev/expo-light/encode-worker.mjs - one map at a time for build.mjs: decode the source picture, fit it under its cap
 * (both sides a multiple of 4, as Basis wants), encode KTX2 with its own mip chain, then read it back through the
 * game's own transcoder and measure how far it moved (PSNR, RGB). Runs in a worker thread; sharp is held to one
 * thread here so the pool size is the whole CPU budget. */
import { parentPort, workerData } from 'node:worker_threads';
import { readFile, writeFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { transcodeKtx2 } from '../../ui/expo/basis-transcode.js';
import { fitSize } from './pack-files.mjs';

const require = createRequire(join(workerData.tools, 'package.json'));
const sharp = require('sharp');
sharp.concurrency(1);
const { encodeToKTX2 } = await import(pathToFileURL(join(workerData.tools, 'node_modules', 'ktx2-encoder', 'dist', 'node', 'index.js')).href);
const { default: BASIS } = await import('../../vendor/basis/basis_transcoder.module.js');
const basis = await BASIS({ wasmBinary: await readFile(new URL('../../vendor/basis/basis_transcoder.wasm', import.meta.url)) });
basis.initializeBasis();

function psnr(a, b, channels) {
  let sum = 0, n = 0;
  for (let i = 0; i < a.length; i += 4) for (const c of channels) { const d = a[i + c] - b[i + c]; sum += d * d; n++; }
  const mse = sum / Math.max(1, n);
  return mse === 0 ? 99 : 10 * Math.log10((255 * 255) / mse);
}

const OPTIONS = {
  /* ETC1S: small on the wire, half a byte a pixel on an iPhone (ETC2 RGB). Colour and light are sRGB, data is not. */
  etc1s: (job) => ({ isUASTC: false, qualityLevel: job.quality ?? 192, compressionLevel: 2, isPerceptual: job.srgb !== false, isSetKTX2SRGBTransferFunc: job.srgb !== false }),
  /* Normal maps: UASTC (ASTC 4x4 on an iPhone), Basis's normal-map tuning, RDO then Zstandard. */
  uastc: (job) => ({ isUASTC: true, uastcLDRQualityLevel: 2, needSupercompression: true, enableRDO: true, rdoQualityLevel: job.rdo ?? 1,
    isNormalMap: !!job.normal, isPerceptual: !!job.srgb, isSetKTX2SRGBTransferFunc: !!job.srgb }),
};

parentPort.on('message', async (job) => {
  try {
    const source = await readFile(job.src);
    const meta = await sharp(source).metadata();
    const size = fitSize(meta.width, meta.height, job.cap);
    const { data } = await sharp(source).ensureAlpha().resize({ width: size.width, height: size.height, fit: 'fill', kernel: 'lanczos3' })
      .raw().toBuffer({ resolveWithObject: true });
    const raw = new Uint8Array(data.buffer, data.byteOffset, data.byteLength);
    const out = await encodeToKTX2(raw, { ...OPTIONS[job.codec](job), generateMipmap: true, isKTX2File: true,
      imageDecoder: async () => ({ width: size.width, height: size.height, data: raw }) });
    await writeFile(job.out, out);
    /* Read it back the way the game does, to plain RGBA, and compare with what went in. */
    const back = transcodeKtx2(basis, out, {});
    if (back.levels[0].width !== size.width || back.levels[0].height !== size.height) throw new Error('KTX2 came back at another size');
    const alpha = meta.hasAlpha && job.alpha;
    parentPort.postMessage({ id: job.id, ok: true, width: size.width, height: size.height, from: [meta.width, meta.height], bytes: out.byteLength,
      levels: back.levels.length, psnr: +psnr(raw, back.levels[0].data, alpha ? [0, 1, 2, 3] : [0, 1, 2]).toFixed(2) });
  } catch (error) {
    parentPort.postMessage({ id: job.id, ok: false, error: String(error?.stack || error) });
  }
});
parentPort.postMessage({ ready: true });
