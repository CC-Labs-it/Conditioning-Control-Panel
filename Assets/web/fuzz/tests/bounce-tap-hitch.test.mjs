// Tap hitch (owner on his iPhone, 2026-11-30, mid game after the Pictures fork: "every tap makes the floating buttons
// stutter for a millisec, as well as everything else"). A button face that answers a tap in words (the fortune teller's
// readout, the "Are you still watching?" box) moved every bouncing copy to a fresh clone on every tap: a dozen copies
// threw their subtree away (with the pendulum's composited layer), painted the whole face again, stood the pendulum at
// its stylesheet angle for a frame (the stutter itself: 228 copy-frames in 16 taps on dev/tap-hitch.mjs), and each read
// its own offsetWidth right after the write (a dozen forced style and layout passes in one frame).
// Pinned here: patchFace() brings a copy up to date in place and keeps the mirrored swing; a copy whose live face changed
// in a way a plain patch cannot follow still clones whole; one layout read answers for a wave of copies.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { patchFace, sharedFaceSize } from '../ui/bouncing-art.js';

/* ---- a small DOM: elements, text, attributes, the selectors patchFace and a clone use ---- */
class Node_ {
  constructor(type) { this.nodeType = type; this.parentNode = null; }
  get nextSibling() { const p = this.parentNode; if (!p) return null; const i = p.childNodes.indexOf(this); return p.childNodes[i + 1] || null; }
}
class Text_ extends Node_ {
  constructor(data) { super(3); this.data = data; this.nodeName = '#text'; }
  cloneNode() { return new Text_(this.data); }
  html() { return this.data; }
}
class El extends Node_ {
  constructor(tag) {
    super(1); this.tagName = this.nodeName = tag.toUpperCase(); this.attrs = new Map(); this.childNodes = [];
    const el = this;
    this.style = {
      get transform() { return /(?:^|;)\s*transform\s*:\s*([^;]*)/.exec(el.getAttribute('style') || '')?.[1]?.trim() || ''; },
      set transform(v) { const rest = (el.getAttribute('style') || '').replace(/(^|;)\s*transform\s*:[^;]*;?/g, '$1').replace(/;\s*$/, '').trim(); el.setAttribute('style', (rest ? rest + ';' : '') + (v ? 'transform:' + v : '')); },
    };
    this.classList = { contains: (c) => (el.getAttribute('class') || '').split(/\s+/).includes(c) };
    this.writes = 0;
  }
  get attributes() { return [...this.attrs].map(([name, value]) => ({ name, value })); }
  getAttribute(n) { return this.attrs.has(n) ? this.attrs.get(n) : null; }
  setAttribute(n, v) { this.attrs.set(n, String(v)); this.writes++; }
  removeAttribute(n) { if (this.attrs.delete(n)) this.writes++; }
  hasAttribute(n) { return this.attrs.has(n); }
  get firstChild() { return this.childNodes[0] || null; }
  get firstElementChild() { return this.childNodes.find((n) => n.nodeType === 1) || null; }
  append(...ns) { for (const n of ns) { n.parentNode = this; this.childNodes.push(n); } return this; }
  replaceChildren(...ns) { this.childNodes = []; this.replaced = (this.replaced || 0) + 1; this.append(...ns); }
  cloneNode() { const c = new El(this.tagName); for (const [k, v] of this.attrs) c.attrs.set(k, v); c.append(...this.childNodes.map((n) => n.cloneNode(true))); return c; }
  matches(sel) { return sel.split(',').some((s) => { s = s.trim(); if (s.startsWith('.')) return this.classList.contains(s.slice(1)); if (s.startsWith('[')) return this.hasAttribute(s.slice(1, -1)); return this.tagName === s.toUpperCase(); }); }
  querySelectorAll(sel) { const out = []; const walk = (n) => { for (const c of n.childNodes) if (c.nodeType === 1) { if (c.matches(sel)) out.push(c); walk(c); } }; walk(this); return out; }
  querySelector(sel) { return this.querySelectorAll(sel)[0] || null; }
  html() { const a = [...this.attrs].map(([k, v]) => ` ${k}="${v}"`).join(''); return `<${this.tagName.toLowerCase()}${a}>${this.childNodes.map((n) => n.html()).join('')}</${this.tagName.toLowerCase()}>`; }
}
const h = (tag, attrs = {}, ...kids) => { const e = new El(tag); for (const [k, v] of Object.entries(attrs)) e.attrs.set(k, v); e.append(...kids.map((k) => (typeof k === 'string' ? new Text_(k) : k))); return e; };

