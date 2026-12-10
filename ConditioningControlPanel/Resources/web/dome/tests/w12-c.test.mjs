import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

/* VR wave 12, lane C (the dome, "Hypnodrome"): the admins' first notes. Node proves the numbers and the wiring;
 * nothing here can say how any of it looks, reads or flickers inside a headset. */

const here = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.resolve(here, '..', '..');
registerHooks({
  resolve(spec, ctx, next) {
    if (spec.startsWith('/dtrh/')) return { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true };
    return next(spec, ctx);
  },
});
if (!globalThis.window) { const w = new EventTarget(); Object.assign(w, { innerWidth: 1280, innerHeight: 720 }); globalThis.window = w; }
if (!globalThis.document) {
  const el = () => ({ style: { setProperty() {}, removeProperty() {} }, classList: { add() {}, remove() {}, toggle() {}, contains: () => false },
    appendChild(c) { return c; }, setAttribute() {}, addEventListener() {}, removeEventListener() {}, querySelector: () => null });
  globalThis.document = { createElement: el, documentElement: el(), body: el(), addEventListener() {}, querySelectorAll: () => [] };
}

const THREE = await import('../../dtrh/vendor/three/three.module.min.js');
const switches = await import('../../dtrh/engine/xr/switches.js');
const { createDome, ROOM } = await import('../core/state.js');
const FIT = await import('../air/fit.js');
const B = await import('../air/flashbatch.js');
const SUB = await import('../air/subliminal.js');
const { mount } = await import('../air/index.js');

const seeded = (s) => () => ((s = (s * 16807) % 2147483647) / 2147483647);

// ---- item 3: pictures in the face -------------------------------------------------------------------------------

test('item 3: a wash picture is laid whole on the wash canvas, at most maxLongDeg on its long side, inside the canvas', () => {
  const { PICTURE_FIT, WASH_CANVAS, washPictureRect, washRectDeg } = FIT;
  assert.equal(PICTURE_FIT.maxLongDeg, 36);
  for (const [iw, ih] of [[1080, 1920], [1920, 1080], [1000, 1000], [600, 1800], [2400, 600], [3, 2]]) {
    const r = washPictureRect(iw, ih);
    const d = washRectDeg(r);
    const long = Math.max(d.wDeg, d.hDeg);
    assert.ok(long <= PICTURE_FIT.maxLongDeg + 0.3, `${iw}x${ih}: ${long.toFixed(1)} degrees`);
    assert.ok(long >= PICTURE_FIT.maxLongDeg - 1.5, `${iw}x${ih}: uses the room it has (${long.toFixed(1)})`);
    assert.ok(r.x >= 2 && r.y >= 2 && r.x + r.w <= WASH_CANVAS.w - 2 && r.y + r.h <= WASH_CANVAS.h - 2, 'inside the canvas with a clear rim');
    // whole: the shape on the plane ahead keeps the picture's own aspect (tangent ratio), so nothing is cropped
    const tx = Math.tan((d.wDeg / 2) * Math.PI / 180), ty = Math.tan((d.hDeg / 2) * Math.PI / 180);
    assert.ok(Math.abs(tx / ty - iw / ih) / (iw / ih) < 0.03, `${iw}x${ih}: aspect ${(tx / ty).toFixed(3)} against ${(iw / ih).toFixed(3)}`);
  }
  // the old layout, for the record: a 9:16 picture cropped to cover 64 by 38 degrees kept 32 % of its height
  assert.ok((1080 / 1920) / (64 / 38) < 0.34);
});

test('item 3: composeWashPicture draws the whole picture into the fitted box and feathers its edge to transparent', () => {
  const calls = [];
  const ctx = {
    globalCompositeOperation: 'source-over', fillStyle: null,
    clearRect: (...a) => calls.push(['clear', ...a]),
    drawImage: (...a) => calls.push(['draw', ...a]),
    createLinearGradient: (...a) => { const g = { a, stops: [] }; g.addColorStop = (o, c) => g.stops.push([o, c]); return g; },
    fillRect(...a) { calls.push(['fill', this.globalCompositeOperation, this.fillStyle, ...a]); },
  };
  const cv = FIT.composeWashPicture({ naturalWidth: 1080, naturalHeight: 1920 }, (w, h) => ({ width: w, height: h, getContext: () => ctx }));
  assert.ok(cv && cv.width === 512 && cv.height === 288);
  const draw = calls.find((c) => c[0] === 'draw');
  assert.deepEqual(draw.slice(2, 6), [0, 0, 1080, 1920], 'the whole source, never a crop');
  const r = FIT.washPictureRect(1080, 1920);
  assert.deepEqual(draw.slice(6), [r.x, r.y, r.w, r.h]);
  const fills = calls.filter((c) => c[0] === 'fill');
  assert.equal(fills.length, 2);
  for (const f of fills) { assert.equal(f[1], 'destination-in'); assert.equal(f[2].stops[0][1], 'rgba(0,0,0,0)'); assert.equal(f[2].stops.at(-1)[1], 'rgba(0,0,0,0)'); }
  assert.equal(ctx.globalCompositeOperation, 'source-over', 'left as it was found');
  assert.equal(FIT.composeWashPicture(null, () => null), null);
  assert.equal(FIT.composeWashPicture({ naturalWidth: 0, naturalHeight: 0 }, () => ({ getContext: () => ctx })), null);
});

