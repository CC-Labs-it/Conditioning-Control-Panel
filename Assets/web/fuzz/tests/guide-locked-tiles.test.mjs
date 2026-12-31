/* The Guide on the phone (2026-11-29, fix9/NOTES.md "The Guide on the phone"): in the small edition the rows it never
 * offers stand on the Guide map as locked tiles with no name (owner pick "Locked tiles, no names"), the crossovers as
 * one small locked island, and the desktop-by-nature and Llama Expo rows never show at all. The full game's map is
 * unchanged. The edition stays read in ui/edition.js only. */
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import * as Ed from '../ui/edition.js';
import * as E from '../sim/economy.js';
import { SMALL_CUT } from '../data/editions.js';
import { layoutWorld, worldStates, islandGone, islandLocked, SHOP_BY_ID } from '../ui/guide-world-model.js';
import { LOCKED_ROW_COPY } from '../ui/guide-map.js';

const HOSTED = { hostname: 'tc.cclabs.app', hosted: true };
const small = Ed.readEdition({ caps: { edition: 'small', platform: 'web' } }, HOSTED);
const full = Ed.readEdition({ caps: { edition: 'full', platform: 'desktop' } }, HOSTED);
const W = layoutWorld();
const idOf = (n) => (n.shop ? SHOP_BY_ID[n.id]?.item : n.id);

const LOCKED = [...SMALL_CUT.arcade, ...SMALL_CUT.quiz, ...SMALL_CUT.emi, ...SMALL_CUT.popups, ...SMALL_CUT.combos];
const NEVER = [...SMALL_CUT.desktop, ...SMALL_CUT.expo];

test('the line is the approved one, word for word', () => {
  assert.equal(LOCKED_ROW_COPY.line, 'In the full game.');
});

test('which rows become locked tiles in small, and which never do', () => {
  for (const id of LOCKED) assert.equal(Ed.lockedOnMap(id, small), true, id);
  for (const id of NEVER) assert.equal(Ed.lockedOnMap(id, small), false, `${id} is never a locked tile`);
  for (const id of [...LOCKED, ...NEVER]) assert.equal(Ed.lockedOnMap(id, full), false, `${id}: the full map has no locked tile`);
  assert.equal(Ed.lockedOnMap('quiz', small), false, 'a kept row is never locked');
});

test('small: every cut row the map lays out is locked (cut) or gone, nothing else, and keeps its place', () => {
  const run = E.createRun({ ed: small });
  const v = worldStates(run, W);
  const nodes = W.nodes.filter((n) => !n.fork);
  for (const n of nodes) {
    const id = idOf(n);
    if (LOCKED.includes(id)) assert.equal(v.states[n.id], 'cut', n.id);
    else if (NEVER.includes(id)) assert.equal(v.states[n.id], 'gone', n.id);
    else assert.notEqual(v.states[n.id], 'cut', n.id);
  }
  assert.equal(v.counts.cut, undefined, 'a locked tile counts in no chip');
  assert.equal(W.H, layoutWorld().H, 'the map keeps its length');
});

test('small: the crossovers are one locked island, the side pocket keeps its kept rows with locked tiles among them', () => {
  const v = worldStates(E.createRun({ ed: small }), W);
  const isl = Object.fromEntries(W.islands.map((i) => [i.id, i]));
  assert.equal(islandLocked(v, W, isl.combo), true);
  assert.equal(islandGone(v, W, isl.combo), false);
  for (const id of ['side', 'trouble', 'emi']) assert.equal(islandLocked(v, W, isl[id]), false, id);
  assert.deepEqual(W.islands.filter((i) => islandLocked(v, W, i)).map((i) => i.id), ['combo']);
});

test('full: no locked tile and no locked island, the map as it was', () => {
  const v = worldStates(E.createRun({ ed: full }), W);
  assert.ok(!Object.values(v.states).includes('cut'));
  assert.ok(!Object.values(v.states).includes('gone'));
  assert.ok(!W.islands.some((i) => islandLocked(v, W, i)));
});

test('a locked tile shows nothing of the thing, and the map asks the edition through ui/edition.js', () => {
  const gm = readFileSync(new URL('../ui/guide-map.js', import.meta.url), 'utf8');
  const wm = readFileSync(new URL('../ui/guide-world-model.js', import.meta.url), 'utf8');
  assert.match(gm, /\.gr \.tk\.cut > :not\(\.cut-lock\) \{ display: none !important; \}/, 'no icon, badge, tick or mark');
  assert.match(gm, /if \(st === 'cut'\) \{[^}]*b\.setAttribute\('aria-label', LOCKED_ROW_COPY\.line\);/, 'no name in the label');
  assert.match(gm, /header\(c, art, '', LOCKED_ROW_COPY\.line\);/, 'the card: the lock and the line, no title');
  assert.match(wm, /import \{ lockedOnMap \} from '\.\/edition\.js';/);
  for (const src of [gm, wm]) assert.doesNotMatch(src, /data\/editions\.js/, 'the map never reads the lists itself');
});

test('the sea draws no shore round an island that is not drawn, and a small one round the locked island', () => {
  const gm = readFileSync(new URL('../ui/guide-map.js', import.meta.url), 'utf8');
  const sea = readFileSync(new URL('../ui/guide-sea.js', import.meta.url), 'utf8');
  assert.match(sea, /const i = opts\.rim \? opts\.rim\(isl\) : isl;\s+if \(!i\) continue;/);
  assert.match(gm, /rim: \(i\) => \(lockedIsl\.has\(i\.id\) \? \{ x: i\.x, y: i\.y, w: LOCKED_ISL\.w, h: LOCKED_ISL\.h \} : view && islandGone\(view, W, i\) \? null : i\)/);
});
