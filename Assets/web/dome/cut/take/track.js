/* ============================================================================
 * dome/cut/take/track.js - a level made from a catalogue track (lane TRACKS,
 * round 6). Pure: no three.js, no DOM, so node tests import it bare and the
 * kit's analyze/track/track-to-level.mjs runs it on this PC.
 *
 * The owner: "we might wanna leverage the tracks people uploaded on the
 * catalogue, they did kind of note effects and key moments of the videos
 * there - if we can match them to effects and rhytm, we might create a lot of
 * levels". A track (`ccp-enhancement/v1`, the Deeper format: timeline items,
 * legacy rules, haptic tracks, regions, times in seconds of video time) is read
 * into one flat list of moments (momentsOf, the way the engine plays it), and
 * each moment that means a target becomes a press of the take pipeline
 * (take/level.js takeToHand), so a track level is a hand level (`cut-hand/1`)
 * and loads the same way:
 *
 *   - a subliminal TEXT is a 3D word carrying the author's text; TRACK.repeatMin
 *     or more texts within one bar are fast repeats: one subliminal bubble
 *     carrying the first one's word, the rest dropped;
 *   - a picture FLASH is a big picture card; an even run of flashes (TRACK.runMin
 *     or more, evenly spaced) becomes flash bubbles, one for every
 *     TRACK.runChunk flashes (each throws PLAY.flashCards cards);
 *   - the START of a spiral band is a spiral bubble, of a brain drain or melt
 *     band a glitch bubble, and the Deeper bubble effect a bubble;
 *   - shakes are the room's cue, not targets: each moves the room through the
 *     seam it already hears, a 'drop' (an added entry of level.drops), unless
 *     another drop is near; haptics and the pink filter have no seam and are
 *     only counted; webcam rules, loop rules and speak prompts are ignored;
 *   - round 6 (lane TONE): the author's NAMED REGIONS ("Intro", "Intense
 *     section", "Climax") are the level's sections (regionSections, level.
 *     sections, laid on the grid by sync/hand.js), so the room's tone changes
 *     where the author marked a stretch; a track with none keeps the analysed
 *     sections.
 *
 * Round 9 (lane STAGE): showOf writes the PERFORMANCE of 'deeper' into the same level (level.show, contract
 * ROUND 9): every authored moment at the author's own time with its length, strength and ramp, never snapped,
 * capped or filled. It reads only what the shooter's mapping above never reads, so the plan, the words, the
 * sections and the drops stay exactly what they were.
 *
 * The presses go through takeToHand with the reaction offset OFF (an author
 * placed them on a timeline, not by reflex), so each one's time is the moment
 * its target should be shot, snapped onto the nearest onset or beat within
 * TAKE.snapS. Then the wall is capped (at most TRACK.capPerBar targets a bar,
 * the first of a run kept, a word before a bubble before a card on one beat)
 * and stretches of more than TRACK.gapBars bars with nothing (a flash bubble's
 * cards count as something where they land) are filled from the video's
 * analysed plan, so the level never goes dead. No entry carries an aim: the
 * play lane spreads them.
 * ==========================================================================*/

import { PLAY, SUB, makeGrid, beatAt, beatTime } from '../core/contract.js';
import { beatsOf } from '../sync/plan.js';
import { takeToHand, TAKE_FORMAT, HAND_FORMAT } from './level.js';

export const TRACK_FORMAT = 'ccp-enhancement/v1';
export const TRACK = Object.freeze({
  repeatMin: 3,               // this many subliminal texts within one bar are fast repeats
  runMin: 3,                  // this many flashes, evenly spaced, are an even run
  runTolS: 0.08,              // how far a gap of a run may stray from the first gap
  runMaxBars: 1.1,            // a run's step is at most this many bars (a slower pulse is lone cards)
  runChunk: PLAY.flashCards,  // a run gives one flash bubble for every this many flashes (Infinity: one per run)
  capPerBar: 4,               // the most targets in one bar
  gapBars: 2,                 // a stretch longer than this many bars with nothing is filled from the analysed plan
  fillClearBeats: 1,          // a filled target stays at least this many beats from an authored one
  dropNearBars: 2,            // a shake this near another drop adds none
  dropStrength: [0.4, 0.4],   // a shake's drop: a + b * its intensity (0..1), at most 0.9
  firstS: 2,                  // round 11 (lane CATALOGUE): no target pops before this (the video has just begun), authored or filled
  maxMoments: 4000,
});
/** The families a target may come from, and those only counted (the room's cues and what has no seam). */
export const ROOM_ONLY = Object.freeze(['shake', 'haptic', 'band:pink_filter', 'region']);
const BIG = 1e7;
const isNum = (v) => typeof v === 'number' && Number.isFinite(v);
const num = (v, d = 0) => { const n = Number(v); return Number.isFinite(n) ? n : d; };
const round = (v, d = 4) => { const m = 10 ** d; return Math.round(v * m) / m; };
const clamp = (v, a, b) => (v < a ? a : v > b ? b : v);

/** Round 9 (lane STAGE): what the performance needs beside the shooter's fields: the overlay's opacity and its ramp
 *  ends, the toy pattern's name ('custom' for a drawn one). The shooter's mapping never reads these. */
function looks(opacity, start, end, pattern, custom) {
  const o = {};
  if (isNum(opacity)) o.opacity = opacity;
  if (isNum(start) && isNum(end)) { o.opStart = start; o.opEnd = end; }
  if (typeof pattern === 'string' && pattern.trim()) o.pattern = pattern.trim().slice(0, 40);
  else if (Array.isArray(custom) && custom.length) o.pattern = 'custom';
  return o;
}