test('item 3: no flash batch picture is larger than the comfortable view or nearer than its nearest', () => {
  let maxLong = 0, minDist = 99;
  for (let seed = 1; seed <= 600; seed++) {
    const r = seeded(seed * 7919);
    for (const choice of ['few', 'some', 'many']) {
      const n = B.batchCount(choice, r);
      const aspects = Array.from({ length: n }, () => 0.5 + 1.5 * r());
      for (const p of B.layoutBatch(aspects, r)) { maxLong = Math.max(maxLong, p.w, p.h); minDist = Math.min(minDist, p.dist); }
    }
  }
  assert.ok(maxLong <= FIT.PICTURE_FIT.maxLongDeg + 1e-9, 'longest ' + maxLong.toFixed(2));
  assert.ok(minDist >= FIT.PICTURE_FIT.nearestM - 1e-9, 'nearest ' + minDist.toFixed(2));
  assert.equal(FIT.capLongDeg(80), FIT.PICTURE_FIT.maxLongDeg);
  assert.equal(FIT.capNearM(0.5), FIT.PICTURE_FIT.nearestM);
});

// ---- the air, mounted (the b-mount bench, trimmed) ----------------------------------------------------------------

function stubCanvas(w, h, log = null) {
  const ctx = {
    font: '10px x', fillStyle: '', strokeStyle: '', globalAlpha: 1, lineWidth: 1, letterSpacing: '0px', globalCompositeOperation: 'source-over',
    measureText(s) { return { width: String(s).length * 6 }; },
    fillText(...a) { if (log) log.push(['text', this.font, ...a]); }, drawImage(...a) { if (log) log.push(['draw', w, h, ...a]); },
    stroke() {}, fill() {}, clearRect() {}, fillRect() {}, strokeRect() {}, strokeText() {},
    createLinearGradient() { return { addColorStop() {} }; }, createRadialGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arcTo() {}, arc() {}, closePath() {}, clip() {}, translate() {}, rotate() {}, scale() {},
    setTransform() {}, resetTransform() {},
    getImageData: () => ({ data: new Uint8ClampedArray(4) }), putImageData() {},
  };
  return { width: w, height: h, getContext: () => ctx };
}
const clock = { t: 1000, now: () => clock.t };

function fakeXr() {
  const subs = { start: new Set(), end: new Set(), frame: new Set(), button: new Set() };
  const rig = new THREE.Group();
  const head = new THREE.PerspectiveCamera(90, 1, 0.05, 100);
  head.position.set(0, ROOM.centreY, 0);
  const headLocked = new THREE.Group(), rigLocked = new THREE.Group();
  rig.add(head); rig.add(headLocked); rig.add(rigLocked);
  const hands = { left: new THREE.Group(), right: new THREE.Group() };
  for (const s of ['left', 'right']) { hands[s].userData.tracked = true; hands[s].userData.speed = 0; rig.add(hands[s]); }
  const targets = [];
  return {
    presenting: true, rig, head, headLocked, rigLocked, hands, targets,
    on(ev, fn) { (subs[ev] || (subs[ev] = new Set())).add(fn); return () => subs[ev].delete(fn); },
    emit(ev, arg) { for (const f of [...(subs[ev] || [])]) f(arg); },
    addRayTarget(t) { targets.push(t); return () => { const i = targets.indexOf(t); if (i >= 0) targets.splice(i, 1); }; },
    haptic() { return 1; },
    subs,
  };
}
function fakeRenderer() {
  const ctrls = [0, 1].map(() => { const g = new THREE.Group(); const line = new THREE.Line(new THREE.BufferGeometry(), new THREE.LineBasicMaterial()); line.scale.z = 2; g.add(line); return g; });
  return { xr: { getController: (i) => ctrls[i] }, ctrls };
}
function fakeMedia() {
  let n = 0;
  return {
    async pick({ kind, count = 1 } = {}) { const r = []; for (let i = 0; i < count; i++) { const id = 'm' + (n++); r.push({ id, kind, url: 'https://ccp.assets/x/' + id + '.png', posterUrl: null, remote: false }); } return r; },
    release() {},
  };
}
async function setup(search = '', { log = null, picture = { naturalWidth: 1080, naturalHeight: 1920, width: 1080, height: 1920 } } = {}) {
  switches._reset(search);
  const scene = new THREE.Scene();
  const world = new THREE.Group();
  scene.add(world);
  const xr = fakeXr();
  scene.add(xr.rig);
  const dome = createDome();
  const cc = (w, h) => stubCanvas(w, h, log);
  const air = await mount({ THREE, renderer: fakeRenderer(), scene, world, xr, dome, media: fakeMedia(), rand: seeded(5),
    wordsRoute: false,
    effectsOptions: { createCanvas: cc, loadImage: (url, done) => done(picture),
      fieldFactory: () => ({ render() {} }), now: clock.now,
      bubbleOptions: { createCanvas: stubCanvas, loadImage: (url, done) => done({ naturalWidth: 256, naturalHeight: 256, width: 256, height: 256 }) } } });
  const run = (sec, dt = 1 / 60) => { for (let t = 0; t < sec; t += dt) { clock.t += dt * 1000; scene.updateMatrixWorld(true); xr.emit('frame', dt); } };
  return { scene, world, xr, dome, air, run };
}

