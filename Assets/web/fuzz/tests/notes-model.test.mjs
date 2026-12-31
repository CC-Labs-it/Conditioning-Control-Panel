/* The changelog notepad's rules (ui/notes-model.js, owner 2026-12-01, T&C 1.0): the version compare, what is unread, who
 * gets the returning player's card, the card's length, the footer line and the website's stale-tab check. */
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { cmpVersion, cleanVersion, unread, wantCard, cardEntries, footerLine, staleFrom, STALE_EVERY_MS, editionView, noteLine } from '../ui/notes-model.js';
import { GAME_VERSION, CHANGELOG, CHANGELOG_DRAFT, NOTES_COPY } from '../data/content/changelog.js';

const LIST = [
  { v: '1.2', date: '2027-02-01', lines: ['c1', 'c2', 'c3'] },
  { v: '1.1', date: '2027-01-01', lines: ['b1', 'b2', 'b3'] },
  { v: '1.0', date: '2026-12-01', lines: ['a1', 'a2'] },
];

test('one number: the game is 1.0.2 and the list is newest first with the current version on top', () => {
  assert.equal(GAME_VERSION, '1.0.2');
  /* the web stage replaces the date placeholder exactly once: only the newest entry may carry it */
  assert.deepEqual(CHANGELOG.filter((e) => !/^\d{4}-\d{2}-\d{2}$/.test(e.date)).map((e) => e.v), [GAME_VERSION]);
  /* 1.0.2, the Christmas update: four lines, all for everyone (the small edition has the Looks, the Button Shop and the quiz) */
  assert.deepEqual(CHANGELOG[0].lines.map((l) => noteLine(l).ed), ['all', 'all', 'all', 'all']);
  assert.equal(CHANGELOG[1].v, '1.0.1');
  assert.equal(CHANGELOG[1].lines.length, 13, 'the 1.0.1 lines are untouched');
  assert.equal(CHANGELOG[0].v, GAME_VERSION);
  for (let i = 1; i < CHANGELOG.length; i++) assert.ok(cmpVersion(CHANGELOG[i - 1].v, CHANGELOG[i].v) > 0, 'newest first');
  for (const e of CHANGELOG) {
    assert.ok(cleanVersion(e.v), e.v);
    assert.ok(Array.isArray(e.lines) && e.lines.length > 0, e.v);
  }
  assert.equal(typeof CHANGELOG_DRAFT, 'boolean');
  for (const e of CHANGELOG) for (const l of e.lines) assert.ok(noteLine(l), JSON.stringify(l));
  if (CHANGELOG_DRAFT) {
    assert.ok(CHANGELOG[0].lines.every((l) => /DRAFT/.test(noteLine(l).t)), 'placeholders say they are drafts');
    const eds = CHANGELOG[0].lines.map((l) => noteLine(l).ed);
    assert.ok(eds.includes('all') && eds.includes('full'), 'the draft shows both groups: everyone and full only');
  }
});

test('a line carries its edition: plain strings are for everyone, only "full" is full only', () => {
  assert.deepEqual(noteLine('x'), { t: 'x', ed: 'all' });
  assert.deepEqual(noteLine({ t: 'x', ed: 'all' }), { t: 'x', ed: 'all' });
  assert.deepEqual(noteLine({ t: 'x', ed: 'full' }), { t: 'x', ed: 'full' });
  assert.deepEqual(noteLine({ t: 'x', ed: 'small' }), { t: 'x', ed: 'all' }, 'anything else reads as everyone');
  for (const bad of ['', '  ', null, 7, {}, { t: '' }, { ed: 'full' }]) assert.equal(noteLine(bad), null, JSON.stringify(bad));
});

const MIXED = [
  { v: '1.2', date: '2027-02-01', lines: [{ t: 'full only', ed: 'full' }] },
  { v: '1.1', date: '2027-01-01', lines: ['plain', { t: 'both see', ed: 'all' }, { t: 'full extra', ed: 'full' }] },
  { v: '1.0', date: '2026-12-01', lines: ['a1'] },
];

