/* ============================================================================
 * shell/smoke/host-pill-check.mjs - THE PHONE APP'S LEAVE PILL (ccp-bugs #1956).
 *
 *   node shell/smoke/host-pill-check.mjs      (from Resources/web/arcademy; 0 on pass)
 *
 * The report: "The Sorting room has an extra Leave button on top of the Next
 * button, so it's impossible to get to the task and complete the room." The
 * extra Leave is CCP-Mobile's own close pill (ArcademyHost.tsx: absolute, right
 * 10, bottom 10, 62x44), drawn over the WebView where no rect of ours can see
 * it. A sweep at 390x844, 360x740, 844x390 and 740x360 found it over four
 * controls (Sort door Next, Daily Trigger backspace, Lost & Found peek, campus
 * postbox, a landscape room's last class mode), and EMI's body standing on the Sort door's Back button and five
 * Daily Trigger keys, and her dock on the postbox. This holds the fix to:
 *
 *   1. core/device.js paints `html.arc-hostpill` for the phone app only
 *      (platform.host 'android' / 'ios') and answers the pill's rect;
 *   2. every lifted rule in styles.css finishes above (or left of) the pill;
 *   3. EMI's dock stands above the postbox on a phone, with or without a pill;
 *   4. shell/emikeepoff.js hands EMI the visible controls of a screen plus the
 *      pill, and the shell arms it; the widget never re-places her mid-move.
 *
 * Stylesheets and the shell are read as TEXT (exit-sign-check.mjs's shape); the
 * two small modules are driven for real against a DOM double. It is a floor,
 * not a substitute for a shot at phone size with the pill drawn in.
 * ==========================================================================*/

import { readFileSync } from 'node:fs';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { dirname, join } from 'node:path';

const HERE = dirname(fileURLToPath(import.meta.url));
const ROOT = join(HERE, '..', '..');

let fails = 0;
const ok = (cond, what) => { if (!cond) { console.error('FAIL ' + what); fails++; } else console.log('  ok  ' + what); };
const ge = (got, want, what) => ok(got >= want, what + ' (got ' + got + ', want >= ' + want + ')');

/* ccp-mobile src/arcademy/ArcademyHost.tsx styles.leave */
const PILL = { right: 10, bottom: 10, w: 62, h: 44 };
const GAP = 4;

/* ------------------------------------------------------------- the DOM --- */
function classList() {
  const set = new Set();
  return { add: (c) => set.add(c), remove: (c) => set.delete(c), contains: (c) => set.has(c) };
}
const html = { classList: classList() };
globalThis.window = { innerWidth: 390, innerHeight: 844, location: { search: '' }, getComputedStyle: (n) => n.__style || {} };
globalThis.document = { documentElement: html };

const load = async (rel) => {
  try { return await import(pathToFileURL(join(ROOT, rel)).href); }
  catch (e) { ok(false, rel + ' imports (' + ((e && e.message) || e) + ')'); return {}; }
};

/* ============================== 1. THE SWITCH AND THE RECT ============== */
const device = await load('core/device.js');
ok(typeof device.installHostPill === 'function' && typeof device.hostPillRect === 'function',
  'core/device.js has installHostPill and hostPillRect');
if (typeof device.installHostPill === 'function') {
  for (const host of ['android', 'ios']) {
    ok(device.installHostPill({ host }) === true && html.classList.contains('arc-hostpill'), host + ': html.arc-hostpill painted');
  }
  const r = device.hostPillRect();
  ok(!!r && r.left === 390 - PILL.right - PILL.w && r.top === 844 - PILL.bottom - PILL.h
    && r.right === 390 - PILL.right && r.bottom === 844 - PILL.bottom, 'the pill rect is the host\'s, at 390x844');
  for (const platform of [{ host: 'desktop' }, { host: 'web' }, {}, undefined]) {
    device.installHostPill(platform);
    ok(!html.classList.contains('arc-hostpill'), JSON.stringify(platform || null) + ': no pill, no class');
  }
  ok(device.hostPillRect() === null, 'no class, no rect');
  ok(device.HOST_PILL && device.HOST_PILL.right === PILL.right && device.HOST_PILL.bottom === PILL.bottom
    && device.HOST_PILL.w === PILL.w && device.HOST_PILL.h === PILL.h, 'HOST_PILL matches ArcademyHost.tsx');
}

/* ============================== 2. WHAT SAT UNDER IT ===================== */
const css = readFileSync(join(ROOT, 'styles.css'), 'utf8');
const body = (selector) => {
  const i = css.indexOf(selector + ' {');
  return i < 0 ? null : css.slice(i + selector.length + 2, css.indexOf('}', i));
};
const px = (b, prop) => {
  if (!b) return NaN;
  const m = b.match(new RegExp('(?:^|[;\\s])' + prop + ':\\s*(-?[\\d.]+)px'));
  return m ? Number(m[1]) : NaN;
};
const clear = px(body('html.arc-hostpill'), '--arc-pill-clear');
ge(clear, PILL.bottom + PILL.h + GAP, 'the clearance is the pill and a gap');
const usesClear = (sel, prop) => {
  const b = body(sel);
  ok(!!b && new RegExp(prop + ':\\s*var\\(--arc-pill-clear\\)').test(b), sel + ' lifts by the clearance');
};
usesClear('html.arc-hostpill .g-sort-door .g-sort-foot', 'padding-bottom');          // the report
usesClear('html.arc-hostpill .g-lf-view .g-lf-thumbpeek', 'bottom');
usesClear('  html.arc-hostpill .campus-topright .arc-mailchip', 'bottom');
/* A room's apron in landscape is a fixed row as tall as the pill: it steps in. */
const reach = px(body('html.arc-hostpill'), '--arc-pill-reach');
ge(reach, PILL.right + PILL.w + GAP, 'the reach is the pill and a gap');
ok(/padding-right:\s*var\(--arc-pill-reach\)/.test(body('html.arc-hostpill[data-arc-orient="landscape"] .arm-bar') || ''), 'a landscape room apron ends left of the pill');
/* The Daily Trigger's bottom row steps left: the desk pads 12px, the row stops
 * `padding-right` short of that, and the pill reaches 72px in. */
