// node --test dome/cut/tests/pool-picker.test.mjs   lane POOL-A (round 14): levels made from the beat of pool videos,
// which have no Deeper show. A tracks.json row says whether a level has a show (its own `show` when the server sends one,
// else a row with an author is a catalogue track and one with none is a pool level). Play lists every level and plays
// as before; the stream picker's deeper offers only the levels with a show; a deeper pick of a level with none plays
// plain ('watch'); the house's session picker card says "no Deeper show" after the length; the CCP app's deeper pick of
// such a video plays plain. The pure rules, the panel on the real UI kit, and the stream lane mounted in node.
import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';
import { createCut } from '../core/contract.js';
import { hasShow, cardShow, showCount, runModeFor, POOL_WORDS, trackCards, trackLine, cardsFor, canRollIn, modeLit, modeInForce, levelKnobFor } from '../stream/flow.js';

const here = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.resolve(here, '..', '..', '..');
registerHooks({ resolve(spec, ctx, next) { return spec.startsWith('/dtrh/') ? { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true } : next(spec, ctx); } });

// three catalogue rows (an author each, as every real one has) and two pool rows (no author), shortest first mixed
const cat = [{ id: '100', title: 'track one', length: 135, author: 'maker a' }, { id: '200', title: 'track two', length: 142, author: 'maker b' },
  { id: '300', title: 'track three', length: 170, author: 'maker c' }];
const pool = [{ id: '400', title: 'Pool Four', length: 125, author: null }, { id: '500', title: 'Pool Five', length: 150, author: null }];
const all = [...cat, ...pool];

test('a row has a Deeper show: its own show flag first, else an author means a catalogue track', () => {
  assert.equal(hasShow(cat[0]), true);
  assert.equal(hasShow(pool[0]), false);
  assert.equal(hasShow({ id: '1', author: null, show: true }), true, 'the server may say so for a catalogue track the listing names no author for');
  assert.equal(hasShow({ id: '1', author: 'x', show: false }), false);
  assert.equal(hasShow({ id: '1', author: '  ' }), false);
  assert.equal(hasShow(null), false);
  assert.equal(showCount(all), 3);
  assert.equal(showCount(null), 0);
  assert.equal(cardShow({ author: null }), true, 'a card track with no show flag (older cards) counts as a catalogue track');
  assert.equal(cardShow({ author: null, show: false }), false);
  assert.equal(cardShow(null), false);
});

test('the cards carry the show; a pool level\'s line names the level from the beat, never a track', () => {
  const c = trackCards(all, [], [], Math.random, Infinity);
  const byId = Object.fromEntries(c.map((v) => [v.id, v]));
  assert.equal(byId['100'].track.show, true);
  assert.equal(byId['400'].track.show, false);
  assert.equal(trackLine(byId['100']), 'track by maker a', 'a catalogue card is as before');
  assert.equal(trackLine(byId['400']), POOL_WORDS.line);
  assert.equal(trackLine(byId['400'], 'over'), POOL_WORDS.over);
  assert.equal(trackLine({ ...byId['400'], take: { n: 2, over: true } }), POOL_WORDS.line + ' + your take 2');
  assert.equal(trackLine({ ...byId['400'], take: { n: 3, over: false } }), 'your take 3');
  for (const w of Object.values(POOL_WORDS)) assert.ok(!/[–—!]/.test(w), 'no dash or exclamation mark: ' + w);
});

test('play lists every level shortest first; with only catalogue levels play is exactly what it was', () => {
  assert.deepEqual(cardsFor('play', all, [], []).map((v) => v.id), ['400', '100', '200']);
  const before = trackCards(cat, [], []);
  const now = cardsFor('play', cat, [], []);
  assert.deepEqual(now.map((v) => v.id), before.map((v) => v.id));
  assert.ok(now.every((v) => v.track.show === true));
  assert.deepEqual(levelKnobFor(now[0], { mode: 'play' }), 'track');
  assert.equal(runModeFor('play', now[0]), 'play');
  assert.equal(runModeFor('play', cardsFor('play', all, [], [])[0]), 'play', 'a pool level is played as any level');
});

