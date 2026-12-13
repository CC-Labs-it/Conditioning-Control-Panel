/* ui/unlocks/basics/trunk.js - the main path: forks stamp, Lucky Taps, the ticker, achievements, the ad banner,
 * glossy icons, spiral overlay, page tilt, the fake desktop, the warp and the Drop. */

import { moan } from '../moan.js';
import { critMult } from '../prestige/boosts.js';  // prestige hook (Renewal Sky, boosts lane)
import { mountCountUp } from '../../../sim/prestige-endings.js';  // prestige hook (Renewal Sky): Count Up ending, spirals pay more
import { DROP_WORDS, FAKE_DESKTOP, LUCKY_WORDS, THEMES, THEME_IDS, thoughtsFor } from '../../../data/content/index.js';
import { runThemes, themed } from '../../theme-text.js';
import { FORKS } from '../../../data/items.js';
import { SECOND_THEME } from './copy.js';
import { THEME_PALETTES } from '../../palette.js';
import { burst, btnCenter, chip, docOf, fresh, pop, sfx, spiralCanvas, squish } from './fx.js';
import { seatOff } from '../../live-budget.js';
import { THEME_TASTES } from '../theme-skins.js';
import { buttonImpulse, contactSparks } from './tap-feel.js';
import { setIconSet } from '../../icons.js';
import { capsFor, seatPool, STAND_IN_CSS } from '../../phone-caps.js';   // small on a phone: one ad strip drawn
import { mediaSlot, themeLists, themeNiche } from '../../screens.js';
import { mountPictureWall } from '../routes/slides.js';   // Wallpaper wears the Wall of Frames (T&C 1.0.1)
import { createTunnelGL, cssRgb, mixRgb } from './warp-tunnel.js';
import { HEAT, canvasDpr, fixOn, isLighter, isShmPaced } from '../../perf.js';
import { BURST_HOLD_MS, burstTiers, createTapWindow } from '../../../sim/tap-rate.js';
import { dueThisRun, meterMult, METER_CELLS } from '../../../sim/stickers.js';
import { STICKER_BY_ID } from '../../../data/content/stickers.js';
import { createStickerToasts } from './sticker-toast.js';   // the corner card for a sticker earned while playing
import { sellAllJoke, SELL_ALL_AD } from '../../sell-all.js';
import { pressStill } from '../../cockpit-rules.js';   // feedback round 1, item 3

/* A fork lands like a stamp: the choice crosses the middle of the screen. */
const stampFork = {
  mount(ctx) {
    if (!fresh(ctx)) return {};
    const lane = ctx.pick(ctx.item.id);
    const c = btnCenter(ctx);
    const label = FORKS[ctx.item.id]?.opts?.[lane]?.name || ctx.item.name;
    pop(ctx, ctx.bounds().w / 2, c.y, label, { size: 58, ms: 1400 });
    burst(ctx, c.x, c.y, { n: 24, reach: 190, size: 9, ms: 900 });
    sfx(ctx, 'sfx/unlock_card.mp3', 0.6);
    return {};
  },
};

const stageOf = (s) => (s.clock > 18 * 60000 ? 'late' : s.clock > 8 * 60000 ? 'mid' : 'early');

/** Pure (T&C 1.0.1): what the fake desktop (Wallpaper) wears. The run's own Wall of Frames when it has one (the desktop
 * never covers it), else its own picture wall whenever there are pictures to show, else the old spiral, which still steps
 * aside for a page-wide spiral elsewhere. */
/** Pure (T&C 1.0.1 follow-up): where the fake desktop's icon column sits, in px from the screen's left and bottom edges,
 * so it stays whole while Page Tilt leans the page `lean` degrees either way about its centre. A corner at (dx, dy) from
 * the centre moves by about dy * sin + dx * (1 - cos) toward the edge, so the column steps in by that much plus a margin. */
export function deskIconBox({ w = 1360, h = 800, lean = 2.2 } = {}) {
  const t = Math.max(0, lean) * Math.PI / 180, sin = Math.sin(t), cos = Math.cos(t);
  return {
    left: Math.ceil(10 + (h / 2) * sin + (w / 2) * (1 - cos)),
    bottom: Math.ceil(34 + (w / 2) * sin + (h / 2) * (1 - cos)),
  };
}

export function deskWear({ runWall = false, source = 'none', spiralElsewhere = false } = {}) {
  const ownWall = !runWall && source !== 'none';
  return { ownWall, spiral: !ownWall && !runWall && !spiralElsewhere };
}

