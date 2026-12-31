/* lane UPGRADES of the Christmas update, round 2 (2026-12-16, handoff-1216/tc-christmas/BRIEF-2.md): the Snow Shovel and
 * the Fairy Lights (ui/season-ups.js), the Bauble style (ui/button-shop.js, ui/button-face-art.js) and the second sticker
 * x_snow. Everything here is pinned without a browser; the snow event is synthetic until lane SNOW2 lands. */
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { mkdtempSync, readFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { keepSeasonUps, markSeasonUp, seasonMarks, seasonRowShows, setSeasonSwitch, SEASON_UPS, SEASON_UP_IDS, SEASON_UPS_KEY } from '../sim/season.js';
import { chipRows, countsClear, LIGHTS, lightsHtml, lightsLayout, mountSeasonUps, revealed, shovelAsk, SNOW_EVENT, UPS_CHIPS, UPS_CSS, UPS_SCOPE } from '../ui/season-ups.js';
import { LIFE_TALLIES, STICKER_BY_ID } from '../data/content/stickers.js';
import { met, noteLife, shown, syncLife, SEASON_STICKERS, SEASON_TALLIES } from '../sim/stickers.js';
import { createLife, parse, serialize } from '../sim/save.js';
import { createRun, quoteSideLump, sideLump } from '../sim/economy.js';
import { CONFIG } from '../data/config.js';
import { buttonShopReady, FACE_STYLES, styleListed } from '../ui/button-shop.js';
import { FACE_HTML } from '../ui/button-face-art.js';
import { SHOP_WAVES } from '../ui/wave-ribbon.js';
import { COPY_PRICES } from '../ui/bouncing-art.js';
import { SKIN_NAMES, wardrobeSkins } from '../ui/button-faces.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');
const code = (p) => src(p).replace(/\/\*[\s\S]*?\*\//g, '').replace(/(^|[^:])\/\/.*$/gm, '$1');

test('numbers: one place, small, and the sticker line says the same count', () => {
  assert.deepEqual(SEASON_UP_IDS, ['shovel', 'lights', 'bauble']);
  assert.equal(SEASON_UPS.shovelTapsPerPile, 1, 'about one tap per pile');
  assert.ok(SEASON_UPS.shovelPrice > 0 && SEASON_UPS.lightsPrice > 0 && SEASON_UPS.baublePrice > 0);
  const x = STICKER_BY_ID.x_snow;
  assert.ok(x, 'the second Christmas sticker');
  assert.equal(x.when, `life.snow:${SEASON_UPS.stickerClears}`);
  assert.equal(x.season, 'christmas');
  assert.equal(x.scope, 'life', 'never the run meter');
  assert.equal(x.page, 'watch');
  assert.doesNotMatch(`${x.name} ${x.line} ${x.how}`, /llama/i, 'never mentions the llama');
  assert.doesNotMatch(`${x.name} ${x.line} ${x.how}`, /[\u2014\u2013!]/);
  assert.ok(LIFE_TALLIES.includes('snow'));
  assert.equal(UPS_CHIPS.find((c) => c.id === 'shovel').price, SEASON_UPS.shovelPrice);
  assert.equal(UPS_CHIPS.find((c) => c.id === 'lights').price, SEASON_UPS.lightsPrice);
  assert.equal(FACE_STYLES.find((s) => s.id === 'bauble').price, SEASON_UPS.baublePrice);
});

test('visibility: in season every player sees the rows, off season only a player who bought that one in a season', () => {
  const life = createLife();
  for (const id of SEASON_UP_IDS) {
    assert.equal(seasonRowShows(id, { on: true, life }), true, id);
    assert.equal(seasonRowShows(id, { on: false, life }), false, id);
  }
  assert.equal(markSeasonUp(life, 'lights'), true);
  assert.equal(markSeasonUp(life, 'lights'), false, 'once');
  assert.equal(seasonRowShows('lights', { on: false, life }), true);
  assert.equal(seasonRowShows('shovel', { on: false, life }), false);
  /* the chips follow the shop's reveal rule for their price, and an owned one always shows */
  assert.equal(revealed(SEASON_UPS.lightsPrice, SEASON_UPS.lightsPrice / 1.5), true);
  assert.equal(revealed(SEASON_UPS.lightsPrice, SEASON_UPS.lightsPrice / 1.5 - 1), false);
  assert.deepEqual(chipRows({ on: true, life: createLife(), total: 0 }).map((c) => c.id), []);
  assert.deepEqual(chipRows({ on: true, life: createLife(), total: 1e9 }).map((c) => c.id), ['shovel', 'lights']);
  assert.deepEqual(chipRows({ on: false, life: createLife(), total: 1e9 }).map((c) => c.id), [], 'off season, no mark: nothing');
  assert.deepEqual(chipRows({ on: false, life, total: 1e9 }).map((c) => c.id), ['lights'], 'off season: only what this player bought');
  assert.deepEqual(chipRows({ on: true, own: { shovel: 1 }, life: createLife(), total: 0 }).map((c) => c.id), ['shovel']);
  /* the Bauble in the Button Shop */
  const bauble = FACE_STYLES.find((s) => s.id === 'bauble');
  assert.equal(styleListed(bauble, { on: true, life: createLife() }), true);
  assert.equal(styleListed(bauble, { on: false, life: createLife() }), false);
  assert.equal(styleListed(bauble, { on: false, life: createLife(), owned: true }), true, 'a run that owns it keeps it');
  const marked = createLife(); markSeasonUp(marked, 'bauble');
  assert.equal(styleListed(bauble, { on: false, life: marked }), true, 'kept and worn all year');
  for (const s of FACE_STYLES.filter((x) => !x.season)) assert.equal(styleListed(s, { on: false, life: createLife() }), true, s.id);
});

test('the lifetime mark keeps ids it does not know', () => {
  const life = createLife();
  life.store[SEASON_UPS_KEY] = { own: { snow_globe_2027: 1 }, note: 'kept' };
  markSeasonUp(life, 'shovel');
  assert.deepEqual(life.store[SEASON_UPS_KEY], { own: { snow_globe_2027: 1, shovel: 1 }, note: 'kept' });
  assert.deepEqual(seasonMarks(life).sort(), ['shovel', 'snow_globe_2027']);
  assert.deepEqual(seasonMarks(null), []);
  assert.deepEqual(seasonMarks({ store: { [SEASON_UPS_KEY]: { own: [1, 2] } } }), []);
  const back = parse(serialize(null, life, {}));
  assert.deepEqual(seasonMarks(back.life).sort(), ['shovel', 'snow_globe_2027']);
});

test('buy once, keep forever: a thing bought in a season is owned from the start of every later run, at no price', () => {
  const life = createLife();
  const plain = { store: {} };
  assert.equal(keepSeasonUps(plain, life), false, 'no mark: a run is left as it is');
  assert.deepEqual(plain.store, {});
  markSeasonUp(life, 'lights'); markSeasonUp(life, 'bauble');
  life.store[SEASON_UPS_KEY].own.snow_globe_2027 = 1;
  const run = { store: {} };
  assert.equal(keepSeasonUps(run, life), true);
  assert.deepEqual(run.store[SEASON_UPS_KEY], { own: { lights: 1 }, on: { lights: true } }, 'the Look is owned and on; the shovel was never bought, an unknown id is left alone');
  assert.equal(run.store.bubble.faces.bauble, true, 'the Bauble is the run\'s own in the Button Shop');
  assert.ok(wardrobeSkins({ owned: { bubble: 1 }, off: {}, store: run.store }).includes('bauble'));
  assert.equal(keepSeasonUps(run, life), false, 'once per run');
  assert.deepEqual(chipRows({ own: run.store[SEASON_UPS_KEY].own, on: false, life, total: 0 }).map((c) => c.id), ['lights'], 'shown owned from the first second, off season too');
  /* faces and picks a run already has are kept */
  const worn = { store: { bubble: { faces: { emi: true }, choice: 'emi' } } };
  keepSeasonUps(worn, life);
  assert.deepEqual(worn.store.bubble, { faces: { emi: true, bauble: true }, choice: 'emi' });
  /* a Look the player switched off starts the next run off, and on again once they switch it on */
  setSeasonSwitch(life, 'lights', false);
  const next = { store: {} };
  keepSeasonUps(next, life);
  assert.equal(next.store[SEASON_UPS_KEY].on.lights, false);
  /* the mark, the switch and the unknown id survive a save */
  const back = parse(serialize(null, life, {}));
  assert.deepEqual(seasonMarks(back.life).sort(), ['bauble', 'lights', 'snow_globe_2027']);
  assert.deepEqual(back.life.store[SEASON_UPS_KEY].off, { lights: 1 });
  setSeasonSwitch(life, 'lights', true);
  const later = { store: {} };
  keepSeasonUps(later, life);
  assert.equal(later.store[SEASON_UPS_KEY].on.lights, true);
  /* a run that already owns the Look keeps its own switch */
  const only = createLife(); markSeasonUp(only, 'shovel');
  const mid = { store: { [SEASON_UPS_KEY]: { own: { shovel: 1 }, on: { shovel: false } } } };
  assert.equal(keepSeasonUps(mid, only), false);
  assert.equal(mid.store[SEASON_UPS_KEY].on.shovel, false);
  assert.equal(keepSeasonUps(null, life), false);
  assert.equal(keepSeasonUps({}, null), false);
  /* the mount hands the run its things before the first paint, and a switch is remembered for life */
  const ups = code('../ui/season-ups.js');
  assert.ok(ups.includes('if (keepSeasonUps(engine.run, engine.life)) engine.save?.();'), 'the mount keeps');
  assert.ok(ups.indexOf('keepSeasonUps(engine.run, engine.life)') < ups.lastIndexOf('paintChips();'), 'before the first paint');
  assert.ok(ups.includes('setSeasonSwitch(engine.life, c.id, live()[c.id]);'), 'a switch is remembered');
  /* nothing is spent on a kept thing: the only spend is the first purchase */
  assert.equal(ups.split('ctx.spend(').length - 1, 1);
});

test('the Bauble is never sold twice: main.js keeps it before the unlocks mount, and the buy writes the mark at once', () => {
  const main = code('../main.js');
  const keep = main.indexOf('if (keepSeasonUps(run, life)) persist();');
  assert.ok(keep > 0, 'main.js hands the run its kept things itself');
  assert.ok(keep < main.indexOf('engine.mountAll(!!saved?.run);'), 'before the first unlock mounts');
  assert.ok(!/isChristmas\(\)[^\n]*keepSeasonUps\(run, life\)/.test(main), 'all year, never behind the season switch');
  assert.match(main, /engine\.subscribe\('season-up-bought', \(\{ id \} = \{\}\) => \{ if \(markSeasonUp\(life, id\)\) persist\(\); \}\);/);
  assert.match(main, /^import \{ keepSeasonUps, markSeasonUp, seasonMarks \} from '\.\/sim\/season\.js';/m, 'a static import: no fetch can fail it');
  const shop = code('../ui/button-shop.js');
  assert.match(shop, /ctx\.store\.set\('faces', \{ \.\.\.bag\(ctx\)\.faces, \[style\.id\]: true \}\);\s*\n\s*if \(style\.season\) ctx\.emit\('season-up-bought', \{ id: style\.season \}\);/, 'the mark at the moment of the buy');
  assert.equal(FACE_STYLES.find((s) => s.id === 'bauble').season, 'bauble', 'the event names the id the mark keeps');
  /* what main.js does with the event, then the next run */
  const life = createLife();
  assert.equal(markSeasonUp(life, 'bauble'), true);
  assert.equal(markSeasonUp(life, 'bauble'), false, 'a second buy event writes nothing');
  const run = { store: {} };
  assert.equal(keepSeasonUps(run, life), true, 'main.js hands it over');
  const after = JSON.stringify(run);
  assert.equal(keepSeasonUps(run, life), false, 'the later call inside ui/season-ups.js changes nothing');
  assert.equal(JSON.stringify(run), after);
  assert.equal(run.store.bubble.faces.bauble, true);
  assert.equal(styleListed(FACE_STYLES.find((s) => s.id === 'bauble'), { on: true, life, owned: true }), true);
});

test('shovel: a pile pays its whole ask outside the shared side budget, so no other prize shrinks', () => {
  assert.ok(CONFIG.FULL_PRIZE_SOURCES.includes('shovel'));
  const s = createRun();
  s.side.budget = 10; s.side.asked = 1000; s.side.paid = 10;   // a late run whose prizes asked for far more than the budget
  assert.equal(quoteSideLump(s, 400, 'shovel'), 400, 'one tap asked, one tap paid');
  const before = { ...s.side };
  sideLump(s, 400, 'shovel');
  assert.deepEqual({ ...s.side }, before, 'the shared budget never hears about the shovel');
  assert.ok(quoteSideLump(s, 400, 'lump') < 400, 'another prize is still held to the budget');
});

test('shovel: a press pays about one tap per full pile, a hover pays nothing, one press at most three piles', () => {
  assert.equal(SNOW_EVENT, 'tc:snow-knocked');
  assert.equal(shovelAsk({ amount: 1, press: true, x: 1, y: 2 }, 40), 40);
  assert.equal(shovelAsk({ amount: 0.5, press: true }, 40), 20);
  assert.equal(shovelAsk({ amount: 1, press: false }, 40), 0, 'hover');
  assert.equal(shovelAsk({ amount: 9, press: true }, 40), 40 * SEASON_UPS.shovelMaxPiles);
  assert.equal(shovelAsk({ amount: -1, press: true }, 40), 0);
  assert.equal(shovelAsk({ amount: NaN, press: true }, 40), 0);
  assert.equal(shovelAsk(null, 40), 0);
  const ups = code('../ui/season-ups.js');
  assert.match(ups, /engine\.pay\(ask, 'shovel', /, 'the engine pay path, its own source id');
  assert.match(ups, /if \(!isOn\('shovel'\)\) return;/, 'only while owned and switched on');
  assert.match(ups, /engine\.rates\(\)\.manualClick/, 'one hand tap, at that moment');
  assert.doesNotMatch(ups, /ctx\.rng|engine\.rng|\.rng\(/);
});

test('second sticker: presses that knocked snow, fifty in a lifetime, in season only, kept for good', () => {
  assert.equal(countsClear({ amount: 0.5, press: true }), true);
  assert.equal(countsClear({ amount: SEASON_UPS.clearMin, press: true }), true);
  assert.equal(countsClear({ amount: SEASON_UPS.clearMin / 2, press: true }), false, 'dust');
  assert.equal(countsClear({ amount: 1, press: false }), false, 'a hover');
  const life = createLife();
  for (let i = 0; i < SEASON_UPS.stickerClears - 1; i++) noteLife(life, 'snow');
  assert.equal(met(STICKER_BY_ID.x_snow, {}, life), false);
  assert.ok(!shown(life).some((s) => s.id === 'x_snow'), 'no empty slot before it is earned');
  noteLife(life, 'snow');
  assert.ok(syncLife(life).includes('x_snow'));
  assert.ok(shown(life).some((s) => s.id === 'x_snow'), 'in the book for good');
  assert.match(code('../ui/season-ups.js'), /if \(on && countsClear\(d\)\) ctx\.stickers\.note\('snow'\);/, 'counted in season only');
});

/* An older game keeps only the sticker ids and counters it knows (its parseStickers and parseLifeTally), and keeps
 * life.store as it is. This stands in for its first save without needing the older tree on disk. */
function olderGameResave(raw) {
  const data = JSON.parse(raw);
  for (const id of SEASON_STICKERS) delete data.life.stickers[id];
  for (const k of SEASON_TALLIES) delete data.life.tally[k];
  return JSON.stringify(data);
}

test('christmas stickers: earned stickers and counts survive a save made by an older game, and nothing is lowered or granted', () => {
  const life = createLife();
  life.runs = 2;
  noteLife(life, 'antler', 3);
  for (let i = 0; i < SEASON_UPS.stickerClears + 4; i++) noteLife(life, 'snow');
  assert.deepEqual(syncLife(life).sort(), ['x_antler', 'x_snow']);
  assert.deepEqual(life.store[SEASON_UPS_KEY], { tally: { antler: 3, snow: SEASON_UPS.stickerClears + 4 }, stickers: { x_antler: 3, x_snow: 3 } });

  const back = parse(olderGameResave(serialize(null, life, {})));
  assert.equal(back.life.stickers.x_antler, 3, 'the first Christmas sticker is back, with its run');
  assert.equal(back.life.stickers.x_snow, 3, 'the snow sticker is back');
  assert.equal(back.life.tally.antler, 3);
  assert.equal(back.life.tally.snow, SEASON_UPS.stickerClears + 4);
  assert.ok(shown(back.life).some((s) => s.id === 'x_snow'));

  /* a count is never lowered: the book's own higher count wins over an older mirror */
  const ahead = JSON.parse(serialize(null, life, {}));
  ahead.life.tally.snow = 200; ahead.life.store[SEASON_UPS_KEY].tally.snow = 7;
  const kept = parse(JSON.stringify(ahead));
  assert.equal(kept.life.tally.snow, 200);
  assert.equal(kept.life.store[SEASON_UPS_KEY].tally.snow, 200, 'the mirror is brought up to date on load');

  /* a mirrored count alone grants no sticker at load; only a mirrored id does */
  const partial = createLife();
  noteLife(partial, 'antler', 2);
  const p = parse(olderGameResave(serialize(null, partial, {})));
  assert.equal(p.life.tally.antler, 2);
  assert.equal(p.life.stickers.x_antler, undefined);
  /* odd mirror values change nothing */
  const odd = createLife();
  odd.store[SEASON_UPS_KEY] = { own: { lights: 1 }, stickers: { x_antler: -1, x_snow: 'x', t_bambi: 4 }, tally: { antler: NaN, snow: 0, golden: 9 } };
  const o = parse(serialize(null, odd, {}));
  assert.deepEqual(o.life.stickers, {});
  assert.deepEqual(o.life.tally, {});
  assert.deepEqual(seasonMarks(o.life), ['lights']);
  /* a player with neither sticker nor count gets no mirror at all */
  assert.equal(parse(serialize(null, createLife(), {})).life.store[SEASON_UPS_KEY], undefined);
});

test('season-only load: off season with no mark nothing is made; main.js fetches it in season or for a marked player', () => {
  const engine = { scopes: new Map(), stopped: false, life: createLife() };
  assert.equal(mountSeasonUps({ engine, on: false }), null);
  assert.equal(engine.scopes.size, 0, 'no scope, no timer, no element');
  const main = src('../main.js');
  assert.match(main, /if \(isChristmas\(\) \|\| seasonMarks\(life\)\.length\) import\('\.\/ui\/season-ups\.js'\)\.then\(\(m\) => m\.mountSeasonUps\(\{ engine \}\)\)/);
  assert.doesNotMatch(main, /^import .*season-ups/m, 'never a static import');
  assert.equal(UPS_SCOPE, SEASON_UPS_KEY);
  const ups = code('../ui/season-ups.js');
  assert.doesNotMatch(ups, /setTimeout|setInterval|requestAnimationFrame|ctx\.frame\(/, 'game clock only, no frame loop');
  assert.doesNotMatch(ups, /sfx\(ctx, 'sfx\/(?!ui_equip|reveal_chime)/, 'only sounds the game already plays');
});

test('fairy lights: no presses, a slow twinkle under 3 a second, steady under Gentle and reduced motion', () => {
  assert.match(UPS_CSS, /\.tc-lights \{[^}]*pointer-events: none/);
  assert.match(UPS_CSS, /body\.gentle \.tc-lights \.tc-bulb i \{ animation: none; opacity: 1; \}/);
  assert.match(UPS_CSS, /prefers-reduced-motion: reduce\) \{ \.tc-lights \.tc-bulb i \{ animation: none; opacity: 1; \} \}/);
  assert.doesNotMatch(UPS_CSS, /filter:|drop-shadow|blur/, 'no glow filter');
  assert.ok(LIGHTS.periodMs[0] >= 1000 / 3, 'never more than 3 dims a second');
  const html = lightsHtml(390);
  const periods = [...html.matchAll(/--p:(\d+)ms/g)].map((m) => Number(m[1]));
  assert.equal(periods.length, lightsLayout(390).n);
  for (const p of periods) assert.ok(p >= LIGHTS.periodMs[0] && p < LIGHTS.periodMs[1], String(p));
  assert.doesNotMatch(html, /<(button|a|input)\b|onclick|tabindex/i);
  assert.equal(lightsLayout(390).n, 8);
  assert.equal(lightsLayout(1280).n, 28);
  assert.equal(lightsLayout(5000).n, LIGHTS.max);
  assert.equal(lightsHtml(390), lightsHtml(390), 'the same string every time: no randomness');
});

test('bauble: a Button Shop face inside its own box, no press of its own, worn only once bought', () => {
  const face = FACE_HTML.bauble;
  assert.ok(face && face.includes('class="tc-bauble"'));
  assert.doesNotMatch(face, /<(button|a|input)\b|onclick|tabindex/i);
  assert.match(face, /viewBox="0 0 86 100"/);
  assert.equal(SKIN_NAMES.bauble, 'Bauble');
  const css = src('../ui/button-face-art.css');
  assert.match(css, /\.fz-face \.tc-bauble \{display:block;width:86px;height:100px/);
  assert.match(css, /\.fz-face \.tc-bb-body \{fill:#d92b45\}/, 'a red ornament in every theme, never the theme colour (black on a dark page)');
  assert.doesNotMatch(css.slice(css.indexOf('.tc-bb-body'), css.indexOf('.tc-bb-dot') + 60), /var\(--/, 'no theme colour on the ornament');
  assert.match(css, /\.gentle #world #btn\[data-art-face=bauble\]\.down \.tc-bauble \{transform:none\}/);
  assert.match(src('../ui/button-wardrobe.css'), /\.fz-face \{[^}]*pointer-events:none/);
  const run = (bubble) => ({ owned: { bubble: 1 }, off: {}, store: { bubble } });
  assert.ok(!wardrobeSkins(run({ choice: 'bauble' })).includes('bauble'), 'an unbought pick never shows');
  assert.ok(wardrobeSkins(run({ faces: { bauble: true } })).includes('bauble'));
  /* no new badge: a seasonal style never lights the Button Shop door */
  const allWaves = Object.fromEntries(SHOP_WAVES.map((w) => [w.id, true]));
  const copyOwned = Object.fromEntries(Object.entries(COPY_PRICES).flatMap(([f, row]) => Object.keys(row).map((v) => [f + ':' + v, true])));
  const ctx = { state: { fuzz: 1e9, store: { bubble: { faces: { 'human-check': true, emi: true }, waveStyles: allWaves, copyOwned } }, owned: { bubble: 1, f5: 1, f3: 1, depth: 1, glossy: 1 } } };
  assert.equal(buttonShopReady(ctx, []), false, 'the Bauble unbought and affordable, and the door stays quiet');
});

/* ---- saves: the live game (tree 3b5ff1b437, live on tc.cclabs.app today) and this tree read each other ---- */
const LIVE = '3b5ff1b437';
function liveTree(t) {
  const here = fileURLToPath(new URL('.', import.meta.url));
  let root;
  try { root = execFileSync('git', ['rev-parse', '--show-toplevel'], { cwd: here, encoding: 'utf8' }).trim(); } catch { t.skip('no git here'); return null; }
  const rel = 'ConditioningControlPanel/Resources/web/fuzz';
  const dir = mkdtempSync(join(tmpdir(), 'tc-live-save-'));
  const tar = join(dir, 'live.tar');
  const lfsOff = ['-c', 'filter.lfs.process=', '-c', 'filter.lfs.smudge=', '-c', 'filter.lfs.required=false'];
  try {
    execFileSync('git', [...lfsOff, 'archive', '-o', tar, LIVE, '--', `${rel}/sim`, `${rel}/data`, `${rel}/ui`, `${rel}/fx`, `${rel}/audio`, `${rel}/package.json`, 'ConditioningControlPanel/Resources/web/backroom/stations/wheel', 'ConditioningControlPanel/Resources/web/arcademy/emi'], { cwd: root, stdio: 'ignore' });
    execFileSync('tar', ['-xf', 'live.tar'], { cwd: dir, stdio: 'ignore' });   // a relative name: GNU tar reads 'C:' as a host
  } catch { rmSync(dir, { recursive: true, force: true }); t.skip(`commit ${LIVE} not in this clone`); return null; }
  return { dir, fuzz: join(dir, rel) };
}

test('saves: a save from this tree loads in the live game without losing the run or the mark, and comes back whole', async (t) => {
  const live = liveTree(t);
  if (!live) return;
  try {
    const old = await import(pathToFileURL(join(live.fuzz, 'sim/save.js')).href);
    const run = createRun({ seed: 99 });
    run.fuzz = 12345; run.total = 54321; run.clock = 600000; run.taps = 321;
    run.store[UPS_SCOPE] = { own: { shovel: 1, lights: 1 }, on: { lights: true, shovel: false } };
    run.store.bubble = { faces: { bauble: true, 'human-check': true }, choice: 'bauble' };
    run.sources.shovel = 77;
    const life = createLife();
    life.contract = true; life.runs = 4;
    for (const id of ['shovel', 'lights', 'bauble', 'snow_globe_2027']) markSeasonUp(life, id);
    noteLife(life, 'snow', 12);
    noteLife(life, 'antler', 3);
    assert.ok(syncLife(life).includes('x_antler'));
    const mine = serialize(run, life, { again: 1 });

    const there = old.parse(mine);
    assert.ok(there && there.run, 'the live parser reads it');
    assert.equal(there.run.fuzz, 12345); assert.equal(there.run.total, 54321); assert.equal(there.run.taps, 321);
    assert.deepEqual(there.run.store[UPS_SCOPE], run.store[UPS_SCOPE], 'the run keeps what it bought');
    assert.equal(there.run.store.bubble.faces.bauble, true);
    assert.equal(there.run.sources.shovel, 77);
    assert.deepEqual(there.life.store[SEASON_UPS_KEY].own, { shovel: 1, lights: 1, bauble: 1, snow_globe_2027: 1 }, 'the mark survives the live parser');
    assert.deepEqual(there.life.store[SEASON_UPS_KEY].tally, { antler: 3, snow: 12 }, 'the mirror of the counters survives the live parser');
    assert.deepEqual(there.life.store[SEASON_UPS_KEY].stickers, { x_antler: 5 }, 'the mirror of the sticker survives the live parser');
    assert.equal(there.life.runs, 4);

    /* the live game saves it again with its own code; this tree reads that back */
    const again = old.serialize(there.run, there.life, there.extras);
    const back = parse(again);
    assert.ok(back && back.run);
    assert.equal(back.run.fuzz, 12345);
    assert.deepEqual(back.run.store[UPS_SCOPE], run.store[UPS_SCOPE]);
    assert.equal(back.run.store.bubble.choice, 'bauble');
    assert.deepEqual(seasonMarks(back.life).sort(), ['bauble', 'lights', 'shovel', 'snow_globe_2027'], 'the mark is still there after the round trip');
    assert.equal(back.life.tally.snow, 12, 'the snow count survives a rollback');
    assert.equal(back.life.tally.antler, 3, 'the antler count survives a rollback');
    assert.equal(back.life.stickers.x_antler, 5, 'the first Christmas sticker survives a rollback, with its run');

    /* the live game's button never wears a face it does not know: the pick falls back */
    const liveFaces = await import(pathToFileURL(join(live.fuzz, 'ui/button-faces.js')).href);
    assert.ok(!liveFaces.wardrobeSkins(there.run, false).includes('bauble'));
  } finally { rmSync(live.dir, { recursive: true, force: true }); }
});

test('saves: a save from the live game loads in this tree whole, with no mark and nothing seasonal owned', async (t) => {
  const live = liveTree(t);
  if (!live) return;
  try {
    const old = await import(pathToFileURL(join(live.fuzz, 'sim/save.js')).href);
    const oldEco = await import(pathToFileURL(join(live.fuzz, 'sim/economy.js')).href);
    const run = oldEco.createRun({ seed: 5 });
    run.fuzz = 999; run.total = 4242; run.clock = 120000;
    run.store.bubble = { faces: { 'human-check': true }, choice: 'human-check' };
    const life = old.createLife();
    life.contract = true; life.runs = 2; life.tally.golden = 3; life.store.z_note = { x: 1 };
    const raw = old.serialize(run, life, { sky: null });
    const here = parse(raw);
    assert.ok(here && here.run);
    assert.equal(here.run.fuzz, 999); assert.equal(here.run.total, 4242);
    assert.equal(here.run.store.bubble.choice, 'human-check');
    assert.equal(here.life.runs, 2); assert.equal(here.life.tally.golden, 3);
    assert.deepEqual(here.life.store.z_note, { x: 1 });
    assert.deepEqual(seasonMarks(here.life), []);
    assert.equal(here.run.store[UPS_SCOPE], undefined);
  } finally { rmSync(live.dir, { recursive: true, force: true }); }
});
