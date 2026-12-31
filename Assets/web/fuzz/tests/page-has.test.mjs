// Phone beta perf round, lane 0 (2026-11-30, handoff-1130/tc-beta-perf PLAN.md "Lane 0, FOUNDATION"): no style rule
// hangs a :has() on the page's big anchors (html, body, #world, #stage, #counter, #page). Such a rule makes the engine
// test it again, and restyle from the anchor down, whenever any element under the anchor arrives or leaves (a tap float,
// a spark, a counter digit): half the late game's style time on the phone probe. The module that owns the state sets an
// attribute on the anchor instead (ui/state-marks.js), and the rule reads that.
//
// Allowed: rules that only exist while an ending or the Expo is mounted (they are not on the page during play), and the
// cockpit's Safari pinch pair, whose #pause test only runs in the `pause` pinch mode (a tune-host switch, not the default).
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync, readdirSync, statSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

const ROOT = fileURLToPath(new URL('..', import.meta.url));

const ALLOWED_FILES = ['ui/adcard/button-ending.js', 'ui/unlocks/themes-a/bambi-interior.js'];
const ALLOWED_DIRS = ['ui/expo/'];
const ALLOWED_SUBJECTS = [['ui/cockpit.js', 'html[data-phone-cockpit][data-safari-pinch=pause]']];

/** Comments out of the way (same length, newlines kept), so a mention of :has() in prose is never read as a rule.
 *  A comment opener counts only at a line start or after a gap or punctuation, never inside 'image/*' or 'https://'. */
function blankComments(text) {
  const blank = (s) => s.replace(/[^\n]/g, ' ');
  return text
    .replace(/(^|[\s;{}(),])(\/\*[\s\S]*?\*\/)/g, (m, pre, c) => pre + blank(c))
    .replace(/(^|[\s;{}])(\/\/[^\n]*)/gm, (m, pre, c) => pre + blank(c));
}

/** The index of the '(' that opens the group `at` sits in, or -1 if it is at the top of its selector list. */
function openGroup(text, at) {
  let depth = 0;
  for (let k = at; k >= 0; k--) {
    const c = text[k];
    if (c === ')' || c === ']') depth++;
    else if (c === '(' || c === '[') { if (depth === 0) return c === '(' ? k : -1; depth--; }
    else if (depth === 0 && '{};`\'"'.includes(c)) return -1;
  }
  return -1;
}

/** The compound selector a `:has(` at index i belongs to: `body` in `html body:has(x) #a`, `.r:is(` in `.r:is(.a,:has(x))`. */
function subjectOf(text, i) {
  let j = i, depth = 0;
  while (j > 0) {
    const c = text[j - 1];
    if (c === ')' || c === ']') { depth++; j--; continue; }
    if (c === '(' || c === '[') {
      if (depth > 0) { depth--; j--; continue; }
      if (c === '(') { j--; continue; }   // inside :is( / :where( / :not( of the same compound
      break;
    }
    if (depth > 0) { j--; continue; }
    if (/\s/.test(c) || c === ',') {
      const open = openGroup(text, j - 1);
      if (open >= 0) { j = open + 1; continue; }   // an argument of a logical pseudo: its compound owns the :has
      break;
    }
    if ('>+~{};`\'"=?'.includes(c)) break;
    j--;
  }
  return text.slice(j, i).trim();
}

const ANCHOR_TAG = /^(html|body|:root)(?![\w-])/;
const ANCHOR_ID = /#(world|stage|counter|page)(?![\w-])/;
const pageAnchored = (subject) => ANCHOR_TAG.test(subject) || ANCHOR_ID.test(subject);

function files() {
  const out = ['styles.css', 'index.html', 'main.js'];
  const walk = (dir) => {
    for (const name of readdirSync(join(ROOT, dir))) {
      const rel = dir + '/' + name, st = statSync(join(ROOT, rel));
      if (st.isDirectory()) walk(rel);
      else if (/\.(m?js|css|html)$/.test(name)) out.push(rel);
    }
  };
  walk('ui'); walk('fx');
  return out;
}

