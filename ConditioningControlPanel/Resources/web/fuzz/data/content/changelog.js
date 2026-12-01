/* data/content/changelog.js - the game's one version number and its notes (owner 2026-12-01, T&C 1.0 go-live): the main
 * menu's notepad (ui/main-menu.js), the notes card and the returning player's card (ui/notes-card.js) read them, the
 * rules live in ui/notes-model.js. One number on every platform: the website, the phone, the standalone program and the
 * CCP app all show GAME_VERSION.
 *
 * CHANGELOG is newest first, one entry per version: { v, date, lines }. Each line is { t, ed }: ed 'all' is for everyone
 * (the small edition sees only these), 'full' only for the full edition, shown under its own small heading; a plain
 * string is a line for everyone (owner 2026-12-01). Player-facing words spoil nothing (no ending by name, no list of what
 * the full edition holds). DRAFT: the lines below are placeholders until the owner approves the
 * real ones; CHANGELOG_DRAFT goes false then. */

export const GAME_VERSION = '1.0';

/** True while the owner has not approved the words below. */
export const CHANGELOG_DRAFT = true;

export const CHANGELOG = Object.freeze([
  Object.freeze({
    v: '1.0',
    date: '2026-12-..',
    lines: Object.freeze([
      'DRAFT line one of the 1.0 notes, written by the director and approved by the owner before it ships.',
      'DRAFT line two: a second placeholder so the card shows how a short list reads.',
      'DRAFT line three: the last placeholder for everyone.',
      { t: 'DRAFT full-only line: a placeholder only the full edition sees.', ed: 'full' },
    ]),
  }),
]);

/** The notepad, the notes card and the returning player's card. DRAFT words (2026-12-01), not approved. */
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
