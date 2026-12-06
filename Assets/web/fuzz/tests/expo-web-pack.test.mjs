/* The web Expo pack (lane EXPO, 2026-11-30; contract C1 in handoff-1130/tc-phone-beta/BRIEF.md): the web host's base,
 * the KTX2 maps and their transcode, the pack builder's pure parts, the phone room ceiling and the phone floor.
 * The desktop rules stay pinned by editions.test.mjs and expo-zone-pack.test.mjs. */
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { readFileSync } from 'node:fs';
import { execFileSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import * as Ed from '../ui/edition.js';
import { EXPO_WEB_HOSTS, EXPO_DEFAULT_BASE } from '../data/editions.js';
import { targetFor, transcodeKtx2, loadBasis, levelBytes } from '../ui/expo/basis-transcode.js';
import { createTextureDecoder, capsOf } from '../ui/expo/texture-decoder.js';
import { expoFloor, iosMajor, markVisit, floorHere } from '../ui/expo/floor.js';
import { readGlb, writeGlb, modelImages, retargetImages, ktx2Info, gpuBytes, chainBytes, fitSize, webpSize } from '../dev/expo-light/pack-files.mjs';
import { memoryTable } from '../dev/expo-light/memory.mjs';

/* Two tiny maps made by the pack's own encoder (ktx2-encoder 0.6.0): 8x8 ETC1S with alpha, 16x8 UASTC + Zstandard. */
const ETC1S = Buffer.from('q0tUWCAyMLsNChoKAAAAAAEAAAAIAAAACAAAAAAAAAAAAAAAAQAAAAQAAAABAAAAsAAAADwAAADsAAAAJAAAABABAAAAAAAA+wAAAAAAAAARAgAAAAAAAAcAAAAAAAAAAAAAAAAAAAAPAgAAAAAAAAIAAAAAAAAAAAAAAAAAAAANAgAAAAAAAAIAAAAAAAAAAAAAAAAAAAALAgAAAAAAAAIAAAAAAAAAAAAAAAAAAAA8AAAAAAAAAAIAOACjAQIAAwMAAAgIAAAAAAAAAAA/AAAAAAAAAAAA/////0AAPw8AAAAAAAAAAP////8fAAAAS1RYd3JpdGVyAEJhc2lzIFVuaXZlcnNhbCAyLjUwAAAMAAkAPwAAACUAAAAzAAAAAAAAAAAAAAAAAAAABAAAAAQAAAADAAAAAAAAAAAAAAABAAAAAQAAAAEAAAAAAAAAAAAAAAEAAAABAAAAAQAAAAAAAAAAAAAAAQAAAAEAAAABAAAAH0CUAAAAAECQkYYLAAGiAAwAAAjC7jBZbESIAGYAAAAAAACQdg6ACAAAAABCoG7Qhg8Kwu4eWBTyEs5s2py0BAIq1QegSv8HoFL/B6BU/wfw9/dXVVVVHRgYGPj6+vqqqqqqAgDBRAAAAAAAAJLqvwIDEIEhAABgGLYw+laAOA4CAADCQATHWVr6hCQAmAAAAAAAAEAAAQsHndOzNS8QzwG+QAY=', 'base64');
const UASTC = Buffer.from('q0tUWCAyMLsNChoKAAAAAAEAAAAQAAAACAAAAAAAAAAAAAAAAQAAAAUAAAACAAAAyAAAACwAAAD0AAAAJAAAAAAAAAAAAAAAAAAAAAAAAACCAQAAAAAAADkAAAAAAAAAgAAAAAAAAABjAQAAAAAAAB8AAAAAAAAAIAAAAAAAAABKAQAAAAAAABkAAAAAAAAAEAAAAAAAAAAxAQAAAAAAABkAAAAAAAAAEAAAAAAAAAAYAQAAAAAAABkAAAAAAAAAEAAAAAAAAAAsAAAAAAAAAAIAKACmAQIAAwMAABAAAAAAAAAAAAB/AAAAAAAAAAAA/////x8AAABLVFh3cml0ZXIAQmFzaXMgVW5pdmVyc2FsIDIuNTAAACi1L/0gEIEAAFdREfA/wfgCAAAAAAAAAAAotS/9IBCBAABXURHwP8H4AgAAAAAAAAAAKLUv/SAQgQAA24SGBo8vvv/DwPPz8/Pz8yi1L/0gILUAAIDbokYhL5po/1/ZVdlm6nf7AQAGmUsotS/9IICFAQAkAtuSBgAPMMD/Q8hR2WLqc/vbkgMB/xOUDRkP8E+UAxr/008EAAAsYKuhGmC42QQ=', 'base64');
const wasm = () => readFile(new URL('../vendor/basis/basis_transcoder.wasm', import.meta.url));
const basis = () => loadBasis({ wasmUrl: 'x', load: async () => (await wasm()).buffer });
const APPLE = { astc: true, etc2: true }, DESKTOP = { bptc: true, s3tc: true };

const web = (expo, edition = 'full') => Ed.readEdition({ caps: { edition, platform: 'web', expo } }, { hostname: 'tc-beta.cclabs.app', hosted: true });

test('C1: a web host may name a ready pack on tc.cclabs.app or tc-beta.cclabs.app only, https, ending in a slash', () => {
  assert.deepEqual([...EXPO_WEB_HOSTS].sort(), ['tc-beta.cclabs.app', 'tc.cclabs.app']);
  for (const base of ['https://tc-beta.cclabs.app/expo/2037.5.5-web.1/', 'https://tc.cclabs.app/beta-ie7ra9cqnahq/expo/x/']) {
    assert.equal(Ed.expoBaseOk(base, 'web'), true, base);
    const ed = web({ state: 'ready', base, mb: 160 });
    assert.deepEqual(ed.expo, { state: 'ready', base, mb: 160 });
    assert.equal(Ed.expoAllowed(ed), true);
    assert.equal(Ed.expoBase(ed), base);
    assert.equal(Ed.expoHole(ed), false, 'the Llama set is offered where the Expo opens');
    assert.equal(Ed.transmissionKind(12, ed), null, 'no download step and no transmission card on the web');
  }
  for (const base of ['https://evil.example/expo/', 'https://tc-beta.cclabs.app.evil.example/x/', 'https://x.tc.cclabs.app/expo/', 'https://beta.tc.cclabs.app/expo/',
    'http://tc-beta.cclabs.app/expo/', 'https://tc-beta.cclabs.app/expo', 'https://u:p@tc.cclabs.app/expo/', 'https://tc.cclabs.app:8443/expo/', 'https://ccp.assets/tc-expo/', 7, null]) {
    assert.equal(Ed.expoBaseOk(base, 'web'), false, String(base));
    const ed = web({ state: 'ready', base });
    assert.equal(ed.expo, null, String(base));
    assert.equal(Ed.expoAllowed(ed), false);
    assert.equal(Ed.expoHole(ed), true, 'a refused base is the Llama hole, as before');
  }
  assert.equal(web({ state: 'absent', mb: 160 }).expo, null, 'the web has nothing to fetch');
  assert.equal(web({ state: 'ready', base: 'https://tc-beta.cclabs.app/expo/x/' }, 'small').expo, null, 'small never');
});

test('C1: desktop is unchanged: any https base, absent stays absent, and the web hosts change nothing there', () => {
  assert.equal(Ed.expoBaseOk('https://ccp.assets/tc-expo/'), true);
  assert.equal(Ed.expoBaseOk('https://ccp.assets/tc-expo/', 'desktop'), true);
  const desk = Ed.readEdition({ caps: { edition: 'full', platform: 'desktop', expo: { state: 'absent', mb: 250 } } }, { hostname: 'ccp.game', hosted: true });
  assert.deepEqual(desk.expo, { state: 'absent', base: null, mb: 250 });
  assert.equal(Ed.transmissionKind(4, desk), 'fetch');
});

test('expo-ready on the web opens the Expo only for an allowed base and only where a pack was named', () => {
  const before = Ed.editionState();
  try {
    Ed.setEdition({ caps: { edition: 'full', platform: 'web', expo: { state: 'ready', base: 'https://tc-beta.cclabs.app/expo/a/' } } }, { hostname: 'tc-beta.cclabs.app', hosted: true });
    assert.equal(Ed.expoArrived('https://evil.example/expo/'), false);
    assert.equal(Ed.expoArrived('https://tc-beta.cclabs.app/expo/b/'), true);
    assert.equal(Ed.expoBase(), 'https://tc-beta.cclabs.app/expo/b/');
    Ed.setEdition({ caps: { edition: 'full', platform: 'web' } }, { hostname: 'tc-beta.cclabs.app', hosted: true });
    assert.equal(Ed.expoArrived('https://tc-beta.cclabs.app/expo/b/'), false, 'a host that named no pack cannot deliver one');
  } finally { Ed.setEdition(null, { hostname: '', noPage: true }); void before; }
});

test('a local page may point its Expo at a relative folder with ?expo-base=, nothing else', () => {
  const local = (search) => Ed.readEdition(null, { hostname: '127.0.0.1', search }).expo?.base;
  assert.equal(local(''), EXPO_DEFAULT_BASE);
  assert.equal(local('?expo-base=dev/expo-web/'), 'dev/expo-web/');
  for (const bad of ['?expo-base=https://evil.example/', '?expo-base=/abs/', '?expo-base=a//b/', '?expo-base=noslash', '?expo-base=..%3Fx/'])
    assert.equal(local(bad), EXPO_DEFAULT_BASE, bad);
  assert.equal(Ed.readEdition(null, { hostname: 'tc.cclabs.app', search: '?expo-base=dev/x/' }).expo, null, 'never off a local page');
});

test('targetFor: an iPhone takes UASTC as ASTC and ETC1S as ETC2; a desktop browser BC7 / BC1 / BC3; nothing = RGBA', () => {
  assert.equal(targetFor('uastc', false, APPLE).format, 'ASTC_4x4');
  assert.equal(targetFor('etc1s', false, APPLE).format, 'ETC2_RGB');
  assert.equal(targetFor('etc1s', true, APPLE).format, 'ETC2_RGBA');
  assert.equal(targetFor('uastc', false, DESKTOP).format, 'BC7');
  assert.equal(targetFor('etc1s', false, DESKTOP).format, 'BC1');
  assert.equal(targetFor('etc1s', true, DESKTOP).format, 'BC3');
  assert.equal(targetFor('uastc', true, {}).format, 'RGBA32');
  assert.deepEqual(capsOf({ has: (n) => n === 'WEBGL_compressed_texture_s3tc' }), { astc: false, etc2: false, bptc: false, s3tc: false }, 'S3TC without its sRGB twin does not count');
});

test('the game transcodes the pack encoder\'s KTX2 maps, and the memory figures match what it hands the GPU', async () => {
  const M = await basis();
  for (const [bytes, caps] of [[ETC1S, APPLE], [UASTC, APPLE], [ETC1S, DESKTOP], [UASTC, DESKTOP], [UASTC, {}]]) {
    const info = ktx2Info(bytes), out = transcodeKtx2(M, bytes, caps);
    assert.equal(out.width, info.width); assert.equal(out.height, info.height);
    assert.equal(out.codec, info.codec); assert.equal(out.alpha, info.alpha);
    assert.equal(out.levels.length, info.levels);
    const target = caps.astc ? 'apple' : caps.bptc ? 'bc' : 'rgba';
    if (target !== 'rgba') assert.equal(levelBytes(out), gpuBytes(info, target), `${info.codec} ${target}`);
  }
  assert.deepEqual([ktx2Info(ETC1S).codec, ktx2Info(ETC1S).alpha, ktx2Info(UASTC).codec, ktx2Info(UASTC).alpha], ['etc1s', true, 'uastc', false]);
  assert.throws(() => transcodeKtx2(M, new Uint8Array(64), APPLE));
});

/* 2026-12-01: tc-beta (like tc.cclabs.app) serves script-src without 'unsafe-eval', and the stock embind glue built its
 * callers with Function, so every KTX2 map failed and the Expo showed "could not open". The vendored transcoder must
 * load and transcode in a realm that refuses code from strings, as that page does. */
test('the KTX2 transcoder runs where code from strings is refused (the web pages\' CSP has no unsafe-eval)', () => {
  const mod = new URL('../ui/expo/basis-transcode.js', import.meta.url).href;
  const wasmPath = fileURLToPath(new URL('../vendor/basis/basis_transcoder.wasm', import.meta.url));
  const code = `
    import { readFileSync } from 'node:fs';
    let refused = false; try { new Function('return 1'); } catch (e) { refused = e instanceof EvalError; }
    if (!refused) throw new Error('this realm still allows code from strings');
    const { loadBasis, transcodeKtx2 } = await import(${JSON.stringify(mod)});
    const M = await loadBasis({ wasmUrl: 'x', load: async () => { const b = readFileSync(${JSON.stringify(wasmPath)}); return b.buffer.slice(b.byteOffset, b.byteOffset + b.byteLength); } });
    const out = [];
    for (const name of ['ETC1S', 'UASTC']) for (const caps of [{ astc: true, etc2: true }, { bptc: true, s3tc: true }, {}]) {
      const r = transcodeKtx2(M, Buffer.from(process.env['KTX2_' + name], 'base64'), caps);
      out.push(name + ' ' + r.format + ' ' + r.width + 'x' + r.height);
    }
    console.log(JSON.stringify(out));`;
  const stdout = execFileSync(process.execPath, ['--disallow-code-generation-from-strings', '--input-type=module', '-e', code],
    { env: { ...process.env, KTX2_ETC1S: ETC1S.toString('base64'), KTX2_UASTC: UASTC.toString('base64') }, encoding: 'utf8' });
  assert.deepEqual(JSON.parse(stdout.trim().split('\n').pop()), [
    'ETC1S ETC2_RGBA 8x8', 'ETC1S BC3 8x8', 'ETC1S RGBA32 8x8', 'UASTC ASTC_4x4 16x8', 'UASTC BC7 16x8', 'UASTC RGBA32 16x8']);
  const vendored = readFileSync(fileURLToPath(new URL('../vendor/basis/basis_transcoder.module.js', import.meta.url)), 'utf8');
  assert.doesNotMatch(vendored, /newFunc\(Function/, 'no caller built from strings is left in the glue');
});

test('the texture decoder works off the thread, and falls back to the page when Workers or their WebAssembly are refused', async () => {
  const local = { calls: 0, async transcode(bytes, caps) { this.calls++; return { from: 'local', n: bytes.length, caps }; } };
  const denied = createTextureDecoder({ caps: APPLE, local, openWorker: () => { throw new Error('worker-src none'); } });
  assert.equal((await denied.decode(new Uint8Array(3))).from, 'local');
  const posted = [];
  const worker = { postMessage(m) { posted.push(m); }, terminate() { this.dead = true; } };
  const dec = createTextureDecoder({ caps: APPLE, local, openWorker: () => worker });
  const a = dec.decode(new Uint8Array(5)), b = dec.decode(new Uint8Array(6));
  worker.onmessage({ data: { id: posted[0].id, result: { from: 'worker' } } });
  assert.equal((await a).from, 'worker');
  worker.onmessage({ data: { id: posted[1].id, fallback: true } });
  assert.equal((await b).from, 'local'); assert.equal(worker.dead, true);
  dec.dispose();
  await assert.rejects(dec.decode(new Uint8Array(1)), { name: 'AbortError' });
});

test('pack builder: GLB JSON is rewritten to KTX2 names while the BIN chunk stays byte for byte', () => {
  const json = { asset: { version: '2.0' }, extensionsUsed: ['EXT_texture_webp', 'KHR_mesh_quantization'], extensionsRequired: ['EXT_texture_webp'],
    images: [{ uri: 'textures/abc.webp' }, { uri: 'textures/def.webp' }], textures: [{ extensions: { EXT_texture_webp: { source: 0 } }, sampler: 0 }, { extensions: { EXT_texture_webp: { source: 1 } } }],
    materials: [{ normalTexture: { index: 1 }, pbrMetallicRoughness: { baseColorTexture: { index: 0 } }, alphaMode: 'MASK' }] };
  const bin = new Uint8Array([1, 2, 3, 4, 5]);
  const back = readGlb(writeGlb(json, bin));
  assert.deepEqual(back.json, json); assert.deepEqual([...back.bin.subarray(0, 5)], [1, 2, 3, 4, 5]);
  assert.deepEqual(modelImages(json).map((i) => [i.uri, [...i.roles], i.alpha]), [['textures/def.webp', ['normal'], false], ['textures/abc.webp', ['color'], true]]);
  const out = retargetImages(json, (u) => u.replace('.webp', '.ktx2'));
  assert.deepEqual(out.images, [{ uri: 'textures/abc.ktx2', mimeType: 'image/ktx2' }, { uri: 'textures/def.ktx2', mimeType: 'image/ktx2' }]);
  assert.deepEqual(out.textures, [{ source: 0, sampler: 0 }, { source: 1 }]);
  assert.deepEqual(out.extensionsUsed, ['KHR_mesh_quantization']); assert.equal(out.extensionsRequired, undefined);
  assert.equal(json.images[0].uri, 'textures/abc.webp', 'the source model is not touched');
  const zonesRegex = /^textures\/[a-f0-9]+\.(webp|ktx2)$/;
  assert.ok(out.images.every((i) => zonesRegex.test(i.uri)), 'ui/expo/zones.js shares every renamed map');
});

test('pack builder: sizes, caps and the memory table', () => {
  assert.deepEqual(fitSize(3040, 1920, 1024), { width: 1024, height: 648 });
  assert.deepEqual(fitSize(510, 30, 1024), { width: 512, height: 32 });
  assert.deepEqual(fitSize(2, 2, 1024), { width: 4, height: 4 });
  assert.equal(chainBytes(4, 4, 16), 16 * 3, '4x4, 2x2 and 1x1 are one block each');
  assert.equal(chainBytes(1024, 1024, 0), 5592404, 'RGBA with every mip down to 1x1');
  const webp = Buffer.from('UklGRjgAAABXRUJQVlA4ICwAAACQAQCdASoQAAgAAsBMJaACdLoAA5gA/u+ax9CjZRKpf/SbP+Js/4mz45gAAA==', 'base64');
  assert.deepEqual(webpSize(webp), { width: 16, height: 8, alpha: false });
  const before = { rooms: { a: ['m1', 'm2'], b: ['m2'] }, maps: { m1: { width: 1024, height: 1024, codec: 'webp' }, m2: { width: 1024, height: 1024, codec: 'webp' } },
    lights: { a: { width: 1024, height: 1024, codec: 'webp' }, b: { width: 1024, height: 1024, codec: 'webp' } } };
  const after = { rooms: before.rooms, maps: { m1: { width: 1024, height: 1024, codec: 'etc1s', alpha: false, levels: 11 }, m2: { width: 1024, height: 1024, codec: 'uastc', alpha: false, levels: 11 } },
    lights: { a: { width: 1024, height: 1024, codec: 'uastc', levels: 11 }, b: { width: 1024, height: 1024, codec: 'uastc', levels: 11 } } };
  const t = memoryTable({ zones: [{ id: 'a' }, { id: 'b' }], before, after });
  assert.ok(t.rooms.a.appleMB * 3 < t.rooms.a.rgbaMB, 'a phone pays well under a third of the RGBA bytes');
  assert.deepEqual(t.summary.pairApple.rooms, ['a', 'b']);
  assert.ok(t.summary.pairApple.gpuMB < t.rooms.a.appleMB + t.rooms.b.appleMB, 'a map two rooms share is counted once');
});

test('phone ceiling: the farthest room nothing holds makes way for a nearer one, never the walker\'s own', async () => {
  const src = await readFile(new URL('../ui/expo/zones.js', import.meta.url), 'utf8');
  /* zones.js imports Three by its bare name (not importable in Node): the pure rule is read from its own source. */
  const body = /export function roomToRelease\(rooms, current, wantedDistance\) \{([\s\S]*?)\n\}/.exec(src);
  assert.ok(body, 'roomToRelease is in zones.js');
  const roomToRelease = new Function('rooms', 'current', 'wantedDistance', body[1]);
  const rooms = [{ id: 'hall', distance: 0 }, { id: 'atrium', distance: 14 }, { id: 'twelve', distance: 30, held: true }, { id: 'dome', distance: 9 }];
  assert.equal(roomToRelease(rooms, 'hall', 5), 'atrium');
  assert.equal(roomToRelease(rooms, 'hall', 20), null, 'nothing farther than the one waiting: it waits');
  assert.equal(roomToRelease([{ id: 'hall', distance: 99 }], 'hall', 1), null);
  assert.match(src, /export const PHONE_ROOM_CEILING = 3;/);
  assert.ok(src.includes("const ceiling=lite&&editionState().platform!=='desktop'?PHONE_ROOM_CEILING:Infinity;"), 'the CCP app and a desktop browser keep no ceiling');
});

test('phone no-churn: walking while turning never drops and remounts a room; desktop leaves at once as before', async () => {
  const src = await readFile(new URL('../ui/expo/zones.js', import.meta.url), 'utf8');
  const body = /export function createResidency\(linger, minStay\) \{([\s\S]*?)\n\}/.exec(src);
  assert.ok(body, 'createResidency is in zones.js');
  const createResidency = new Function('linger', 'minStay', body[1]);
  const phone = createResidency(3000, 4000);
  phone.mounted('hall', 0);
  // Walk + turn: the view-direction ranking puts the room in and out of keep on alternate 180 ms stream ticks.
  let left = 0;
  for (let t = 180; t < 20000; t += 180) if (phone.leave('hall', (t / 180) % 2 === 1, t)) left++;
  assert.equal(left, 0, 'a room that keeps coming back into range is never let go');
  assert.equal(phone.settled('hall', 19980), true, 'mounted long ago: the ceiling may release it');
  // Out for good: it leaves once the linger has run, not on the first tick.
  assert.equal(phone.leave('hall', false, 29000), false);
  assert.equal(phone.leave('hall', true, 30000), false);
  assert.equal(phone.leave('hall', true, 32000), false);
  assert.equal(phone.leave('hall', true, 33000), true);
  // A freshly mounted room is not the ceiling's to release for minStay.
  phone.mounted('dome', 50000);
  assert.equal(phone.settled('dome', 52000), false);
  assert.equal(phone.settled('dome', 54000), true);
  phone.gone('dome');
  const desktop = createResidency(0, 0);
  desktop.mounted('hall', 0);
  assert.equal(desktop.leave('hall', true, 10), true, 'desktop: out of keep = unloaded on that tick, as before');
  assert.equal(desktop.settled('hall', 0), true);
  assert.ok(src.includes('ceiling<Infinity?createResidency(PHONE_ROOM_LINGER_MS,PHONE_ROOM_MIN_STAY_MS):createResidency(0,0)'), 'only the phone ceiling lingers');
  assert.ok(src.includes('residency.leave(def.id,d>keep&&!doors.holds(def.id),now))unload(def.id)'), 'distance unloads pass through the linger');
  assert.ok(src.includes('held:doors.holds(id)||!residency.settled(id,now)'), 'the ceiling skips a room mounted moments ago');
});

test('phone floor: low memory, an iOS a 4 GB phone never runs, or two deaths in a row show the card; desktop never', () => {
  const UA26 = 'Mozilla/5.0 (iPhone; CPU iPhone OS 18_7 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.6.1 Mobile/15E148 Safari/604.1';
  const UA16 = 'Mozilla/5.0 (iPhone; CPU iPhone OS 16_7_10 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/16.6 Mobile/15E148 Safari/604.1';
  const IPAD = 'Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/15.6 Safari/605.1.15';
  assert.equal(iosMajor(UA26), 26); assert.equal(iosMajor(UA16), 16); assert.equal(iosMajor(IPAD, 5), 15); assert.equal(iosMajor(IPAD, 0), null);
  assert.deepEqual(expoFloor({ userAgent: UA26 }), { ok: true, why: null }, "the owner's iPhone");
  assert.equal(expoFloor({ userAgent: UA16 }).why, 'old');
  assert.equal(expoFloor({ userAgent: IPAD, maxTouchPoints: 5 }).why, 'old');
  assert.equal(expoFloor({ deviceMemory: 2 }).why, 'memory');
  assert.equal(expoFloor({ deviceMemory: 4 }).ok, true);
  assert.equal(expoFloor({ deaths: 2, userAgent: UA26 }).why, 'died');
  assert.equal(expoFloor({ platform: 'desktop', deviceMemory: 1, deaths: 9, userAgent: UA16 }).ok, true);
});

test('phone floor: a visit that never closed while the page was in front counts as a death; a clean one forgets them', () => {
  const store = new Map(), listeners = new Map();
  const doc = { visibilityState: 'visible', addEventListener: (t, f) => listeners.set(t, f), removeEventListener: (t) => listeners.delete(t) };
  const win = { localStorage: { getItem: (k) => store.get(k) ?? null, setItem: (k, v) => store.set(k, String(v)) }, navigator: { userAgent: '' }, document: doc };
  markVisit(win);                                   // the tab dies here
  assert.equal(floorHere(win, { platform: 'web' }).ok, true, 'one death is not enough');
  markVisit(win);                                   // dies again
  assert.equal(floorHere(win, { platform: 'web' }).why, 'died');
  const store2 = new Map(); win.localStorage = { getItem: (k) => store2.get(k) ?? null, setItem: (k, v) => store2.set(k, String(v)) };
  markVisit(win); doc.visibilityState = 'hidden'; listeners.get('visibilitychange')();   // backgrounded, then dropped
  assert.equal(floorHere(win, { platform: 'web' }).ok, true, 'a tab dropped in the background did not die in front');
  doc.visibilityState = 'visible';
  const close = markVisit(win); close();
  assert.equal(JSON.parse(store2.get('fuzz.expo.visit.2')).deaths, 0);
});

test('phone floor: a reload inside the Expo (pagehide) is never a death (owner, iPhone 18 Pro Max shut out 2026-12-01)', () => {
  const store = new Map(), doc = { visibilityState: 'visible', addEventListener() {}, removeEventListener() {} }, winListeners = new Map();
  const win = { localStorage: { getItem: (k) => store.get(k) ?? null, setItem: (k, v) => store.set(k, String(v)) }, navigator: { userAgent: '' }, document: doc,
    addEventListener: (t, f) => winListeners.set(t, f), removeEventListener: (t) => winListeners.delete(t) };
  for (let i = 0; i < 3; i++) { markVisit(win); winListeners.get('pagehide')(); }   // three reloads mid-visit
  assert.equal(floorHere(win, { platform: 'web' }).ok, true);
  store.set('fuzz.expo.visit', JSON.stringify({ open: true, deaths: 5 }));          // a mark left by the old key
  assert.equal(floorHere(win, { platform: 'web' }).ok, true, 'old marks are forgotten');
});

test('the door shows the floor card before any load, and the transcoder ships with the game', async () => {
  const ending = await readFile(new URL('../ui/unlocks/fate/llama/ending.js', import.meta.url), 'utf8');
  assert.match(ending, /if \(expoAllowed\(\) && !floorHere\(win, editionState\(\)\)\.ok\) \{ await floorCard\(ctx\); return; \}/);
  assert.ok(ending.indexOf('floorHere(win') < ending.indexOf('releaseWorld();'), 'before the world is let go');
  /* A Windows checkout with core.autocrlf writes CRLF: compare on LF, as the repo stores it. */
  const mod = (await readFile(new URL('../vendor/basis/basis_transcoder.module.js', import.meta.url), 'utf8')).replace(/\r\n/g, '\n');
  assert.match(mod, /^\/\* Basis Universal transcoder/); assert.match(mod, /\nexport default BASIS;\n$/);
});
