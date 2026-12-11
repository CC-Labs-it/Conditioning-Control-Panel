/* ============================================================================
 * overlays.js - the run's overlay screens: the 3·2·1·GO countdown, the boon
 * DRAFT table on every loop boundary (pick a mantra / accept a sin / resist
 * for +1 resistance, with the Taking Chances reroll and the WPF auto-resume
 * countdown), the post-pick "Ready? -> GO!" beat, and the results recap with
 * the payout lines that arrive over the bridge as payout-result.
 * ==========================================================================*/

import { artBase } from '../shared/artBase.js';

import { createMomentFeel } from './momentFeel.js';
import { planRowFor, buildPlanRow, postFunnel, PLAN_FEATURE, PLAN_ROW_DELAY_MS } from './planCard.js';
import { isHosted } from '../bridge.js';

const ART = artBase();

// ---- the headset seam (VR wave 4), for the post-draft "Ready? :3 -> GO!" beat only ----
// The headset HUD hears 3 2 1 GO through 'dtrh:feel' count events, but the
// Ready beat sends none (and must not: a count event would ring the GO chord a
// second time in the desktop app). So ov.observe(fn) hears (type, data) for it
// alone: 'open' { surface: 'ready', text: 'Ready? :3' }, 'change' { text: 'GO!',
// go: true }, then 'close'; ov.snapshot() lists it while it is up. It records
// and forwards only; inside the desktop app (isHosted) the headset module is
// never loaded.
let liveOverlays = null;
const overlayListeners = new Set();
/** Hear the live run overlays now (if they exist) and whenever they are built or disposed (null). */
export function onOverlays(fn) {
  overlayListeners.add(fn);
  if (liveOverlays) { try { fn(liveOverlays); } catch (e) { /* ignore */ } }
  return () => overlayListeners.delete(fn);
}
function announceOverlays(o) {
  liveOverlays = o;
  for (const fn of overlayListeners) { try { fn(o); } catch (e) { /* a listener must never break the overlays */ } }
}
let headsetVoiceLoad = null;
function loadHeadsetVoice() {
  if (isHosted || headsetVoiceLoad) return;
  headsetVoiceLoad = import('./xrVoice.js').then((m) => m.autoInstall()).catch(() => null);
}

