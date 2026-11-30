// Lane T of the T&C phone beta layout fix round (2026-12-01, handoff-1130/tc-playtest/FIX-BRIEF.md): touch and chrome.
// Pins what can be held without a browser: the strip's order (newest on the left, the player's order kept per run,
// nothing moving while a finger is near), the long press steps of the rearrange mode, the phone-only switches in the
// cockpit's CSS, the fixed X, the top row's fold, the radio's 44 px pads and the fixed-size credits.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { stripOrder, mergeOrder, savedOrderFor, stripCalm, dropIndex, holdStep, ARRANGE_HOLD_MS, ARRANGE_LONG_MS, NEAR_PX, NEAR_HOLD_MS, STRIP_ORDER_KEY } from '../ui/cockpit-strip.js';
import { COCKPIT_CSS, FOLD_IDS, XFIX } from '../ui/cockpit.js';
import { HOLD_OPEN_MS } from '../ui/dock-volume.js';

const src = (rel) => readFileSync(new URL(rel, import.meta.url), 'utf8');

test('a new tile enters the strip on the left, the most recent first', () => {
  assert.deepEqual(stripOrder(['a']), ['a']);
  assert.deepEqual(stripOrder(['a', 'b', 'c']), ['c', 'b', 'a'], 'no saved order: newest left, so the oldest are the ones scrolled to');
  assert.deepEqual(stripOrder(['a', 'b', 'c', 'd'], ['c', 'b', 'a']), ['d', 'c', 'b', 'a'], 'a tile that arrives later still enters on the left');
  assert.deepEqual(stripOrder(['a', 'b', 'c', 'd', 'e'], ['c', 'b', 'a']), ['e', 'd', 'c', 'b', 'a'], 'two new ones, the newer first');
});

test('the player\'s order is kept and comes back on a reload, whatever order the tiles mount in', () => {
  const mine = ['b', 'radio', 'a', 'c'];   // the audio pill dragged into reach
  assert.deepEqual(stripOrder(['a', 'b', 'c', 'radio'], mine), mine);
  assert.deepEqual(stripOrder(['radio', 'c', 'b', 'a'], mine), mine, 'mount order does not matter once saved');
  assert.deepEqual(stripOrder(['a', 'radio'], mine), ['radio', 'a'], 'a load still under way shows the saved order of what is there');
  assert.deepEqual(stripOrder(['a', 'b', 'c', 'radio', 'new'], mine), ['new', ...mine]);
});

test('the saved order keeps tiles that are not on the strip yet in their place', () => {
  assert.deepEqual(mergeOrder(['radio', 'a'], ['b', 'radio', 'a', 'c']), ['b', 'radio', 'a', 'c']);
  assert.deepEqual(mergeOrder(['a', 'radio'], ['b', 'radio', 'a', 'c']), ['b', 'a', 'c', 'radio'], 'a swap of the two present keeps each absent one right after its old neighbour');
  assert.deepEqual(mergeOrder(['x'], null), ['x']);
  assert.deepEqual(mergeOrder(['x', 'x', 'y'], ['y']), ['x', 'y'], 'no doubles');
});

test('the order belongs to its run: a new run starts with none', () => {
  assert.equal(STRIP_ORDER_KEY, 'cockpit:strip');
  assert.deepEqual(savedOrderFor({ seed: 7, order: ['a', 'b'] }, 7), ['a', 'b']);
  assert.equal(savedOrderFor({ seed: 7, order: ['a'] }, 8), null, 'another run\'s order');
  assert.equal(savedOrderFor(null, 7), null);
  assert.equal(savedOrderFor({ seed: 7, order: 'a' }, 7), null);
  assert.deepEqual(savedOrderFor({ seed: 7, order: ['a', 3, null, 'b'] }, 7), ['a', 'b'], 'only keys');
  const app = src('../ui/app.js');
  assert.match(app, /stripStore: \{ read: \(\) => layouts\.get\(STRIP_ORDER_KEY\), write\(v\) \{ layouts\.set\(STRIP_ORDER_KEY, v\); engine\?\.save\(\); \}, seed: \(\) => engine\?\.run\?\.seed \?\? null \}/,
    'kept in the phone layouts with the run\'s seed, saved with the run');
});

test('the strip never changes order while a finger is on it or just above it', () => {
  const top = 700;
  assert.equal(stripCalm({ fingers: [{ x: 100, y: 720 }], stripTop: top, t: 5000 }), false, 'a finger on the strip');
  assert.equal(stripCalm({ fingers: [{ x: 100, y: top - NEAR_PX + 1 }], stripTop: top, t: 5000 }), false, 'a finger just above it');
  assert.equal(stripCalm({ fingers: [{ x: 100, y: 300 }], stripTop: top, t: 5000 }), true, 'a finger on the main button is far from it');
  assert.equal(stripCalm({ fingers: [], stripTop: top, lastNear: 4800, t: 5000 }), false, 'just lifted: it waits');
  assert.equal(stripCalm({ fingers: [], stripTop: top, lastNear: 5000 - NEAR_HOLD_MS, t: 5000 }), true);
  const ck = src('../ui/cockpit.js');
  assert.match(ck, /if \(!stripQuiet\(\)\) \{ stripDirty = true; return; \}/, 'a change waits');
  assert.match(ck, /if \(stripDirty\) sortStrip\(\);/, 'and is made on the tick after the finger leaves');
});

