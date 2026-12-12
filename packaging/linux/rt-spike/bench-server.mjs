// rt-linux-spike/bench-server.mjs - zero-dependency server for the Racing Thoughts spike (Node 22+).
// Run: node bench-server.mjs --root <glassroad dir> --out <results dir> [--port 8791] [--media-dir <dir>]
// Serves the glassroad tree at / and ../arcademy, ../shared, ../vendor at /arcademy/, /shared/, /vendor/ (as dev/serve.mjs does), injects spike.js first into
// index.html, exposes /__spike/media and /__spike/media-files/<rel> (with HTTP Range) when SPIKE_MEDIA_DIR /
// --media-dir is configured, and takes the probe's records: POST /__spike/result writes <out>/runs/<run>.json with
// the engine's memory (PSS of every process under the pid in <out>/current.pid, sampled at each /__spike/mark; Linux /proc only).
// GET /__spike/hashes = the onlineCourseHash Node builds for the five courses (what the room's cards carry).
import { createServer } from 'node:http';
import { readFile, writeFile, mkdir, stat, realpath } from 'node:fs/promises';
import { createReadStream, readFileSync, readdirSync, existsSync, realpathSync, statSync } from 'node:fs';
import { extname, join, normalize, resolve, sep } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

const KIT_DEFAULT = fileURLToPath(new URL('.', import.meta.url));
export const TYPES = {
  '.html': 'text/html; charset=utf-8', '.js': 'text/javascript; charset=utf-8', '.mjs': 'text/javascript; charset=utf-8',
  '.css': 'text/css; charset=utf-8', '.json': 'application/json; charset=utf-8', '.png': 'image/png', '.jpg': 'image/jpeg',
  '.jpeg': 'image/jpeg', '.webp': 'image/webp', '.svg': 'image/svg+xml', '.glb': 'model/gltf-binary', '.bin': 'application/octet-stream',
  '.ktx2': 'image/ktx2', '.mp3': 'audio/mpeg', '.ogg': 'audio/ogg', '.wav': 'audio/wav', '.mp4': 'video/mp4', '.webm': 'video/webm',
  '.mov': 'video/quicktime', '.m4v': 'video/mp4',
  '.woff2': 'font/woff2', '.woff': 'font/woff', '.ttf': 'font/ttf', '.wasm': 'application/wasm', '.gif': 'image/gif',
};
export const IMAGE_EXTS = new Set(['gif', 'jpg', 'jpeg', 'png', 'webp']);
export const VIDEO_EXTS = new Set(['mp4', 'webm', 'mov', 'm4v']);

function readdirSyncSafe(d, opts) { try { return readdirSync(d, opts); } catch (e) { return []; } }

/** Recursively enumerate non-hidden (!seg.startsWith('.')) image and video files under mediaDir. */
export function scanMediaDir(mediaDir) {
  const dir = typeof mediaDir === 'string' ? mediaDir.trim() : '';
  if (!dir || !existsSync(dir)) return { dir, total: 0, countsByExt: {}, rows: [] };
  let rootReal;
  try {
    rootReal = realpathSync(dir);
    if (!statSync(rootReal).isDirectory()) return { dir, total: 0, countsByExt: {}, rows: [] };
  } catch (e) {
    return { dir, total: 0, countsByExt: {}, rows: [] };
  }

  const countsByExt = {};
  const rows = [];
  const visitedDirs = new Set([rootReal]);

  function walk(absDir, relParts) {
    const entries = readdirSyncSafe(absDir, { withFileTypes: true })
      .slice()
      .sort((a, b) => (a.name < b.name ? -1 : a.name > b.name ? 1 : 0));
    for (const entry of entries) {
      if (!entry.name || entry.name.startsWith('.')) continue;
      const full = join(absDir, entry.name);
      let real;
      let st;
      try {
        real = realpathSync(full);
        if (real !== rootReal && !real.startsWith(rootReal + sep)) continue;
        st = statSync(real);
      } catch (e) {
        continue;
      }
      const nextRel = [...relParts, entry.name];
      if (st.isDirectory()) {
        if (visitedDirs.has(real)) continue;
        visitedDirs.add(real);
        walk(real, nextRel);
      } else if (st.isFile()) {
        const ext = extname(entry.name).toLowerCase().replace(/^\./, '');
        const kind = IMAGE_EXTS.has(ext) ? 'image' : VIDEO_EXTS.has(ext) ? 'video' : '';
        if (!kind) continue;
        countsByExt[ext] = (countsByExt[ext] || 0) + 1;
        const rel = nextRel.join('/');
        const url = '/__spike/media-files/' + nextRel.map(encodeURIComponent).join('/');
        rows.push({ url, kind, ext, rel });
      }
    }
  }

  walk(rootReal, []);
  return { dir, total: rows.length, countsByExt, rows };
}

