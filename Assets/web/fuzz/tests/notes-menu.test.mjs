/* The changelog notepad on the main menu and the notes card (owner 2026-12-01, T&C 1.0): the menu wires the pad, the dot
 * and the version chip; the pad never sits over the rows; the dot holds still in Gentle and reduced motion; the notes card
 * lists every version newest first with the unread ones marked, says the version in its footer, closes on Escape, rises
 * as a bottom sheet on a phone, and opening it marks everything read and saves. */
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createNotesDesk } from '../ui/notes-card.js';
import { GAME_VERSION, CHANGELOG, NOTES_COPY as N } from '../data/content/changelog.js';

const read = (name) => readFileSync(new URL('../' + name, import.meta.url), 'utf8');

/* A small stand-in page: elements keep children, classes, text and listeners; the document keeps keydown listeners. */
function fakeDoc() {
  const keys = [];
  const el = (tag) => {
    const listeners = new Map(), classes = new Set();
    const e = {
      tagName: tag, children: [], textContent: '', type: '', id: '', attrs: {}, style: {},
      get className() { return [...classes].join(' '); },
      set className(v) { classes.clear(); for (const c of String(v).split(/\s+/).filter(Boolean)) classes.add(c); },
      classList: { add: (c) => classes.add(c), remove: (c) => classes.delete(c), contains: (c) => classes.has(c), toggle: (c, on) => (on ?? !classes.has(c)) ? classes.add(c) : classes.delete(c) },
      appendChild(c) { e.children.push(c); return c; },
      setAttribute(k, v) { e.attrs[k] = String(v); }, removeAttribute(k) { delete e.attrs[k]; },
      addEventListener(t, fn) { if (!listeners.has(t)) listeners.set(t, []); listeners.get(t).push(fn); },
      fire(t, ev = {}) { for (const fn of listeners.get(t) || []) fn(ev); },
      focus() {}, isConnected: true,
      querySelector: (sel) => find(e, sel),
      get text() { return [e.textContent, ...e.children.map((c) => c.text)].join(' ').trim(); },
    };
    return e;
  };
  const match = (n, sel) => sel.split('.').filter(Boolean).every((c) => n.classList?.contains(c)) || (sel === 'button' && n.tagName === 'button');
  function find(root, sel) {
    const last = sel.trim().split(/\s+/).at(-1);
    for (const c of root.children || []) { if (match(c, last)) return c; const f = find(c, sel); if (f) return f; }
    return null;
  }
  const head = el('head'), ids = new Map();
  const doc = {
    head, defaultView: null,
    createElement: el,
    getElementById: (id) => ids.get(id) || (head.children.find((c) => c.id === id) ?? null),
    addEventListener: (t, fn, cap) => { if (t === 'keydown') keys.push(fn); },
    removeEventListener: (t, fn) => { const i = keys.indexOf(fn); if (i >= 0) keys.splice(i, 1); },
    key: (key) => { const ev = { key, prevented: false, stopped: false, preventDefault() { this.prevented = true; }, stopImmediatePropagation() { this.stopped = true; } }; for (const fn of [...keys]) fn(ev); return ev; },
    keys,
  };
  const timers = [];
  doc.defaultView = { setTimeout: (fn, ms) => { timers.push({ fn, ms }); return timers.length; }, clearTimeout() {}, performance: { now: () => 0 } };
  return { doc, el, timers, find };
}

/* The game's card queue reduced to what the desk uses: one card at a time, buttons close then press. */
function fakeCards(el) {
  const open = [];
  return {
    open(spec) {
      const dom = el('div'); dom.className = 'backdrop';
      const card = el('div'); card.className = `card ${spec.className || ''}`; dom.appendChild(card);
      if (spec.node) card.appendChild(spec.node);
      const row = el('div'); row.className = 'card-buttons'; card.appendChild(row);
      const handle = { closed: false, spec, dom, close() { if (handle.closed) return; handle.closed = true; open.splice(open.indexOf(handle), 1); spec.onClose?.(); } };
      handle.buttons = (spec.buttons || []).map((b) => { const x = el('button'); x.textContent = b.label; row.appendChild(x); return { label: b.label, press: () => { handle.close(); b.onPress?.({ isTrusted: true }); } }; });
      open.push(handle);
      spec.onOpen?.(dom);
      return handle;
    },
    get shown() { return open; },
  };
}

