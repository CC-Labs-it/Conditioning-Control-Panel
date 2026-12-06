/* dev/layout-audit-page.js - injected by dev/layout-audit.mjs next to dev/measure-page.js, never shipped to a player page.
 * DEV ONLY, reads the page and never changes the game: window.__audit.check(ctx) looks at the live page as a phone
 * player would meet it and answers a list of findings, each { rule, sig, label, box, other?, detail }.
 *
 * Rules (handoff-1130/tc-playtest/BRIEF.md, lane A):
 *   covered        a tappable thing whose centre is under something else (elementFromPoint), not counting a card or
 *                  sheet the player opened on purpose over it
 *   covered-part   the centre is free but two or more of the four inner points (20% / 80%) are under something else
 *   overlap        two tappable things that both show at their centres but whose boxes overlap (an edge tap is a guess)
 *   offscreen      a tappable thing partly outside the screen (not inside a scroller, which is meant to clip)
 *   safe-area      a tappable thing reaching into the notch band at the top or the home bar band at the bottom
 *   text-clip      text cut off by its box or a clipping parent (ellipsis is reported apart, as text-ellipsis)
 *   text-spill     text running out of its own box and over its neighbours (no parent clips it)
 *   small-target   a tappable thing whose real tap area (probed with elementFromPoint, so a pseudo element that widens
 *                  it counts) is under 44 x 44 CSS px
 *   moves          a tappable thing whose centre moves more than 8 px within one 200 ms step (press to release) and
 *                  whose old tap point no longer lands on it
 *   card-stack     two or more cards or pop-ups showing at once and overlapping
 *   card-stuck     a card or pop-up with no button a thumb can reach (none on screen and uncovered)
 * Things marked as pass-through (pointer-events none) never take a tap, so elementFromPoint already skips them. */