function ruleKey(trig, act) {
  return [trig.type, round(num(trig.time, -1), 2), trig.region_id, act.type, act.effect_type, act.text].join('|');
}
function ruleMoment(trig, act, t, dur, on) {
  const tt = trig.type, at = act.type;
  if (['blink_detected', 'attention_lost', 'mouth_open', 'gaze_target', 'gaze_avoid'].includes(tt)) return { t, dur, fam: 'webcam:' + tt, on };
  if (at === 'screen_shake') return { t, dur: num(act.duration_ms) / 1000, fam: 'shake', intensity: act.intensity, on };
  if (at === 'trigger_effect') {
    const et = act.effect_type;
    return { t, dur: num(act.duration_ms) / 1000, fam: et === 'overlay' ? 'band:' + act.overlay_kind : String(et), text: et === 'subliminal' ? act.text : null, intensity: act.intensity, on,
      ...looks(act.opacity, act.opacity_start, act.opacity_end, act.pattern_name, act.custom_pattern),
      ...(et === 'speak' ? { target: act.speak_target, cue: act.speak_cue } : null) };
  }
  if (at === 'trigger_haptic') return { t, dur: num(act.duration_ms) / 1000, fam: 'haptic', intensity: act.intensity, on, ...looks(null, null, null, act.pattern_name, act.custom_pattern) };
  return { t, dur, fam: 'rule:' + tt + '>' + at, on };
}

/**
 * One flat list of a track's moments, sorted by time: [{ t, dur, fam, text, intensity, on }]. fam is the effect
 * ('subliminal', 'flash', 'bubble', 'haptic', 'speak', ...), 'band:<overlay kind>' for an overlay, 'shake',
 * 'region', 'webcam:<trigger>' or 'rule:<trigger>><action>'. The timeline items, then the legacy rules not already
 * among them, the legacy haptic events not already among them, and the regions (the engine plays all four).
 */
export function momentsOf(track) {
  const d = track && typeof track === 'object' ? track : {};
  const out = [];
  const regions = new Map((Array.isArray(d.regions) ? d.regions : []).filter((r) => r && r.id != null).map((r) => [r.id, r]));
  const seenRule = new Set(), seenHap = new Set();
  for (const i of Array.isArray(d.timeline_items) ? d.timeline_items : []) {
    if (!i || typeof i !== 'object') continue;
    const t = num(i.start);
    let dur = num(i.duration);
    if (dur > BIG) dur = null;
    const on = i.enabled !== false;
    if (i.kind === 'Effect') {
      const et = i.effect_type;
      if (et === 'haptic') seenHap.add(round(t, 2));
      out.push({ t, dur, fam: et === 'overlay' ? 'band:' + i.effect_overlay_kind : String(et), text: et === 'subliminal' ? i.effect_text : null, intensity: i.effect_intensity, on,
        ...looks(i.effect_opacity, i.effect_opacity_start, i.effect_opacity_end, i.effect_pattern_name, i.custom_pattern || i.effect_custom_pattern),
        ...(et === 'speak' ? { target: i.effect_speak_target, cue: i.effect_speak_cue } : null) });
    } else {
      const trig = i.trigger || {}, act = i.action || {};
      if (!i.trigger && !i.action) { out.push({ t, dur, fam: 'region', text: i.label || null, on }); continue; }
      out.push({ ...ruleMoment(trig, act, t, dur, on), label: typeof i.label === 'string' ? i.label : null });
      seenRule.add(ruleKey(trig, act));
    }
  }
  for (const r of Array.isArray(d.rules) ? d.rules : []) {
    if (!r || typeof r !== 'object') continue;
    const trig = r.trigger || {}, act = r.action || {};
    if (seenRule.has(ruleKey(trig, act))) continue;
    const rc = r.region_constraint;
    let t = 0, dur = null;
    if (trig.type === 'time_reached') { t = num(trig.time); dur = 0; }
    else if (rc != null && regions.has(rc)) { const g = regions.get(rc); t = num(g.start); dur = num(g.end) - t; }
    else if (trig.region_id != null && regions.has(trig.region_id)) { const g = regions.get(trig.region_id); t = trig.type === 'region_entered' ? num(g.start) : num(g.end); dur = 0; }
    const span = rc != null && regions.has(rc) ? regions.get(rc) : null;
    out.push({ ...ruleMoment(trig, act, t, dur, r.enabled !== false), label: span && typeof span.label === 'string' ? span.label : null });
  }
  for (const tr of Array.isArray(d.haptic_tracks) ? d.haptic_tracks : []) {
    for (const e of (tr && Array.isArray(tr.events) ? tr.events : [])) {
      const t = num(e && e.start);
      if (seenHap.has(round(t, 2))) continue;
      out.push({ t, dur: num(e.duration), fam: 'haptic', intensity: e.intensity, on: true, ...looks(null, null, null, e.pattern_name, e.custom_pattern) });
    }
  }
  for (const r of regions.values()) out.push({ t: num(r.start), dur: num(r.end) - num(r.start), fam: 'region', text: r.label || null, on: true });
  return out.slice(0, TRACK.maxMoments).sort((a, b) => a.t - b.t);
}

/** Whether a moment's text reads as a word to show: a short plain string. */
const textOf = (m) => (typeof m.text === 'string' && m.text.trim() ? m.text.trim().replace(/\s+/g, ' ').slice(0, 40) : null);

