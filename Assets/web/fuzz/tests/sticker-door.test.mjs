/* The Sticker Book's doors (owner 2026-11-29 on his iPhone): "we are teasing about stickers but we dont say where they
 * should look for it, also make that button on the pause menu a more vivid color. And we might wanna add a little
 * stickerbook button to the top ui in game too", then "When we unlock it i mean".
 *  - the top row door appears exactly when the pause card's door does (the run owns Achievements, or the save has a
 *    sticker), never before;
 *  - it wears the red dot while a sticker the player has not looked at is in the book, and opening the book clears it;
 *  - a tap on the corner card opens the book on that card's sticker, and the card carries one line saying where the
 *    book lives, apart from the approved words;
 *  - the corner card never stretches under the phone's pile (the owner's "it tends to resize briefly"). */
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { bookAvailable, unseenStickers, mountStickerBook } from '../ui/sticker-book.js';
import { clearOfNotes, createStickerToasts } from '../ui/unlocks/basics/sticker-toast.js';
import { STICKER_NOTE_COPY, STICKER_BY_ID } from '../data/content/stickers.js';

/* ---- a small fake page: enough of the DOM for the doors and the book ---- */
function fakeEl(tag, doc) {
  const e = {
    tag, doc, children: [], parent: null, listeners: {}, dataset: {}, attrs: {}, hidden: false, id: '', type: '', src: '', alt: '', title: '',
    _text: '', nodeType: 1,
    style: { cssText: '', props: {}, setProperty(k, v) { this.props[k] = v; }, removeProperty(k) { delete this.props[k]; } },
    classList: { _s: new Set(), add(...c) { c.forEach((x) => this._s.add(x)); }, remove(...c) { c.forEach((x) => this._s.delete(x)); }, contains(c) { return this._s.has(c); }, toggle(c, on) { if (on ?? !this._s.has(c)) this._s.add(c); else this._s.delete(c); } },
    get textContent() { return this._text + this.children.map((c) => c.textContent).join(''); },
    set textContent(v) { this._text = String(v); this.children = []; },
    get className() { return [...this.classList._s].join(' '); },
    set className(v) { this.classList._s = new Set(String(v).split(' ').filter(Boolean)); },
    get isConnected() { let n = this; while (n.parent) n = n.parent; return n === doc.body || n === doc.head; },
    appendChild(c) { c.parent?.removeChild?.(c); c.parent = this; this.children.push(c); if (c.id) doc.ids.set(c.id, c); return c; },
    append(...cs) { cs.forEach((c) => this.appendChild(c)); },
    prepend(c) { c.parent?.removeChild?.(c); c.parent = this; this.children.unshift(c); return c; },
    insertBefore(c, ref) { c.parent?.removeChild?.(c); c.parent = this; const i = ref ? this.children.indexOf(ref) : -1; if (i < 0) this.children.push(c); else this.children.splice(i, 0, c); if (c.id) doc.ids.set(c.id, c); return c; },
    removeChild(c) { const i = this.children.indexOf(c); if (i >= 0) this.children.splice(i, 1); c.parent = null; },
    replaceChildren(...cs) { for (const c of [...this.children]) this.removeChild(c); cs.forEach((c) => this.appendChild(c)); },
    replaceWith(n) { const p = this.parent; if (!p) return; const i = p.children.indexOf(this); p.children[i] = n; n.parent = p; this.parent = null; },
    remove() { this.parent?.removeChild(this); },
    setAttribute(k, v) { this.attrs[k] = String(v); },
    getAttribute(k) { return this.attrs[k] ?? null; },
    hasAttribute(k) { return k in this.attrs; },
    removeAttribute(k) { delete this.attrs[k]; },
    addEventListener(t, f) { (this.listeners[t] ||= []).push(f); },
    click() { const ev = { isTrusted: true, target: this, stopPropagation() { this.stopped = true; } }; for (let n = this; n && !ev.stopped; n = n.parent) for (const f of n.listeners.click || []) f(ev); },
    closest(sel) { const cls = sel.replace(/^\./, ''); for (let n = this; n; n = n.parent) if (n.classList?.contains(cls)) return n; return null; },
    querySelector(sel) { const cls = sel.replace(/^\./, ''); for (const c of this.children) { if (c.classList?.contains(cls)) return c; const d = c.querySelector?.(sel); if (d) return d; } return null; },
    querySelectorAll: () => [],
    getBoundingClientRect: () => ({ left: 10, top: 10, width: 100, height: 20, right: 110, bottom: 30 }),
    focus() {},
  };
  return e;
}
function fakePage() {
  const doc = { ids: new Map(), listeners: {}, defaultView: { innerWidth: 428, innerHeight: 781 } };
  doc.createElement = (tag) => fakeEl(tag, doc);
  doc.createTextNode = (t) => { const n = fakeEl('#text', doc); n._text = String(t); return n; };
  const walk = (n, id) => { if (n.id === id) return n; for (const c of n.children) { const f = walk(c, id); if (f) return f; } return null; };
  doc.getElementById = (id) => walk(doc.body, id) || walk(doc.head, id);
  doc.addEventListener = (t, f) => { (doc.listeners[t] ||= []).push(f); };
  doc.body = fakeEl('body', doc);
  doc.head = fakeEl('head', doc);
  const small = fakeEl('div', doc);
  small.className = 'card-buttons small';
  doc.body.appendChild(small);
  const controls = fakeEl('div', doc); controls.id = 'game-controls';
  doc.body.appendChild(controls);
  const audio = fakeEl('div', doc); audio.id = 'audio-controls';
  controls.appendChild(audio);
  doc.querySelector = (q) => (q === '#pause .card-buttons.small' ? small : null);
  return { doc, small, controls };
}
function fakeEngine({ owned = {}, stickers = {} } = {}) {
  const subs = {};
  return {
    paused: false, suspended: false,
    run: { owned, ended: false, store: { depth: { earned: Object.keys(stickers) } }, ed: 'full' },
    life: { stickers, runs: 1 },
    subscribe(ev, fn) { (subs[ev] ||= []).push(fn); },
    emit(ev, d) { for (const f of subs[ev] || []) f(d); },
  };
}
const flush = () => new Promise((r) => setTimeout(r, 30));

