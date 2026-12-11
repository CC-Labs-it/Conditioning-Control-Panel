/* ============================================================================
 * engine/xr/ends/recapCard.js - the recap card in the world (game/xrEnds.js).
 *
 * Laid out like .cf-recap-card: the title, the stat lines, the Mirror (heading,
 * pick chips, haul and route), the payout block (tallying, then the XP and
 * emotes lines counting up, rank up, personal best), the two buttons, and the
 * plan row last. Every word comes from the overlays seam (game/overlays.js),
 * which hands over the very text the DOM card shows and the DOM's own render
 * functions for the count-ups, so nothing is re-derived here.
 *
 * Three kit panels on one pivot, so the moving parts never re-upload the big
 * one: the card (plate, words, buttons) is drawn when it opens and again only
 * when the payout or the plan makes it grow; the payout lines are a small panel
 * that counts on the caller's session frame clock with momentFeel's own curve
 * and length, their rows arriving one after another as staggerRows lays them
 * out (opacity only, no rise); the plan row is a small panel that fades in over
 * the DOM's 1.4 s. The card's own rows arrive together with the card's fade
 * (re-uploading a card this size every frame for the DOM's 1.5 s stagger would
 * cost the headset frames), under the lifting Surfacing, where the DOM's
 * stagger plays too.
 *
 * The card canvas is allocated for the tallest card the recap can become (four
 * payout rows and the plan row) and drawn from the top, growing down as the
 * payout and the plan arrive, the way the DOM card grows. Only the card panel
 * is a ray target: the plan link opens nothing in a headset and the payout
 * lines take no press.
 * ==========================================================================*/

import { RECAP, DESKTOP_ONLY } from './looks.js';
import { pressPaint } from './widgets.js';
import { countValue, easeOutCubic, rowDelay, RECAP_COUNT_MS, RECAP_ROW_MS } from '../../../game/momentFeel.js';

const q = (a) => Math.round(Math.max(0, Math.min(1, a)) * 50) / 50;   // alpha in 2 % steps: calm redraws
const DEG = Math.PI / 180;

/** Hang a pivot on a sphere round its parent's origin facing it (as panel.placeAt does), scaled to keep the design angle. */
export function placePivot(obj, { az = 0, el = 0, distanceM = 1.6 } = {}) {
  const d = Math.max(0.6, distanceM);
  const a = az * DEG, e = el * DEG;
  obj.position.set(d * Math.cos(e) * Math.sin(a), d * Math.sin(e), -d * Math.cos(e) * Math.cos(a));
  obj.rotation.order = 'YXZ';
  obj.rotation.set(e, -a, 0);
  obj.scale.set(d, d, d);   // the kit designs at 1 m (theme.js scaleForDistance)
  return obj;
}

/**
 * createRecapCard({ THREE, kit, view, now, createCanvas?, late?, renderOrder? })
 * view = the seam's 'recap' data { title, rows, tallying, again:{label,press}, surface:{label,press} }.
 * late = caught up from a snapshot (counts and fades already landed). Returns the card API; object3D is the pivot.
 */