/**
 * The even runs in a sorted list of flash times: [{ from, to }] index ranges (to inclusive) of at least TRACK.runMin
 * flashes whose every gap is within TRACK.runTolS of the run's first gap, that gap at most TRACK.runMaxBars bars.
 */
export function evenRuns(times, barS) {
  const runs = [];
  let i = 0;
  while (i < times.length - 1) {
    const step = times[i + 1] - times[i];
    if (step < 0.15 || step > barS * TRACK.runMaxBars) { i++; continue; }
    let j = i + 1;
    while (j + 1 < times.length && Math.abs(times[j + 1] - times[j] - step) <= TRACK.runTolS) j++;
    if (j - i + 1 >= TRACK.runMin) { runs.push({ from: i, to: j }); i = j + 1; } else i++;
  }
  return runs;
}

/**
 * The presses a track's moments make, before the snap: { presses: [{ t, kind, bubble?, text?, from }], drops:
 * [{ t, intensity }] (the shakes, as raw moments), counts }. beatS and per describe the video's grid (a bar is
 * per * beatS).
 */
export function pressesOf(moments, { beatS = 0.5, per = 4 } = {}) {
  const barS = beatS * per;
  const counts = { moments: 0, words: 0, repeats: 0, repeatBubbles: 0, cards: 0, flashRuns: 0, runFlashes: 0, runBubbles: 0,
    spiral: 0, glitch: 0, bubble: 0, shakes: 0, noSeam: {}, ignored: {}, off: 0 };
  const presses = [], drops = [];
  const list = (moments || []).filter((m) => m && isNum(m.t));
  const texts = [], flashes = [];
  for (const m of list) {
    if (m.on === false) { counts.off++; continue; }
    const fam = String(m.fam || '');
    if (fam === 'region') { counts.noSeam.region = (counts.noSeam.region || 0) + 1; continue; }
    counts.moments++;
    if (fam === 'subliminal') { const text = textOf(m); if (text) texts.push({ t: m.t, text }); else counts.ignored.subliminal = (counts.ignored.subliminal || 0) + 1; }
    else if (fam === 'flash') flashes.push(m.t);
    else if (fam === 'band:spiral') { presses.push({ t: m.t, kind: 'bubble', bubble: 'spiral', from: fam }); counts.spiral++; }
    else if (fam.startsWith('band:') && /braindrain|brain_drain|melt/.test(fam)) { presses.push({ t: m.t, kind: 'bubble', bubble: 'glitch', from: fam }); counts.glitch++; }
    else if (fam === 'bubble') { presses.push({ t: m.t, kind: 'bubble', from: fam }); counts.bubble++; }
    else if (fam === 'shake') { drops.push({ t: m.t, intensity: clamp(num(m.intensity, 0.5), 0, 1) }); counts.shakes++; }
    else if (ROOM_ONLY.includes(fam) || fam.startsWith('band:')) counts.noSeam[fam] = (counts.noSeam[fam] || 0) + 1;
    else counts.ignored[fam] = (counts.ignored[fam] || 0) + 1;
  }
  // texts: fast repeats (TRACK.repeatMin or more within one bar of the first) are one subliminal bubble
  for (let i = 0; i < texts.length;) {
    let j = i;
    while (j + 1 < texts.length && texts[j + 1].t - texts[i].t < barS) j++;
    if (j - i + 1 >= TRACK.repeatMin) {
      presses.push({ t: texts[i].t, kind: 'bubble', bubble: 'subliminal', text: texts[i].text, from: 'subliminal' });
      counts.repeatBubbles++; counts.repeats += j - i;
      i = j + 1;
    } else { presses.push({ t: texts[i].t, kind: 'word', text: texts[i].text, from: 'subliminal' }); counts.words++; i++; }
  }
  // flashes: an even run becomes flash bubbles, each standing for TRACK.runChunk of its flashes; the rest are cards
  flashes.sort((a, b) => a - b);
  const inRun = new Array(flashes.length).fill(false);
  for (const r of evenRuns(flashes, barS)) {
    const n = r.to - r.from + 1;
    const k = Math.max(1, Number.isFinite(TRACK.runChunk) ? Math.round(n / TRACK.runChunk) : 1);
    for (let b = 0; b < k; b++) presses.push({ t: flashes[r.from + Math.floor((b * n) / k)], kind: 'bubble', bubble: 'flash', from: 'flash' });
    for (let x = r.from; x <= r.to; x++) inRun[x] = true;
    counts.flashRuns++; counts.runFlashes += n; counts.runBubbles += k;
  }
  flashes.forEach((t, x) => { if (!inRun[x]) { presses.push({ t, kind: 'card', from: 'flash' }); counts.cards++; } });
  presses.sort((a, b) => a.t - b.t);
  return { presses, drops, counts };
}

const PRIORITY = { word: 0, bubble: 1, card: 2 };

/**
 * The wall capped: at most TRACK.capPerBar targets a bar. targets: [{ popAt, kind: 'word' | 'bubble' | 'card', ref }].
 * In each bar the first come are kept; on one beat a word goes before a bubble and a bubble before a card. Returns
 * { kept, dropped } (the same objects).
 */
export function capTargets(targets, grid) {
  const per = grid.beatsPerBar || 4;
  const keyed = targets.map((x) => { const b = beatAt(grid, x.popAt).nearest; return { x, beat: b, bar: Math.floor(Math.max(0, b) / per) }; });
  keyed.sort((a, b) => a.beat - b.beat || PRIORITY[a.x.kind] - PRIORITY[b.x.kind] || a.x.popAt - b.x.popAt);
  const n = new Map();
  const kept = [], dropped = [];
  for (const k of keyed) {
    const c = n.get(k.bar) || 0;
    if (c >= TRACK.capPerBar) { dropped.push(k.x); continue; }
    n.set(k.bar, c + 1);
    kept.push(k.x);
  }
  return { kept, dropped };
}

