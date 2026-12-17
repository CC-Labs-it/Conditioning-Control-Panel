/* The lo-fi radio on the opening menu (owner 2026-12-17: "I think we could have the lofi playing on the main menu (add also a
 * little player to skip/pause/goback, etc - a simple one like the one in game"). Pinned without a browser; the look and the
 * audio element's state are checked on stills (C:/tc-stage/tc-menu-radio-7410/). */
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { menuRadio, menuRadioWanted, MENU_RADIO_KEY, MENU_RADIO_MAX_MISSED } from '../ui/menu-radio.js';
import { RADIO_SOURCE, LOFI_BASE } from '../ui/unlocks/lofi-player.js';
import { RADIO_FADE_MS, openMainMenu } from '../ui/main-menu.js';
import { createMixer } from '../audio/mixer.js';
import { BY_ID } from '../data/items.js';
import { parse, serialize, createLife, patchMenuSave, SAVE_KEY } from '../sim/save.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');
const code = (p) => src(p).replace(/\/\*[\s\S]*?\*\//g, '').replace(/(^|[^:])\/\/.*$/gm, '$1');
const tick = () => new Promise((r) => setTimeout(r, 0));

/* ---- a fake page, enough for the real player (assets/lofi/player.js) ---- */
function fakeEl(made) {
  const kids = new Map();
  const e = Object.assign(new EventTarget(), {
    style: { setProperty() {} }, dataset: {}, classList: { toggle() {}, add() {} }, textContent: '', title: '', firstChild: null,
    width: 144, height: 48, disabled: false, removed: false, onclick: null,
    setAttribute() {}, append() {}, replaceChildren() {}, remove() { e.removed = true; }, cloneNode: () => fakeEl(made),
    getContext: () => ({ clearRect() {}, drawImage() {}, fillRect() {} }),
    querySelector(sel) { if (!kids.has(sel)) kids.set(sel, fakeEl(made)); return kids.get(sel); },
  });
  made?.push(e);
  return e;
}
let images = 0;
async function loadPlayer() {
  globalThis.Image = class { set src(_) { images++; } };
  globalThis.FUZZ_TRACKS = [
    ...['t1', 't2', 't3'].map((id) => ({ id, title: id.toUpperCase(), station: 'trance', src: `audio/${id}.mp3` })),
    { id: 'b1', title: 'B1', station: 'bimbo', src: 'audio/b1.mp3' },
    { id: 'x1', title: 'X1', station: 'trance', season: 'christmas', src: 'audio/x1.mp3' },
  ];
  globalThis.FUZZ_WAVES = { rate: 30, tracks: {} };
  globalThis.FUZZ_ART = { trance: { poses: { a: [0, 0, 1, 1] }, loops: [[{ frame: 'rest', ms: 100 }]] }, bimbo: { poses: {}, loops: [] } };
  await import('../assets/lofi/player.js');
  return globalThis.FuzzFM;
}

/* ---- the kit as the radio sees it: streams with an element, arm, needsGesture, the mixer ---- */
function fakeKit({ allow = true, armed = false, muted = false } = {}) {
  /* requests: what a browser fetches for the radio's files, a file opened without preload 'none' at once, any other on play */
  const streams = [], kit = { armed, arms: 0, mixer: createMixer(), streams, requests: 0 };
  kit.needsGesture = !armed;
  kit.arm = () => { kit.arms++; kit.armed = true; kit.needsGesture = false; return true; };
  kit.stream = (url, opts) => {
    kit.mixer.register(opts.source, opts.sourceLabel);
    let fetched = opts.preload !== 'none';
    if (fetched) kit.requests++;
    const fetch = () => { if (!fetched) { fetched = true; kit.requests++; } };
    const el = Object.assign(new EventTarget(), {
      paused: true, muted, volume: muted ? 0 : 0.25, probes: 0,
      play() { el.probes++; fetch(); if (!allow && !kit.armed) return Promise.reject(Object.assign(new Error('no'), { name: 'NotAllowedError' })); el.paused = false; return Promise.resolve(); },
      pause() { el.paused = true; },
    });
    const s = { url, opts, el, wanted: false, dead: false,
      play() { s.wanted = true; if (kit.armed) { fetch(); el.paused = false; } }, pause() { s.wanted = false; el.paused = true; },
      stop() { s.dead = true; el.paused = true; }, get playing() { return !el.paused; } };
    streams.push(s);
    return s;
  };
  return kit;
}
function fakeWin() {
  const rafs = new Map(); let n = 0;
  return { rafs, requestAnimationFrame: (f) => { rafs.set(++n, f); return n; }, cancelAnimationFrame: (k) => { rafs.delete(k); } };
}
async function mounted({ kit = fakeKit(), showLevel = true, extras = {}, niche = null, christmas = () => false, slotOpts = {} } = {}) {
  const FM = await loadPlayer();
  const made = [];
  const doc = { createElement: () => fakeEl(made), querySelector: () => ({}), head: { append() {} } };
  const slot = Object.assign(fakeEl(), { ownerDocument: doc });
  const win = fakeWin();
  const seasons = [], saves = [];
  const radio = menuRadio({ audio: kit, caps: {}, niche, showLevel, extras, save: () => saves.push({ ...extras }), christmas,
    load: (season) => { seasons.push(season); return Promise.resolve(FM); } });
  const h = radio.mount(slot, { win, ...slotOpts });
  await tick(); await tick(); await tick();
  const root = made[0];
  const btn = (c) => root.querySelector(c);
  return { kit, radio, h, win, slot, root, btn, seasons, saves, extras, made };
}

test('the player: the pill alone (no desk art, no pose pictures), a start track, and play/index/playing for the menu', async () => {
  const FM = await loadPlayer();
  images = 0;
  const made = [];
  const host = Object.assign(fakeEl(), { ownerDocument: { createElement: () => fakeEl(made) } });
  const opened = [];
  const p = FM.mount(host, { niche: 'trance', art: false, start: 2, openStream: (url) => { const s = { url, el: new EventTarget(), play() { s.on = true; }, pause() {}, stop() {} }; opened.push(s); return s; } });
  assert.equal(made[0].querySelector('.fm-art').removed, true, 'the desk canvas is taken out');
  assert.equal(images, 0, 'no pose picture is fetched');
  assert.equal(p.index, 2);
  assert.equal(opened[0].url, 'audio/t3.mp3');
  assert.equal(p.playing, false);
  p.play();
  assert.equal(p.playing, true);
  assert.equal(opened.at(-1).on, true);
  p.destroy();
  /* the in-game radio passes neither option: art on, the first track */
  const made2 = [];
  const q = FM.mount(Object.assign(fakeEl(), { ownerDocument: { createElement: () => fakeEl(made2) } }), { niche: 'trance', openStream: () => ({ el: new EventTarget(), play() {}, pause() {}, stop() {} }) });
  assert.equal(made2[0].querySelector('.fm-art').removed, false);
  assert.equal(q.index, 0);
  q.destroy();
});

test('autoplay allowed: the first file is let through, the kit is armed and the radio plays, on the run radio\'s bus and source', async () => {
  const m = await mounted();
  assert.equal(m.kit.arms, 1);
  assert.equal(m.h.player.playing, true);
  const s = m.kit.streams.at(-1);
  assert.equal(s.wanted, true);
  assert.equal(s.opts.bus, 'podcast');
  assert.equal(s.opts.source, RADIO_SOURCE);
  assert.equal(RADIO_SOURCE, BY_ID.lofi_radio.id, 'the shop row\'s id, as ui/context.js names its sound');
  assert.equal(s.opts.sourceLabel, 'Lo-fi Radio');
  assert.ok(s.url.startsWith(LOFI_BASE), 'the shipped files, from the same base as in game');
  assert.deepEqual(m.saves, [], 'nothing is written by a start the player did not press');
  m.h.stop();
});

test('autoplay refused: shown paused, no error, no arm; the play press starts it and is remembered', async () => {
  const errors = [], was = console.error;
  console.error = (...a) => errors.push(a);
  try {
    const m = await mounted({ kit: fakeKit({ allow: false }) });
    assert.equal(m.h.player.playing, false);
    assert.equal(m.kit.arms, 0);
    assert.equal(m.kit.streams.length, 1, 'one file waits, no retry loop');
    assert.equal(m.kit.streams[0].el.probes, 1);
    /* the press: the page's own capture listener (ui/app.js wirePresses) arms the kit before the button's click */
    m.kit.arm();
    m.btn('.fm-toggle').onclick();
    assert.equal(m.h.player.playing, true);
    assert.equal(m.kit.streams.at(-1).el.paused, false);
    assert.equal(m.extras[MENU_RADIO_KEY], true);
    m.btn('.fm-toggle').onclick();
    assert.equal(m.h.player.playing, false);
    assert.equal(m.extras[MENU_RADIO_KEY], false, 'a pause press is kept');
    assert.equal(m.saves.length, 2);
    m.h.stop();
  } finally { console.error = was; }
  assert.deepEqual(errors, []);
});

test('a remembered pause: next time the menu radio waits paused and nothing is tried', async () => {
  assert.equal(menuRadioWanted({}), true);
  assert.equal(menuRadioWanted({ menuRadio: true }), true);
  assert.equal(menuRadioWanted({ menuRadio: false }), false);
  const m = await mounted({ extras: { menuRadio: false } });
  assert.equal(m.h.player.playing, false);
  assert.equal(m.kit.streams[0].el.probes, 0);
  assert.equal(m.kit.arms, 0);
  m.h.stop();
});

test('a saved pause fetches nothing: the file opens with preload none, and the first play press makes the one request', async () => {
  const m = await mounted({ extras: { menuRadio: false } });
  assert.equal(m.kit.streams.length, 1);
  assert.equal(m.kit.streams[0].opts.preload, 'none');
  assert.equal(m.kit.requests, 0, 'no audio request at mount');
  assert.equal(m.h.player.playing, false, 'the title and station still show, paused');
  m.kit.arm();
  m.btn('.fm-toggle').onclick();
  assert.equal(m.h.player.playing, true);
  assert.equal(m.kit.requests, 1, 'one request on the first play press');
  m.btn('.fm-next').onclick();
  assert.equal(m.kit.streams.at(-1).opts.preload, 'metadata', 'once played, the next file opens as before');
  m.h.stop();
  /* a page that refused sound is not a saved pause: the file is opened as before, ready for a press */
  const r = await mounted({ kit: fakeKit({ allow: false }) });
  assert.equal(r.kit.streams[0].opts.preload, 'metadata');
  r.h.stop();
  /* and the kit hands 'none' to the element (audio/kit.js stream) */
  assert.match(code('../audio/kit.js'), /el\.preload = preload === 'auto' \|\| preload === 'none' \? preload : 'metadata';/);
});

test('a missing or offline radio: the menu rests after three songs that cannot play; the in-game default still walks once round', async () => {
  const FM = await loadPlayer();
  const host = () => Object.assign(fakeEl(), { ownerDocument: { createElement: () => fakeEl() } });
  const radio = (extra) => {
    const opened = [];
    const p = FM.mount(host(), { niche: 'trance', skipMissing: true, remote: null, ...extra,
      openStream: (url) => { const s = { url, el: new EventTarget(), play() { return Promise.resolve(); }, pause() {}, stop() {} }; opened.push(s); return s; } });
    const failAll = () => { let n = -1; while (opened.length !== n) { n = opened.length; opened.at(-1).el.dispatchEvent(new Event('error')); } };
    return { opened, p, failAll };
  };
  /* the queue in this fake: four tracks (t1, t2, t3, b1) */
  assert.equal(MENU_RADIO_MAX_MISSED, 3);
  const menu = radio({ maxMissed: MENU_RADIO_MAX_MISSED });
  menu.failAll();
  assert.equal(menu.opened.length, 3, 'three songs tried, then rest');
  assert.equal(menu.p.playing, false, 'paused, in the could-not-play state');
  await tick();
  assert.equal(menu.opened.length, 3, 'no further request by itself');
  menu.p.destroy();
  const game = radio({});
  game.failAll();
  assert.equal(game.opened.length, 4, 'the in-game radio: once round the queue, as before');
  game.p.destroy();
  /* the menu radio passes it; the in-game radio's mount (ui/unlocks/lofi-player.js) does not */
  let seen = null;
  const kit = fakeKit();
  const h = menuRadio({ audio: kit, christmas: () => false, load: () => Promise.resolve({ mount: (slot, o) => { seen = o; return FM.mount(slot, o); } }) })
    .mount(Object.assign(fakeEl(), { ownerDocument: { createElement: () => fakeEl(), querySelector: () => ({}), head: { append() {} } } }), { win: fakeWin() });
  await tick(); await tick();
  assert.equal(seen.maxMissed, 3);
  h.stop();
  assert.doesNotMatch(code('../ui/unlocks/lofi-player.js'), /maxMissed/);
});

test('a muted game or radio level proves nothing: shown paused, no arm (the mute is the kit\'s, as in game)', async () => {
  const m = await mounted({ kit: fakeKit({ muted: true }) });
  assert.equal(m.h.player.playing, false);
  assert.equal(m.kit.streams[0].el.probes, 0);
  assert.equal(m.kit.arms, 0);
  m.h.stop();
});

test('a kit already sounding (a return from a visit): the radio starts on the kit without a probe', async () => {
  const m = await mounted({ kit: fakeKit({ armed: true }) });
  assert.equal(m.h.player.playing, true);
  assert.equal(m.kit.streams[0].el.probes, 0);
  m.h.stop();
});

test('the menu preview keeps a saved mute but hides the row until the run owns it', async () => {
  const kit = fakeKit();
  kit.mixer.restore({ [RADIO_SOURCE]: { muted: true, volume: 0.3 } });
  const m = await mounted({ kit, showLevel: false });
  assert.deepEqual(kit.mixer.sources(), []);
  assert.equal(kit.mixer.levels()[0].muted, true);
  m.h.stop();
  kit.mixer.register(RADIO_SOURCE, 'Lo-fi Radio');
  assert.equal(kit.mixer.sources()[0].volume, 0.3);
});

test('a stale menu press preserves newer run, lifetime and settings and never recreates a deleted save', () => {
  const newer = { v: 2, run: { clock: 42 }, life: { runs: 9 }, extras: { muted: true }, future: 1 };
  const storage = new Map([[SAVE_KEY, JSON.stringify(newer)]]);
  storage.getItem = storage.get;
  storage.setItem = storage.set;
  assert.ok(patchMenuSave(storage, 'extras', MENU_RADIO_KEY, false));
  newer.extras[MENU_RADIO_KEY] = false;
  assert.deepEqual(JSON.parse(storage.get(SAVE_KEY)), newer);
  assert.ok(patchMenuSave(storage, 'life', 'notesRead', '1.0.2'));
  newer.life.notesRead = '1.0.2';
  assert.deepEqual(JSON.parse(storage.get(SAVE_KEY)), newer);
  storage.clear();
  assert.equal(patchMenuSave(storage, 'extras', MENU_RADIO_KEY, true), false);
  assert.equal(storage.size, 0);
});

test('handover: stop ends the file, the frame loop and the mixer row; a hide and a show keep the track and the choice', async () => {
  const m = await mounted();
  assert.equal(m.win.rafs.size, 1, 'one frame loop');
  m.btn('.fm-next').onclick();
  assert.equal(m.h.player.index, 1);
  assert.ok(m.kit.mixer.sources().some((s) => s.id === RADIO_SOURCE));
  m.h.stop();
  assert.equal(m.win.rafs.size, 0, 'no frame left');
  assert.ok(m.kit.streams.every((s) => s.dead), 'no file left playing');
  assert.equal(m.kit.mixer.sources().some((s) => s.id === RADIO_SOURCE), false, 'the run never inherits the radio row');
  assert.equal(m.h.player, null);
  assert.deepEqual(m.radio.state, { index: 1, playing: true });
  /* back from the visit: the same track, playing */
  const doc = { createElement: () => fakeEl(), querySelector: () => ({}), head: { append() {} } };
  const h2 = m.radio.mount(Object.assign(fakeEl(), { ownerDocument: doc }), { win: m.win });
  await tick(); await tick();
  assert.equal(h2.player.index, 1);
  assert.equal(h2.player.playing, true);
  h2.stop();
  m.h.stop();   // a second stop changes nothing
});

test('a stop before the scripts arrive leaves nothing behind', async () => {
  const kit = fakeKit(), win = fakeWin();
  const FM = await loadPlayer();
  let release;
  const radio = menuRadio({ audio: kit, load: () => new Promise((r) => { release = r; }), christmas: () => false });
  const h = radio.mount(Object.assign(fakeEl(), { ownerDocument: { querySelector: () => ({}), head: { append() {} } } }), { win });
  h.stop();
  release(FM);
  await tick(); await tick();
  assert.equal(kit.streams.length, 0);
  assert.equal(win.rafs.size, 0);
});

test('WHO HEARS IT: the saved run\'s theme first, the radio\'s first station without one; nothing granted or marked', async () => {
  const a = await mounted({ niche: 'bimbo' });
  assert.equal(a.kit.streams[0].url, LOFI_BASE + 'audio/b1.mp3');
  a.h.stop();
  const b = await mounted({ niche: null });
  assert.equal(b.kit.streams[0].url, LOFI_BASE + 'audio/t1.mp3');
  b.h.stop();
  const radio = code('../ui/menu-radio.js');
  assert.doesNotMatch(radio, /sticker|emit\(|life\.|run\.|grant|owned/, 'no sticker, no run or life write');
  assert.doesNotMatch(radio, /isChristmas\(\) &&|if \(isChristmas/, 'all year, never behind the season switch');
});

test('Christmas: asked once per mount and passed to the in-game queue rule; off season the seasonal file is never asked for', async () => {
  const on = await mounted({ christmas: () => true });
  assert.deepEqual(on.seasons, ['christmas']);
  /* queueFor in season: the station's first seasonal song follows its first own track */
  assert.deepEqual(globalThis.FuzzFM.queueFor('trance', globalThis.FUZZ_TRACKS, 'christmas').map((t) => t.id).slice(0, 2), ['t1', 'x1']);
  on.btn('.fm-next').onclick();
  assert.equal(on.kit.streams.at(-1).url, LOFI_BASE + 'audio/x1.mp3');
  on.h.stop();
  const off = await mounted({ christmas: () => false });
  assert.deepEqual(off.seasons, [null]);
  off.btn('.fm-next').onclick();
  assert.equal(off.kit.streams.at(-1).url, LOFI_BASE + 'audio/t2.mp3');
  off.h.stop();
});

test('the mixer: unregister takes a row out and keeps its saved level', () => {
  const mixer = createMixer();
  mixer.register('lofi_radio', 'Lo-fi Radio');
  mixer.setVolume('lofi_radio', 0.4);
  let calls = 0;
  mixer.subscribe(() => calls++);
  mixer.unregister('lofi_radio');
  assert.deepEqual(mixer.sources(), []);
  assert.equal(calls, 1);
  mixer.unregister('lofi_radio');
  assert.equal(calls, 1, 'an unknown id changes nothing');
  assert.deepEqual(mixer.snapshot(), { lofi_radio: { volume: 0.4, muted: false } });
});

test('the remembered choice rides in the save\'s extras: an older game reads extras whole and asks nothing of it', () => {
  const life = createLife();
  life.contract = 1;
  const text = serialize(null, life, { muted: false, [MENU_RADIO_KEY]: false });
  const back = parse(text);
  assert.equal(back.extras[MENU_RADIO_KEY], false);
  assert.equal(back.run, null);
  /* the save reader treats extras as a plain object (sim/save.js parse: extras: obj(data.extras)), unchanged by this lane,
     and the one reader of the key is the menu radio */
  assert.match(src('../sim/save.js'), /extras: obj\(data\.extras\)/);
  for (const f of ['../main.js', '../ui/main-menu.js', '../sim/save.js', '../ui/app.js']) assert.doesNotMatch(code(f), /extras\.menuRadio|\['menuRadio'\]/, f);
});

test('the menu: the corner is mounted with the menu, stopped on hide and on close, kept clear of the side stickers', () => {
  const menu = code('../ui/main-menu.js');
  assert.match(menu, /radioSlot = mk\('div', 'mm-radio', root\)/);
  assert.match(menu, /hide\(\) \{ if \(!open\) return; \+\+token; clearFx\(\); grounded\(\); stopRadio\(\);/);
  assert.match(menu, /open = false;\s+\+\+token;\s+stopRadio\(\);/);
  assert.match(menu, /draw\(\); enter\(\); mountRadio\(\);/);
  assert.match(menu, /\[note, radioSlot\]/, 'phone: no sticker under the radio');
  assert.match(menu, /\[logoBox, tag, list, note, radioSlot\]/, 'desktop: no sticker under the radio');
  assert.ok(RADIO_FADE_MS >= 300, 'fades of 300 ms or longer');
  assert.match(menu, /radioSlot\.animate\(\[\{ opacity: on \? 0 : 1 \}, \{ opacity: on \? 1 : 0 \}\], \{ duration: RADIO_FADE_MS/);
  /* the keyboard: after the notepad in the page order, Enter and Space left to the buttons themselves */
  assert.ok(menu.indexOf("mk('div', 'mm-radio', root)") > menu.indexOf("mk('div', 'mm-note', root)"));
  const main = code('../main.js');
  assert.match(main, /radio: menuRadio\(\{ audio, caps: init\.caps \|\| \{\}, niche: saved\?\.run\?\.picks\?\.f5 \|\| null, showLevel: E\.has\(run, 'lofi_radio'\), extras, save: saveRadio \}\)/);
  assert.doesNotMatch(main, /isChristmas\(\)[^\n]*menuRadio/);
});

test('no new words: the menu radio shows only the in-game player\'s strings', () => {
  const radio = code('../ui/menu-radio.js');
  const strings = (radio.match(/'[^'\n]*'/g) || []).filter((s) => /[A-Za-z]{3}/.test(s) && /\s|^'[A-Z]/.test(s));
  assert.deepEqual(strings.sort(), ["'Lo-fi Radio'", "'NotAllowedError'", "'menu radio:'"].sort(), 'the item name (the mixer label it already has), an error name and a console tag');
});

/* ---- the whole menu on a fake page (ui/main-menu.js openMainMenu), with the real menu radio on the fake kit ---- */
function pageEl(doc) {
  const kids = new Map();
  const e = Object.assign(new EventTarget(), {
    ownerDocument: doc, style: { setProperty() {}, cssText: '', transform: '' }, dataset: {}, hidden: false, textContent: '', title: '',
    firstChild: null, disabled: false, removed: false, classList: { add() {}, remove() {}, toggle() {}, contains: () => false },
    setAttribute() {}, getAttribute: () => null, append() {}, appendChild: (c) => c, insertBefore: (c) => c, replaceChildren() {},
    remove() { e.removed = true; }, focus() {}, cloneNode: () => pageEl(doc),
    getBoundingClientRect: () => ({ left: 0, top: 0, right: 0, bottom: 0, width: 0, height: 0 }),
    getContext: () => new Proxy({}, { get: () => () => {} }),
    querySelector(sel) { if (!kids.has(sel)) kids.set(sel, pageEl(doc)); return kids.get(sel); },
  });
  return e;
}
async function menuPage() {
  const FM = await loadPlayer();
  const kit = fakeKit({ armed: true });
  const present = new Set(), intervals = [], timeouts = new Map();
  let ids = 0, now = 0;
  const win = Object.assign(fakeWin(), { innerWidth: 1280, innerHeight: 800, addEventListener() {}, removeEventListener() {},
    setTimeout: (f) => { timeouts.set(++ids, f); return ids; }, clearTimeout: (k) => { timeouts.delete(k); },
    setInterval: (f) => { intervals.push(f); return intervals.length; }, clearInterval() {}, performance: { now: () => now } });
  const doc = { hidden: false, defaultView: win, head: { appendChild() {}, append() {} }, body: { appendChild() {}, classList: { add() {}, remove() {} } },
    getElementById: () => null, addEventListener() {}, removeEventListener() {},
    querySelector: (sel) => (sel.startsWith('link') ? {} : sel.split(',').some((s) => present.has(s.trim())) ? {} : null) };
  doc.createElement = () => pageEl(doc);
  const radio = menuRadio({ audio: kit, extras: {}, christmas: () => false, load: () => Promise.resolve(FM) });
  const rows = () => ['continue', 'new', 'stickers', 'renewal'].map((id) => ({ id, label: id }));
  const menu = openMainMenu({ doc, win, rows, gentle: () => true, edTag: null, radio });
  const settle = async () => { for (let i = 0; i < 4; i++) await tick(); };
  await settle();
  const live = () => kit.streams.filter((s) => !s.dead);
  const playing = () => live().filter((s) => !s.el.paused);
  const row = () => kit.mixer.sources().some((s) => s.id === RADIO_SOURCE);
  return { kit, win, menu, present, settle, live, playing, row,
    still: () => intervals.forEach((f) => f()),
    later: (ms) => { now += ms; const due = [...timeouts]; timeouts.clear(); for (const [, f] of due) f(); } };
}

test('New run on an ended run: the leave that does not come back stops the radio before the Renewal Sky opens', async () => {
  const m = await menuPage();
  assert.equal(m.playing().length, 1, 'the radio plays on the menu');
  assert.equal(m.win.rafs.size, 1);
  await m.menu.leave('new');
  assert.equal(m.live().length, 0, 'no stream left');
  assert.equal(m.win.rafs.size, 0, 'no frame loop left');
  assert.equal(m.row(), false, 'no mixer row left');
  /* newRun opens the Sky over the menu without close(): nothing comes back under it */
  m.present.add('#ps-sky');
  m.still(); await m.settle();
  assert.equal(m.live().length, 0);
  assert.equal(m.win.rafs.size, 0);
  m.menu.close();
});

test('the Renewal row: the Sky stops the held radio in full, a resume finds nothing to restart, and the menu\'s return mounts it again', async () => {
  const m = await menuPage();
  await m.menu.leave('renewal', { back: true });
  m.present.add('#renewal-menu:not([hidden])');
  m.still(); m.later(150); await m.settle();
  assert.equal(m.live().length, 1, 'a sheet over the menu only holds the radio, as before');
  m.present.add('#ps-sky');
  m.still(); await m.settle();
  assert.equal(m.live().length, 0, 'the Sky: no stream');
  assert.equal(m.win.rafs.size, 0, 'the Sky: no frame loop');
  assert.equal(m.row(), false, 'the Sky: no mixer row');
  m.kit.arm({ retryStreams: true });   // the game resumes under the Sky
  m.still(); await m.settle();
  assert.equal(m.kit.streams.filter((s) => !s.dead).length, 0, 'nothing restarts under the Sky');
  /* the Sky and the Renewal menu go: the menu is really back, so the radio is too */
  m.present.clear();
  m.later(150); await m.settle();
  assert.equal(m.playing().length, 1, 'back on the menu, the radio plays again');
  assert.equal(m.win.rafs.size, 1);
  m.menu.close();
  assert.equal(m.live().length, 0);
});

test('the Sticker Book over the menu keeps today\'s behaviour: the same stream is held, never stopped or doubled', async () => {
  const m = await menuPage();
  const first = m.live()[0];
  await m.menu.leave('stickers', { back: true });
  m.present.add('#sticker-book:not([hidden])');
  m.still(); m.later(150); await m.settle();
  assert.deepEqual(m.live(), [first]);
  m.present.clear();
  m.later(150); await m.settle();
  assert.deepEqual(m.live(), [first], 'the return keeps the one radio');
  assert.equal(m.win.rafs.size, 1);
  m.menu.close();
});

test('the band: the pill never covers a row or the version chip (measured on the real layout; stills in C:/tc-stage/tc-radio-fix-7410/)', () => {
  const menu = code('../ui/main-menu.js');
  assert.match(menu, /function fit\(\) \{\s+clearBand\(\);/, 'every draw, resize and mount reads the band first');
  assert.match(menu, /new win\.ResizeObserver\(\(\) => fit\(\)\)/, 'and again when the pill changes size (its stylesheet arriving)');
  assert.match(menu, /bandWatch\?\.disconnect\(\);/);
  assert.match(menu, /if \(!radioSlot \|\| !radioSlot\.getBoundingClientRect\(\)\.height\) return;/, 'no pill: the last clearance stands');
  assert.match(menu, /sheet\.style\.paddingBottom = `\$\{need\}px`/);
  /* the paused title: the in-game phone pill's own one-line rule, no new look */
  assert.match(menu, /#main-menu \.mm-radio \.fm-object\.fm-still \.fm-entry \{ white-space: nowrap; overflow: hidden; text-overflow: ellipsis; \}/);
  assert.match(code('../ui/unlocks/lofi-player.js'), /\.fm-object\.fm-still \.fm-entry\{white-space:nowrap;overflow:hidden;text-overflow:ellipsis\}/);
});
