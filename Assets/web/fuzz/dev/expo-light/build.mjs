/* dev/expo-light/build.mjs - the WEB Expo pack, built from the desktop pack (lane EXPO, 2026-11-30; contract C1 in
 * handoff-1130/tc-phone-beta/BRIEF.md, layout and numbers in handoff-1130/tc-phone-beta/expo/NOTES.md).
 *
 *   node dev/expo-light/build.mjs --src C:/tc-stage/expo-pack-2037.5.5 --out C:/tc-stage/expo-web-2037.5.5
 *        [--tools C:/tc-stage/expo-light-tools] [--workers 4] [--cap 1024] [--light-cap 2048] [--version <v>] [--report-only]
 *
 * What changes against the desktop pack, and nothing else:
 *   - every room map zones/textures/<hash>.webp becomes zones/textures/<hash>.ktx2 (Basis Universal: ETC1S for colour
 *     and occlusion/roughness/metal, UASTC for normal maps), its longer side at most --cap, with a mip chain;
 *   - every room lightmap becomes <stem>-light.ktx2 (ETC1S, at most --light-cap), named by zones.json lightFile;
 *   - the room GLBs keep their geometry byte for byte; only their JSON names the KTX2 maps (no EXT_texture_webp);
 *   - the atrium's gzip twin is rebuilt from the rewritten GLB;
 *   - manifest.json at the root lists every file with its size and sha256, the source pack and the memory table.
 * Everything else (collision, probes, audio, narration, dome, props) is copied unchanged.
 *
 * Encoders are NOT in the repo: --tools is a folder with ktx2-encoder 0.6.0 and sharp 0.34.5 installed
 * (package.json in NOTES.md; `npm install` there). Encoded maps are cached in <tools>/cache by source sha + settings,
 * so a rebuild only encodes what changed. No file of the pack may pass 25 MiB (Cloudflare Pages). */
import { Worker } from 'node:worker_threads';
import { createHash } from 'node:crypto';
import { gzipSync } from 'node:zlib';
import { mkdir, readFile, writeFile, readdir, copyFile, stat, rm } from 'node:fs/promises';
import { existsSync } from 'node:fs';
import { join, dirname, relative, sep } from 'node:path';
import { fileURLToPath } from 'node:url';
import { readGlb, writeGlb, modelImages, retargetImages, webpSize, ktx2Info, gpuBytes, chainBytes } from './pack-files.mjs';
import { memoryTable } from './memory.mjs';

const args = Object.fromEntries(process.argv.slice(2).reduce((acc, a, i, all) => {
  if (a.startsWith('--')) acc.push([a.slice(2), all[i + 1] && !all[i + 1].startsWith('--') ? all[i + 1] : true]);
  return acc;
}, []));
const SRC = args.src || 'C:/tc-stage/expo-pack-2037.5.5';
const OUT = args.out;
const TOOLS = args.tools || 'C:/tc-stage/expo-light-tools';
const WORKERS = Math.max(1, Math.min(8, Number(args.workers) || 4));
const CAP = Number(args.cap) || 1024;
const LIGHT_CAP = Number(args['light-cap']) || 2048;
const PAGES_LIMIT = 25 * 1024 * 1024;
const ENCODER = 'ktx2-encoder 0.6.0 + sharp 0.34.5 (lanczos3)';
if (!OUT) { console.error('usage: node dev/expo-light/build.mjs --src <desktop pack folder> --out <new folder> [--tools <dir>] [--workers 4]'); process.exit(2); }
if (!existsSync(join(TOOLS, 'node_modules', 'ktx2-encoder')) || !existsSync(join(TOOLS, 'node_modules', 'sharp'))) {
  console.error(`encoders missing in ${TOOLS}: npm install ktx2-encoder@0.6.0 sharp@0.34.5 there (see expo/NOTES.md)`); process.exit(2);
}

const sha = (bytes) => createHash('sha256').update(bytes).digest('hex');
const posix = (p) => p.split(sep).join('/');
async function files(dir) {
  const out = [];
  for (const e of await readdir(dir, { recursive: true, withFileTypes: true })) if (e.isFile()) out.push(posix(relative(dir, join(e.parentPath, e.name))));
  return out.sort();
}

