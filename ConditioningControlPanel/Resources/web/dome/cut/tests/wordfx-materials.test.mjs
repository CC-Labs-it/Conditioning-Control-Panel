// Lane WORDFX: the material a word wears (words/fx/materials.js) and the option's steps.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { MATERIALS, MAT_ID, LEXICON, WORDS_OPTION, LEVELS, levelOf, materialFor, lookOf, tokens, DEFAULT_MATERIAL, TRIGGER_MATERIAL } from '../words/fx/materials.js';
import { PALETTES } from '../../core/palette.js';
import { CCP_DEFAULT_POOL } from '../../air/words.js';

const here = (p) => new URL(p, import.meta.url);

test('at least five distinct materials, each with its own shader number and break', () => {
  assert.ok(MATERIALS.length >= 5);
  const ids = new Set(MATERIALS.map((m) => MAT_ID[m]));
  assert.equal(ids.size, MATERIALS.length);
  assert.ok(!ids.has(MAT_ID.plain), 'the plain look keeps its own number');
  const breaks = new Set(MATERIALS.map((m) => lookOf(m).brk));
  assert.equal(breaks.size, MATERIALS.length, 'every material breaks its own way');
  for (const m of MATERIALS) assert.ok(LEXICON[m] && LEXICON[m].length, m + ' has words that mean it');
});

test('words are dressed by meaning', () => {
  assert.equal(materialFor('Sinking').kind, 'glass');
  assert.equal(materialFor('DEEPER').kind, 'glass');
  assert.equal(materialFor('hot').kind, 'ember');
  assert.equal(materialFor('leaking').kind, 'gel');
  assert.equal(materialFor('Zap').kind, 'neon');
  assert.equal(materialFor('OBEY').kind, 'chrome');
  assert.equal(materialFor('pictures').kind, 'hologram');
  assert.equal(materialFor('Good girl').kind, 'plastic', 'a pet name wins in a phrase, as Afterimage\'s Good Girl');
  assert.equal(materialFor('QUIET MIND').kind, 'glass', 'a phrase wears its first known word');
});

test('a word the lexicon does not know has a sensible default, a trigger a richer one', () => {
  assert.equal(materialFor('teacup').kind, DEFAULT_MATERIAL);
  assert.equal(materialFor('teacup', true).kind, TRIGGER_MATERIAL);
  assert.equal(materialFor('').kind, DEFAULT_MATERIAL);
  assert.equal(materialFor(null).kind, DEFAULT_MATERIAL);
});

test('the same word always wears the same material, whatever its case or punctuation', () => {
  for (const w of ['sleep', 'Sleep', 'SLEEP', 'sleep,', "sleep's"]) assert.equal(materialFor(w).kind, 'glass', w);
  assert.deepEqual(tokens("Daddy's  fingers!"), ["daddy's", 'fingers']);
  assert.equal(materialFor("Daddy's").kind, 'plastic');
  assert.equal(materialFor('thoughts').kind, 'neon');
});

test('every pool word and every heard word of the test video gets a material', () => {
  const heard = JSON.parse(readFileSync(here('../levels/113466.words.json'), 'utf8')).heard;
  const all = [...CCP_DEFAULT_POOL, ...heard.map((h) => h.text)];
  const seen = new Map();
  for (const w of all) {
    const m = materialFor(w).kind;
    assert.ok(MATERIALS.includes(m), w + ' -> ' + m);
    seen.set(m, (seen.get(m) || 0) + 1);
  }
  assert.ok(seen.size >= 5, 'the test video shows at least five materials: ' + [...seen.keys()].join(','));
});

test('the option has three steps with rich in the middle, each drawing more than the last', () => {
  assert.deepEqual([...WORDS_OPTION.choices], ['plain', 'rich', 'lush']);
  assert.equal(WORDS_OPTION.fallback, 'rich');
  const [p, r, l] = WORDS_OPTION.choices.map((c) => LEVELS[c]);
  assert.ok(p.slices < r.slices && r.slices < l.slices);
  assert.ok(p.spark < r.spark && r.spark < l.spark);
  assert.ok(p.traces <= r.traces && r.traces <= l.traces);
  assert.equal(p.materials, false);
  assert.equal(levelOf('nonsense'), LEVELS.rich);
});

test('looks take the preset palette and stay in range', () => {
  for (const id of Object.keys(PALETTES)) {
    for (const m of [...MATERIALS, 'plain']) {
      const L = lookOf(m, PALETTES[id]);
      for (const c of [L.tint, L.spark, L.inside]) for (const v of c) assert.ok(v >= 0 && v <= 1, id + ' ' + m);
      assert.ok(L.depth > 0.15 && L.depth < 0.6, 'a depth that reads as extruded letters');
    }
  }
  assert.notDeepEqual(lookOf('gel', PALETTES.trance).tint, lookOf('gel', PALETTES.drone).tint, 'gel follows the preset');
});