test('the long press: the volume card first where a tile has sound, then the rearrange mode', () => {
  assert.equal(ARRANGE_HOLD_MS, HOLD_OPEN_MS, 'the same hold as the volume card (owner 2026-11-29)');
  assert.ok(ARRANGE_LONG_MS > ARRANGE_HOLD_MS);
  assert.equal(holdStep({ held: 300 }), 'wait');
  assert.equal(holdStep({ held: ARRANGE_HOLD_MS }), 'arrange', 'no sound: the hold enters the mode');
  assert.equal(holdStep({ held: ARRANGE_HOLD_MS, sound: true }), 'volume', 'sound: its card, as before');
  assert.equal(holdStep({ held: ARRANGE_HOLD_MS + 10, sound: true, moved: true }), 'arrange', 'moving after the hold drags the tile');
  assert.equal(holdStep({ held: ARRANGE_LONG_MS, sound: true }), 'arrange', 'holding on enters it too');
  assert.equal(dropIndex([50, 150, 250], 10), 0);
  assert.equal(dropIndex([50, 150, 250], 160), 2);
  assert.equal(dropIndex([50, 150, 250], 400), 3);
  const ck = src('../ui/cockpit.js');
  assert.match(ck, /win\.navigator\?\.vibrate\?\.\(ARRANGE_BUZZ_MS\)/, 'the device buzzes where the browser has it');
  assert.match(COCKPIT_CSS, /html\[data-ck-arrange\] #ck-pills \.dk-chip \{ animation: ck-wiggle/, 'the tiles wiggle');
  assert.match(COCKPIT_CSS, /@media \(prefers-reduced-motion: reduce\) \{ html\[data-ck-arrange\] #ck-pills \.dk-chip \{ animation: none !important;/);
  assert.match(ck, /exitArrange\(\);   \/\/ lane T: a second finger ends the strip's rearrange mode/, 'a pinch ends it, so it never fights the two-finger guard');
});

test('call 1: no pull to refresh on the phone cockpit, and only there', () => {
  assert.ok(COCKPIT_CSS.includes('html[data-phone-cockpit], html[data-phone-cockpit] body { overscroll-behavior: none; }'));
  assert.doesNotMatch(src('../styles.css'), /overscroll-behavior: none/, 'the desktop page is unchanged');
});

test('call 6: the top row keeps the pen, sound and Wake Up; the rest fold into the chevron\'s dropdown', () => {
  assert.deepEqual([...FOLD_IDS], ['ck-tidy', 'dock-lock', 'sticker-top', 'guide-btn', 'ctl-panel-btn']);
  assert.ok(COCKPIT_CSS.includes('html[data-phone-cockpit] body.phone-cockpit #game-controls > :is(#ck-tidy, #dock-lock, #sticker-top, #guide-btn, #ctl-panel-btn) { display: none !important; }'));
  assert.match(COCKPIT_CSS, /#game-controls #wake \{ background: #fff !important; color: #14102b !important;/, 'Wake Up at full contrast');
  const ck = src('../ui/cockpit.js');
  assert.match(ck, /src\.click\(\);/, 'a stand-in presses the real button');
  assert.doesNotMatch(ck, /foldRow\.appendChild\(src\)|panel\.appendChild\(src\)/, 'the real buttons never move (other modules insert beside them)');
});

test('call 4: one X in one fixed corner for whatever toy is open', () => {
  assert.match(COCKPIT_CSS, /#ck-xfix \{ position: fixed; left: var\(--ck-x-left, auto\); top: var\(--ck-x-top, 0px\);/);
  assert.equal(XFIX.size + 10 >= 44, true, 'its tap area (the .ck-x pad) is 44 px');
  const ck = src('../ui/cockpit.js');
  assert.doesNotMatch(ck, /s\.root\.appendChild\(x\)/, 'no toy carries an X of its own that travels with it');
});

test('call 5: the radio\'s Play and Next are 44 px pads with a gap, never raised', () => {
  const lofi = src('../ui/unlocks/lofi-player.js');
  assert.match(lofi, /\.fm-pill \.fm-controls :is\(\.fm-toggle, ?\.fm-next, ?\.fm-prev\)\{z-index:1;width:44px;height:44px/, 'the buttons stand over the waveform inside their own row');
  assert.match(lofi, /\.fm-controls\{position:relative;gap:8px;flex-wrap:nowrap/, 'an 8 px gap between the two 44 px pads, on one row');
  assert.doesNotMatch(lofi.replace('{z-index:1;width:44px', ''), /z-?index|bringToFront|raise\(/, 'no topmost behaviour: nothing raises the radio over other cards');
});

test('call 7: the credit at a fixed size whatever the zoom, on the phone only', () => {
  assert.match(COCKPIT_CSS, /html\[data-phone-cockpit\] :is\(\.scr-credit, \.mde-credit, \.mini-slot-credit, \.tb-credit, \.et-credit, \.fz-credit\) \{ font-size: calc\(11px \* var\(--ck-inv, 1\) \* var\(--pfi, 1\)\) !important;/);
  assert.match(src('../ui/cockpit.js'), /setInv\(s\.body, f\.k\);/, 'the dock zoom tells its inverse');
  assert.match(COCKPIT_CSS, /\.fz-credit\) \{ font-size: [^}]*white-space: normal; max-width: calc\(100% - 4px\)/, 'a slot narrower than the credit breaks it over two lines instead of cutting it');
  assert.match(src('../ui/unlocks/routes/slides.js'), /creditEl\.classList\.add\('fz-credit'\)/);
  assert.match(src('../ui/unlocks/routes/scroll.js'), /credit\.classList\.add\('fz-credit'\)/);
});