/**
 * The analysed plan's entries that fill the empty stretches: every stretch of more than TRACK.gapBars bars between
 * two authored targets (and from the start, and to the end) takes the analysed entries whose popAt lies inside it,
 * at least TRACK.fillClearBeats beats from the authored ones on either side. times: the authored popAts.
 */
export function fillFrom(analysedPlan, times, { beatS, per = 4, start = 0, end = Infinity } = {}) {
  const barS = beatS * per, clear = TRACK.fillClearBeats * beatS;
  const t = times.slice().sort((a, b) => a - b);
  const edges = [{ t: start, clear: 0 }, ...t.map((x) => ({ t: x, clear })), { t: end, clear: 0 }];
  const out = [];
  const plan = (analysedPlan || []).filter((e) => e && isNum(e.popAt)).slice().sort((a, b) => a.popAt - b.popAt);
  for (let i = 0; i + 1 < edges.length; i++) {
    const a = edges[i], b = edges[i + 1];
    if (b.t - a.t <= TRACK.gapBars * barS) continue;
    for (const e of plan) if (e.popAt > a.t + a.clear && e.popAt < b.t - b.clear && e.popAt < end) out.push(e);
  }
  return out;
}

/**
 * The drops a track's shakes add (level.drops entries, the seam 'drop' the show, haze and hud lanes hear): each
 * shake on the beat nearest it, strength TRACK.dropStrength, none within TRACK.dropNearBars bars of an analysed drop
 * or of one added before it. Returns [{ t, bar, strength, from: 'track' }].
 */
export function dropsFrom(shakes, grid, analysedDrops = []) {
  const per = grid.beatsPerBar || 4;
  const beatS = 60 / (grid.bpm || 100);
  const near = TRACK.dropNearBars * per * beatS;
  const have = (analysedDrops || []).filter((d) => d && isNum(d.t)).map((d) => d.t);
  const out = [];
  for (const s of (shakes || []).slice().sort((a, b) => a.t - b.t)) {
    const n = Math.max(0, beatAt(grid, s.t).nearest);
    const bt = beatTime(grid, n);
    const t = bt == null ? s.t : bt;
    if (have.some((x) => Math.abs(x - t) < near)) continue;
    have.push(t);
    out.push({ t: round(t), bar: Math.floor(n / per), strength: round(clamp(TRACK.dropStrength[0] + TRACK.dropStrength[1] * s.intensity, 0, 0.9), 3), from: 'track' });
  }
  return out;
}

// ---- round 6 (lane TONE): the author's named regions become the level's sections --------------------------------
/** How a named region becomes a section: long enough to be a stretch, apart enough from the last one. */
export const REGION = Object.freeze({
  minS: 6,           // a region shorter than this (or than minBars bars) marks a moment, not a stretch
  minBars: 3,
  mergeBars: 2,      // a region starting this near the last section's start adds none
  leadBars: 1,       // the first region starting later than this: a section from 0 before it
  gapS: 6,           // after the last running region ends, a stretch at least this long with none is a section of its own
});
/** A label's kind and guessed energy, first match wins; no match is kind 'region' and is guessed from the track alone. */
export const REGION_KINDS = Object.freeze([
  Object.freeze({ re: /climax|peak|intense|drop|orgasm|finale|overload|frenzy/i, kind: 'drop', energy: 0.95 }),
  Object.freeze({ re: /escalat|ramp|build|rise|edge|tease|harder|faster|push/i, kind: 'build', energy: 0.7 }),
  Object.freeze({ re: /deepen|deeper|sink|trance|induct|hypno|fuzz|spiral|drift|float/i, kind: 'float', energy: 0.4 }),
  Object.freeze({ re: /intro|\bstart|opening|welcome|begin|chapter 1\b/i, kind: 'intro', energy: 0.3 }),
  Object.freeze({ re: /outro|ending|\bend\b|afterglow|cool ?down|wind ?down|wake|go again/i, kind: 'outro', energy: 0.15 }),
  Object.freeze({ re: /calm|relax|break|rest|slow|soft|sleep|breath|reward|quiet/i, kind: 'break', energy: 0.3 }),
]);
/** A region label's kind and energy guess: { kind, energy } (energy null when the label says nothing). Pure. */
export function regionKind(label) {
  const s = String(label || '');
  for (const k of REGION_KINDS) if (k.re.test(s)) return { kind: k.kind, energy: k.energy };
  return { kind: 'region', energy: null };
}

/**
 * The author's named regions as the level's sections, so the room changes where the author marked a stretch:
 * [{ t, kind, energy, label, start, end, from }] by time. A region counts when it has a label and lasts REGION.minS (or
 * REGION.minBars bars); it begins a section on the beat nearest its start (start keeps the author's own time); a region
 * starting within REGION.mergeBars bars of the last section adds none. The stretch before the first region (from: 'lead')
 * and every stretch of REGION.gapS or more after the running regions end (from: 'gap') take the analysed section in
 * force there (its kind and energy), or 'intro' at 0.3. energy: the label's guess (REGION_KINDS) blended with the
 * track's intensity values in the region (each moment's own intensity) and how busy the author made it (its moments a
 * bar against the track's), or from those two alone when the label says nothing. No named region that counts: [] (the
 * analysed sections serve). Pure.
 */
