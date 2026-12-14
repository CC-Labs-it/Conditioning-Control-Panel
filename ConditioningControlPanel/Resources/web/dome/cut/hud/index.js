/* ============================================================================
 * dome/cut/hud/index.js - lane HUD of the cut game (round 3) and lane WAVE
 * (round 4): the instrument at the foot of the video and the streak mode.
 *
 *   mount({ THREE, renderer, scene, world, field, xr, dome, media, cut, boot, shell, params })
 *     -> { api, frame(dt), dispose() }
 *
 * The instrument (one group in the field, never head-locked, low in the view
 * under the video) is the WAVEFORM in the middle (hud/wave.js the numbers,
 * hud/waveLook.js the two draws), the SCORE to its left, the STREAK meter to
 * its right and the SONG line beneath (hud/ui.js, two draws). It shows while
 * the phase is 'play' (the stream lane's picker, countdown and result card own
 * the other phases) and reads only the contract:
 *   the waveform   cut.level (its kicks and curves ahead), cut.grid (its beats
 *                  when the level knows no kicks, and its sections for the
 *                  colours), cut.plan and cut.words (the kicks a target ripens
 *                  on are the tallest), cut.energy (the live sound with no
 *                  level, the drop), 'onset' (the eye's lag, wave.js), 'drop',
 *                  and the hits: 'pop', 'cut', 'wordcut' (onBeat lights the
 *                  gold diamond over the now line) and 'shot' (each hit leaves
 *                  a dot where it fell against the beat)
 *   the UI         cut.score and the 'score' event, 'beat', the grid's
 *                  sections, cut.level (its drops), cut.track (the run's
 *                  length) and cut.energy (kick, beatPhase)
 *
 * The streak mode (hud/streak.js the rules, hud/rush.js the look, three
 * draws): a streak of STREAK.full hits in a row opens it, every STREAK.stepCuts
 * more deepen it, and the combo easing down ends it softly. cut.rush
 * { on, level, since } is written in place every frame (level is the settled
 * level, 0..1) and 'rush' { on, level } is emitted on the begin, on each
 * deepening step and on the end. It changes no rule: scoring is the play
 * lane's.
 *
 * Round 8 (lane FAR): a second, quiet score at the TOP LEFT CORNER OF THE
 * VIDEO (hud/corner.js, one draw), in the room just outside the picture's rim
 * wherever it hangs (haze/bus.js), thin and in the room's tone at low
 * strength, ticking brighter only when the score grows; hidden while the
 * owner records a take. The `ui` option sizes it too.
 *
 * Round 9 (lane HOUSE): THE QUIET HUD of theater mode (hud/quiet.js). While
 * cut.theater is true (read every frame, since the picker sets the mode
 * between runs without a reload) there is no score, no corner score, no
 * streak meter, no streak, no gold diamond and no hit marks, and the waveform
 * draws no target kicks; the song line stays. The waveform starts soft in
 * every theater mode, one flip of `wave` away from the owner's own pick.
 *
 * Pass 27 (lane STREAK): THE STREAK BAR (hud/streakBar.js, two draws) under
 * the picture's foot, with the board: twelve cells toward the next Rush, the
 * streak's number standing on it as 3D digits; it takes the place of the
 * board's streak tile, and the waveform sinks under it (waveSinkDeg).
 *
 * Options: `ui` full | small | off (default full), `wave` off | soft | bright
 * (default bright), `rush` soft | strong | off (default soft; off also keeps
 * cut.rush closed, so nothing else reacts).
 * Dev knobs for stills: `rushdev=<0..1>` holds the mode open at that level,
 * `streakdev=<n>` starts the meter at n hits, `wavedev=perfect` lights the
 * now line's diamond and a shot mark every two seconds.
 * window.__cut.lanes.hud (api) is numbers and states only.
 * ==========================================================================*/

import * as kit from '../../../dtrh/engine/xr/ui/index.js';
import { beatAt } from '../core/contract.js';
import { lowShare } from '../../core/motion.js';
import { STREAK, createStreak, rushLevelOf, meterOf, settle, ease } from './streak.js';
import { MAX_MARKS, songLength, songMarks, packMarks, progressOf } from './song.js';
import { createUi, UI_CHOICES, UI_DEFAULT, UI_SCALE, LAYOUT, footRiseDeg } from './ui.js';
import { SHRINK, drawnShare } from '../sync/heart.js';   // round 10 (lane LEVELS): the picture is drawn at this share of its box
import { createRush, RUSH_CHOICES, RUSH_DEFAULT } from './rush.js';
import { WAVE, WAVE_CHOICES, WAVE_DEFAULT, createKicks, createTargets, kicksAhead, curvesAhead, hitEnv, sectionAt, hueKeys, neon, createLagEstimate } from './wave.js';
import { createWaveLook, PARTICLES } from './waveLook.js';
import { heartDropDeg, hazeBus } from '../haze/bus.js';
import { barAt, breathOf } from '../play/readyFx.js';   // pass 22 (lane READY): the Stillness mark breathes with the hand's ring
const _bar = { bar: 0, phase: 0 };
import { createCorner } from './corner.js';   // round 8 (lane FAR): the quiet score at the video's top left corner
import { tonePalette } from '../sync/tone.js';
import { createQuietChoice, quietWave, QUIET, hudParts } from './quiet.js';   // round 9 (lane HOUSE): the quiet hud
import { RUSH } from '../core/contract.js';
import { roomRate, createLadder, createSetTotal, holdLights, ramp, boardKnob, boardDev } from '../sync/room.js';   // pass 20 (lane ROOM); pass 22 (SCORE): the knobs
import { createBoard } from './board.js';   // pass 22 (lane SCORE): the scoreboard over the video
import { createRails } from './rails.js';   // pass 23 (lane HUD): the charge rails on the picture's sides
import { createCorners, cornersLive, cornerKnobs } from './corners.js';   // pass 24 (lane CUES): the head-locked corner glows
import { createChimes } from '../play/sound.js';   // pass 24 (lane CUES): the ready chimes
import { ROOM } from '../../core/state.js';   // pass 25 (lane CUES): the floor the bars stand over
import { createStreakBar, waveSinkDeg } from './streakBar.js';   // pass 27 (lane STREAK): the streak bar under the picture's foot
import { createRushWord } from './rushWord.js';   // pass 32 (lane SHOW): the Rush's word on the picture's top border

