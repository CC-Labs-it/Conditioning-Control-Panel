// node --test dome/cut/tests/levels-pills.test.mjs   lane LEVELS (round 10): the difficulty in the picker. A row of three
// pills (easy, medium, hard) under the mode row, shown only when the mode is play and never in record mode, remembered
// the way the length is, set on the contract with cut.setDifficulty before each start (no reload), and the end card
// naming it beside the score. The pure rules, the panel on the real UI kit, and the stream lane mounted in node.
import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';
import { createCut, DIFFICULTIES } from '../core/contract.js';
import { readDiff, recallDiff, storeDiff, DIFF_KEY, DIFF_PILLS, diffShown, diffForRun } from '../stream/flow.js';

function stubCanvas(w = 1, h = 1) {
  const texts = [];
  const ctx = {
    texts, font: '10px x', fillStyle: '', strokeStyle: '', lineWidth: 1, globalAlpha: 1, textAlign: 'left', textBaseline: 'alphabetic',
    shadowColor: '', shadowBlur: 0, shadowOffsetY: 0, filter: 'none', letterSpacing: '0px',
    measureText(s) { const px = Number((/(\d+)px/.exec(this.font) || [0, 10])[1]); return { width: String(s).length * px * 0.55 }; },
    fillText(s, x, y) { texts.push({ s: String(s), x, y, font: this.font }); }, strokeText() {}, drawImage() {}, stroke() {}, fill() {}, clearRect() { texts.length = 0; }, fillRect() {},
    createLinearGradient() { return { addColorStop() {} }; }, createRadialGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arc() {}, arcTo() {}, closePath() {}, clip() {}, translate() {}, rotate() {}, scale() {}, setTransform() {},
    roundRect() {},
  };
  return { width: w, height: h, getContext: () => ctx, style: {} };
}
const memStore = () => { const m = new Map(); return { getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => m.set(k, String(v)), m }; };
const here = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.resolve(here, '..', '..', '..');
registerHooks({ resolve(spec, ctx, next) { return spec.startsWith('/dtrh/') ? { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true } : next(spec, ctx); } });

test('the difficulty is read, remembered the way the length is, shown in play only, and a take is always easy', () => {
  assert.deepEqual([...DIFF_PILLS], [...DIFFICULTIES]);
  assert.deepEqual([...DIFF_PILLS], ['easy', 'medium', 'hard']);
  assert.equal(readDiff('Hard'), 'hard');
  assert.equal(readDiff('insane'), undefined);
  assert.equal(readDiff(null), undefined);
  const s = memStore();
  assert.equal(recallDiff(s), undefined);
  storeDiff(s, 'medium');
  assert.equal(s.m.get(DIFF_KEY), 'medium');
  storeDiff(s, 'nonsense');
  assert.equal(recallDiff(s), 'medium', 'an unknown pick is never stored');
  assert.equal(recallDiff(null), undefined);
  assert.equal(diffShown('play'), true);
  for (const m of ['watch', 'deeper', 'bubbles']) assert.equal(diffShown(m), false, m);
  assert.equal(diffShown('play', true), false, 'record mode');
  assert.equal(diffForRun('hard', false), 'hard');
  assert.equal(diffForRun('hard', true), 'easy');
  assert.equal(diffForRun('nonsense', false), 'easy');
});

// ---------------------------------------------------------------- the panels on the real kit, with real three.js
const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const kit = await import('../../../dtrh/engine/xr/ui/index.js');
const { createPickPanel, createDonePanel, COPY } = await import('../stream/panels.js');
const none = () => {};
const uvOf = (p, w) => ({ x: (w.x + w.w / 2) / p.width, y: 1 - (w.y + w.h / 2) / p.height });
const press = (p, w, id = 1) => { const uv = new THREE.Vector2(uvOf(p, w).x, uvOf(p, w).y); p.onRay({ phase: 'down', uv, pointerId: id }); p.onRay({ phase: 'up', uv, pointerId: id }); };
const textsOf = (p) => { p.update(performance.now() + 1e6); return p.ctx ? p.ctx.texts : []; };

test('the picker: a difficulty row under the mode row in play, hidden in watch and deeper and while recording', () => {
  const got = [];
  const pk = createPickPanel({ THREE, kit, createCanvas: stubCanvas, onPick: none, onLen: none, onRoll: none, onFree: none, onMode: none, onDiff: (d) => got.push(d) });
  const card = [{ id: '1', title: 'One', duration: 135, pageUrl: 'p1' }];
  pk.show({ cards: card, lengths: [null], len: null, mode: 'play', diff: 'medium' });
  assert.equal(pk.diffPills.length, 3);
  assert.ok(pk.diffPills.every((b) => b.visible));
  assert.ok(pk.diffPills[0].y > pk.modePills[0].y, 'under the mode row');
  assert.equal(pk.diffPills[1].props.primary, true, 'the difficulty in force is lit');
  assert.equal(pk.diffPills[0].props.primary, false);
  press(pk.panel, pk.diffPills[2]);
  assert.deepEqual(got, ['hard']);
  for (const mode of ['watch', 'deeper']) {
    pk.show({ cards: card, lengths: [null], len: null, mode, diff: 'hard', lit: { deeper: true } });
    assert.ok(pk.diffPills.every((b) => !b.visible), mode + ': no difficulty row');
    press(pk.panel, pk.diffPills[0]);
    assert.deepEqual(got, ['hard'], mode + ': a hidden pill takes no press');
  }
  const rec = createPickPanel({ THREE, kit, createCanvas: stubCanvas, onPick: none, onLen: none, onRoll: none, onFree: none, onMode: none, onDiff: none, onRecord: none, recording: true });
  rec.show({ cards: card, lengths: [null], len: null, mode: 'play' });
  assert.ok(rec.diffPills.every((b) => !b.visible), 'record mode: a take is always easy');
  const noDiff = createPickPanel({ THREE, kit, createCanvas: stubCanvas, onPick: none, onLen: none, onRoll: none, onFree: none, onMode: none });
  assert.equal(noDiff.diffPills.length, 0);
  assert.ok(noDiff.height < pk.height, 'the panel grows by the one row only with the pills');
  // a press on a card still starts the video (one press)
  let picked = -1;
  const one = createPickPanel({ THREE, kit, createCanvas: stubCanvas, onPick: (i) => { picked = i; }, onLen: none, onRoll: none, onFree: none, onMode: none, onDiff: none });
  one.show({ cards: card, lengths: [null], len: null, mode: 'play' });
  press(one.panel, one.cells[0].b);
  assert.equal(picked, 0);
});

