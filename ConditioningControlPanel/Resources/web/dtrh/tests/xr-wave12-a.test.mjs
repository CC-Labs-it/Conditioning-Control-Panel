// Node tests for VR wave 12, lane A (the Descent in the headset): the fall speed past 4x, and the rest of the lane's
// items as they land. Plain data and fakes only; nothing here can say how anything looks or feels in a headset.
import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

const here = path.dirname(fileURLToPath(import.meta.url));
const read = (rel) => fs.readFileSync(path.join(here, '..', rel), 'utf8');
const webRoot = path.join(here, '..', '..');
const threeUrl = pathToFileURL(path.join(here, '..', 'vendor', 'three', 'three.module.min.js')).href;
registerHooks({
  resolve(spec, ctx, next) {
    if (spec === 'three') return next(threeUrl, ctx);
    if (spec.startsWith('/dtrh/')) return next(pathToFileURL(path.join(webRoot, spec)).href, ctx);
    return next(spec, ctx);
  },
});
const fakeWindow = new EventTarget();
Object.assign(fakeWindow, { innerWidth: 1280, innerHeight: 720, devicePixelRatio: 1,
  setTimeout: () => 0, clearTimeout: () => {}, setInterval: () => 0, clearInterval: () => {} });
globalThis.window = fakeWindow;
try { Object.defineProperty(globalThis, 'localStorage', { value: { getItem: () => null, setItem() {}, removeItem() {} }, configurable: true, writable: true }); } catch (e) { /* ignore */ }

const THREE = await import('three');
const S = await import('../engine/xr/session.js');
const switches = await import('../engine/xr/switches.js');

test('wave 12: the fall speed reaches 6x in the slider, the thumbstick and the ?speed= knob; the default stays 1.5', () => {
  assert.equal(S.SPEED.max, 6);
  assert.equal(S.SPEED.min, 0.5);
  assert.equal(S.SPEED.fallback, 1.5);
  assert.equal(S.clampSpeed(9), 6, 'the knob clamps at six');
  assert.equal(S.clampSpeed(5.5), 5.5);
  switches._reset('?speed=6');
  assert.equal(S.readKnobs('?speed=6').speed, 6);
  assert.equal(S.readKnobs('?speed=6').speedFromUrl, true);
  switches._reset('?opt=speed:5.75');
  assert.equal(S.readKnobs('').speed, 5.75, 'the slider holds a value past four');
  const r = switches.listRanges().find((x) => x.name === 'speed');
  assert.equal(r.max, 6);
  assert.equal(r.stops, 23, 'half to six in quarter stops');
  // the thumbstick steps 15 % at a time and stops at the top
  let v = 4;
  for (let i = 0; i < 6; i++) v = S.clampSpeed(v * 1.15);
  assert.equal(v, 6);
  switches._reset('');
});

// ---- the ripple card and every headset line that names a mouse gesture ----
const { headsetWords, matchCase } = await import('../engine/xr/ui/words.js');
const catalog = await import('../game/catalog.js');

test('wave 12: the ripple card names the grip in the headset, the desktop copy keeps right-click', () => {
  const ripple = catalog.DIARY_VERBS.find((v) => v.glyph === '\u{1F30A}');
  assert.equal(ripple.name, 'right-click · the ripple', 'the desktop copy is untouched');
  assert.equal(headsetWords(ripple.name), 'grip · the ripple');
  assert.ok(!/click|cursor/i.test(headsetWords(ripple.desc)), headsetWords(ripple.desc));
  assert.equal(headsetWords('\u{1F30A} try it now \u2014 right-click the water'), '\u{1F30A} try it now \u2014 squeeze grip at the water');
  assert.equal(headsetWords('RIGHT-CLICK'), 'GRIP');
  assert.equal(headsetWords('LEFT-CLICK'), 'TRIGGER');
  assert.equal(headsetWords('Right-click'), 'Grip');
  assert.equal(headsetWords('a click is enough. they feed your streak.'), 'a trigger pull is enough. they feed your streak.');
  assert.equal(matchCase('Click', 'trigger'), 'Trigger');
  assert.equal(headsetWords(null), null);
});

test('wave 12: no verb, codex line or HUD tip the headset can show still says click, cursor or mouse', () => {
  const lines = [];
  for (const v of catalog.DIARY_VERBS) lines.push(v.name, v.desc);
  for (const t of Object.values(catalog.HUD_TIPS)) if (t) lines.push(t.name, t.desc);
  for (const c of catalog.DIARY_CODEX) lines.push(c.name, c.desc);
  const left = lines.map(headsetWords).filter((s) => /\bclick|right-click|left-click|cursor|\bmouse\b/i.test(String(s)));
  assert.deepEqual(left, []);
});

test('wave 12: the headset modules draw the copy through headsetWords (lesson, story, announcer, toasts, rules, hint)', () => {
  const voice = read('game/xrVoice.js'), hud = read('game/xrHud.js'), warren = read('game/xrWarren.js');
  for (const s of ['hw(c.name', 'hw(c.desc', 'hw(c.text', 'hw(c.sub']) assert.ok(voice.includes(s), s);
  for (const s of ['text: hw(data.text)', "hw(String(data == null ? '' : data))"]) assert.ok(hud.includes(s), s);
  for (const s of ['headsetWords(r.verb)', 'headsetWords(r.head)', 'headsetWords(r.rest)', 'return headsetWords(out)',
    'headsetWords(ch.dropHint.label)']) assert.ok(warren.includes(s), s);
  // and nothing the desktop loads imports it
  for (const f of ['game/catalog.js', 'game/chaosRun.js', 'game/lessonCard.js', 'game/warren.js', 'game/happyPath.js']) {
    assert.ok(!read(f).includes('ui/words.js'), f);
  }
});
