/* The one optional question on the recap (lane S, Christmas update 2026-12-16, item 7, permanent; ui/recap/ask.js):
 * once per ended run, never again after three answers or three ignored times, only for a host that counts it, one fixed
 * id on the wire and nothing else. */
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { END_ASK_PICKS, END_ASK_COPY, END_ASK_LIMIT, askDue, askShown, askAnswered, readAsk, endAnswerKey, endAnswerHook, mountAsk } from '../ui/recap/ask.js';

test('five fixed answers, each a key the website counter takes', () => {
  assert.deepEqual([...END_ASK_PICKS], ['more_endings', 'more_toys', 'less_on_screen', 'shorter_run', 'its_good']);
  for (const p of END_ASK_PICKS) {
    assert.match(endAnswerKey(p), /^[a-z0-9_]{1,32}$/);
    assert.equal(typeof END_ASK_COPY.picks[p], 'string');
  }
  assert.equal(endAnswerKey('anything else'), null);
  assert.equal(endAnswerKey('__proto__'), null);
});

test('the draft words carry no exclamation mark and no long dash', () => {
  const all = [END_ASK_COPY.ask, END_ASK_COPY.thanks, ...Object.values(END_ASK_COPY.picks)];
  for (const s of all) assert.doesNotMatch(s, /[!\u2013\u2014]/);
});

test('asked at most once per ended run', () => {
  assert.equal(askDue(undefined, 1), true);
  const s = askShown(undefined, 1);
  assert.equal(askDue(s, 1), false, 'the same run, again (a reload of the ended run)');
  assert.deepEqual(askShown(s, 1), s, 'showing twice for one run counts once');
  assert.equal(askDue(s, 2), true);
  assert.equal(askDue(undefined, 0), false, 'no finished run, no question');
});

test('a shown question counts as ignored until it is answered, and stops after three ignored', () => {
  let s;
  for (let run = 1; run <= END_ASK_LIMIT; run++) { assert.equal(askDue(s, run), true); s = askShown(s, run); }
  assert.equal(readAsk(s).ignored, 3);
  assert.equal(askDue(s, 4), false);
});

test('one answer per run, and three answers end it for good', () => {
  let s;
  for (let run = 1; run <= END_ASK_LIMIT; run++) {
    s = askShown(s, run);
    const a = askAnswered(s, run);
    assert.ok(a);
    assert.equal(askAnswered(a, run), null, 'a second answer on the same run is refused');
    s = a;
  }
  assert.deepEqual(readAsk(s), { run: 3, got: 3, answered: 3, ignored: 0 });
  assert.equal(askDue(s, 4), false);
  assert.equal(askAnswered(askShown(undefined, 2), 1), null, 'an answer for a run that was not shown is refused');
});

test('mixed: two answers and two ignored still asks once more', () => {
  let s = askShown(undefined, 1); s = askAnswered(s, 1);
  s = askShown(s, 2);
  s = askShown(s, 3); s = askAnswered(s, 3);
  s = askShown(s, 4);
  assert.deepEqual(readAsk(s), { run: 4, got: 3, answered: 2, ignored: 2 });
  assert.equal(askDue(s, 5), true);
});

test('a broken stored value reads as nothing asked yet', () => {
  for (const raw of [null, 7, 'x', { run: -1, answered: 'a', ignored: 1.5 }]) assert.deepEqual(readAsk(raw), { run: 0, got: 0, answered: 0, ignored: 0 });
});

test('the hook: only for a hosted page whose host sent caps.endAnswer true', () => {
  const base = { hosted: true, send: () => {}, extras: {}, runNo: () => 1 };
  assert.equal(endAnswerHook({ ...base, caps: {} }), null, 'desktop CCP, the standalone, an older website');
  assert.equal(endAnswerHook({ ...base, caps: { endAnswer: 'yes' } }), null);
  assert.equal(endAnswerHook({ ...base, hosted: false, caps: { endAnswer: true } }), null, 'no host, nowhere to send it');
  assert.ok(endAnswerHook({ ...base, caps: { endAnswer: true } }));
});