export function regionSections(track, { grid, duration = Infinity, moments = null, analysed = [] } = {}) {
  const d = track && typeof track === 'object' ? track : {};
  const g = grid || makeGrid({ bpm: 120 });
  const barS = (g.beatsPerBar || 4) * 60 / (g.bpm || 120);
  const minLen = Math.max(REGION.minS, REGION.minBars * barS);
  const snap = (t) => { const n = beatAt(g, t).nearest; const bt = n >= 0 ? beatTime(g, n) : null; return round(bt == null ? t : bt, 4); };
  const regs = (Array.isArray(d.regions) ? d.regions : [])
    .map((r) => (r && typeof r === 'object' ? { start: num(r.start, NaN), end: num(r.end, NaN), label: typeof r.label === 'string' ? r.label.trim().slice(0, 60) : '' } : null))
    .filter((r) => r && isNum(r.start) && isNum(r.end) && r.label && r.end - r.start >= minLen && r.start >= 0 && r.start < duration)
    .sort((a, b) => a.start - b.start || b.end - a.end);
  if (!regs.length) return [];
  // the track's busyness: its moments (not the regions themselves, not the ones switched off) a bar, the whole track
  const ms = (moments || momentsOf(d)).filter((m) => m && isNum(m.t) && m.fam !== 'region' && m.on !== false);
  const end = isNum(duration) && duration < Infinity ? duration : Math.max(...regs.map((r) => r.end), ...ms.map((m) => m.t), 1);
  const avg = ms.length / Math.max(1, end / barS);
  function energyOf(r, guess) {
    const inside = ms.filter((m) => m.t >= r.start && m.t < r.end);
    const ints = inside.map((m) => Number(m.intensity)).filter((v) => Number.isFinite(v)).map((v) => clamp(v, 0, 1));
    const I = ints.length ? ints.reduce((a, b) => a + b, 0) / ints.length : 0.5;
    const D = clamp(0.5 * (inside.length / Math.max(1, (r.end - r.start) / barS)) / Math.max(1e-6, avg), 0, 1);
    return round(clamp(guess == null ? 0.5 * I + 0.5 * D : 0.65 * guess + 0.15 * I + 0.2 * D, 0, 1), 3);
  }
  const secs = Array.isArray(analysed) ? analysed.filter((s) => s && isNum(s.t)) : [];
  const inForce = (t) => { let s = null; for (const x of secs) { if (x.t <= t + 1e-3) s = x; else break; } return s; };
  const fromAnalysed = (t, from) => {
    const s = inForce(t);
    return { t, kind: s && typeof s.kind === 'string' ? s.kind : 'intro', energy: s && isNum(s.energy) ? s.energy : 0.3, label: null, start: t, end: null, from };
  };
  const out = [];
  let cover = -Infinity;
  for (const r of regs) {
    const t = snap(r.start);
    if (out.length && cover + REGION.gapS <= r.start) out.push(fromAnalysed(snap(cover), 'gap'));
    if (out.length && t - out[out.length - 1].t < REGION.mergeBars * barS) {
      if (out[out.length - 1].from !== 'gap') { cover = Math.max(cover, r.end); continue; }
      out.pop();
    }
    const k = regionKind(r.label);
    out.push({ t, kind: k.kind, energy: energyOf(r, k.energy), label: r.label, start: round(r.start, 3), end: round(r.end, 3), from: 'region' });
    cover = Math.max(cover, r.end);
  }
  if (cover + REGION.gapS <= end) out.push(fromAnalysed(snap(cover), 'gap'));
  if (out[0].t > REGION.leadBars * barS) out.unshift(fromAnalysed(0, 'lead'));
  return out.filter((s, i) => i === 0 || s.t > out[i - 1].t);
}

