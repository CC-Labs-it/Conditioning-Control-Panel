// Lane HOUSE: the doors' screens (house/doors.js) on the real UI kit with a fake THREE and a stub canvas: every word
// is the contract's COPY verbatim, one press opens a door, the niche row opens the seven niches with the dome's own
// blurbs, the Y line sits on every screen, and the house's picker (dome/cut/stream/panels.js with the house knob) shows
// the show row or the difficulty row and never the mode row, the length row or record.
import test from 'node:test';
import assert from 'node:assert/strict';
import * as kit from '../../../dtrh/engine/xr/ui/index.js';
import { mountDoors, wrapLines } from '../doors.js';
import { standInYLine, yLineFor } from '../yline.js';
import { pickerKnob } from '../flow.js';
import { COPY } from '../contract.js';
import { presetList } from '../../presets/table.js';
import { createPickPanel } from '../../cut/stream/panels.js';
import { THREE, stubCanvas, textsOf, screenTextsOf, press, fakeXr } from './fakes.mjs';

function fakePresets(id = 'trance') {
  const list = presetList();
  let cur = list.find((p) => p.id === id);
  return { list: () => list, get preset() { return { ...cur }; }, pick(x) { cur = list.find((p) => p.id === x) || cur; return cur; } };
}
function setup() {
  const calls = [];
  const presets = fakePresets();
  const field = new THREE.Group();
  const yl = standInYLine(kit, () => calls.push('y'));
  const d = mountDoors({ THREE, kit, xr: fakeXr(), field, canvasFn: stubCanvas, yLine: yl, presets, on: {
    door: (n) => calls.push('door:' + n), watch: (n) => calls.push('watch:' + n), backToDoors: () => calls.push('back'),
    nicheOpen: () => calls.push('niche-open'), niche: (id) => { presets.pick(id); calls.push('niche:' + id); },
  } });
  return { d, calls, presets, field };
}
const showNow = (d, s) => { d.show(s); for (let i = 0; i < 30; i++) d.frame(0.05); };
const panelOf = (d, what, i) => d.widget(what, i)[0];
const widgetOf = (d, what, i) => d.widget(what, i)[1];

test('the doors screen says the contract words: the title, the line, the niche row and both doors', () => {
  const { d } = setup();
  showNow(d, 'doors');
  const t = screenTextsOf(panelOf(d, 'watch'));
  for (const w of [COPY.title, COPY.doorsSub, COPY.nicheRow, COPY.nicheChange, 'trance', COPY.doors.watch.name, COPY.doors.play.name, COPY.yLine, 'Y']) {
    assert.ok(t.includes(w) || t.join(' ').includes(w), 'drawn: ' + w);
  }
  const joined = t.join(' ');
  assert.ok(joined.includes(COPY.doors.watch.line.split(' ').slice(0, 4).join(' ')), 'the Watch line, wrapped');
  assert.ok(joined.includes('shoot what its music throws'), 'the Play line, wrapped');
});

test('one press opens a door, and the niche row opens the list', () => {
  const { d, calls } = setup();
  showNow(d, 'doors');
  press(panelOf(d, 'watch'), widgetOf(d, 'watch'));
  press(panelOf(d, 'play'), widgetOf(d, 'play'));
  press(panelOf(d, 'niche'), widgetOf(d, 'niche'));
  assert.deepEqual(calls, ['door:watch', 'door:play', 'niche-open']);
});

test('the watch screen: Drift, A session, back to the doors and the Y line, each word verbatim', () => {
  const { d, calls } = setup();
  showNow(d, 'watch');
  const p = panelOf(d, 'drift');
  const t = screenTextsOf(p);
  for (const w of [COPY.watchTitle, COPY.watchSub, COPY.watch.drift.name, COPY.watch.session.name, COPY.backToDoors, COPY.yLine]) assert.ok(t.includes(w) || t.join(' ').includes(w), 'drawn: ' + w);
  press(p, widgetOf(d, 'drift'));
  press(p, widgetOf(d, 'session'));
  press(p, widgetOf(d, 'back'));
  assert.deepEqual(calls, ['watch:drift', 'watch:session', 'back']);
});

