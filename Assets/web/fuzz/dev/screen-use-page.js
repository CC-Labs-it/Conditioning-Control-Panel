/* dev/screen-use-page.js - injected by dev/screen-use.mjs before the page loads (beside dev/measure-page.js), never shipped
 * to a player page. window.__su.measure({ pxPerMm }) reads how the phone screen is spent at this moment, from the DOM only:
 *
 *   area     a grid of cells (CELL css px). A cell is CONTROL when the topmost hit-testable thing at its centre is a control a
 *            player can press (elementFromPoint, so a covered control does not count). Otherwise it takes the highest of:
 *            TEXT (the boxes of visible text nodes), PICTURE (img, video, a css background url), CANVAS (a drawn surface:
 *            toys, effects), DECORATION (any other painted box: a background colour or gradient, a border, an svg), else
 *            EMPTY. A plain container as big as the screen (the page backdrop) paints nothing for this count. Things under
 *            a pass-through effect still count where they are painted; occlusion is only read for controls.
 *   bands    the top chrome (controls row + counter), the play area between it and the bottom strip, the bottom strip.
 *   controls every visible control: name, box, smallest side, how much of it a finger can reach (centre not covered), and
 *            its thumb zone for each hand (a thumb pivot at the lower corner of that hand's side, 10 mm below the glass;
 *            easy within 65 mm, stretch within 85 mm, hard beyond; pxPerMm is the device's css px per mm).
 *   hidden   owned objects folded into the bottom strip (docked), resting as tags, small, open; strip pills that need a
 *            scroll; controls that exist but sit off screen; shop rows behind the Shop button.
 *   text     every visible text run a player reads (not aria-hidden, not the tap float layer) with its effective size on
 *            screen in css px (the text box height over the font's own box ratio, so zoom and scale are included); the
 *            runs under 12 px are listed.
 * Nothing here changes the page: it only reads. */
