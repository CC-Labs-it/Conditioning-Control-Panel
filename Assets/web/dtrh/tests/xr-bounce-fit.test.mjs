import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

/* Wave 10, lane X: the headset's bouncing text shows every pack's thoughts whole. game/xrPayload.js draws the phrase
 * on its own wide canvas at a font size fitted to it (fitBounce, the way fitSubWord fits the subliminal word) and
 * breaks it onto two lines at a space when one line would put the letters under the kit's legibility floor, under all
 * three `text` looks (plaque, stack, flat). Proven with a measure that is wider than the real heavy font (so the real
 * font only has more room), the vendored three.js scene graph, a fake session and a stub canvas that records every
 * string drawn; nothing here can say how a phrase reads inside a headset. */

const here = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.join(here, '..', '..');
const threeUrl = pathToFileURL(path.join(here, '..', '..', 'vendor', 'three', 'three.module.min.js')).href;
registerHooks({
  resolve(spec, ctx, next) {
    if (spec === 'three') return next(threeUrl, ctx);
    if (spec.startsWith('/dtrh/')) return next(pathToFileURL(path.join(webRoot, spec)).href, ctx);
    return next(spec, ctx);
  },
});

const store = new Map();
globalThis.localStorage = { getItem: (k) => (store.has(k) ? store.get(k) : null), setItem: (k, v) => store.set(k, String(v)), removeItem: (k) => store.delete(k) };
const fakeWindow = new EventTarget();
Object.assign(fakeWindow, { innerWidth: 1280, innerHeight: 720, localStorage: globalThis.localStorage });
globalThis.window = fakeWindow;
globalThis.requestAnimationFrame = () => 0;
globalThis.cancelAnimationFrame = () => {};

const THREE = await import('three');
const sw = await import('../engine/xr/switches.js');
const T3 = await import('../engine/xr/text/text3d.js');
const { createXrPayload, LAYOUT, BOUNCE_WORD, fitBounce, SUB_WORD } = await import('../game/xrPayload.js');
const { PACKS } = await import('../webhost/packs.js');
const kit = await import('../engine/xr/ui/index.js');
const F = await import('../engine/xr/fx/index.js');

const EM_DEG = F.vminToDeg(LAYOUT.bounce.wordVmin);
const ELLIPSIS = '…';

// A heavy upper-case face is about 0.72 em a letter; this measure says 0.8 (W and M 1.0, I and space narrower), wider
// than the real one, so a phrase that fits here fits in the browser too.
const glyphEm = (ch) => (ch === ' ' ? 0.3 : ch === "'" ? 0.3 : /[IJ1]/.test(ch) ? 0.45 : /[WM]/.test(ch) ? 1.0 : 0.8);
const wideMeasure = (s, px) => [...String(s)].reduce((a, ch) => a + glyphEm(ch) * px, 0);
const spaced = (s, px) => wideMeasure(s, px) + BOUNCE_WORD.letterSpacing * px * s.length;
const norm = (s) => String(s).replace(/\s+/g, ' ').trim();

test('the table is in reach: six packs, each with thoughts, the longest about 32 characters', () => {
  assert.equal(PACKS.length, 6);
  for (const p of PACKS) assert.ok(Array.isArray(p.thoughts) && p.thoughts.length, p.id);
  const longest = Math.max(...PACKS.flatMap((p) => p.thoughts.map((t) => t.length)));
  assert.ok(longest >= 24 && longest <= 40, `longest thought ${longest}`);
});

test('every thought of every pack fits whole: one or two lines, never under the legibility floor, never cut', () => {
  const room = BOUNCE_WORD.canvasW - 2 * BOUNCE_WORD.marginPx;
  const roomH = BOUNCE_WORD.canvasH - 2 * BOUNCE_WORD.marginPx;
  let twoLine = 0, total = 0;
  for (const p of PACKS) {
    for (const t of p.thoughts) {
      total++;
      const f = fitBounce(wideMeasure, t, EM_DEG);
      const where = `${p.id}: "${t}"`;
      assert.equal(f.lines.join(' '), norm(t), `${where} comes back whole`);
      assert.ok(!f.lines.some((l) => l.includes(ELLIPSIS)), `${where} has no ellipsis`);
      assert.ok(f.lines.length === 1 || f.lines.length === 2, where);
      if (f.lines.length === 2) twoLine++;
      assert.ok(f.px >= BOUNCE_WORD.legiblePx, `${where} drawn at ${f.px} px, floor ${BOUNCE_WORD.legiblePx}`);
      assert.ok(f.px <= BOUNCE_WORD.textPx, where);
      for (const l of f.lines) assert.ok(spaced(l, f.px) <= room, `${where} line "${l}" fits the canvas`);
      assert.ok(f.lines.length * f.px * BOUNCE_WORD.lineGap <= roomH, `${where} fits the canvas height`);
      assert.ok(f.widthDeg <= BOUNCE_WORD.maxWidthDeg + 1e-9, `${where} ${f.widthDeg.toFixed(1)} deg wide`);
      assert.ok(Math.abs(f.emDeg - EM_DEG) < 1e-9, `${where} keeps the 6vmin em in view`);
    }
  }
  assert.ok(total > 60, `${total} thoughts walked`);
  assert.ok(twoLine > 0, 'the long ones break onto two lines');
});

