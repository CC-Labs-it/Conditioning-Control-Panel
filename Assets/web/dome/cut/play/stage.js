/* ============================================================================
 * dome/cut/play/stage.js - the play lane's part of the PERFORMANCE (round 9,
 * lane STAGE: theater mode 'deeper', contract ROUND 9).
 *
 * The owner: "A custom Deeper version, based on the deeper scripts (we add
 * effects and change the hue, like when we play the level, but trying to
 * follow the deeper script with what we can)", then "we start with the real
 * deeper theater mode". In 'deeper' the room performs the catalogue track by
 * itself: cut.tick() steps cut.show and emits 'cue' and 'cueend'. Of the cues
 * this lane performs four (the words lane prints the long texts, the labels and
 * the say prompts; the sync, show and haze lanes move the room):
 *
 *   text     shorter than SHOW.printS: the dome's subliminal word carrying the
 *            author's text. Fast repeats keep their own short gap
 *            (STAGE.textGapS, not the bubble payload's 2.4 s, which merged them
 *            away): a text inside it waits for it, and only a third one
 *            inside the same gap is skipped.
 *   flash    one picture card comes out of the video so that it is whole at the
 *            cue's time (it leaves STAGE.flashLeadS before, read from cut.show
 *            ahead of the cue), holds to the cue's end and dissolves by itself
 *            the soft way an overdub card breaks. Never a target. At most
 *            STAGE.flashMax hold at once; one more is skipped.
 *   spiral   the Descent's near spiral for the band's authored length, rising
 *            over its ramp, its opacity held under THEATER.bandCap * k. A
 *            second band starting while one runs JOINS it (the spiral keeps
 *            turning and eases to the new strength) instead of a fade out and a
 *            fade in: one big effect at a time. It ends with a fade on its last
 *            'cueend', and on a seek.
 *   glitch   (round 11) the HEADS UP PICTURE, the glitch bubble's own effect: a
 *            Scrolller picture laid over the view for the entry's span, rising
 *            over its ramp, under THEATER.bandCap * k so the video still shows
 *            through (payload.js washOn). Handled as 'spiral' is: a second
 *            glitch starting while one runs joins it, its last 'cueend' and a
 *            seek fade it, a rejoined span never starts it twice.
 *            ONE COVERING EFFECT AT A TIME: a spiral and a glitch never show
 *            together. One that starts while the other kind covers the view
 *            WAITS and starts when that one ends, for what is left of its own
 *            span; one with less than SHOW.rejoinS left by then is skipped.
 *            Both are counted (coverWaited, coverSkipped).
 *   bubbles  plain bubbles drift out of the video for the span, one every
 *            STAGE.bubbleEveryBeats beats, at most STAGE.bubbleMax in the air,
 *            and pop themselves softly STAGE.bubbleLifeBeats beats after they
 *            appear, as overdub's do. Never targets.
 *
 * createStage(hooks) is the decision part, pure and clocked by the caller, so
 * node tests and the kit's counts run it bare; play/index.js hands it the
 * hooks that draw (say, spiralOn, spiralTo, spiralOff, cardOut, cardEnd,
 * bubble). schedule(show) runs the same rules over a whole show list and
 * counts what plays, joins, waits and is skipped, for the handback.
 * ==========================================================================*/

import { SHOW, THEATER } from '../core/contract.js';

export const STAGE = Object.freeze({
  textGapS: 0.12,          // two subliminal texts at least this far apart (the payload's own gap is 2.4 s)
  flashLeadS: 0.6,         // a flash card leaves the video this long before its cue, so it is whole on time
  flashMax: 4,             // the most flash cards holding at once
  flashHoldM: 2.4,         // where a flash card holds, metres from the seat
  flashShare: [0.55, 1.55],// its size as it leaves the video and as it holds, a share of PLAY.cardHalfH
  flashLateS: 0.5,         // a flash card with no 'cueend' (a lost event) dissolves this long after its end
  flashRetryS: 0.4,        // a card that could not come out is tried again while this much of its hold is left
  bubbleEveryBeats: 2,
  bubbleLifeBeats: 4,
  bubbleMax: 3,
  kEaseS: 0.8,             // a joined band eases to its new strength over this long
});