const num = (v, d) => { const n = Number(v); return Number.isFinite(n) ? n : d; };
const GOLD = '#ffd27a';
/** Pass 20 (lane ROOM): a phrase's flourish along the waveform: how long it runs out to the ends, how bright (guesses). */
export const FLOURISH = Object.freeze({ s: 0.9, amp: 0.9 });
const DEG_R = Math.PI / 180;

export async function mount({ THREE, renderer, field, scene, world = null, xr, dome, cut, boot, params }) {
  const host = field || scene;
  const switches = boot && boot.switches;
  const canvasFn = (w, h) => { const c = document.createElement('canvas'); c.width = w; c.height = h; return c; };
  const q = params || new URLSearchParams(typeof location !== 'undefined' ? location.search : '');

  const ui = createUi({ THREE, kit, parent: host, createCanvas: canvasFn });
  const wave = createWaveLook({ THREE, parent: ui.group, dist: LAYOUT.dist });
  const rush = createRush({ THREE, field: host });
  const corner = createCorner({ THREE, kit, parent: host, createCanvas: canvasFn });
  const offs = [];
  // pass 22 (lane SCORE): THE BOARD over the top band of the video. With it on (the default) it takes the place of the
  // corner score, the foot's score, streak meter, charge arc and set total, and the waveform's four lights; board=off
  // builds nothing and the hud is the one of pass 21 exactly.
  const board = boardKnob(q) !== 'off' ? createBoard({ THREE, kit, parent: host, createCanvas: canvasFn }) : null;
  // pass 23 (lane HUD): the charge rails on the picture's sides, the ready signs he sees without looking (one draw)
  const rails = board ? createRails({ THREE, parent: host }) : null;
  const railView = { show: 0, face: null, r: 5, cut, t: 0, low: 0, tone: null, world, floorY: ROOM.floorY };   // pass 25: the floor's cut
  // pass 27 (lane STREAK): the streak bar under the picture's foot (two draws), with the board; it takes the place of
  // the board's streak tile. board=off builds nothing
  const sbar = board ? createStreakBar({ THREE, kit, parent: host, createCanvas: canvasFn }) : null;
  const sview = { show: 0, size: 1, face: null, r: 5, cut, t: 0, low: 0, tone: null, world, floorY: ROOM.floorY, dev: null };
  const sdev = { n: null, full: false };
  // pass 32 (lane SHOW; the owner: "make the rush visible with a text above the video (the top border, pretty big)"):
  // "rush" and the buff's name inside the picture's top border while a Rush runs (one draw), with the board
  const rword = board ? createRushWord({ THREE, kit, parent: host, createCanvas: canvasFn }) : null;
  const rwView = { on: false, name: null, face: null, r: 5, size: 1, low: 0, tone: null };
  // pass 27 (lane CHAIN): hud/boardFlames.js mounts here with one line, when it lands
  // pass 24 (lane CUES): blue lower left while the slow-mo is ready, orange lower right while the Laser is, riding with
  // the head (xr.head: on the flat page nothing draws there); one quiet recorded chime at each moment of ready
  const corners = createCorners({ THREE, parent: (xr && xr.head) || null, place: cornerKnobs(q) });   // pass 25: cornerdeg=, cornergain=
  const chimes = createChimes({ cut });
  const cues = { chimes: 0, hushes: 0 };
  const _cbar = { bar: 0, phase: 0 };
  const bdev = { x: 0, lost: false, rush: false, s: null, slow: 1 };
  for (const w of boardDev(q)) {
    if (w === 'slowready') bdev.slow = 0.125;   // third pass: the sockets' opening ring at an eighth of its speed, for stills
    else if (/^x[1-8]$/.test(w)) bdev.x = Number(w.slice(1));
    else if (w === 'lost') bdev.lost = true;
    else if (w === 'rush') bdev.rush = true;
    else if (/^s[0-9]+$/.test(w)) bdev.s = Number(w.slice(1));
  }
  if (bdev.s != null || bdev.rush) { sdev.n = bdev.s != null ? bdev.s : 12; sdev.full = bdev.rush; sview.dev = sdev; }   // pass 27: boarddev=s5 | rush hold the bar too
  const B = { shown: false };
  const boardShown = () => !!board && cut.flowOn && !cut.theater && !cut.recording;

  let uiChoice = UI_DEFAULT, rushChoice = RUSH_DEFAULT, waveChoice = WAVE_DEFAULT;
  const waveQuiet = createQuietChoice({ quiet: QUIET.wave, when: quietWave });   // round 9 (lane HOUSE)
  let waveShown = null;
  if (switches && switches.option) {
    uiChoice = switches.option('ui', UI_CHOICES, UI_DEFAULT);
    rushChoice = switches.option('rush', RUSH_CHOICES, RUSH_DEFAULT);
    waveChoice = switches.option('wave', WAVE_CHOICES, WAVE_DEFAULT);
    if (switches.onOption) {
      offs.push(switches.onOption('ui', (v) => { uiChoice = v; ui.setChoice(v); }));
      offs.push(switches.onOption('rush', (v) => { rushChoice = v; rush.setChoice(v); if (v === 'off') closeRush(); }));
      offs.push(switches.onOption('wave', (v) => { waveChoice = WAVE_CHOICES.includes(v) ? v : WAVE_DEFAULT; waveQuiet.flipped(cut.mode); showWave(); }));
    }
  }
  ui.setChoice(uiChoice);
  rush.setChoice(rushChoice);
  /** Round 9 (lane HOUSE): the waveform's choice in force: soft in a theater run unless he flipped it there. */
  function showWave() { const v = waveQuiet.value(cut.mode, waveChoice); if (v !== waveShown) { waveShown = v; wave.setChoice(v); } }
  showWave();
  offs.push(cut.on('mode', () => { showWave(); retarget(); if (cut.theater) closeRush(); }));

  // ---------------------------------------------------------------- colours -
  // the waveform's three hues (middle, body, ends) for the section in force, pushed to neon, walking to the next
  // section's over about a second
  let pal = null;
  const hue = { cur: [[1, 0.85, 0.95], [1, 0.3, 0.7], [0.6, 0.4, 1]], want: [[1, 0.85, 0.95], [1, 0.3, 0.7], [0.6, 0.4, 1]], kind: null };
  const hexOf = (key) => (key === 'gold' ? GOLD : (pal && pal[key]) || (pal && pal.accent) || '#ff69b4');
  function aimHues(kind) {
    const keys = hueKeys(kind);
    for (let i = 0; i < 3; i++) { const c = neon(hexOf(keys[i]), i === 0 ? 0.7 : 0.6); hue.want[i][0] = c[0]; hue.want[i][1] = c[1]; hue.want[i][2] = c[2]; }
    hue.kind = kind;
  }
  // round 6 (lane TONE): while a section's tone is in force (cut.tone, sync/tone.js) the instrument's glow, its
  // waveform's hues and the streak's rim are the tone's palette instead of the preset's, repainted on each 'tone'
  let tonePal = null;
  const paint = () => {
    pal = tonePal && cut.tone.index >= 0 ? tonePal : dome && dome.preset && dome.preset.palette;
    if (pal) { ui.setPalette(pal); rush.setPalette(pal); }
    aimHues(hue.kind || 'intro');
  };
  paint();
  wave.setGold(neon(GOLD, 0.7));
  if (dome && dome.on) offs.push(dome.on('preset', paint));
  offs.push(cut.on('tone', (e) => { if (e && e.a && e.b) { tonePal = tonePalette(e.a, e.b); paint(); } }));

  // ---------------------------------------------------------------- streak --
  const streak = createStreak();
  const dev = { level: q.get('rushdev'), count: q.get('streakdev'), wave: q.get('wavedev') };
  const forced = dev.level != null ? Math.max(0, Math.min(1, num(dev.level, 0))) : null;
  if (dev.count != null) streak.state.count = Math.max(0, Math.floor(num(dev.count, 0)));
  const lvl = { x: 0, v: 0 };
  const S = { footRise: 0, sink: 0, sinkUsed: 0, show: 0, fill: 0, target: 0, kick: 0, beatSheen: 0, phaseSeen: false, events: 0, marks: new Float32Array(MAX_MARKS * 4), markN: 0, markList: [], len: 0, lenKey: '' };

  function tell(on, level) { S.events++; cut.emit('rush', { on, level }); }
  function closeRush() {
    const ev = streak.reset();
    if (cut.rush.on || (ev && ev.kind === 'end')) { cut.rush.on = false; tell(false, 0); }
  }
  function onScore(s) {
    if (cut.theater) return;   // round 9 (lane HOUSE): no streak in a theater run
    if (cut.flowOn) return;    // pass 20 (lane ROOM): with the round 12 rules the mode follows 'buff' (below)
    const ev = streak.score(s);
    if (!ev || rushChoice === 'off') return;
    if (ev.kind === 'begin') { cut.rush.on = true; cut.rush.since = cut.time(); tell(true, ev.level); }
    else if (ev.kind === 'deepen') tell(true, ev.level);
    else if (ev.kind === 'end' && cut.rush.on) { cut.rush.on = false; tell(false, 0); }
  }
  offs.push(cut.on('score', onScore));
  offs.push(cut.on('beat', (b) => { if (cut.phase === 'play' && rushChoice !== 'off') rush.beat(!!(b && b.downbeat)); }));
  offs.push(cut.on('phase', (p) => { if (p !== 'play') closeRush(); }));
  // pass 20 (lane ROOM): THE RUSH. With the round 12 rules (cut.flowOn) the mode opens on 'buff' on and closes softly
  // on 'buff' off; hits in the Rush deepen it every STREAK.stepCuts, as the old streak did. flow=off keeps the old rule.
  const R = { hits: 0, step: 0 };
  offs.push(cut.on('buff', (e) => {
    if (!e || !cut.flowOn) return;
    if (e.on && rushChoice !== 'off' && !cut.theater) {
      R.hits = 0; R.step = 1;
      if (!cut.rush.on) { cut.rush.on = true; cut.rush.since = cut.time(); }
      tell(true, rushLevelOf(1));
    } else if (!e.on) { R.step = 0; if (cut.rush.on) { cut.rush.on = false; tell(false, 0); } }
  }));
  const onRushHit = (e) => {
    if (!cut.flowOn || !cut.buff.on || !cut.rush.on || !e || e.by === 'beat' || e.by === 'gaze' || e.by === 'edge') return;
    R.hits++;
    const step = Math.min(STREAK.levels.length, 1 + Math.floor(R.hits / STREAK.stepCuts));
    if (step > R.step) { R.step = step; tell(true, rushLevelOf(step)); }
  };
  for (const ev of ['pop', 'cut', 'wordcut']) offs.push(cut.on(ev, onRushHit));

  // ---------------------------------------------------------------- the Stillness and the phrase (pass 20) ----
  // the waveform holds to a line with four lights while the field stands still, the set's total shows after its
  // release, and a phrase runs a flourish out along the band
  const total = createSetTotal();
  const lightsWant = new Float32Array(4), lightsNow = new Float32Array(4);
  const P20 = { hold: 0, flourAge: 9, totals: 0, phrases: 0 };
  offs.push(cut.on('release', () => total.release(cut.score ? cut.score.score : 0)));
  offs.push(cut.on('markpop', (e) => total.markpop(!!(e && e.last))));
  offs.push(cut.on('still', (e) => { if (e && !e.on && e.cancelled) total.cancel(); }));
  offs.push(cut.on('phrase', () => { if (cut.phase === 'play' && !cut.theater) { P20.flourAge = 0; P20.phrases++; } }));
  const ladder = createLadder();
  if (board) {
    offs.push(cut.on('beat', (b) => { if (cut.phase === 'play') board.beat(cut.time(), !!(b && b.downbeat)); }));
    offs.push(cut.on('mult', (e) => { if (e && e.dir === 'up' && boardShown() && cut.phase === 'play') { board.stepUp(); P20.flourAge = 0; } }));
    offs.push(cut.on('streak', (e) => { if (e && e.dir === 'lost' && boardShown()) { board.lost(e.was, cut.mult ? cut.mult.x : 1, cut.time()); if (sbar) sbar.lost(e.was); } }));
    for (const ev of ['pop', 'cut', 'wordcut']) offs.push(cut.on(ev, (e) => { if (e && e.by !== 'edge' && e.by !== 'beat' && e.by !== 'gaze') board.hit(!!e.onBeat); }));
    offs.push(cut.on('release', (e) => { if (e && e.n > 0) board.release(); }));
    offs.push(cut.on('markpop', (e) => board.markpop(!!(e && e.last))));
    offs.push(cut.on('still', (e) => { if (e && !e.on) board.cancel(); }));
  }

  // ---------------------------------------------------------------- song ----
  function remark() {
    S.len = songLength(cut.track, cut.level);
    S.markList = songMarks(cut.grid && cut.grid.sections, S.len, cut.level && cut.level.drops);
    S.markN = packMarks(S.markList, S.marks);
    S.lenKey = `${S.len}|${S.markN}`;
  }
  for (const ev of ['grid', 'level', 'track']) offs.push(cut.on(ev, remark));
  remark();

  // ---------------------------------------------------------------- wave ----
  const W = {
    kicks: createKicks(cut.level), targets: createTargets(), lag: createLagEstimate(),
    packed: new Float32Array(WAVE.kicks * 4), kickN: 0, curves: new Float32Array(WAVE.samples * 4), fromLevel: false,
    marks: new Float32Array(WAVE.marks * 4), markNext: 0, perfect: 0, bloom: 0, hit: 0, morph: 0,
    lastArrived: -1e9, tE: 0, sec: { index: -1, kind: '', energy: 0.5 }, perfects: 0, shots: 0, arrivals: 0, devNext: 2,
  };
  // round 9 (lane HOUSE): in a theater run nothing is there to shoot, so no kick stands taller for a target
  const retarget = () => W.targets.set(cut.theater ? null : cut.plan, cut.theater ? null : cut.words);
  offs.push(cut.on('level', (l) => { W.kicks = createKicks(l); W.lag.reset(); }));
  offs.push(cut.on('plan', retarget));
  offs.push(cut.on('words', retarget));
  retarget();
  offs.push(cut.on('onset', (o) => { if (o && Number.isFinite(o.t)) W.lag.note(cut.time(), o.t); }));
  offs.push(cut.on('drop', () => { if (cut.phase === 'play') wave.burst(Math.round(PARTICLES.dropBurst * (1 - 0.5 * lowShare())), 0.5, WAVE.halfW * 0.6, 0.2); }));
  function perfect() { W.perfect = 1; W.perfects++; }
  const onHit = (e) => { if (e && e.onBeat && !cut.theater) perfect(); };
  for (const ev of ['pop', 'cut', 'wordcut']) offs.push(cut.on(ev, onHit));
  // each shot that hit leaves a dot where it fell against the beat: early to the left, late to the right (drawn
  // three times the window's own scale, so a near miss reads as near and a perfect one sits on the line)
  function mark(err, onBeat) {
    const i = W.markNext; W.markNext = (W.markNext + 1) % WAVE.marks;
    const x = Math.max(-4, Math.min(4, (err / WAVE.windowS) * WAVE.halfW * 3));
    W.marks[i * 4] = x; W.marks[i * 4 + 1] = 1; W.marks[i * 4 + 2] = onBeat ? 1 : 0;
  }
  offs.push(cut.on('shot', (s) => {
    W.shots++;
    if (!s || !s.hit || cut.theater) return;   // round 9 (lane HOUSE): no hit marks in a theater run
    const j = cut.judge(Number.isFinite(s.t) ? s.t : cut.time());
    mark(j.err, j.onBeat);
  }));
  // round 5 (lane TAKE's ask, wired by lane TUNE): each press the owner records leaves the same tick, so he sees his
  // press land against the beat while he makes a level
  offs.push(cut.on('tap', (p) => { if (p && Number.isFinite(p.t)) { const j = cut.judge(p.t); mark(j.err, j.onBeat); } }));

  // ---------------------------------------------------------------- frame ---
  // pass 31 (lane HUD): the picture's face as haze/bus.js heartFaceDeg says it (null before the light shell has said),
  // into one object of this mount's, so the frame allocates nothing
  const _face = { halfAz: 0, halfEl: 0, el: 0, lo: 0, hi: 0 };
  function faceNow() {
    const h = hazeBus.heart;
    if (!h.set) return null;
    _face.halfAz = h.halfAz / DEG_R; _face.halfEl = h.halfEl / DEG_R; _face.el = h.el / DEG_R;
    _face.lo = _face.el - _face.halfEl; _face.hi = _face.el + _face.halfEl;
    return _face;
  }
  const view = { show: 0, score: 0, fill: 0, full: false, progress: 0, songOn: false, marks: S.marks, markN: 0, ahead: 0.05, kick: 0, beat: 0, rush: 0, quiet: false };
  const rview = { level: 0, kick: 0, low: 0 };
  const cview = { show: 0, size: 1, score: 0, face: null, r: 5, tone: null };
  const bview = { show: 0, size: 1, score: 0, t: 0, face: null, r: 5, tone: null, low: 0, rate: 1, cut, dev: bdev };   // pass 22
  const wview = { show: 0, songT: 0, kicks: W.packed, kickN: 0, curves: W.curves, hit: 0, bloom: 0, perfect: 0, marks: W.marks, low: 0, morph: 0 };

  function frameWave(dt, t, playing, low) {
    // the eye time: the room draws the sound when it reaches the ear, so the peaks meet the now line when the kick
    // is heard (the sync lane's own lag, read off its 'onset' events)
    const tE = t - W.lag.s;
    W.tE = tE;
    W.kickN = kicksAhead(W.kicks, cut.grid, W.targets, tE, W.packed);
    W.fromLevel = curvesAhead(cut.level, tE, cut.energy, W.curves);
    W.hit = hitEnv(W.packed, W.kickN);
    // a kick arriving on the now line: a soft burst of motes (once per kick, never across a seek)
    for (let k = 0; k < W.kickN; k++) {
      const a = W.packed[k * 4];
      if (a > 0 || a < -0.1) continue;
      const tk = tE + a;
      if (tk > W.lastArrived + 0.03 && playing) {
        W.lastArrived = tk; W.arrivals++;
        const s = W.packed[k * 4 + 1], tg = W.packed[k * 4 + 2] > 0.5;
        const n = Math.round((PARTICLES.kickBurst[0] + (PARTICLES.kickBurst[1] - PARTICLES.kickBurst[0]) * s) * (tg ? 1 : 0.6) * (1 - 0.5 * low));
        wave.burst(n, tg ? 0.4 : 0, 1.2, WAVE.halfH * 0.3);
      }
    }
    if (tE < W.lastArrived - 0.5) W.lastArrived = tE - 1;   // a seek back: arrivals start again
    // the colours walk to the section in force, and drift slowly
    sectionAt(cut.grid && cut.grid.sections, tE, W.sec);
    const kind = W.sec.kind || 'intro';
    if (kind !== hue.kind) aimHues(kind);
    for (let i = 0; i < 3; i++) for (let c = 0; c < 3; c++) hue.cur[i][c] = ease(hue.cur[i][c], hue.want[i][c], dt, 0.4);
    wave.setColours(hue.cur[0], hue.cur[1], hue.cur[2]);
    W.morph += dt * (0.25 + 0.35 * (W.sec.energy || 0.5)) * (1 - 0.5 * low);
    // the drop blooms over a third of a second and lets go over two
    const e = cut.energy || {};
    const bloomTo = Math.max(0, Math.min(1, e.drop || 0)) * (1 - 0.5 * low);
    W.bloom = ease(W.bloom, bloomTo, dt, bloomTo > W.bloom ? 0.12 : 0.7);
    W.perfect = Math.max(0, W.perfect - (dt > 0 ? dt / 0.5 : 0));
    for (let i = 0; i < WAVE.marks; i++) W.marks[i * 4 + 1] = Math.max(0, W.marks[i * 4 + 1] - (dt > 0 ? dt / WAVE.markS : 0));
    if (dev.wave === 'perfect' && playing && t >= W.devNext) { W.devNext = t + 2; perfect(); mark(0.02, true); }

    wview.show = S.show; wview.songT = tE; wview.kickN = W.kickN; wview.hit = W.hit; wview.bloom = W.bloom;
    wview.perfect = W.perfect * W.perfect * (3 - 2 * W.perfect); wview.low = low; wview.morph = W.morph;
    // pass 20 (lane ROOM): the held line and its four lights in a Stillness (each change over 0.3 s at least), the
    // multiplier's warmth (steps 2 and 3), and a phrase's flourish running out along the band over FLOURISH.s
    P20.hold = ramp(P20.hold, cut.still.on ? 1 : 0, dt, 0.3, 0.45);
    holdLights(cut.still.on, cut.still.left, lightsWant);
    for (let i = 0; i < 4; i++) lightsNow[i] = ramp(lightsNow[i], lightsWant[i], dt, 0.3, 0.3);
    ladder.step(dt, cut.mult ? cut.mult.x : 1);
    P20.flourAge += dt > 0 ? dt : 0;
    const fu = P20.flourAge / FLOURISH.s;
    wview.hold = P20.hold; wview.lights = B.shown ? null : lightsNow; wview.warm = ladder.wave;   // pass 22: the lights moved to the board
    wview.flourPos = Math.min(1, fu); wview.flourAmp = fu < 1 ? FLOURISH.amp * Math.min(1, P20.flourAge / 0.3) * (1 - fu) * (1 - 0.5 * low) : 0;
    wave.frame(dt, wview);
  }

  function frame(dt) {
    if (tonePal && cut.tone.index < 0 && pal === tonePal) paint();   // TONE: the tone let go (a new song): the preset's again
    const parts = hudParts(cut.theater);   // round 9 (lane HOUSE): the quiet hud, read per frame
    showWave();
    const t = cut.time();
    const playing = cut.phase === 'play';
    const low = lowShare();
    S.show = ease(S.show, playing ? 1 : 0, dt, 0.25);
    // the mode's level: the step's level, settled (a rise of about 0.9 s, a fall of about 1.8 s), or the dev hold
    const open = rushChoice !== 'off' && (forced != null ? forced > 0 : cut.rush.on);
    // pass 20 (lane ROOM): with the rules the level is the Rush's step, thinning over its last two bars so its end is
    // no surprise
    const flowRush = cut.flowOn && forced == null;
    const thin = flowRush && cut.buff.on ? 0.5 + 0.5 * Math.max(0, Math.min(1, (cut.buff.left * RUSH.bars) / 2)) : 1;
    const target = rushChoice === 'off' ? 0 : forced != null ? forced : cut.rush.on ? rushLevelOf(flowRush ? R.step : streak.state.step) * thin : 0;
    settle(lvl, playing || forced != null ? target : 0, dt, STREAK.riseS, STREAK.fallS);
    if (forced != null && !cut.rush.on && forced > 0) { cut.rush.on = true; cut.rush.since = t; }
    cut.rush.level = lvl.x;
    // the meter: charges with each hit, drains softly on a break, full while the mode is open
    // pass 20 (lane ROOM): with the rules the meter counts cut.buff.count of RUSH.hits and drains with the Rush's time
    S.target = forced != null && forced > 0 ? 1 : flowRush ? (cut.buff.on ? cut.buff.left : Math.min(1, cut.buff.count / RUSH.hits)) : meterOf(streak.state.count);
    S.fill = ease(S.fill, S.target, dt, S.target > S.fill ? STREAK.meterRiseS / 3 : STREAK.drainS / 3);
    const e = cut.energy || {};
    S.kick = Math.max(0, Math.min(1, e.kick || 0));
    // the beat's phase for the meter's sheen: the sync lane's (drawn when the sound reaches the ear) once it writes
    // one, else the grid's own
    if ((e.beatPhase || 0) > 0) S.phaseSeen = true;
    S.beatSheen = S.phaseSeen ? (e.beatPhase || 0) : beatAt(cut.grid, t).phase;
    if (songLength(cut.track, cut.level) !== S.len) remark();   // pass 31: compared as a number (it was a new string a frame)

    // round 6 (lane TUNE): a portrait video hangs lower; the instrument at its foot and the streak's vanishing point
    // come down with it (haze/bus.js, written by the sync lane's light shell)
    const drop = heartDropDeg();
    // round 10 (lane LEVELS): the picture is drawn a tenth smaller about its middle, so its foot rose; the instrument
    // rises as much and keeps its place under the foot (the streak's vanishing point is the picture's middle: unmoved)
    S.footRise = footRiseDeg(hazeBus.heart.halfEl / DEG_R, drop > 0 ? drawnShare(hazeBus.heart.halfAz, hazeBus.heart.halfEl) : SHRINK);   // pass 26: a portrait picture is smaller again; pass 27: a landscape one too
    S.sinkUsed = S.sink;
    ui.setDrop(drop - S.footRise + S.sinkUsed); rush.setDrop(drop);   // pass 27 (STREAK): the waveform sinks under the streak bar
    ui.place(lvl.x, S.kick * (1 - 0.5 * low));
    view.show = S.show;
    view.score = (cut.score && cut.score.score) || 0;
    view.fill = S.fill;
    view.full = open && lvl.x > 0.05;
    view.progress = progressOf(t, S.len);
    view.songOn = S.len > 0;
    view.markN = S.markN;
    view.ahead = S.len > 0 ? LAYOUT.aheadS / S.len : 0.05;
    view.kick = S.kick;
    view.beat = S.beatSheen;
    view.rush = lvl.x;
    view.score = parts.score ? view.score : 0;
    view.quiet = !parts.score;
    // pass 22 (lane SCORE): with the board the foot keeps only its song line (no score, no meter, no charge arc)
    B.shown = boardShown();
    if (B.shown) view.quiet = true;
    if (!parts.meter) view.fill = 0;
    // pass 20 (lane ROOM): the Stillness charge by the meter (only with the rules on, in play)
    view.chargeOn = cut.flowOn && parts.meter && !cut.recording ? 1 : 0;
    view.charge = cut.still.on || cut.still.catching ? 0 : cut.still.charge;
    view.ready = cut.still.ready ? 1 : 0;
    view.breath = cut.still.ready && !cut.still.on ? breathOf(barAt(cut.grid, t, _bar).phase, low > 0.5) : 0;   // pass 22 (READY): with the hand's ring
    ui.frame(dt, view);
    const tot = total.frame(dt, cut.score ? cut.score.score : 0);
    if (tot) P20.totals = total.stats.shown;
    ui.total(tot && parts.score && !B.shown ? tot.total : null, tot ? tot.alpha * S.show : 0);
    // round 8 (lane FAR): the quiet score at the video's top left corner, where the picture hangs now; never while
    // the owner records a take (nothing is scored then)
    cview.show = cut.recording || !parts.corner || B.shown ? 0 : S.show;
    cview.size = UI_SCALE[uiChoice] || 0;
    cview.score = view.score;
    cview.face = faceNow();   // pass 31: heartFaceDeg's numbers, written in place (it answered a new object a frame)
    cview.r = hazeBus.heart.r;
    cview.tone = cut.tone;
    cview.mult = cut.flowOn ? cut.mult : null;   // pass 20 (lane ROOM): "x3" beside the number
    corner.frame(dt, cview);
    if (board) {
      bview.show = B.shown ? S.show : 0; bview.size = UI_SCALE[uiChoice] || 0; bview.score = (cut.score && cut.score.score) || 0;
      bview.t = t; bview.face = cview.face; bview.r = cview.r; bview.tone = cut.tone; bview.low = low; bview.rate = roomRate(cut);
      board.frame(dt, bview);
    }
    if (rails) {   // pass 23 (lane HUD): with the board, while a level plays
      railView.show = B.shown && cut.phase === 'play' ? S.show : 0; railView.face = cview.face; railView.r = cview.r;
      railView.t = t; railView.low = low; railView.tone = cut.tone;
      rails.frame(dt, railView);
    }
    if (sbar) {   // pass 27 (lane STREAK): the streak bar, with the board, while a level plays
      sview.show = B.shown && playing ? S.show : 0; sview.size = UI_SCALE[uiChoice] || 0; sview.face = cview.face; sview.r = cview.r;
      sview.t = t; sview.low = low; sview.tone = cut.tone; sview.slow = bdev.slow;
      sbar.frame(dt, sview);
      // the waveform's tallest peak (1.9 of its half height) stays under the bar's foot, its song line over the floor
      const sp = sbar.place(), mid = LAYOUT.el - (drop - S.footRise), st = sbar.floorNear();
      const sink = sbar.group.visible && Number.isFinite(sp.bottom) ? waveSinkDeg(sp.bottom, mid + 1.9 * WAVE.halfH, mid + LAYOUT.songY - 0.5, st) : 0;
      S.sink = ease(S.sink, sink, dt, 0.25);
    }
    if (rword) {   // pass 32 (lane SHOW): the Rush's word, while a Rush runs in a level (the board's dev rush holds it too)
      const buffOn = !!(cut.buff && cut.buff.on);
      rwView.on = B.shown && playing && (buffOn || (!cut.flowOn && !!cut.rush.on) || (forced != null && forced > 0) || bdev.rush);
      rwView.name = buffOn ? cut.buff.kind : bdev.rush ? 'chain' : null;
      rwView.face = cview.face; rwView.r = cview.r; rwView.size = UI_SCALE[uiChoice] || 0; rwView.low = low; rwView.tone = cut.tone;
      rword.frame(dt, rwView);
    }
    {   // pass 24 (lane CUES): the corner glows and their chimes (the moment of ready is the glow's own)
      const lowC = low > 0.5;
      const breath = lowC ? 0.5 : breathOf(barAt(cut.grid, t, _cbar).phase, false);
      const m = corners.frame(dt, cut, cornersLive(cut), lowC, breath);
      if (playing) chimes.warm();   // the bus is made on the first gesture: the chimes decode as soon as it runs
      if (m & 1 && chimes.play('slow')) cues.chimes++;
      if (m & 2 && chimes.play('laser')) cues.chimes++;
    }
    frameWave(dt, t, playing, low);

    rview.level = lvl.x;
    rview.kick = S.kick;
    rview.low = low;
    rush.frame(dt * roomRate(cut), rview);   // pass 20 (lane ROOM): the speed streaks slow with the field in a Stillness
  }

  // pass 20 (lane ROOM): the mode's three draws and the set's total are hidden at rest, so main.js's warmScene skips
  // them; compile them here once, so the first Rush and the first total never stall a frame
  let warmed = 0;
  function warmHidden() {
    if (!renderer || !renderer.compile || !boot || !boot.activeCamera) return;
    const hidden = [rush.lines, rush.rim, rush.rings, ui.tpanel.mesh, ...(board ? [board.group, board.plate, board.text] : []), ...(rails ? [rails.mesh] : []), ...(sbar ? [sbar.group, sbar.bar, sbar.digits] : []), ...(rword ? [rword.group, rword.mesh] : [])];   // pass 23 (HUD): the rails; pass 27: the streak bar; pass 32: the Rush's word
    const was = hidden.map((m) => m.visible);
    try { for (const m of hidden) m.visible = true; renderer.compile(host, boot.activeCamera(), scene || null); warmed++; } catch (e) { /* compiled on first use */ }
    hidden.forEach((m, i) => { m.visible = was[i]; });
    if (corners.mesh) {   // pass 24 (CUES): the corner glows hang on the head, outside the field: compiled on their own
      const cv = corners.mesh.visible;
      try { corners.mesh.visible = true; renderer.compile(corners.mesh, boot.activeCamera(), scene || null); } catch (e) { /* compiled on first use */ }
      corners.mesh.visible = cv;
    }
    try { chimes.warm(); } catch (e) { /* decoded once the bus runs */ }
  }
  warmHidden();
  if (xr && xr.on) { const off = xr.on('start', warmHidden); if (typeof off === 'function') offs.push(off); }
  const r3 = (v) => Math.round(v * 1000) / 1000;
  const liveMarks = () => { let n = 0; for (let i = 0; i < WAVE.marks; i++) if (W.marks[i * 4 + 1] > 0) n++; return n; };
  const api = {
    /** pass 22 (lane SCORE): the house is paused (its pill sits over the board's total): the board fades out over 0.3 s
     *  and back on resume. The house calls this every frame with real time, also while the lanes' frames are held. */
    hush(dt, on) {
      if (board) board.hush(dt, on);
      if (rword) rword.hush(dt, on);   // pass 32 (lane SHOW): the Rush's word fades with the board
      // pass 24 (CUES): a card or the Y menu: the corners fade out on real time and a chime still sounding stops
      if (corners.hush(dt, on)) { chimes.hush(); cues.hushes++; }
    },
    /** Pass 24 (lane CUES): the corner glows and the chimes, numbers only. */
    cues: () => ({ corners: corners.stats(), chimes: chimes.stats(), played: cues.chimes, hushes: cues.hushes }),
    state() {
      return {
        ui: uiChoice, rush: rushChoice, wave: waveChoice, waveShown, quiet: !!cut.theater, footRise: +S.footRise.toFixed(2), streak: { count: streak.state.count, step: streak.state.step, on: streak.state.on },
        mode: { on: cut.rush.on, level: +cut.rush.level.toFixed(3), since: +cut.rush.since.toFixed(2), events: S.events, forced },
        meter: +S.fill.toFixed(3), song: { len: +S.len.toFixed(2), marks: S.markN, progress: +progressOf(cut.time(), S.len).toFixed(4) },
        waveform: {
          kicks: W.kicks ? W.kicks.source : 'grid', kickN: W.kickN, next: W.kickN ? r3(W.packed[0] >= 0 ? W.packed[0] : (W.packed[4] || 99)) : null,
          targets: W.targets.n, curves: W.fromLevel ? 'level' : 'live', lagMs: Math.round(W.lag.s * 1000), lagReads: W.lag.count,
          hit: r3(W.hit), bloom: r3(W.bloom), perfects: W.perfects, marks: liveMarks(), shots: W.shots, arrivals: W.arrivals, section: W.sec.kind,
        },
        look: { ui: ui.stats(), wave: wave.stats(), rush: rush.stats(), corner: corner.stats(), board: board ? board.stats() : null, rails: rails ? rails.stats() : null, corners: corners.stats(), streakBar: sbar ? sbar.stats() : null, rushWord: rword ? rword.stats() : null, waveSink: Math.round(S.sinkUsed * 1000) / 1000 },   // pass 23 (HUD): rails; pass 24 (CUES): corners
        room: { hold: r3(P20.hold), lights: Array.from(lightsNow, r3), warm: r3(ladder.wave), totals: P20.totals, phrases: P20.phrases,
          rushStep: R.step, rushHits: R.hits, compiled: warmed },
      };
    },
  };

  return {
    api, frame,
    dispose() { for (const off of offs) { try { off(); } catch (e) { /* ignore */ } } wave.dispose(); ui.dispose(); rush.dispose(); corner.dispose(); if (board) board.dispose(); if (rails) rails.dispose(); if (sbar) sbar.dispose(); if (rword) rword.dispose(); corners.dispose(); chimes.dispose(); },
  };
}