/* The fortune teller as button-face-art.js draws it, on the live button. */
function oracle({ answered = false, readout = 'Tap on center', strong = null, swing = '25.8deg' } = {}) {
  return h('span', { class: 'fz-face', id: 'live-face' },
    h('span', { class: 'tc-oracle' + (answered ? ' answered' : '') },
      h('span', { class: 'tc-theatre', 'aria-hidden': 'true' },
        h('span', { class: 'tc-pend', style: `transform: rotate(${swing})` }, h('span', { class: 'tc-chain' }),
          h('span', { class: 'tc-ball' }, h('span', { class: 'tc-eight' }, '8'), h('span', { class: 'tc-window' }, h('i'))))),
      h('span', { class: 'tc-oracle-lettering' }, h('small', {}, 'FORTUNE TELLER'),
        strong || h('strong', {}, 'Will I go', h('br'), h('em', {}, 'deeper?')),
        h('span', { class: 'tc-readout', 'aria-label': 'reading' }, readout))));
}
/** What faceCopy() makes of a live face: ids and labels gone, no swing angle, no hearts, its own box style. */
function cloneLike(live) {
  const c = live.cloneNode(true);
  for (const n of [c, ...c.querySelectorAll('[id],[aria-label]')]) { n.removeAttribute('id'); n.removeAttribute('aria-label'); }
  const p = c.querySelector('.tc-pend'); if (p) p.style.transform = '';
  for (const n of c.querySelectorAll('.tc-emi-heart')) n.parentNode.childNodes.splice(n.parentNode.childNodes.indexOf(n), 1);
  c.setAttribute('style', 'position:absolute;left:0;top:0;width:max-content;transform-origin:0 0;transform:scale(0.4)');
  return c;
}
/** A copy's markup with its own box and its mirrored swing left out: what the player compares against the button. */
const shown = (el) => { const c = el.cloneNode(true); c.removeAttribute('style'); const p = c.querySelector('.tc-pend'); if (p) { p.style.transform = ''; if (!p.getAttribute('style')) p.removeAttribute('style'); } return c.html(); };

test('a tap that changes the words and the window is followed in place, the swing kept', () => {
  const copy = cloneLike(oracle());
  const pend = copy.querySelector('.tc-pend'), readout = copy.querySelector('.tc-readout');
  pend.style.transform = 'rotate(-12deg)';   // what the copy mirrors this frame
  const live = oracle({ answered: true, readout: 'Perfect · +1.2K', swing: '-12deg' });
  assert.equal(patchFace(live, copy), true);
  assert.equal(shown(copy), shown(cloneLike(live)), 'the copy shows what a fresh clone would');
  assert.equal(copy.querySelector('.tc-pend'), pend, 'the swing element (its layer) is the same one');
  assert.equal(copy.querySelector('.tc-readout'), readout, 'the readout element is the same one');
  assert.equal(pend.style.transform, 'rotate(-12deg)', 'the pendulum never drops to the stylesheet angle');
  assert.equal(copy.getAttribute('style').includes('scale(0.4)'), true, 'the copy keeps its own fit');
  assert.equal(copy.querySelector('[id],[aria-label]'), null, 'no id or label comes over from the live face');
});

test('new words with new markup come over inside their element, the rest untouched', () => {
  const copy = cloneLike(oracle());
  const pend = copy.querySelector('.tc-pend');
  const live = oracle({ answered: true, strong: h('strong', {}, 'Signs point to yes') });
  assert.equal(patchFace(live, copy), true);
  assert.equal(shown(copy), shown(cloneLike(live)));
  assert.equal(copy.querySelector('.tc-pend'), pend);
  assert.equal(copy.querySelector('.tc-oracle').replaced, undefined, 'only the words element was rebuilt');
});

