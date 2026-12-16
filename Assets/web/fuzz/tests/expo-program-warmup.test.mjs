import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {programsOf,programReadiness,programPin,primePrograms,texturesOf,warmTextures} from '../ui/expo/program-warmup.js';

// A fake clock and frame source: each program's first use costs `cost` ms, as a shader link wait does on an iPhone.
function rig(costs, {ready = null} = {}) {
  let clock = 0, frame = 0;
  const log = [];
  const programs = costs.map((cost, i) => ({
    program: {}, id: i, used: 0,
    getUniforms() { this.used++; clock += cost; log.push({frame, id: i}); },
    getAttributes() {},
  }));
  return {programs, log, frames: () => frame,
    opts: {nextFrame: async () => { frame++; clock += 16; }, now: () => clock, ready}};
}

test('a room whose programs each wait on the GPU uses one program a frame, after the settle frames', async () => {
  const r = rig([120, 250, 90, 300]);
  const used = await primePrograms(r.programs, {...r.opts, settleFrames: 2, budgetMs: 4, backoffFrames: 0});
  assert.equal(used, 4);
  assert.deepEqual(r.log.map(e => e.frame), [2, 3, 4, 5], 'never two blocking first uses in one frame');
  const b = rig([120, 250, 2]);
  await primePrograms(b.programs, {...b.opts, settleFrames: 0, budgetMs: 4, backoffFrames: 2});
  assert.deepEqual(b.log.map(e => e.frame), [0, 3, 6], 'a use that blocked leaves the GPU two more frames');
  assert(r.programs.every(p => p.used === 1));
});

test('cheap programs share a frame up to the budget', async () => {
  const r = rig(Array(10).fill(1));
  await primePrograms(r.programs, {...r.opts, settleFrames: 0, budgetMs: 4});
  const perFrame = new Map();
  for (const e of r.log) perFrame.set(e.frame, (perFrame.get(e.frame) || 0) + 1);
  assert([...perFrame.values()].every(n => n <= 4));
  assert.equal(r.log.length, 10);
});

test('a program the browser says is still compiling is left for a later frame, not waited on', async () => {
  let readyAt = 5;
  const r = rig([1, 1], {ready: p => p.id !== 0 || r.frames() >= readyAt});
  await primePrograms(r.programs, {...r.opts, settleFrames: 0});
  assert.equal(r.log[0].id, 0);
  assert(r.log[0].frame >= readyAt, 'used only once it reported complete');
  // A program that never reports complete is still used after maxWaitFrames.
  const s = rig([1], {ready: () => false});
  await primePrograms(s.programs, {...s.opts, settleFrames: 0, maxWaitFrames: 7});
  assert.equal(s.log.length, 1);
  assert.equal(s.log[0].frame, 7);
});

test('a visit that ends stops the warm-up, and released programs are skipped', async () => {
  const r = rig([1, 1, 1]);
  const controller = new AbortController();
  r.programs[1].program = undefined;
  let frames = 0;
  await assert.rejects(primePrograms(r.programs, {...r.opts, settleFrames: 3, signal: controller.signal,
    nextFrame: async () => { if (++frames === 2) controller.abort(); }}), {name: 'AbortError'});
  assert.equal(r.log.length, 0);
  const s = rig([1, 1, 1]); s.programs[1].program = undefined;
  assert.equal(await primePrograms(s.programs, {...s.opts, settleFrames: 0}), 2);
  assert.equal(s.programs[1].used, 0);
});

test('programsOf finds the compiled programs of hidden meshes too, once each', () => {
  const p1 = {program: {}, getUniforms() {}}, p2 = {program: {}, getUniforms() {}};
  const a = {}, b = {}, c = {}, props = new Map([[a, {currentProgram: p1}], [b, {currentProgram: p2}], [c, {}]]);
  const nodes = [{isMesh: true, material: a, visible: false}, {isMesh: true, material: [a, b]}, {isMesh: true, material: c}, {isLight: true}];
  const root = {traverse: fn => nodes.forEach(fn)};
  assert.deepEqual([...programsOf(root, {get: m => props.get(m)})], [p1, p2]);
});

test('readiness asks COMPLETION_STATUS only where the extension exists', () => {
  const gl = {getProgramParameter: (p, q) => q === 0x91B1 && p.done};
  const withExt = programReadiness({getContext: () => gl, extensions: {has: () => true, get: () => ({COMPLETION_STATUS_KHR: 0x91B1})}});
  assert.equal(withExt({program: {done: false}}), false);
  assert.equal(withExt({program: {done: true}}), true);
  assert.equal(programReadiness({getContext: () => gl, extensions: {has: () => false, get: () => null}}), null);
});