test('item 3, mounted: the glitch and the gif wash show their picture whole, fitted, two metres out and under the bubbles', async () => {
  const log = [];
  const s = await setup('?off=bubbles', { log });
  s.run(0.2);
  const fx = s.air.api.parts.effects;
  const r = FIT.washPictureRect(1080, 1920);
  let n = 0;
  for (const [kind, shell] of [['gifwash', 'gifwash'], ['glitch', 'braindrain']]) {
    for (let i = 0; i < 40 && fx.washBusy(); i++) s.run(0.5);
    s.run(1.2);
    assert.equal(s.air.api.fire(kind), kind);
    await new Promise((res) => setTimeout(res, 0));
    await new Promise((res) => setTimeout(res, 0));
    s.run(0.3);
    n++;
    assert.equal(fx.stats().fitted.washes, n, JSON.stringify(fx.stats().fitted));
    const sh = fx.presenter.world.shells[shell];
    assert.ok(Math.abs(sh.mesh.scale.x * 0.5 - FIT.WASH_FIT.distM) < 1e-9, kind + ' hangs at ' + FIT.WASH_FIT.distM + ' m');
    assert.equal(sh.mesh.renderOrder, FIT.WASH_FIT.renderOrder);
    assert.ok(sh.mesh.renderOrder < 6, 'under the bubbles (6)');
    assert.equal(sh.uniforms.uMapOn.value, 1, kind + ' carries its picture');
    assert.ok(Math.abs(sh.uniforms.uMapScale.value - FIT.WASH_FIT.mapScale) < 1e-9);
    assert.ok(sh.uniforms.uMapFeather.value.x >= 1, 'the layer\'s own fade sits outside the fitted canvas');
  }
  const fittedDraws = log.filter((c) => c[0] === 'draw' && c[1] === 512 && c[2] === 288 && c[4] === 0 && c[6] === 1080);
  assert.ok(fittedDraws.length >= 2, 'the source drawn whole into the fitted box');
  assert.deepEqual(fittedDraws[0].slice(-4), [r.x, r.y, r.w, r.h]);
  assert.equal(fx.presenter.world.shells.pink.mesh.scale.x, 1, 'the pink wash, which carries no picture, stays as it was');
  s.air.dispose();
});

// ---- item 4: subliminal text ---------------------------------------------------------------------------------------

// a font-aware width at 100 px: about 0.72 em a capital, 0.3 em a space (900-weight caps)
const measure100 = (s) => { let w = 0; for (const ch of String(s)) w += ch === ' ' ? 30 : 72; return w; };

