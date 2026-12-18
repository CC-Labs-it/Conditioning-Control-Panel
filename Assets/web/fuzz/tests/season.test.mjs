import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { isChristmas, setHostSeason, resetHostSeasonForTests, HOST_SEASONS, SEASON_UP_IDS, seasonRowShows, markSeasonUp, keepSeasonUps, seasonMarks } from '../sim/season.js';
import { createLife } from '../sim/save.js';
import { createRun } from '../sim/economy.js';
import { mountAntler } from '../ui/season-antler.js';
import { mountSeasonUps } from '../ui/season-ups.js';
import { FACE_STYLES, styleListed } from '../ui/button-shop.js';

const live = { hostname: 'tc.cclabs.app', search: '' };

test('Christmas runs from 15 December 2026 to the end of 6 January 2027 on the player\'s clock', () => {
  assert.equal(isChristmas({ ...live, now: new Date(2026, 11, 14, 23, 59, 59) }), false);
  assert.equal(isChristmas({ ...live, now: new Date(2026, 11, 15, 0, 0, 0) }), true);
  assert.equal(isChristmas({ ...live, now: new Date(2027, 0, 6, 23, 59, 59) }), true);
  assert.equal(isChristmas({ ...live, now: new Date(2027, 0, 7, 0, 0, 0) }), false);
  assert.equal(isChristmas({ ...live, now: new Date(2027, 11, 25) }), false);
});

test('the preview switch works on a local address and never on the live site', () => {
  const july = new Date(2026, 6, 1), xmas = new Date(2026, 11, 25);
  assert.equal(isChristmas({ hostname: 'localhost', search: '?season=christmas', now: july }), true);
  assert.equal(isChristmas({ hostname: 'localhost', search: '?season=off', now: xmas }), false);
  assert.equal(isChristmas({ hostname: 'tc.cclabs.app', search: '?season=christmas', now: july }), false);
  assert.equal(isChristmas({ hostname: 'tc.cclabs.app', search: '?season=off', now: xmas }), true);
});

/* ---- the host's switch (owner 2026-12-17, desktop 7.4.10; CONTRACT.md 3.1 caps.season) ---- */
const july = new Date(2026, 6, 1), xmas = new Date(2026, 11, 25);

test('the order: the local preview query beats the host, the host beats the dates, junk falls back to the dates', () => {
  assert.equal(isChristmas({ hostname: 'localhost', search: '?season=christmas', now: xmas, host: 'off' }), true, 'query beats host');
  assert.equal(isChristmas({ hostname: 'localhost', search: '?season=off', now: july, host: 'christmas' }), false, 'query beats host');
  assert.equal(isChristmas({ ...live, now: xmas, host: 'off' }), false, 'host beats dates');
  assert.equal(isChristmas({ ...live, now: july, host: 'christmas' }), true, 'host beats dates');
  assert.equal(isChristmas({ hostname: 'tc.cclabs.app', search: '?season=christmas', now: xmas, host: 'off' }), false, 'no query on the live site: the host decides');
  for (const junk of [undefined, null, '', 'Christmas', 'on', true, 1, {}, ['off']]) {
    resetHostSeasonForTests();
    assert.equal(setHostSeason(junk), null, String(junk));
    assert.equal(isChristmas({ ...live, now: xmas }), true, `${String(junk)}: the dates`);
    assert.equal(isChristmas({ ...live, now: july }), false, `${String(junk)}: the dates`);
  }
  resetHostSeasonForTests();
});

