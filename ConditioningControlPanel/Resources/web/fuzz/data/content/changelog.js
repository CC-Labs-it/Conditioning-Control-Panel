/* data/content/changelog.js - the game's one version number and its notes (owner 2026-12-01, T&C 1.0 go-live): the main
 * menu's notepad (ui/main-menu.js), the notes card and the returning player's card (ui/notes-card.js) read them, the
 * rules live in ui/notes-model.js. One number on every platform: the website, the phone, the standalone program and the
 * CCP app all show GAME_VERSION.
 *
 * CHANGELOG is newest first, one entry per version: { v, date, lines }. Each line is { t, ed }: ed 'all' is for everyone
 * (the small edition sees only these), 'full' only for the full edition, shown under its own small heading; a plain
 * string is a line for everyone (owner 2026-12-01). Player-facing words spoil nothing (no ending by name, no list of what
 * the full edition holds). The 1.0 lines are the owner's approved words (2026-12-01); the date stays a placeholder
 * (the card hides a date that is not real) until the deploy sets it. */

export const GAME_VERSION = '1.0.2';

/** True while the owner has not approved the words below. */
export const CHANGELOG_DRAFT = false;

/* 1.0.1 (owner 2026-12-02): 1.0 was out only a few hours, so 1.0.1 is ONE entry that recaps 1.0 too (its approved lines,
 * Mystery Boxes cut by the owner) under the five new 1.0.1 lines; the separate 1.0 entry is folded in here. */
/* 1.0.2 (owner 2026-12-17): the Christmas update, four lines for everyone, approved as written. Only the newest entry
 * carries the date placeholder (the web stage replaces exactly one); 1.0.1 has the day it went live. */
export const CHANGELOG = Object.freeze([
  Object.freeze({
    v: '1.0.2',
    date: '2026-12-..',
    lines: Object.freeze([
      { t: "Christmas, until 6 January: snow settles on the page and can be knocked off, the radio plays twelve Christmas songs, and the page wears some seasonal dressing.", ed: 'all' },
      { t: "New to buy and keep: Fairy Lights and a Snow Shovel in Looks, and a Bauble in the Button Shop. Two stickers can only be earned during the season.", ed: 'all' },
      { t: "The late game is tidier: the count stays readable, the quiz waits for room, and one badge at a time asks for a tap.", ed: 'all' },
      { t: "One optional question after a run ends.", ed: 'all' },
    ]),
  }),
  Object.freeze({
    v: '1.0.1',
    date: '2026-12-02',
    lines: Object.freeze([
      { t: "Cards that decide how a run ends now say so, and the ones you have already seen wear a sticker, so autopilot has to try a little harder.", ed: 'all' },
      { t: "The map stopped pointing somewhere you can no longer go.", ed: 'all' },
      { t: "Your own pictures can stay on this device between visits if you tick the box, and they never leave it.", ed: 'all' },
      { t: "Wallpaper keeps your picture wall behind it instead of taking it away.", ed: 'all' },
      { t: "Pick a Theme now says which themes change how a run ends.", ed: 'full' },
      { t: "Plays on a phone now, all of it: the button fits a thumb, the shop slides up from the bottom, and toys open where you can reach them.", ed: 'all' },
      { t: "Every podcast gets three new episodes, and the radio gets fourteen new tracks, including the first ones for a station that had none.", ed: 'all' },
      { t: "Toys, quizzes and ad cards come round less often and pay more when they do.", ed: 'all' },
      { t: "Things arrive with a little bounce and leave with one, and the main button presses on a spring.", ed: 'all' },
      { t: "A notice that lands under a busy thumb waits a moment before it takes a tap.", ed: 'all' },
      { t: "This notepad, which remembers what changed so you don't have to.", ed: 'all' },
      { t: "At the start of a run you pick one of two moods, or none, and a mood only ever helps.", ed: 'full' },
      { t: "The star map spreads its stars apart, draws each one as a faint spiral, and lets you pinch to zoom.", ed: 'full' },
    ]),
  }),
]);

/** The notepad, the notes card and the returning player's card. Words approved by the owner unchanged (2026-12-01). */
export const NOTES_COPY = Object.freeze({
  pad: 'What changed',             // the notepad's accessible name
  padUnread: 'What changed, new notes',
  title: 'What changed',
  fresh: 'new',                    // the mark on a version the player has not read yet
  close: 'Close',
  backTitle: 'What changed since you last played',
  all: 'All notes',
  gotIt: 'Got it',
  more: 'More in All notes.',      // the returning card had to leave lines out
  fullOnly: 'Full version',        // the small heading over the lines only the full edition has
  stale: 'A newer version is ready',
  reload: 'Reload',
  footer: '{game} {v}',
  inCcp: 'in CCP {v}',
  inApp: 'app {v}',
});