test('a change a plain patch cannot follow still clones whole', () => {
  const copy = cloneLike(oracle());
  const swap = oracle(); swap.childNodes[0].childNodes[0].append(h('span', { class: 'tc-pend' }));   // a second swing
  assert.equal(patchFace(swap, copy), false);
  const emi = h('span', { class: 'fz-face' }, h('span', { class: 'tc-emi' }, h('span', { class: 'xe-f' })));
  assert.equal(patchFace(emi, cloneLike(emi)), false, "EMI's drawn face is never patched");
  const theatre = oracle(); theatre.childNodes[0].childNodes.reverse();   // the swing's part moved: shape changed around it
  assert.equal(patchFace(theatre, cloneLike(oracle())), false, 'a reshaped part that holds the swing clones whole');
  const face = h('span', { class: 'fz-face' }, h('b', {}, 'Are you still watching?'));
  const other = h('span', { class: 'fz-face' }, h('i', {}, 'x'));
  const copy2 = cloneLike(face);
  assert.equal(patchFace(other, copy2), true, 'plain markup with no swing inside comes over as a clone brings it');
  assert.equal(shown(copy2), shown(cloneLike(other)));
});

test('the pet hearts a clone leaves out are left out of a patch too', () => {
  const live = oracle();
  const copy = cloneLike(live);
  live.childNodes[0].append(h('span', { class: 'tc-emi-heart' }));
  live.querySelector('.tc-readout').childNodes[0].data = 'Tap for a reading';
  assert.equal(patchFace(live, copy), true);
  assert.equal(copy.querySelector('.tc-emi-heart'), null);
  assert.equal(copy.querySelector('.tc-readout').childNodes[0].data, 'Tap for a reading');
});

test('the "Are you still watching?" box follows its button and its bar in place', () => {
  const box = (title, btn, pos) => h('span', { class: 'fz-face' }, h('span', { class: 'tc-playerbox', style: `--tc-pos: ${pos}` },
    h('b', {}, title), h('span', { class: 'tc-playbtn' }, h('i', { 'aria-hidden': 'true' }), h('span', {}, btn)), h('span', { class: 'tc-time', 'aria-hidden': 'true' })));
  const copy = cloneLike(box('Are you still watching?', 'Continue watching', '70%'));
  const live = box('Still here?', 'Next episode', '12%');
  assert.equal(patchFace(live, copy), true);
  assert.equal(shown(copy), shown(cloneLike(live)));
});

test('one layout read answers for every copy of the same face at the same count', () => {
  const watch = {};
  let reads = 0;
  const read = () => { reads++; return { w: 310, h: 169 }; };
  for (let i = 0; i < 12; i++) { const got = sharedFaceSize(watch, '7|32px', read); assert.deepEqual([got.w, got.h], [310, 169]); }
  assert.equal(reads, 1, 'a wave of twelve re-clones reads layout once');
  sharedFaceSize(watch, '8|32px', read);
  assert.equal(reads, 2, 'the next count reads again');
  sharedFaceSize({}, '8|32px', read);
  assert.equal(reads, 3, 'another face reads its own');
  let n = 0;
  const empty = () => { n++; return { w: 0, h: 0 }; };
  sharedFaceSize(watch, '9|32px', empty); sharedFaceSize(watch, '9|32px', empty);
  assert.equal(n, 2, 'art with no size yet is never kept for the others');
  sharedFaceSize(null, '9|32px', read); sharedFaceSize(null, '9|32px', read);
  assert.equal(reads, 5, 'a copy with no watcher reads for itself, as before');
});

test('the copies follow through patchFace and measure through sharedFaceSize', () => {
  const src = readFileSync(new URL('../ui/bouncing-art.js', import.meta.url), 'utf8');
  const mirror = src.slice(src.indexOf('function mirror()'), src.indexOf('function sync()'));
  assert.ok(mirror.indexOf('patchFace(live, node.firstElementChild)') >= 0 && mirror.indexOf('patchFace(') < mirror.indexOf('renderBounce('), 'mirror() tries a patch before a clone');
  const sync = src.slice(src.indexOf('function sync()'));
  assert.match(sync, /sharedFaceSize\(/);
  assert.doesNotMatch(sync.slice(0, sync.indexOf('return {')), /faceFit\(art\?\.offsetWidth/, 'no copy reads its own offsetWidth outside the shared read');
});