(() => {
  const CELL = 6;
  const CONTROL_SEL = 'button, a[href], [role=button], input, select, textarea, summary, label[for], [data-toy-piece], [data-toy-slot], .dk-chip, .ck-tag, .prize-bubble, .prize-crank';
  const ratioCache = new Map();
  const vis = (el) => {
    if (!el || !el.getBoundingClientRect) return false;
    if (el.checkVisibility && !el.checkVisibility({ opacityProperty: true, visibilityProperty: true, contentVisibilityAuto: true })) return false;
    const r = el.getBoundingClientRect();
    return r.width > 0.5 && r.height > 0.5;
  };
  const inView = (r) => r.right > 0 && r.bottom > 0 && r.left < innerWidth && r.top < innerHeight;
  const clipView = (r) => ({ l: Math.max(0, r.left), t: Math.max(0, r.top), r: Math.min(innerWidth, r.right), b: Math.min(innerHeight, r.bottom) });
  const cursorPress = (el) => { for (let a = el, i = 0; a && i < 4; a = a.parentElement, i++) { const c = getComputedStyle(a).cursor; if (c === 'pointer' || c === 'grab') return a; } return null; };
  const controlOf = (el) => (el && el.closest ? el.closest(CONTROL_SEL) : null) || (el ? cursorPress(el) : null);
  const ownerOf = (el) => { const o = el && el.closest && el.closest('[data-fz-owner],[data-arcade]'); return o ? (o.getAttribute('data-fz-owner') || o.getAttribute('data-arcade')) : ''; };
  const nameOf = (el) => {
    if (!el) return '?';
    if (el.id === 'btn') return 'main button';
    const t = (el.getAttribute('aria-label') || el.title || el.textContent || '').replace(/\s+/g, ' ').trim().slice(0, 32);
    const id = el.id ? '#' + el.id : (typeof el.className === 'string' && el.className ? '.' + el.className.split(' ')[0] : el.tagName.toLowerCase());
    const o = ownerOf(el);
    return (o ? o + ' ' : '') + id + (t ? ' "' + t + '"' : '');
  };
  /* the font's own box: a text run's box height over its font size, measured once per family at 100 px */
  function boxRatio(family) {
    if (ratioCache.has(family)) return ratioCache.get(family);
    const s = document.createElement('span');
    s.style.cssText = 'position:absolute;left:-9999px;top:0;font-size:100px;line-height:normal;zoom:1;transform:none;white-space:nowrap';
    s.style.fontFamily = family; s.textContent = 'Hxgy';
    document.documentElement.appendChild(s);
    const rg = document.createRange(); rg.selectNodeContents(s);
    const h = rg.getBoundingClientRect().height / 100; s.remove();
    const v = h > 0.5 && h < 3 ? h : 1.15; ratioCache.set(family, v); return v;
  }
  const hiddenText = (el) => !!el.closest('[aria-hidden="true"], #l-fx, .ck-ghost, [data-fz-float]');

  function measure({ pxPerMm = 6, tag = '' } = {}) {
    const W = innerWidth, H = innerHeight;
    const cols = Math.ceil(W / CELL), rows = Math.ceil(H / CELL);
    const grid = new Uint8Array(cols * rows);           // 0 empty, 1 decoration, 2 canvas, 3 picture, 4 text, 5 control
    let backPix = 0;          // picture area on the backdrop layers (a wall of pictures behind the play)
    const by = new Map();   // who paints the most, per kind (the "what eats the screen" list)
    let cur = null;
    const paint = (r, k) => {
      const c = clipView(r); if (c.r <= c.l || c.b <= c.t) return;
      if (cur) { const key = k + '|' + cur; by.set(key, (by.get(key) || 0) + (c.r - c.l) * (c.b - c.t)); }
      const x0 = Math.floor(c.l / CELL), x1 = Math.ceil(c.r / CELL), y0 = Math.floor(c.t / CELL), y1 = Math.ceil(c.b / CELL);
      for (let y = y0; y < y1; y++) for (let x = x0; x < x1; x++) {
        const cx = x * CELL + CELL / 2, cy = y * CELL + CELL / 2;
        if (cx < c.l || cx > c.r || cy < c.t || cy > c.b) continue;
        const i = y * cols + x; if (grid[i] < k) grid[i] = k;
      }
    };
    const screenA = W * H;
    const all = document.body ? document.body.getElementsByTagName('*') : [];
    const texts = [];
    const textLines = [];
    for (const el of all) {
      if (el.closest('[hidden]')) continue;
      if (!vis(el)) continue;
      const r = el.getBoundingClientRect();
      if (!inView(r)) continue;
      const s = getComputedStyle(el);
      const tagName = el.tagName;
      cur = (ownerOf(el) ? ownerOf(el) + ' ' : '') + (el.id ? '#' + el.id : (typeof el.className === 'string' && el.className ? tagName.toLowerCase() + '.' + el.className.split(' ')[0] : tagName.toLowerCase()));
      /* the BACKDROP: anything as big as most of the screen that is not a control (the spiral, the wash, the page's own
         colour) is the floor the game stands on; it paints nothing here, so OPEN means "nothing stands on the floor" */
      const back = !!el.closest('#l-back, #l-wash');
      const big = back || (r.width * r.height >= screenA * 0.6 && !controlOf(el));
      let op = 1; for (let a = el; a && a !== document.documentElement; a = a.parentElement) op *= Number(getComputedStyle(a).opacity) || 0;
      if (op < 0.2) continue;
      if (back && (tagName === 'IMG' || tagName === 'VIDEO' || (s.backgroundImage && /url\(/.test(s.backgroundImage)))) { const c = clipView(r); backPix += Math.max(0, c.r - c.l) * Math.max(0, c.b - c.t); }
      if (tagName === 'IMG' || tagName === 'VIDEO') { if (!big) paint(r, 3); continue; }
      if (tagName === 'CANVAS') { if (!big) paint(r, 2); continue; }
      if (tagName === 'svg') { if (!big) paint(r, 1); }
      const bg = s.backgroundImage;
      if (bg && bg !== 'none') { paint(r, /url\(/.test(bg) && /scrolller|\.jpe?g|\.webp|\.png|blob:/i.test(bg) && !big ? 3 : (big ? 0 : 1)); }
      const bc = s.backgroundColor;
      if (!big && bc && bc !== 'transparent' && !/rgba\([^)]*,\s*0\)$/.test(bc)) paint(r, 1);
      if (!big && parseFloat(s.borderTopWidth) + parseFloat(s.borderLeftWidth) > 0 && s.borderTopStyle !== 'none') paint(r, 1);
      /* text runs */
      for (const n of el.childNodes) {
        if (n.nodeType !== 3 || !n.nodeValue.trim()) continue;
        const rg = document.createRange(); rg.selectNodeContents(n);
        const rects = [...rg.getClientRects()].filter((x) => x.width > 0.5 && x.height > 0.5 && inView(x));
        if (!rects.length) continue;
        for (const x of rects) paint(x, 4);
        if (hiddenText(el)) continue;
        const fam = s.fontFamily;
        const hMin = Math.min(...rects.map((x) => x.height));
        const eff = hMin / boxRatio(fam);
        texts.push({ t: n.nodeValue.replace(/\s+/g, ' ').trim().slice(0, 48), px: Math.round(eff * 10) / 10, css: parseFloat(s.fontSize), who: ownerOf(el) || (el.id ? '#' + el.id : (typeof el.className === 'string' ? el.className.split(' ')[0] : '')) || el.tagName.toLowerCase(), y: Math.round(rects[0].top) });
      }
    }
    /* controls: occlusion read at each cell, and a list of every control with its reach */
    const ctrlEls = new Set(), ctlBy = new Map();
    for (let y = 0; y < rows; y++) for (let x = 0; x < cols; x++) {
      const cx = x * CELL + CELL / 2, cy = y * CELL + CELL / 2;
      if (cx >= W || cy >= H) continue;
      const hit = document.elementFromPoint(cx, cy);
      const c = controlOf(hit);
      if (c && c !== document.body && c !== document.documentElement) { grid[y * cols + x] = 5; ctrlEls.add(c); ctlBy.set(c, (ctlBy.get(c) || 0) + 1); }
    }
    const count = [0, 0, 0, 0, 0, 0];
    let cells = 0;
    for (let y = 0; y < rows; y++) for (let x = 0; x < cols; x++) { if (x * CELL + CELL / 2 >= W || y * CELL + CELL / 2 >= H) continue; count[grid[y * cols + x]]++; cells++; }
    const pct = (n) => Math.round((n / cells) * 1000) / 10;
    const area = { control: pct(count[5]), text: pct(count[4]), picture: pct(count[3]), canvas: pct(count[2]), decoration: pct(count[1]), empty: pct(count[0]) };   // empty = open floor (backdrop only)
    area.useNow = Math.round((area.control + area.text + area.picture) * 10) / 10;
    area.backdropPictures = Math.min(100, Math.round((backPix / screenA) * 100));
    const KIND = ['', 'decoration', 'canvas', 'picture', 'text'];
    area.topControls = [...ctlBy.entries()].sort((a, b) => b[1] - a[1]).slice(0, 6).map(([e, n]) => `${nameOf(e)} ${Math.round((n / cells) * 100)}%`);
    area.top = [...by.entries()].sort((a, b) => b[1] - a[1]).slice(0, 10).map(([k, v]) => { const [kind, who] = k.split('|'); return `${KIND[kind]} ${who} ${Math.round((v / screenA) * 100)}%`; });

    /* the empty map in thirds (top / middle / bottom), for "where is the space" */
    const thirds = [0, 1, 2].map((k) => { let e = 0, n = 0; for (let y = Math.floor(rows * k / 3); y < Math.floor(rows * (k + 1) / 3); y++) for (let x = 0; x < cols; x++) { n++; if (grid[y * cols + x] === 0) e++; } return Math.round((e / Math.max(1, n)) * 100); });

    /* bands */
    const rectOf = (sel) => { const e = document.querySelector(sel); if (!e || !vis(e)) return null; const r = e.getBoundingClientRect(); return inView(r) ? r : null; };
    const gc = rectOf('#game-controls'), counter = rectOf('#counter') || rectOf('#count'), strip = rectOf('#ck-strip') || rectOf('#dock-strip'), btn = rectOf('#btn');
    const topEnd = Math.max(gc ? gc.bottom : 0, counter ? counter.bottom : 0);
    const stripTop = strip ? strip.top : H;
    const play = { top: Math.round(topEnd), bottom: Math.round(stripTop), h: Math.round(Math.max(0, stripTop - topEnd)) };
    const playA = Math.max(1, play.h * W);
    const a = (r) => (r ? r.width * r.height : 0);
    const bands = {
      topChromePct: Math.round((topEnd / H) * 1000) / 10,
      stripPct: Math.round(((H - stripTop) / H) * 1000) / 10,
      playPct: Math.round((play.h / H) * 1000) / 10,
      btnPctScreen: Math.round((a(btn) / screenA) * 1000) / 10,
      btnPctPlay: Math.round((a(btn) / playA) * 1000) / 10,
      counterPctScreen: Math.round((a(counter) / screenA) * 1000) / 10,
      btn: btn ? { x: Math.round(btn.left), y: Math.round(btn.top), w: Math.round(btn.width), h: Math.round(btn.height) } : null,
      counter: counter ? { y: Math.round(counter.top), h: Math.round(counter.height) } : null,
    };

    /* thumb zones */
    const mm = (px) => px / pxPerMm;
    const zoneFor = (x, y, hand) => {
      const px = hand === 'right' ? W : 0, py = H + 10 * pxPerMm;
      const d = mm(Math.hypot(x - px, y - py));
      return d <= 65 ? 'easy' : d <= 85 ? 'stretch' : 'hard';
    };
    /* where on the glass (Hoober's later touch studies: people tap the centre most often and most accurately, about 7 mm
       off at worst there against 11 to 12 mm along the top and bottom edges; the lane C research, C/RESEARCH.md). A spot is
       centre, side (the left or right 15%), edge (the top or bottom 15%) or corner (both); each asks a smallest side in mm. */
    const spotFor = (x, y) => { const tb = y < H * 0.15 || y > H * 0.85, lr = x < W * 0.15 || x > W * 0.85; return tb && lr ? 'corner' : tb ? 'edge' : lr ? 'side' : 'centre'; };
    const SPOT_MM = { centre: 7, side: 9, edge: 11, corner: 12 };
    const controls = [];
    for (const el of document.querySelectorAll(CONTROL_SEL + ', #btn')) {
      if (!vis(el)) continue;
      const r = el.getBoundingClientRect();
      if (!inView(r)) continue;
      if (el.closest('[aria-hidden="true"]') && el.id !== 'btn') continue;
      const cx = r.left + r.width / 2, cy = r.top + r.height / 2;
      const hit = cx >= 0 && cy >= 0 && cx < W && cy < H ? document.elementFromPoint(cx, cy) : null;
      const reach = !!(hit && (el === hit || el.contains(hit)));
      if (!reach && !ctrlEls.has(el)) continue;   // fully covered (under a card or a sheet): not a control right now
      const spot = spotFor(cx, cy), needMm = SPOT_MM[spot], sideMm = mm(Math.min(r.width, r.height));
      controls.push({ name: nameOf(el), x: Math.round(r.left), y: Math.round(r.top), w: Math.round(r.width), h: Math.round(r.height),
        small: Math.min(r.width, r.height) < 44, right: zoneFor(cx, cy, 'right'), left: zoneFor(cx, cy, 'left'), lowerHalf: cy > H / 2, covered: !reach,
        spot, sideMm: Math.round(sideMm * 10) / 10, needMm, under: sideMm < needMm });
    }
    const zc = (hand, z) => controls.filter((c) => c[hand] === z).length;
    const thumb = { n: controls.length, rightEasy: zc('right', 'easy'), rightHard: zc('right', 'hard'), leftEasy: zc('left', 'easy'), leftHard: zc('left', 'hard'),
      lowerHalf: controls.filter((c) => c.lowerHalf).length, under44: controls.filter((c) => c.small).length,
      spots: ['centre', 'side', 'edge', 'corner'].map((k) => k + ' ' + controls.filter((c) => c.spot === k).length).join(', '),
      underSpot: controls.filter((c) => c.under).length, underSpotNames: controls.filter((c) => c.under).slice(0, 10).map((c) => `${c.name} ${c.sideMm}mm<${c.needMm} (${c.spot})`) };
    const main = controls.find((c) => c.name === 'main button');
    thumb.main = main ? { right: main.right, left: main.left, y: main.y, h: main.h, spot: main.spot } : null;
    /* pull to refresh (a Stimulation Clicker phone failure: a pull down wiped a run): the page must refuse the overscroll */
    const ob = (e) => (e ? getComputedStyle(e).overscrollBehaviorY : '');
    thumb.overscroll = { html: ob(document.documentElement), body: ob(document.body), touchAction: getComputedStyle(document.body).touchAction, scrollable: document.scrollingElement ? document.scrollingElement.scrollHeight > innerHeight + 1 : false };
    const shopB = controls.find((c) => /#ck-shop/.test(c.name));
    thumb.shop = shopB ? { right: shopB.right, left: shopB.left } : null;

    /* hidden things */
    const states = {};
    for (const d of document.querySelectorAll('[data-phone-state]')) { const st = d.dataset.phoneState; (states[st] ||= []).push(d.getAttribute('data-fz-owner') || d.id || '?'); }
    const pillsBox = document.getElementById('ck-pills');
    const pills = pillsBox ? [...pillsBox.querySelectorAll('.dk-chip')] : [];
    const pb = pillsBox && vis(pillsBox) ? pillsBox.getBoundingClientRect() : null;
    const pillsOut = pb ? pills.filter((p) => { const r = p.getBoundingClientRect(); return r.right > pb.right + 1 || r.left < pb.left - 1; }).length : 0;
    let offscreen = 0; const offNames = [];
    for (const el of document.querySelectorAll(CONTROL_SEL)) {
      if (el.closest('[hidden]') || el.closest('#cards') || el.closest('#pause') || el.closest('#options')) continue;
      const s = getComputedStyle(el); if (s.display === 'none' || s.visibility === 'hidden') continue;
      const r = el.getBoundingClientRect(); if (r.width < 1 || r.height < 1) continue;
      if (!inView(r) || r.right > W + 1 || r.left < -1 || r.bottom > H + 1) { offscreen++; if (offNames.length < 8) offNames.push(nameOf(el)); }
    }
    const shopRows = document.querySelectorAll('#rows > *, #phone-sheet .ps-list [data-id], #shop .row').length;
    const hidden = { docked: states.docked || [], tag: states.tag || [], small: states.small || [], open: states.open || [], grown: states.grown || [], prop: states.prop || [],
      pills: pills.length, pillsNeedScroll: pillsOut, offscreen, offNames, shopRows };

    /* small text */
    const tiny = texts.filter((t) => t.px < 12);
    const tinyBy = {};
    for (const t of tiny) { const k = t.who + ' "' + t.t.slice(0, 28) + '"'; tinyBy[k] = Math.min(tinyBy[k] ?? 99, t.px); }
    const text = { runs: texts.length, under12: tiny.length, under10: texts.filter((t) => t.px < 10).length, smallest: texts.length ? Math.min(...texts.map((t) => t.px)) : null,
      list: Object.entries(tinyBy).sort((a, b) => a[1] - b[1]).slice(0, 14).map(([k, v]) => `${v}px ${k}`) };

    const cards = [...document.querySelectorAll('#cards .backdrop .card, .legal-win, .door-card, #phone-sheet:not([hidden])')].filter(vis).map((c) => { const r = c.getBoundingClientRect(); return { who: c.id || (typeof c.className === 'string' ? c.className.split(' ')[0] : ''), y: Math.round(r.top), h: Math.round(r.height), w: Math.round(r.width) }; });
    /* the shop sheet: does it run off the glass (another Stimulation Clicker phone failure), and how far it scrolls */
    const sh = document.getElementById('phone-sheet');
    let sheet = null;
    if (sh && !sh.hidden && vis(sh)) {
      const r = sh.getBoundingClientRect();
      const sc = [sh, ...sh.querySelectorAll('*')].find((e) => e.scrollHeight > e.clientHeight + 4 && /auto|scroll/.test(getComputedStyle(e).overflowY));
      const tiles = [...sh.querySelectorAll('button, [role=button]')].filter(vis);
      const seenTiles = tiles.filter((t) => { const q = t.getBoundingClientRect(); return q.top >= Math.max(0, r.top) - 1 && q.bottom <= Math.min(H, r.bottom) + 1 && q.right <= W + 1 && q.left >= -1; });
      sheet = { top: Math.round(r.top), bottom: Math.round(r.bottom), offGlass: r.bottom > H + 1 || r.right > W + 1 || r.left < -1, scrollPx: sc ? sc.scrollHeight - sc.clientHeight : 0, viewPx: sc ? sc.clientHeight : Math.round(r.height), tiles: tiles.length, tilesSeen: seenTiles.length };
    }
    const st = window.fuzz && window.fuzz.state;
    return { sheet, tag, W, H, area, thirds, bands, play, thumb, controls, hidden, text, cards, owned: st ? Object.keys(st.owned || {}).length : 0, buys: st ? st.buys : 0, clockMin: st ? Math.round((st.clock || 0) / 6000) / 10 : 0 };
  }
  window.__su = { measure };
})();
