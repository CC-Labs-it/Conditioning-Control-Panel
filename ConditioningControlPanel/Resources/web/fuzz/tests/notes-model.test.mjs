/* The changelog notepad's rules (ui/notes-model.js, owner 2026-12-01, T&C 1.0): the version compare, what is unread, who
 * gets the returning player's card, the card's length, the footer line and the website's stale-tab check. */
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { cmpVersion, cleanVersion, unread, wantCard, cardEntries, footerLine, staleFrom, STALE_EVERY_MS } from '../ui/notes-model.js';
import { GAME_VERSION, CHANGELOG, CHANGELOG_DRAFT, NOTES_COPY } from '../data/content/changelog.js';

const LIST = [
  { v: '1.2', date: '2027-02-01', lines: ['c1', 'c2', 'c3'] },
  { v: '1.1', date: '2027-01-01', lines: ['b1', 'b2', 'b3'] },
  { v: '1.0', date: '2026-12-01', lines: ['a1', 'a2'] },
];

test('one number: the game is 1.0 and the list is newest first with the current version on top', () => {
  assert.equal(GAME_VERSION, '1.0');
  assert.equal(CHANGELOG[0].v, GAME_VERSION);
  for (let i = 1; i < CHANGELOG.length; i++) assert.ok(cmpVersion(CHANGELOG[i - 1].v, CHANGELOG[i].v) > 0, 'newest first');
  for (const e of CHANGELOG) {
    assert.ok(cleanVersion(e.v), e.v);
    assert.ok(Array.isArray(e.lines) && e.lines.length > 0, e.v);
  }
  assert.equal(typeof CHANGELOG_DRAFT, 'boolean');
  if (CHANGELOG_DRAFT) assert.ok(CHANGELOG[0].lines.every((l) => /DRAFT/.test(l)), 'placeholders say they are drafts');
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
  assert.deepEqual(unread(null, CHANGELOG).map((e) => e.v), [GAME_VERSION], 'a save from before the notepad has the 1.0 notes to read');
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
  assert.deepEqual(cardEntries(LIST, 6).entries.map((e) => e.v), ['1.2', '1.1']);
  assert.equal(cardEntries(LIST, 6).more, true);
  assert.deepEqual(cardEntries(LIST, 8).entries.map((e) => e.v), ['1.2', '1.1', '1.0']);
  assert.equal(cardEntries(LIST, 8).more, false);
  const cut = cardEntries(LIST, 2);
  assert.deepEqual(cut.entries.map((e) => [e.v, e.lines]), [['1.2', ['c1', 'c2']]]);
  assert.equal(cut.more, true);
  assert.deepEqual(cardEntries([], 6), { entries: [], more: false });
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
  const words = [...Object.values(NOTES_COPY), ...CHANGELOG.flatMap((e) => e.lines)];
  for (const line of words) {
    assert.doesNotMatch(line, new RegExp('[!' + String.fromCharCode(0x2013, 0x2014) + ']'), line);
    assert.doesNotMatch(line, /llama|expo|ending/i, line);
  }
});
