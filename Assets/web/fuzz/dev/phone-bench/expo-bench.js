// Expo room bench: one room, a fixed 45 s camera path, numbers Safari can give. Dev only.
// Query: ?base=<asset folder holding zones/> (default ./expo-rooms/ beside the page, then the game tree's assets/expo/)
//        &room=<zone id> &dpr=1|1.5|native &fps=30|60 &post=on|off &secs=45
//        &gpu=apple|bc|rgba (web pack only: admit just those GPU formats, to look at each transcode on one machine)
import * as THREE from 'three';
import {createPost, createExpoPaintClock} from './game-parts.js';
import {loadRoom, standingSpot} from './expo-room.js';

const VERSION = 'expo-bench 2';   // 2: the web pack's KTX2 maps (2026-11-30)
// From the pack 2037.5.5 sizing (EXPO-NOTES.md): download and decoded texture size with mipmaps.
const CHOSEN = [
  ['catwalk', 'lightest', '5 MB, 246 MB GPU'],
  ['commons', 'middle', '8 MB, 304 MB GPU'],
  ['twelve', 'heaviest', '37 MB, 878 MB GPU'],
];
const CRUMB = 'expoBench.crumb', HISTORY = 'expoBench.results';
const q = new URLSearchParams(location.search);
const $ = id => document.getElementById(id);
const store = {
  get(k) { try { return JSON.parse(localStorage.getItem(k)); } catch { return null; } },
  set(k, v) { try { localStorage.setItem(k, JSON.stringify(v)); } catch {} },
  del(k) { try { localStorage.removeItem(k); } catch {} },
};
const settings = {
  room: q.get('room') || 'catwalk',
  dpr: q.get('dpr') || '1',
  fps: q.get('fps') === '60' ? 60 : 30,
  post: q.get('post') !== 'off',
  secs: Math.max(5, Math.min(300, Number(q.get('secs')) || 45)),
};
const bench = window.__bench = {state: 'idle', result: null, error: null};
const status = text => { $('status').textContent = text; };
const mb = n => (n / 1048576).toFixed(1) + ' MB';

async function resolveBase() {
  if (q.get('base')) return new URL(q.get('base'), location.href).href;
  for (const guess of ['./expo-rooms/', '../../assets/expo/']) {
    const href = new URL(guess, location.href).href;
    try { const r = await fetch(href + 'zones/zones.json', {cache: 'no-store'}); if (r.ok) return href; } catch {}
  }
  throw Error('No zones/zones.json beside the page (expo-rooms/) or in the game tree. Pass ?base=');
}

// ---- settings bar: a change reloads the page with the new query so every run starts from a clean tab ----
function bindBar(plan, manifest) {
  const room = $('room');
  const ids = new Set(plan.zones.map(z => z.id));
  if (manifest?.rooms) {
    for (const z of plan.zones) {
      const r = manifest.rooms[z.id];
      room.add(new Option(r ? `${z.id} (${(r.bytes / 1e6).toFixed(0)} MB, ${r.appleMB} MB GPU)` : z.id, z.id));
    }
  } else {
    for (const [id, label, size] of CHOSEN) if (ids.has(id)) room.add(new Option(`${id}, ${label} (${size})`, id));
    for (const z of plan.zones) if (!CHOSEN.some(c => c[0] === z.id)) room.add(new Option(`${z.id} (other)`, z.id));
  }
  room.value = settings.room; $('dpr').value = settings.dpr; $('fps').value = String(settings.fps); $('post').value = settings.post ? 'on' : 'off';
  for (const id of ['room', 'dpr', 'fps', 'post']) $(id).onchange = () => {
    const next = new URLSearchParams(location.search);
    next.set(id, $(id).value); location.search = next.toString();
  };
}