export default {
  f1: stampFork, f2: stampFork, f3: stampFork, f4: stampFork, f5: stampFork,

  /* Lucky Taps: about one in twenty-five, never more than forty dry. Word on the button, what it paid, and a `lucky` event for others. */
  softw: {
    mount(ctx) {
      const el = ctx.button.el;
      let dry = 0, unhide = () => {};
      const word = (c) => {
        unhide();
        el.style.color = 'transparent';
        unhide = ctx.after(850, () => { el.style.color = ''; });
        pop(ctx, c.x, c.y, themed(runThemes(ctx.state), 'lucky', LUCKY_WORDS[Math.floor(ctx.rng() * LUCKY_WORDS.length)]), { color: 'var(--ink)', size: 28, ms: 900 });
      };
      ctx.on('tap', ({ x, y, auto }) => {
        dry += 1;
        if (ctx.rng() > 0.04 * critMult(ctx.prestige) && dry < 40) return;  // prestige hook: Crit Chance (active_3)
        dry = 0;
        const c = btnCenter(ctx);
        const at = x == null ? c : { x, y };
        const got = ctx.pay(ctx.rates().click * 7, 'lucky', at);
        word(c);
        ctx.float(c.x + c.w / 2 + 24, c.y - 12, `+${ctx.fmt(got)}`, 'color:var(--stamp);font-size:22px;font-weight:700;');
        if (!auto) buttonImpulse(ctx, 1.7, true);
        contactSparks(ctx, { ...at, auto }, true);
        sfx(ctx, 'sfx/chip_pop.mp3', 0.45);
        if (!auto) moan(ctx);
        ctx.emit('lucky', { x: at.x, y: at.y, auto });
      });
      if (fresh(ctx)) word(btnCenter(ctx));
      return { off() { el.style.color = ''; } };
    },
  },

  /* Scrolling Thoughts: a strip at the top that never stops losing its place. */
  ticker: {
    mount(ctx) {
      ctx.css(`#l-ticker { left: 0; right: var(--controls-clearance); top: 10px; height: 24px; line-height: 24px; background: var(--panel); border-top: 1px solid var(--line); border-bottom: 1px solid var(--line); -webkit-mask-image: linear-gradient(to right, transparent 0, #000 12%, #000 88%, transparent 100%); mask-image: linear-gradient(to right, transparent 0, #000 12%, #000 88%, transparent 100%); }`);
      let n = ctx.store.get('n') || 0;
      const next = () => {
        const st = ctx.state;
        const list = thoughtsFor({ stage: stageOf(st), routes: Object.values(st.picks), themes: [st.picks.f5].filter(Boolean) });
        // A shuffled walk through the list, stable for the run, so nothing repeats soon.
        ctx.say(list[(n * 37 + (st.seed % 97)) % list.length]);
        n += 1;
        ctx.store.set('n', n);
      };
      next();
      ctx.every(9000, next);
      ctx.stage.register(ctx.layer('ticker'));   // the strip fades with the cast (ui/stage.js)
      ctx.layer('ticker').classList.add('on');   // a phone gives the owned strip its own row under the controls (styles.css)
      /* #stage[data-ticker] says the same to the rules that move the stage (styles.css, ui/cockpit.js), so no rule on
       * #stage has to test its children; like the class, it stays for the page's life. */
      const strip = ctx.layer('ticker'), host = strip.parentElement;
      if (host?.id === 'stage' && !host.hasAttribute('data-ticker')) host.setAttribute('data-ticker', '');
      return {};
    },
  },

  /* Achievements: stars fly into a ten cell meter. Each full meter is +10% of everything, up to the old +30%.
     Every sticker also goes in the Sticker Book (life.stickers, sim/stickers.js), which keeps them across runs. */
  depth: {
    mount(ctx) {
      const earned = new Set((ctx.store.get('earned') || []).filter((id) => STICKER_BY_ID[id]));
      const tally = ctx.store.get('tally') || {};
      const note = (k, n = 1) => { tally[k] = (tally[k] || 0) + n; ctx.store.set('tally', tally); };
      const row = ctx.el('div', 'order:2;display:flex;gap:3px;margin-top:3px;', null, ctx.layer('meters'));
      const cells = Array.from({ length: 10 }, () => ctx.el('i', 'display:block;width:15px;height:9px;background:var(--panel-short);border:1px solid var(--line);transition:background .25s;', null, row));
      /* The Sticker Book's door (ui/sticker-book.js): a little book at the start of the meter; it hops after a new sticker. */
      const bookBtn = ctx.el('button', 'width:26px;height:26px;margin:-9px 2px 0 0;padding:0;border:0;background:none;cursor:pointer;pointer-events:auto;touch-action:manipulation;', null, row);
      bookBtn.type = 'button';
      bookBtn.title = 'Sticker Book';
      bookBtn.setAttribute('aria-label', 'Open the Sticker Book');
      const bookArt = ctx.el('img', 'width:100%;height:100%;object-fit:contain;pointer-events:none;', null, bookBtn);
      bookArt.alt = '';
      bookArt.src = 'assets/clipart/book.webp';
      row.prepend(bookBtn);
      bookBtn.addEventListener('click', () => ctx.emit('sticker-book'));
      const hop = () => { if (!ctx.gentle) ctx.anim(bookBtn, [{ transform: 'none' }, { transform: 'translateY(-6px) rotate(-10deg)', offset: 0.4 }, { transform: 'none' }], { duration: 450, iterations: 3, easing: 'ease-out' }); };
      const paint = () => { const on = earned.size % METER_CELLS; cells.forEach((c, i) => { c.style.background = i < on ? 'var(--stamp)' : 'var(--panel-short)'; }); };
      const mult = () => meterMult(earned.size);
      ctx.mod({ fps: (v) => v * mult(), click: (v) => v * mult() });
      paint();

      /* The corner card (sticker-toast.js, owner 2026-11-25). Only a sticker earned NOW gets a card, a chime and the
         host's `achievement` frame. The old queue replayed every sticker the run already had when the row was bought
         ("about 15 sec of pings"): those now go on the meter and in the book quietly, with one silent summary card. */
      const toasts = createStickerToasts(ctx, {
        onOpen: (id) => ctx.emit('sticker-book', { id }),   // a tap on the card opens the book on its sticker (owner 2026-11-29)
        onShow: () => {
          hop();
          const r = row.getBoundingClientRect();
          ctx.float(r.left + r.width / 2, r.top, '★', 'color:var(--stamp);font-size:20px;');
        },
      });
      /** Puts run stickers on this run's meter; answers true when a meter filled (+10%). */
      const onMeter = (list) => {
        const before = mult();
        for (const a of list) earned.add(a.id);
        ctx.store.set('earned', [...earned]);
        paint();
        return mult() > before;
      };
      const snap = () => { const st = ctx.state; return { taps: st.taps, buys: st.buys, total: st.total, clock: st.clock, picks: st.picks, owned: st.owned, tally }; };
      /* A first-ever sticker in this save tells the host, once, so it can reward it later (CONTRACT.md 1). */
      const earnedNow = (a, newInBook) => {
        if (newInBook) ctx.host?.('achievement', { id: a.id });
        toasts.add(a);
        ctx.emit('sticker-earned', { id: a.id });   // the top row's book door lights its red dot (ui/sticker-book.js)
      };
      ctx.on('wall', ({ corner, hits = 1 }) => { if (corner) note('corner', hits); });   // hits: a capped phone copy's whole hits
      ctx.on('golden', () => { note('golden'); ctx.stickers.note('golden'); });
      ctx.on('resume', () => { if (!tally.resume) ctx.stickers.note('wakeRuns'); note('resume'); });
      ctx.on('away', (d) => { if ((d?.ms || 0) >= 3600000) note('away1h'); });
      /* Games and cards report sticker progress: {key, n?, life?}. life = a lifetime counter (sim/stickers.js LIFE_TALLIES). */
      ctx.on('sticker', (d) => { if (typeof d?.key !== 'string') return; if (d.life) ctx.stickers.note(d.key, d.n || 1); else note(d.key, d.n || 1); });
      ctx.on('ad', (d) => { note('adclick'); if (d?.ccp) note('ccpclick'); });
      ctx.on('answer', () => note('answers'));
      ctx.on('refused', () => note('refusals'));
      /* Hidden speed tiers: only trusted manual presses on #btn (via 'hand'); auto, copies, keyboard and the right hand never count. */
      const speed = createTapWindow(BURST_HOLD_MS);
      ctx.on('tap', ({ via, t }) => {
        if (via !== 'hand' || !Number.isFinite(t)) return;
        speed.push(t);
        for (const tier of burstTiers(speed, t)) if (!tally[`tapburst${tier}`]) note(`tapburst${tier}`);
      });
      let idle = 0, lastTaps = ctx.state.taps;
      const check = () => {
        const st = ctx.state;
        if (st.taps !== lastTaps) { lastTaps = st.taps; idle = 0; }
        else { idle += 1; if (idle >= 30 && !tally.rest) { tally.rest = 30; } if (idle >= 120) tally.rest = 120; }
        const due = dueThisRun(snap(), ctx.life, earned);
        if (due.length) {
          const filled = onMeter(due);
          for (const a of due) earnedNow(a, ctx.stickers.earn(a.id));
          if (filled) {
            const r = row.getBoundingClientRect();
            sfx(ctx, 'sfx/rank_up.mp3', 0.6);
            pop(ctx, r.left + r.width / 2, r.bottom + 24, '+10%', { size: 30, ms: 1400 });
            burst(ctx, r.left + r.width / 2, r.top, { n: 18, reach: 90 });
          }
        }
        for (const id of ctx.stickers.sync()) if (STICKER_BY_ID[id]) earnedNow(STICKER_BY_ID[id], true);   // a lifetime sticker: sync() wrote the book
        toasts.pump();
      };
      /* Quietly, once, on every mount (the purchase, a reload, a loaded save): this run's stickers, what was already
         true when the row arrived, and what the save already earns (endings seen before the book existed) go on the
         meter and in the book without a card, a sound or a host frame each. Cards are for what happens while playing.
         Only the purchase itself says how many were waiting, on one silent card. */
      for (const id of earned) ctx.stickers.earn(id);
      const backlog = dueThisRun(snap(), ctx.life, earned);
      onMeter(backlog);
      for (const a of backlog) ctx.stickers.earn(a.id);
      const waiting = backlog.length + ctx.stickers.sync().length;
      if (waiting && fresh(ctx)) toasts.waiting(waiting);
      ctx.emit('sticker-earned', { n: waiting });   // the purchase unlocked the book: its top row door appears
      check();
      ctx.every(1000, check);
      return {};
    },
  },

  /* Ad Banner: rotates jokes and real cards. One payment per ad, for the player's own press. A real card links to the site. */
  banner: {
    mount(ctx) {
      ctx.css(`
.fz-ad { display: flex; align-items: center; gap: 8px; width: 100%; min-height: 46px; margin: 4px 0; padding: 4px 10px; background: #fffbe4; color: #16120c; border: 1px solid #000; text-align: left; font: 600 14px/1.15 "Segoe UI", system-ui, sans-serif; pointer-events: auto; touch-action: manipulation; }
.fz-ad u { flex: none; padding: 1px 4px; background: #f0c24b; color: #000; font-size: 10px; text-decoration: none; }
.fz-ad .t { flex: 1 1 auto; min-width: 0; }
.fz-ad .t small { display: block; font-weight: 400; font-size: 12px; opacity: .85; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.fz-ad .c { flex: none; padding: 4px 8px; background: #000; color: #fff; font-size: 12px; white-space: nowrap; }
.fz-ad.ccp { background: #2a0f22; color: #fff; }
.fz-ad.ccp .c { background: var(--accent); color: var(--niche-ink); }
.fz-ad.scam { background: #fff; color: #b00020; } .fz-ad.wellness { background: #e8f6ee; color: #114d33; } .fz-ad.pharma { background: #e7f1fb; color: #123a66; } .fz-ad.desperate { background: #ffe4dc; color: #6a1b00; } .fz-ad.corporate { background: #eceff3; color: #1d2733; } .fz-ad.local { background: #fff0f7; color: #7a0f4a; }
`);
      /* Phone caps (ui/phone-caps.js seatPool 'adBanners'): a small run on a phone draws ONE ad strip, this one or Second
       * Banner, whichever came first. The drawn one wears the count. Everywhere else it draws, exactly as before. */
      const caps = capsFor(ctx.state);
      if (caps) ctx.css(STAND_IN_CSS);
      let slot = null;
      const build = () => {
        slot = ctx.el('button', caps ? 'display:none;position:relative;' : 'display:none;', null, ctx.layer('banner'));
        slot.type = 'button';
        slot.addEventListener('click', press);
        show();
        return slot;
      };
      let ad = null, paid = false;
      const show = () => {
        if (!slot) return;
        ad = ctx.ads.next({ kind: 'banner' });
        paid = false;
        const doc = docOf(ctx);
        slot.className = `fz-ad ${ad.ccp ? 'ccp' : ad.tone || ''}`;
        slot.style.display = '';
        slot.replaceChildren();
        const u = doc.createElement('u'); u.textContent = 'AD';
        const t = doc.createElement('span'); t.className = 't'; t.textContent = ctx.brand.text(ad.headline || ad.text || '');
        const s = doc.createElement('small'); s.textContent = ctx.brand.text(ad.sub || ''); t.appendChild(s);
        const c = doc.createElement('span'); c.className = 'c'; c.textContent = ctx.brand.text(ad.cta || 'Look');
        slot.append(u, t, c);
        ctx.anim(slot, ctx.gentle ? [{ opacity: 0 }, { opacity: 1 }] : [{ transform: 'translateY(30px)', opacity: 0 }, { transform: 'none', opacity: 1 }], { duration: 350, easing: 'ease-out' });
      };
      const press = (e) => {
        if (!ad) return;
        if (!paid) {
          paid = true;
          ctx.pay(ctx.rates().fps * ctx.config.AD_CLICK_PAYS_SECONDS, 'ad', { x: e.clientX, y: e.clientY });
          sfx(ctx, 'sfx/dling.mp3', 0.5);
        }
        ctx.emit('ad', { ccp: !!ad.ccp, id: ad.id });
        if (ad.id === SELL_ALL_AD) sellAllJoke(ctx);   // display only: the wallet never changes
        if (ad.url) ctx.openAdLink(ad.url);
      };
      if (caps) { const seat = seatPool('adBanners', caps.adBanners).join({ draw: build }); ctx.cleanup(seat.leave); }
      else build();
      ctx.every(13000, show);
      ctx.on('ads', ({ jokesOff }) => { if (jokesOff && ad && !ad.ccp) show(); });
      return {};
    },
  },

  /* Glossy Icons: polish the objects themselves, keeping their transparent silhouettes. */
  glossy: {
    mount(ctx) {
      setIconSet('glossy');
      ctx.cleanup(() => setIconSet('plain'));
      if (fresh(ctx) && !ctx.gentle) {
        ctx.parts.shop.querySelectorAll('.row .ico').forEach((ic, i) => ctx.anim(ic, [{ transform: 'rotateY(90deg)' }, { transform: 'rotateY(0)' }], { duration: 360, delay: i * 80, fill: 'backwards' }));
      }
      return {};
    },
  },

  /* Second Theme: pick one other theme at the card. Its button and its button words come along, and a small frame shows
   * pictures asked for under that theme's name. The chip goes back to the card until a pick is made. */
  taste2: {
    mount(ctx) {
      let frame = null;
      const wearIt = (id) => {
        const t = THEME_TASTES[id];
        if (!t?.skin) return;
        if (t.css) ctx.css(t.css);
        ctx.button.skin(t.skin);
      };
      let visible = false;
      const showPicture = id => {
        if (!frame || !visible || ctx.paused || frame.box.ownerDocument.hidden || frame.busy) return;
        const niches = THEME_TASTES[id]?.niches || [id];
        frame.next(niches[Math.floor(ctx.rng() * niches.length)]);
      };
      const buildFrame = (id) => {
        const dock = ctx.dock({ edge: 'left', title: THEMES[id].label, width: 190, phone: { kind: 'passive', role: 'frame', aspect: 190 / 150, minW: 90 },   // phone cockpit: a picture frame
          onMin(hidden) {
            visible = !hidden;
            frame?.sync();
            if (!frame?.media) showPicture(id);
          } });
        visible = dock.dock?.visible !== false;
        const box = ctx.el('div', 'position:relative;width:100%;max-width:190px;height:150px;margin:0 auto;border:2px dashed var(--line);background:var(--panel);overflow:hidden;', null, dock);
        frame = mediaSlot(ctx, box, { kind: 'mixed', visible: () => visible });
        showPicture(id);
      };
      let ask = null;
      const apply = (id, arriving) => {
        ctx.store.set('theme', id);
        ctx.emit('taste2', { theme: id });
        wearIt(id);
        buildFrame(id);
        ask?.remove();
        if (arriving) {
          ctx.toast(SECOND_THEME.chosen.replace('{theme}', THEMES[id].label));
          const c = btnCenter(ctx);
          squish(ctx, ctx.button.el, 1.3);
          burst(ctx, c.x, c.y, { color: THEME_PALETTES[id]?.a, n: 18, reach: 110, size: 8 });
          sfx(ctx, 'sfx/ui_unlock.mp3', 0.5);
        }
      };
      const openCard = () => {
        const others = THEME_IDS.filter((id) => id !== ctx.pick('f5'));
        ctx.modal({ noDefault: true, title: SECOND_THEME.title, body: SECOND_THEME.ask, buttons: others.map((id) => ({ label: THEMES[id].label, css: `background:${THEME_PALETTES[id].a};color:${THEME_PALETTES[id].ink};border-color:${THEME_PALETTES[id].ink};font-weight:700;`, onPress: () => apply(id, true) })) });
      };
      const chosen = ctx.store.get('theme');
      if (chosen) apply(chosen, false);
      else {
        ask = chip(ctx, SECOND_THEME.chip, openCard);
        if (fresh(ctx)) openCard();
      }
      ctx.every(14000, () => { const id = ctx.store.get('theme'); if (id) showPicture(id); });
      ctx.on('pictures', () => { frame?.clear(); const id = ctx.store.get('theme'); if (id) showPicture(id); });
      ctx.on('lucky', () => {
        const id = ctx.store.get('theme');
        const list = id ? THEMES[id]?.buttonWords || [] : [];
        if (!list.length) return;
        const c = btnCenter(ctx);
        pop(ctx, c.x, c.y - c.h, list[Math.floor(ctx.rng() * list.length)], { size: 20, ms: 900 });
      });
      return { off() { frame = null; } };
    },
  },

  /* Spiral Overlay: faint, ignores the pointer. One still frame of the Loom, turned by the compositor. Owner 2026-11-08:
   * pictures stay in front of the spiral, so it sits in the wash layer (over the backdrop, under the picture screens,
   * the stage and the shop), never in the top layer. */
  overlay: {
    mount(ctx) {
      const sp = spiralCanvas(ctx, 'position:absolute;left:50%;top:50%;width:150vmax;height:150vmax;margin:-75vmax 0 0 -75vmax;opacity:0;pointer-events:none;', ctx.stage.holder('wash', 'spiral'), { px: 640, turnMs: 18000 });
      ctx.anim(sp.el, [{ opacity: 0 }, { opacity: 0.16 }], { duration: fresh(ctx) ? 1200 : 1, fill: 'forwards', easing: 'ease-in' });
      mountCountUp(ctx);  // prestige hook: Count Up ending (tr_end)
      return { off: sp.off };
    },
  },

  /* Page Tilt: the whole world leans, slowly. Wake Up and the cards stay outside it. Gentle: no lean at all. */
  takeover: {
    mount(ctx) {
      if (ctx.gentle) return {};
      const start = fresh(ctx) ? 0 : 1;
      // 84 steps of about 0.05 degrees: the eye cannot tell, and the whole page only recomposites a dozen times a second.
      const a = ctx.anim(ctx.world, [{ transform: 'rotate(-2.2deg)', easing: 'ease-in-out' }, { transform: 'rotate(2.2deg)' }], { duration: 7000, iterations: Infinity, direction: 'alternate', easing: 'steps(84, jump-none)', delay: start });
      if (isLighter() || isShmPaced()) a.pause();
      /* What the lean uncovers: the page itself (owner 2026-11-09, "extend the background": the old spiral-and-pictures wedge read
       * as a slice of something behind the page). The world stops clipping and carries an oversized copy of the body background,
       * so the backdrop turns with the page and still covers every corner of the viewport at the full lean (2.2 degrees needs
       * about 2% of the width; 10vmax is a wide margin). Layers keep their own clipping, so nothing inside them spills out. */
      ctx.css('#world{overflow:visible;background:inherit}');
      /* Hectic-run round (lever layerFit): the box stays at -10vmax, so the copied gradients sit exactly where they did, but
       * only 3vmax past the world edge is painted. At 2.2 degrees the screen's corners reach at most 1.92vmax past it
       * (long side / 2 x sin 2.2), so nothing that can show is cut, and the world's layer shrinks by the rest. */
      ctx.el('div', `position:absolute;inset:-10vmax;z-index:-1;pointer-events:none;background:inherit;${fixOn('layerFit') ? 'clip-path:inset(7vmax);' : ''}`, null, ctx.world);
      /* The theme backdrops (spirals, washes, galleries) live in the back and wash layers, which end at the viewport edge, so
       * the lean still showed a bare wedge at the top (owner 2026-11-10). Those two layers grow from their centre by exactly
       * what a 2.2 degree turn needs on this screen shape (cos + long/short * sin), a little over. Their children keep their
       * own positions inside the layer, so nothing is moved, only enlarged with it. */
      const grow = () => {
        const b = ctx.bounds(), r = Math.max(b.w, b.h) / Math.max(1, Math.min(b.w, b.h)), t = 2.2 * Math.PI / 180;
        return (Math.cos(t) + r * Math.sin(t) + 0.01).toFixed(3);
      };
      ctx.css(`#l-back,#l-wash{transform:scale(var(--tilt-grow,1.08));transform-origin:50% 50%;}`);
      const setGrow = () => docOf(ctx).documentElement.style.setProperty('--tilt-grow', grow());
      setGrow();
      const syncCalm = () => {
        if (ctx.gentle) a.cancel();
        else if (isLighter() || isShmPaced()) { if (a.playState === 'running') a.pause(); }
        else if (a.playState === 'paused') a.play();
      };
      ctx.every(1000, () => {
        syncCalm();
        setGrow();
      });
      const calmDoc = docOf(ctx);
      calmDoc?.addEventListener?.('fuzz:calm-change', syncCalm);
      ctx.cleanup(() => { calmDoc?.removeEventListener?.('fuzz:calm-change', syncCalm); calmDoc?.documentElement?.style?.removeProperty('--tilt-grow'); });
      return {};
    },
  },

  /* Wallpaper: a picture of a desktop behind the page, and a card that says plainly it is one. The real wallpaper is in the app.
   * T&C 1.0.1 (#tnc-feedback, owner 2026-12-02): the desktop was an opaque sheet laid over the back layer, so it hid the
   * Wall of Frames and the theme's backdrops and the upgrade took something away. Now it is the BOTTOM of the back layer and
   * wears the player's picture wall as its wallpaper: the Wall of Frames itself when the run has it (it stays where it is),
   * else the same wall built inside the desktop (slides.js mountPictureWall), whenever there are pictures to wear. With
   * empty frames it is the old spiral desktop. The icons and the taskbar sit just above the wall, under anything later. */
  wallpaper: {
    mount(ctx) {
      const desk = ctx.el('div', 'position:absolute;inset:0;overflow:hidden;background:var(--page);', null, 'back');
      const back = desk.parentNode;
      back.insertBefore(desk, back.firstChild);
      const wall = spiralCanvas(ctx, 'position:absolute;left:50%;top:50%;width:150vmax;height:150vmax;margin:-75vmax 0 0 -75vmax;opacity:.24;', desk, { px: 512, turnMs: 30000 });
      /* One page-wide spiral at a time: a second one under the first costs as much as anything on the page and shows as stripes. */
      const spiralElsewhere = () => ctx.has('e_spiral') || ctx.has('a_spiral') || ctx.pick('f5') === 'trance';
      /* The desktop's own chrome undoes Page Tilt's enlargement of the back layer (--tilt-grow, about 1.07 at 1360x800), so
       * the icon column sits on the screen and not past its left edge; deskIconBox keeps it inside the lean as well. The
       * taskbar bleeds past the screen so the lean never shows its end. */
      const chrome = ctx.el('div', 'position:absolute;inset:0;pointer-events:none;transform:scale(calc(1 / var(--tilt-grow, 1)));transform-origin:50% 50%;', null, 'back');
      const icons = ctx.el('div', 'position:absolute;left:10px;bottom:34px;display:flex;flex-direction:column;gap:10px;', null, chrome);
      icons.className = 'wp-icons';   // the phone cockpit hides them (ui/cockpit.js): the left edge there is the toy tags' column
      /* Each label on a small plate in the taskbar's colour, so it reads over any picture. Plain, nothing moves. */
      for (const name of FAKE_DESKTOP.icons) {
        const i = ctx.el('div', 'width:76px;text-align:center;', null, icons);
        ctx.el('div', 'width:30px;height:24px;margin:0 auto 3px;background:#fff;border:1px solid #333;border-radius:3px;box-shadow:0 1px 3px rgba(0,0,0,.45);', null, i);
        ctx.el('span', 'display:inline-block;max-width:76px;padding:1px 6px;border-radius:8px;background:rgba(27,34,48,.86);color:#fff;font:600 11px/1.3 Arial,Helvetica,sans-serif;', name, i);
      }
      ctx.el('div', 'position:absolute;left:-12vmax;right:-12vmax;bottom:-12vmax;height:calc(22px + 12vmax);background:#1b2230;', null, chrome);
      const placeIcons = () => {
        const { w, h } = ctx.bounds();
        const box = deskIconBox({ w, h, lean: ctx.has('takeover') && !ctx.gentle ? 2.2 : 0 });
        icons.style.left = box.left + 'px';
        icons.style.bottom = box.bottom + 'px';
      };
      placeIcons();
      ctx.every(1000, placeIcons);
      let pics = null;
      const wear = () => {
        const runWall = ctx.has('v_wall');
        const look = deskWear({ runWall, source: ctx.pictures.source, spiralElsewhere: spiralElsewhere() });
        if (look.ownWall && !pics) pics = mountPictureWall(ctx, desk);
        else if (!look.ownWall && pics) { pics.off(); pics = null; }
        wall.el.style.display = look.spiral ? '' : 'none';
        /* The desktop's icons and taskbar ride just above the Wall of Frames when the run has one, else above the desk. */
        const wallHost = runWall ? [...back.children].filter((e) => e.dataset.fzOwner === 'v_wall').pop() : null;
        const after = wallHost || desk;
        if (after.nextSibling !== chrome) after.after(chrome);
      };
      wear();
      ctx.on('buy', wear);
      ctx.on('pictures', wear);
      if (fresh(ctx)) {
        for (const el of [desk, chrome]) ctx.anim(el, [{ clipPath: 'inset(0 100% 0 0)' }, { clipPath: 'inset(0 0 0 0)' }], { duration: 900, easing: 'ease-in-out' });
        ctx.after(1100, () => ctx.modal({
          title: FAKE_DESKTOP.title,
          body: FAKE_DESKTOP.body,
          buttons: [
            { label: FAKE_DESKTOP.button, onPress: () => ctx.openLink('https://cclabs.app') },
            { label: FAKE_DESKTOP.close },
          ],
        }));
      }
      return { off() { wall.off?.(); pics?.off(); } };
    },
  },

  /* Warp Tunnel (owner 2026-11-08: the old bordered frames "read as just rectangles moving in"): a real tunnel behind the
   * page, one shader (warp-tunnel.js). Helical ribbons in the theme colours, rings rushing past, the far end open on the
   * button so the player falls toward it, and the desktop or spiral behind shows through the hole. Every manual press sends
   * a bright ring out of the far end and pushes the fall faster; about every 14 s the fall surges and the page dips inward.
   * The player's pictures fly past on the walls (DOM, so Scrolller works on the web). Decoration, no input, no pay.
   * Gentle or reduced motion: one still frame of the tunnel, no rings, no pictures, no dip. */
  tunnel: {
    mount(ctx) {
      const doc = docOf(ctx);
      const hole = ctx.el('div', 'position:absolute;inset:0;overflow:hidden;', null, 'back');
      const cv = ctx.el('canvas', 'position:absolute;inset:0;width:100%;height:100%;opacity:0;transition:opacity 1.6s ease-in;', null, hole);
      const gl = createTunnelGL(cv);
      const still = () => ctx.gentle || ctx.reduced;
      let paint = null;
      const colours = () => {
        const v = (n) => doc.defaultView.getComputedStyle(doc.documentElement).getPropertyValue(n).trim();
        const a = cssRgb(doc, v('--accent') || v('--niche') || '#ff69b4');
        const b = cssRgb(doc, v('--niche') || '#7b5cff');
        // light tiles = the accent lifted toward white, dark tiles = the niche well down, the far end near black
        paint = { a: mixRgb(a, [1, 1, 1], 0.18), b: mixRgb(b, [0, 0, 0], 0.62), d: mixRgb(b, [0, 0, 0], 0.9) };
      };
      colours();
      ctx.on('buy', colours);
      ctx.every(3000, colours);   // a theme pick or a Second Theme repaints the page; the tunnel follows within seconds
      /* Phone heat (ui/perf.js HEAT, 0 on a desktop): the backing goes through the phone pixel cap (canvasDpr), the
       * tunnel draws at most tunnelFps a second, and a still tunnel draws only when its size or colours change. */
      let drawn = '';
      const size = () => {
        const { w, h } = ctx.bounds();
        const lighter = isLighter();
        const px = HEAT.tunnelPx > 0 ? HEAT.tunnelPx * canvasDpr() : (lighter ? 0.35 : 0.5) * (doc.defaultView.devicePixelRatio || 1);
        const capW = lighter ? 480 : 768;
        const k = Math.min(px, capW / Math.max(1, w));   // half-ish resolution: soft walls, cheap
        const W = Math.max(64, Math.round(w * k)), H = Math.max(64, Math.round(h * k));
        if (cv.width !== W || cv.height !== H) { cv.width = W; cv.height = H; drawn = ''; }
      };
      size();
      const st = { t: 0, spin: 0, speed: 0.5, surge: 0, cx: 0.5, cy: 0.45, rings: [] };
      const aim = () => {
        const { w, h } = ctx.bounds();
        const c = btnCenter(ctx);
        return [Math.min(0.85, Math.max(0.15, c.x / w)), Math.min(0.8, Math.max(0.2, c.y / h))];
      };
      [st.cx, st.cy] = aim();
      const draw = () => gl?.draw({ ...st, ...paint, alpha: 1, rings: st.rings.map((r) => r.z) });
      const drawEvery = () => {
        const fps = HEAT.tunnelFps > 0 ? HEAT.tunnelFps : (isLighter() ? 10 : 15);
        return 1 / fps - 0.002;
      };
      let sinceDraw = Infinity;
      const drawDue = (dt) => { sinceDraw += dt; if (sinceDraw < drawEvery()) return false; sinceDraw = 0; return true; };
      if (gl) {
        ctx.after(30, () => { cv.style.opacity = '1'; });
        ctx.frame((dt) => {
          if (doc.hidden || ctx.paused || seatOff(cv)) return;   // phone/desktop budget: no seat or hidden, no paint
          size();
          if (still()) {
            st.rings.length = 0;
            const key = `${cv.width}x${cv.height} ${paint.a} ${paint.b} ${paint.d} ${st.t} ${st.cx} ${st.cy}`;
            if (key !== drawn) { drawn = key; draw(); }
            return;
          }
          drawn = '';
          const [ax, ay] = aim();
          st.cx += (ax - st.cx) * Math.min(1, dt * 2);
          st.cy += (ay - st.cy) * Math.min(1, dt * 2);
          st.surge = Math.max(0, st.surge - dt * 0.9);
          st.speed += (0.5 - st.speed) * Math.min(1, dt * 0.8);
          st.t += dt * (st.speed + st.surge * 1.6);
          st.spin += dt * 0.012;
          // a ring leaves the far end (big depth) and rushes out toward the screen edge (small depth)
          for (const r of st.rings) r.z -= dt * r.z * 1.7;
          st.rings = st.rings.filter((r) => r.z > 0.25);
          if (drawDue(dt)) draw();
        });
      }
      ctx.on('tap', ({ auto }) => {
        if (auto || still() || !gl || pressStill(docOf(ctx))) return;   // phone cockpit: the tunnel keeps its own pace
        st.speed = Math.min(1.6, st.speed + 0.12);
        if (st.rings.length < 4) st.rings.push({ z: 9 });
      });
      ctx.every(14000, () => {
        if (still() || !gl || isLighter() || isShmPaced()) return;
        st.surge = 1;
        ctx.anim(ctx.world, [{ scale: '1' }, { scale: '.988', offset: 0.35 }, { scale: '1' }], { duration: 1400, easing: 'ease-in-out' });
      });
      // The player's pictures pass on the walls: born small at the far end, out past the edge.
      ctx.every(4200, async () => {
        if (still() || !gl || isLighter() || isShmPaced()) return;
        const pic = await ctx.pictures.next({ niche: themeNiche(themeLists(ctx), 'pretty', ctx.rng), still: true, allowScrolller: true });
        if (!pic || !hole.isConnected) return;
        const { w, h } = ctx.bounds();
        const ox = st.cx * w, oy = st.cy * h, ang = Math.random() * Math.PI * 2, far = Math.hypot(w, h) * 0.62;
        const card = ctx.el('div', `position:absolute;left:${ox - 70}px;top:${oy - 50}px;width:140px;height:100px;border-radius:10px;background:center/cover no-repeat;box-shadow:0 0 24px color-mix(in srgb,var(--niche) 60%,transparent);opacity:0;pointer-events:none;`, null, hole);
        card.style.backgroundImage = `url("${pic.url}")`;
        const dx = Math.cos(ang) * far, dy = Math.sin(ang) * far, tilt = (Math.random() - 0.5) * 30;
        const a = ctx.anim(card, [
          { transform: `translate(0,0) scale(.06) rotate(${tilt}deg)`, opacity: 0 },
          { transform: `translate(${dx * 0.12}px,${dy * 0.12}px) scale(.3) rotate(${tilt}deg)`, opacity: 0.85, offset: 0.4 },
          { transform: `translate(${dx}px,${dy}px) scale(2.6) rotate(${tilt * 1.6}deg)`, opacity: 0.9 },
        ], { duration: 3200, easing: 'cubic-bezier(.55,0,.9,.6)' });
        a.finished.then(() => card.remove(), () => card.remove());
      });
      if (fresh(ctx) && !still()) {
        st.surge = 1.4;
        ctx.anim(ctx.parts.shop, [{ transform: 'scale(1.06)', opacity: 0.6 }, { transform: 'none', opacity: 1 }], { duration: 800, easing: 'ease-out' });
      }
      return { off() { gl?.dispose(); } };
    },
  },

  /* Drop: its show between the fade and the credits. One word at a time through the pink-white. */
  drop: {
    mount() { return {}; },
    ending(ctx) {
      return new Promise((done) => {
        const { w, h } = ctx.bounds();
        const list = DROP_WORDS.filter((_, i) => i < 2 || i % 3 === 0 || i === DROP_WORDS.length - 1);
        const GAP = 1500;
        list.forEach((d, i) => {
          ctx.after(500 + i * GAP, () => {
            pop(ctx, w / 2, h * 0.45, d.word, { color: 'color-mix(in srgb, var(--accent) 62%, #000)', size: 46, ms: GAP - 100, weight: 600, parent: 'ending' });
            if (d.clip) ctx.voice(d.clip, { gain: 0.7 });
          });
        });
        ctx.after(500 + list.length * GAP + 400, done);
      });
    },
  },
};