function desk({ notesRead = null, hasSave = true, phone = false, list = CHANGELOG, guard = null, version = GAME_VERSION, small = false } = {}) {
  const page = fakeDoc(), cards = fakeCards(page.el), life = { notesRead };
  let saves = 0, changes = 0, reloads = 0;
  const d = createNotesDesk({ doc: page.doc, win: page.doc.defaultView, cards, life, hasSave, list, version, small: () => small, save: () => saves++, onChange: () => changes++,
    reload: () => reloads++, phone: () => phone, guard: () => guard, caps: { update: { current: '1.0.0' } } });
  return { d, page, cards, life, get saves() { return saves; }, get changes() { return changes; }, get reloads() { return reloads; } };
}

const LIST = [{ v: '1.1', date: '2027-01-05', lines: ['b1', 'b2'] }, { v: '1.0', date: '2026-12-..', lines: ['a1'] }];

test('the dot: notes to read, or a newer build on the website', () => {
  assert.equal(desk({ notesRead: null }).d.dot(), true, 'a save from before the notepad');
  assert.equal(desk({ notesRead: GAME_VERSION }).d.dot(), false);
  const m = desk({ notesRead: GAME_VERSION });
  m.d.setStale(true);
  assert.equal(m.d.dot(), true);
  assert.equal(m.changes, 1, 'the menu is told to repaint');
  m.d.setStale(true);
  assert.equal(m.changes, 1, 'nothing new, no repaint');
});

test('the notes card: every version newest first, the unread ones marked, the footer, Close; opening it marks read and saves', () => {
  const m = desk({ notesRead: '1.0', list: LIST, version: '1.1' });
  const h = m.d.openNotes();
  assert.equal(h.spec.title, N.title);
  assert.match(h.spec.className, /\bnt-card\b/);
  assert.doesNotMatch(h.spec.className, /nt-sheet/);
  const blocks = h.spec.node.children.filter((c) => c.classList.contains('nt-ver'));
  assert.deepEqual(blocks.map((b) => b.children[0].children[0].textContent), ['1.1', '1.0']);
  assert.equal(blocks[0].classList.contains('unread'), true);
  assert.equal(blocks[1].classList.contains('unread'), false);
  assert.ok(blocks[0].text.includes('2027-01-05'), 'a real date shows');
  assert.ok(!blocks[1].text.includes('2026-12-..'), 'a draft date does not');
  assert.ok(blocks[0].text.includes(N.fresh));
  const foot = h.spec.node.children.at(-1);
  assert.equal(foot.className, 'nt-foot');
  assert.equal(foot.textContent, 'Terms & Conditioning 1.1 · app 1.0.0');
  assert.deepEqual(h.buttons.map((b) => b.label), [N.close]);
  assert.equal(m.life.notesRead, '1.1', 'opening it marks read');
  assert.equal(m.saves, 1, 'and saves');
  assert.equal(m.d.dot(), false);
  assert.equal(m.d.openNotes(), h, 'a second tap while it shows opens nothing new');
});

test('Escape closes the notes card and stops there', () => {
  const m = desk({ notesRead: GAME_VERSION });
  const h = m.d.openNotes();
  const ev = m.page.doc.key('Escape');
  assert.equal(h.closed, true);
  assert.equal(ev.stopped, true, 'the page never sees it (no pause)');
  assert.equal(m.page.doc.keys.length, 0, 'the listener leaves with the card');
  assert.equal(m.page.doc.key('Escape').stopped, false);
});

test('a phone gets the bottom sheet; the stale row reloads', () => {
  const m = desk({ notesRead: GAME_VERSION, phone: true });
  m.d.setStale(true);
  const h = m.d.openNotes();
  assert.match(h.spec.className, /\bnt-sheet\b/);
  const row = h.spec.node.children[0];
  assert.equal(row.className, 'nt-stale');
  assert.ok(row.text.includes(N.stale));
  row.children[1].fire('click');
  assert.equal(m.reloads, 1);
});