test('item 4: a phrase is sized to its length: the whole of it within 30 degrees, short words big, long ones on lines', () => {
  const F = SUB.SUB_FIT;
  const phrases = ['DROP', 'OBEY', 'DEEPER', 'QUIET MIND', 'GOOD GIRLS OBEY', 'you are getting deeper now',
    'empty and obedient and so very happy', 'SUBMISSIVENESS', 'x'.repeat(24) + ' ' + 'y'.repeat(23)];
  const seen = {};
  for (const p of phrases) {
    const L = SUB.phraseLayout(p, measure100);
    seen[p] = L;
    assert.ok(L.spanDeg <= F.maxSpanDeg + 1e-6, `${p}: ${L.spanDeg.toFixed(1)} degrees across`);
    assert.ok(L.blockDeg <= F.maxBlockDeg + 1e-6, `${p}: ${L.blockDeg.toFixed(1)} degrees tall`);
    assert.ok(L.emDeg <= F.maxEmDeg + 1e-9);
    assert.ok(L.lines.length >= 1 && L.lines.length <= F.maxLines);
    assert.equal(L.lines.join(' '), p.trim(), 'nothing dropped or reordered');
    // the drawn lines fit the canvas: the widest within fitPx, the block within its height
    const widestPx = Math.max(...L.lines.map((l) => measure100(l) * L.fontPx / 100));
    assert.ok(widestPx <= SUB.WORD_CANVAS.fitPx + 1, `${p}: ${widestPx.toFixed(0)} px wide on the canvas`);
    assert.ok(L.lines.length * F.lineH * L.fontPx <= SUB.WORD_CANVAS.h - 2 * F.padPx + 1);
    // what one canvas pixel spans times the widest line is the span
    assert.ok(Math.abs(widestPx * L.degPerPx - L.spanDeg) < 0.05);
  }
  assert.ok(seen.DROP.emDeg >= 9.9 && seen.DROP.lines.length === 1, 'a short word stays big: ' + seen.DROP.emDeg);
  assert.ok(seen.OBEY.emDeg >= 9.9, 'and obvious');
  assert.equal(seen['QUIET MIND'].lines.length, 2, 'two words that would fall small on one line take two');
  assert.ok(seen['QUIET MIND'].emDeg >= 8, 'and keep big letters: ' + seen['QUIET MIND'].emDeg);
  // up to about twenty letters the letters stay at least minEmDeg; a longer phrase takes three lines and gives up
  // some size before any of it leaves the 30 degrees
  assert.ok(seen['GOOD GIRLS OBEY'].emDeg >= F.minEmDeg - 1e-9, 'GOOD GIRLS OBEY: ' + seen['GOOD GIRLS OBEY'].emDeg.toFixed(1));
  for (const p of ['you are getting deeper now', 'empty and obedient and so very happy']) {
    assert.equal(seen[p].lines.length, 3, p);
    assert.ok(seen[p].emDeg >= 3.3, `${p}: letters ${seen[p].emDeg.toFixed(1)} degrees on ${seen[p].lines.length} lines`);
  }
  // balanced lines: the two-line break of a four-word phrase is the narrowest widest line
  const s2 = SUB.splitLines(['you', 'are', 'getting', 'deeper'], 2, measure100);
  assert.deepEqual(s2.lines, ['you are', 'getting deeper']);
  // the old quad, for the record: every phrase ran up to 80 degrees across at 1.8 m
  assert.equal(SUB.SUB_LOOK.wordSpanDeg, 80);
  assert.ok(SUB.SUB_LOOK.distanceM >= 2.2 - 1e-9, 'a little further out than 1.8 m');
});

test('item 4, drawn: each line goes on the canvas at the layout\'s size, the quad spans the layout, still nine frames', () => {
  const log = [];
  const ctx = {
    font: '100px x', fillStyle: '', strokeStyle: '', shadowColor: '', shadowBlur: 0, lineWidth: 1, lineJoin: '', textAlign: '', textBaseline: '',
    measureText(s) { const px = parseFloat(String(this.font).split('px')[0].split(' ').pop()) || 100; return { width: measure100(s) * px / 100 }; },
    fillText(t, x, y) { log.push(['fill', this.font, t, x, y]); }, strokeText(t) { log.push(['stroke', t]); },
    clearRect() {}, save() {}, restore() {}, translate() {}, scale() {}, beginPath() {}, arc() {}, fill() {},
    createRadialGradient() { return { addColorStop() {} }; },
  };
  const xr = fakeXr();
  const sub = SUB.createSubliminal({ THREE, renderer: null, xr, createCanvas: (w, h) => ({ width: w, height: h, getContext: () => ctx }),
    now: clock.now, allow: () => true });
  assert.ok(sub.showWord('you are getting deeper now'));
  const L = SUB.phraseLayout('you are getting deeper now', measure100);
  const fills = log.filter((c) => c[0] === 'fill');
  assert.equal(fills.length, 3 * L.lines.length, 'two glow passes and a clean pass, a line each');
  assert.deepEqual(fills.slice(0, L.lines.length).map((c) => c[2]), L.lines);
  assert.ok(fills.every((c) => c[1].includes(L.fontPx + 'px')));
  const ys = fills.slice(0, L.lines.length).map((c) => c[4]);
  for (let i = 1; i < ys.length; i++) assert.ok(Math.abs(ys[i] - ys[i - 1] - L.fontPx * SUB.SUB_FIT.lineH) < 1e-6, 'one line pitch apart');
  const wantW = 2 * SUB.SUB_LOOK.distanceM * Math.tan((SUB.WORD_CANVAS.w * L.degPerPx / 2) * Math.PI / 180);
  assert.ok(Math.abs(sub.mesh.scale.x - wantW) < 1e-6, 'the quad spans the canvas at the layout\'s scale');
  assert.deepEqual(sub.stats().layout.lines, L.lines.length);
  let vis = 0;
  for (let i = 0; i < 14; i++) { clock.t += 1000 / 90; sub.tick(1); if (sub.mesh.visible) vis++; }
  assert.equal(vis, 9, 'as noticeable as before: nine frames by default');
  sub.dispose();
});

// ---- item 5: low-resolution pictures on the back wall ---------------------------------------------------------------

const LR = await import('../feed/lowres.js');
const { createDealer } = await import('../feed/dealer.js');