// ---- device facts ----
function deviceFacts(renderer) {
  const gl = renderer.getContext();
  const exts = new Set(gl.getSupportedExtensions() || []);
  const has = (...names) => names.some(n => exts.has(n));
  const dbg = gl.getExtension('WEBGL_debug_renderer_info');
  return {
    webgl2: renderer.capabilities.isWebGL2 && typeof WebGL2RenderingContext !== 'undefined' && gl instanceof WebGL2RenderingContext,
    astc: has('WEBGL_compressed_texture_astc'), etc2: has('WEBGL_compressed_texture_etc'), etc1: has('WEBGL_compressed_texture_etc1'),
    s3tc: has('WEBGL_compressed_texture_s3tc', 'WEBKIT_WEBGL_compressed_texture_s3tc'),
    pvrtc: has('WEBGL_compressed_texture_pvrtc', 'WEBKIT_WEBGL_compressed_texture_pvrtc'),
    bptc: has('EXT_texture_compression_bptc'), floatTarget: has('EXT_color_buffer_float'), halfTarget: has('EXT_color_buffer_half_float'),
    maxTex: gl.getParameter(gl.MAX_TEXTURE_SIZE), maxSamples: renderer.capabilities.maxSamples,
    gpu: dbg ? gl.getParameter(dbg.UNMASKED_RENDERER_WEBGL) : gl.getParameter(gl.RENDERER),
    dpr: window.devicePixelRatio || 1, screen: `${screen.width}x${screen.height}`, viewport: `${innerWidth}x${innerHeight}`,
    memory: navigator.deviceMemory || null, cores: navigator.hardwareConcurrency || null, ua: navigator.userAgent,
  };
}