test('the end card names the difficulty beside the score in small letters, and a theater card does not', () => {
  const done = createDonePanel({ THREE, kit, createCanvas: stubCanvas, onAgain: none, onAnother: none });
  done.set({ title: 'One', score: 4200, best: 12, difficulty: 'hard' });
  const t = textsOf(done.panel);
  const score = t.find((x) => x.s === '4200'), word = t.find((x) => x.s === 'hard');
  assert.ok(score && word, 'both drawn: ' + t.map((x) => x.s).join(' | '));
  assert.ok(word.x > score.x, 'beside the score, to its right');
  const px = (f) => Number((/(\d+)px/.exec(f) || [0, 0])[1]);
  assert.ok(px(word.font) < px(score.font) / 2, 'small letters');
  done.set({ theater: 'watch', difficulty: null, score: 0 });
  assert.equal(textsOf(done.panel).some((x) => x.s === 'hard'), false);
  assert.ok(COPY.difficulty === 'difficulty');
});

// ---------------------------------------------------------------- the stream lane mounted in node
test('the stream lane: the pick is remembered, the row follows the mode pill, setDifficulty runs at the start with no reload', async () => {
  const store = memStore();
  store.setItem(DIFF_KEY, 'medium');
  const listeners = [];
  globalThis.window = { localStorage: store, addEventListener: (...a) => listeners.push(a), removeEventListener() {} };
  globalThis.document = { createElement: () => stubCanvas() };
  globalThis.Image = class { constructor() { this.onload = null; this.src = ''; } };
  globalThis.location = { search: '', pathname: '/dome/cut/', assign() { throw new Error('no reload, ever'); } };
  const was = { fetch: globalThis.fetch, error: console.error };
  const errors = [];
  console.error = (...a) => { errors.push(a.map(String).join(' ')); };
  globalThis.fetch = async (url) => {
    const u = String(url);
    if (u.startsWith('/__cut/pool.json')) return { ok: true, status: 200, json: async () => ({ videos: [{ id: '100', title: 'Video One', pageUrl: 'p100', duration: 135, mark: 'strong', picked: true }] }) };
    if (u.startsWith('/__cut/tracks.json')) return { ok: true, status: 200, json: async () => ({ tracks: [{ id: '100', title: 'track one', length: 135, author: null }] }) };
    return { ok: false, status: 503, json: async () => ({ error: 'offline in a test' }) };
  };
  try {
    const { mount } = await import('../stream/index.js');
    const cut = createCut();
    const seen = [];
    cut.on('difficulty', (d) => seen.push(d.difficulty));
    const field = new THREE.Group();
    const canvas = { getBoundingClientRect: () => ({ left: 0, top: 0, width: 100, height: 100 }), addEventListener() {}, removeEventListener() {}, style: {} };
    const camera = new THREE.PerspectiveCamera();
    const h = await mount({ THREE, renderer: { domElement: canvas }, scene: field, field, xr: null, cut, boot: { activeCamera: () => camera }, params: new URLSearchParams('') });
    let st = h.api.state();
    assert.equal(st.phase, 'pick');
    assert.equal(st.diff, 'medium', 'remembered');
    assert.equal(st.mode, 'play');
    assert.equal(st.diffRow, true, 'shown with the play pill');
    h.frame(1 / 60);
    assert.equal(h.api.setDiff('hard'), 'hard');
    assert.equal(store.getItem(DIFF_KEY), 'hard');
    h.api.setMode('watch');
    assert.equal(h.api.state().diffRow, false, 'hidden with the watch pill');
    h.api.setMode('play');
    assert.equal(h.api.state().diffRow, true);
    assert.equal(cut.difficulty, 'easy', 'nothing set until a start');
    assert.ok(h.api.pick(0));
    assert.equal(cut.difficulty, 'hard', 'set on the contract at the start');
    assert.deepEqual(seen, ['hard']);
    for (let i = 0; i < 5; i++) h.frame(1 / 60);
    h.dispose();
    assert.deepEqual(errors.filter((e) => /threw|is not defined/.test(e)), []);
  } finally { globalThis.fetch = was.fetch; console.error = was.error; }
});
