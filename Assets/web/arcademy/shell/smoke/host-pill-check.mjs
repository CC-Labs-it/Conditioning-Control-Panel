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
 *      pill, and the shell arms it; the widget never re-places her mid-move;
 *   5. round three: Daily Trigger COMMIT ROW above the keys on a short phone,
 *      the sideways room row without overlaps, EMI off the typed letters, and
 *      on a wall with no clear spot she takes the least-covered one (phone only).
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
const css = readFileSync(join(ROOT, 'styles.css'), 'utf8').replace(/\r\n/g, '\n');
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
  ok(!!b && new RegExp('(?:^|[;\\s])' + prop + ':\\s*var\\(--arc-pill-clear\\)').test(b), sel + ' lifts by the clearance');
};
/* With 40px of scroll left, footer padding alone put Next under Leave at
 * 360x740. The actual scroll box must end above the pill in both orientations. */
const setupCss = (await load('games/sort/setup-style.js')).SETUP_CSS || '';
ok(/\.g-sort-door\s*\{[^}]*position:\s*absolute;[^}]*overflow:\s*auto/.test(setupCss), 'the Sort door owns the scroll viewport');
usesClear('html.arc-hostpill .g-sort-door', 'bottom');
/* The boot door's knock line spans the width at 26px up: under Leave until lifted. */
usesClear('html.arc-hostpill .arc-boot-knock', 'bottom');
/* Lost & Found: the wall itself steps out of the pill's way (round 4), and Peek
   rides inside it - see section 6. */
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
const q = css.indexOf('@media (max-width: 760px), (max-height: 600px) {\n  html.arc-hostpill');
ok(q >= 0, 'the dock and postbox rules ride the postbox\'s own breakpoint');
const dock = px(body('  html.arc-mailcorner .arc-emi .emi-dock'), 'bottom');
ge(dock, MAIL_BOTTOM + MAIL_H + GAP, 'a phone dock stands above the postbox');
const dockPill = (body('  html.arc-mailcorner.arc-hostpill .arc-emi .emi-dock') || '').match(/calc\(var\(--arc-pill-clear\)\s*\+\s*(\d+)px\)/);
ge(dockPill ? Number(dockPill[1]) : NaN, MAIL_H + GAP, 'under the pill, the dock stands above the lifted postbox');
ok(!/html \.arc-emi \.emi-dock\s*\{/.test(css), 'the dock is only lifted over the postbox where the postbox is (html.arc-mailcorner), not on every small screen');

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
  const screen = { querySelectorAll: (s) => { if (s === keep.KEEP_OFF_REGION) return []; asked = s; return [back, next, gone, hid, none, hers]; } };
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


/* ============================== 5. ROUND THREE OF THE SWEEP ============== */
/* (a) Daily Trigger at 360x740: the slab's 46vh floor pushed COMMIT ROW 18px
   under the keyboard. On a phone up to 800px tall the slab hugs its board; the
   keys keep their 44px. */
const dtCss = (await load('games/daily-trigger/styles.js')).STYLE_TEXT || '';
const shortQ = dtCss.indexOf('@media (max-width:560px) and (max-height:800px),(pointer:coarse) and (max-height:800px){');
ok(shortQ >= 0 && /^[^}]*\.g-dt-slab\{min-height:0\}/.test(dtCss.slice(shortQ + 90)), 'a short phone\'s Daily Trigger slab drops its 46vh floor, so COMMIT ROW clears the keys');
ok(/\.g-dt-key\{[^}]*min-width:30px;height:44px/.test(dtCss), 'the phone keys stay 44px tall');
/* (b) the landscape room row: the Extra Credit rail keeps its wrapped width and
   never spills over the class plate; the slabs' labels give way instead. */
