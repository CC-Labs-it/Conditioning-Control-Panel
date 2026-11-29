// Round seven (the owner after round six on his iPhone): Scrolling Thoughts gets a slim row of its own on the phone
// cockpit, and a stacking power-up shows how many the player owns on its strip tile.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { layoutFor, fitWhole, TICKER_ROW_H, TICKER_ROW_GAP } from '../ui/cockpit-rules.js';
import { upCount } from '../ui/phone-ups.js';
import { BY_ID } from '../data/items.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');

test('Scrolling Thoughts has its own row once owned, and the props stay whole under it in late run R', () => {
  assert.equal(TICKER_ROW_H, 20);
  const css = src('../ui/cockpit.js');
  assert.match(css, /html body\.phone-cockpit #l-ticker:not\(\.on\) \{ position: absolute !important; height: 0 !important;/, 'hidden only until it is owned');
  assert.match(css, /#stage > #l-ticker\.on \{ visibility: visible !important; position: absolute !important; top: var\(--ps-ctl-h, 56px\) !important;/);
  assert.match(css, /#stage:has\(> #l-ticker\.on\) \{ padding-top: calc\(var\(--ps-ctl-h, 52px\) \+ \$\{TICKER_ROW_H \+ TICKER_ROW_GAP\}px\) !important; \}/);
  // run R's counter block ends at y 154 without the row; the row pushes it by its height and gap
  for (const hud of [154 + TICKER_ROW_H + TICKER_ROW_GAP, TICKER_ROW_H + TICKER_ROW_GAP + 121]) {
    const r = layoutFor({ W: 428, H: 781, hud }).rects;
    const radio = fitWhole(r.L1, 110, 110 / 0.82, { minW: 110 }), race = fitWhole(r.R1, 110, 110 / 1.18, { minW: 110 });
    assert.ok(r.L1.h >= 134 && radio.w >= 110, `radio whole at hud ${hud}: L1 ${r.L1.h} tall, drawn ${radio.w} wide`);
    assert.ok(r.R1.h >= 93 && race.w >= 110, `race whole at hud ${hud}`);
  }
});

test('a stacking power-up shows x2 and up on its strip tile; a single copy or a plain item shows nothing', () => {
  const stray = BY_ID.stray;
  assert.ok(stray.grow, 'the Bouncing Button grows');
  assert.equal(upCount(stray, { owned: { stray: 1 } }), null, 'one owned: the shop\'s own + is enough');
  assert.deepEqual(upCount(stray, { owned: { stray: 3 } }), { text: 'x3', label: 'You have 3' });
  assert.equal(upCount(BY_ID.rounded, { owned: { rounded: 1 } }), null);
  assert.equal(upCount(undefined, { owned: {} }), null);
  const ups = src('../ui/phone-ups.js');
  assert.match(ups, /#ck-ups > \.row \.rep-badge\.ck-count \{ right: auto; left: -10px; bottom: -5px;/, 'at the foot of the icon, left of the shop\'s +');
  assert.match(ups, /paintCount\(c\.el, p\.ghost \? null : count\(p\.key\)\)/, 'a Next up ghost shows no count');
  assert.match(src('../ui/app.js'), /count: \(key\) => upCount\(BY_ID\[key\], engine\.run\)/);
});
