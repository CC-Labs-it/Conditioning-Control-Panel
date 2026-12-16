/* T&C 1.0.1 (owner 2026-12-02, #tnc-feedback): people picked their ending on autopilot. Every seed says it picks the
 * ending, the shelf order is the run's own with Go Outside last, every set card and ending card whose ending the player
 * already has wears an "Already seen" sticker, and buying into such a set asks first (ui/fate-look.js, ui/shop.js,
 * ui/shop-tip.js, ui/app.js, ui/cards.js). */
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { SEEDS, FATE_BY_ID, ALL_SETS } from '../data/fate.js';
import { BY_ID } from '../data/items.js';
import { FATE_AGAIN, FATE_PICK_TAG, FATE_SEEN_TAG, asksAgain, endingOfCard, fateMarks, fatePickLine, mapSeen, seedOrder, seenEnding } from '../ui/fate-look.js';
import { createLife, recordEnding } from '../sim/save.js';
import * as E from '../sim/economy.js';

const src = (p) => readFileSync(new URL('../' + p, import.meta.url), 'utf8');
const OUTSIDE = FATE_BY_ID.outside.cards[0];
const bad = (s) => ['!', String.fromCharCode(8211), String.fromCharCode(8212)].some((c) => s.includes(c));

test('the shelf order: every seed once, the same for one run, Go Outside always last, and the first one varies', () => {
  const firsts = new Set();
  for (let seed = 1; seed < 400; seed += 7) {
    const order = seedOrder(seed);
    assert.deepEqual([...order].sort(), [...SEEDS].sort(), 'a permutation of the seeds');
    assert.equal(order.at(-1), OUTSIDE, 'Go Outside last');
    assert.deepEqual(seedOrder(seed), order, 'the same run keeps its order');
    firsts.add(order[0]);
  }
  assert.ok(firsts.size >= 3, `the first card changes from run to run (${[...firsts].join()})`);
  assert.ok(!firsts.has(OUTSIDE));
  assert.equal(seedOrder(2 ** 32 - 1).at(-1), OUTSIDE);   // main.js seeds a run with up to 2^32
  assert.equal(seedOrder(0).length, SEEDS.length);
  assert.match(src('ui/shop.js'), /fateShelf\(raw, picked, picked \? raw : offered\(99\), seedOrder\(run\.seed\)\)/);
});

test('every seed says it picks the ending, on its face and in its tip; later cards do not', () => {
  const doc = { createElement: () => ({ setAttribute() {}, className: '', textContent: '' }) };
  for (const id of SEEDS) {
    assert.ok(fateMarks(doc, BY_ID[id]).some((m) => m.className === 'fate-pick-tag' && m.textContent === FATE_PICK_TAG), id);
    const line = fatePickLine(BY_ID[id]);
    assert.match(line, /decides how this run ends/, id);
    assert.ok(!bad(line), id);
  }
  /* a theme set names the theme the player picked, never the ending */
  assert.match(fatePickLine(BY_ID[FATE_BY_ID.unit.cards[0]]), /Drone/);
  assert.doesNotMatch(fatePickLine(BY_ID[FATE_BY_ID.unit.cards[0]]), /Unit Complete/);
  for (const set of ALL_SETS) for (const id of set.cards.slice(1)) assert.ok(!fateMarks(doc, BY_ID[id]).some((m) => m.className === 'fate-pick-tag'), id);
  assert.match(src('ui/shop.js'), /isSeed\(item\.id\)[^\n]*fate-pick[^\n]*fatePickLine\(item\)/);
  assert.match(src('ui/shop-tip.js'), /'\.fate-pick'/);
});