test('the host\'s word is latched for the page load: a later call changes nothing until a reload', () => {
  resetHostSeasonForTests();
  assert.deepEqual([...HOST_SEASONS], ['off', 'christmas']);
  assert.equal(setHostSeason('off'), 'off');
  assert.equal(isChristmas({ ...live, now: xmas }), false);
  assert.equal(setHostSeason('christmas'), 'off', 'latched');
  assert.equal(isChristmas({ ...live, now: xmas }), false);
  resetHostSeasonForTests();
  assert.equal(setHostSeason(undefined), null, 'a silent host latches silence');
  assert.equal(setHostSeason('off'), null, 'still latched');
  assert.equal(isChristmas({ ...live, now: xmas }), true);
  resetHostSeasonForTests();
  assert.equal(setHostSeason('christmas'), 'christmas');
  assert.equal(isChristmas({ ...live, now: july }), true);
  resetHostSeasonForTests();
  /* main.js hands it over once, in onInit, beside setEdition and before start() */
  const main = readFileSync(new URL('../main.js', import.meta.url), 'utf8');
  assert.equal((main.match(/setHostSeason\(/g) || []).length, 1, 'one call');
  const boot = main.slice(main.indexOf('bridge.boot({ onInit: (init) => {'), main.indexOf('function start(init)'));
  assert.ok(boot.length > 0 && boot.includes('return start(init)'));
  assert.ok(boot.indexOf('setEdition(init') < boot.indexOf('setHostSeason(init?.caps?.season)'), 'beside setEdition');
  assert.ok(boot.indexOf('setHostSeason(') < boot.indexOf('start(init)'), 'before start');
});

test('"off" inside the dates: nothing seasonal mounts for a player with no marks', () => {
  resetHostSeasonForTests();
  setHostSeason('off');
  try {
    assert.equal(isChristmas({ ...live, now: xmas }), false);
    assert.equal(isChristmas(), false, 'the defaults read the latch');
    const life = createLife();
    const engine = { scopes: new Map(), stopped: false, life };
    assert.equal(mountAntler({ engine }), null, 'no antler llama');
    assert.equal(mountSeasonUps({ engine }), null, 'no Christmas looks');
    assert.equal(engine.scopes.size, 0);
    assert.equal(styleListed(FACE_STYLES.find((s) => s.id === 'bauble'), { life }), false, 'no Bauble in the Button Shop');
    for (const id of SEASON_UP_IDS) assert.equal(seasonRowShows(id, { on: isChristmas(), life }), false, id);
    /* every seasonal door in main.js asks the one switch (the looks also open for a marked player, pinned below) */
    const main = readFileSync(new URL('../main.js', import.meta.url), 'utf8');
    for (const m of ['season-snow', 'season-antler', 'season-dress']) assert.match(main, new RegExp(`if \\(isChristmas\\(\\)\\) import\\('\\./ui/${m}\\.js'\\)`), m);
    assert.match(main, /if \(isChristmas\(\) \|\| seasonMarks\(life\)\.length\) import\('\.\/ui\/season-ups\.js'\)/);
  } finally { resetHostSeasonForTests(); }
});

test('"off": a player who bought a Christmas thing keeps it and uses it, as after 6 January', () => {
  resetHostSeasonForTests();
  setHostSeason('off');
  try {
    const life = createLife();
    for (const id of SEASON_UP_IDS) markSeasonUp(life, id);
    assert.equal(isChristmas(), false);
    for (const id of SEASON_UP_IDS) assert.equal(seasonRowShows(id, { on: isChristmas(), life }), true, id);
    assert.equal(styleListed(FACE_STYLES.find((s) => s.id === 'bauble'), { life }), true, 'the Bauble stays in the Button Shop');
    const run = createRun();
    assert.equal(keepSeasonUps(run, life), true, 'the run owns them from the start');
    assert.deepEqual(run.store.season_ups.own, { shovel: 1, lights: 1 });
    assert.equal(run.store.bubble.faces.bauble, true);
    /* and the looks still mount: main.js opens them for a marked player whatever the season says */
    assert.ok(seasonMarks(life).length > 0);
    const main = readFileSync(new URL('../main.js', import.meta.url), 'utf8');
    assert.match(main, /if \(isChristmas\(\) \|\| seasonMarks\(life\)\.length\) import\('\.\/ui\/season-ups\.js'\)\.then\(\(m\) => m\.mountSeasonUps\(\{ engine \}\)\)/);
  } finally { resetHostSeasonForTests(); }
});