/* ---- 1. What the desktop pack holds ---- */
const plan = JSON.parse(await readFile(join(SRC, 'zones', 'zones.json'), 'utf8'));
const lightName = (def) => def.lightFile || (def.assetStem || def.id) + '-light.webp';
const maps = new Map();   // uri -> { roles:Set, alpha, rooms:Set, size }
const roomMaps = {};
for (const def of plan.zones) {
  const { json } = readGlb(await readFile(join(SRC, 'zones', def.file)));
  roomMaps[def.id] = [];
  for (const img of modelImages(json)) {
    if (!/^textures\/[a-f0-9]+\.webp$/.test(img.uri)) throw new Error(`${def.file}: unexpected image ${img.uri}`);
    const e = maps.get(img.uri) || { roles: new Set(), alpha: false, rooms: new Set() };
    img.roles.forEach((r) => e.roles.add(r)); e.alpha ||= img.alpha; e.rooms.add(def.id);
    maps.set(img.uri, e); roomMaps[def.id].push(img.uri);
  }
}
for (const [uri, e] of maps) e.size = webpSize(await readFile(join(SRC, 'zones', uri)));

/** How one map is encoded (measured 2026-11-30, NOTES.md "Encoding"): colour is ETC1S at quality 192 (sRGB);
 *  occlusion / roughness / metal is ETC1S at 255, linear (as close to the WebP as UASTC, at a third of the bytes);
 *  a normal map is UASTC with Basis's normal-map tuning, since ETC1S bends normals. */
function settingsFor(e) {
  const roles = [...e.roles];
  if (roles.some((r) => /normal/i.test(r))) return { codec: 'uastc', cap: CAP, normal: true, srgb: false, rdo: 0.5, alpha: false };
  if (roles.some((r) => r !== 'color' && r !== 'emissive')) return { codec: 'etc1s', cap: CAP, srgb: false, alpha: false, quality: 255 };
  return { codec: 'etc1s', cap: CAP, srgb: true, alpha: e.size.alpha && e.alpha, quality: 192 };
}

/* ---- 2. Encode (cached) ---- */
const cacheDir = join(TOOLS, 'cache');
await mkdir(cacheDir, { recursive: true });
const jobs = [];
for (const [uri, e] of maps) jobs.push({ src: join(SRC, 'zones', uri), name: uri.replace(/\.webp$/, '.ktx2'), ...settingsFor(e), uri });
for (const def of plan.zones) {
  const name = lightName(def);
  /* Light maps: ETC1S at 255 (sRGB), full size up to --light-cap: a 2048 one is 0.8 MB against 3.7 MB as UASTC. */
  jobs.push({ src: join(SRC, 'zones', name), name: name.replace(/\.webp$/, '.ktx2'), codec: 'etc1s', cap: LIGHT_CAP, srgb: true, quality: 255, alpha: false, light: def.id });
}
const results = new Map();
if (!args['report-only']) {
  for (const job of jobs) {
    const key = sha(Buffer.concat([await readFile(job.src), Buffer.from(JSON.stringify([ENCODER, job.codec, job.cap, job.normal, job.srgb, job.rdo, job.quality, job.alpha]))]));
    job.cache = join(cacheDir, key + '.ktx2'); job.meta = join(cacheDir, key + '.json');
  }
  const todo = jobs.filter((j) => !existsSync(j.cache) || !existsSync(j.meta));
  for (const j of jobs) if (!todo.includes(j)) results.set(j.name, JSON.parse(await readFile(j.meta, 'utf8')));
  console.log(`maps: ${jobs.length} (${jobs.length - todo.length} cached, ${todo.length} to encode on ${WORKERS} workers)`);
  const started = Date.now();
  await new Promise((resolve, reject) => {
    if (!todo.length) { resolve(); return; }
    let next = 0, done = 0, failed = null;
    const pool = [];
    for (let w = 0; w < Math.min(WORKERS, todo.length); w++) {
      const worker = new Worker(new URL('./encode-worker.mjs', import.meta.url), { workerData: { tools: TOOLS }, stdout: true, stderr: true });
      worker.stdout.resume(); worker.stderr.resume();   // the Basis encoder prints a line per slice
      const feed = () => {
        if (failed || next >= todo.length) { worker.terminate(); return; }
        const job = todo[next++];
        worker.postMessage({ id: next - 1, src: job.src, out: job.cache, codec: job.codec, cap: job.cap, normal: job.normal, srgb: job.srgb, rdo: job.rdo, quality: job.quality, alpha: job.alpha });
      };
      worker.on('message', async (m) => {
        if (m.ready) { feed(); return; }
        const job = todo[m.id];
        if (!m.ok) { failed = new Error(`${job.name}: ${m.error}`); reject(failed); worker.terminate(); return; }
        const meta = { width: m.width, height: m.height, from: m.from, bytes: m.bytes, levels: m.levels, psnr: m.psnr, codec: job.codec };
        await writeFile(job.meta, JSON.stringify(meta));
        results.set(job.name, meta);
        if (++done % 20 === 0 || done === todo.length) console.log(`  ${done}/${todo.length} encoded, ${Math.round((Date.now() - started) / 1000)} s`);
        if (done === todo.length) { for (const w of pool) w.terminate(); resolve(); } else feed();   // the last busy worker never asks again: stop them all or node never exits
      });
      worker.on('error', (e) => { failed = e; for (const w of pool) w.terminate(); reject(e); });
      pool.push(worker);
    }
  });
}