test('the full edition sees two groups per version; the small edition only the everyone lines', () => {
  assert.deepEqual(editionView(MIXED), [
    { v: '1.2', date: '2027-02-01', all: [], full: ['full only'] },
    { v: '1.1', date: '2027-01-01', all: ['plain', 'both see'], full: ['full extra'] },
    { v: '1.0', date: '2026-12-01', all: ['a1'], full: [] },
  ]);
  assert.deepEqual(editionView(MIXED, { small: true }), [
    { v: '1.1', date: '2027-01-01', all: ['plain', 'both see'], full: [] },
    { v: '1.0', date: '2026-12-01', all: ['a1'], full: [] },
  ], 'a version with no everyone lines is not there for the small edition');
  assert.deepEqual(editionView([{ v: '1.0', lines: [] }]), [], 'a version with nothing to show is left out');
  assert.deepEqual(editionView(CHANGELOG, { small: true })[0].full, []);
});

test('unread and wantCard per edition: full-only notes never count for a small player', () => {
  assert.deepEqual(unread('1.1', MIXED).map((e) => e.v), ['1.2'], 'full: the full-only version is unread');
  assert.deepEqual(unread('1.1', MIXED, { small: true }), [], 'small: no dot');
  assert.deepEqual(unread('1.0', MIXED, { small: true }).map((e) => e.v), ['1.1']);
  assert.deepEqual(unread(null, MIXED, { small: true }).map((e) => e.v), ['1.1', '1.0']);
  assert.equal(wantCard({ hasSave: true, lastRead: '1.1', current: '1.2', list: MIXED }), true, 'full: a card');
  assert.equal(wantCard({ hasSave: true, lastRead: '1.1', current: '1.2', list: MIXED, small: true }), false, 'small: no card');
  assert.equal(wantCard({ hasSave: true, lastRead: '1.0', current: '1.2', list: MIXED, small: true }), true, 'small: 1.1 has everyone lines');
  assert.equal(wantCard({ hasSave: false, lastRead: null, current: '1.2', list: MIXED }), false, 'still never a fresh player');
  assert.equal(wantCard({ hasSave: true, lastRead: '1.2', current: '1.2', list: MIXED }), false);
  assert.equal(wantCard({ hasSave: true, lastRead: null, current: GAME_VERSION, list: CHANGELOG, small: true }), true, 'the 1.0 draft has everyone lines');
  assert.equal(wantCard({ hasSave: true, lastRead: null, current: GAME_VERSION, list: CHANGELOG }), true);
});

test('cmpVersion compares dotted numbers', () => {
  assert.ok(cmpVersion('1.0', '0.1.3') > 0);
  assert.ok(cmpVersion('0.1.3', '1.0') < 0);
  assert.equal(cmpVersion('1.0', '1'), 0);
  assert.equal(cmpVersion('1.0.0', '1.0'), 0);
  assert.ok(cmpVersion('1.10', '1.9') > 0);
  assert.ok(cmpVersion('2', '1.99.99') > 0);
  assert.equal(cleanVersion(' 1.0 '), '1.0');
  for (const bad of ['', 'v1.0', '1..0', '1.0-beta', null, 10, {}, '1.2.3.4.5']) assert.equal(cleanVersion(bad), null, String(bad));
});

test('unread: entries newer than the last read one; none read means everything from 1.0', () => {
  assert.deepEqual(unread('1.2', LIST), []);
  assert.deepEqual(unread('1.1', LIST).map((e) => e.v), ['1.2']);
  assert.deepEqual(unread('1.0', LIST).map((e) => e.v), ['1.2', '1.1']);
  assert.deepEqual(unread(null, LIST).map((e) => e.v), ['1.2', '1.1', '1.0']);
  assert.deepEqual(unread(undefined, LIST).map((e) => e.v), ['1.2', '1.1', '1.0']);
  assert.deepEqual(unread('nonsense', LIST).map((e) => e.v), ['1.2', '1.1', '1.0'], 'an odd marker reads as none');
  assert.deepEqual(unread(null, [{ v: '0.1.3', lines: ['x'] }, ...LIST]).length, 3, 'nothing before 1.0 counts as unread');
  assert.deepEqual(unread(null, CHANGELOG).map((e) => e.v), CHANGELOG.map((e) => e.v), 'a save from before the notepad has every entry to read');
  assert.deepEqual(unread('1.0.1', CHANGELOG).map((e) => e.v), [GAME_VERSION], 'a 1.0.1 player has the newest entry to read');
  assert.deepEqual(unread(GAME_VERSION, CHANGELOG), []);
  assert.deepEqual(unread(null, null), []);
});