function hasUses() {
  const out = [];
  for (const rel of files()) {
    const text = blankComments(readFileSync(join(ROOT, rel), 'utf8'));
    for (let i = text.indexOf(':has('); i >= 0; i = text.indexOf(':has(', i + 5)) {
      const line = text.slice(0, i).split('\n').length;
      out.push({ rel, line, subject: subjectOf(text, i) });
    }
  }
  return out;
}

test('the scanner reads the compound a :has() hangs on', () => {
  const at = (s) => subjectOf(s, s.indexOf(':has('));
  assert.equal(at('body:has(.expo-root) #home-tip {}'), 'body');
  assert.equal(at('html[data-phone-cockpit] body:has(#cards .backdrop) #home-tip {}'), 'body');
  assert.equal(at('html[data-x=pause]:has(#pause:not([hidden])) body {}'), 'html[data-x=pause]');
  assert.equal(at('  #stage:has(> #l-ticker.on) { padding-top: 1px; }'), '#stage');
  assert.equal(at('#btn-zone:has(#btn[data-art-face=tr-pendulum]) {height:148px}'), '#btn-zone');
  assert.equal(at('.expo-root:is(.expo-leaving,:has(.expo-reading-card:not([hidden]))) .g{}'), '.expo-root:is(.expo-leaving,');
  assert.equal(at('body[data-unit-running] #shop[hidden]:has(.row){display:flex}'), '#shop[hidden]');
  assert.equal(at('ctx.css(`#counter:has(#count[hidden]) #fz-roll { display:none; }`)'), '#counter');
  for (const s of ['body', 'html[data-a]', '#stage', '#counter', '#world', '#page', ':root']) assert.ok(pageAnchored(s), s);
  for (const s of ['#btn-zone', '.xe', '#shop[hidden]', '.expo-root:is(.a,', '#stagehand', 'bodyish', '.mm-rows']) assert.ok(!pageAnchored(s), s);
  assert.equal(blankComments('a /* body:has(x) */ b // #stage:has(y)\nc').includes(':has('), false);
  assert.equal(blankComments("accept = 'image/*'; x /* y */").includes("'image/*'"), true, 'a glob in a string is not a comment');
});

test('no style rule hangs :has() on html, body, #world, #stage, #counter or #page', () => {
  const uses = hasUses();
  assert.ok(uses.length >= 20, `the scan sees the narrow :has() rules too (${uses.length})`);
  const allowed = ({ rel, subject }) => ALLOWED_FILES.includes(rel) || ALLOWED_DIRS.some((d) => rel.startsWith(d))
    || ALLOWED_SUBJECTS.some(([f, s]) => f === rel && s === subject);
  const bad = uses.filter((u) => pageAnchored(u.subject) && !allowed(u));
  assert.deepEqual(bad.map((u) => `${u.rel}:${u.line} ${u.subject}:has(`), [], 'use a state attribute set by the module that owns the state (ui/state-marks.js)');
});

test('the allow list stays honest: every allowed file still exists and every allowed subject is still used', () => {
  for (const rel of ALLOWED_FILES) assert.ok(statSync(join(ROOT, rel)).isFile(), rel);
  const uses = hasUses();
  for (const [rel, subject] of ALLOWED_SUBJECTS) assert.ok(uses.some((u) => u.rel === rel && u.subject === subject), `${rel} ${subject}`);
});