export function createOverlays(hud) {
  const watchers = new Set();
  let ready = null;   // the headset seam's copy of the Ready beat while it is up
  const tell = (type, data) => {
    if (!watchers.size) return;
    for (const fn of watchers) { try { fn(type, data); } catch (e) { /* a watcher must never break the overlays */ } }
  };
  const readyShows = (text, go) => {
    const type = ready ? 'change' : 'open';
    ready = { surface: 'ready', text, go };
    tell(type, { ...ready });
  };
  const readyEnds = () => { if (ready) { ready = null; tell('close', { surface: 'ready' }); } };
  // Feel wave 2: the countdown breath, recap stagger + count-up, edge bloom (game/momentFeel.js).
  const mf = createMomentFeel(hud);
  /** One countdown beat: the eased breath, or the stock CSS beat when the page cannot animate. */
  const beatNum = (go, ms) => {
    cdNum.classList.remove('is-beat');
    if (mf.beat(cdNum, { go, ms })) return;
    void cdNum.offsetWidth;
    cdNum.classList.add('is-beat');
  };
  // ---- countdown ----
  const cd = document.createElement('div');
  cd.className = 'cf-overlay cf-countdown';
  cd.hidden = true;
  hud.appendChild(cd);
  const cdNum = document.createElement('div');
  cdNum.className = 'cf-countdown-num';
  cd.appendChild(cdNum);
  let cdTimers = [];
  const clearCd = () => { for (const t of cdTimers) clearTimeout(t); cdTimers = []; readyEnds(); };

  /** 3 · 2 · 1 · GO! (or a short lone GO! on restart). onTick fires per beat
   * (the host plays countdown_tick), onGo when the run should begin. */
  function showCountdown({ short = false, onTick, onGo }) {
    clearCd();
    cd.hidden = false;
    const beats = short ? ['GO!'] : ['3', '2', '1', 'GO!'];
    beats.forEach((b, i) => {
      cdTimers.push(window.setTimeout(() => {
        cdNum.textContent = b;
        cdNum.classList.toggle('is-go', b === 'GO!');
        beatNum(b === 'GO!', b === 'GO!' ? (short ? 450 : 650) : undefined);
        if (onTick) onTick(b);
        if (b === 'GO!') {
          cdTimers.push(window.setTimeout(() => { cd.hidden = true; if (onGo) onGo(); }, short ? 450 : 650));
        }
      }, i * 1000));
    });
  }

  /** RETIRED closing beat (3 · 2 · 1, then onDone): replaced by the Surfacing -
   * showSurfaceWash below + chaosRun's tickSurfacing ramps. Kept callable. */
  function showFinishCountdown(onDone, { onTick } = {}) {
    clearCd();
    cd.hidden = false;
    cdNum.classList.remove('is-go');
    const beats = ['3', '2', '1'];
    beats.forEach((b, i) => {
      cdTimers.push(window.setTimeout(() => {
        cdNum.textContent = b;
        beatNum(false);
        if (onTick) onTick(b);
      }, i * 1000));
    });
    cdTimers.push(window.setTimeout(() => { cd.hidden = true; if (onDone) onDone(); }, beats.length * 1000));
  }

  /** The post-draft beat: "Ready? :3" then a GO! flash, then resume. */
  function showReadyGo(onResume, { onTick } = {}) {
    clearCd();
    cd.hidden = false;
    cdNum.classList.remove('is-go');
    cdNum.textContent = 'Ready? :3';
    beatNum(false);
    readyShows('Ready? :3', false);
    if (onTick) onTick('ready');
    cdTimers.push(window.setTimeout(() => {
      cdNum.textContent = 'GO!';
      cdNum.classList.add('is-go');
      beatNum(true, 450);
      readyShows('GO!', true);
      if (onTick) onTick('GO!');
      cdTimers.push(window.setTimeout(() => { cd.hidden = true; readyEnds(); if (onResume) onResume(); }, 450));
    }, 900));
  }

  // ---- surface wash (the run's diegetic close) ----
  // A soft white-out that replaces the finish 3·2·1: the world bleaches over
  // inMs, onPeak fires under full white (endRun -> the recap renders beneath
  // it), then the white lifts over outMs and the recap is simply... there.
  const wash = document.createElement('div');
  wash.className = 'cf-surface-wash';
  wash.hidden = true;
  hud.appendChild(wash);
  let washTimers = [];
  const clearWashTimers = () => { for (const t of washTimers) clearTimeout(t); washTimers = []; };

  // ---- the headset seam for the run's ends (VR wave 5) ----
  // game/xrEnds.js draws the Surfacing wash, the recap card (payout and plan row
  // included), the edge bloom and the draft chrome in the world. It reads them
  // through ends.observe(fn), which hears (type, data) for 'wash' (phase in /
  // peak / out / done / cancel), 'draft' and 'draft-end' (the DOM fallback
  // table), 'recap', 'payout' and 'plan', each carrying the very text the DOM
  // element was given; ends.snapshot() catches a late watcher up. A press in the
  // headset clicks the DOM control itself, so the same listener runs. The seam
  // records and forwards only: it changes no DOM and no timing, and with nobody
  // watching each call costs one size check. onRunEnds (end of this file) hands
  // watchers the live seam; inside the desktop app the headset module is never loaded.
  const endsWatchers = new Set();
  const endsSeen = { wash: null, draft: null, recap: null, payout: null, plan: null };
  const tellEnds = (type, data) => {
    if (!endsWatchers.size) return;
    for (const fn of endsWatchers) { try { fn(type, data); } catch (e) { /* a watcher must never break the overlays */ } }
  };
  const endsWash = (d) => {
    endsSeen.wash = (d.phase === 'done' || d.phase === 'cancel') ? null : { ...(endsSeen.wash || {}), ...d, at: endsNow() };
    tellEnds('wash', d);
  };
  const ends = {
    observe(fn) {
      if (typeof fn !== 'function') return () => {};
      endsWatchers.add(fn);
      return () => endsWatchers.delete(fn);
    },
    /** What a watcher attaching mid-way needs; the recap and table only while their DOM is up. */
    snapshot() {
      const now = endsNow();
      const w = endsSeen.wash;
      const recapUp = ends.recapUp();
      return {
        wash: w ? { ...w, sinceMs: Math.max(0, now - w.at) } : null,
        draft: ends.draftUp() ? endsSeen.draft : null,
        recap: recapUp ? endsSeen.recap : null,
        payout: recapUp ? endsSeen.payout : null,
        plan: recapUp ? endsSeen.plan : null,
      };
    },
    recapUp: () => !rc.hidden && rc.isConnected !== false,
    draftUp: () => !dr.hidden && dr.isConnected !== false,
    /** False once these overlays were disposed (their elements left the page). */
    alive: () => wash.isConnected !== false,
    /** The in-tube draft's chrome roots (engine/boonPick.js and chaosRun's draft rooms put a .cf-boonpick in this hud). */
    draftChromes: () => (hud && hud.getElementsByClassName ? hud.getElementsByClassName('cf-boonpick') : []),
    /** The edge bloom (game/momentFeel.js observe). */
    observeMoments: (fn) => mf.observe(fn),
  };

  function showSurfaceWash(onPeak, { inMs = 3400, holdMs = 300, outMs = 1600 } = {}) {
    clearWashTimers();
    wash.hidden = false;
    wash.style.transition = 'none';
    wash.style.opacity = '0';
    void wash.offsetWidth;
    wash.style.transition = `opacity ${inMs}ms ease-in`;
    wash.style.opacity = '1';
    endsWash({ phase: 'in', inMs, holdMs, outMs });
    washTimers.push(window.setTimeout(() => {
      endsWash({ phase: 'peak' });
      if (onPeak) onPeak();
      washTimers.push(window.setTimeout(() => {
        wash.style.transition = `opacity ${outMs}ms ease-out`;
        wash.style.opacity = '0';
        endsWash({ phase: 'out', outMs });
        washTimers.push(window.setTimeout(() => { wash.hidden = true; endsWash({ phase: 'done' }); }, outMs + 80));
      }, holdMs));
    }, inMs));
  }

  /** Abort the wash (a run torn down mid-close must not leave the screen white
   * or fire a stale endRun from the pending peak timer). */
  function cancelSurfaceWash() {
    clearWashTimers();
    wash.style.transition = 'none';
    wash.style.opacity = '0';
    wash.hidden = true;
    if (endsSeen.wash) endsWash({ phase: 'cancel' });
  }

  // ---- boon draft table ----
  const dr = document.createElement('div');
  dr.className = 'cf-overlay cf-draft';
  dr.hidden = true;
  hud.appendChild(dr);
  let draftTimer = 0, draftCountdown = 0;

  function clearDraftTimers() {
    clearInterval(draftTimer);
    draftTimer = 0;
  }

  /** Deal the table: pick a card, take the SKIP (+1 resistance), or reroll
   * (Taking Chances). Untouched for autoResumeSec -> auto-resolve, so an
   * unattended run never freezes forever. allowSkip mirrors the draft_skip
   * reveal (run 3+): before it, there is no resist button and the timeout
   * PICKS a card for you instead of banking resistance. */
  function showDraft({ wave, options, autoResumeSec = 15, rerollsLeft = 0, allowSkip = true, onPick, onSkip, onReroll }) {
    clearDraftTimers();
    dr.innerHTML = '';
    dr.hidden = false;

    const card = document.createElement('div');
    card.className = 'cf-draft-card';
    dr.appendChild(card);

    const h = document.createElement('h2');
    h.textContent = `loop ${wave} clear — she offers`;
    card.appendChild(h);

    const row = document.createElement('div');
    row.className = 'cf-draft-row';
    card.appendChild(row);

    const finish = (fn, arg) => {
      clearDraftTimers();
      dr.hidden = true;
      if (endsSeen.draft) { endsSeen.draft = null; tellEnds('draft-end', {}); }
      if (fn) fn(arg);
    };

    // the headset seam: the table as the DOM shows it, each control pressed by clicking it
    let seamCards = [], rr = null, skip = null, auto = null;
    const tellDraft = () => {
      if (dr.hidden) return;
      endsSeen.draft = {
        title: h.textContent,
        options: seamCards.map(({ el, b, parts }) => ({
          id: b.id, curse: !!b.curse, duo: !!(b.requiresAny || b.requiresAll), rarity: (b.rarity || 'Common').toLowerCase(),
          art: `${ART}boons/${b.id}.png`, name: parts.name.textContent, desc: parts.desc.textContent,
          flavor: parts.flavor.textContent, tag: parts.tag.textContent, press: () => el.click(),
        })),
        reroll: rr && rr.isConnected ? { label: rr.textContent, enabled: !rr.disabled, press: () => rr.click() } : null,
        resist: skip ? { label: skip.textContent, enabled: true, press: () => skip.click() } : null,
        auto: auto ? auto.textContent : '',
      };
      tellEnds('draft', endsSeen.draft);
    };

    const renderOptions = (opts) => {
      row.innerHTML = '';
      seamCards = [];
      for (const b of opts) {
        const c = document.createElement('button');
        c.type = 'button';
        c.className = 'cf-boon' + (b.curse ? ' cf-boon--sin' : '')
          + (b.requiresAny || b.requiresAll ? ' cf-boon--duo' : '')
          + ` cf-boon--${(b.rarity || 'Common').toLowerCase()}`;
        const img = document.createElement('img');
        img.className = 'cf-boon-art';
        img.src = `${ART}boons/${b.id}.png`;
        img.alt = '';
        img.addEventListener('error', () => img.remove());
        const name = document.createElement('div');
        name.className = 'cf-boon-name';
        name.textContent = `${b.curse ? '☠ ' : '◈ '}${b.name}`;
        const desc = document.createElement('div');
        desc.className = 'cf-boon-desc';
        desc.textContent = b.desc;
        const flavor = document.createElement('div');
        flavor.className = 'cf-boon-flavor';
        flavor.textContent = b.flavor || '';
        const tag = document.createElement('div');
        tag.className = 'cf-boon-tag';
        tag.textContent = b.curse ? 'a sin' : (b.rarity || '').toLowerCase();
        c.append(img, name, desc, flavor, tag);
        c.addEventListener('click', () => finish(onPick, b));
        row.appendChild(c);
        seamCards.push({ el: c, b, parts: { name, desc, flavor, tag } });
      }
    };
    let currentOptions = options;
    renderOptions(currentOptions);

    const btns = document.createElement('div');
    btns.className = 'cf-draft-btns';
    card.appendChild(btns);

    if (rerollsLeft > 0 && onReroll) {
      rr = document.createElement('button');
      rr.type = 'button';
      rr.className = 'sf-btn';
      rr.textContent = `🎲 reroll (${rerollsLeft})`;
      rr.addEventListener('click', () => {
        const res = onReroll();
        if (!res) { rr.disabled = true; return; }
        currentOptions = res.options;
        renderOptions(currentOptions);
        rr.textContent = `🎲 reroll (${res.rerollsLeft})`;
        if (res.rerollsLeft <= 0) rr.remove();
      });
      rr.addEventListener('click', tellDraft);   // the headset seam hears the table after the reroll above ran
      btns.appendChild(rr);
    }

    if (allowSkip) {
      skip = document.createElement('button');
      skip.type = 'button';
      skip.className = 'sf-btn';
      skip.textContent = '♥ resist (+1 resistance)';
      skip.addEventListener('click', () => finish(onSkip, false));
      btns.appendChild(skip);
    }

    if (autoResumeSec > 0) {
      auto = document.createElement('div');
      auto.className = 'cf-draft-auto';
      card.appendChild(auto);
      draftCountdown = autoResumeSec;
      auto.textContent = `she chooses for you in ${draftCountdown}s`;
      draftTimer = window.setInterval(() => {
        draftCountdown--;
        if (draftCountdown <= 0) {
          // Skip revealed: she banks the resistance. Before that: she PICKS.
          if (allowSkip) finish(onSkip, true);
          else {
            const pick = currentOptions[(Math.random() * currentOptions.length) | 0];
            finish((b) => onPick(b, true), pick);
          }
          return;
        }
        auto.textContent = `she chooses for you in ${draftCountdown}s`;
        tellDraft();
      }, 1000);
    }
    tellDraft();
  }

  // ---- recap ----
  const rc = document.createElement('div');
  rc.className = 'cf-overlay cf-recap';
  rc.hidden = true;
  hud.appendChild(rc);
  const card = document.createElement('div');
  card.className = 'cf-recap-card';
  rc.appendChild(card);

  const DIFF_NAMES = { Easy: 'Gentle', Medium: 'Teasing', Hard: 'Relentless', Extreme: 'Inescapable' };
  let recapRows = [];   // the headset seam's copy of the card's rows, in order
  const line = (cls, text) => {
    const p = document.createElement('p');
    p.className = cls;
    p.textContent = text;
    card.appendChild(p);
    recapRows.push({ kind: 'line', cls, text: p.textContent });
    return p;
  };
  announceEnds(ends);   // here, once the table and the recap exist, so a watcher may read the snapshot at once

  let payoutSlot = null;
  let lastScore = 0;

  /** The recap shell goes up immediately with the run stats; the payout lines
   * fill in when the bridge answers run-ended with payout-result. */
  function showRecap(stats, { onAgain, onSurface }) {
    lastScore = stats.score;
    card.innerHTML = '';
    recapRows = [];
    const h = document.createElement('h2');
    h.textContent = 'you surface…';
    card.appendChild(h);
    line('cf-recap-score', `${Math.floor(stats.score).toLocaleString()} pts`);
    line('', `${DIFF_NAMES[stats.difficulty] || stats.difficulty} · ${stats.waveCount} loops · you sank ${Math.round(stats.depth).toLocaleString()} m`);
    // The Bottomless Fall: the run's headline is how many full I->IV laps you sank through.
    if (stats.endless) line('cf-recap-score', `∞ the bottomless fall — you reached depth ${(stats.endlessDepth || 0) + 1}`);
    line('', `best streak ×${Math.max(1, stats.bestCombo)} · ${stats.defused} snapped · ${stats.detonated} triggered`);
    // THE BIOMES: the route this fall took (one rolled place per room). When THE
    // COMPACT is owned the route moves into the mirror section below instead.
    if (!stats.compact && stats.biomes && stats.biomes.length) {
      line('', `the fall took you through ${stats.biomes.map((b) => `${b.glyph} ${b.name}`).join(' → ')}`);
    }
    if (stats.trickleDrops > 0) line('', `💧 drip feed gathered ${Math.floor(stats.trickleDrops)} ✦`);
    // THE PAPERWALL (Part 3): a torn Lookbook page pinned itself on the way up
    if (stats.pageTorn) line('cf-recap-page', '🗞 a page tore loose from her Lookbook — it’s pinned in THE BOUDOIR.');

    // THE COMPACT (crafted, Part 2): flip it open - picks, haul, route. Owners
    // only; without it the recap above is byte-identical to the shipped one.
    if (stats.compact) {
      const mirror = document.createElement('div');
      mirror.className = 'cf-recap-mirror';
      const mh = document.createElement('p');
      mh.className = 'cf-recap-mirror-h';
      mh.textContent = '— the mirror —';
      mirror.appendChild(mh);
      if (stats.picks && stats.picks.length) {
        const chips = document.createElement('div');
        chips.className = 'cf-recap-mirror-picks';
        for (const p of stats.picks) {
          const c = document.createElement('span');
          c.className = 'cf-recap-mirror-chip'
            + (p.curse ? ' is-curse' : '') + (p.toy ? ' is-toy' : '');
          c.textContent = `${p.glyph} ${p.name}`;
          chips.appendChild(c);
        }
        mirror.appendChild(chips);
      } else {
        const none = document.createElement('p');
        none.textContent = 'you took nothing. the mirror remembers that too.';
        mirror.appendChild(none);
      }
      if (stats.materials && stats.materials.length) {
        const haul = document.createElement('p');
        haul.textContent = 'the haul: ' + stats.materials.map((m) => `${m.glyph} ×${m.count}`).join(' · ');
        mirror.appendChild(haul);
      }
      if (stats.biomes && stats.biomes.length) {
        const route = document.createElement('p');
        route.textContent = `the route: ${stats.biomes.map((b) => `${b.glyph} ${b.name}`).join(' → ')}`;
        mirror.appendChild(route);
      }
      card.appendChild(mirror);
      recapRows.push({
        kind: 'mirror', head: mh.textContent,
        chips: (stats.picks || []).map((p) => ({ text: `${p.glyph} ${p.name}`, curse: !!p.curse, toy: !!p.toy })),
        lines: Array.from(mirror.children).filter((el) => el.tagName === 'P' && el !== mh).map((el) => el.textContent),
      });
    }
    payoutSlot = document.createElement('div');
    payoutSlot.className = 'cf-recap-payout';
    payoutSlot.textContent = 'tallying…';
    card.appendChild(payoutSlot);

    const row = document.createElement('div');
    row.className = 'cf-recap-btns';
    const again = document.createElement('button');
    again.type = 'button';
    again.className = 'sf-btn sf-btn-primary';
    again.textContent = 'fall again';
    again.addEventListener('click', onAgain);
    const leave = document.createElement('button');
    leave.type = 'button';
    leave.className = 'sf-btn';
    leave.textContent = 'wake up';
    leave.addEventListener('click', onSurface);
    row.append(again, leave);
    card.appendChild(row);
    rc.hidden = false;
    mf.staggerRows(card);
    endsSeen.recap = {
      title: h.textContent, rows: recapRows, tallying: payoutSlot.textContent,
      again: { label: again.textContent, press: () => again.click() },
      surface: { label: leave.textContent, press: () => leave.click() },
    };
    endsSeen.payout = null;
    endsSeen.plan = null;
    tellEnds('recap', endsSeen.recap);
  }

  function showPayout(p, opts) {
    if (!payoutSlot || rc.hidden) return;
    mf.finishCounts();
    payoutSlot.innerHTML = '';
    const l1 = document.createElement('p');
    // The payout counts up to the real figure (ease-out); the last frame is the exact shipped text.
    const skilled = p.skillMult > 1;
    const xpText = (v) => (skilled ? `+${Math.round(p.baseXp)} XP × ${p.skillMult.toFixed(1)} skills = ${v} XP` : `+${v} XP`);
    const xpTotal = Math.round(skilled ? p.finalXp : p.baseXp);
    mf.countUp(l1, xpTotal, xpText, xpText(xpTotal));
    payoutSlot.appendChild(l1);
    const seamRows = [{ cls: '', total: xpTotal, render: xpText, final: xpText(xpTotal), delay: 0 }];
    if (p.sparksEarned > 0) {
      const l2 = document.createElement('p');
      const sparkText = (v) => `+${v} ✦ emotes earned`;
      mf.countUp(l2, p.sparksEarned, sparkText, sparkText(p.sparksEarned), { delay: 180 });
      payoutSlot.appendChild(l2);
      seamRows.push({ cls: '', total: p.sparksEarned, render: sparkText, final: sparkText(p.sparksEarned), delay: 180 });
    }
    if (p.rankUp) {
      const l3 = document.createElement('p');
      l3.className = 'cf-recap-rankup';
      l3.textContent = `RANK UP — ${p.rankUp}`;
      payoutSlot.appendChild(l3);
      seamRows.push({ cls: l3.className, text: l3.textContent });
    }
    if (p.previousBest > 0 && lastScore > p.previousBest) {
      const l4 = document.createElement('p');
      l4.textContent = 'new personal best!';
      payoutSlot.appendChild(l4);
      seamRows.push({ cls: '', text: l4.textContent });
    }
    mf.staggerRows(payoutSlot, 0);   // the card is already up: the payout rows start at once, one after another
    showPlanRow(p, opts);
    endsSeen.payout = { rows: seamRows };
    tellEnds('payout', endsSeen.payout);
  }

  /* THE PLAN ROW (brief C10, game/planCard.js): a Daily Gift run's summary gets one calm line and one link,
   * last on the card, under the buttons. It waits for the payout rows to land and then only fades in. */
  let planTimer = 0;
  const clearPlan = () => { if (planTimer) { clearTimeout(planTimer); planTimer = 0; } };
  function showPlanRow(p, opts) {
    clearPlan();
    try {
      const row = planRowFor(p);
      if (!row || card.querySelector('.cf-recap-plan')) return;
      const box = buildPlanRow({ doc: document, row, plans: opts && opts.plans });
      card.appendChild(box);
      planTimer = setTimeout(() => {
        planTimer = 0;
        if (rc.hidden || !box.isConnected) return;
        box.classList.add('is-in');
        postFunnel('gate_shown', PLAN_FEATURE, row.key);
        endsSeen.plan = endsPlanView({ row, plans: opts && opts.plans });
        tellEnds('plan', endsSeen.plan);
      }, PLAN_ROW_DELAY_MS);
    } catch (e) { /* the summary stands without it */ }
  }

  const api = {
    showCountdown,
    showFinishCountdown,
    showReadyGo,
    hideCountdown() { clearCd(); cd.hidden = true; },
    showSurfaceWash,
    cancelSurfaceWash,
    showDraft,
    isDraftUp: () => !dr.hidden,
    showRecap,
    showPayout,
    hideRecap() { mf.finishCounts(); clearPlan(); rc.hidden = true; payoutSlot = null; },
    isRecapUp: () => !rc.hidden,
    dispose() {
      clearPlan(); clearCd(); clearDraftTimers(); clearWashTimers(); cd.remove(); dr.remove(); rc.remove(); wash.remove(); mf.dispose();
      watchers.clear();
      if (liveOverlays === api) announceOverlays(null);
    },
    /** The headset seam: fn(type, data) for the Ready beat only. Returns the unsubscribe. */
    observe(fn) {
      if (typeof fn !== 'function') return () => {};
      watchers.add(fn);
      return () => watchers.delete(fn);
    },
    /** The Ready beat while it is up, for a watcher attaching mid-beat. */
    snapshot() { return ready ? [{ ...ready }] : []; },
  };
  announceOverlays(api);
  loadHeadsetVoice();
  return api;
}