test('the niche list: its title and line, the seven niches with the dome\'s own blurbs, the one in force lit, and a pick', () => {
  const { d, calls, presets } = setup();
  showNow(d, 'niche');
  const p = panelOf(d, 'cell', 0);
  const t = screenTextsOf(p);
  assert.ok(t.includes(COPY.nicheTitle) && t.includes(COPY.nicheSub) && t.includes(COPY.yLine));
  const list = presets.list();
  assert.equal(list.length, 7);
  for (const n of list) assert.ok(t.includes(n.name), 'named: ' + n.name);
  assert.ok(t.join(' ').includes('circe'), 'the blurbs are the dome\'s own');
  press(p, widgetOf(d, 'cell', 4));
  assert.deepEqual(calls, ['niche:goon']);
  assert.equal(presets.preset.id, 'goon');
  d.refresh();
  showNow(d, 'doors');
  assert.ok(screenTextsOf(panelOf(d, 'watch')).includes('goon'), 'the doors row follows the pick');
});

test('show() fades one screen in and the others out, and the panels hang in the field', () => {
  const { d, field } = setup();
  showNow(d, 'watch');
  for (let i = 0; i < 30; i++) d.frame(0.033);
  const st = d.state();
  assert.equal(st.screen, 'watch');
  assert.equal(st.alpha['house-watch'], 1);
  assert.equal(st.alpha['house-doors'], 0);
  assert.equal(field.children.length, 1);
  d.show(null);
  for (let i = 0; i < 30; i++) d.frame(0.033);
  assert.equal(d.state().alpha['house-watch'], 0);
  assert.equal(d.panels().length, 0, 'nothing for the flat mouse while no screen is up');
  d.dispose();
  assert.equal(field.children.length, 0);
});

test('the Y line stand-in is a press of its own, and the help lane\'s helper is used when it exists', () => {
  const { d, calls } = setup();
  showNow(d, 'doors');
  press(panelOf(d, 'y'), widgetOf(d, 'y'));
  assert.deepEqual(calls, ['y']);
  const seen = [];
  const helper = yLineFor({ kit, helpModule: { yLine: (o) => { seen.push(Object.keys(o).sort().join(',')); return { widget: { press() {} }, h: o.h }; } } });
  const p = kit.createPanel({ THREE, createCanvas: stubCanvas, width: 400, height: 200 });
  const r = helper(p, 0, 10, 400, 60);
  assert.equal(seen[0], 'h,kit,onPress,panel,w,x,y');
  assert.equal(r.h, 60);
  const broken = yLineFor({ kit, helpModule: { yLine: () => { throw new Error('x'); } } });
  assert.ok(broken(p, 0, 100, 400, 60).widget, 'a helper that throws leaves the stand-in');
});

test('wrapLines keeps each line inside the width', () => {
  const c = stubCanvas(10, 10).getContext('2d');
  c.font = '20px x';
  const lines = wrapLines(c, COPY.doors.watch.line, 200);
  assert.ok(lines.length > 2);
  for (const l of lines) assert.ok(c.measureText(l).width <= 200 || !l.includes(' '));
  assert.equal(lines.join(' '), COPY.doors.watch.line);
});

const tracks = [
  { id: '100', title: 'Video One', pageUrl: '100', duration: 99, track: { author: null, title: 't1' } },
  { id: '200', title: 'Video Two', pageUrl: '200', duration: 128, track: { author: null, title: 't2' } },
  { id: '300', title: 'Video Three', pageUrl: '300', duration: 128, track: { author: null, title: 't3' } },
];