export function createRecapCard({ THREE, kit, view, now = 0, createCanvas, late = false, renderOrder = 24 }) {
  const { createPanel, text, button, textPx, CSS_PX, fontOf, PX_PER_M } = kit;
  const px = (css) => Math.round(css * CSS_PX);
  const lineH = (deg) => Math.round(textPx(deg) * 1.45);
  const W = px(RECAP.widthCss);
  const PX = px(RECAP.padXCss), PY = px(RECAP.padYCss);
  const innerW = W - PX * 2;
  const gap = px(RECAP.rowGapCss);

  // ---- measuring (chips wrap like flex-wrap: wrap; justify-content: center) ----
  const scratch = createCanvas ? createCanvas(8, 8) : null;
  const sctx = scratch ? scratch.getContext('2d') : null;
  const measure = (s, deg, weight) => {
    if (!sctx) return String(s).length * textPx(deg) * 0.55;
    sctx.font = fontOf(textPx(deg), weight);
    return sctx.measureText(String(s)).width;
  };
  const chipH = lineH(RECAP.chipDeg) + px(2);
  const chipPadX = px(9), chipGap = px(5);
  function chipRows(chips) {
    const out = [];
    let cur = [], curW = 0;
    for (const c of chips) {
      const w = Math.min(innerW, Math.round(measure(c.text, RECAP.chipDeg, 700)) + chipPadX * 2);
      if (cur.length && curW + chipGap + w > innerW) { out.push({ items: cur, w: curW }); cur = []; curW = 0; }
      curW += (cur.length ? chipGap : 0) + w;
      cur.push({ ...c, w });
    }
    if (cur.length) out.push({ items: cur, w: curW });
    return out;
  }

  const rows = Array.isArray(view && view.rows) ? view.rows : [];
  let staticH = PY + lineH(RECAP.titleDeg) + px(RECAP.titleGapCss);
  const mirrorChips = [];
  for (const r of rows) {
    if (r.kind === 'mirror') {
      const cr = chipRows(r.chips || []);
      mirrorChips.push(cr);
      staticH += px(10) + px(10) + lineH(RECAP.mirrorHeadDeg) + cr.length * (chipH + chipGap) + px(6)
        + (r.lines || []).length * (lineH(RECAP.mirrorDeg) + px(4)) + px(8);
    } else {
      staticH += lineH(r.cls === 'cf-recap-score' ? RECAP.scoreDeg : RECAP.bodyDeg) + gap * 2;
    }
  }
  const payoutRowH = lineH(RECAP.bodyDeg) + gap;
  const payoutPad = px(10), payoutMargin = px(14);
  const payH = payoutRowH * RECAP.payoutRows;
  const btnH = lineH(RECAP.bodyDeg) + px(14);
  const planH = px(10) + lineH(RECAP.planLineDeg) + px(6) + lineH(RECAP.bodyDeg) + px(8);
  const maxH = staticH + payoutMargin + payoutPad * 2 + payH + px(4) + px(RECAP.buttonsTopCss) + btnH + px(14) + planH + PY;

  const pivot = new THREE.Group();
  pivot.name = 'xr-ends-recap';
  const panel = createPanel({ THREE, width: W, height: maxH, name: 'xr-ends-recap-card', background: null, maxHz: 10,
    createCanvas, renderOrder });
  const pay = createPanel({ THREE, width: innerW, height: payH, name: 'xr-ends-recap-payout', background: null, maxHz: 30,
    createCanvas, renderOrder: renderOrder + 1 });
  const planP = createPanel({ THREE, width: innerW, height: planH, name: 'xr-ends-recap-plan', background: null, maxHz: 20,
    createCanvas, renderOrder: renderOrder + 1 });
  const bw = px(RECAP.buttonWCss), bgap = px(RECAP.buttonGapCss);
  const btnP = createPanel({ THREE, width: bw * 2 + bgap, height: btnH, name: 'xr-ends-recap-buttons', background: null, maxHz: 20,
    createCanvas, renderOrder: renderOrder + 1 });
  pivot.add(panel.mesh); pivot.add(pay.mesh); pivot.add(planP.mesh); pivot.add(btnP.mesh);
  /** Put a small panel's centre at canvas row `top` of the card, a hair in front of it (pivot space, design metres). */
  const stack = (p, top) => { p.mesh.position.set(0, (maxH / 2 - (top + p.height / 2)) / PX_PER_M, 0.002); };

  // Words, rules and the plate never take the ray themselves (no hover redraws of the big card): the card's catch
  // target (bindRays below) keeps every press that misses a button off the game behind it.
  const inert = (widget) => { if (!widget.interactive) widget.hit = () => null; return widget; };
  const add = (p, widget) => p.add(inert(widget));

  // ---- the card ----
  const plate = add(panel, pressPaint({ x: 0, y: 0, w: W, h: maxH, key: 'plate:' + maxH,
    draw: (ctx, b) => kit.plate(ctx, b.x, b.y, b.w, b.h, { radius: RECAP.radiusCss * CSS_PX, fill: RECAP.bg, ring: RECAP.ring }) }));
  const rule = (y, color, key) => add(panel, pressPaint({ x: PX, y, w: innerW, h: Math.max(1, Math.round(CSS_PX)), key,
    draw: (ctx, b) => { ctx.fillStyle = color; ctx.fillRect(b.x, b.y, b.w, b.h); } }));

  let y = PY;
  add(panel, text({ x: PX, y, w: innerW, h: lineH(RECAP.titleDeg), text: view.title || '', size: RECAP.titleDeg, weight: 700,
    align: 'center', color: RECAP.text, letterSpacing: 0.06 }));
  y += lineH(RECAP.titleDeg) + px(RECAP.titleGapCss);
  let mi = 0;
  for (const r of rows) {
    if (r.kind === 'mirror') {
      y += px(10);
      rule(y, RECAP.mirrorRule, 'mirror');
      y += px(10);
      add(panel, text({ x: PX, y, w: innerW, h: lineH(RECAP.mirrorHeadDeg), text: r.head || '', size: RECAP.mirrorHeadDeg, weight: 700,
        align: 'center', color: RECAP.mirrorHead, letterSpacing: 0.2 }));
      y += lineH(RECAP.mirrorHeadDeg);
      for (const cr of mirrorChips[mi++] || []) {
        let x = PX + (innerW - cr.w) / 2;
        for (const c of cr.items) {
          const look = c.curse ? RECAP.chipCurse : c.toy ? RECAP.chipToy : RECAP.chip;
          add(panel, text({ x, y, w: c.w, h: chipH, text: c.text, size: RECAP.chipDeg, weight: 700, align: 'center', color: look.color,
            bg: look.bg, ring: look.ring, radius: 999, padX: 9 }));
          x += c.w + chipGap;
        }
        y += chipH + chipGap;
      }
      y += px(6);
      for (const ln of r.lines || []) {
        add(panel, text({ x: PX, y, w: innerW, h: lineH(RECAP.mirrorDeg), text: ln, size: RECAP.mirrorDeg, weight: 400, align: 'center',
          color: RECAP.mirrorText }));
        y += lineH(RECAP.mirrorDeg) + px(4);
      }
      y += px(8);
    } else {
      const score = r.cls === 'cf-recap-score';
      const deg = score ? RECAP.scoreDeg : RECAP.bodyDeg;
      y += gap;
      add(panel, text({ x: PX, y, w: innerW, h: lineH(deg), text: r.text || '', size: deg, weight: score ? 800 : 400, align: 'center',
        color: r.cls === 'cf-recap-page' ? RECAP.page : RECAP.text, alpha: score ? 1 : 0.9 }));
      y += lineH(deg) + gap;
    }
  }
  const staticEnd = y;

  // the payout block's two rules (.cf-recap-payout border-top / -bottom), laid out by relayout
  const ruleH = Math.max(1, Math.round(CSS_PX));
  const payTop = rule(0, RECAP.payoutRule, 'payTop');
  const payBottom = rule(0, RECAP.payoutRule, 'payBottom');
  const tallying = add(panel, text({ x: PX, y: 0, w: innerW, h: lineH(RECAP.bodyDeg), text: view.tallying || '', size: RECAP.bodyDeg,
    weight: 400, align: 'center', color: RECAP.payout, alpha: 0.9 }));
  const planRule = rule(0, RECAP.planRule, 'planRule');
  planRule.set({ visible: false });

  // the two buttons ride their own small panel, so a hover or a press redraws only them
  const again = btnP.add(button({ x: 0, y: 0, w: bw, h: btnH, label: (view.again && view.again.label) || '',
    primary: true, onPress: () => { if (view.again && view.again.press) view.again.press(); } }));
  const leave = btnP.add(button({ x: bw + bgap, y: 0, w: bw, h: btnH, label: (view.surface && view.surface.label) || '',
    onPress: () => { if (view.surface && view.surface.press) view.surface.press(); } }));

  // ---- the payout lines (their own small panel) ----
  const payoutSlots = [];
  for (let i = 0; i < RECAP.payoutRows; i++) {
    payoutSlots.push(add(pay, text({ x: 0, y: i * payoutRowH, w: innerW, h: lineH(RECAP.bodyDeg), text: '', size: RECAP.bodyDeg,
      weight: 400, align: 'center', color: RECAP.payout, alpha: 0, visible: false })));
  }

  // ---- the plan row (its own small panel): drawn as the DOM's ghost link, opening nothing, saying where to go ----
  let py = px(10);
  const planLine = add(planP, text({ x: 0, y: py, w: innerW, h: lineH(RECAP.planLineDeg), text: '', size: RECAP.planLineDeg, weight: 400,
    align: 'center', color: RECAP.text, alpha: 0.75 }));
  py += lineH(RECAP.planLineDeg) + px(6);
  const planLink = add(planP, text({ x: 0, y: py, w: innerW, h: lineH(RECAP.bodyDeg), text: '', size: RECAP.bodyDeg, weight: 600,
    align: 'center', color: RECAP.ghost.color, ring: RECAP.ghost.ring, radius: 999, padX: 20 }));
  const planPrice = add(planP, text({ x: 0, y: py, w: 10, h: lineH(RECAP.planPriceDeg), text: '', size: RECAP.planPriceDeg,
    weight: 400, align: 'left', color: RECAP.text, alpha: 0.6, visible: false }));

  // ---- state ----
  let payout = null;         // { rows, at, late }
  let plan = null;           // { view, at, late }
  let usedH = maxH;
  let opacity = 0;
  let removeCatch = null;
  function unbindRays() {
    btnP.unbindRays();
    if (removeCatch) { try { removeCatch(); } catch (e) { /* ignore */ } }
    removeCatch = null;
  }

  function relayout() {
    let yy = staticEnd + payoutMargin;
    const n = payout ? Math.min(RECAP.payoutRows, payout.rows.length) : 0;
    const inner = Math.max(payoutRowH * Math.max(1, n), Math.round(textPx(RECAP.bodyDeg) * 2));
    payTop.set({ y: yy });
    tallying.set({ y: yy + payoutPad + (inner - lineH(RECAP.bodyDeg)) / 2, visible: !payout });
    stack(pay, yy + payoutPad);
    yy += payoutPad * 2 + inner;
    payBottom.set({ y: yy - ruleH });
    yy += px(4) + px(RECAP.buttonsTopCss);
    stack(btnP, yy);
    yy += btnH;
    if (plan) {
      yy += px(14);
      planRule.set({ y: yy, visible: true });
      stack(planP, yy);
      yy += planH;
    }
    usedH = yy + PY;
    plate.set({ h: usedH, key: `plate:${usedH}` });
  }
  relayout();

  function rowText(r, elapsed) {
    if (r.total == null || typeof r.render !== 'function') return r.text || r.final || '';
    const u = (elapsed - (r.delay || 0)) / RECAP_COUNT_MS;
    if (u >= 1) return r.final != null ? r.final : r.render(r.total);
    try { return r.render(countValue(r.total, Math.max(0, u))); } catch (e) { return r.final || ''; }
  }

  /** The payout arrives (the seam's 'payout' rows). late = caught up from a snapshot: final text at once. */
  function setPayout(rowsIn, at, lateIn = false) {
    payout = { rows: Array.isArray(rowsIn) ? rowsIn.slice(0, RECAP.payoutRows) : [], at, late: !!(lateIn || late) };
    for (let i = 0; i < payoutSlots.length; i++) {
      const r = payout.rows[i];
      if (!r) { payoutSlots[i].set({ visible: false, text: '' }); continue; }
      const rank = r.cls === 'cf-recap-rankup';
      payoutSlots[i].set({ visible: true, color: rank ? RECAP.rankup : RECAP.payout, weight: rank ? 800 : 400,
        letterSpacing: rank ? 0.1 : 0, text: rowText(r, payout.late ? Infinity : 0), alpha: payout.late ? 1 : 0 });
    }
    relayout();
  }

  /** The plan row arrives (the seam's 'plan' data: line, label, price). */
  function setPlan(v, at, lateIn = false) {
    if (!v) return;
    plan = { view: v, at, late: !!(lateIn || late) };
    planLine.set({ text: v.line || '' });
    const label = `${v.label || ''} · ${DESKTOP_ONLY}`;
    const lw = Math.min(innerW, Math.round(measure(label, RECAP.bodyDeg, 600)) + px(40));
    const price = v.price || '';
    const pw = price ? Math.round(measure(price, RECAP.planPriceDeg, 400)) + px(4) : 0;
    const rowW = lw + (price ? px(12) + pw : 0);
    const x0 = Math.max(0, (innerW - rowW) / 2);
    planLink.set({ x: x0, w: lw, text: label });
    planPrice.set({ x: x0 + lw + px(12), w: pw, text: price, visible: !!price });
    relayout();
  }

  function planAlpha(t) { return plan ? (plan.late ? 1 : easeOutCubic((t - plan.at) / RECAP.planFadeMs)) : 0; }

  /** One frame on the session clock (ms). Returns true while anything is still moving. */
  function update(t) {
    let moving = false;
    if (payout) {
      const since = t - payout.at;
      payout.rows.forEach((r, i) => {
        const u = (since - rowDelay(i, 0)) / RECAP_ROW_MS;
        const a = payout.late ? 1 : (u <= 0 ? 0 : u >= 1 ? 1 : easeOutCubic(u));
        if (a < 1) moving = true;
        if (!payout.late && r.total != null && since - (r.delay || 0) < RECAP_COUNT_MS) moving = true;
        payoutSlots[i].set({ alpha: q(a), text: rowText(r, payout.late ? Infinity : since) });
      });
    }
    const pa = planAlpha(t);
    if (plan && pa < 1) moving = true;
    planP.setOpacity(opacity * pa);
    panel.update(t); pay.update(t); planP.update(t); btnP.update(t);
    return moving;
  }

  function setOpacity(a) {
    opacity = Math.max(0, Math.min(1, Number(a) || 0));
    panel.setOpacity(opacity);
    pay.setOpacity(opacity);
    btnP.setOpacity(opacity);
    planP.setOpacity(opacity * planAlpha(lastT));
  }
  let lastT = now;
  const updateTracked = (t) => { lastT = t; return update(t); };

  return {
    object3D: pivot, panel, payPanel: pay, planPanel: planP, btnPanel: btnP,
    /** Take the ray: the buttons through the kit, and the card itself as a catch that keeps every other press on
     *  it (the invisible DOM recap still sits behind it on the flat page the game's pointer routing reads). */
    bindRays(xr) {
      unbindRays();
      btnP.bindRays(xr);
      if (xr && typeof xr.addRayTarget === 'function') {
        removeCatch = xr.addRayTarget({ object3D: panel.mesh, onRay: (evt) => (evt && (evt.phase === 'down' || evt.phase === 'up')) && panel.mesh.visible });
      }
    },
    unbindRays,
    get usedHeight() { return usedH; },
    get height() { return maxH; },
    widgets: { plate, again, leave, tallying, payoutSlots, planLine, planLink, planPrice },
    setPayout, setPlan, update: updateTracked, setOpacity,
    dispose() {
      unbindRays();
      panel.dispose(); pay.dispose(); planP.dispose(); btnP.dispose();
      if (pivot.parent) pivot.parent.remove(pivot);
    },
  };
}