/* ---- 3. Write the pack ---- */
if (!args['report-only']) {
  if (existsSync(OUT)) await rm(OUT, { recursive: true, force: true });
  await mkdir(join(OUT, 'zones', 'textures'), { recursive: true });
  const replaced = new Set([...maps.keys()].map((u) => 'zones/' + u));
  for (const def of plan.zones) { replaced.add('zones/' + lightName(def)); replaced.add('zones/' + def.file); if (def.arrivalGzip) replaced.add('zones/' + def.arrivalGzip); }
  replaced.add('zones/zones.json');
  for (const f of await files(SRC)) {
    if (replaced.has(f)) continue;
    await mkdir(dirname(join(OUT, f)), { recursive: true });
    await copyFile(join(SRC, f), join(OUT, f));
  }
  for (const job of jobs) await copyFile(job.cache, join(OUT, 'zones', job.name));
  const rename = (uri) => (maps.has(uri) ? uri.replace(/\.webp$/, '.ktx2') : null);
  const zones = structuredClone(plan);
  for (const def of zones.zones) {
    const { json, bin } = readGlb(await readFile(join(SRC, 'zones', def.file)));
    const glb = writeGlb(retargetImages(json, rename), bin);
    await writeFile(join(OUT, 'zones', def.file), glb);
    if (def.arrivalGzip) await writeFile(join(OUT, 'zones', def.arrivalGzip), gzipSync(glb, { level: 9 }));
    def.lightFile = lightName(def).replace(/\.webp$/, '.ktx2');
  }
  zones.pack = { web: true, textures: 'ktx2' };
  await writeFile(join(OUT, 'zones', 'zones.json'), JSON.stringify(zones));
}