const rooms = readFileSync(join(ROOT, 'shell', 'rooms.css'), 'utf8').replace(/\r\n/g, '\n');
const LAND = 'html.arc-mobile[data-arc-orient="landscape"] ';
const rule = (sel) => { const i = rooms.indexOf(LAND + sel + ' {'); return i < 0 ? '' : rooms.slice(i, rooms.indexOf('}', i)); };
ok(/width:\s*min-content/.test(rule('.arm-lever')) && /max-width:\s*none/.test(rule('.arm-lever')) && /flex:\s*0 0 auto/.test(rule('.arm-lever')), 'the sideways rail is as wide as its rungs, so it cannot spill onto the plate');
ok(/flex:\s*1 0 auto/.test(rule('.arm-bar-right')), 'the right side never shrinks under the plate and the rail');
const narrow = rooms.indexOf('@media (max-width: 900px) {\n  ' + LAND + '.arm-slab-opts { position: relative; }');
ok(narrow >= 0 && /clip-path:\s*inset\(50%\)/.test(rooms.slice(narrow, narrow + 400)), 'under 900px sideways the class plate is its knobs, its label kept for a screen reader');
ok(/flex:\s*0 1 auto/.test(rule('.arm-bar-ghost')) && /min-width:\s*44px/.test(rule('.arm-bar-ghost')), 'the slabs never go under 44px');
ok(!/html\.arc-hostpill\[data-arc-orient="landscape"\] \.arm-bar-left \{ flex: 0 0 auto; \}/.test(css), 'the round-2 stopgap that held the way back at full width is gone');
/* (c) EMI keeps off the Daily Trigger letters, and a wall that runs past the
   glass does not crowd out the controls after it. */
if (typeof keep.screenControlRects === 'function') {
  ok(/\[data-emi-keepoff\]/.test(keep.KEEP_OFF_CONTROLS || ''), 'a screen can mark a must-see area with data-emi-keepoff');
  const n = (left, top, w, h) => ({ getBoundingClientRect: () => ({ left, top, right: left + w, bottom: top + h, width: w, height: h }), closest: () => null });
  const wall = []; for (let i = 0; i < 300; i++) wall.push(n(10, 900 + i * 60, 50, 50));
  const peek = n(150, 780, 90, 44);
  const scr = { querySelectorAll: (s) => (s === keep.KEEP_OFF_REGION ? [] : wall.concat([n(10, 100, 50, 50), peek])) };
  const got = keep.screenControlRects([scr], { win: { innerWidth: 390, innerHeight: 844 } });
  ok(got.length === 2 && got[1].left === 150, 'off-glass tiles are skipped, so Peek after 300 of them still counts');
}
const dtIndex = readFileSync(join(ROOT, 'games', 'daily-trigger', 'index.js'), 'utf8');
ok(/const board = el\('div', 'g-dt-board'\);[\s\S]{0,200}board\.setAttribute\('data-emi-keepoff', ''\)/.test(dtIndex), 'the Daily Trigger grid is marked for her to keep off');
/* (d) no way out: on a phone she takes the spot that covers the least. Driven
   for real: the two helpers are lifted out of the widget and run on a wall. */
const lc = widget.match(/  function coverArea\([\s\S]*?\r?\n  \}\r?\n  function leastCovered\([\s\S]*?\r?\n  \}\r?\n/);
ok(!!lc && /best = leastCovered\(box, boxes, m, hiX, hiY\);/.test(widget), 'keepOff falls back to the least-covered spot when no slide clears');
if (lc) {
  ok(!/fx0|fy0/.test(lc[0]), 'the fallback never writes her stored spot');
  const make = (mobile) => new Function('isMobile', lc[0] + '\nreturn leastCovered;')(() => mobile);
  /* a 390x844 glass, tiles over everything but a 120px strip at the top; she is 100x130 mid-wall */
  const tiles = []; for (let y = 120; y < 844; y += 62) for (let x = 0; x < 390; x += 98) tiles.push({ left: x, top: y, right: x + 92, bottom: y + 56 });
  const box = { left: 140, top: 400, right: 240, bottom: 530 };
  const phone = make(true)(box, tiles, 8, 282, 706);
  ok(!!phone && phone.top === 8, 'on a phone she leaves the wall for the strip that covers least (top ' + (phone && phone.top) + ')');
  ok(make(false)(box, tiles, 8, 282, 706) === null, 'desktop keeps its answer: she stays put');
  ok(make(true)({ left: 8, top: 8, right: 108, bottom: 138 }, tiles, 8, 282, 706) === null, 'already on the least-covered spot: she does not move');
}

