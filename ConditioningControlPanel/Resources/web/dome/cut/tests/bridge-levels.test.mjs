// Lane PAGE (the CCP home bridge): the levels ship as static files beside the page (dome/cut/tracks/), so the website
// needs no kit route; the stream and sync lanes take every address from the host seam (core/webhost.js cut), never a
// literal kit route, so the site reads the static files and the CCP app's bridge serves the video.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync, readdirSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { checkLevel } from '../sync/level.js';
import { chooseLevel } from '../sync/hand.js';
import { trackCards, hasShow } from '../stream/flow.js';

const dir = fileURLToPath(new URL('../tracks/', import.meta.url));
const read = (rel) => readFileSync(fileURLToPath(new URL('../' + rel, import.meta.url)), 'utf8');
const code = (s) => s.replace(/\/\*[\s\S]*?\*\//g, '').replace(/^\s*\/\/.*$/gm, '');

test('the static index lists every level file beside it, shaped as the kit lists them, with no take of the owner', () => {
  const index = JSON.parse(readFileSync(dir + 'index.json', 'utf8'));
  const files = readdirSync(dir).filter((f) => f !== 'index.json');
  assert.ok(Array.isArray(index.tracks) && index.tracks.length >= 40, 'the 48 levels at the time of writing');
  assert.deepEqual(index.tracks.map((t) => t.id + '.json').sort(), files.sort());
  for (const t of index.tracks) {
    assert.match(t.id, /^\d{1,9}$/);
    assert.deepEqual(Object.keys(t).sort(), ['author', 'id', 'length', 'show', 'take', 'title']);
    assert.equal(t.take, null);
    assert.equal(typeof t.show, 'boolean');
  }
  for (let i = 1; i < index.tracks.length; i++) assert.ok((index.tracks[i - 1].length || Infinity) <= (index.tracks[i].length || Infinity), 'shortest first');
  assert.ok(index.tracks.some(hasShow) && index.tracks.some((t) => !hasShow(t)), 'catalogue levels and pool levels both');
  assert.equal(trackCards(index.tracks, [], [], Math.random, Infinity).length, index.tracks.length, 'every level makes a card with no pool');
});

test('every static level is read by the sync lane as the kit route\'s answer is (level=track), and names its video', () => {
  for (const f of readdirSync(dir).filter((x) => x !== 'index.json')) {
    const hand = JSON.parse(readFileSync(dir + f, 'utf8'));
    const id = f.replace('.json', '');
    assert.equal(String(hand.id), id, f);
    const pick = chooseLevel({ analysed: null, hand, want: true, id });
    assert.equal(pick.source, 'hand', f + ': ' + pick.why);
    const r = checkLevel(pick.level);
    assert.ok(r.ok, f + ': ' + r.why);
  }
});

test('the stream and sync lanes ask the host seam for every cut route', () => {
  const stream = code(read('stream/index.js'));
  for (const lit of ["'/__cut/resolve", "'/__cut/pool.json'", "'/__cut/tracks.json'", '`/__cut/poster/']) assert.ok(!stream.includes(lit), 'no literal ' + lit);
  assert.ok(/const routes = domeHost\(\)\.cut;/.test(stream));
  // preview bug 2: with the website saying the CCP app runs and its PC not answering, the card names the Windows network
  assert.ok(/const resolveUrl = routes\.resolve\(target\);[\s\S]{0,200}if \(!resolveUrl\) \{ m\.needApp = true; m\.blocked = typeof routes\.blocked === 'function' && routes\.blocked\(\); return fail\(m\.blocked \? COPY\.blocked : COPY\.needApp\); \}/.test(stream), 'no video route: the card says the CCP app is needed');
  assert.ok(/info\.media = routes\.media\(info\.media\);/.test(stream), 'the video address is the seam\'s, never the answer\'s as is');
  const sync = code(read('sync/index.js'));
  assert.ok(/const trackUrl = \(id\) => domeHost\(\)\.cut\.track\(id\);/.test(sync));
  assert.ok(/const handUrl = \(id\) => domeHost\(\)\.cut\.hand\(id\);/.test(sync));
  assert.ok(!/'\/__cut\/(track|hand)\//.test(sync));
});