// ---- results ----
function resultText(r) {
  if (r.died) return `${VERSION} | TAB DIED while ${r.died.phase === 'run' ? 'running' : 'loading'} room ${r.died.room} | dpr ${r.died.dpr} | ${r.died.fps}/s | post ${r.died.post ? 'on' : 'off'} | ${new Date(r.died.at).toISOString()}`;
  if (r.error) return `${VERSION} | room ${r.room} | ERROR ${r.error}\n${r.device ? 'ua ' + r.device.ua : ''}`;
  const d = r.device, f = r.frames, i = r.info, rt = r.rt;
  return [
    `${VERSION} | room ${r.room} | dpr ${r.settings.dpr} (applied ${r.pixelRatio}, device ${d.dpr}) | ${r.settings.fps}/s | post ${r.settings.post ? 'on' : 'off'} | ${r.when}`,
    `load ms: ${Object.entries(r.marks).map(([k, v]) => `${k} ${Math.round(v)}`).join(', ')}`,
    `bytes: counted ${mb(r.counted.bytes)} in ${r.counted.files} files | resource timing ${rt.entries} entries, transfer ${mb(rt.transfer)}, encoded ${mb(rt.encoded)}, decoded ${mb(rt.decoded)}`,
    `fps: avg ${f.avg.toFixed(1)} | worst second ${f.worstSecond} | slowest 1% ${f.p99ms.toFixed(0)} ms (${(1000 / f.p99ms).toFixed(1)} fps) | over 50 ms ${f.over50} | longest ${Math.round(f.maxGapMs)} ms | ${f.frames} frames in ${f.seconds.toFixed(1)} s${f.hidden ? ' | TAB WAS HIDDEN' : ''}`,
    `frames each second: ${f.perSecond.join(' ')}`,
    `gl: context lost ${r.contextLost} | draw calls ${i.calls} | triangles ${i.triangles} | textures ${i.textures} | geometries ${i.geometries} | programs ${i.programs}`,
    `buffer ${r.buffer} | webgl2 ${d.webgl2 ? 'yes' : 'no'} | astc ${d.astc ? 'yes' : 'no'} etc2 ${d.etc2 ? 'yes' : 'no'} etc1 ${d.etc1 ? 'yes' : 'no'} s3tc ${d.s3tc ? 'yes' : 'no'} pvrtc ${d.pvrtc ? 'yes' : 'no'} bptc ${d.bptc ? 'yes' : 'no'} | float target ${d.floatTarget ? 'yes' : 'no'} | maxTex ${d.maxTex} | msaa ${d.maxSamples} | gpu ${d.gpu}`,
    `pack ${r.pack || 'desktop'} | maps ${r.counted.formats ? Object.entries(r.counted.formats).map(([k, v]) => k + ' ' + v).join(', ') : 'RGBA from WebP'}`,
    `decoded textures ~${mb(r.counted.decodedTextureBytes)} (${r.counted.textures} shared maps + light) | screen ${d.screen} viewport ${d.viewport} | mem ${d.memory ?? '?'} GB cores ${d.cores ?? '?'}`,
    `ua ${d.ua}`,
  ].join('\n');
}
function showCard(results, note = '') {
  const card = $('card'); card.hidden = false; card.replaceChildren();
  const h = document.createElement('h2'); h.textContent = 'Expo room bench results'; card.append(h);
  if (note) { const p = document.createElement('p'); p.className = 'died'; p.textContent = note; card.append(p); }
  const latest = results[0];
  if (latest && !latest.died && !latest.error) {
    const t = document.createElement('table');
    const f = latest.frames, i = latest.info;
    const rows = [
      ['Room', latest.room], ['Settings', `pixel ratio ${latest.settings.dpr} (applied ${latest.pixelRatio}), ${latest.settings.fps}/s, post ${latest.settings.post ? 'on' : 'off'}`],
      ['Tap to first frame', Math.round(latest.marks['first frame']) + ' ms'],
      ['Downloaded', `${mb(latest.counted.bytes)} in ${latest.counted.files} files`],
      ['Frames a second', `avg ${f.avg.toFixed(1)}, worst second ${f.worstSecond}, slowest 1% ${(1000 / f.p99ms).toFixed(1)}`],
      ['Frames over 50 ms', String(f.over50)], ['Context lost', String(latest.contextLost)],
      ['Draw calls / triangles', `${i.calls} / ${i.triangles}`], ['Decoded textures', '~' + mb(latest.counted.decodedTextureBytes)],
      ['Drawing buffer', latest.buffer], ['WebGL2', latest.device.webgl2 ? 'yes' : 'no'],
      ['Compressed textures', ['astc', 'etc2', 'etc1', 's3tc', 'pvrtc', 'bptc'].filter(k => latest.device[k]).join(', ') || 'none'],
      ['GPU', latest.device.gpu],
    ];
    for (const [k, v] of rows) { const tr = t.insertRow(); tr.insertCell().textContent = k; tr.insertCell().textContent = v; }
    card.append(t);
  }
  const text = results.map(resultText).join('\n\n');
  const area = document.createElement('textarea'); area.readOnly = true; area.value = text; area.setAttribute('aria-label', 'Results text');
  area.onfocus = () => area.select();
  const row = document.createElement('div'); row.className = 'row';
  const copy = document.createElement('button'); copy.textContent = 'Copy results';
  copy.onclick = async () => {
    try { await navigator.clipboard.writeText(text); copy.textContent = 'Copied'; }
    catch { area.focus(); area.select(); try { document.execCommand('copy'); copy.textContent = 'Copied (fallback)'; } catch { copy.textContent = 'Select the text below and copy it'; } }
  };
  const close = document.createElement('button'); close.textContent = 'Close'; close.onclick = () => { card.hidden = true; };
  const clear = document.createElement('button'); clear.textContent = 'Clear saved'; clear.onclick = () => { store.del(HISTORY); card.hidden = true; };
  row.append(copy, close, clear); card.append(row, area);
}
function remember(result) {
  const list = [result, ...(store.get(HISTORY) || [])].slice(0, 8);
  store.set(HISTORY, list); return list;
}

// ---- frame statistics ----
function frameStats(times, seconds, hidden) {
  const gaps = []; for (let k = 1; k < times.length; k++) gaps.push(times[k] - times[k - 1]);
  const sorted = [...gaps].sort((a, b) => a - b);
  const p99ms = sorted.length ? sorted[Math.min(sorted.length - 1, Math.floor(sorted.length * .99))] : 0;
  // Whole seconds only, counted from the first painted frame, so a partial last second never reads as a stall.
  const t0 = times[0] ?? 0, span = times.length ? times[times.length - 1] - t0 : 0;
  const buckets = new Array(Math.max(1, Math.floor(span / 1000))).fill(0);
  for (const t of times) { const b = Math.floor((t - t0) / 1000); if (b < buckets.length) buckets[b]++; }
  return {frames: times.length, seconds, avg: times.length / Math.max(seconds, .001), worstSecond: Math.min(...buckets),
    p99ms: p99ms || 1, over50: gaps.filter(g => g > 50).length, maxGapMs: sorted.length ? sorted[sorted.length - 1] : 0, perSecond: buckets, hidden};
}

