// LLAMA DROPS (owner 2026-11-30, handoff-1129/tc-phone-cockpit/llamas): the golden llama and the secret shop llama, pure rules
// for both editions. A Golden Button may be a llama only after 20 minutes of play and only while the herd is under the
// Expo number (full 12, small 4); then one in four; the roll never touches ctx.rng; the pay is the gold's own; the shop
// llama finds one llama once per save and its line is the owner's, character for character.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import * as Ed from '../ui/edition.js';
import {
  GOLD_LLAMA_AFTER_MS, GOLD_LLAMA_CHANCE, SHOP_LLAMA_LINE, expoHerd, goldLlamaOpen, goldLlamaRoll, isGoldLlama,
  findLlama, claimShopLlama, shopLlamaWaiting, goldLlamaSvg,
} from '../ui/llama-drops.js';
import { TRANSMISSION_AT_LLAMAS } from '../data/editions.js';
import { FATE_BY_ID } from '../data/fate.js';
import { createLife, serialize, parse } from '../sim/save.js';

const HOSTED = { hostname: 'app.cclabs.app', hosted: true };
const reading = (edition, platform, expo) => Ed.readEdition({ caps: { edition, platform, ...(expo ? { expo } : {}) } }, HOSTED);
const full = reading('full', 'desktop', { state: 'absent', mb: 131 });
const fullWeb = reading('full', 'web');
const small = reading('small', 'web');
const MIN = 60000;

test('the named numbers: 20 minutes, one in four', () => {
  assert.equal(GOLD_LLAMA_AFTER_MS, 20 * MIN);
  assert.equal(GOLD_LLAMA_CHANCE, 0.25);
});

test('the Expo number: the Panel in full (12), the transmission in small (4)', () => {
  assert.equal(expoHerd(full), 12);
  assert.equal(expoHerd(full), FATE_BY_ID.llama.herd);
  assert.equal(expoHerd(fullWeb), 12);
  assert.equal(expoHerd(small), 4);
  assert.equal(expoHerd(small), TRANSMISSION_AT_LLAMAS);
  assert.equal(expoHerd(null), 12);   // a local page reads as the whole game
});

test('when a Golden Button may be a llama, both editions', () => {
  for (const [ed, at] of [[full, 12], [small, 4]]) {
    assert.equal(goldLlamaOpen({ clock: 20 * MIN - 1, herd: 3, ed }), false, 'not before 20 minutes');
    assert.equal(goldLlamaOpen({ clock: 20 * MIN, herd: 3, ed }), true, 'at 20 minutes');
    assert.equal(goldLlamaOpen({ clock: 90 * MIN, herd: at - 1, ed }), true, 'one short of the number');
    assert.equal(goldLlamaOpen({ clock: 90 * MIN, herd: at, ed }), false, 'plain again at the number');
    assert.equal(goldLlamaOpen({ clock: 90 * MIN, herd: 12, ed }), false, 'a full pen');
  }
  assert.equal(goldLlamaOpen({ clock: 30 * MIN, herd: 5, ed: small }), false, 'small stops at its own number');
  assert.equal(goldLlamaOpen({ clock: 30 * MIN, herd: 5, ed: full }), true);
});

test('the roll: same seed and second, same answer; about one in four; never one before 20 minutes', () => {
  assert.equal(goldLlamaRoll(1234, 1500000), goldLlamaRoll(1234, 1500999));
  let llamas = 0, n = 0;
  for (let seed = 1; seed <= 400; seed++) {
    for (let k = 0; k < 10; k++) {
      const v = goldLlamaRoll(seed * 2654435761 >>> 0, 20 * MIN + k * 157000);
      assert.ok(v >= 0 && v < 1);
      n += 1;
      if (isGoldLlama({ clock: 20 * MIN + k * 157000, herd: 3, seed: seed * 2654435761 >>> 0 }, full)) llamas += 1;
    }
  }
  const share = llamas / n;
  assert.ok(share > 0.21 && share < 0.29, `share ${share}`);
  for (let seed = 1; seed < 200; seed++) assert.equal(isGoldLlama({ clock: 19 * MIN, herd: 3, seed }, full), false);
  for (let seed = 1; seed < 200; seed++) assert.equal(isGoldLlama({ clock: 50 * MIN, herd: 4, seed }, small), false);
});

test('the gold keeps its own pay and its own rng: the llama is decided from the seed, the prize path is untouched', () => {
  const src = readFileSync(new URL('../ui/unlocks/basics/side.js', import.meta.url), 'utf8');
  const launch = src.slice(src.indexOf('const launch = ('), src.indexOf('/* Dev door'));
  assert.match(launch, /isGoldLlama\(ctx\.state, editionState\(\)\)/);
  assert.match(launch, /prize\(x, y\);\s*\n\s*if \(llama\) ctx\.emit\('golden-llama'/, 'the same prize, then the llama');
  const drops = readFileSync(new URL('../ui/llama-drops.js', import.meta.url), 'utf8');
  assert.doesNotMatch(drops.replace(/\/\*[\s\S]*?\*\//g, ''), /ctx\.rng|Math\.random/, 'the roll never draws from a random source');
  assert.match(goldLlamaSvg(), /#f6cf3a/);
});

test('a found llama is the next one in herd order, never past the pen', () => {
  const life = createLife();
  assert.equal(life.llamas, 3);
  assert.equal(findLlama(life), 4);
  life.llamas = 12;
  assert.equal(findLlama(life), 0);
  assert.equal(life.llamas, 12);
});

test('the shop llama finds one llama once per save, and the mark survives a save', () => {
  const life = createLife();
  assert.equal(shopLlamaWaiting(life), true);
  assert.equal(claimShopLlama(life), 4);
  assert.equal(life.llamas, 4);
  assert.equal(shopLlamaWaiting(life), false);
  assert.equal(claimShopLlama(life), -1, 'a second tap finds nothing');
  assert.equal(life.llamas, 4);
  const back = parse(serialize(null, life, {}));
  assert.equal(back.life.llamas, 4);
  assert.equal(shopLlamaWaiting(back.life), false);
  assert.equal(claimShopLlama(back.life), -1);
  const fullPen = createLife(); fullPen.llamas = 12;
  assert.equal(claimShopLlama(fullPen), 0, 'a full pen: spent, no llama past twelve');
  assert.equal(shopLlamaWaiting(fullPen), false);
});

test('the shop llama line is the owner\'s, frozen', () => {
  assert.equal(SHOP_LLAMA_LINE, 'Exhibitor badge 0041. Lost, apparently.');
});
