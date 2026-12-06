// Round six (the owner's first play from zero on his iPhone): the Shop is the customisation shop only and exists only
// when something is in it, tips point at their real targets and are no longer moved by the pile, the pile's count and
// paper peek stand for cards only, and the solo stage's "New:" sticker sits above the main button.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { customShopOpen, customShopDot, pileCounts, PHONE_TIP_TARGETS, PHONE_TIP_AVOID } from '../ui/cockpit-rules.js';
import { ALL_TIP_IDS } from '../ui/tips-schedule.js';
import { PILE_SOURCES } from '../ui/pile.js';
import { TIP_COPY } from '../data/content/tips.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');

test('the Shop button exists only when the looks row holds something, and its dot follows the game\'s own marks', () => {
  assert.equal(customShopOpen([]), false, 'a new game: nothing to buy there, no Shop button');
  assert.equal(customShopOpen([{ hidden: true }]), false, 'a hidden door (the Cursor Shop before the cursor) is nothing');
  assert.equal(customShopOpen([{ hidden: true }, { hidden: false }]), true);
  assert.equal(customShopDot([{ hidden: false }]), false);
  assert.equal(customShopDot([{ hidden: false, ready: true }]), true, 'newly affordable');
  assert.equal(customShopDot([{ hidden: false, fresh: true }]), true, 'a part that just opened');
  assert.equal(customShopDot([{ hidden: true, ready: true }]), false, 'a hidden door never lights the dot');
});

test('the Shop sheet lists the customisation shop and never the power-ups; the button is drawn only when it exists', () => {
  const shell = src('../ui/phone-shell.js');
  assert.match(shell, /html\[data-phone-cockpit\]\[data-phone-shell\]\[data-phone-sheet=shop\] #shop, html\[data-phone-cockpit\]\[data-phone-shell\]\[data-phone-sheet=shop\] #shop \* \{ visibility: hidden !important; pointer-events: none !important; \}/);
  assert.match(shell, /const into = el\.id === 'fz-tools' && cockpit\(\) \? looks : foot;/, 'the looks row is the sheet\'s main content');
  assert.match(shell, /#phone-sheet \.ps-looks #fz-tools > \* \{ min-height: 44px; min-width: 44px;/);
  assert.match(shell, /shopState\(\) \{/);
  const cockpit = src('../ui/cockpit.js');
  assert.match(cockpit, /#ck-shop\[hidden\] \{ display: none; \}/);
  assert.match(cockpit, /shopBtn\.hidden = !st\.exists;/);
  assert.doesNotMatch(cockpit.slice(cockpit.indexOf('function paintShopBtn'), cockpit.indexOf('function placeBanners')), /toggleShop|setOpen/, 'it never opens the sheet by itself');
});

test('every tip has a phone target (or none), and a note avoids the controls row, the strip, the button zone and the bottom strip', () => {
  for (const id of ALL_TIP_IDS) assert.ok(id in PHONE_TIP_TARGETS, id);
  assert.deepEqual(Object.keys(PHONE_TIP_TARGETS).filter((id) => PHONE_TIP_TARGETS[id] === null).sort(), ['keep', 'map', 'move', 'resize']);
  assert.equal(PHONE_TIP_TARGETS.sound, '#audio-mute', 'the Sound button in the controls row');
  assert.deepEqual([...PHONE_TIP_AVOID], ['#game-controls', '#counter', '#l-meters', '#ck-ups', '#btn-zone', '#ck-strip']);
  const tips = src('../ui/tips.js');
  assert.match(tips, /const phoneAvoid = cockpitOn\(\) \? PHONE_TIP_AVOID\.map/);
  assert.match(tips, /\(cockpitOn\(\) && PHONE_TIP_TARGETS\[id\] === null\)/);
  assert.equal(TIP_COPY.soundPhone, undefined, 'the mixer arrow is back on the phone (2026-11-29): one Sound tip everywhere');
  // the pile moved and shrank the whole-screen tip layer: on the cockpit tips stay out of it
  assert.ok(PILE_SOURCES.some((s) => s.sel === '#tc-tips > *'));
  assert.match(src('../ui/app.js'), /skip: \['#l-banner > \*', '#tc-tips > \*'\], hold:/);
});

test('the pile counts cards only: a toast, a buy line or a tip waiting its turn never makes the red count or the peek', () => {
  assert.equal(pileCounts('card'), true);
  assert.equal(pileCounts('pass'), false);
  const pile = src('../ui/pile.js');
  assert.match(pile, /const n = pile\.waiting\(\(it\) => pileCounts\(it\.kind\) && ready\(it\)\);/);
  assert.match(pile, /k1\.hidden = n < 2; k2\.hidden = n < 1;/, 'the peek follows the same count');
});

test('the solo stage sticker sits above the main button on the phone cockpit', () => {
  assert.match(src('../ui/stage.js'), /r \? \(above \? r\.top - h - 10 : r\.top - h \* 0\.6\) : 72/);
});

test('on the cockpit the pile draws no paper peek, and a door in the Shop sheet says its name', () => {
  assert.match(src('../ui/cockpit.js'), /html\[data-phone-cockpit\] #ps-pile \.pk \{ display: none !important; \}/);
  const shell = src('../ui/phone-shell.js');
  assert.match(shell, /n\.className = 'ps-door-name'; n\.textContent = d\.title/);
  assert.match(shell, /for \(const n of looks\.querySelectorAll\('\.ps-door-name'\)\) n\.remove\(\);/, 'taken off when the row goes home');
});