(() => {
  if (window.__audit) return;
  const TAP_SEL = 'button, a[href], input:not([type=hidden]), select, textarea, summary, [role=button], [role=tab], [role=link], [role=checkbox], [role=switch], [role=menuitem], [tabindex]:not([tabindex="-1"])';
  const MODAL_SEL = '#cards .backdrop:not(.corner):not([hidden]), #pause:not([hidden])';
  const POPUP_SEL = '#cards .card, #pause:not([hidden]) > .card, [role=dialog], [role=alertdialog], .db-bubble';
  /* Text that is meant to be cut: a marquee that scrolls through its box, and screen-reader-only labels. */
  const TEXT_SKIP = '#l-ticker, .ticker, #l-fx, #fz-roll, .sr-only, .fm-sr, .visually-hidden, [aria-hidden=true], script, style, noscript, svg, canvas, video, textarea, input, select, option';
  /* Drifters: things that float across the page on purpose (the bouncing stray words). They are judged as the thing that
   *  lands on a fixed control (the covered rule of that control), never for drifting, edges or overlap of their own. */
  const DRIFT_SEL = '#l-floaters > [data-stray]';
  const isDrift = (el) => !!el.closest(DRIFT_SEL);
  const PROMISED = '#btn, #btn-zone, #phone-tabs, #game-controls, #ck-shop';
  /* Live regions whose text is a number counting up: reported, but kept apart in the sig so it groups. */
  let inset = { top: 0, bottom: 0, left: 0, right: 0 };
  let prev = new Map();        // element -> { x, y } centre at the last check, for the moves rule
  let pending = null;          // the step-before snapshot for moves
  const motion = new Map();    // sig -> { seen, moved }: how often a thing moves, to tell a moving target from a shift

  const vis = (el) => {
    if (!el.isConnected) return false;
    if (el.closest('[hidden], [inert]')) return false;
    if (el.checkVisibility && !el.checkVisibility({ opacityProperty: true, visibilityProperty: true, contentVisibilityAuto: true })) return false;
    const r = el.getBoundingClientRect();
    return r.width >= 1 && r.height >= 1;
  };
  const clsOf = (el) => String(el.className && el.className.baseVal !== undefined ? el.className.baseVal : el.className || '')
    .split(/\s+/).filter((c) => c && !/^(on|off|is-|has-|hot|ready|new|pulse|selected|active|open|shut|lit|dim|flash|in|out|show|hide|busy|tag|small|grown|prop)$/.test(c) && !/\d{3,}/.test(c)).slice(0, 2);
  const part = (el) => {
    if (!el || el.nodeType !== 1) return '?';
    let s = el.tagName.toLowerCase();
    if (el.id && !/\d{4,}/.test(el.id)) return s + '#' + el.id;
    const c = clsOf(el); if (c.length) s += '.' + (el.dataset?.fzOwner ? c[0] : c.join('.'));   // an owner names it; a second class is often its variant
    for (const k of ['fzOwner', 'arcade', 'tab', 'phoneKind', 'toyPiece', 'pick', 'owner', 'id', 'item']) if (el.dataset && el.dataset[k]) { s += `[${k}=${String(el.dataset[k]).slice(0, 24)}]`; break; }
    return s;
  };
  /** A signature stable across runs: up to three steps up to the nearest id. */
  const sig = (el) => {
    const out = [];
    for (let e = el, i = 0; e && e.nodeType === 1 && i < 4; e = e.parentElement, i++) {
      out.unshift(part(e));
      if (e.id && !/\d{4,}/.test(e.id)) break;
    }
    return out.join(' > ');
  };
  const owner = (el) => el.closest('[data-arcade]')?.dataset.arcade || el.closest('[data-owner]')?.dataset.owner || el.closest('.dk')?.dataset?.id || '';
  const label = (el) => (el.getAttribute('aria-label') || el.title || el.textContent || el.value || '').replace(/\s+/g, ' ').trim().slice(0, 40);
  const labelSig = (el) => label(el).replace(/[\d.,]+(\s*[KMBTkmbt]\b|[a-z]{1,2}\b)?/g, '#').slice(0, 24);
  const shell = (el) => { try { return el.cloneNode(false).outerHTML.replace(/\s+/g, ' ').slice(0, 220); } catch { return ''; } };
  const boxOf = (r) => ({ x: Math.round(r.left), y: Math.round(r.top), w: Math.round(r.width), h: Math.round(r.height) });

  /** The topmost things a thumb can press: the tappable selector, plus the outermost element of a cursor:pointer run (the
   *  desktop game marks its own clickable divs that way). Disabled controls and pointer-events none are not tappable. */
  function tappables() {
    const set = new Set();
    for (const el of document.querySelectorAll(TAP_SEL)) set.add(el);
    for (const el of document.querySelectorAll('#world *, #cards *, #phone-sheet *, #phone-tabs *, #game-controls *, body > div *')) {
      if (set.has(el)) continue;
      const cs = getComputedStyle(el);
      if (cs.cursor !== 'pointer') continue;
      const p = el.parentElement; if (p && getComputedStyle(p).cursor === 'pointer') continue;
      set.add(el);
    }
    const out = [];
    for (const el of set) {
      if (el.disabled || el.getAttribute('aria-disabled') === 'true') continue;
      if (el.closest('#audit-overlay')) continue;
      if (!vis(el)) continue;
      const cs = getComputedStyle(el);
      if (cs.pointerEvents === 'none') continue;
      /* a control inside another control: the outer one is the target a thumb meets */
      const outer = el.parentElement?.closest(TAP_SEL);
      if (outer && set.has(outer) && vis(outer) && getComputedStyle(outer).pointerEvents !== 'none') continue;
      out.push(el);
    }
    return out;
  }

  /** The part of a box a clipping parent lets show (scrollers and overflow hidden); null when nothing clips it. */
  function clipRect(el) {
    let r = null;
    for (let p = el.parentElement; p && p !== document.body && p !== document.documentElement; p = p.parentElement) {
      const cs = getComputedStyle(p);
      if (/(auto|scroll|hidden|clip)/.test(cs.overflowX + cs.overflowY)) {
        const pr = p.getBoundingClientRect();
        const sc = /(auto|scroll)/.test(cs.overflowX + cs.overflowY);
        r = r ? { left: Math.max(r.left, pr.left), top: Math.max(r.top, pr.top), right: Math.min(r.right, pr.right), bottom: Math.min(r.bottom, pr.bottom), scroller: r.scroller || sc, sEl: r.sEl || (sc ? p : null) }
          : { left: pr.left, top: pr.top, right: pr.right, bottom: pr.bottom, scroller: sc, sEl: sc ? p : null };
      }
      if (cs.position === 'fixed') break;
    }
    return r;
  }

  const inModal = (el) => !!el.closest('#cards .backdrop, #pause, #phone-sheet, [role=dialog]');
  /** A cover the player asked for: a card, the pause card, or an open sheet over the page. Covering the main button or the
   *  tab bar still counts (the shell's own promise: "never covered by anything but a card the player must answer"). */
  function intendedCover(el, hit) {
    if (!hit) return true;
    const modal = hit.closest('#cards .backdrop:not(.corner), #pause');
    if (modal && !modal.contains(el)) return true;
    const sheet = hit.closest('#phone-sheet');
    if (sheet && !sheet.contains(el) && !el.closest('#phone-tabs, #game-controls, #btn-zone')) return true;
    return false;
  }
  const hits = (el, x, y) => {
    if (x < 0 || y < 0 || x >= innerWidth || y >= innerHeight) return { ok: false, off: true, hit: null };
    const h = document.elementFromPoint(x, y);
    return { ok: !!h && (el === h || el.contains(h)), hit: h, off: false };
  };
  /** The real tap area: walk out from the centre until the point stops landing on the element (2 px steps, 40 px cap). */
  function tapSize(el, cx, cy) {
    const reach = (dx, dy) => { let d = 0; for (let s = 2; s <= 40; s += 2) { if (!hits(el, cx + dx * s, cy + dy * s).ok) break; d = s; } return d; };
    return { w: reach(-1, 0) + reach(1, 0) + 1, h: reach(0, -1) + reach(0, 1) + 1 };
  }

  function checkTaps(list, out) {
    const W = innerWidth, H = innerHeight;
    const shown = [];
    for (const el of list) {
      const r = el.getBoundingClientRect();
      const cx = r.left + r.width / 2, cy = r.top + r.height / 2;
      const clip = clipRect(el);
      /* inside a scroller and scrolled out of its window: the player scrolls to it, not a finding */
      if (clip && (cx < clip.left || cx > clip.right || cy < clip.top || cy > clip.bottom)) continue;
      const drift = isDrift(el);
      const ex = cx < W * 0.15 || cx > W * 0.85, ey = cy < H * 0.12 || cy > H * 0.88;
      const edge = ex && ey ? 'corner' : ex || ey ? 'edge' : '';
      const base = { sig: sig(el), label: label(el), lsig: labelSig(el), owner: owner(el), box: boxOf(r), html: shell(el), edge, drift };
      /* off screen: part of the box outside the screen (not cut by its own scroller, which the player can scroll) */
      const offL = -r.left, offT = -r.top, offR = r.right - W, offB = r.bottom - H;
      const off = Math.max(offL, offT, offR, offB);
      const fully = r.right <= 0 || r.bottom <= 0 || r.left >= W || r.top >= H;
      if (fully) continue;   // parked off screen on purpose (a folded strip, a tween's start); never under a thumb
      if (off > 4 && !drift && !(clip && clip.scroller)) out.push({ rule: 'offscreen', ...base, detail: `${Math.round(off)} px past the ${off === offL ? 'left' : off === offT ? 'top' : off === offR ? 'right' : 'bottom'} edge` });
      /* centre and the four inner points */
      const c = hits(el, Math.min(W - 1, Math.max(0, cx)), Math.min(H - 1, Math.max(0, cy)));
      if (!c.ok) {
        if (c.hit && !drift && !intendedCover(el, c.hit) && !el.contains(c.hit) && !c.hit.contains(el)) {
          /* part of it still shows: the player sees it, taps it, and the tap lands on the other thing. Wholly hidden behind
           * an open object it is out of play, not a mistap, unless it is one of the controls the phone shell promises to
           * keep free (the main button, the tab bar, the top row, the Shop button) */
          let seen = 0;
          for (const [fx, fy] of [[0.2, 0.2], [0.8, 0.2], [0.2, 0.8], [0.8, 0.8]]) { const x = r.left + r.width * fx, y = r.top + r.height * fy; if (hits(el, x, y).ok) seen++; }
          if (seen || el.closest(PROMISED)) out.push({ rule: 'covered', ...base, other: { sig: sig(c.hit), box: boxOf(c.hit.getBoundingClientRect()), label: label(c.hit) }, detail: `centre under ${part(c.hit)}${seen ? `, ${seen} of 4 inner points still show` : ', wholly hidden'}` });
        }
        continue;
      }
      let bad = 0, by = null;
      for (const [fx, fy] of [[0.2, 0.2], [0.8, 0.2], [0.2, 0.8], [0.8, 0.8]]) {
        const x = r.left + r.width * fx, y = r.top + r.height * fy;
        if (x < 0 || y < 0 || x >= W || y >= H) continue;
        const h = hits(el, x, y);
        if (!h.ok && h.hit && !intendedCover(el, h.hit) && !h.hit.contains(el)) { bad++; by = h.hit; }
      }
      /* a row the player scrolls, partly slid under a fixed control at its edge: scrolled out by the next swipe */
      const underEdge = (o) => !!(clip && clip.sEl && o && !clip.sEl.contains(o));
      if (bad >= 2 && !drift && !underEdge(by)) out.push({ rule: 'covered-part', ...base, other: { sig: sig(by), box: boxOf(by.getBoundingClientRect()), label: label(by) }, detail: `${bad} of 4 inner points under ${part(by)}` });
      shown.push({ el, r, base, cx, cy, sEl: clip?.sEl || null });
      /* safe area: the notch band at the top, the home bar band at the bottom */
      /* no label: nothing a player can read on it (an icon alone); aria-label and title do not show on a phone */
      if (!drift && el.id !== 'btn' && el.tagName !== 'CANVAS' && !/\p{L}/u.test(el.innerText || el.value || '')) out.push({ rule: 'no-label', ...base, detail: `no visible word on it${el.getAttribute('aria-label') || el.title ? ` (screen reader name "${(el.getAttribute('aria-label') || el.title).slice(0, 40)}")` : ', and no name at all'}` });
      if (drift) continue;
      if (inset.top > 0 && r.top < inset.top - 2 && cy < inset.top + r.height * 0.2) out.push({ rule: 'safe-area', ...base, detail: `top ${Math.round(r.top)} px, notch band ${inset.top} px` });
      if (inset.bottom > 0 && r.bottom > H - inset.bottom + 2) out.push({ rule: 'safe-area', ...base, detail: `bottom ${Math.round(r.bottom)} px, home bar band from ${H - inset.bottom} px` });
      /* small tap area */
      if (r.width < 44 || r.height < 44) {
        const t = tapSize(el, cx, cy);
        if (t.w < 44 || t.h < 44) out.push({ rule: 'small-target', ...base, detail: `tap area about ${t.w} x ${t.h} px (box ${Math.round(r.width)} x ${Math.round(r.height)})${edge ? `, ${edge === 'corner' ? 'in a corner' : 'near the edge'}` : ''}`, size: Math.min(t.w, t.h) });
      }
    }
    /* overlap between two things that both show at their centres */
    for (let i = 0; i < shown.length; i++) {
      for (let j = i + 1; j < shown.length; j++) {
        const a = shown[i], b = shown[j];
        if (a.el.contains(b.el) || b.el.contains(a.el) || a.base.drift || b.base.drift) continue;
        if ((a.sEl && !a.sEl.contains(b.el)) || (b.sEl && !b.sEl.contains(a.el))) continue;   // a scrolled row under a fixed control
        const svgA = a.el.closest('svg'); if (svgA && svgA.contains(b.el)) continue;   // two parts of one drawn widget (the metronome arm and its weight)
        const ix = Math.min(a.r.right, b.r.right) - Math.max(a.r.left, b.r.left), iy = Math.min(a.r.bottom, b.r.bottom) - Math.max(a.r.top, b.r.top);
        if (ix < 6 || iy < 6) continue;
        const small = Math.min(a.r.width * a.r.height, b.r.width * b.r.height);
        if (ix * iy < small * 0.12) continue;
        const [p, q] = a.base.sig < b.base.sig ? [a, b] : [b, a];
        const edge = p.base.edge === 'corner' || q.base.edge === 'corner' ? 'corner' : p.base.edge || q.base.edge;
        out.push({ rule: 'overlap', ...p.base, edge, other: { sig: q.base.sig, box: q.base.box, label: q.base.label }, pair: q.base.sig, detail: `${Math.round(ix)} x ${Math.round(iy)} px shared with ${part(q.el)}${edge ? `, ${edge === 'corner' ? 'in a corner' : 'near the edge'}` : ''}` });
      }
    }
    return shown;
  }

  function textNodes(el) { const out = []; for (const n of el.childNodes) if (n.nodeType === 3 && n.textContent.trim()) out.push(n); return out; }
  function checkText(out) {
    const W = innerWidth, H = innerHeight;
    let n = 0;
    const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_ELEMENT);
    for (let el = walker.currentNode; el; el = walker.nextNode()) {
      if (el.nodeType !== 1 || el === document.body) continue;
      if (el.closest(TEXT_SKIP) || el.closest('#audit-overlay')) continue;
      const tn = textNodes(el); if (!tn.length) continue;
      if (++n > 1500) break;
      if (!vis(el)) continue;
      const r = el.getBoundingClientRect();
      if (r.bottom <= 0 || r.right <= 0 || r.top >= H || r.left >= W) continue;
      if (r.width <= 2 || r.height <= 2) continue;   // a screen reader line hidden in a 1 px box
      const cs = getComputedStyle(el);
      const range = document.createRange();
      let tr = null;
      for (const t of tn) { range.selectNodeContents(t); const b = range.getBoundingClientRect(); if (!b.width) continue; tr = tr ? { left: Math.min(tr.left, b.left), top: Math.min(tr.top, b.top), right: Math.max(tr.right, b.right), bottom: Math.max(tr.bottom, b.bottom) } : { left: b.left, top: b.top, right: b.right, bottom: b.bottom }; }
      if (!tr) continue;
      const base = { sig: sig(el), label: label(el), lsig: labelSig(el), owner: owner(el), box: boxOf(r), font: parseFloat(cs.fontSize) };
      const ellipsis = cs.textOverflow === 'ellipsis' && el.scrollWidth > el.clientWidth + 1;
      if (ellipsis) { out.push({ rule: 'text-ellipsis', ...base, detail: `ends in ... (${el.scrollWidth} px of text in ${el.clientWidth} px)` }); continue; }
      const ownClips = /(hidden|clip)/.test(cs.overflowX + cs.overflowY);
      const clip = clipRect(el);
      const past = (a) => a ? Math.max(a.left - tr.left, a.top - tr.top, tr.right - a.right, tr.bottom - a.bottom) : 0;
      /* a box parked mostly outside its clipping window (a reel cell, a scrolled row) is content waiting its turn */
      if (clip) { const iw = Math.min(r.right, clip.right) - Math.max(r.left, clip.left), ih = Math.min(r.bottom, clip.bottom) - Math.max(r.top, clip.top); if (iw <= 0 || ih <= 0 || iw * ih < r.width * r.height * 0.5) continue; }
      const ownCut = ownClips ? past({ left: r.left, top: r.top, right: r.right, bottom: r.bottom }) : 0;
      const parentCut = clip && !clip.scroller ? past(clip) : 0;
      const viewCut = clip && clip.scroller ? 0 : past({ left: 0, top: 0, right: W, bottom: H });
      const cut = Math.max(ownCut, parentCut, viewCut);
      if (cut > 4) { out.push({ rule: 'text-clip', ...base, detail: `${Math.round(cut)} px of text cut off by ${ownCut >= cut ? 'its own box' : parentCut >= cut ? 'a parent box' : 'the screen edge'}` }); continue; }
      const spill = Math.max(r.left - tr.left, tr.right - r.right, tr.bottom - r.bottom);
      if (!ownClips && spill > 6 && (cs.display !== 'inline')) out.push({ rule: 'text-spill', ...base, detail: `text runs ${Math.round(spill)} px out of its box` });
    }
  }

  function checkCards(out) {
    const W = innerWidth, H = innerHeight;
    const pops = [...document.querySelectorAll(POPUP_SEL)].filter((el) => vis(el) && !el.parentElement?.closest(POPUP_SEL));
    for (let i = 0; i < pops.length; i++) for (let j = i + 1; j < pops.length; j++) {
      const a = pops[i].getBoundingClientRect(), b = pops[j].getBoundingClientRect();
      const ix = Math.min(a.right, b.right) - Math.max(a.left, b.left), iy = Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top);
      if (ix > 8 && iy > 8) {
        const [p, q] = sig(pops[i]) < sig(pops[j]) ? [pops[i], pops[j]] : [pops[j], pops[i]];
        out.push({ rule: 'card-stack', sig: sig(p), label: label(p), lsig: labelSig(p).slice(0, 16), owner: owner(p), box: boxOf(p.getBoundingClientRect()), other: { sig: sig(q), box: boxOf(q.getBoundingClientRect()), label: label(q) }, pair: sig(q), detail: `${part(p)} and ${part(q)} show at once, ${Math.round(ix)} x ${Math.round(iy)} px on top of each other` });
      }
    }
    for (const p of new Set([...pops, ...document.querySelectorAll('#phone-sheet, #shop, .audio-mixer')])) {
      if (!vis(p) || p.closest('#audit-overlay')) continue;
      const r = p.getBoundingClientRect();
      if (r.right <= 0 || r.bottom <= 0 || r.left >= W || r.top >= H) continue;
      const off = Math.max(-r.left, -r.top, r.right - W, r.bottom - H);
      const clip = clipRect(p);
      if (off > 4 && !(clip && clip.scroller)) out.push({ rule: 'panel-offscreen', sig: sig(p), label: label(p).slice(0, 40), lsig: '', owner: owner(p), box: boxOf(r), html: shell(p), detail: `the panel runs ${Math.round(off)} px past the ${off === -r.left ? 'left' : off === -r.top ? 'top' : off === r.right - W ? 'right' : 'bottom'} edge` });
    }
    for (const p of pops) {
      /* ui/arrival-guard.js: a card that arrives inside a burst of presses lets taps through for up to 1.2 s on purpose
       * (so a mashing thumb does not answer it by accident); that is not a stuck card */
      if (p.matches('.card.guard') || p.closest('[data-arrival-guard]') || p.querySelector('[data-arrival-guard]')) continue;   // ui/cards.js guard: buttons off for GUARD_MS
      const btns = [...p.querySelectorAll('button, [role=button], a[href], [data-close]')].filter((b) => !b.disabled && vis(b));
      const reach = btns.filter((b) => { const r = b.getBoundingClientRect(); const x = r.left + r.width / 2, y = r.top + r.height / 2; return x >= 0 && y >= 0 && x < W && y < H && hits(b, x, y).ok; });
      const r = p.getBoundingClientRect();
      const modal = !!p.closest('#cards .backdrop:not(.corner), #pause');
      if (btns.length && !reach.length) {
        const b0 = btns[0].getBoundingClientRect(), bx = b0.left + b0.width / 2, by = b0.top + b0.height / 2;
        const over = bx >= 0 && by >= 0 && bx < W && by < H ? document.elementFromPoint(bx, by) : null;
        out.push({ rule: 'card-stuck', sig: sig(p), label: label(p), lsig: labelSig(p).slice(0, 16), owner: owner(p), box: boxOf(r), other: over ? { sig: sig(over), box: boxOf(over.getBoundingClientRect()), label: label(over) } : null, detail: `${btns.length} button(s), none on screen and free to tap${modal ? ' (it blocks the page)' : ''}${over ? `; a tap on "${label(btns[0]).slice(0, 24)}" lands on ${part(over)}${zchain(over)}` : '; they are off screen'}` });
      }
      else if (!btns.length && modal && (r.bottom > H + 2 || r.top < -2)) out.push({ rule: 'card-stuck', sig: sig(p), label: label(p), lsig: labelSig(p).slice(0, 16), owner: owner(p), box: boxOf(r), detail: 'blocks the page, taller than the screen, no button' });
    }
  }

  /** Pull to refresh: a drag down at the top of the page reloads it on a phone (and a run with it) unless the root stops
   *  overscroll (overscroll-behavior-y none or contain on html or body) or the touch under the finger cannot pan down.
   *  Checked at five points a thumb uses: the main button, the counter, the middle, the top bar, the tab bar. */
  function checkOverscroll(out) {
    const root = getComputedStyle(document.documentElement), body = getComputedStyle(document.body);
    if (root.overscrollBehaviorY === undefined) return;   // an engine without the property (this Windows WebKit): nothing to read
    if (/none|contain/.test(root.overscrollBehaviorY) || /none|contain/.test(body.overscrollBehaviorY)) return;
    const W = innerWidth, H = innerHeight;
    const pts = [['the main button', document.getElementById('btn')], ['the counter', document.getElementById('counter')], ['the middle', null], ['the top bar', document.getElementById('game-controls')], ['the tab bar', document.getElementById('phone-tabs')]];
    const open = [];
    for (const [name, el] of pts) {
      let x = W / 2, y = H / 2;
      if (el) { const r = el.getBoundingClientRect(); if (!r.width) continue; x = r.left + r.width / 2; y = r.top + r.height / 2; }
      const h = document.elementFromPoint(x, y);
      let ta = 'auto';
      for (let e = h; e; e = e.parentElement) { const t = getComputedStyle(e).touchAction; if (t && t !== 'auto') { ta = t; break; } }
      if (/auto|manipulation|pan-y|pan-down/.test(ta)) open.push(`${name} (touch-action ${ta})`);
    }
    if (open.length) out.push({ rule: 'overscroll', sig: 'html', label: '', lsig: '', owner: '', box: null, detail: `overscroll-behavior-y is ${root.overscrollBehaviorY} on html and ${body.overscrollBehaviorY} on body; a drag down can start on ${open.join(', ')}` });
  }

  /** Why one thing draws over another: the coverer's ancestors that set a z-index, up to the page. */
  function zchain(el) {
    const out = [];
    for (let e = el; e && e !== document.documentElement; e = e.parentElement) { const z = getComputedStyle(e).zIndex; if (z !== 'auto') out.push(`${part(e)} z ${z}`); }
    return out.length ? ` (stacking: ${out.slice(0, 4).join(' < ')})` : '';
  }

  /** What the player is looking at: open card, open sheet, ending. */
  function moment() {
    const card = [...document.querySelectorAll('#cards .backdrop:not([hidden]) .card')].find(vis);
    const pause = document.getElementById('pause');
    const sheet = document.documentElement.getAttribute('data-phone-sheet');
    const f = window.fuzz, s = f?.state;
    return {
      card: card ? (card.querySelector('h2, h3, .card-title')?.textContent || card.className).replace(/\s+/g, ' ').trim().slice(0, 40) : (pause && !pause.hidden ? 'Paused' : ''),
      sheet: sheet || '', ending: !!document.body.dataset.tcEnding || !!s?.ended,
      chapter: s ? Object.keys(s.picks || {}).filter((k) => s.picks[k]).length : 0, buys: s?.buys || 0,
      phone: document.documentElement.hasAttribute('data-phone-shell'), cockpit: document.documentElement.hasAttribute('data-phone-cockpit'),
    };
  }

  window.__audit = {
    setInsets(v) { inset = { ...inset, ...v }; },
    /** First half of the moves rule: remember where every tappable centre is now. */
    snap() {
      const m = new Map();
      for (const el of tappables()) { const r = el.getBoundingClientRect(); m.set(el, { x: r.left + r.width / 2, y: r.top + r.height / 2 }); const k = sig(el); const st = motion.get(k) || { seen: 0, moved: 0 }; st.seen++; motion.set(k, st); }
      pending = m; return m.size;
    },
    /** Second half, one step later: what moved under the finger. */
    moved() {
      const out = [];
      if (!pending) return out;
      for (const [el, p] of pending) {
        if (!el.isConnected || !vis(el) || isDrift(el)) continue;   // a bouncing word drifts by design
        const modal = document.querySelector(MODAL_SEL);
        if (modal && !modal.contains(el)) continue;   // behind a card the player must answer: not under a finger
        const r = el.getBoundingClientRect();
        const x = r.left + r.width / 2, y = r.top + r.height / 2, d = Math.hypot(x - p.x, y - p.y);
        if (d <= 8) continue;
        const k = sig(el), st = motion.get(k); if (st) st.moved++;
        if (p.x < 0 || p.y < 0 || p.x >= innerWidth || p.y >= innerHeight) continue;
        if (hits(el, p.x, p.y).ok) continue;     // grew or slid, but the finger is still on it
        const h = document.elementFromPoint(p.x, p.y);
        /* moving in a third or more of the steps it was seen in, over at least six: it moves by design (a word to catch, a
         * swinging arm); one entry as a moving target, not a thing shifting under the finger */
        const designed = st && st.seen >= 6 && st.moved / st.seen >= 0.33;
        out.push({ rule: designed ? 'moving-target' : 'moves', sig: sig(el), label: label(el), lsig: labelSig(el), owner: owner(el), box: boxOf(r), from: { x: Math.round(p.x), y: Math.round(p.y) }, other: h ? { sig: sig(h), box: boxOf(h.getBoundingClientRect()), label: label(h) } : null, detail: `moved ${Math.round(d)} px in 200 ms; the finger now lands on ${h ? part(h) : 'nothing'}` });
      }
      pending = null;
      return out;
    },
    check() {
      const out = [];
      const list = tappables();
      checkTaps(list, out);
      checkText(out);
      checkCards(out);
      checkOverscroll(out);
      const pops = [...document.querySelectorAll(POPUP_SEL)].filter((el) => vis(el)).length;
      return { moment: moment(), taps: list.length, pops, findings: out };
    },
    moment,
    /** Outline boxes for a picture: red = the finding, blue = the other thing. Removed by clear(). */
    outline(items) {
      this.clear();
      const o = document.createElement('div'); o.id = 'audit-overlay';
      o.style.cssText = 'position:fixed;inset:0;z-index:2147483647;pointer-events:none;';
      const box = (b, col, txt) => {
        if (!b) return;
        const d = document.createElement('div');
        d.style.cssText = `position:absolute;left:${b.x - 2}px;top:${b.y - 2}px;width:${b.w}px;height:${b.h}px;border:3px solid ${col};box-shadow:0 0 0 1px #fff,inset 0 0 0 1px #fff;background:${col}22;`;
        if (txt) { const t = document.createElement('span'); t.textContent = txt; t.style.cssText = `position:absolute;left:-3px;${b.y > 18 ? 'top:-17px' : 'bottom:-17px'};font:700 11px/14px system-ui,sans-serif;color:#fff;background:${col};padding:0 4px;white-space:nowrap;`; d.appendChild(t); }
        o.appendChild(d);
      };
      for (const it of items) {
        box(it.other?.box, '#1e6bff', it.rule === 'moves' ? 'under the finger now' : 'other');
        box(it.box, '#e0002a', it.rule);
        if (it.from) { const d = document.createElement('div'); d.style.cssText = `position:absolute;left:${it.from.x - 7}px;top:${it.from.y - 7}px;width:14px;height:14px;border-radius:50%;background:#e0002a;box-shadow:0 0 0 2px #fff;`; o.appendChild(d); }
        if (it.band) box(it.band, '#ff9d00', '');
      }
      if (inset.top) { const d = document.createElement('div'); d.style.cssText = `position:absolute;left:0;right:0;top:0;height:${inset.top}px;background:repeating-linear-gradient(45deg,#0004 0 6px,#0000 6px 12px);`; o.appendChild(d); }
      if (inset.bottom) { const d = document.createElement('div'); d.style.cssText = `position:absolute;left:0;right:0;bottom:0;height:${inset.bottom}px;background:repeating-linear-gradient(45deg,#0004 0 6px,#0000 6px 12px);`; o.appendChild(d); }
      document.body.appendChild(o);
      return 1;
    },
    clear() { document.getElementById('audit-overlay')?.remove(); return 1; },
  };
})();