test('the house\'s session picker: its words, the show row, the hint that follows the pill, back and the Y line; no mode row, length, roll or record', () => {
  const calls = [];
  const knob = pickerKnob('session', { session: 'deeper' });
  const pick = createPickPanel({ THREE, kit, createCanvas: stubCanvas, onPick: (i) => calls.push('pick:' + i), onLen() {}, onRoll() {}, onFree() {},
    onRecord: () => calls.push('rec'), onMode() {}, onDiff() {},
    house: { ...knob, onHouse: (v) => calls.push('show:' + v), onBack: () => calls.push('back'), yLine: standInYLine(kit, () => calls.push('y')) } });
  pick.show({ cards: tracks, lengths: [null], len: null, houseValue: 'deeper', houseLit: { deeper: true } });
  let t = textsOf(pick.panel);
  for (const w of [COPY.sessionPicker.title, COPY.sessionPicker.sub, COPY.sessionPicker.row, 'plain', 'deeper', COPY.sessionPicker.deeper, COPY.back, COPY.yLine]) assert.ok(t.includes(w) || t.join(' ').includes(w), 'drawn: ' + w);
  for (const w of ['length', 'roll again', 'record a level', 'mode', 'difficulty', 'play', 'watch', 'plays whole']) assert.ok(!t.includes(w), 'not drawn: ' + w);
  assert.ok(t.includes('1:39') && !t.some((x) => x.includes('track by')), 'one small line per card: its length, never a track author');
  assert.equal(pick.housePills.length, 2);
  assert.ok(pick.modePills.length === 0 && !pick.rec.visible && !pick.roll.visible && pick.pills.every((p) => !p.visible));
  press(pick.panel, pick.housePills[0]);
  press(pick.panel, pick.houseBack);
  press(pick.panel, pick.cells[1].b);
  assert.deepEqual(calls, ['show:plain', 'back', 'pick:1']);
  pick.show({ cards: tracks, lengths: [null], len: null, houseValue: 'plain' });
  t = textsOf(pick.panel);
  assert.ok(t.join(' ').includes(COPY.sessionPicker.plain) && !t.join(' ').includes(COPY.sessionPicker.deeper), 'the hint follows the pill, over two lines');
});

test('the house\'s play picker: the difficulty row and its hint only, and deeper dims with no catalogue level', () => {
  const knob = pickerKnob('play', { difficulty: 'medium' });
  const pick = createPickPanel({ THREE, kit, createCanvas: stubCanvas, onPick() {}, onLen() {}, onRoll() {}, onFree() {},
    house: { ...knob, onHouse() {}, onBack() {} } });
  pick.show({ cards: tracks, lengths: [null], len: null, houseValue: 'medium' });
  const t = textsOf(pick.panel);
  for (const w of [COPY.playPicker.title, COPY.playPicker.sub, COPY.playPicker.row, 'easy', 'medium', 'hard', COPY.playPicker.hint]) assert.ok(t.includes(w) || t.join(' ').includes(w), 'drawn: ' + w);
  assert.equal(pick.housePills[1].props.primary, true);
  const s = pickerKnob('session', {});
  const sp = createPickPanel({ THREE, kit, createCanvas: stubCanvas, onPick() {}, onLen() {}, onRoll() {}, onFree() {}, house: { ...s, onHouse() {}, onBack() {} } });
  sp.show({ cards: tracks, lengths: [null], len: null, houseValue: 'plain', houseLit: { deeper: false } });
  assert.equal(sp.housePills[1].props.enabled, false);
});

test('the pair of doors is clearly wider than the video picker at the same distance, and the watch cards too', () => {
  const { d } = setup();
  const pick = createPickPanel({ THREE, kit, createCanvas: stubCanvas, onPick() {}, onLen() {}, onRoll() {}, onFree() {}, house: { ...pickerKnob('session', {}), onHouse() {}, onBack() {} } });
  pick.panel.placeAt({ az: 0, el: 2, distanceM: 1.45 });
  const pickM = pick.panel.widthM * pick.panel.mesh.scale.x;
  const span = (what1, what2) => {
    const [p, a] = d.widget(what1); const [, b] = d.widget(what2);
    return ((b.x + b.w) - a.x) / p.width * p.widthM * p.mesh.scale.x;
  };
  assert.ok(span('watch', 'play') > pickM * 1.15, 'the doors pair is wider than the picker');
  assert.ok(span('drift', 'session') > pickM * 1.15, 'so are Drift and A session');
});
