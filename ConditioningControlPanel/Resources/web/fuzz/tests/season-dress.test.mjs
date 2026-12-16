/* Christmas dressing and the Santa hat on EMI's copies (lane DRESS, Christmas update round 2, 2026-12-16; brief
 * handoff-1216/tc-christmas/BRIEF-2.md): loaded only in season, takes no presses, three spots at most on a phone, still,
 * and every copy of EMI wears the Santa hat exactly when EMI herself does. */
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { DRESS_SPOTS, DRESS_PHONE_CAP, DRESS_CSS, DRESS_FADE_MS, DRESS_MISTLETOE_MIN, DRESS_MISTLETOE_MAX, dressSpots, mistletoeHeight, mountSeasonDress } from '../ui/season-dress.js';
import { copiesWearSanta } from '../ui/unlocks/themes-b/emi-kit.js';

const read = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');
const src = read('../ui/season-dress.js');

test('off season nothing loads: main.js only imports the dressing behind the season switch', () => {
  const main = read('../main.js');
  assert.doesNotMatch(main, /^import[^\n]*season-dress/m, 'no static import');
  assert.match(main, /if \(isChristmas\(\)\) import\('\.\/ui\/season-dress\.js'\)\.then\(\(m\) => m\.mountSeasonDress\(/);
  assert.equal((main.match(/season-dress\.js/g) || []).length, 1, 'one door');
  assert.match(main, /import \{ isChristmas \} from '\.\/sim\/season\.js';/);
});

test('the pieces take no presses, carry no words and no badge', () => {
  assert.match(DRESS_CSS, /\.tc-dress \{[^}]*pointer-events: none/);
  assert.match(src, /setAttribute\('aria-hidden', 'true'\)/);
  assert.match(src, /img\.alt = ''/);
  assert.doesNotMatch(src, /addEventListener\('(pointer|click|touch|mouse|key)/, 'no press, tap or key listener');
  assert.doesNotMatch(src, /innerText|innerHTML|img\.textContent/, 'no words');
});

test('a phone shows three decoration spots at most', () => {
  assert.ok(DRESS_PHONE_CAP <= 3);
  assert.ok(dressSpots(true).length <= DRESS_PHONE_CAP);
  assert.equal(dressSpots(false).length, DRESS_SPOTS.length);
  assert.deepEqual(DRESS_SPOTS.map((s) => s.id), ['cane-left', 'cane-right', 'mistletoe']);
  for (const s of DRESS_SPOTS) assert.match(s.art, /^assets\/season\/[a-z-]+\.svg$/);
});

test('still: one fade in when it mounts, no loop, no frame clock, no sound', () => {
  assert.doesNotMatch(src, /requestAnimationFrame|setInterval|audio|\.play\(/);
  assert.doesNotMatch(DRESS_CSS, /infinite/);
  assert.equal((DRESS_CSS.match(/@keyframes/g) || []).length, 1);
  assert.match(DRESS_CSS, /@keyframes tc-dress-in \{ from \{ opacity: 0; \} to \{ opacity: 1; \} \}/, 'a fade only, so gentle visuals keep it');
  assert.ok(DRESS_FADE_MS >= 300);
  assert.match(DRESS_CSS, /\.tc-dress\[data-back\] \{ animation: none; \}/, 'put back after a swap: no second fade');
});

test('the canes stand at the counter card\'s two top corners, outside the middle where the snow piles', () => {
  assert.match(DRESS_CSS, /#counter > \.tc-dress\[data-dress="cane-left"\] \{ left: -\.52em; \}/);
  assert.match(DRESS_CSS, /#counter > \.tc-dress\[data-dress="cane-right"\] \{ right: -\.52em; transform: scaleX\(-1\); \}/);
  const w = Number(/#counter > \.tc-dress \{[^}]*width: ([.\d]+)em/.exec(DRESS_CSS)[1]);
  // the card is the counter's ::after with an inset of .28em at the sides (score-heat.js): a cane's box reaches at most
  // .55em - .52em = .03em into the counter's own box (the drawn hook ends outside it), so it stays off every digit
  assert.ok(w - 0.52 <= 0.05);
});

test('the mistletoe takes the free room above the button, never less than its minimum', () => {
  assert.equal(mistletoeHeight(0), 0);
  assert.equal(mistletoeHeight(DRESS_MISTLETOE_MIN + 1), 0, 'two px stay clear');
  assert.equal(mistletoeHeight(DRESS_MISTLETOE_MIN + 2), DRESS_MISTLETOE_MIN);
  assert.equal(mistletoeHeight(30), 28);
  assert.equal(mistletoeHeight(400), DRESS_MISTLETOE_MAX);
  assert.equal(mistletoeHeight(NaN), 0);
  assert.match(DRESS_CSS, /\[data-dress="mistletoe"\]\[data-room="0"\] \{ display: none; \}/);
  assert.match(src, /new win\.ResizeObserver\(refit\)/, 'measured on a size change, never per frame');
  assert.match(src, /const strip = grass\(\);\s+if \(strip\) out\.push\(strip\);/, 'the grass strip counts as a thing above the button');
  assert.match(src, /if \(has !== hadGrass\) \{ hadGrass = has; refit\(\); \}/, 'measured again only when the grass strip comes or goes');
});

test('without a document it does nothing', () => {
  assert.equal(mountSeasonDress({ doc: null }), null);
});

/* ---- the Santa hat on EMI's copies ---- */

test('a copy wears the Santa hat exactly when EMI does', () => {
  const desk = (santaOn, isConnected = true) => ({ el: { isConnected }, santaOn });
  assert.equal(copiesWearSanta({ xmas: false, desk: desk(true) }), false, 'never off season');
  assert.equal(copiesWearSanta({ xmas: false }), false);
  assert.equal(copiesWearSanta({ xmas: true, desk: desk(true) }), true, 'Santa on her, Santa on the copies');
  assert.equal(copiesWearSanta({ xmas: true, desk: desk(false) }), false, 'her own hat picked: no Santa on the copies');
  assert.equal(copiesWearSanta({ xmas: true }), true, 'no desk EMI: in season she would wear it');
  assert.equal(copiesWearSanta({ xmas: true, desk: desk(false, false) }), true, 'a desk EMI that left the page does not count');
});

test('the copies reuse her own hat drawing and spot, built only when worn', () => {
  const kit = read('../ui/unlocks/themes-b/emi-kit.js');
  assert.match(kit, /import \{ santaSvg, SANTA_BOX \} from '\.\.\/extras\/emi\.js';/);
  assert.match(kit, /\.et-emi>img\.et-santa\{left:\$\{SANTA_BOX\.left\.toFixed\(3\)\}%;top:\$\{SANTA_BOX\.top\.toFixed\(3\)\}%;width:\$\{SANTA_BOX\.width\.toFixed\(3\)\}%;height:\$\{SANTA_BOX\.height\.toFixed\(3\)\}%;/);
  assert.match(kit, /santa\(on\) \{\s*on = !!on;\s*if \(!santa\) \{\s*if \(!on\) return;/, 'no hat element until one is worn');
  const emi = read('../ui/unlocks/extras/emi.js');
  assert.match(emi, /get santaOn\(\) \{ return !!santa\?\.hasAttribute\('data-on'\); \}/);
});

test('the swarm, the takeover and the small UI copies all ask the one rule', () => {
  const swarm = read('../ui/unlocks/themes-b/emi-swarm.js');
  assert.match(swarm, /const xmas = isChristmas\(\);\s*let santa = copiesWearSanta\(\{ xmas, desk \}\);/);
  assert.match(swarm, /if \(santa\) s\.santa\(true\);/, 'a new copy arrives with it');
  assert.match(swarm, /const wear = copiesWearSanta\(\{ xmas, desk \}\);\s*if \(wear !== santa\) \{ santa = wear; for \(const e of emis\) e\.santa\(wear\); uiTakeover\.santaChanged\(wear\); \}/, 'her pick changes, every copy follows');
  assert.match(swarm, /createUiTakeover\(ctx, \{ santa: \(\) => santa \}\)/);
  const take = read('../ui/unlocks/themes-b/emi-takeover.js');
  assert.match(take, /const santa = isChristmas\(\) && \(typeof live\?\.santa === 'function' \? !!live\.santa\(\) : copiesWearSanta\(\{ xmas: true, desk: liveEmi\(\) \}\)\);/);
  assert.equal((take.match(/if \(santa\) (s|big)\.santa\(true\);/g) || []).length, 3, 'the grid, the pile and the giant');
  const ui = read('../ui/unlocks/themes-b/emi-ui-takeover.js');
  assert.match(ui, /if \(santa\(\)\) hatOn\(mini, true\);/);
  assert.match(ui, /digitHat\(on && !!santa\(\)\);/);
});

test('the three small EMIs wear her Santa hat in season, and only while she wears hers', () => {
  const unlocks = read('../ui/unlocks/extras/emi-unlocks.js');
  const mini = unlocks.slice(unlocks.indexOf('em_mini: {'), unlocks.indexOf('em_nap: {'));
  assert.ok(mini.length > 200, 'the em_mini block was found');
  assert.match(mini, /if \(isChristmas\(\)\) \{/, 'no hat element is built off season');
  assert.match(mini, /santaSvg\(\)/, 'her own hat drawing');
  assert.match(mini, /SANTA_BOX\.left/, 'at her own spot');
  assert.match(mini, /\.xe-sprite>img\.xe-santa/, 'they follow the hat EMI wears');
  assert.match(mini, /pointer-events:none/, 'the hat takes no presses');
  assert.match(mini, /if \(m\.hat\) m\.hat\.style\.transform/, 'the hat moves with its small EMI');
});