/* (e) what moves without a press: a scroll, and a card that arrives later. */
ok(/new MutationObserver\(onEmiKeepMutations\)/.test(shell) && /function onEmiKeepMutations\(records\) \{ if \(mutationsMatter\(records\)\) nudgeEmiKeepOff\(\); \}/.test(shell) && /observe\(dom\.screen, \{ childList: true, subtree: true \}\)/.test(shell), 'a control added to the screen re-places her (the Sort deal\'s Begin) - through the filter');
ok(/addEventListener\('scroll', onEmiKeepScroll, true\)/.test(shell) && /emiKeepScrollEnd = setTimeout\(/.test(shell), 'a scroll re-places her once, when it ends (Deal me in at the end of the door)');
ok(/if \(!emiKeepArmed \|\| destroyed \|\| emiKeepNudge \|\| !emiKeepScreens\(\)\) return;/.test(shell), 'throttled, and phones and the pill only');
ok(/destroyed = true;\r?\n\s*unwatchEmiKeepOff\(\);/.test(shell), 'the watch ends with the shell');

ok(/clock\.setAttribute\('data-emi-keepoff', ''\)/.test(shell), 'the class clock counts as something she keeps off (the wall left her the corner it sits in)');
/* ============================== 6. ROUND FOUR ============================ */
/* (a) Daily Trigger on a narrow phone: cells divide the slab by the day's
   column count, and the HUD is a row, not a column over the board. */
const nq = dtCss.indexOf('@media (max-width:560px){');
const narrow4 = nq < 0 ? '' : dtCss.slice(nq, dtCss.indexOf('\n}', nq));
ok(/\.g-dt-hud\{position:static;[^}]*flex-direction:row;flex-wrap:wrap/.test(narrow4), 'the Daily Trigger HUD is a row above the board on a narrow phone');
ok(/\.g-dt-slab\{width:calc\(100vw - 16px\);padding-left:10px;padding-right:10px\}/.test(narrow4) && /\.g-dt-row\{gap:5px\}/.test(narrow4) && /\.g-dt-gap\{width:10px\}/.test(narrow4), 'the slab, row gap and word gap are fixed numbers the cell size can count on');
ok(/board\.style\.setProperty\('--dt-cols'/.test(dtIndex) && /board\.style\.setProperty\('--dt-gaps'/.test(dtIndex), 'the board tells the stylesheet its column and gap count');
const cellM = narrow4.match(/--dt-cell:clamp\(18px,min\(11vw,calc\(\(100vw - 40px - \(var\(--dt-cols,5\) \+ var\(--dt-gaps,0\) - 1\) \* 5px - var\(--dt-gaps,0\) \* 10px\) \/ var\(--dt-cols,5\)\)\),52px\)/);
ok(!!cellM, 'the cell is min(11vw, the slab width shared by the columns)');
if (cellM) {
  /* the same sum, worked: the row must fit the slab's inside (100vw - 16 - 2x10 - 2x2 border) */
  for (const vw of [360, 390]) for (const [cols, gaps] of [[5, 0], [8, 1], [9, 1], [10, 2]]) {
    const cell = Math.max(18, Math.min(vw * 0.11, (vw - 40 - (cols + gaps - 1) * 5 - gaps * 10) / cols), 0);
    const row = cols * cell + (cols + gaps - 1) * 5 + gaps * 10;
    ok(row <= vw - 40 + 0.01, vw + 'px, ' + cols + ' letters' + (gaps ? ' in ' + (gaps + 1) + ' words' : '') + ': the row is ' + row.toFixed(1) + 'px of ' + (vw - 40));
  }
}
/* (b) Lost & Found: the wall steps out of the pill's way. */
ok(/right:\s*var\(--arc-pill-reach\)/.test(body('html.arc-hostpill[data-arc-orient="landscape"] .g-lf-view') || ''), 'sideways, the tile wall ends left of the pill');
const lfUp = body('html.arc-hostpill[data-arc-orient="portrait"] .g-lf-view') || '';
ok(/bottom:\s*var\(--arc-pill-clear\)/.test(lfUp) && /100dvh - var\(--arc-mobile-chrome-h, 0px\) - var\(--g-lf-top\) - var\(--arc-pill-clear\)/.test(lfUp) && /100vh - var\(--arc-mobile-chrome-h, 0px\) - var\(--g-lf-top\) - var\(--arc-pill-clear\)/.test(lfUp), 'upright, the wall ends above it and its rows are sized for the shorter frame, chrome strip kept');
ok(/right:\s*var\(--arc-pill-reach\)/.test(body('html.arc-hostpill .g-lf-foot') || ''), 'the foot (and its hint line) stops short of the pill');
/* (c) the sideways room bar: Back reads in full at 740. */
ok(/width:\s*clamp\(140px, 26vw, 240px\)/.test(rule('.arm-hero')) && /min-width:\s*96px/.test(rule('.arm-hero')) && /flex:\s*0 1 auto/.test(rule('.arm-hero-group')) && /min-width:\s*0/.test(rule('.arm-hero-group')), 'the verb\'s slab takes the squeeze, down to 96px');
ok(/flex:\s*0 0 auto/.test(rule('.arm-bar-left')), 'the way back never shrinks sideways, so its label reads in full');
ok(/bottom:\s*64px/.test(body('html.arc-mobile[data-arc-orient="landscape"] .g-lf-view .g-lf-thumbpeek') || ''), 'sideways, the thumb Peek sits a row above the hint line');
const lfHud = readFileSync(join(ROOT, 'games', 'lost-and-found', 'hud.js'), 'utf8');
ok(/for \(const n of \[tchip, clock\]\)[^\n]*setAttribute\('data-emi-keepoff', ''\)/.test(lfHud), 'EMI keeps off Lost & Found\'s target and clock');
ok(/msgEl\.setAttribute\('data-emi-keepoff', ''\)/.test(dtIndex), 'EMI keeps off the Daily Trigger\'s message line');
ok(/gap:\s*10px/.test(rule('.arm-bar-right')), 'the right side tightens to 10px');
/* (d) Sort's HUD on a narrow phone: the ladder takes a second line. */
const sortCss = (await load('games/sort/style.js')).SORT_CSS || '';
const sq = sortCss.indexOf('@media (max-width:480px){');
const sortNarrow = sq < 0 ? '' : sortCss.slice(sq, sortCss.indexOf('\n}', sq));
ok(/\.g-sort-hud\{flex-wrap:wrap/.test(sortNarrow) && /\.g-sort-ladder\{order:5;flex:1 0 100%/.test(sortNarrow) && /\.g-sort-chip\{white-space:nowrap\}/.test(sortNarrow), 'Sort\'s clock chip fits a 390px screen: the ladder wraps under the chips');

/* ============================== 7. ROUND FIVE ============================ */
/* (a) The observer filter, driven for real on MutationRecord doubles. */
ok(typeof keep.mutationsMatter === 'function', 'emikeepoff answers whether a batch of mutations matters');
if (typeof keep.mutationsMatter === 'function') {
  const elNode = (o) => Object.assign({ nodeType: 1, matches: () => false, querySelector: () => null, closest: () => null }, o || {});
  const text = { nodeType: 3 };
  const target = elNode();
  const rec = (added, removed, t) => ({ type: 'childList', target: t || target, addedNodes: added || [], removedNodes: removed || [] });
  const button = elNode({ matches: () => true });
  const cardWithBegin = elNode({ querySelector: () => ({}) });
  const spark = elNode();
  const inWall = elNode({ closest: (sel) => (sel === keep.KEEP_OFF_REGION ? {} : null) });
  ok(!keep.mutationsMatter([rec([text], [text])]), 'a clock tick or a typed letter (text nodes) does not re-place her');
  ok(!keep.mutationsMatter([{ type: 'attributes', target, addedNodes: [], removedNodes: [] }]), 'attribute churn does not');
  ok(!keep.mutationsMatter([rec([spark])]), 'a decoration with no control in it does not');
  ok(!keep.mutationsMatter([rec([button], [], inWall)]), 'a tile recycled inside the drifting wall does not');
  ok(keep.mutationsMatter([rec([cardWithBegin])]), 'a card that arrives holding a button (the Sort deal\'s Begin) does');
  ok(keep.mutationsMatter([rec([], [button])]), 'a control taken away does');
}
/* (b) A moving board is ONE box, and nothing inside it is measured. */
if (typeof keep.screenControlRects === 'function') {
  const wallRect = { left: 0, top: 94, right: 390, bottom: 780, width: 390, height: 686 };
  const wall = { getBoundingClientRect: () => wallRect, closest: () => null };
  const tile = { getBoundingClientRect: () => ({ left: 5, top: 100, right: 95, bottom: 200, width: 90, height: 100 }), closest: (sel) => (sel === keep.KEEP_OFF_REGION ? wall : null) };
  const chip = { getBoundingClientRect: () => ({ left: 180, top: 50, right: 235, bottom: 90, width: 55, height: 40 }), closest: () => null };
  const scr = { querySelectorAll: (sel) => (sel === keep.KEEP_OFF_REGION ? [wall] : [tile, tile, chip]) };
  const got = keep.screenControlRects([scr], { win: { innerWidth: 390, innerHeight: 844 } });
  ok(got.length === 2 && got[0] === wallRect && got[1].left === 180, 'the drifting wall is one box; its tiles are not measured; the clock chip still is');
}
const lfHud5 = readFileSync(join(ROOT, 'games', 'lost-and-found', 'hud.js'), 'utf8');
ok(/view\.setAttribute\('data-emi-keepoff-region', ''\)/.test(lfHud5), 'Lost & Found marks its wall as one region');
/* (c) Hysteresis, driven for real: the widget's own keepOff, lifted out. */
const ko = widget.match(/  \/\*\* Do these two boxes share any glass at all\? \*\/[\s\S]*?(?=  \/\*\* THE KEEP-OFF SEAM\.)/);
ok(!!ko, 'the widget\'s keepOff block is where the smoke expects it');
if (ko) try {
  let rects = [];
  const api = new Function('KEEP_GAP', 'KEEP_STEPS', 'keepBoxes', 'clamp', 'isMobile',
    ko[0] + '\nreturn { keepOff, spot: () => keepSpot };')(8, 8, () => rects.slice(), (v, a, b) => Math.min(b, Math.max(a, v)), () => true);
  const S = { w: 100, h: 130 }, M = 8, vp = { w: 390, h: 844 }, hiX = 390 - 100 - 8, hiY = 844 - 130 - 8;
  const pill = { left: 318, top: 790, right: 380, bottom: 834 };
  const wallBox = { left: 0, top: 94, right: 390, bottom: 780 };
  const back = { left: 10, top: 2, right: 54, bottom: 46 };
  rects = [wallBox, pill, back];
  const home = [140, 400];
  const first = api.keepOff(home[0], home[1], S, M, hiX, hiY, vp);
  ok(!!first && first.top === M, 'no clear spot: she leaves the wall for the top strip (top ' + (first && first.top) + ')');
  /* the wall shifts by a few px (a resize, a chrome bar): a spot that is only
     a little better must not pull her across */
  rects = [{ left: 0, top: 96, right: 390, bottom: 780 }, pill, back, { left: 140, top: 60, right: 150, bottom: 70 }];
  const second = api.keepOff(home[0], home[1], S, M, hiX, hiY, vp);
  ok(!!second && Math.round(second.left) === Math.round(first.left) && Math.round(second.top) === Math.round(first.top), 'a marginally better spot elsewhere does not move her (hysteresis)');
  const moves = [];
  for (let i = 0; i < 10; i++) { rects = [{ left: 0, top: 94 + (i % 3), right: 390, bottom: 780 }, pill, back]; const g = api.keepOff(home[0], home[1], S, M, hiX, hiY, vp); moves.push(g ? Math.round(g.left) + ',' + Math.round(g.top) : 'home'); }
  ok(new Set(moves).size === 1, 'ten re-asks on a jittering wall: one spot (' + moves[0] + ')');
  /* a button lands on her (the Sort deal's Begin): she must get off it */
  const sp = api.spot();
  const at = { left: sp.x * vp.w, top: sp.y * vp.h };
  rects = [wallBox, pill, back, { left: at.left - 10, top: at.top, right: at.left + 110, bottom: at.top + 120 }];
  const third = api.keepOff(home[0], home[1], S, M, hiX, hiY, vp);
  ok(!!third && (Math.round(third.left) !== Math.round(at.left) || Math.round(third.top) !== Math.round(at.top)), 'a button that appears on her spot moves her off it');
  /* home clear again: she goes home and the session spot is dropped */
  rects = [{ left: 0, top: 0, right: 50, bottom: 50 }];
  ok(api.keepOff(home[0], home[1], S, M, hiX, hiY, vp) === null && api.spot() === null, 'home clear again: she goes home, the session spot is dropped');
  /* a clear session spot is kept even when the home is covered */
  rects = [{ left: 100, top: 380, right: 300, bottom: 600 }];
  const a1 = api.keepOff(home[0], home[1], S, M, hiX, hiY, vp);
  const a2 = api.keepOff(home[0], home[1], S, M, hiX, hiY, vp);
  ok(!!a1 && !!a2 && Math.round(a1.left) === Math.round(a2.left) && Math.round(a1.top) === Math.round(a2.top), 'a clear session spot holds across re-asks');
  ok(!/\bf[xy]0\s*=[^=]/.test(ko[0]), 'none of it writes her stored spot');
} catch (e) { ok(false, 'the hysteresis run threw: ' + ((e && e.message) || e)); }
/* (d) Teardown takes everything back. */
ok(/function onEmiKeepPress\(\)/.test(shell) && /document\.removeEventListener\('click', onEmiKeepPress, true\)/.test(shell), 'destroy removes the capture click listener');
ok(/for \(const id of emiKeepTimers\) clearTimeout\(id\);\r?\n\s*emiKeepTimers = \[\];\r?\n\s*emiKeepWatch = null;/.test(shell), 'destroy clears the re-arm timers');
ok(/classList\.toggle\('arc-mailcorner', !!\(chip && !chip\.hidden\)\)/.test(shell) && /screen === 'board'/.test(shell), 'the postbox corner is marked only while the campus postbox is up');

ok(/querySelectorAll\('\[role="dialog"\]'\)/.test(shell) && /if \(dialogs\.length\) return screenControlRects\(dialogs, \{ extra: pill \}\);/.test(shell), 'an open overlay (noticeboard, mailbox) is what she keeps off on a phone');
ok(/attr\(stage, 'data-emi-keepoff', ''\)/.test(readFileSync(join(ROOT, 'shell', 'mailbox.js'), 'utf8')), 'the open letter in the mailbox is marked keep-off');
/* (e) Seen on the Android emulator, 2026-12-18 (412x839 upright, the real phone host). */
ok(/bubbleKeptArea\(er, w\)/.test(widget) && /function bubbleKeptArea\(er, w\)/.test(widget) && />= here/.test(widget), 'her bubble flips to the ear that covers less of a kept-clear control (the postbox)');
const P = 'html.arc-mobile[data-arc-orient="portrait"] ';
ok(css.includes(P + '.campus-hint { max-width:calc(32vw - 22px);'), 'upright, the hint wraps left of the Darkroom wing');
ok(css.includes(P + '.campus-bellchip { padding-top:3px; padding-bottom:3px; }') && css.includes(P + '.campus-topright { top:8px; row-gap:2px; }') && css.indexOf(P + '.campus-bellchip { padding-top:3px;') > css.indexOf(P + '.campus-bellchip { order:9; padding:4px 10px; }'), 'upright, the bell chip clears the TICKETS and LOCKER signs');
ok(css.includes(P + '.arc-boardprop-label,\n' + P + '.arc-bugleprop-label { letter-spacing:.04em; }'), 'upright, the two prop labels keep apart and on the glass');
ok(/@media \(min-aspect-ratio: 1\/2\) \{\n  html\.arc-mobile\[data-arc-orient="portrait"\] svg\.campus-plan \{\n    top:78px;/.test(css), 'an upright frame at 1:2 or wider starts the plan under the top cluster');
const vnCss = (await load('vn/style.js')).STYLE_TEXT || '';
ok(/html\.arc-mobile\[data-arc-orient="portrait"\] \.arc-vn-skip \{ top:10px; bottom:auto; left:10px;/.test(vnCss), 'upright, HOLD TO SKIP rides the top-left sky, off the caption');
console.log(fails ? '\n' + fails + ' FAILED' : '\nall green');
process.exit(fails ? 1 : 0);
