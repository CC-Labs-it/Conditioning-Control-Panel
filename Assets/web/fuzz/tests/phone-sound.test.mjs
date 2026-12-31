/* The phone's sound controls (owner 2026-11-29 on his iPhone: "Keeping pressed on the bottom tags should open the volume
 * for that feat, like in the desktop version, also the mute button should have the v button next that opens the drop
 * down scrollable audio manager we got"). */
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createPillHold, HOLD_OPEN_MS, HOLD_OPEN_SLOP } from '../ui/dock-volume.js';
import { TIP_COPY } from '../data/content/tips.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8').split('\r\n').join('\n');
/** A hold with a hand-driven clock. */
function rig(sound = () => true) {
  let t = null;
  const opened = [];
  const hold = createPillHold({ open: (id) => { if (!sound(id)) return false; opened.push(id); return true; }, setTimer: (fn) => (t = fn, 1), clearTimer: () => { t = null; } });
  return { hold, opened, fire: () => { const f = t; t = null; f?.(); } };
}

test('the hold rule: half a second still opens the volume, a tap stays a tap, a swipe stays a scroll', () => {
  assert.equal(HOLD_OPEN_MS, 500);
  assert.ok(HOLD_OPEN_SLOP >= 8 && HOLD_OPEN_SLOP <= 14);
  /* a tap: lifted before the hold */
  let r = rig();
  r.hold.down('a_hum', 100, 700);
  assert.equal(r.hold.up(), 'tap');
  r.fire();
  assert.deepEqual(r.opened, [], 'nothing opens after a tap');
  assert.equal(r.hold.takeClick('a_hum'), false, 'the tap does what it does today');
  /* a hold: opens at the mark, the lift leaves it open, its release click is swallowed once */
  r = rig();
  r.hold.down('a_hum', 100, 700);
  r.hold.move(104, 703);
  r.fire();
  assert.deepEqual(r.opened, ['a_hum']);
  assert.equal(r.hold.up(), 'held');
  assert.equal(r.hold.takeClick('a_hum'), true);
  assert.equal(r.hold.takeClick('a_hum'), false, 'only once');
  /* a browser that cancels the pointer on a long press still counts the hold */
  r = rig();
  r.hold.down('a_hum', 0, 0); r.fire();
  assert.equal(r.hold.up(true), 'held');
  assert.equal(r.hold.takeClick('a_hum'), true);
  /* a swipe along the strip: past the slop the press is gone */
  r = rig();
  r.hold.down('a_hum', 100, 700);
  r.hold.move(100 + HOLD_OPEN_SLOP + 2, 700);
  r.fire();
  assert.deepEqual(r.opened, []);
  assert.equal(r.hold.up(), null);
  /* a pill with no sound gets nothing, and its click goes through */
  r = rig(() => false);
  r.hold.down('e_flash', 0, 0); r.fire();
  assert.equal(r.hold.up(), 'tap');
  assert.equal(r.hold.takeClick('e_flash'), false);
});

test('the hold lives on the strip pills only, touch only, and reuses the desktop card', () => {
  const dv = src('../ui/dock-volume.js'), app = src('../ui/app.js');
  assert.match(app, /bindDockVolume\(\{ doc, strip: \$\('dock-strip'\), mixer: audio\.mixer, [^}]*pills: \(\) => \$\('ck-pills'\) \}\)/);
  assert.match(dv, /if \(ev\.pointerType !== 'touch'\) return;/);
  assert.match(dv, /const pillOf = \(t\) => \{ const p = pills\(\), c = chipFrom\(t\); return p && c && p\.contains\(c\)/, 'a pill in #ck-pills, never a round toy tag');
  assert.match(dv, /if \(!sourcesFor\(id\)\.length\) return false;/, 'no sound, nothing');
  assert.match(dv, /hover\.close\(\); showCard\(id\);/, 'the desktop card itself');
  assert.match(dv, /html\[data-phone-cockpit\] #dock-vol \.dv-slider \{ min-height: 44px; \}/, 'a slider for a thumb');
  assert.doesNotMatch(src('../ui/dock.js'), /createPillHold|HOLD_OPEN_MS/, 'the drag code is untouched');
});

test('the arrow is back beside mute on the cockpit, opening the desktop mixer inside the screen', () => {
  const shell = src('../ui/phone-shell.js');
  assert.match(shell, /html\[data-phone-shell\]:not\(\[data-phone-cockpit\]\) #audio-toggle \{ display: none !important; \}/);
  assert.doesNotMatch(shell, /html\[data-phone-shell\] #audio-toggle \{ display: none/);
  assert.match(shell, /html\[data-phone-cockpit\] #audio-controls > #audio-toggle \{ display: grid !important; min-width: 44px; \}/);
  assert.match(shell, /html\[data-phone-cockpit\] #audio-controls > \.audio-mixer \{ position: fixed;[^}]*left: 10px; right: 10px;[^}]*overflow-y: auto; overscroll-behavior: contain; touch-action: pan-y; \}/);
});

test('the Sound tip is the original text on the phone too', () => {
  assert.equal(TIP_COPY.sound, 'Tap to mute. The arrow sets each sound.');
  assert.equal(TIP_COPY.soundPhone, undefined);
  assert.doesNotMatch(src('../ui/tips.js'), /soundPhone/);
  assert.match(src('../ui/tips.js'), /setRich\(note, id === 'move' && touch\(\) \? TIP_COPY\.moveTouch : TIP_COPY\[id\]\);/);
});