test('BAMBI FREEZE (the owner saw "BAMBI F...") is one whole line at full size', () => {
  const f = fitBounce(wideMeasure, 'BAMBI FREEZE', EM_DEG);
  assert.deepEqual(f.lines, ['BAMBI FREEZE']);
  assert.ok(f.px >= 90, `drawn at ${f.px} px of ${BOUNCE_WORD.textPx}`);
  assert.ok(Math.abs(f.emDeg - EM_DEG) < 1e-9, 'and as tall in view as every other phrase');
});

test('a long phrase breaks at the space that keeps the halves closest, and a short one never breaks', () => {
  const f = fitBounce(wideMeasure, "BAMBI DOES AS SHE'S TOLD AND OBEYS", EM_DEG);
  assert.equal(f.lines.length, 2);
  const [a, b] = f.lines.map((l) => spaced(l, 100));
  const words = "BAMBI DOES AS SHE'S TOLD AND OBEYS".split(' ');
  let best = Infinity;
  for (let i = 1; i < words.length; i++) best = Math.min(best, Math.max(spaced(words.slice(0, i).join(' '), 100), spaced(words.slice(i).join(' '), 100)));
  assert.ok(Math.abs(Math.max(a, b) - best) < 1e-6);
  assert.deepEqual(fitBounce(wideMeasure, 'DROP', EM_DEG).lines, ['DROP']);
});

test('a phrase with no space or too long for two lines is drawn smaller, never cut', () => {
  const long = 'A'.repeat(40);
  const f = fitBounce(wideMeasure, long, EM_DEG);
  assert.deepEqual(f.lines, [long]);
  assert.ok(f.px < BOUNCE_WORD.legiblePx && f.px >= 1);
  assert.ok(f.widthDeg <= BOUNCE_WORD.maxWidthDeg + 1e-9, 'and smaller in view instead of running wide');
  const huge = Array.from({ length: 20 }, () => 'WORDS').join(' ');
  const g = fitBounce(wideMeasure, huge, EM_DEG);
  assert.equal(g.lines.join(' '), huge);
  assert.deepEqual(fitBounce(wideMeasure, '', EM_DEG).lines, ['']);
});

test('the other word panels keep their size: the subliminal word is untouched', () => {
  assert.equal(SUB_WORD.canvasW, 1024); assert.equal(SUB_WORD.canvasH, 320); assert.equal(SUB_WORD.textPx, 160);
  assert.equal(LAYOUT.bounce.wordVmin, 0.06, 'the bounce keeps the DOM 6vmin');
  assert.equal(LAYOUT.freeze.wordVmin, 0.12);
});