/** The cues the play lane performs, of a show list's entries. */
export function playsHere(e) {
  if (!e) return false;
  if (e.cue === 'text') return (Number(e.end) - Number(e.at)) < SHOW.printS;
  return e.cue === 'flash' || e.cue === 'spiral' || e.cue === 'glitch' || e.cue === 'bubbles';
}
/** The most a band's spiral may show, for its authored strength k. */
export const bandOpacity = (k) => THEATER.bandCap * Math.max(0, Math.min(1, Number(k) || 0));

/** Where the i-th flash card holds, in degrees about straight ahead: five places round the middle, never the same twice running. */
const SPOTS = Object.freeze([[-13, 5], [11, 1], [-3, 10], [16, 7], [-9, -2]]);
export function flashSpot(i) { const s = SPOTS[((i % SPOTS.length) + SPOTS.length) % SPOTS.length]; return { az: s[0], el: s[1] }; }

/**
 * createStage({ say(text, k, t), spiralOn({ k, ramp, end, t }), spiralTo(k, t), spiralOff(t), glitchOn({ k, ramp, end, t }),
 *   glitchTo(k, t), glitchOff(t), cardOut(entry, t, late),
 *   cardEnd(id, t), bubble({ id, at, popAt, t }), beatS() }) -> { frame(t, show), cue(c, t), cueend(c, t), clear(t), stats() }
 * frame steps what waits and what is dealt ahead (flash cards leaving before their cue, a span's bubbles); cue and
 * cueend come from the contract's events (only the cues playsHere lets through act). The hooks draw; a hook may return
 * false to say it could not (no free card, no picture), which counts as skipped.
 */