test('item 5: the rule in numbers, 7 texels a degree of the tile after the cover cut', () => {
  assert.equal(LR.LOWRES.minTpd, 7);
  const tile = { wDeg: 40, hDeg: 46 };   // a default-density tile, its fog overlap in
  assert.equal(LR.leastLongPx(tile), 322, 'a square picture needs 322 px on such a tile');
  assert.equal(LR.fitsTile(300, 300, tile), false, 'a 300 px thumbnail is passed over');
  assert.equal(LR.fitsTile(1080, 1350, tile), true, 'an ordinary phone picture fits');
  // the cover cut is what counts: a wide panorama on a tall tile keeps only its middle
  assert.ok(LR.sourceTpd(1200, 300, tile) < 7, 'a 1200 by 300 strip gives ' + LR.sourceTpd(1200, 300, tile).toFixed(1));
  // the same small picture fits a smaller tile (the top band at density 72 is about 27 degrees)
  assert.equal(LR.fitsTile(300, 300, { wDeg: 27, hDeg: 30 }), true);
  // unknown sizes never hold a deal up
  assert.equal(LR.fitsTile(0, 0, tile), true);
  assert.equal(LR.fitsTile(300, 300, null), true);
});

test('item 5, the dealer: a still too small for its tile is passed over (nothing failed), and taken after four in a row', async () => {
  const sizes = new Map([['small1', [280, 280]], ['small2', [300, 240]], ['small3', [200, 300]], ['small4', [310, 310]], ['small5', [250, 250]]]);
  const loaded = [];
  const tex = () => ({ up: 1, dispose() {} });
  const media = {
    hold() {}, drop() {}, pauseSoft() {}, stats: {},
    sizeOf: (item) => sizes.get(item.id) || null,
    loadStill: async (item, want) => { loaded.push({ id: item.id, allowLow: !!(want && want.allowLow), deg: !!(want && want.deg) }); return { tex: tex(), aspect: 1, maxDim: 512, dispose() {} }; },
  };
  const shows = [];
  const tiles = {
    tiles: [{ cur: { az: 0, el: 0 } }],
    show: (i, t, a, o) => { shows.push(i); }, current: () => null, fading: () => false, replaceCurrent() {},
    patchOf: () => ({ wDeg: 40, hDeg: 46, pa: 40 / 46 }),
  };
  const cut = (id) => ({ asset: { id, domeKind: 'still', item: { id } }, surfaceKey: 's:' + id });
  const queue = ['small2', 'big1'];
  const dfeed = { turn: () => [], swap: () => { const id = queue.shift(); return id ? cut(id) : null; }, peek: () => null };
  const dealer = createDealer({ media, dfeed, shell: null, dome: null, now: () => 0 });
  dealer.bind(tiles);
  const settle = async () => { for (let k = 0; k < 12; k++) await new Promise((r) => setTimeout(r, 0)); };
  dealer.dealPage([cut('small1')], 0, 0, { wave: false });
  await settle();
  assert.deepEqual(loaded.map((l) => l.id), ['big1'], 'the two small ones were passed over before any fetch');
  assert.ok(loaded[0].deg, 'the tile\'s patch rides with the load, so a size first read there is checked too');
  assert.equal(shows.length, 1);
  let st = dealer.stats();
  assert.equal(st.lowres, 2); assert.equal(st.failed, 0, 'nothing counted failed'); assert.equal(st.lowresTaken, 0);
  // a pool of nothing but small pictures still fills the tile: the fifth is taken whatever its size
  queue.length = 0; queue.push('small2', 'small3', 'small4', 'small5');
  loaded.length = 0;
  dealer.dealPage([cut('small1')], 0, 0, { wave: false });
  await settle();
  st = dealer.stats();
  assert.equal(st.lowresTaken, 1);
  assert.deepEqual(loaded.map((l) => [l.id, l.allowLow]), [['small5', true]]);
  dealer.dispose();
});

// ---- item 6: tilt up toward the top of the dome ----------------------------------------------------------------------

const ST = await import('../core/state.js');
const { createMenuState, ROWS } = await import('../menu/state.js');
const { worldPlacement } = await import('../core/dip.js');
const { worldEuler } = await import('../core/turn.js');

