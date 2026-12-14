// Pass 30 (lane ANALYSE): the level format cut-level/3 (sync/level.js checkLevel3) and the 48 regenerated levels.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync, readdirSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { checkLevel, checkLevel3, READ_FORMATS, KINDS, CUTS_PER_S } from '../sync/level.js';

const dir = fileURLToPath(new URL('../levels/', import.meta.url));
const ids = readdirSync(dir).filter((f) => /^\d+\.json$/.test(f)).map((f) => f.replace('.json', ''));
const read = (id) => JSON.parse(readFileSync(dir + id + '.json', 'utf8'));
const base = read('39326');

/** A small /3 level: the test level with every new field in a known good shape. */
function full() {
  const l = JSON.parse(JSON.stringify(base));
  l.format = 'cut-level/3';
  l.analysis = { ...l.analysis, kind: 'beat' };
  l.cuts = [[1.5, 1], [1.8, 0.4], [3.5, 0.2]];
  l.phrases = [{ t: 0, end: 7.6, bars: 4, motif: 0 }, { t: 7.6, end: 15.2, bars: 4, motif: 1 }, { t: 15.2, end: 22.9, bars: 4, motif: 0 }];
  l.voice = [{ t: 2, end: 6 }, { t: 9, end: 12.5 }];
  l.key = { tonic: 9, mode: 'minor', sure: 0.8 };
  l.finale = { t: 59, end: 97 };
  l.frames = { count: 3, cols: 2, rows: 2, cell: 256, at: [10, 20, 30] };
  l.gen = { choreo: 'choreo/1', analyse: 'cut-analyze/3' };
  return l;
}

test('checkLevel reads cut-level/1, /2 and /3, and a /3 level with every new field', () => {
  assert.deepEqual([...READ_FORMATS], ['cut-level/1', 'cut-level/2', 'cut-level/3']);
  const l = full();
  assert.equal(checkLevel3(l), '');
  assert.ok(checkLevel(l).ok, checkLevel(l).why);
  // every new field is optional: a /3 file with none of them, and a /2 file, both read
  const bare = { ...l };
  for (const k of ['cuts', 'phrases', 'voice', 'key', 'finale', 'frames', 'gen']) delete bare[k];
  bare.analysis = { ...l.analysis }; delete bare.analysis.kind;
  assert.ok(checkLevel(bare).ok);
  assert.ok(checkLevel({ ...bare, format: 'cut-level/2' }).ok);
});

test('checkLevel turns down a /3 field the page could not use', () => {
  const broken = {
    kind: (l) => { l.analysis.kind = 'loud'; },
    'cuts not rising': (l) => { l.cuts = [[2, 1], [1, 1]]; },
    'cut strength': (l) => { l.cuts = [[2, 1.2]]; },
    'too many cuts': (l) => { l.cuts = [0, 0.2, 0.4, 0.6, 0.8].map((t) => [t + 1, 0.5]); },
    'phrase motif': (l) => { l.phrases[1].motif = 1.5; },
    'phrase end': (l) => { l.phrases[0].end = l.phrases[0].t; },
    'phrases not rising': (l) => { l.phrases.reverse(); },
    voice: (l) => { l.voice = [{ t: 5, end: 4 }]; },
    'voice not rising': (l) => { l.voice.reverse(); },
    tonic: (l) => { l.key.tonic = 12; },
    mode: (l) => { l.key.mode = 'dorian'; },
    sure: (l) => { l.key.sure = 2; },
    finale: (l) => { l.finale = { t: 9 }; },
    'frames count': (l) => { l.frames.count = 5; },
    'frames at': (l) => { l.frames.at = [30, 20, 10]; },
    gen: (l) => { l.gen = { choreo: 1 }; },
  };
  for (const [name, spoil] of Object.entries(broken)) {
    const l = full();
    spoil(l);
    assert.equal(checkLevel(l).ok, false, name);
  }
  assert.equal(CUTS_PER_S, 4);
});

test('the regenerated levels: every one is a cut-level/3 file the page accepts, with its shape', () => {
  assert.equal(ids.length, 48);
  for (const id of ids) {
    const l = read(id);
    const r = checkLevel(l);
    assert.ok(r.ok, id + ': ' + r.why);
    assert.equal(l.format, 'cut-level/3', id);
    assert.ok(KINDS.includes(l.analysis.kind), id + ' kind');
    assert.ok(Array.isArray(l.cuts), id + ' cuts');
    assert.ok(Array.isArray(l.phrases) && l.phrases.length > 0, id + ' phrases');
    assert.ok(Array.isArray(l.voice), id + ' voice');
    assert.ok(l.key && l.gen && l.gen.analyse === 'cut-analyze/3', id + ' key and gen');
    for (const p of l.phrases) assert.ok(p.t >= 0 && p.end <= l.duration + 1e-6, id + ' a phrase outside the track');
    if (l.finale) assert.ok(l.finale.t >= 0 && l.finale.end <= l.duration + 1e-6, id + ' finale');
    // no title, address or media in a level: only the id
    const text = JSON.stringify(l);
    assert.ok(!/hypnotube|https?:|\.mp4/i.test(text), id + ' names a site, an address or a media file');
  }
});