test('streaming uses each room\'s programs before it mounts, and a room streamed ahead stays undrawn until its mount has settled', () => {
  const src = readFileSync(new URL('../ui/expo/zones.js', import.meta.url), 'utf8');
  const warm = src.slice(src.indexOf('async function warmGraphics'), src.indexOf('async function load('));
  assert.match(warm, /await compileRoom\(zone\.view,camera,scene\);\s*await primeRoom\(zone\.view,signal\);/);
  const mount = src.slice(src.indexOf('doors.mount(id,zone);'), src.indexOf('return zone;', src.indexOf('doors.mount(id,zone);')));
  assert.match(mount, /zone\.releaseHousings=batchArchiveHousings[\s\S]*const held=!zone\.entrance&&pending\.get\(id\)\?\.speculative===true&&walker\.zone!==id;[\s\S]*settleMounted\(zone,held\);/,
    'held only when streamed ahead, after exhibits, doors and housings exist');
  const settle = src.slice(src.indexOf('function settleMounted'), src.indexOf('async function warmGraphics'));
  assert.match(settle, /const hold=held\?zone\.view\.children\.filter\(node=>node\.visible&&!node\.isLight\):\[\];/, 'a held room keeps its lights in the scene');
  assert.match(settle, /reveal\(true\);\s*try\{compiled=compileRoom\(scene,camera,scene\);\}\s*finally\{if\(!zone\.shown\)reveal\(false\);\}/, 'the held parts are compiled');
  assert.match(settle, /warmTextures\([\s\S]*primeRoom\(scene,/);
  assert.match(settle, /\.finally\(\(\)=>\{clearTimeout\(fallback\);show\(\);\}\)/, 'a held room always shows, even when the settle fails');
  assert.match(settle, /setTimeout\(show,HOLD_LIMIT_MS\)/);
  assert.match(settle, /if\(hold\.length&&walker\.zone===zone\.id\)show\(\)/, 'a visitor who walks in sees it at once');
  assert.match(src, /primePrograms\(programs,\{nextFrame:frame,ready:programReady,keep:keepProgram,signal\}\)/);
  assert.match(src, /function release\(zone\) \{\s*zone\.settle\?\.abort\(\);/);
});

test('textures of a mounted room are found in maps and shader uniforms, never render targets, videos or empty images', () => {
  const tex = (extra = {}) => ({isTexture: true, image: {width: 4, height: 4}, ...extra});
  const map = tex(), label = tex(), words = tex(), cube = tex({image: [{width: 2, height: 2}]});
  const pmrem = tex({isRenderTargetTexture: true}), video = tex({isVideoTexture: true}), empty = tex({image: null}), env = tex();
  const nodes = [
    {isMesh: true, material: {map, envMap: env, alphaMap: empty}},
    {isMesh: true, material: [{emissiveMap: label}, {uniforms: {words: {value: words}, probe: {value: cube}, glow: {value: pmrem}, feed: {value: video}, n: {value: 3}}}]},
    {isGroup: true, material: {map: tex()}},
  ];
  const found = texturesOf({traverse: fn => nodes.forEach(fn)});
  assert.deepEqual([...found], [map, label, words, cube]);
});

test('texture uploads are spread by count, texels and time, and stop with the visit', async () => {
  let frame = 0, clock = 0;
  const uploads = [];
  const big = {image: {width: 1024, height: 1024}}, small = () => ({image: {width: 64, height: 64}});
  const list = [big, big, ...Array.from({length: 20}, small)];
  await warmTextures(list, {upload: t => uploads.push(frame), nextFrame: async () => { frame++; }, now: () => clock});
  assert.equal(uploads.length, 22);
  assert.deepEqual(uploads.slice(0, 2), [0, 1], 'a full-size map takes its frame alone');
  const perFrame = new Map(); for (const f of uploads) perFrame.set(f, (perFrame.get(f) || 0) + 1);
  assert([...perFrame.values()].every(n => n <= 8));
  const slow = []; frame = 0;
  await warmTextures([small(), small(), small()], {upload: () => { slow.push(frame); clock += 5; }, nextFrame: async () => { frame++; }, now: () => clock});
  assert.deepEqual(slow, [0, 1, 2], 'an upload that runs past the budget ends the frame');
  const controller = new AbortController(); controller.abort();
  await assert.rejects(warmTextures([small()], {upload: () => {}, nextFrame: async () => {}, signal: controller.signal}), {name: 'AbortError'});
});

test('a used program is pinned once, so Three keeps it when the rooms using it stream out', async () => {
  // Three's releaseProgram destroys a program when usedTimes drops to 0.
  const pin = programPin();
  const program = {program: {}, usedTimes: 2, getUniforms() {}};
  const r = rig([1]);
  await primePrograms([program, program], {...r.opts, settleFrames: 0, keep: pin});
  pin(program);
  assert.equal(program.usedTimes, 3, 'one extra use however often it is primed');
  for (let i = 0; i < 2; i++) program.usedTimes--;   // both rooms unload
  assert.equal(program.usedTimes, 1, 'still alive for the next room that needs it');
});