test('item 6: the tilt also tips up, down to -TILT_UP_STEPS, and the top of the dome comes down in front', () => {
  const dome = ST.createDome();
  const heard = [];
  dome.on('tilt', (v) => heard.push(v));
  dome.setTilt(-2); dome.setTilt(-99);
  assert.deepEqual(heard, [-2, -ST.TILT_UP_STEPS]);
  assert.ok(Math.abs(dome.tiltRad + ST.TILT_UP_STEPS * ST.TILT_STEP_RAD) < 1e-9);
  dome.setTilt(99);
  assert.equal(dome.tiltStep, ST.TILT_STEPS, 'lying back is as before');
  // where a point of the dome 56 degrees up, straight ahead, ends up at the fullest tilt up: level, in front, and the
  // head stays at the dome's centre
  const rad = -ST.TILT_UP_STEPS * ST.TILT_STEP_RAD;
  const e = worldEuler(rad, 0), p = worldPlacement(rad);
  const el = 56 * Math.PI / 180, R = 6;
  const v = [0, ST.ROOM.centreY + R * Math.sin(el), -R * Math.cos(el)];
  const y = v[1] * Math.cos(e.x) - v[2] * Math.sin(e.x) + p.y, z = v[1] * Math.sin(e.x) + v[2] * Math.cos(e.x) + p.z;
  assert.ok(Math.abs(y) < 1e-6 && z < -5.9, `the top band is ahead at eye level: y ${y.toFixed(3)} z ${z.toFixed(3)}`);
  const c = [0, ST.ROOM.centreY, 0];
  const cy = c[1] * Math.cos(e.x) - c[2] * Math.sin(e.x) + p.y, cz = c[1] * Math.sin(e.x) + c[2] * Math.cos(e.x) + p.z;
  assert.ok(Math.abs(cy) < 1e-9 && Math.abs(cz) < 1e-9, 'the head stays at the centre');
});

test('item 6: the menu\'s Tilt row steps left past level into the up steps, says which way, and the trigger levels it', () => {
  const dome = ST.createDome();
  const m = createMenuState({ dome });
  m.onButton({ hand: 'left', name: 'a', pressed: true }); m.onButton({ hand: 'left', name: 'a', pressed: false });
  m.select(ROWS.findIndex((r) => r.id === 'tilt'));
  const sub = () => m.view().find((r) => r.id === 'tilt').value;
  for (let i = 0; i < 9; i++) m.onStick({ hand: 'left', dir: 'left' });
  assert.equal(dome.tiltStep, -ST.TILT_UP_STEPS);
  assert.equal(sub(), 'up 4 of 4');
  m.onStick({ hand: 'left', dir: 'right' });
  assert.equal(dome.tiltStep, -3);
  m.trigger();
  assert.equal(dome.tiltStep, 0);
  assert.equal(sub(), 'upright');
  for (let i = 0; i < 2; i++) m.onStick({ hand: 'left', dir: 'right' });
  assert.equal(sub(), 'back 2 of 5');
});

// ---- item 10: Hypnodrome ---------------------------------------------------------------------------------------------

test('item 10: every title the dome shows reads Hypnodrome; the address and the file names stay', async () => {
  const fs = await import('node:fs');
  const html = fs.readFileSync(path.join(here, '..', 'index.html'), 'utf8');
  assert.ok(html.includes('<title>Hypnodrome</title>'), 'the document title');
  // wave 9: the note became the title (lower case, as the lobby writes it) with a fill line under it
  assert.ok(html.includes('<div id="note-title">hypnodrome</div>'), 'the title on the flat page');
  assert.ok(!html.includes('<title>FYP dome</title>'));
  const card = await import('../presets/card.js');
  const { NICHE_COPY } = await import('../../dtrh/engine/xr/ui/nicheCard.js');
  assert.equal(NICHE_COPY.title, 'pick your niche', 'the kit\'s own card is untouched (the Descent keeps its words)');
  assert.equal(card.CARD_TITLE, 'Hypnodrome: pick your niche');
  const drawn = [];
  const ctx = { save() {}, restore() {}, fillText(t) { drawn.push(t); }, measureText: (t) => ({ width: String(t).length * 10 }),
    set font(v) {}, get font() { return ''; }, set fillStyle(v) {}, set shadowColor(v) {}, set shadowBlur(v) {}, set textAlign(v) {},
    set textBaseline(v) {}, set globalAlpha(v) {}, get globalAlpha() { return 1; } };
  card.WR.drawLine(ctx, NICHE_COPY.title, 0, 0, { px: 20, align: 'center', maxW: 2000 });
  card.WR.drawLine(ctx, 'Trance', 0, 0, { px: 20, maxW: 2000 });
  assert.ok(drawn.includes('Hypnodrome: pick your niche'), JSON.stringify(drawn));
  assert.ok(drawn.includes('Trance'), 'every other line as it was');
  const menu = await import('../menu/index.js');
  assert.equal(menu.MENU_TITLE, 'Hypnodrome');
});

// ---- item 8: aim after an app switch ----------------------------------------------------------------------------------

const IR = await import('../core/inputResync.js');