test('the fixed state attributes are read by the rules that replaced the page-wide :has()', () => {
  const read = (rel) => readFileSync(join(ROOT, rel), 'utf8');
  const styles = read('styles.css'), cockpit = read('ui/cockpit.js');
  assert.ok(styles.includes('#world[data-route-line] #phrase { opacity: 0; }'));
  assert.ok(styles.includes('#stage[data-ticker] { padding-top:'));
  assert.ok(cockpit.includes('#stage[data-ticker] { padding-top:'));
  assert.ok(cockpit.includes('html[data-phone-cockpit] body[data-card-open] #home-tip'));
  assert.ok(read('ui/unlocks/fate/llama/ending.js').includes('body:is([data-expo~="root"],[data-expo~="ticket"]) #dock-strip'));
  assert.ok(read('ui/unlocks/basics/score-heat.js').includes('#stage[data-score-heat] > #l-ticker { z-index:1; }'));
  assert.ok(read('ui/unlocks/basics/look.js').includes('#counter[data-count-hidden] #fz-roll'));
  // ...and set where the state changes
  assert.match(read('ui/unlocks/routes/kit.js'), /markWhileAttached\(e, world, 'data-route-line'\)/);
  assert.match(read('ui/unlocks/basics/trunk.js'), /host\.setAttribute\('data-ticker', ''\)/);
  assert.match(read('ui/cards.js'), /spec\.unmark = mark\(doc\.body, 'data-card-open'\)/);
  assert.match(read('ui/unlocks/themes-a/bimbo.js'), /box\.setAttribute\('data-count-hidden', ''\)/);
  assert.match(read('ui/unlocks/themes-a/bimbo.js'), /box\.removeAttribute\('data-count-hidden'\)/);
});

/* ---- ui/state-marks.js ---- */
function fakeEl() {
  const attrs = new Map(), writes = [];
  return {
    attrs, writes,
    setAttribute(n, v) { attrs.set(n, String(v)); writes.push([n, String(v)]); },
    getAttribute(n) { return attrs.has(n) ? attrs.get(n) : null; },
    hasAttribute(n) { return attrs.has(n); },
    removeAttribute(n) { attrs.delete(n); writes.push([n, null]); },
  };
}

test('marks are counted: two holds never clear each other, and tokens share one attribute', async () => {
  const { mark, markWhileAttached } = await import('../ui/state-marks.js');
  const body = fakeEl();
  const a = mark(body, 'data-expo', 'root'), b = mark(body, 'data-expo', 'ticket'), c = mark(body, 'data-expo', 'root');
  assert.equal(body.getAttribute('data-expo'), 'root ticket');
  a(); a();   // a second release does nothing
  assert.equal(body.getAttribute('data-expo'), 'root ticket', 'the other root hold keeps it');
  c();
  assert.equal(body.getAttribute('data-expo'), 'ticket');
  b();
  assert.equal(body.hasAttribute('data-expo'), false);
  const flag = mark(body, 'data-card-open');
  assert.equal(body.getAttribute('data-card-open'), '');
  const before = body.writes.length;
  const again = mark(body, 'data-card-open');
  assert.equal(body.writes.length, before, 'no write when nothing changes');
  flag(); again();
  assert.equal(body.hasAttribute('data-card-open'), false);
  assert.doesNotThrow(() => mark(null, 'data-x')());
  // markWhileAttached: the node's own remove() lets the mark go
  const world = fakeEl();
  let removed = 0;
  const line = { remove() { removed++; } };
  markWhileAttached(line, world, 'data-route-line');
  const line2 = { remove() { removed++; } };
  markWhileAttached(line2, world, 'data-route-line');
  line.remove();
  assert.equal(world.hasAttribute('data-route-line'), true, 'the second line still stands');
  line2.remove(); line2.remove();
  assert.equal(removed, 3);
  assert.equal(world.hasAttribute('data-route-line'), false);
});

test('perf.js: viewSize and the three fix levers of the hectic-run round', async () => {
  const { viewSize, HEAT_DEFAULTS, HEAT, fixOn } = await import('../ui/perf.js');
  assert.deepEqual(viewSize(), { w: 0, h: 0 }, 'no window here');
  for (const k of ['trailSprites', 'tapPool', 'layerFit']) {
    assert.equal(HEAT_DEFAULTS[k], 1, k);
    assert.ok(k in HEAT, k);
    assert.equal(fixOn(k), true, k + ' is on by default everywhere');
  }
  assert.equal(fixOn('noSuchLever'), false);
  const perf = readFileSync(join(ROOT, 'ui/perf.js'), 'utf8');
  for (const ev of ["'resize'", "'orientationchange'", "visualViewport?.addEventListener?.('resize'"]) assert.ok(perf.includes(ev), ev);
});