/* ---- 4. Check and measure ---- */
const outFiles = await files(OUT);
const listed = [];
let total = 0;
for (const f of outFiles) {
  if (f === 'manifest.json') continue;
  const bytes = await readFile(join(OUT, f));
  if (bytes.byteLength > PAGES_LIMIT) throw new Error(`${f} is ${bytes.byteLength} bytes, over the 25 MiB a Pages file may be`);
  listed.push({ path: f, bytes: bytes.byteLength, sha256: sha(bytes) });
  total += bytes.byteLength;
}
const have = new Set(outFiles);
const zonesOut = JSON.parse(await readFile(join(OUT, 'zones', 'zones.json'), 'utf8'));
const after = { maps: {}, lights: {}, rooms: {} }, before = { maps: {}, lights: {}, rooms: {} };
for (const def of zonesOut.zones) {
  const { json } = readGlb(await readFile(join(OUT, 'zones', def.file)));
  if (JSON.stringify(json).includes('EXT_texture_webp')) throw new Error(`${def.file} still names a WebP map`);
  const uris = modelImages(json).map((i) => i.uri);
  for (const need of [def.file, def.collision, def.lightFile, ...uris, ...['px', 'nx', 'py', 'ny', 'pz', 'nz'].map((s) => (def.assetStem || def.id) + '-probe-' + s + '.webp')]) {
    if (!have.has('zones/' + need)) throw new Error(`${def.id}: missing zones/${need}`);
  }
  after.rooms[def.id] = uris; before.rooms[def.id] = roomMaps[def.id];
  for (const u of uris) after.maps[u] ??= ktx2Info(await readFile(join(OUT, 'zones', u)));
  after.lights[def.id] = ktx2Info(await readFile(join(OUT, 'zones', def.lightFile)));
  const srcDef = plan.zones.find((z) => z.id === def.id);
  before.lights[def.id] = { ...webpSize(await readFile(join(SRC, 'zones', lightName(srcDef)))), codec: 'webp' };
}
for (const u of maps.keys()) before.maps[u] = { ...maps.get(u).size, codec: 'webp' };
const roomBytes = {};
for (const def of zonesOut.zones) {
  const own = new Set([def.file, def.collision, def.lightFile, ...after.rooms[def.id], ...['px', 'nx', 'py', 'ny', 'pz', 'nz'].map((s) => (def.assetStem || def.id) + '-probe-' + s + '.webp')].map((n) => 'zones/' + n));
  roomBytes[def.id] = listed.filter((f) => own.has(f.path)).reduce((n, f) => n + f.bytes, 0);
}
const memory = memoryTable({ zones: zonesOut.zones, before, after });
const psnrs = [...results.entries()].map(([name, r]) => ({ name, ...r }));
const worstPsnr = psnrs.sort((a, b) => a.psnr - b.psnr).slice(0, 8);

const manifest = {
  format: 'tc-expo-web/1',
  version: args.version || '2037.5.5-web.1',
  source: { folder: posix(SRC), files: (await files(SRC)).length },
  built: new Date().toISOString(),
  tool: { script: 'fuzz/dev/expo-light/build.mjs', encoder: ENCODER, cap: CAP, lightCap: LIGHT_CAP,
    rules: 'colour ETC1S q192 sRGB; occlusion/roughness/metal ETC1S q255 linear; light ETC1S q255 sRGB; normal UASTC level 2 + RDO 0.5 + zstd; mips by Basis; every side a multiple of 4' },
  bytes: total,
  mb: Math.ceil(total / 1e6),
  rooms: Object.fromEntries(zonesOut.zones.map((d) => [d.id, { bytes: roomBytes[d.id], ...memory.rooms[d.id] }])),
  memory: memory.summary,
  files: listed,
};
await writeFile(join(OUT, 'manifest.json'), JSON.stringify(manifest, null, 1));
await writeFile(join(OUT, '..', posix(OUT).split('/').pop() + '.report.json'), JSON.stringify({ memory, worstPsnr, psnr: psnrs }, null, 1));

/* ---- 5. Say it ---- */
const mb = (n) => (n / 1e6).toFixed(1);
console.log(`\npack ${posix(OUT)}: ${listed.length + 1} files, ${mb(total)} MB (largest ${mb(Math.max(...listed.map((f) => f.bytes)))} MB)`);
console.log('room        download MB   GPU MB iPhone (was RGBA)   GPU+CPU MB (was)');
for (const def of zonesOut.zones) {
  const r = memory.rooms[def.id];
  console.log(`${def.id.padEnd(12)}${mb(roomBytes[def.id]).padStart(8)}   ${String(r.appleMB).padStart(8)} (${r.rgbaMB})   ${String(r.appleWithCpuMB).padStart(8)} (${r.rgbaWithCpuMB})`);
}
console.log(memory.summary.lines.join('\n'));
console.log('lowest PSNR:', worstPsnr.map((p) => `${p.name} ${p.psnr} dB`).join(', '));