test('wantCard: a returning save with an older or missing marker, never a fresh player', () => {
  assert.equal(wantCard({ hasSave: false, lastRead: null, current: '1.0' }), false, 'a fresh player gets no card');
  assert.equal(wantCard({ hasSave: true, lastRead: null, current: '1.0' }), true, 'a save from before the notepad');
  assert.equal(wantCard({ hasSave: true, current: '1.0' }), true);
  assert.equal(wantCard({ hasSave: true, lastRead: '1.0', current: '1.0' }), false, 'already read');
  assert.equal(wantCard({ hasSave: true, lastRead: '1.0', current: '1.1' }), true);
  assert.equal(wantCard({ hasSave: true, lastRead: '1.2', current: '1.1' }), false, 'a newer marker (a rolled back build) asks nothing');
  assert.equal(wantCard(), false);
});

test('the returning card stays short; the newest entry always shows', () => {
  const view = editionView(LIST);
  assert.deepEqual(cardEntries(view, 6).entries.map((e) => e.v), ['1.2', '1.1']);
  assert.equal(cardEntries(view, 6).more, true);
  assert.deepEqual(cardEntries(view, 8).entries.map((e) => e.v), ['1.2', '1.1', '1.0']);
  assert.equal(cardEntries(view, 8).more, false);
  const cut = cardEntries(view, 2);
  assert.deepEqual(cut.entries.map((e) => [e.v, e.all]), [['1.2', ['c1', 'c2']]]);
  assert.equal(cut.more, true);
  assert.deepEqual(cardEntries([], 6), { entries: [], more: false });
  /* both groups count toward the length, everyone lines kept first when the newest is cut */
  const mixed = cardEntries(editionView(MIXED), 2);
  assert.deepEqual(mixed.entries.map((e) => [e.v, e.all, e.full]), [['1.2', [], ['full only']]]);
  const cut2 = cardEntries(editionView([MIXED[1]]), 2);
  assert.deepEqual(cut2.entries.map((e) => [e.all, e.full]), [[['plain', 'both see'], []]]);
  assert.equal(cut2.more, true);
});

test('the footer names the game version, and the host version when a host sends one', () => {
  assert.equal(footerLine('1.0', {}), 'Terms & Conditioning 1.0');
  assert.equal(footerLine('1.0', { update: { current: '1.0.0' } }), 'Terms & Conditioning 1.0 · app 1.0.0');
  assert.equal(footerLine('1.0', { host: { version: '7.4.3' } }), 'Terms & Conditioning 1.0 · in CCP 7.4.3');
  assert.equal(footerLine('1.0', { host: { version: '' }, update: { current: 3 } }), 'Terms & Conditioning 1.0');
  assert.equal(footerLine('1.0', null), 'Terms & Conditioning 1.0');
});

test('stale tab: another version or another stamped tree; anything odd is never stale', () => {
  const me = { v: '1.0', tree: 'abc123' };
  assert.equal(staleFrom({ v: '1.0', tree: 'abc123' }, me), false);
  assert.equal(staleFrom({ v: '1.1', tree: 'abc123' }, me), true);
  assert.equal(staleFrom({ v: '1.0', tree: 'def456' }, me), true);
  assert.equal(staleFrom({ v: '1.0', tree: 'def456' }, { v: '1.0', tree: '' }), false, 'an unstamped build compares the version only');
  assert.equal(staleFrom({ v: '1.0' }, me), false, 'no tree in the file: the version only');
  for (const bad of [null, undefined, 'x', [], {}, { v: 7 }, { v: 'new' }]) assert.equal(staleFrom(bad, me), false, JSON.stringify(bad));
  assert.equal(STALE_EVERY_MS, 600000);
});

test('the draft words keep the house voice and spoil nothing', () => {
  assert.equal(NOTES_COPY.fullOnly, 'Full version');
  const words = [...Object.values(NOTES_COPY), ...CHANGELOG.flatMap((e) => e.lines.map((l) => noteLine(l).t))];
  for (const line of words) {
    assert.doesNotMatch(line, new RegExp('[!' + String.fromCharCode(0x2013, 0x2014) + ']'), line);
    assert.doesNotMatch(line, /llama|expo|ending/i, line);
  }
});