test('deeper offers only the levels with a show, lights on them, and rolls among them', () => {
  assert.deepEqual(cardsFor('deeper', all, [], []).map((v) => v.id), ['100', '200', '300']);
  assert.equal(canRollIn('deeper', all), false, 'three levels with a show: nothing else to roll');
  assert.equal(canRollIn('play', all), true);
  assert.equal(modeLit('deeper', showCount(pool)), false, 'pool levels alone never light deeper');
  assert.equal(modeInForce('deeper', showCount(pool)), 'play');
  assert.equal(modeInForce('deeper', showCount(all)), 'deeper');
});

test('a deeper pick of a level with no show plays plain, still on its level', () => {
  const [p] = trackCards(pool, [], []);
  const [c] = trackCards(cat, [], []);
  assert.equal(runModeFor('deeper', p), 'watch');
  assert.equal(runModeFor('deeper', c), 'deeper');
  assert.equal(runModeFor('deeper', { id: '9' }), 'watch', 'no level at all: no show');
  assert.equal(runModeFor('watch', p), 'watch');
  assert.equal(levelKnobFor(p, { mode: runModeFor('deeper', p) }), 'track', 'the level still loads (sections, drops) under watch');
});

// ---------------------------------------------------------------- the house's session card, on the real kit
const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const kit = await import('../../../dtrh/engine/xr/ui/index.js');
const { createPickPanel } = await import('../stream/panels.js');
function stubCanvas(w = 1, h = 1) {
  const texts = [];
  const ctx = {
    texts, font: '10px x', fillStyle: '', strokeStyle: '', lineWidth: 1, globalAlpha: 1, textAlign: 'left', textBaseline: 'alphabetic',
    shadowColor: '', shadowBlur: 0, shadowOffsetY: 0, filter: 'none', letterSpacing: '0px',
    measureText(s) { const px = Number((/(\d+)px/.exec(this.font) || [0, 10])[1]); return { width: String(s).length * px * 0.55 }; },
    fillText(s) { texts.push(String(s)); }, strokeText() {}, drawImage() {}, stroke() {}, fill() {}, clearRect() { texts.length = 0; }, fillRect() {},
    createLinearGradient() { return { addColorStop() {} }; }, createRadialGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arc() {}, arcTo() {}, closePath() {}, clip() {}, translate() {}, rotate() {}, scale() {}, setTransform() {},
    roundRect() {},
  };
  return { width: w, height: h, getContext: () => ctx, style: {} };
}
const textsOf = (p) => { p.update(performance.now() + 1e6); return p.ctx ? p.ctx.texts : []; };
const none = () => {};

test('the house\'s session picker says "no Deeper show" on a pool card, after its length; the play picker and catalogue cards do not', () => {
  const cards = trackCards([pool[0], cat[0], cat[1]], [], [], Math.random, Infinity);
  const house = { kind: 'session', copy: { title: 'pick a video', sub: 's', row: 'show', back: 'back', hint: () => 'h' }, pills: ['plain', 'deeper'], maxPills: 3, onHouse: none, onBack: none };
  const pk = createPickPanel({ THREE, kit, createCanvas: stubCanvas, onPick: none, onLen: none, onRoll: none, onFree: none, house });
  pk.show({ cards, lengths: [null], len: null, houseValue: 'deeper', houseLit: { deeper: true } });
  let t = textsOf(pk.panel);
  assert.ok(t.includes('2:05  ·  ' + POOL_WORDS.noShow), t.join('|'));
  assert.ok(t.includes('2:15') && t.includes('2:22'), 'catalogue cards: the length alone');
  assert.equal(t.filter((x) => x.includes(POOL_WORDS.noShow)).length, 1);
  house.kind = 'play';
  pk.show({ cards, lengths: [null], len: null, houseValue: 'medium' });
  t = textsOf(pk.panel);
  assert.ok(!t.some((x) => x.includes(POOL_WORDS.noShow)), 'Play: no show line, a level is a level');
});