/** three.js r169's slot bookkeeping, as the vendored three.module.min.js has it (function P), on fake controllers. */
function fakeThreeXr() {
  const mk = () => { const L = {}; return { L, addEventListener(t, f) { (L[t] ||= []).push(f); }, removeEventListener(t, f) { L[t] = (L[t] || []).filter((x) => x !== f); },
    dispatch(t, data) { for (const f of L[t] || []) f({ type: t, data }); } }; };
  const ctl = [mk(), mk()];
  const x = [];
  const onChange = (t) => {
    for (const n of t.removed) { const i = x.indexOf(n); if (i >= 0) { x[i] = null; ctl[i].dispatch('disconnected', n); } }
    for (const n of t.added) {
      let i = x.indexOf(n);
      if (i === -1) {
        for (let k = 0; k < ctl.length; k++) { if (k >= x.length) { x.push(n); i = k; break; } if (x[k] === null) { x[k] = n; i = k; break; } }
        if (i === -1) break;
      }
      ctl[i].dispatch('connected', n);
    }
  };
  const session = { visibilityState: 'visible', inputSources: [], dispatchEvent(e) { onChange(e); return true; } };
  const browser = (added, removed) => {   // the browser's own change: the list first, then the event
    session.inputSources = session.inputSources.filter((s) => !removed.includes(s)).concat(added);
    onChange({ added, removed });
  };
  return { ctl, x, session, browser };
}
const src = (hand) => ({ handedness: hand, targetRayMode: 'tracked-pointer', gamepad: {} });

test('item 8: three.js drops controllers handed back before the old ones leave, and the resync connects them again', () => {
  const T = fakeThreeXr();
  const r = IR.createInputResync({ controllers: T.ctl, getSession: () => T.session });
  const L1 = src('left'), R1 = src('right');
  T.browser([L1, R1], []);
  assert.deepEqual(r.held, [L1, R1]);
  assert.equal(r.check(1), false, 'nothing to do while the slots match the session');
  // the app switch: blurred, then the controllers come back as new objects, announced before the old ones leave
  T.session.visibilityState = 'visible-blurred';
  const L2 = src('left'), R2 = src('right');
  T.browser([L2, R2], []);
  T.browser([], [L1, R1]);
  assert.deepEqual(T.x, [null, null], 'the bug: both slots empty while the session lists two controllers');
  assert.equal(r.check(1), false, 'never while blurred');
  T.session.visibilityState = 'visible';
  assert.equal(r.check(1), true);
  assert.deepEqual(T.x, [L2, R2], 'both controllers are in their slots again');
  assert.deepEqual(r.held, [L2, R2]);
  assert.equal(r.check(1), false, 'and it settles');
  assert.equal(r.stats().resyncs, 1);
  r.dispose();
});

test('item 8: a stale source three never let go is taken out, hands never push a held controller out, the rate is capped', () => {
  const T = fakeThreeXr();
  const r = IR.createInputResync({ controllers: T.ctl, getSession: () => T.session });
  const L1 = src('left'), R1 = src('right');
  T.browser([L1, R1], []);
  // the browser drops the old right controller from its list without a 'removed' event, and adds a new one
  const R2 = src('right');
  T.session.inputSources = [L1];
  T.browser([R2], []);
  assert.deepEqual(T.x, [L1, R1], 'the new one was dropped, the stale one kept');
  assert.equal(r.check(0.2), false, 'not before half a second');
  assert.equal(r.check(0.4), true);
  assert.deepEqual(T.x, [L1, R2]);
  // both controllers held and two tracked hands listed as well: nothing moves
  const H1 = { ...src('left'), hand: {} }, H2 = { ...src('right'), hand: {} };
  T.browser([H1, H2], []);
  assert.deepEqual(T.x, [L1, R2]);
  assert.equal(r.check(1), false);
  assert.deepEqual(IR.resyncPlan([null, null], [H1, L1, { targetRayMode: 'screen' }]).added, [L1, H1], 'controllers first, no screen taps');
  r.dispose();
});

// ---- item 7: flicker near flashes: the draw stack round the flash pictures ----------------------------------------------

test('item 7: the flash pictures draw at an order no other layer shares, over the tiles and steam, and never depth test', async () => {
  const TILES = await import('../shell/tiles.js');
  const s = await setup('');
  s.run(0.3);
  for (const k of ['flash', 'gifwash', 'spiral']) { s.air.api.fire(k); await new Promise((r) => setTimeout(r, 0)); await new Promise((r) => setTimeout(r, 0)); s.run(0.4); }
  const meshes = [];
  s.scene.traverse((o) => { if (o.isMesh || o.isPoints || o.isLine) meshes.push(o); });
  const batch = meshes.find((m) => m.name === 'dome-flash-batch');
  assert.ok(batch, 'the flash batch is in the scene');
  assert.equal(batch.material.depthTest, false, 'a flash picture never depth tests, so it cannot fight a tile or the steam');
  assert.equal(batch.material.depthWrite, false);
  const shared = meshes.filter((m) => m !== batch && m.renderOrder === batch.renderOrder);
  assert.deepEqual(shared.map((m) => m.name), [], 'no other layer at the flash pictures\' order');
  // the shell's orders (tiles, the depth copy, the steam: shell/tiles.js and shell/fog.js) all sit below it
  const shellMax = Math.max(TILES.REST_ORDER.to, TILES.HERO_ORDER, -41, -110, -45, -20);
  assert.ok(batch.renderOrder > shellMax);
  // every tie left in the air is harmless: the same order only for additive layers (the sum is the same either way) or
  // for layers on one spot (three.js then keeps their creation order, frame after frame)
  const byOrder = new Map();
  for (const m of meshes) { if (!byOrder.has(m.renderOrder)) byOrder.set(m.renderOrder, []); byOrder.get(m.renderOrder).push(m); }
  const additive = (m) => m.material && (m.material.blending === THREE.AdditiveBlending
    || (m.material.blending === THREE.CustomBlending && m.material.blendDst === THREE.OneFactor));
  const P = new THREE.Vector3(), Q = new THREE.Vector3();
  for (const [order, list] of byOrder) {
    const plain = list.filter((m) => !additive(m) && m.material && m.material.transparent);
    for (let i = 1; i < plain.length; i++) {
      plain[0].getWorldPosition(P); plain[i].getWorldPosition(Q);
      assert.ok(P.distanceTo(Q) < 1e-6, `order ${order}: ${plain[0].name} and ${plain[i].name} share it from different spots`);
    }
  }
  s.air.dispose();
});

