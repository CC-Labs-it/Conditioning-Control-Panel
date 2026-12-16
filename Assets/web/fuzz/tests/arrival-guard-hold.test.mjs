// Owner 2026-11-30 (phone beta): a sticker note that arrives while the player mashes the main button stays untappable for
// at least 2 s, past the burst rule's 1.2 s ceiling. Other guarded sources keep the burst rule alone.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createArrivalGuard, holdFor, HOLD_MS, GUARD_ATTR, GUARDED_SOURCES } from '../ui/arrival-guard.js';

test('only the sticker note carries a 2 s hold, and it is a guarded source', () => {
  assert.equal(holdFor({ sel: '#stk-notes > .stk-note' }), 2000);
  assert.equal(holdFor({ sel: '#l-toast > .toast' }), 0);
  assert.equal(holdFor(null), 0);
  for (const sel of Object.keys(HOLD_MS)) assert.ok(GUARDED_SOURCES.includes(sel), sel);
});

function fakePage() {
  let t = 0;
  const timers = [];
  const attrs = new Set();
  const el = { isConnected: true, setAttribute: (k) => attrs.add(k), removeAttribute: (k) => attrs.delete(k), has: (k) => attrs.has(k) };
  const win = {
    performance: { now: () => t },
    setTimeout: (fn, ms) => { timers.push({ at: t + ms, fn }); return timers.length; },
    clearTimeout: (id) => { if (timers[id - 1]) timers[id - 1].fn = null; },
  };
  const listeners = [];
  const doc = { defaultView: win, getElementById: (id) => (id === 'arrival-guard-css' ? {} : null), head: { appendChild() {} }, createElement: () => ({}),
    addEventListener: (type, fn) => listeners.push(fn), removeEventListener() {} };
  const press = () => { for (const fn of listeners) fn({ target: { closest: (s) => (s === '#btn' ? {} : null) } }); };
  const advance = (ms) => {
    const end = t + ms;
    for (;;) {
      const due = timers.filter((x) => x.fn && x.at <= end).sort((a, b) => a.at - b.at)[0];
      if (!due) break;
      t = due.at; const fn = due.fn; due.fn = null; fn();
    }
    t = end;
  };
  return { doc, win, el, press, advance, now: () => t };
}

test('a sticker note stays guarded for 2 s through a burst that never stops', () => {
  const p = fakePage();
  const g = createArrivalGuard({ doc: p.doc, win: p.win, now: p.now });
  for (let i = 0; i < 5; i++) { p.press(); p.advance(150); }   // the burst began before the note
  g.guard(p.el, { hold: holdFor({ sel: '#stk-notes > .stk-note' }) });
  for (let i = 0; i < 12; i++) { p.press(); p.advance(150); }   // 1.8 s of mashing
  assert.ok(p.el.has(GUARD_ATTR), 'still guarded at 1.8 s');
  p.advance(250);
  assert.ok(!p.el.has(GUARD_ATTR), 'released by 2.05 s');
});

test('without a hold the burst ceiling still releases at 1.2 s', () => {
  const p = fakePage();
  const g = createArrivalGuard({ doc: p.doc, win: p.win, now: p.now });
  for (let i = 0; i < 5; i++) { p.press(); p.advance(150); }
  g.guard(p.el);
  for (let i = 0; i < 9; i++) { p.press(); p.advance(150); }   // 1.35 s
  assert.ok(!p.el.has(GUARD_ATTR));
});