const dtRow = body('html.arc-hostpill .g-dt-krow:last-child');
ge(12 + px(dtRow, 'padding-right'), PILL.right + PILL.w + GAP, 'the Daily Trigger bottom row ends left of the pill');
ok(/min-width:\s*0/.test(body('html.arc-hostpill .g-dt-krow:last-child .g-dt-key') || ''), 'its keys may share the row');

/* ============================== 3. EMI'S DOCK AND THE POSTBOX =========== */
/* shell/mail.css: the phone postbox is 44px at bottom 14 under this query. */
const MAIL_BOTTOM = 14, MAIL_H = 44;
const q = css.indexOf('@media (max-width: 760px), (max-height: 600px) {\r\n  html.arc-hostpill');
ok(q >= 0, 'the dock and postbox rules ride the postbox\'s own breakpoint');
const dock = px(body('  html .arc-emi .emi-dock'), 'bottom');
ge(dock, MAIL_BOTTOM + MAIL_H + GAP, 'a phone dock stands above the postbox');
const dockPill = (body('  html.arc-hostpill .arc-emi .emi-dock') || '').match(/calc\(var\(--arc-pill-clear\)\s*\+\s*(\d+)px\)/);
ge(dockPill ? Number(dockPill[1]) : NaN, MAIL_H + GAP, 'under the pill, the dock stands above the lifted postbox');

/* ============================== 4. EMI KEEPS OFF THE SCREEN ============== */
const keep = await load('shell/emikeepoff.js');
ok(typeof keep.screenControlRects === 'function', 'shell/emikeepoff.js measures a screen');
if (typeof keep.screenControlRects === 'function') {
  const node = (rect, extra) => Object.assign({ getBoundingClientRect: () => rect, closest: () => null }, extra || {});
  const back = node({ left: 228, top: 751, right: 292, bottom: 779, width: 64, height: 28 });
  const next = node({ left: 302, top: 751, right: 368, bottom: 779, width: 66, height: 28 });
  const gone = node({ left: 0, top: 0, right: 0, bottom: 0, width: 0, height: 0 });
  const hid = node({ left: 10, top: 10, right: 50, bottom: 50, width: 40, height: 40 }, { hidden: true });
  const none = node({ left: 10, top: 10, right: 50, bottom: 50, width: 40, height: 40 }, { __style: { display: 'none' } });
  const hers = node({ left: 340, top: 700, right: 368, bottom: 728, width: 28, height: 28 }, { closest: (s) => (s === '.arc-emi' ? {} : null) });
  let asked = '';
  const screen = { querySelectorAll: (s) => { asked = s; return [back, next, gone, hid, none, hers]; } };
  const pill = { left: 318, top: 790, right: 380, bottom: 834, width: 62, height: 44 };
  const got = keep.screenControlRects([screen, null], { extra: pill, win: globalThis.window });
  ok(/button/.test(asked) && /\[role="button"\]/.test(asked), 'it asks for buttons and button-roles');
  ok(got.length === 3 && got[0].left === 228 && got[1].left === 302 && got[2].left === 318, 'Back and Next are boxes, and the pill is appended');
  ok(!got.some((r) => r.width === 0 || r.left === 10 || r.left === 340), 'zero-size, hidden, display:none and her own dock are not');
}
const shell = readFileSync(join(ROOT, 'shell', 'shell.js'), 'utf8');
ok(/installHostPill\(src\.platform\)/.test(shell), 'the shell paints the pill class from init.platform');
ok(/emi\.keepClear\(on \? emiKeepOffRects : null\)/.test(shell), 'the shell hands EMI the screen-aware getter');
ok(/screenControlRects\(\[dom && dom\.screen, dom && dom\.topbar\], \{ extra: pill \}\)/.test(shell), 'off the campus, on a phone, she keeps off the screen\'s controls and the pill');
ok(/if \(!onPhone\(\)\) return pill \? \[pill\] : \[\];/.test(shell), 'desktop off the campus: nothing (the pill only where there is one)');
ok(/keepEmiOffTheDoors\(false\);\r?\n\s*rearmEmiKeepOff\(\);/.test(shell), 'every screen change re-arms her after the new screen is up');
const widget = readFileSync(join(ROOT, 'emi', 'widget.js'), 'utf8');
ok(/keepRectsFn = typeof getRects === 'function' \? getRects : null;[\s\S]{0,400}if \(trip \|\| cameo \|\| dragging \|\| pressing\) return;/.test(widget),
  'a re-arm never re-places her mid-visit, mid-trip or in the player\'s hand');

console.log(fails ? '\n' + fails + ' FAILED' : '\nall green');
process.exit(fails ? 1 : 0);
