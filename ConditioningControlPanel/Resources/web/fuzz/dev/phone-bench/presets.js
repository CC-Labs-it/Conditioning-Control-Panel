/* dev/phone-bench/presets.js - the bench's runs, routes and Wall looks as data (2026-11-29). DEV ONLY: nothing in the
 * game links here. A new Wall look is one more row in WALLS; a new run is one more row in RUNS.
 *
 * `qs` goes on the game page's address; the heat numbers (ui/perf.js heat-*) and phone-caps (ui/edition.js) are read
 * only on local, LAN and *.pages.dev hosts, so the same numbers do nothing on the live site. */

/** The forks a LATE state picks, the profile's way (handoff-1129/tc-heat-fix/fix.mjs): the first three halfway through,
 *  all five before the last grant. */
export const ROUTES = Object.freeze({
  slides: Object.freeze({
    label: 'Slideshow',
    note: 'the profile route: Watch, Rest, Slideshow, More Ads, Trance',
    picks: [['f1', 'eyes'], ['f2', 'sweet'], ['f3', 'slides'], ['f4', 'sell'], ['f5', 'trance']],
  }),
  /* Swipe Feed deals mostly gifs and muted clips in a scrolling column, and none of the heat fixes caps it (the Wall
   * numbers only touch the Slideshow); Tap adds the timed order and test cards on top of the button; Goon's first theme
   * row mounts three picture screens, one of them a clip. Watch keeps the bouncing words. */
  feed: Object.freeze({
    label: 'Swipe Feed',
    note: 'the heavier one: Watch, Tap, Swipe Feed, More Ads, Goon',
    picks: [['f1', 'eyes'], ['f2', 'strict'], ['f3', 'scroll'], ['f4', 'sell'], ['f5', 'goon']],
    /* On a phone the feed waits folded as a tab; the LATE state opens it (main.js does the same for ?focus=feed). */
    show: ['d_scroll'],
  }),
});

/** Wall of Frames looks for run 3 (Slideshow only). The fix ships 16 tiles, 4 drifting. */
export const WALLS = Object.freeze([
  Object.freeze({ id: 'w24', label: 'Wall 24 tiles, 8 moving', qs: { 'heat-wallTiles': 24, 'heat-wallKenBurns': 8 } }),
  Object.freeze({ id: 'w32', label: 'Wall 32 tiles, 12 moving, 2 clips', qs: { 'heat-wallTiles': 32, 'heat-wallKenBurns': 12, 'heat-wallMovers': 2 } }),
]);

/** Run R split for a dead tab: each turns one piece of the cockpit off (ui/perf.js heat-ck*). Dev labels. */
export const CRASH_SPLITS = Object.freeze([
  Object.freeze({ id: 'Rg', label: 'cockpit with the glass off (an opened toy stands with no glass and no dim)', qs: { 'heat-ckGlass': 0 } }),
  Object.freeze({ id: 'Ra', label: 'nothing opens by itself (a ready tag waits for a tap)', qs: { 'heat-ckAutoOpen': 0 } }),
  Object.freeze({ id: 'Rf', label: 'toy fit held after its first pass', qs: { 'heat-ckFitOnce': 1 } }),
  Object.freeze({ id: 'Rt', label: 'round three tweens off', qs: { 'heat-ckTweens': 0 } }),
  Object.freeze({ id: 'Rz', label: 'all four off at once', qs: { 'heat-ckGlass': 0, 'heat-ckAutoOpen': 0, 'heat-ckFitOnce': 1, 'heat-ckTweens': 0 } }),
]);

/** Every run: what the host sends (edition) and what goes on the game's address (qs). seconds = the measured window.
 *  The phone shell (ui/perf.js PHONE_SHELL, 2026-11-29) turns itself on on a phone, so the older runs say
 *  phone-shell=0 to keep measuring what they measured before; the two shell runs come first. */
const OLD = { 'phone-shell': 0 };
export const RUNS = Object.freeze([
  /* The real late run (step 2): what the game's own planner (sim/journey.js buildPlan) has a small run own at its end,
   * bought row by row on the run's own Journey shop. Judge clutter here; the all-granted runs S and Ss are the worst case. */
  { id: 'R', label: "Real late run (the planner's small run at its end), phone cockpit (2 min)", edition: 'small', qs: { 'phone-shell': 1 }, seconds: 120, real: true },
  /* Run R with one cockpit piece switched off each (crash lane, 2026-11-29): when a tab dies on R and lives on one of
   * these, that piece is the one to look at. ui/perf.js holds the numbers. */
  ...CRASH_SPLITS.map((x) => ({ id: x.id, label: 'Run R, ' + x.label + ' (2 min)', edition: 'small', qs: { 'phone-shell': 1, ...x.qs }, seconds: 120, real: true })),
  { id: 'Rs', label: 'Play 10 min on run R (phone cockpit, measured)', edition: 'small', qs: { 'phone-shell': 1 }, seconds: 600, soak: true, real: true },
  { id: 'S', label: 'Small, late, everything granted (worst case), phone cockpit (2 min)', edition: 'small', qs: { 'phone-shell': 1 }, seconds: 120 },
  { id: 'Ss', label: 'Soak 10 min of run S (everything granted, phone cockpit)', edition: 'small', qs: { 'phone-shell': 1 }, seconds: 600, soak: true },
  { id: '1', label: 'Small, late, as live today', edition: 'small', qs: { heat: 'off', ...OLD }, seconds: 60 },
  { id: '2', label: 'Small, late, heat fix on', edition: 'small', qs: { ...OLD }, seconds: 60 },
  ...WALLS.map((w, i) => ({ id: '3' + 'abcdefgh'[i], label: 'Small, late, ' + w.label, edition: 'small', qs: { ...w.qs, ...OLD }, seconds: 60, route: 'slides' })),
  { id: '4', label: 'Full, late, phone caps on, heat fix on', edition: 'full', qs: { 'phone-caps': 1, ...OLD }, seconds: 60 },
  { id: '5', label: 'Full, late, phone caps off (a desktop draws this)', edition: 'full', qs: { 'phone-caps': 0, ...OLD }, seconds: 60 },
  { id: '6s', label: 'Soak 10 min of run 2', edition: 'small', qs: { ...OLD }, seconds: 600, soak: true },
  { id: '6f', label: 'Soak 10 min of run 4', edition: 'full', qs: { 'phone-caps': 1, ...OLD }, seconds: 600, soak: true },
].map(Object.freeze));

/** Robot taps on the game button while measuring, as the profile did (3 a second). */
export const ROBOT_TAPS_PER_S = 3;
/** Settle times of the LATE recipe (fix.mjs): after the half grant, after the whole grant. */
export const SETTLE_MID_MS = 8000;
export const SETTLE_LATE_MS = 10000;
/** A picture list older than this is refused (the Scrolller rule: nothing kept past 24 hours). */
export const PICS_MAX_AGE_MS = 24 * 3600 * 1000;
