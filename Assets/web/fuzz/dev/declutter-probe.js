/* dev/declutter-probe.js - injected by dev/screen-use.mjs when PROBE=1 (lane P of the Christmas update,
 * handoff-1216/tc-christmas/BRIEF.md item 6), never shipped to a player page. Reads only, apart from the counter's text
 * being hidden for one screenshot by window.__dc.hideDigits(true) and shown again by hideDigits(false).
 *
 *   window.__dc.probe()       what the late screen shows of the four decluttering rules:
 *     badges   every red badge drawn now (the tag badges, the strip dots, the Shop dot, the chevron dot, the pile's count,
 *              the NEW dot), with whether it reads as lit (red) or quiet
 *     quiz     the quiz card's box when it stands on the screen, and the toys on the glass it covers
 *     copies   the bouncing copies of the main button: how many, their opacity and size against the real button's
 *     counter  the glyph boxes of the counter's digits (client px) and their fill colours as rgb, the stroke
 *   window.__dc.hideDigits(on) the counter's text hidden (the heat canvas and the plate stay) for the backdrop shot */
(() => {
  const RED = (c) => c && c[3] > 0.5 && c[0] > 170 && c[1] < 120 && c[2] < 150;
  const g = document.createElement('canvas').getContext('2d', { willReadFrequently: true });
  /** Any CSS colour as [r, g, b, a] (0..255, a 0..1), through a canvas so color-mix and color() resolve. */
  function rgba(css) {
    if (!css || css === 'transparent') return [0, 0, 0, 0];
    g.clearRect(0, 0, 1, 1); g.fillStyle = '#000'; g.fillStyle = css; g.fillRect(0, 0, 1, 1);
    const d = g.getImageData(0, 0, 1, 1).data;
    return [d[0], d[1], d[2], +(d[3] / 255).toFixed(3)];
  }
  const vis = (el) => {
    if (!el?.getBoundingClientRect) return false;
    if (el.checkVisibility && !el.checkVisibility({ opacityProperty: true, visibilityProperty: true })) return false;
    const r = el.getBoundingClientRect();
    return r.width > 0.5 && r.height > 0.5 && r.right > 0 && r.bottom > 0 && r.left < innerWidth && r.top < innerHeight;
  };
  const box = (r) => ({ x: Math.round(r.left), y: Math.round(r.top), w: Math.round(r.width), h: Math.round(r.height) });
  const hits = (a, b) => a.x < b.x + b.w && b.x < a.x + a.w && a.y < b.y + b.h && b.y < a.y + a.h;
  const name = (el) => (el.id ? '#' + el.id : el.className && typeof el.className === 'string' ? '.' + el.className.trim().split(/\s+/).join('.') : el.tagName.toLowerCase());
  const owner = (el) => el.closest?.('[data-fz-owner]')?.dataset.fzOwner || '';

  function badges() {
    const out = [];
    const add = (el, kind, pseudo = null) => {
      if (!vis(el)) return;
      const cs = getComputedStyle(el, pseudo);
      if (pseudo && (cs.content === 'none' || cs.display === 'none')) return;
      const c = rgba(cs.backgroundColor);
      out.push({ kind, el: name(el) + (pseudo || ''), owner: owner(el), red: RED(c), bg: c, lit: el.hasAttribute('data-ck-lit'), box: box(el.getBoundingClientRect()) });
    };
    for (const b of document.querySelectorAll('.ck-tag.ready > .ck-badge')) add(b, 'tag');
    for (const d of document.querySelectorAll('#ck-pills .dk-ready:not([hidden])')) add(d, 'strip-dot');
    for (const c of document.querySelectorAll('#ck-pills .dk-chip.ck-ready')) add(c, 'strip-ready', '::before');
    const shop = document.querySelector('#ck-shop .ck-shop-dot:not([hidden])'); if (shop) add(shop, 'shop');
    const fold = document.querySelector('#audio-toggle.ck-fold-dot'); if (fold) add(fold, 'fold', '::after');
    const more = document.getElementById('ps-more'); if (more && !more.hidden) add(more, 'pile');
    for (const n of document.querySelectorAll('.ck-new')) add(n, 'new');
    return { n: out.length, red: out.filter((b) => b.red).length, list: out };
  }

  function quiz() {
    const q = document.querySelector('.xq-dock[data-pile-on]');
    const card = q && vis(q) ? box(q.getBoundingClientRect()) : null;
    const toys = [];
    for (const d of document.querySelectorAll('.dk[data-phone-kind]')) {
      const st = d.getAttribute('data-phone-state'), kind = d.getAttribute('data-phone-kind');
      if (!vis(d) || st === 'tag' || d.matches('.xq-dock')) continue;
      const b = box(d.getBoundingClientRect());
      toys.push({ owner: d.dataset.fzOwner || owner(d), kind, state: st, box: b, covered: !!card && hits(card, b) });
    }
    return { card, waiting: !!document.querySelector('.xq-dock[data-pile-wait] .xq'), toys, coveredToys: toys.filter((t) => t.covered && t.kind !== 'passive').map((t) => t.owner) };
  }

  function copies() {
    const btn = document.getElementById('btn');
    const b = btn ? btn.getBoundingClientRect() : null;
    const list = [...document.querySelectorAll('[data-stray]')].filter(vis);
    const op = (el) => { let o = 1; for (let n = el.firstElementChild || el; n && n !== document.documentElement; n = n.parentElement) o *= Number(getComputedStyle(n).opacity); return +o.toFixed(3); };
    return {
      n: list.length,
      button: b ? { ...box(b), opacity: op(btn) } : null,
      list: list.slice(0, 12).map((el) => { const r = el.getBoundingClientRect(); return { ...box(r), opacity: op(el), art: el.dataset.bounceArt || '', z: getComputedStyle(el).zIndex, tier: el.getAttribute('data-ck-tier') || '' }; }),
    };
  }

  /** The counter's text parts, each glyph box with its fill as rgb. */
  function counter() {
    const c = document.getElementById('counter');
    if (!c || !vis(c)) return null;
    const parts = [];
    const take = (el) => {
      if (!el || !vis(el)) return;
      const cs = getComputedStyle(el);
      const range = document.createRange(); range.selectNodeContents(el);
      for (const r of range.getClientRects()) if (r.width > 1 && r.height > 1) parts.push({ el: name(el), box: box(r), fill: rgba(cs.color), stroke: rgba(cs.webkitTextStrokeColor), strokeW: cs.webkitTextStrokeWidth, shadow: cs.textShadow.slice(0, 80) });
    };
    const roll = c.querySelector('#fz-roll');
    if (roll) for (const d of roll.querySelectorAll(':scope > .d, :scope > .c')) take(d);
    else take(document.getElementById('count'));
    take(document.getElementById('cur'));
    // a theme that shows words in place of the number (Bimbo's): whatever text the counter holds
    if (!parts.length) for (const el of c.querySelectorAll('*')) if (el.tagName !== 'CANVAS' && [...el.childNodes].some((n) => n.nodeType === 3 && n.data.trim())) take(el);
    const chain = [];
    for (let n = c; n && n !== document.documentElement; n = n.parentElement) { const cs = getComputedStyle(n); if (cs.opacity !== '1' || cs.filter !== 'none') chain.push({ el: name(n), opacity: cs.opacity, filter: cs.filter.slice(0, 60) }); }
    const cs = getComputedStyle(c);
    return { box: box(c.getBoundingClientRect()), heat: c.dataset.scoreHeat || '', bg: rgba(cs.backgroundColor), plate: c.hasAttribute('data-ck-plate') || null, chain, parts,
      theme: document.body.className.match(/\btheme-[\w-]+/g) || [], skin: document.getElementById('btn')?.dataset.skin || '' };
  }

  let hidden = null;
  function hideDigits(on) {
    if (on && !hidden) { hidden = document.createElement('style'); hidden.textContent = '#counter > :not(canvas), #counter #fz-roll * { visibility: hidden !important; } #counter { color: transparent !important; -webkit-text-stroke-color: transparent !important; text-shadow: none !important; }'; document.head.appendChild(hidden); }
    if (!on && hidden) { hidden.remove(); hidden = null; }
    return !!hidden;
  }

  window.__dc = { probe: () => ({ badges: badges(), quiz: quiz(), copies: copies(), counter: counter() }), hideDigits, rgba };
})();