// ---------------------------------------------------------------- the stream lane mounted in node, as the house mounts it
async function mountStream({ houseKnob = null, tracks = all, params = new URLSearchParams('') } = {}) {
  const store = (() => { const m = new Map(); return { getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => m.set(k, String(v)) }; })();
  globalThis.window = { localStorage: store, addEventListener() {}, removeEventListener() {} };
  globalThis.document = { createElement: () => stubCanvas() };
  globalThis.Image = class { constructor() { this.onload = null; this.src = ''; } };
  globalThis.location = { search: '', pathname: '/dome/cut/', assign() { throw new Error('no reload, ever'); } };
  globalThis.fetch = async (url) => {
    const u = String(url);
    if (u.startsWith('/__cut/pool.json')) return { ok: true, status: 200, json: async () => ({ videos: [] }) };
    if (u.startsWith('/__cut/tracks.json')) return { ok: true, status: 200, json: async () => ({ tracks }) };
    return { ok: false, status: 503, json: async () => ({ error: 'offline in a test' }) };
  };
  const { mount } = await import('../stream/index.js');
  const cut = createCut();
  const field = new THREE.Group();
  const canvas = { getBoundingClientRect: () => ({ left: 0, top: 0, width: 100, height: 100 }), addEventListener() {}, removeEventListener() {}, style: {} };
  const camera = new THREE.PerspectiveCamera();
  const h = await mount({ THREE, renderer: { domElement: canvas }, scene: field, field, xr: null, cut, boot: { activeCamera: () => camera }, params, house: houseKnob });
  return { h, cut, params };
}

test('the stream picker: deeper lists the shows only; a pool card picked in deeper on the house plays plain and tells the house', async () => {
  const was = { fetch: globalThis.fetch, error: console.error };
  const errors = [];
  console.error = (...a) => { errors.push(a.map(String).join(' ')); };
  try {
    // the cut page's own picker
    let m = await mountStream({ params: new URLSearchParams('mode=deeper') });
    let st = m.h.api.state();
    assert.equal(st.mode, 'deeper');
    assert.deepEqual(st.cards.map((c) => c.id), ['100', '200', '300'], 'deeper: the levels with a show');
    assert.ok(st.cards.every((c) => c.show));
    assert.equal(m.h.api.setMode('play'), 'play');
    st = m.h.api.state();
    assert.ok(st.cards.some((c) => c.id === '400' && c.show === false), 'play rolled again and lists the pool level');
    assert.ok(m.h.api.pick(0));
    assert.equal(m.cut.mode, 'play');
    m.h.dispose();

    // the house's session picker, switch on deeper
    const picks = [];
    const knob = { kind: 'session', session: 'deeper', difficulty: 'medium', pills: ['plain', 'deeper'],
      copy: { title: 't', sub: 's', row: 'show', back: 'back', hint: () => 'h' }, onPick: (p) => picks.push(p), onBack: none, onPicker: none };
    m = await mountStream({ houseKnob: knob });
    st = m.h.api.state();
    // lane PICKER: every level on its page (six to a page), shortest first
    assert.deepEqual(st.cards.map((c) => c.id), ['400', '100', '200', '500', '300'], 'the session picker lists every level');
    assert.equal(st.modeLit.deeper, true);
    assert.equal(m.h.api.showOf('400'), false);
    assert.equal(m.h.api.showOf('100'), true);
    assert.equal(m.h.api.showOf('999'), null);
    assert.ok(m.h.api.pick(0));
    assert.equal(m.cut.mode, 'watch', 'the pool video plays plain');
    assert.equal(m.params.get('level'), 'track', 'on its level');
    assert.equal(m.h.api.state().runMode, 'watch');
    assert.deepEqual([picks[0].session, picks[0].asked], ['plain', 'deeper']);
    m.h.api.sleep(); m.h.api.wake();
    assert.equal(m.h.api.state().mode, 'deeper', 'the switch is still on deeper');
    assert.ok(m.h.api.pick(1));
    assert.equal(m.cut.mode, 'deeper', 'a catalogue video plays its show');
    assert.deepEqual([picks[1].session, picks[1].asked], ['deeper', 'deeper']);
    // the CCP app's pick by id, as lane LISTEN starts it
    assert.equal(m.h.api.playId('500'), true);
    assert.equal(m.cut.mode, 'watch');
    assert.equal(picks[2].session, 'plain');
    m.h.dispose();
    assert.deepEqual(errors.filter((e) => /threw|is not defined/.test(e)), []);
  } finally { globalThis.fetch = was.fetch; console.error = was.error; }
});