test('Already seen: every card of a set and its ending know their ending, and wear the sticker once it is in the life', () => {
  for (const set of ALL_SETS) for (const id of [...set.cards, set.end]) assert.equal(endingOfCard(BY_ID[id]), set.end, id);
  assert.equal(endingOfCard(BY_ID.overlay), null);
  const life = createLife();
  const card = BY_ID[FATE_BY_ID.button.cards[2]], end = BY_ID.o_out, other = BY_ID[FATE_BY_ID.unit.cards[0]];
  assert.equal(seenEnding(life, card), false, 'a first run has seen nothing');
  const run = E.createRun();
  recordEnding(life, run, 'o_out');
  assert.equal(seenEnding(life, card), true);
  assert.equal(seenEnding(life, end), true, 'the ending card too');
  assert.equal(seenEnding(life, other), false, 'another set stays clean');
  assert.equal(seenEnding(null, card), false);
  /* the shop paints it on every fate tile from the life, and the tip copies it while it shows */
  const shop = src('ui/shop.js');
  assert.match(shop, /if \(endingOfCard\(item\)\) \{ seen = doc\.createElement\('i'\); seen\.className = 'fate-seen'; seen\.textContent = FATE_SEEN_TAG;/);
  assert.match(shop, /seenEnding\(engine\.life, it\)/);
  assert.match(src('ui/shop-tip.js'), /'\.fate-seen'/);
  /* the Guide map shows it ONCE per set (owner 2026-12-02): on the set's ending card only, never its other cards or the road end */
  for (const set of ALL_SETS) {
    const seen = createLife();
    recordEnding(seen, E.createRun(), set.end);
    assert.equal(mapSeen(seen, BY_ID[set.end]), true, `${set.id}: the ending card wears it`);
    for (const id of set.cards) {
      if (id === set.end) continue;
      assert.equal(mapSeen(seen, BY_ID[id]), false, `${set.id}: ${id} on the map stays clean`);
      assert.equal(seenEnding(seen, BY_ID[id]), true, `${set.id}: ${id} in the shop keeps it`);
    }
    assert.equal(set.cards.filter((id) => mapSeen(seen, BY_ID[id])).length + (set.cards.includes(set.end) ? 0 : 1), 1, `${set.id}: one sticker on the map`);
  }
  assert.equal(mapSeen(createLife(), BY_ID.o_out), false, 'nothing before the ending is in the life');
  assert.equal(mapSeen(life, null), false);
  const map = src('ui/guide-map.js');
  assert.match(map, /function paintSeen\(b, item\) \{\s*const s = mapSeen\(ctx\.life, item\);/);
  assert.match(map, /paintSeen\(b, BY_ID\[id\]\);/);
  assert.match(map, /if \(id === ROAD_END\) \{ paintRoadEnd\(b, st\); continue; \}/, 'the road end stays clean: its set ending card carries the sticker');
  assert.match(src('ui/fate-look.js'), /\.gr \.tk \.fate-seen \{[^}]*background: #fbf6ee;/);
  /* the sticker is drawn in the paper look and kept readable on a phone tile */
  assert.match(src('ui/fate-look.js'), /\.row\.fate \.fate-seen \{[^}]*background: #fbf6ee;[^}]*font: 800 10px/);
  assert.ok(!bad(FATE_SEEN_TAG) && FATE_SEEN_TAG.length <= 14);
});

test('buying into a seen set asks first; a first run, a fresh set or a picked run never does', () => {
  const life = createLife(), seed = BY_ID[FATE_BY_ID.button.cards[0]];
  assert.equal(asksAgain(life, seed, null), false, 'a first run is never asked');
  recordEnding(life, E.createRun(), 'o_out');
  assert.equal(asksAgain(life, seed, null), true);
  assert.equal(asksAgain(life, BY_ID[FATE_BY_ID.unit.cards[0]], null), false, 'a set not seen yet');
  assert.equal(asksAgain(life, seed, 'button'), false, 'once a set is picked');
  assert.equal(asksAgain(life, BY_ID[FATE_BY_ID.button.cards[1]], null), false, 'only the card that buys into the set');
  assert.equal(asksAgain(life, BY_ID.overlay, null), false);
  for (const s of Object.values(FATE_AGAIN)) assert.ok(s && !bad(s), s);
  assert.doesNotMatch(FATE_AGAIN.title + FATE_AGAIN.body, /Living Button|Go Outside|Drone|Bimbodoll|Museum/);
});

test('the question card: Pick another, an outside tap and the pause (Escape) cancel; Keep going buys as before', () => {
  const app = src('ui/app.js');
  const at = app.indexOf('asksAgain(engine.life, it, fateOf(engine.run))');
  assert.ok(at > 0, 'press() asks');
  const block = app.slice(at, at + 1400);
  assert.ok(app.indexOf("it.kind === 'end' && id !== 'onemore'") < at, 'after the fork and ending cards');
  assert.ok(at < app.indexOf('const riders = ridersOf(id)'), 'before the terms card');
  assert.match(block, /dismiss: true/);
  assert.match(block, /engine\.subscribe\('pause', \(\) => fateAsk\?\.close\(\)\)/);
  assert.match(block, /engine\.subscribe\('suspend'/);
  assert.match(block, /press\(id, row, true\)/);
  assert.match(block, /FATE_AGAIN\.back/);
  assert.doesNotMatch(block, /keydown|'Escape'/, 'the card never takes Escape from the pause');
});

test('cards.js: a dismissable card closes on a tap on its backdrop, never on a tap inside the card', async () => {
  const { createCards } = await import('../ui/cards.js');
  const make = (tag) => {
    const el = { tag, children: [], listeners: {}, attrs: {}, textContent: '', hidden: false, className: '', style: {}, parent: null,
      appendChild(c) { c.parent = this; this.children.push(c); return c; }, setAttribute(k, v) { this.attrs[k] = v; },
      removeAttribute(k) { delete this.attrs[k]; }, toggleAttribute(k, on) { if (on) this.attrs[k] = ''; else delete this.attrs[k]; },
      hasAttribute(k) { return k in this.attrs; }, getAttribute(k) { return this.attrs[k] ?? null; },
      addEventListener(t, f) { (this.listeners[t] ||= []).push(f); }, fire(t, ev) { for (const f of this.listeners[t] || []) f(ev); },
      remove() { if (this.parent) this.parent.children = this.parent.children.filter((c) => c !== this); this.parent = null; } };
    const set = new Set();
    el.classList = { add: (c) => set.add(c), remove: (c) => set.delete(c), contains: (c) => set.has(c), toggle: (c, on) => (on ? set.add(c) : set.delete(c)) };
    return el;
  };
  const doc = { createElement: make, body: make('body') };
  const host = make('div');
  const cards = createCards(doc, host);
  let dismissed = 0, closed = 0;
  cards.open({ title: 'T', body: 'B', dismiss: true, onDismiss: () => { dismissed++; }, onClose: () => { closed++; }, buttons: [{ label: 'Yes' }, { label: 'Back' }] });
  const back = host.children[0], card = back.children[0];
  back.fire('click', { target: card });
  assert.equal(host.children.length, 1, 'a tap inside the card keeps it');
  back.fire('click', { target: back });
  assert.equal(host.children.length, 0, 'a tap outside closes it');
  assert.equal(dismissed, 1);
  assert.equal(closed, 1);
  cards.open({ title: 'T', buttons: [{ label: 'OK' }] });   // a card without dismiss ignores the backdrop, as before
  host.children[0].fire('click', { target: host.children[0] });
  assert.equal(host.children.length, 1);
});