/** Parse a single HTTP byte Range header against total file size. */
export function parseRangeHeader(header, size) {
  if (!header) return null;
  const m = /^bytes=(\d*)-(\d*)$/i.exec(String(header).trim());
  if (!m || size <= 0) return { invalid: true };
  const rawStart = m[1], rawEnd = m[2];
  if (rawStart === '' && rawEnd === '') return { invalid: true };
  let start, end;
  if (rawStart === '') {
    const suffix = Number(rawEnd);
    if (!Number.isFinite(suffix) || suffix <= 0) return { invalid: true };
    start = Math.max(0, size - suffix);
    end = size - 1;
  } else {
    start = Number(rawStart);
    end = rawEnd === '' ? size - 1 : Number(rawEnd);
  }
  if (!Number.isInteger(start) || !Number.isInteger(end) || start < 0 || start >= size || end < start) {
    return { invalid: true };
  }
  return { start, end: Math.min(end, size - 1) };
}

/** PSS (MB) of the process tree under the engine pid run.sh wrote; null off Linux or with no pid. */
function sampleMemory(outDir) {
  if (process.platform !== 'linux') return null;
  let root;
  try { root = Number(readFileSync(join(outDir, 'current.pid'), 'utf8').trim()); } catch (e) { return null; }
  if (!root) return null;
  const kids = new Map();
  for (const d of readdirSyncSafe('/proc')) {
    if (!/^\d+$/.test(d)) continue;
    try {
      const statLine = readFileSync('/proc/' + d + '/stat', 'utf8');
      const ppid = Number(statLine.slice(statLine.lastIndexOf(')') + 2).split(' ')[1]);
      if (!kids.has(ppid)) kids.set(ppid, []);
      kids.get(ppid).push(Number(d));
    } catch (e) { /* gone */ }
  }
  const tree = [], todo = [root];
  while (todo.length) { const p = todo.pop(); tree.push(p); for (const k of kids.get(p) || []) todo.push(k); }
  let kb = 0; const procs = [];
  for (const p of tree) {
    try {
      const roll = readFileSync('/proc/' + p + '/smaps_rollup', 'utf8');
      const m = /^Pss:\s+(\d+)/m.exec(roll);
      const name = readFileSync('/proc/' + p + '/comm', 'utf8').trim();
      if (m) { kb += Number(m[1]); procs.push(name + ':' + Math.round(Number(m[1]) / 1024)); }
    } catch (e) { /* gone or not ours */ }
  }
  return { pssMB: Math.round(kb / 1024), procs };
}

const body = (req) => new Promise((res) => { const b = []; req.on('data', (c) => b.push(c)); req.on('end', () => res(Buffer.concat(b).toString('utf8'))); });
const safeRun = (s) => String(s || 'run').replace(/[^a-zA-Z0-9_.-]/g, '_').slice(0, 80);