test('the hook sends one fixed id and nothing else, and writes the save', () => {
  const sent = [], extras = {};
  let saves = 0, runs = 1;
  const hook = endAnswerHook({ caps: { endAnswer: true }, hosted: true, send: (t, f) => sent.push([t, f]), extras, save: () => { saves++; }, runNo: () => runs });
  assert.equal(hook.due(), true);
  hook.shown();
  assert.equal(saves, 1);
  assert.equal(hook.answer('free text'), false);
  assert.equal(hook.answer('more_toys'), true);
  assert.equal(hook.answer('its_good'), false, 'one answer a run');
  assert.deepEqual(sent, [['end-answer', { pick: 'more_toys' }]]);
  assert.deepEqual(extras.endAsk, { run: 1, got: 1, answered: 1, ignored: 0 });
  assert.equal(hook.due(), false);
  runs = 2;
  assert.equal(hook.due(), true);
});

function fakeDoc() {
  const make = (tag) => {
    const e = { tag, children: [], listeners: {}, dataset: {}, attrs: {}, textContent: '', className: '', isConnected: true,
      setAttribute(k, v) { this.attrs[k] = v; }, append(...c) { this.children.push(...c); }, replaceChildren(...c) { this.children = c; },
      addEventListener(t, f) { (this.listeners[t] ||= []).push(f); }, remove() { this.isConnected = false; },
      click(ev = { isTrusted: true }) { for (const f of this.listeners.click || []) f(ev); } };
    return e;
  };
  const timers = [];
  return { createElement: make, defaultView: { setTimeout: (f) => timers.push(f) }, timers };
}

test('the card line: five buttons, one tap, a thank you, then it folds away', () => {
  const doc = fakeDoc(), parent = { children: [], append(c) { this.children.push(c); } }, sent = [];
  const hook = endAnswerHook({ caps: { endAnswer: true }, hosted: true, send: (t, f) => sent.push([t, f]), extras: {}, runNo: () => 4 });
  const box = mountAsk({ doc, parent, hook, calm: () => true });
  assert.ok(box);
  assert.equal(parent.children[0], box);
  const [q, row] = box.children;
  assert.equal(q.textContent, END_ASK_COPY.ask);
  assert.deepEqual(row.children.map((b) => b.dataset.pick), [...END_ASK_PICKS]);
  assert.ok(!box.children.some((c) => c.tag === 'input' || c.tag === 'textarea'), 'no text box');
  row.children[2].click({ isTrusted: false });
  assert.deepEqual(sent, [], 'a script click is not the player');
  row.children[2].click();
  row.children[3].click();
  assert.deepEqual(sent, [['end-answer', { pick: 'less_on_screen' }]]);
  assert.equal(box.children.length, 1);
  assert.equal(box.children[0].textContent, END_ASK_COPY.thanks);
  doc.timers.forEach((f) => f());
  assert.equal(box.isConnected, false, 'folded away');
  assert.equal(mountAsk({ doc, parent, hook }), null, 'not again on the same run');
});

test('wiring: main.js hands the hook, the recap mounts it last in Next run, the contract names the frame', () => {
  const main = readFileSync(new URL('../main.js', import.meta.url), 'utf8');
  assert.match(main, /endAnswer: endAnswerHook\(\{ caps: init\.caps, hosted: bridge\.isHosted, send: bridge\.send, extras, save: persist, runNo: \(\) => life\.runs \}\)/);
  const recap = readFileSync(new URL('../ui/recap/recap.js', import.meta.url), 'utf8');
  assert.match(recap, /if \(hooks\.endAnswer\) \{ try \{ mountAsk\(\{ doc, parent: next, hook: hooks\.endAnswer, calm \}\); \} catch \(err\) \{ console\.warn\('end-of-run question:', err\); \} \}/, 'a fault in the question never breaks the end-of-run card');
  assert.equal(recap.split('mountAsk(').length - 1, 1, 'the one call, guarded');
  const contract = readFileSync(new URL('../CONTRACT.md', import.meta.url), 'utf8');
  assert.match(contract, /\| `end-answer` \| `pick` \|/);
  assert.match(contract, /endAnswer: bool,/);
  for (const p of END_ASK_PICKS) assert.ok(contract.includes(p), p);
});