export function createStage(hooks = {}) {
  const H = hooks;
  const st = { text: 0, textWaited: 0, textSkipped: 0, flash: 0, flashLate: 0, flashSkipped: 0, flashWaiting: 0, spiral: 0, spiralJoined: 0,
    glitch: 0, glitchJoined: 0, coverWaited: 0, coverSkipped: 0, bubbles: 0, bubbleSpans: 0, cues: 0, ends: 0 };
  let lastText = -1e9;
  const said = new Set();       // the text ids said since the last clear
  const waiting = [];            // texts waiting for the gap: { text, k, at }
  const cards = new Map();       // flash id -> { end, out }
  let ahead = 0;                 // the cursor over the show for flash cards leaving early
  let showRef = null;
  // the one covering effect now: a spiral band or (round 11) a glitch, and the cues of the other kind waiting for it
  const band = { on: false, kind: '', owners: new Set(), k: 0, end: 0 };
  const coverWait = [];          // { id, cue, k, ramp, end } in the order they came
  const HOOK = { spiral: { on: 'spiralOn', to: 'spiralTo', off: 'spiralOff' }, glitch: { on: 'glitchOn', to: 'glitchTo', off: 'glitchOff' } };
  const spans = new Map();       // bubbles cue id -> { end, next }
  let bubbleSeq = 0;
  const beatS = () => { const b = H.beatS ? Number(H.beatS()) : 0.5; return b > 0.05 ? b : 0.5; };

  function sayNow(w, t) { lastText = t; st.text++; if (H.say) H.say(w.text, w.k, t); }
  function text(c, t) {
    if (c.id != null) { if (said.has(c.id)) return; said.add(c.id); }   // round 9b: never the same text twice in one stretch
    const w = { text: c.text, k: c.k == null ? 1 : c.k, at: t };
    if (!w.text) return;
    if (t - lastText >= STAGE.textGapS && !waiting.length) { sayNow(w, t); return; }
    if (waiting.length >= 1) { st.textSkipped++; return; }
    waiting.push(w); st.textWaited++;
  }
  function flashOut(e, t, late) {
    if (cards.has(e.id)) return;
    let n = 0;
    for (const c of cards.values()) if (c.out) n++;
    if (n >= STAGE.flashMax) { cards.set(e.id, { end: e.end, out: false }); st.flashSkipped++; return; }
    const ok = H.cardOut ? H.cardOut(e, t, !!late) !== false : true;
    // round 9b: a card that could not come out (no picture ready yet, as at the very start) is tried again each frame
    // while STAGE.flashRetryS or more of its hold is left
    cards.set(e.id, { end: e.end, out: ok, retry: ok ? null : e, late: !!late });
    if (ok) { st.flash++; if (late) st.flashLate++; } else st.flashWaiting++;
  }
  function coverCue(c, t) {
    const kind = c.cue;
    if (band.on && band.owners.has(c.id)) return;   // round 9b: a rejoined band never starts twice
    if (coverWait.some((w) => w.id === c.id)) return;
    if (band.on && band.kind === kind) {
      band.owners.add(c.id); band.end = Math.max(band.end, c.end); band.k = c.k;
      st[kind + 'Joined']++;
      if (H[HOOK[kind].to]) H[HOOK[kind].to](c.k, t);
      return;
    }
    // round 11: the other kind covers the view now; this one waits for it
    if (band.on) { coverWait.push({ id: c.id, cue: kind, k: c.k, ramp: c.ramp || 0, end: c.end }); st.coverWaited++; return; }
    band.on = true; band.kind = kind; band.owners.clear(); band.owners.add(c.id); band.k = c.k; band.end = c.end;
    st[kind]++;
    if (H[HOOK[kind].on]) H[HOOK[kind].on]({ k: c.k, ramp: c.ramp || 0, end: c.end, t });
  }
  function coverEnd(id, t) {
    const w = coverWait.findIndex((q) => q.id === id);
    if (w >= 0) { coverWait.splice(w, 1); st.coverSkipped++; return; }   // it never got its turn
    if (!band.on || !band.owners.has(id)) return;
    band.owners.delete(id);
    if (band.owners.size) return;
    band.on = false;
    const kind = band.kind;
    if (H[HOOK[kind].off]) H[HOOK[kind].off](t);
    // the first waiting cue with enough of its span left takes the view, joined by the rest of its own kind
    while (coverWait.length && !band.on) {
      const n = coverWait.shift();
      if (n.end - t < SHOW.rejoinS) { st.coverSkipped++; continue; }
      coverCue({ id: n.id, cue: n.cue, k: n.k, ramp: n.ramp, end: n.end }, t);
    }
    for (let i = coverWait.length - 1; i >= 0; i--) {
      const n = coverWait[i];
      if (band.on && n.cue === band.kind) { coverWait.splice(i, 1); coverCue({ id: n.id, cue: n.cue, k: n.k, ramp: n.ramp, end: n.end }, t); }
    }
  }

  function cue(raw, t) {
    // the contract's 'cue' carries its start as t (a show entry as at)
    const c = raw && raw.at == null && raw.t != null ? { ...raw, at: raw.t } : raw;
    if (!playsHere(c)) return;
    st.cues++;
    if (c.cue === 'text') text(c, t);
    else if (c.cue === 'flash') flashOut(c, t, true);
    else if (c.cue === 'spiral' || c.cue === 'glitch') coverCue(c, t);
    else if (c.cue === 'bubbles') { spans.set(c.id, { end: c.end, next: t }); st.bubbleSpans++; }
  }
  function cueend(c, t) {
    if (!c) return;
    st.ends++;
    if (c.cue === 'flash') { const k = cards.get(c.id); if (k) { cards.delete(c.id); if (k.out && H.cardEnd) H.cardEnd(c.id, t); } }
    else if (c.cue === 'spiral' || c.cue === 'glitch') coverEnd(c.id, t);
    else if (c.cue === 'bubbles') spans.delete(c.id);
  }
  function frame(t, show) {
    // texts waiting for their gap
    while (waiting.length && t - lastText >= STAGE.textGapS) sayNow(waiting.shift(), t);
    // flash cards leave the video ahead of their cue, so each is whole on its time (only what is still to come)
    if (show !== showRef) { showRef = show; ahead = 0; }
    if (Array.isArray(show)) {
      while (ahead < show.length && show[ahead].at - STAGE.flashLeadS <= t) {
        const e = show[ahead++];
        if (e.cue === 'flash' && e.at > t) flashOut(e, t, false);
      }
    }
    for (const [id, k] of cards) {
      if (!k.retry) continue;
      if (t > k.end - STAGE.flashRetryS) { k.retry = null; st.flashSkipped++; continue; }
      if (H.cardOut && H.cardOut(k.retry, t, true) !== false) { k.out = true; k.retry = null; st.flash++; st.flashLate++; }
    }
    // a flash card whose 'cueend' never came (a lost event) still dissolves
    for (const [id, k] of cards) if (t > k.end + STAGE.flashLateS && t > 0) { cards.delete(id); if (k.out && H.cardEnd) H.cardEnd(id, t); }
    // a bubbles span deals its plain bubbles
    for (const [id, s] of spans) {
      if (t >= s.end) { spans.delete(id); continue; }
      if (t < s.next) continue;
      const b = beatS();
      s.next = t + STAGE.bubbleEveryBeats * b;
      const live = H.liveBubbles ? H.liveBubbles() : 0;
      if (live >= STAGE.bubbleMax) continue;
      const ok = H.bubble ? H.bubble({ id: id + '.' + (bubbleSeq++), at: t, popAt: t + STAGE.bubbleLifeBeats * b, t }) !== false : true;
      if (ok) st.bubbles++;
    }
  }
  /** A seek, a new list or a new mode: end what runs (the spiral fades), drop what waits, rewind the cursor to t. */
  function clear(t) {
    waiting.length = 0;
    said.clear();
    for (const [id, k] of cards) if (k.out && H.cardEnd) H.cardEnd(id, t);
    cards.clear();
    spans.clear();
    if (band.on) { band.on = false; band.owners.clear(); const off = H[HOOK[band.kind].off]; if (off) off(t); }
    coverWait.length = 0;
    ahead = 0;
    if (Array.isArray(showRef)) while (ahead < showRef.length && showRef[ahead].at - STAGE.flashLeadS <= t) ahead++;
    lastText = -1e9;
  }
  return { frame, cue, cueend, clear, stats: () => ({ ...st, waiting: waiting.length, cards: cards.size, band: band.on ? { kind: band.kind, k: band.k, end: band.end, owners: band.owners.size } : null,
    coverWaiting: coverWait.length, spans: spans.size }) };
}

/**
 * The same rules run over a whole show list on its own clock (no drawing): what the play lane plays, joins, waits and
 * skips. { text, textWaited, textSkipped, flash, flashSkipped, spiral, spiralJoined, glitch, glitchJoined, coverWaited,
 * coverSkipped, bubbles, bubbleSpans, cues }. Pure.
 */
export function schedule(show, { step = 1 / 60, beatS = 0.5 } = {}) {
  const list = Array.isArray(show) ? show.slice().sort((a, b) => a.at - b.at) : [];
  const s = createStage({ beatS: () => beatS, liveBubbles: () => 0 });
  if (!list.length) return s.stats();
  const last = list.reduce((m, e) => Math.max(m, e.end), 0) + 2;
  let i = 0;
  const on = [];
  for (let t = 0; t <= last; t += step) {
    while (i < list.length && list[i].at <= t) { const e = list[i++]; on.push(e); s.cue(e, e.at); }
    for (let k = on.length - 1; k >= 0; k--) if (on[k].end <= t) { const e = on[k]; on.splice(k, 1); s.cueend(e, e.end); }
    s.frame(t, list);
  }
  return s.stats();
}