// ---- the headset seam for the run's ends (VR wave 5): who hears it, and the lazy load ----
// Kept at the end of the file, imports included (ES imports may sit anywhere at
// the top level), so it stays clear of the countdown seam other lanes add above.
// The headset module loads only on the web page with the browser stand-in host
// (host=web), never inside the desktop app.
import { isHosted as endsHosted, hostMode as endsHostMode } from '../bridge.js';
import { planRowView as endsPlanView } from './planCard.js';

const endsNow = () => (typeof performance !== 'undefined' && performance.now ? performance.now() : Date.now());
let liveEnds = null;
const endsListeners = new Set();
/** Hear the live run-ends seam now (if one exists) and whenever a new one is built. */
export function onRunEnds(fn) {
  endsListeners.add(fn);
  if (liveEnds) { try { fn(liveEnds); } catch (e) { /* ignore */ } }
  return () => endsListeners.delete(fn);
}
function announceEnds(s) {
  liveEnds = s;
  for (const fn of endsListeners) { try { fn(s); } catch (e) { /* a listener must never break the overlays */ } }
  loadHeadsetEnds();
}
let headsetEndsLoad = null;
function loadHeadsetEnds() {
  if (endsHosted || endsHostMode !== 'web' || headsetEndsLoad) return;
  headsetEndsLoad = import('./xrEnds.js').then((m) => m.autoInstall()).catch(() => null);
}