test('the book is open to the player once Achievements is owned or a sticker is in the save, never before', () => {
  assert.equal(bookAvailable({ owned: {} }, { stickers: {} }), false);
  assert.equal(bookAvailable({ owned: { depth: 1 } }, { stickers: {} }), true, 'the row that unlocks the book');
  assert.equal(bookAvailable({ owned: {} }, { stickers: { ac_first: 1 } }), true, 'a sticker from an earlier run');
  assert.deepEqual(unseenStickers({ stickers: { a: 1, b: 2 } }, new Set(['a'])), ['b']);
});

test('the top row door appears with the pause card door, and not before', () => {
  const { doc, small } = fakePage();
  const engine = fakeEngine();
  mountStickerBook({ doc, engine, icon: (d) => d.createElement('svg') });
  const top = doc.getElementById('sticker-top');
  const door = small.children.find((c) => c.id === 'sticker-door');
  assert.ok(top && door, 'both doors exist on the page');
  assert.equal(top.parent.id, 'game-controls');
  assert.equal(top.parent.children.indexOf(top), top.parent.children.indexOf(doc.getElementById('audio-controls')) - 1, 'just before the sound button');
  assert.equal(top.hidden, true, 'a new game: no book yet');
  engine.emit('pause');
  assert.equal(door.hidden, true);
  /* Achievements bought: the purchase's event (the row also says 'sticker-earned' with what was waiting) */
  engine.run.owned.depth = 1;
  engine.emit('buy');
  assert.equal(top.hidden, false, 'the book unlocked: the top door is there');
  engine.emit('pause');
  assert.equal(door.hidden, false, 'and so is the pause card door');
  assert.equal(door.textContent, 'Sticker Book', 'the door keeps its words');
});

