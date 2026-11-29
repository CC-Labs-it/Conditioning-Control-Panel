// Round nine (the owner on his iPhone): the Swipe Feed never enlarges, the slot's pictures and the floating phrases draw
// over the objects.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { canEnlarge, freeCap, freeOnLoad, capY, layoutFor } from '../ui/cockpit-rules.js';
import { FEED_PHONE, FEED_PHONE_RATIO } from '../ui/unlocks/routes/scroll.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');

test('the Swipe Feed on the cockpit: an alive prop that never enlarges', () => {
  assert.deepEqual({ ...FEED_PHONE }, { kind: 'alive', role: 'feed', aspect: 0.769, minW: 90, enlarge: false });
  assert.equal(FEED_PHONE_RATIO, 1.3);
  assert.equal(canEnlarge(FEED_PHONE), false);
  assert.equal(canEnlarge({ kind: 'passive' }), true);
  assert.equal(canEnlarge(undefined), true);
  const sc = src('../ui/unlocks/routes/scroll.js');
  assert.match(sc, /function open\(\) \{\s+if \(onCockpit\) return;/, 'its own full screen stays shut on the cockpit');
  assert.match(sc, /if \(!railsRoom\(ctx\) && !f\.fullscreen && !onCockpit\) open\(\);/, 'a tap never opens it');
  assert.match(sc, /\.\.\.\(onCockpit \? \{ phone: FEED_PHONE \} : \{\}\)/);
});

test('the cockpit never makes a thing that cannot enlarge big, by any route', () => {
  const ck = src('../ui/cockpit.js');
  assert.match(ck, /if \(s\.ckBig\) return true;\s+if \(!canEnlarge\(s\.phone\)\) return false;/, 'bigIt refuses');
  assert.match(ck, /if \(rel\.to === 'big' && !canEnlarge\(s\.phone\)\) rel = \{ to: 'free', w: Math\.round\(p\.bigW\) \};/, 'a pinch out lands at the cap');
  assert.match(ck, /const bigW = !canEnlarge\(s\.phone\) \? Math\.max\(restW \* 1\.05, capOf\(s\)\)/, 'the rubber band tops out at the cap');
  // round fifteen (owner: "have them be able to put the images where they want"): the band is gone for every object,
  // the feed's included; the feed keeps its size cap, its refusal to go big and its reset
  assert.doesNotMatch(ck, /cy = capY\(/, 'nothing moves a middle size into a band any more');
  assert.match(ck, /const capBand = \(\) => \(\{ top: lay\.rects\.ban2\.y, bottom: lay\.rects\.main\.y - 8 \}\);/);
});

test('the cap keeps the feed off the counter, the power-up strip and the main button', () => {
  const lay = layoutFor();
  const top = lay.rects.ban2.y, bottom = lay.rects.main.y - 8;
  const cap = freeCap({ natW: 100, natH: 130, W: 428, top, bottom });
  assert.equal(cap, Math.floor(((bottom - top) * 100) / 130));
  assert.ok(cap * 1.3 <= bottom - top, 'whole between the strip and the main button');
  assert.ok(top >= lay.rects.ups.y + lay.rects.ups.h, 'under the power-up strip');
  assert.equal(freeCap({ natW: 300, natH: 100, W: 428, top, bottom }), 404, 'a wide thing stops 12 px from each edge');
  assert.equal(capY(100, 200, top, bottom), top);
  assert.equal(capY(400, 200, top, bottom), bottom - 200);
  assert.equal(capY(250, 100, top, bottom), 250);
});

test('a save stuck at a size past the cap comes back at rest on load', () => {
  // the owner's run: a free width as wide as the screen (an older build let it reach 420 px)
  assert.equal(freeOnLoad(420, 207), 0);
  assert.equal(freeOnLoad(207, 207), 207);
  assert.equal(freeOnLoad(150, 207), 150);
  assert.equal(freeOnLoad(0, 207), 0);
  const ck = src('../ui/cockpit.js');
  // round fifteen: back to round nine's rule, the feed only (an object that can enlarge has no cap)
  assert.match(ck, /const cap = canEnlarge\(s\.phone\) \? Infinity : capOf\(s, natW, natH\);/);
  assert.match(ck, /if \(!freeOnLoad\(s\.ck\.freeW \* lay\.sx, cap\)\) \{ s\.ck\.freeW = 0; const \{ free, \.\.\.rest \} = s\.ck\.pos \|\| \{\}; s\.ck\.pos = rest; dock\?\.save\?\.\(s\); paint\(s\); return; \}/);
});

test('layers on the cockpit: prints over an opened toy, phrases over the objects', () => {
  const ck = src('../ui/cockpit.js'), css = src('../styles.css');
  const z = (re, s = ck) => Number(s.match(re)[1]);
  // round thirteen (owner: "Only phrases on top"): the layer is no stacking context on the cockpit; a phrase in it takes
  // the round nine height, anything that answers a tap the layer's old one
  assert.match(ck, /html\[data-phone-cockpit\] #l-floaters \{ z-index: auto; \}/);
  const fx = z(/html\[data-phone-cockpit\] #l-fx \{ z-index: (\d+); \}/), floaters = z(/html\[data-phone-cockpit\] #l-floaters > \* \{ z-index: (\d+) !important; \}/);
  const tap = z(/#l-floaters > \[data-ck-tier="tap"\] \{ z-index: (\d+) !important; \}/), tapUp = z(/#l-floaters > \[data-ck-tier="tapUp"\] \{ z-index: (\d+) !important; \}/);
  const oldFloaters = z(/#l-floaters \{ z-index: (\d+); \}/, css), screens = z(/#l-screens \{ z-index: (\d+); \}/, css);
  assert.equal(tap, oldFloaters, 'a tappable floater goes back to the height it had before round nine');
  const sideOpen = z(/html\[data-ck-open\] #l-side \{ z-index: (\d+); \}/), over = z(/html\[data-phone-cockpit\] #l-over \{ z-index: (\d+); \}/);
  const side = z(/#l-side \{ position: absolute; inset: 0; z-index: (\d+);/, css), toast = z(/#l-toast \{[^}]*z-index: (\d+);/, css);
  assert.ok(tapUp > tap && tapUp < side && tap > screens, `taps ${tap}/${tapUp} under the objects ${side}, over the screens ${screens}`);
  const stage = z(/html\[data-phone-shell\] #stage \{ z-index: (\d+); \}/, src('../ui/phone-shell.js'));
  assert.ok(fx > sideOpen && fx <= toast, `prints ${fx} over an opened toy ${sideOpen}, not over the toasts ${toast}`);
  assert.ok(floaters > side && floaters < stage && floaters < over && floaters < sideOpen, `phrases ${floaters} over the objects ${side}, under the stage, the pop-ups and an opened toy`);
  assert.match(src('../ui/unlocks/arcade/slot-effects.js'), /ctx\.layer\('fx'\)/, 'the slot prints draw in #l-fx');
});

test('the red count shows only while a card stands in the slot', async () => {
  const { pileCountShown } = await import('../ui/cockpit-rules.js');
  assert.equal(pileCountShown(2, 'card'), true);
  assert.equal(pileCountShown(2, 'pass'), false, 'never over a passive item: it read as a level-up notice');
  assert.equal(pileCountShown(2, null), false, 'never over an empty slot');
  assert.equal(pileCountShown(0, 'card'), false);
});