// ---- through the presenter, as the headset draws it ----
function recordingCanvas(w, h) {
  const drawn = [];
  const ctx = {
    font: '10px x', fillStyle: '', strokeStyle: '', globalAlpha: 1, lineWidth: 1, letterSpacing: '0px', textAlign: 'left', textBaseline: 'alphabetic',
    shadowColor: '', shadowBlur: 0, shadowOffsetY: 0, drawn,
    measureText(s) {
      const px = Number((/(\d+)px/.exec(this.font) || [0, 10])[1]);
      const width = wideMeasure(s, px);
      return { width, actualBoundingBoxLeft: width / 2, actualBoundingBoxRight: width / 2, actualBoundingBoxAscent: 0.36 * px, actualBoundingBoxDescent: 0.36 * px };
    },
    fillText(s, x, y) { drawn.push({ s: String(s), font: this.font, x, y }); },
    drawImage() {}, stroke() {}, fill() {}, clearRect() { drawn.length = 0; }, fillRect() {}, strokeRect() {},
    createLinearGradient() { return { addColorStop() {} }; }, createRadialGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arcTo() {}, arc() {}, closePath() {}, clip() {}, translate() {}, rotate() {},
  };
  return { width: w, height: h, getContext: () => ctx };
}
function fakeXr() {
  const subs = { start: new Set(), end: new Set(), frame: new Set() };
  const rig = new THREE.Group(), head = new THREE.Group(), headLocked = new THREE.Group(), rigLocked = new THREE.Group();
  rig.add(head, headLocked, rigLocked);
  return { offered: true, presenting: false, rig, head, headLocked, rigLocked,
    on(ev, fn) { subs[ev].add(fn); return () => subs[ev].delete(fn); }, emit(ev, a) { for (const f of [...subs[ev]]) f(a); }, addRayTarget() { return () => {}; } };
}
function payload() {
  const c = { t: 1000, now: () => c.t };
  const xr = fakeXr();
  const p = createXrPayload({ THREE, kit, xr, now: c.now, loadImage: (u, done) => done(null), createCanvas: recordingCanvas,
    fieldFactory: (canvas) => ({ canvas, gl: null, render() {} }), motion: () => 'full', accent: '#ff69b4' });
  const run = (ms, hz = 72) => { const dt = 1000 / hz; for (let t = 0; t < ms; t += dt) { c.t += dt; p.tick(dt / 1000); } };
  return { p, xr, c, run };
}
const named = (root, name) => { const out = []; root.traverse((o) => { if (o.name === name) out.push(o); }); return out; };

for (const look of ['plaque', 'stack', 'flat']) {
  test(`text ${look}: every thought of every pack is drawn whole on the bounce panel, and its body frames all of it`, () => {
    sw._reset(`?opt=text:${look}`); T3._resetText3d(); store.clear();
    const { p, xr, run } = payload();
    p.mount();
    let id = 0;
    for (const pk of PACKS) {
      for (const t of pk.thoughts) {
        id++;
        p.handle('bounce', { id, text: t, x: 40, y: 40, vx: 14, vy: 12, durMs: 8000 });
        run(120);
        const b = p.state.bounces.find((x) => x.active && x.id === id);
        assert.ok(b && b.panel, `${pk.id} "${t}" is up`);
        const strings = b.panel.ctx.drawn.map((d) => d.s);
        const where = `${pk.id} "${t}" (${look})`;
        assert.ok(!strings.some((s) => s.includes(ELLIPSIS)), `${where}: drawn ${JSON.stringify(strings)}`);
        // each line is drawn (twice: the glow pass and the face), and the lines give the phrase back
        const lines = [...new Set(strings)];
        assert.equal(lines.join(' '), norm(t), where);
        assert.equal(lines.length, b.fit.lines.length);
        // the em is the DOM's 6vmin in view whatever size it is drawn at: scale x px / 48 / d = em in radians-ish
        const emDeg = (b.panel.mesh.scale.x * b.fit.px / kit.LEGIBILITY.texelsPerDeg) / LAYOUT.bounce.distanceM;
        assert.ok(Math.abs(emDeg - EM_DEG) < 1e-6, `${where}: em ${emDeg.toFixed(3)} deg`);
        const bodies = named(xr.rigLocked, 'xr-text3d');
        if (look === 'flat') assert.equal(bodies.length, 0);
        else {
          assert.ok(bodies.length >= 1, where);
          const body = b.body;
          const u = body.uniforms;
          // the body's face spans the drawn box: its half size in canvas px covers every line's width and both lines
          const halfW = u.uHalf.value.x * body.em, halfH = u.uHalf.value.y * body.em;
          const widest = Math.max(...b.fit.lines.map((l) => wideMeasure(l, b.fit.px)));
          assert.ok(2 * halfW >= widest - 1e-6, `${where}: plaque ${Math.round(2 * halfW)} px over ${Math.round(widest)} px of letters`);
          assert.ok(2 * halfH >= b.fit.lines.length * 0.72 * b.fit.px - 1e-6, `${where}: tall enough for ${b.fit.lines.length} line(s)`);
          assert.ok(u.uHalf.value.x < 12 && u.uHalf.value.y < 12, 'inside the shared geometry bounds');
        }
        p.handle('bounceEnd', { id });
        run(500);
      }
    }
    p.unmount();
    assert.equal(xr.rigLocked.children.length, 0, 'nothing left in the rig');
    sw._reset('');
  });
}