// ---- item 9: slow fill on a Quest 2 / Wolvic ----------------------------------------------------------------------------

test('item 9: the manifest and the pool\'s first answer are asked for together, the manifest first as before', async () => {
  const WH = await import('../core/webhost.js');
  const { createMedia } = await import('../feed/media.js');
  const asks = [], open = [];
  let release = null;
  const gate = new Promise((r) => { release = r; });
  const savedFetch = globalThis.fetch;
  globalThis.fetch = async (url) => {
    asks.push(url); open.push(url);
    await gate;
    if (url === '/__media/manifest.json') return { ok: true, json: async () => ({ images: [], videos: [] }) };
    return { ok: true, json: async () => ({ images: [], videos: [], seq: 1, state: { live: true, asked: ['hypno'] } }) };
  };
  const savedWin = globalThis.window;
  delete globalThis.window; WH.resetDomeHost();
  try {
    const media = createMedia({ THREE, renderer: {}, search: '?niches=hypno' });
    const done = media.load();
    await new Promise((r) => setTimeout(r, 0));
    assert.equal(open.length, 2, 'both requests are out before either answers: ' + JSON.stringify(asks));
    assert.equal(asks[0], '/__media/manifest.json');
    release();
    await done;
    assert.equal(media.stats.pool.fetched, 1);
  } finally { globalThis.fetch = savedFetch; globalThis.window = savedWin; WH.resetDomeHost(); }
});

test('item 9: a browser that ignores the resize options still gets the still at the size asked for, drawn down', async () => {
  const WH = await import('../core/webhost.js');
  const { createMedia } = await import('../feed/media.js');
  const png = new ArrayBuffer(32); const v = new DataView(png);
  v.setUint32(0, 0x89504e47); v.setUint32(4, 0x0d0a1a0a); v.setUint32(8, 13); v.setUint32(12, 0x49484452);
  v.setUint32(16, 3000); v.setUint32(20, 2000);
  const saved = { fetch: globalThis.fetch, cib: globalThis.createImageBitmap, oc: globalThis.OffscreenCanvas, win: globalThis.window };
  const bitmaps = [];
  globalThis.fetch = async () => ({ ok: true, headers: { get: () => 'image/png' }, arrayBuffer: async () => png });
  // a Gecko-like createImageBitmap: the crop and flip are honoured, resizeWidth and resizeHeight are not
  globalThis.createImageBitmap = async (src, ...rest) => {
    const crop = rest.length >= 4 ? rest.slice(0, 4) : null;
    const w = crop ? crop[2] : (src.width || 3000), h = crop ? crop[3] : (src.height || 2000);
    const b = { width: w, height: h, closed: false, close() { this.closed = true; } };
    bitmaps.push(b);
    return b;
  };
  globalThis.OffscreenCanvas = class { constructor(w, h) { this.width = w; this.height = h; }
    getContext() { return { drawImage() {}, imageSmoothingEnabled: false, imageSmoothingQuality: 'low' }; } };
  delete globalThis.window; WH.resetDomeHost();
  try {
    const media = createMedia({ THREE, renderer: {} });
    const s = await media.loadStill({ id: 'p1', url: '/p1.png', kind: 'still' }, 768);
    assert.equal(s.w, 768); assert.equal(s.h, 512);
    assert.equal(media.stats.resizeIgnored, 1);
    assert.ok(bitmaps.slice(0, -1).every((b) => b.closed), 'the full-size bitmaps are let go');
    assert.ok(media.stats.gifDecoder === 'native' || media.stats.gifDecoder === 'script');
    s.dispose();
  } finally {
    globalThis.fetch = saved.fetch; globalThis.createImageBitmap = saved.cib; globalThis.OffscreenCanvas = saved.oc;
    globalThis.window = saved.win; WH.resetDomeHost();
  }
});