test('the red dot: on for a sticker not yet looked at, off once the book opens', async () => {
  const { doc } = fakePage();
  const engine = fakeEngine({ owned: { depth: 1 }, stickers: { ac_first: 1 } });
  mountStickerBook({ doc, engine });
  const top = doc.getElementById('sticker-top');
  const dot = top.children.find((c) => c.classList.contains('sb-new'));
  assert.equal(top.hidden, false);
  assert.equal(dot.hidden, true, 'what the save had at load counts as seen');
  engine.life.stickers.ac_100 = 1;
  engine.emit('sticker-earned', { id: 'ac_100' });
  assert.equal(dot.hidden, false, 'a new sticker: the dot');
  assert.match(top.getAttribute('aria-label'), /new sticker/);
  top.click();
  await flush();
  assert.equal(dot.hidden, true, 'opened: the dot goes');
  assert.ok(!doc.getElementById('sticker-book').hidden, 'the book is open');
});

test('a tap on the corner card opens the book on that sticker, with its card showing even on a phone', async () => {
  const { doc } = fakePage();
  const engine = fakeEngine({ owned: { depth: 1 }, stickers: { ac_first: 1, ac_buy1: 1 } });
  mountStickerBook({ doc, engine });
  engine.emit('sticker-book', { id: 'ac_buy1' });   // what trunk.js sends for a tapped card
  await flush();
  const back = doc.getElementById('sticker-book');
  assert.equal(back.hidden, false);
  const card = back.querySelector('.sb-card');
  assert.equal(card.hidden, false, 'the sticker card is open at 428 px');
  assert.ok(card.textContent.includes(STICKER_BY_ID.ac_buy1.name), 'on the asked sticker');
});

test('the corner card: one more line says where the book lives, and a tap asks for the book on its sticker', () => {
  const doc = fakePage().doc;
  const timers = [];
  const ctx = {
    css() {}, life: {}, gentle: true, paused: false, state: {}, brand: { text: (s) => s },
    el(tag, css, text, parent) { const e = doc.createElement(tag); (parent || doc.body).appendChild(e); return e; },
    on() {}, anim: () => ({ finished: Promise.resolve() }), after(ms, fn) { timers.push(fn); return () => {}; },
    has: () => false, switches: { isOn: () => false }, audio: { play() {} }, button: { el: { ownerDocument: doc } },
  };
  ctx.world = doc.body;
  const asked = [];
  const toasts = createStickerToasts(ctx, { onOpen: (id) => asked.push(id) });
  toasts.add(STICKER_BY_ID.ac_first);
  toasts.pump();
  const host = doc.getElementById('stk-notes');
  const card = host.children[0];
  assert.ok(card?.classList.contains('stk-note'));
  const where = card.querySelector('.stk-where');
  assert.equal(where.textContent, STICKER_NOTE_COPY.where);
  assert.ok(card.textContent.includes(STICKER_NOTE_COPY.kicker) && card.textContent.includes(STICKER_BY_ID.ac_first.name), 'the old words are all still there');
  card.click();
  assert.deepEqual(asked, ['ac_first']);
});

test('the corner card never stretches under the phone pile: clearOfNotes keeps its hands off a card the pile holds', () => {
  const el = { style: { bottom: 'auto' }, attrs: { 'data-pile-on': '' }, hasAttribute(k) { return k in this.attrs; }, getBoundingClientRect: () => ({ left: 0, right: 300, top: 300, bottom: 380, width: 300, height: 80 }) };
  const doc = { defaultView: { innerHeight: 781 }, getElementById: () => null };
  assert.equal(clearOfNotes(el, doc), false);
  assert.equal(el.style.bottom, 'auto', 'the pile\'s bottom stays (it was cleared, so top and bottom both held and the card grew)');
});

test('copy: the where line is plain, and the pause door wears the book\'s own pink', () => {
  assert.doesNotMatch(STICKER_NOTE_COPY.where, /[!–—]/);
  const view = readFileSync(new URL('../ui/sticker-book.js', import.meta.url), 'utf8');
  assert.match(view, /#pause #sticker-door \{[^}]*background: #f06ea9/);
  assert.match(view, /#sticker-top \.sb-new \{[^}]*background: #e33d49/, 'the game\'s red dot');
  assert.doesNotMatch(view, /speechSynthesis|SpeechSynthesis/);
});