export async function createSpikeServer({ root, out, mediaDir = '', kit = KIT_DEFAULT } = {}) {
  const ROOT = resolve(root || '.');
  const OUT = resolve(out || './spike-out');
  const ARCADEMY = resolve(ROOT, '..', 'arcademy');
  // glassroad's ../../shared (shared pillars) and ../vendor (the one Three.js) imports land on /shared/ and /vendor/
  const MOUNTS = [['/arcademy/', ARCADEMY], ['/shared/', resolve(ROOT, '..', 'shared')], ['/vendor/', resolve(ROOT, '..', 'vendor')]];
  const MEDIA_DIR = typeof mediaDir === 'string' ? mediaDir.trim() : '';
  await mkdir(join(OUT, 'runs'), { recursive: true });
  const memo = new Map(); // run -> [{ phase, atS, pssMB, procs }]
  let hashCache = null;
  let mediaCache = null;
  let mediaRootReal = '';
  try {
    if (MEDIA_DIR && existsSync(MEDIA_DIR)) {
      const candidate = realpathSync(MEDIA_DIR);
      if (statSync(candidate).isDirectory()) mediaRootReal = candidate;
    }
  } catch (e) {
    mediaRootReal = '';
  }

  function getMediaCatalog() {
    if (!mediaCache) mediaCache = scanMediaDir(MEDIA_DIR);
    return mediaCache;
  }

  async function nodeHashes() {
    if (hashCache) return hashCache;
    const imp = (p) => import(pathToFileURL(join(ROOT, p)).href);
    const [{ onlineCourseHash }, { loadTrack }, { createFeel }] = await Promise.all([imp('net/courseHash.js'), imp('track/load.js'), imp('core/feel.js')]);
    const feel = createFeel(JSON.parse(await readFile(join(ROOT, 'feel.json'), 'utf8'))).toJSON();
    const outHashes = {};
    for (const id of ['threshold', 'keep', 'goonworks', 'boudoir', 'mainframe']) {
      const tj = JSON.parse(await readFile(join(ROOT, 'tracks', id + '.json'), 'utf8'));
      outHashes[id] = await onlineCourseHash(tj, feel, loadTrack(tj, { moving: true }));
    }
    return (hashCache = outHashes);
  }

  return createServer(async (req, res) => {
    const rawPath = String(req.url || '/').split('?')[0];
    const url = new URL(req.url, 'http://127.0.0.1');
    const send = (code, type, data, extraHeaders = {}) => {
      res.writeHead(code, { 'content-type': type, 'cache-control': 'no-store', ...extraHeaders });
      res.end(data);
    };
    try {
      if (rawPath.startsWith('/__spike/media-files/') && (rawPath.includes('..') || /%2e/i.test(rawPath))) {
        return send(403, 'text/plain', 'forbidden');
      }
      if (url.pathname === '/__spike/spike.js') return send(200, TYPES['.js'], await readFile(join(kit, 'spike.js')));
      if (url.pathname === '/__spike/hashes') return send(200, TYPES['.json'], JSON.stringify(await nodeHashes()));
      if (url.pathname === '/__spike/media') {
        return send(200, TYPES['.json'], JSON.stringify(getMediaCatalog()));
      }
      if (url.pathname.startsWith('/__spike/media-files/')) {
        if (req.method !== 'GET' && req.method !== 'HEAD') return send(405, 'text/plain', 'method not allowed');
        if (!mediaRootReal) return send(404, 'text/plain', 'no media dir');
        const rawParts = url.pathname.slice('/__spike/media-files/'.length).split('/');
        const decodedParts = [];
        for (const raw of rawParts) {
          let seg;
          try { seg = decodeURIComponent(raw); } catch (e) { return send(400, 'text/plain', 'bad path'); }
          if (!seg || seg === '.' || seg === '..' || seg.startsWith('.') || seg.includes('/') || seg.includes('\\') || seg.includes('\0')) {
            return send(403, 'text/plain', 'forbidden');
          }
          decodedParts.push(seg);
        }
        const candidate = normalize(join(mediaRootReal, ...decodedParts));
        if (!candidate.startsWith(mediaRootReal + sep)) return send(403, 'text/plain', 'forbidden');
        const ext = extname(candidate).toLowerCase().replace(/^\./, '');
        if (!IMAGE_EXTS.has(ext) && !VIDEO_EXTS.has(ext)) return send(403, 'text/plain', 'forbidden');
        let realFile;
        let st;
        try {
          realFile = await realpath(candidate);
          if (!realFile.startsWith(mediaRootReal + sep)) return send(403, 'text/plain', 'forbidden');
          st = await stat(realFile);
          if (!st.isFile()) return send(404, 'text/plain', 'not found');
        } catch (e) {
          return send(404, 'text/plain', 'not found');
        }
        const mime = TYPES['.' + ext] || 'application/octet-stream';
        const range = parseRangeHeader(req.headers.range, st.size);
        if (range?.invalid) {
          return send(416, 'text/plain', 'range not satisfiable', {
            'accept-ranges': 'bytes',
            'content-range': `bytes */${st.size}`,
          });
        }
        if (range) {
          res.writeHead(206, {
            'content-type': mime,
            'content-length': String(range.end - range.start + 1),
            'content-range': `bytes ${range.start}-${range.end}/${st.size}`,
            'accept-ranges': 'bytes',
            'cache-control': 'no-store',
            'cross-origin-resource-policy': 'same-origin',
            'x-content-type-options': 'nosniff',
          });
          if (req.method === 'HEAD') return res.end();
          const stream = createReadStream(realFile, { start: range.start, end: range.end });
          res.on('close', () => stream.destroy());
          stream.on('error', () => { if (!res.headersSent) send(500, 'text/plain', 'read error'); else res.destroy(); });
          return stream.pipe(res);
        }
        res.writeHead(200, {
          'content-type': mime,
          'content-length': String(st.size),
          'accept-ranges': 'bytes',
          'cache-control': 'no-store',
          'cross-origin-resource-policy': 'same-origin',
          'x-content-type-options': 'nosniff',
        });
        if (req.method === 'HEAD') return res.end();
        const stream = createReadStream(realFile);
        res.on('close', () => stream.destroy());
        stream.on('error', () => { if (!res.headersSent) send(500, 'text/plain', 'read error'); else res.destroy(); });
        return stream.pipe(res);
      }
      if (url.pathname === '/__spike/mark' && req.method === 'POST') {
        const run = safeRun(url.searchParams.get('run')), m = JSON.parse(await body(req) || '{}');
        const mem = sampleMemory(OUT);
        if (!memo.has(run)) memo.set(run, []);
        memo.get(run).push({ phase: m.phase, atS: m.atS, ...(mem || {}) });
        return send(204, 'text/plain', '');
      }
      if (url.pathname === '/__spike/result' && req.method === 'POST') {
        const run = safeRun(url.searchParams.get('run')), rep = JSON.parse(await body(req) || '{}');
        const marks = memo.get(run) || [], pss = marks.map((x) => x.pssMB).filter((x) => x != null);
        rep.memory = pss.length ? { menuMB: (marks.find((x) => x.phase === 'menu') || {}).pssMB ?? null, peakMB: Math.max(...pss),
          raceMB: (marks.filter((x) => x.phase === 'race').pop() || {}).pssMB ?? null, topProcs: (marks.filter((x) => x.phase === 'race').pop() || {}).procs || null } : null;
        await writeFile(join(OUT, 'runs', run + '.json'), JSON.stringify(rep, null, 1));
        console.log('[spike] result ' + run + (rep.failed ? ' FAILED ' + rep.failed : ' fps ' + (rep.race && rep.race.fpsMean)));
        return send(204, 'text/plain', '');
      }
      // static
      let base = ROOT, path = decodeURIComponent(url.pathname);
      const mount = MOUNTS.find(([pre]) => path.startsWith(pre));
      if (mount) { base = mount[1]; path = path.slice(mount[0].length - 1); }
      if (path.endsWith('/')) path += 'index.html';
      const file = normalize(join(base, path));
      if (!file.startsWith(base + sep) && file !== base) return send(403, 'text/plain', 'no');
      if (!existsSync(file)) return send(404, 'text/plain', 'not found');
      let data = await readFile(file);
      if (file === join(ROOT, 'index.html')) data = Buffer.from(String(data).replace('<head>', '<head>\n  <script src="/__spike/spike.js"></script>'));
      return send(200, TYPES[extname(file).toLowerCase()] || 'application/octet-stream', data);
    } catch (e) {
      console.error('[spike] ' + req.url + ': ' + e.message);
      return send(500, 'text/plain', String(e.message));
    }
  });
}

const isMain = process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url);
if (isMain) {
  const arg = (k, d) => { const i = process.argv.indexOf('--' + k); return i > 0 ? process.argv[i + 1] : d; };
  const root = resolve(arg('root', '.'));
  const out = resolve(arg('out', './spike-out'));
  const port = Number(arg('port', 8791));
  const mediaDir = arg('media-dir', process.env.SPIKE_MEDIA_DIR ?? '');
  const server = await createSpikeServer({ root, out, mediaDir });
  server.listen(port, '127.0.0.1', () => {
    const cat = scanMediaDir(mediaDir);
    console.log('[spike] serving ' + root + ' on http://127.0.0.1:' + port + '/ -> ' + out
      + (cat.total ? ` (media: ${cat.total} files from ${mediaDir})` : ' (media: none)'));
  });
}