async function main() {
  const crumb = store.get(CRUMB);
  if (crumb) {
    store.del(CRUMB);
    const list = remember({died: crumb});
    showCard(list, `The tab died while ${crumb.phase === 'run' ? 'running' : 'loading'} room ${crumb.room} (pixel ratio ${crumb.dpr}, ${crumb.fps}/s). That is a result: iOS most likely ran out of memory.`);
  }
  let base, plan;
  try {
    base = await resolveBase();
    plan = await (await fetch(base + 'zones/zones.json')).json();
  } catch (error) { status(String(error.message || error)); bench.state = 'error'; bench.error = String(error); return; }
  /* A web pack (dev/expo-light) carries manifest.json with each room's size: the room list shows those numbers. */
  let manifest = null;
  try { const r = await fetch(base + 'manifest.json', {cache: 'no-store'}); if (r.ok) manifest = await r.json(); } catch {}
  bench.pack = manifest ? manifest.version : 'desktop';
  bindBar(plan, manifest);
  $('show').onclick = () => showCard(store.get(HISTORY) || []);
  const def = plan.zones.find(z => z.id === settings.room);
  if (!def) { status('Room ' + settings.room + ' is not in this zones.json.'); return; }

  const stage = $('stage');
  const renderer = new THREE.WebGLRenderer({antialias: true, powerPreference: 'high-performance'});
  stage.append(renderer.domElement);
  let contextLost = 0;
  renderer.domElement.addEventListener('webglcontextlost', e => { contextLost++; e.preventDefault(); status('WebGL context lost (' + contextLost + ')'); });
  renderer.domElement.addEventListener('webglcontextrestored', () => status('WebGL context restored'));
  renderer.outputColorSpace = THREE.SRGBColorSpace;
  renderer.toneMapping = THREE.ACESFilmicToneMapping;
  renderer.info.autoReset = false;
  const ratio = settings.dpr === 'native' ? (window.devicePixelRatio || 1) : Math.min(Number(settings.dpr), window.devicePixelRatio || 1);
  renderer.setPixelRatio(ratio);
  const post = createPost(renderer);
  const scene = new THREE.Scene(); scene.background = new THREE.Color('#dbe4de');
  const camera = new THREE.PerspectiveCamera(65, 1, .08, 140); camera.rotation.order = 'YXZ';
  const size = new THREE.Vector2();
  const resize = () => {
    renderer.setSize(innerWidth, innerHeight, false); renderer.getDrawingBufferSize(size);
    post.resize(size.x, size.y); camera.aspect = innerWidth / innerHeight; camera.updateProjectionMatrix();
  };
  resize(); addEventListener('resize', resize);
  const device = deviceFacts(renderer);
  const draw = () => {
    renderer.info.reset();
    if (settings.post) post.draw(scene, camera, false, null, -1); else renderer.render(scene, camera);
  };
  status(`Ready: ${def.id}. ${device.webgl2 ? 'WebGL2' : 'WebGL1'}, ${device.gpu}. Tap Load and run.`);
  bench.state = 'ready';

  // ---- look by drag (after the run, or any time it is not running) ----
  let yaw = 0, pitch = -.06, running = false, drag = null, spot = new THREE.Vector3();
  stage.addEventListener('pointerdown', e => { drag = {x: e.clientX, y: e.clientY}; stage.setPointerCapture?.(e.pointerId); });
  stage.addEventListener('pointermove', e => {
    if (!drag || running) return;
    yaw -= (e.clientX - drag.x) * .003; pitch = Math.max(-1.3, Math.min(1.3, pitch - (e.clientY - drag.y) * .003));
    drag = {x: e.clientX, y: e.clientY};
  });
  stage.addEventListener('pointerup', () => { drag = null; });
  stage.addEventListener('pointercancel', () => { drag = null; });

  $('go').onclick = async () => {
    $('go').disabled = true; $('card').hidden = true;
    const marks = {}, t0 = performance.now();
    const mark = name => { marks[name] = performance.now() - t0; status(`${def.id}: ${name} at ${Math.round(marks[name])} ms`); };
    const crumbBase = {room: def.id, dpr: settings.dpr, fps: settings.fps, post: settings.post, at: Date.now()};
    store.set(CRUMB, {...crumbBase, phase: 'load'});
    try { performance.setResourceTimingBufferSize?.(4000); performance.clearResourceTimings?.(); } catch {}
    bench.state = 'loading';
    let zone;
    try {
      zone = await loadRoom({def, base, renderer, scene, camera, compileRoom: post.compileRoom, lite: true, mark});
      spot = standingSpot(def, zone.collider);
      camera.position.copy(spot); camera.rotation.set(pitch, yaw, 0);
      draw();
      await new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r)));
      mark('first frame');
    } catch (error) {
      store.del(CRUMB);
      const result = {room: def.id, error: String(error?.message || error), device};
      showCard(remember(result)); bench.state = 'error'; bench.error = result.error; $('go').disabled = false; return;
    }
    const zonesURL = new URL('zones/', base).href;
    const entries = performance.getEntriesByType('resource').filter(e => e.name.startsWith(zonesURL));
    const rt = {entries: entries.length, transfer: 0, encoded: 0, decoded: 0};
    for (const e of entries) { rt.transfer += e.transferSize || 0; rt.encoded += e.encodedBodySize || 0; rt.decoded += e.decodedBodySize || 0; }
    const firstInfo = {calls: renderer.info.render.calls, triangles: renderer.info.render.triangles};

    // ---- the fixed run: a full turn on a 0.6 m circle round the standing spot ----
    store.set(CRUMB, {...crumbBase, phase: 'run', at: Date.now()});
    bench.state = 'running'; running = true;
    const paintDue = createExpoPaintClock(settings.fps === 30);
    const times = [], start = performance.now(); let last = start, shown = -1, hidden = false, passCalls = 0, passTris = 0;
    await new Promise(done => {
      const tick = now => {
        if (document.hidden) hidden = true;
        const t = (now - start) / 1000, dt = Math.max(0, Math.min(1, (now - last) / 1000)); last = now;
        if (t >= settings.secs) { done(); return; }
        const a = Math.PI * 2 * t / settings.secs;
        camera.position.set(spot.x + Math.cos(a) * .6, spot.y, spot.z + Math.sin(a) * .6);
        camera.rotation.set(pitch, yaw + a, 0);
        if (paintDue(dt)) {
          draw(); times.push(now);
          passCalls = renderer.info.render.calls; passTris = renderer.info.render.triangles;
        }
        if (Math.floor(t) !== shown) { shown = Math.floor(t); status(`${def.id}: running ${shown} / ${settings.secs} s`); }
        requestAnimationFrame(tick);
      };
      requestAnimationFrame(tick);
    });
    running = false; yaw += Math.PI * 2;
    const postPasses = settings.post ? 3 : 0;
    const result = {
      room: def.id, pack: bench.pack, settings, pixelRatio: +renderer.getPixelRatio().toFixed(2), when: new Date().toISOString(), marks,
      counted: zone.stats, rt, contextLost, device, buffer: `${size.x}x${size.y}`,
      frames: frameStats(times, (performance.now() - start) / 1000, hidden),
      info: {calls: passCalls - postPasses, triangles: passTris - postPasses, textures: renderer.info.memory.textures,
        geometries: renderer.info.memory.geometries, programs: renderer.info.programs?.length ?? 0, firstFrame: firstInfo},
    };
    store.del(CRUMB);
    bench.result = result; bench.text = resultText(result); bench.state = 'done';
    showCard(remember(result));
    status(`${def.id}: done. Drag to look around. Reload the page for another room.`);
    const look = () => { if (!running) { camera.position.copy(spot); camera.rotation.set(pitch, yaw, 0); draw(); } requestAnimationFrame(look); };
    requestAnimationFrame(look);
  };
}
addEventListener('error', e => { status('Error: ' + e.message); bench.error = String(e.message); });
addEventListener('unhandledrejection', e => { status('Error: ' + (e.reason?.message || e.reason)); bench.error = String(e.reason?.message || e.reason); });
main();