test('the menu draws the notepad: pad, rings, dot, version chip, and its box in the fit list', () => {
  const src = read('ui/main-menu.js');
  for (const bit of ["mk('div', 'mm-note', root)", "mk('button', 'mm-pad', note)", "mk('i', 'mm-ring', paper)", "mk('span', 'mm-dot', pad)", "'v' + notepad.version"]) assert.ok(src.includes(bit), bit);
  /* the menu radio's corner joined the list (tests/menu-radio.test.mjs) */
  assert.ok(src.includes('const boxes = (narrow ? [note, radioSlot] : [logoBox, tag, list, note, radioSlot]).filter(Boolean)'),'side stickers under the pad are left out, on a phone too');
  assert.ok(src.includes("note.classList.toggle('unread', dot)"));
  assert.ok(/paintNotepad\(\);\s*\n\s*drawSides\(\);/.test(src), 'every draw repaints the dot');
  /* the dot hops about every 1.8 s with a squash on landing, and holds still in Gentle and reduced motion */
  assert.match(src, /\.mm-note\.unread \.mm-dot \{ scale: 1; animation: mm-dot-hop 1\.8s/);
  assert.match(src, /@keyframes mm-dot-hop \{.*scale: 1\.28 \.74/);
  assert.match(src, /@media \(prefers-reduced-motion: reduce\) \{ #main-menu \.mm-note\.unread \.mm-dot \{ animation: none !important; \}/);
  assert.ok(src.includes('body.gentle #main-menu .mm-note.unread .mm-dot { animation: none !important; }'));
  /* phone: the same corner above the home bar, at least 44 px, and the rows keep clear of it */
  assert.ok(src.includes('bottom: calc(16px + env(safe-area-inset-bottom, 0px))'));
  assert.ok(src.includes('#main-menu.mm-phone .mm-pad { min-width: 44px; min-height: 44px; }'));
  assert.ok(src.includes('#main-menu.mm-has-note .mm-sheet { padding-bottom: calc(88px + env(safe-area-inset-bottom, 0px)); }'));
});

test('main.js gives the menu the notepad and the notes desk its save', () => {
  const main = read('main.js');
  assert.match(main, /notepad: \{ version: GAME_VERSION, dot: notes\.dot, open: \(\) => notes\.openNotes\(\), phone: PHONE_SHELL,/);
  assert.match(main, /const notes = createNotesDesk\(\{/);
  assert.match(main, /save: saveLife,/);
  assert.match(main, /onChange: \(\) => menuNow\?\.paintNotepad\?\.\(\)/);
  assert.match(main, /menuNow = menu;/);
});

/* ---- step 4: the returning player's card ---- */

const fakeGuard = () => { const g = { seen: [], guard(el) { g.seen.push(el); return () => {}; } }; return g; };

test('the returning card: the unread lines, All notes and Got it, through the arrival guard on the card itself', () => {
  const g = fakeGuard();
  const m = desk({ notesRead: '1.0', list: LIST, version: '1.1', guard: g });
  const h = m.d.openWelcome();
  assert.equal(h.spec.title, N.backTitle);
  assert.deepEqual(h.buttons.map((b) => b.label), [N.all, N.gotIt]);
  assert.ok(h.spec.node.text.includes('b1') && h.spec.node.text.includes('b2'));
  assert.ok(!h.spec.node.text.includes('a1'), 'only what is unread');
  assert.equal(g.seen.length, 1);
  assert.equal(g.seen[0].className.split(' ')[0], 'card', 'the card is guarded, never the backdrop (a tap must not reach the menu)');
  assert.equal(m.life.notesRead, '1.0', 'showing it alone marks nothing');
  h.buttons[1].press();
  assert.equal(m.life.notesRead, '1.1', 'Got it marks read');
  assert.equal(m.saves, 1);
  assert.equal(m.d.openWelcome(), null, 'at most once');
});

test('All notes opens the notes card with the same versions marked new, and both mark read', () => {
  const m = desk({ notesRead: '1.0', list: LIST, version: '1.1', guard: fakeGuard() });
  m.d.openWelcome().buttons[0].press();
  assert.equal(m.life.notesRead, '1.1');
  const notesCard = m.cards.shown.at(-1);
  assert.equal(notesCard.spec.title, N.title);
  const blocks = notesCard.spec.node.children.filter((c) => c.classList.contains('nt-ver'));
  assert.deepEqual(blocks.map((b) => b.classList.contains('unread')), [true, false]);
});

test('Escape on the returning card closes it and marks read; with no game guard one is made for the card', () => {
  const m = desk({ notesRead: null });
  const h = m.d.openWelcome();
  assert.ok(h.dom.children[0].attrs['data-arrival-guard'] !== undefined, 'a guard made on the spot holds the card');
  m.page.doc.key('Escape');
  assert.equal(h.closed, true);
  assert.equal(m.life.notesRead, GAME_VERSION);
});

test('the card waits for the menu: after the entrance with nothing over it, never once the menu has left', () => {
  const m = desk({ notesRead: null, guard: fakeGuard() });
  let ready = false, alive = true;
  m.d.welcomeWhen({ ready: () => ready, alive: () => alive });
  const tick = () => m.page.timers.shift()?.fn();
  tick();
  assert.equal(m.cards.shown.length, 0, 'not while the entrance plays or something covers the menu');
  ready = true; tick();
  assert.equal(m.cards.shown.length, 1);
  assert.equal(m.cards.shown[0].spec.title, N.backTitle);

  const gone = desk({ notesRead: null, guard: fakeGuard() });
  let goneAlive = true;
  gone.d.welcomeWhen({ ready: () => false, alive: () => goneAlive });
  gone.page.timers.shift().fn();
  goneAlive = false;
  gone.page.timers.shift()?.fn();
  assert.equal(gone.page.timers.length, 0, 'the menu left for a run: it stops looking');
  assert.equal(gone.cards.shown.length, 0);
});

test('no card for a fresh player or one who has read this version', () => {
  for (const o of [{ hasSave: false, notesRead: null }, { hasSave: true, notesRead: GAME_VERSION }]) {
    const m = desk({ ...o, guard: fakeGuard() });
    m.d.welcomeWhen({ ready: () => true, alive: () => true });
    assert.equal(m.page.timers.length, 0, JSON.stringify(o));
    assert.equal(m.cards.shown.length, 0);
  }
});

test('the pause card version line opens the notes card over the pause card', () => {
  const m = desk({ notesRead: GAME_VERSION });
  const line = m.page.el('span');
  line.dataset = {};
  m.d.wirePauseLine(line);
  assert.equal(line.attrs.role, 'button');
  assert.equal(line.tabIndex, 0);
  line.fire('keydown', { type: 'keydown', key: 'a' });
  assert.equal(m.cards.shown.length, 0);
  line.fire('click', { type: 'click' });
  assert.equal(m.cards.shown.length, 1);
  assert.equal(m.cards.shown[0].spec.overPause, true);
  assert.equal(m.cards.shown[0].spec.title, N.title);
});

test('main.js waits for the menu and wires the pause line', () => {
  const main = read('main.js');
  assert.match(main, /notes\.welcomeWhen\(\{\s*\n\s*alive: \(\) => menu\.open,/);
  assert.ok(main.includes('ready: () => menu.open && !menu.busy && !menu.el.hidden'));
  assert.ok(main.includes("notes.wirePauseLine(document.getElementById('made-version-text'))"));
});

/* ---- owner follow-up 2026-12-01: everyone lines and full-only lines ---- */

const SPLIT = [
  { v: '1.2', date: '2027-02-01', lines: [{ t: 'only full', ed: 'full' }] },
  { v: '1.1', date: '2027-01-05', lines: ['for all', { t: 'full extra', ed: 'full' }] },
];
const groupsOf = (block) => block.children.slice(1).map((c) => (c.tagName === 'ul' ? [c.className, c.children.map((li) => li.textContent)] : [c.className, c.textContent]));

test('full edition: everyone lines first, then the full-only lines under the Full version heading', () => {
  const m = desk({ notesRead: '1.0', list: SPLIT, version: '1.2', small: false });
  const h = m.d.openNotes();
  const blocks = h.spec.node.children.filter((c) => c.classList.contains('nt-ver'));
  assert.deepEqual(blocks.map((b) => b.children[0].children[0].textContent), ['1.2', '1.1']);
  assert.deepEqual(groupsOf(blocks[1]), [['nt-all', ['for all']], ['nt-group', N.fullOnly], ['nt-full', ['full extra']]]);
  assert.deepEqual(groupsOf(blocks[0]), [['nt-group', N.fullOnly], ['nt-full', ['only full']]]);
});

test('small edition: only the everyone lines, and a full-only version is neither unread nor shown', () => {
  const m = desk({ notesRead: '1.1', list: SPLIT, version: '1.2', small: true });
  assert.equal(m.d.dot(), false, 'no dot for full-only notes');
  m.d.welcomeWhen({ ready: () => true, alive: () => true });
  assert.equal(m.page.timers.length, 0, 'no card either');
  const h = m.d.openNotes();
  const blocks = h.spec.node.children.filter((c) => c.classList.contains('nt-ver'));
  assert.deepEqual(blocks.map((b) => b.children[0].children[0].textContent), ['1.1']);
  assert.deepEqual(groupsOf(blocks[0]), [['nt-all', ['for all']]]);
  assert.ok(!h.spec.node.text.includes(N.fullOnly));

  const back = desk({ notesRead: '1.0', list: SPLIT, version: '1.2', small: true, guard: fakeGuard() });
  assert.equal(back.d.dot(), true);
  const card = back.d.openWelcome();
  assert.ok(card.spec.node.text.includes('for all'));
  assert.ok(!card.spec.node.text.includes('full extra') && !card.spec.node.text.includes('only full'));
});

test('the desk reads the edition the game already uses', () => {
  const src = read('ui/notes-card.js');
  assert.ok(src.includes("import { isSmall } from './edition.js';"));
  assert.ok(src.includes('small = () => isSmall()'));
  assert.ok(read('main.js').includes('small: () => isSmall(ed),'));
});