// ---- round 9 (lane STAGE): the performance, the track as the author wrote it -------------------------------------
/** The plain words a webcam span prints when its own label does not read as one (the headset sees no eyes). */
export const WEBCAM_LABELS = Object.freeze({
  blink_detected: "don't blink", attention_lost: "don't look away", gaze_target: 'eyes on me', gaze_avoid: 'eyes on me', mouth_open: 'mouth open',
});
const WEBCAM_ORDER = ['blink_detected', 'attention_lost', 'gaze_target', 'gaze_avoid', 'mouth_open'];
export const SHOW_TRACK = Object.freeze({
  textMax: 80,        // the most characters of an author's text kept
  startS: 0.05,       // a moment at the very start plays this late (the clock passes over a cue at 0 as the run starts)
  wholeAt: 0.5,       // a webcam rule over the whole video prints its label here (a cue at 0 is passed over at the start)
  wholeS: 5,          // and for this long
});
/** A span's own label, kept when it reads as words for a viewer about the eyes, the gaze or the mouth; else null. */
export function readableLabel(label) {
  const s = typeof label === 'string' ? label.trim().replace(/\s+/g, ' ') : '';
  if (!s || s.length > 40 || /[_\d]/.test(s) || !/^[a-z' ?!.,-]+$/i.test(s)) return null;
  return /blink|eye|look|stare|gaze|mouth|watch|focus|away/i.test(s) ? s : null;
}
const OVERLAY_CUE = (kind) => {
  const k = String(kind || '').toLowerCase();
  if (k === 'pink_filter' || k === 'pink') return 'pink';
  if (k === 'spiral') return 'spiral';
  if (/melt/.test(k)) return 'melt';
  if (/braindrain|brain_drain|drain/.test(k)) return 'drain';
  return null;
};

/**
 * The performance of a track: the level file's `show` list (contract ROUND 9), every authored moment at the author's
 * own time with its length, NOT snapped, NOT capped, NOT filled. [{ id, at, end, cue, k, ramp, text, pattern }] by at,
 * and counts { <cue>: n, dropped: { <family>: n } }. The mapping (the proposal's table, section 3): subliminal text ->
 * text; picture flash -> flash; spiral band -> spiral; brain drain -> drain; melt -> melt; screen shake -> shake; pink
 * filter -> pink; haptic -> haptic with its pattern's name; bubble burst -> bubbles; a webcam rule's span -> label
 * with its own label when that reads as words, else the plain one of WEBCAM_LABELS (one label a span, a rule over
 * the whole video prints for SHOW_TRACK.wholeS near the start); speak prompt -> say with its cue text; seek, play
 * audio, set intensity, regions and the rest are dropped (counted). k is the overlay's opacity for a band (the higher
 * end of a ramp) and the intensity for the rest; a band whose opacity rises over its span has ramp = its length.
 * moments: momentsOf(track) when given. Round 11 (lane CATALOGUE): then the substitutions (substitute below), so a
 * toy moment, a webcam span or a speak prompt may also be played as a spiral or a heads up picture ('glitch'), and
 * counts.sub says how many of each and how many candidates were passed over. Pure.
 */
export function showOf(track, { duration = Infinity, moments = null } = {}) {
  const ms = (moments || momentsOf(track)).filter((m) => m && isNum(m.t) && m.t >= 0);
  const end = isNum(duration) && duration > 0 ? duration : Infinity;
  const out = [];
  const counts = { dropped: {} };
  const drop = (f) => { counts.dropped[f] = (counts.dropped[f] || 0) + 1; };
  const text = (s) => (typeof s === 'string' && s.trim() ? s.trim().replace(/\s+/g, ' ').slice(0, SHOW_TRACK.textMax) : null);
  const k01 = (v, d = 1) => round(clamp(num(v, d), 0, 1), 3);
  const lenOf = (m) => (isNum(m.dur) && m.dur > 0 ? m.dur : 0);
  const spans = new Map();
  const push = (m, cue, extra = {}) => {
    const at = Math.max(m.t, SHOW_TRACK.startS);
    if (at >= end) { drop('outside'); return; }
    const e = Math.min(end, Math.max(at, m.t + lenOf(m)));
    out.push({ at: round(at, 4), end: round(e, 4), cue, k: 1, ramp: 0, text: null, pattern: null, ...extra });
  };
  for (const m of ms) {
    const fam = String(m.fam || '');
    if (m.on === false) { drop('off'); continue; }
    if (fam === 'subliminal') { const s = text(m.text); if (s) push(m, 'text', { k: k01(m.intensity), text: s }); else drop('text:empty'); }
    else if (fam === 'flash') push(m, 'flash', { k: k01(m.intensity) });
    else if (fam === 'bubble') push(m, 'bubbles', { k: k01(m.intensity) });
    else if (fam === 'shake') push(m, 'shake', { k: k01(m.intensity, 0.5) });
    else if (fam === 'haptic') push(m, 'haptic', { k: k01(m.intensity), pattern: m.pattern || null, subK: k01(m.intensity) });
    else if (fam === 'speak') {
      const cue = text(m.cue), target = text(m.target);
      push(m, 'say', { k: k01(m.intensity), text: cue || (target ? 'say ' + target : 'say it'), subK: isNum(m.intensity) ? k01(m.intensity) : SUBS.noneK });
    } else if (fam.startsWith('band:')) {
      const cue = OVERLAY_CUE(fam.slice(5));
      if (!cue) { drop(fam); continue; }
      let k = isNum(m.opacity) ? m.opacity : num(m.intensity, 1), ramp = 0;
      if (isNum(m.opStart) && isNum(m.opEnd)) {
        k = Math.max(m.opStart, m.opEnd);
        const len = lenOf(m), seen = Math.max(0, Math.min(len, end - m.t));
        if (m.opEnd > m.opStart + 1e-3 && len > 0) {
          // a rise over the band; a band running past the video's end rises only as far as the video lets it
          ramp = seen;
          k = m.opStart + (m.opEnd - m.opStart) * (seen / len);
        }
      }
      push(m, cue, { k: k01(k), ramp: round(ramp, 3) });
    } else if (fam.startsWith('webcam:')) {
      const trig = fam.slice(7);
      // a rule with no span of its own runs from its start to the end of the video: its label prints for a moment there
      const open = !isNum(m.dur) || m.dur <= 0 || (end < Infinity && m.t + m.dur >= end && m.t < SHOW_TRACK.wholeAt);
      const at = open ? Math.max(m.t, SHOW_TRACK.wholeAt) : m.t;
      const to = open ? at + SHOW_TRACK.wholeS : m.t + m.dur;
      const key = round(at, 2) + '|' + (open ? 'open' : round(to, 2));
      const have = spans.get(key);
      const rank = WEBCAM_ORDER.indexOf(trig) < 0 ? 99 : WEBCAM_ORDER.indexOf(trig);
      const label = readableLabel(m.label) || WEBCAM_LABELS[trig] || "don't blink";
      if (have) { if (rank < have.rank) { have.rank = rank; have.text = label; } drop('label:same span'); continue; }
      const row = { at, end: to, rank, text: label };
      spans.set(key, row);
    } else if (fam === 'region') drop('region');
    else drop(fam.startsWith('rule:') ? fam.split('>')[1] || fam : fam);
  }
  for (const s of spans.values()) {
    if (s.at >= end) { drop('outside'); continue; }
    out.push({ at: round(s.at, 4), end: round(Math.min(end, s.end), 4), cue: 'label', k: 1, ramp: 0, text: s.text, pattern: null, subK: SUBS.noneK });
  }
  // round 11 (lane CATALOGUE): what the dome cannot perform as authored may also play as a spiral or a heads up picture
  const subbed = substitute(out, { duration: end });
  subbed.rows.sort((a, b) => a.at - b.at || a.end - b.end || a.cue.localeCompare(b.cue));
  subbed.rows.forEach((e, i) => { e.id = 's' + i; });
  const show = subbed.rows.map((e) => ({ id: e.id, at: e.at, end: e.end, cue: e.cue, k: e.k, ramp: e.ramp, text: e.text, pattern: e.pattern }));
  for (const e of show) counts[e.cue] = (counts[e.cue] || 0) + 1;
  counts.sub = subbed.counts;
  return { show, counts };
}

// ---- round 11 (lane CATALOGUE): the substitutions -----------------------------------------------------------------
/** How a substitution is written beside the contract's spacing (SUB): the two effects in turn, starting with the
 *  spiral; the strength of a webcam span or a speak prompt that has none; the fade in; what a run of flashes is. */
export const SUBS = Object.freeze({
  order: Object.freeze(['spiral', 'glitch']),
  noneK: 0.6,
  ramp: 0.4,
  runMin: 3,          // this many picture flashes, each starting within runGapS of the last one's end, are a run
  runGapS: 2,
});
/** The cues a substitution may stand in for, and the covering effects it keeps SUB.gapS clear of. */
export const SUB_FROM = Object.freeze({ haptic: 'toy', label: 'webcam', say: 'speak' });
const SUB_COVER = Object.freeze(['spiral', 'drain', 'melt']);

/**
 * The substitutions (contract ROUND 11) over the rows of a show list, before its ids: candidates in time order are
 * the toy moments ('haptic'), the webcam spans ('label') and the speak prompts ('say'). One is picked when it starts
 * SUB.gapS or more after the previous substitution ends, stays SUB.gapS clear of every authored spiral, drain or melt
 * band and does not overlap a run of picture flashes (SUBS.runMin or more close together), lasts its own length held
 * between SUB.minS and SUB.maxS (cut at the video's end, and passed over when that leaves less than SUB.minS), and
 * keeps the substitutions' total under SUB.share of the video. The picked ones are written as SUBS.order in turn at
 * the moment's own start, k its strength (row.subK), ramp SUBS.ramp. A picked toy moment is written only as its
 * substitution; a webcam span keeps its label and a speak prompt its say. Returns { rows, counts: { spiral, glitch,
 * passed, why: { gap, cover, share, end }, share } } (share: the part of the video they cover). Pure, no randomness.
 */
export function substitute(rows, { duration = Infinity } = {}) {
  const list = Array.isArray(rows) ? rows : [];
  const lastEnd = list.reduce((m, r) => Math.max(m, isNum(r.end) ? r.end : 0), 0);
  const len = isNum(duration) && duration > 0 && duration < Infinity ? duration : lastEnd;
  const budget = SUB.share * len;
  const covers = list.filter((r) => SUB_COVER.includes(r.cue)).map((r) => [r.at - SUB.gapS, r.end + SUB.gapS]);
  // runs of picture flashes cover while they run (no gap around them)
  const flashes = list.filter((r) => r.cue === 'flash').slice().sort((a, b) => a.at - b.at);
  for (let i = 0; i < flashes.length;) {
    let j = i, runEnd = flashes[i].end;
    while (j + 1 < flashes.length && flashes[j + 1].at - runEnd <= SUBS.runGapS) { j++; runEnd = Math.max(runEnd, flashes[j].end); }
    if (j - i + 1 >= SUBS.runMin) covers.push([flashes[i].at, runEnd]);
    i = j + 1;
  }
  const cands = list.map((r, i) => ({ r, i })).filter((x) => SUB_FROM[x.r.cue]).sort((a, b) => a.r.at - b.r.at || a.i - b.i);
  const counts = { spiral: 0, glitch: 0, passed: 0, why: { gap: 0, cover: 0, share: 0, end: 0 }, share: 0 };
  const gone = new Set(), added = [];
  let prevEnd = -Infinity, used = 0;
  for (const { r } of cands) {
    const at = r.at;
    const e = round(Math.min(len, at + clamp(r.end - r.at, SUB.minS, SUB.maxS)), 4);
    let why = null;
    if (e - at < SUB.minS - 1e-9) why = 'end';
    else if (at < prevEnd + SUB.gapS - 1e-9) why = 'gap';
    else if (covers.some(([a, b]) => at < b && e > a)) why = 'cover';
    else if (used + (e - at) > budget + 1e-9) why = 'share';
    if (why) { counts.passed++; counts.why[why]++; continue; }
    const cue = SUBS.order[(counts.spiral + counts.glitch) % SUBS.order.length];
    counts[cue]++;
    used += e - at;
    prevEnd = e;
    added.push({ at, end: e, cue, k: round(clamp(num(r.subK, SUBS.noneK), 0, 1), 3), ramp: SUBS.ramp, text: null, pattern: null });
    if (r.cue === 'haptic') gone.add(r);
  }
  counts.share = len > 0 ? round(used / len, 4) : 0;
  return { rows: [...list.filter((r) => !gone.has(r)), ...added], counts };
}

/**
 * The level of a catalogue track. track: the `ccp-enhancement/v1` object; level: the video's analysed level
 * (`cut-level/2`) or null; info: { id (the video id), title (the track's), author (its author's display name as the
 * catalogue lists it), catalogue (the listing's id) }. Returns `cut-hand/1` (take/level.js) with handInfo { from:
 * 'track', title, author, catalogue }, drops (the shakes' added drops) and counts.track: the numbers of the mapping.
 */
export function trackToLevel({ track, level = null, info = {} } = {}) {
  if (!track || track.$schema !== TRACK_FORMAT) throw new Error('not a ' + TRACK_FORMAT + ' track');
  const id = String(info.id == null ? '' : info.id);
  if (!/^\d{1,9}$/.test(id)) throw new Error('video id: digits only');
  const grid = makeGrid(level && level.grid ? level.grid : { bpm: 120, offset: 0 });
  const per = grid.beatsPerBar || 4;
  const moments = momentsOf(track);
  const lastT = moments.reduce((m, x) => Math.max(m, x.t + (isNum(x.dur) ? x.dur : 0)), 0);
  const duration = level && isNum(level.duration) && level.duration > 0 ? level.duration : lastT;
  const beats = beatsOf(grid, duration + 1);
  const beatS = beats.length > 1 ? (beats[beats.length - 1] - beats[0]) / (beats.length - 1) : 60 / (grid.bpm || 120);
  const made = pressesOf(moments, { beatS, per });
  const presses = made.presses.filter((p) => p.t >= 0 && p.t < duration);
  const outside = made.presses.length - presses.length;
  const take = { format: TAKE_FORMAT, video: id, length: duration, grid: { bpm: grid.bpm, offset: grid.offset, beatsPerBar: per },
    taps: presses.map((p) => ({ t: p.t, kind: p.kind, bubble: p.bubble || null, text: p.text || null })) };
  const hand = takeToHand({ take, level, heard: [], pool: [], n: 'track', offsetS: 0 });

  // round 11 (lane CATALOGUE): nothing pops in the first TRACK.firstS seconds, the player has only just sat down
  const early = hand.plan.filter((e) => !(e.popAt >= TRACK.firstS)).length + hand.words.filter((w) => !(w.popAt >= TRACK.firstS)).length;
  const onTime = (x) => x.popAt >= TRACK.firstS;
  // the wall capped, then the empty stretches filled from the analysed plan
  const targets = [...hand.plan.filter(onTime).map((e) => ({ popAt: e.popAt, kind: e.type === 'card' ? 'card' : 'bubble', ref: e })),
    ...hand.words.filter(onTime).map((w) => ({ popAt: w.popAt, kind: 'word', ref: w }))];
  const cap = capTargets(targets, grid);
  const keep = new Set(cap.kept.map((x) => x.ref));
  const plan = hand.plan.filter((e) => keep.has(e));
  const words = hand.words.filter((w) => keep.has(w));
  // a flash bubble's cards are something in the air too: where they land counts as taken
  const taken = cap.kept.map((x) => x.popAt);
  for (const e of plan) if (e.kind === 'flash' && Array.isArray(e.cards)) for (const c of e.cards) if (isNum(c.cutAt)) taken.push(c.cutAt);
  const fill = fillFrom(level && Array.isArray(level.plan) ? level.plan : [], taken, { beatS, per, start: 0, end: duration }).filter(onTime);
  for (const e of fill) { const c = { ...e, from: 'fill' }; delete c.aim; plan.push(c); }
  plan.sort((a, b) => a.at - b.at);
  for (const e of plan) delete e.aim;   // no aim: the play lane spreads them
  const drops = dropsFrom(made.drops, grid, level && level.drops);
  // round 6 (lane TONE): the author's named regions are the level's sections (sync/hand.js puts them on the grid), so
  // the room's tone changes where the author marked a stretch; none that counts, and the analysed sections serve
  const sections = regionSections(track, { grid, duration, moments, analysed: level && level.grid && level.grid.sections });
  // round 9 (lane STAGE): the performance of 'deeper', the author's own times, beside the shooter's plan (never read by it)
  const perf = showOf(track, { duration, moments });

  const kinds = { subliminal: 0, spiral: 0, glitch: 0, flash: 0, card: 0, word: words.length };
  for (const e of plan) { if (e.type === 'card') kinds.card++; else if (kinds[e.kind] != null) kinds[e.kind]++; }
  const t = made.counts;
  const md = (track.metadata && typeof track.metadata === 'object') ? track.metadata : {};
  return {
    ...hand,
    take: null,
    handInfo: { from: 'track', title: String(info.title || md.name || '').slice(0, 120), author: String(info.author || md.creator || '').slice(0, 80),
      catalogue: info.catalogue ? String(info.catalogue) : null },
    duration: round(duration, 3),
    plan, words, drops, sections,
    counts: {
      ...hand.counts,
      track: {
        moments: t.moments, presses: presses.length, snapped: hand.counts.snapped, merged: hand.counts.merged, capped: cap.dropped.length,
        repeatsDropped: t.repeats, outside, early, filled: fill.length, drops: drops.length, shakes: t.shakes,
        words: t.words, repeatBubbles: t.repeatBubbles, cards: t.cards, flashRuns: t.flashRuns, runFlashes: t.runFlashes, runBubbles: t.runBubbles,
        spiral: t.spiral, glitch: t.glitch, bubble: t.bubble, off: t.off, noSeam: t.noSeam, ignored: t.ignored,
        targets: kinds, total: plan.length + words.length, sections: sections.filter((s) => s.from === 'region').length,
      },
    },
    show: perf.show,
    showInfo: { counts: perf.counts },
  };
}

export { HAND_FORMAT };
