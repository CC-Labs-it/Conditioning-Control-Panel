/* ============================================================================
 * dome/cut/play/index.js - the PLAY lane of the cut game (working title Deep
 * Cut), round 4, lane SHOOT: the shooter.
 *
 *   mount({ THREE, renderer, scene, world, field, xr, dome, media, cut, boot, shell, params })
 *     -> { api, frame(dt), dispose() }
 *
 * The owner, in the headset: "lets make it a shooter, where the 3d words,
 * images and bubbles become shootable ... at any moment (when far away or
 * close or traveling)", and "I cant stress this enough, you can shoot things
 * at any time, tho in synch with the beat gives a bonus and a perfect (little
 * text on where we hit, fading soon)".
 *
 * THE RULE ABOVE ALL RULES. Anything in the air can be shot at any moment: the
 * frame it appears (its plan entry's `at`, when it is still swelling in from
 * nothing and counts for the aim as at least rules.js AIM.minR), far away,
 * travelling, close, until the frame it is gone. There is no grace, no window
 * and no least distance anywhere in this file. Each frame runs in this order so
 * that holds to the frame: deal what appears now, move everything, retire what
 * is over, resolve every shot pressed since the last frame against exactly what
 * is left, then draw it. What is drawn is what can be hit.
 *
 * The shot. Each hand shows a faint aim line (the session's white laser is set
 * aside while the level plays and drawn again for the panels) and a small soft
 * dot where its aim meets the first target, so the player sees what a shot
 * would take. A trigger press (selectstart: one press, one shot; holding does
 * nothing more) fires ONE shot along that hand's ray; on the flat page a click
 * fires along the pointer's ray. A shot is a quick bolt of light from the hand
 * to the hit point (out into the room on a miss), a small flare at the hand, a
 * short haptic kick and the soft recorded snap (sound.js). The nearest target
 * on the aim wins (rules.js aimBall, aimBox, betterAim: a real entry beats a
 * near miss, the cone is PLAY.aimConeDeg and wider for far targets). It may be
 * a bubble, a card (both this lane's) or a word (cut.live.words, written by
 * the words lane). Emitted: 'shot' for every press, then 'pop' (a bubble),
 * 'cut' (a card) or 'wordcut' (a word) with err, onBeat, point and hand.
 *
 * Perfect. Every hit scores (rules.js SCORE); a hit that cut.judge puts on
 * the beat scores double and shows a small PERFECT at the hit point, rising a
 * little and gone in about half a second, with its points beside it; an
 * off-beat hit shows only its points. The streak counts hits in a row and only
 * eases down with time while targets are in the air. A shot into the room
 * costs nothing.
 *
 * The targets (the plan: cut.plan from the sync lane, sync/plan.js; with no
 * plan the lane's own, rules.js ownTarget). Every target appears PLAY.leadS
 * before a kick and ripens on it (rules.js ripen: it swells in from nothing,
 * a ring closes onto it and it is at its fullest exactly on the kick).
 *   bubble   of a kind it shows (subliminal, spiral, glitch, flash), out at
 *            PLAY.farDist; it floats PLAY.bubbleLifeBeats beats after its kick
 *            and fades. Shot: subliminal, spiral and glitch play the dome's own
 *            effect (payload.js, emits 'payload'); flash throws PLAY.flashCards
 *            picture cards at the player, each a target like any card.
 *   card     a lone picture card (real Scrolller stills from `media`,
 *            pictures.js) that ripens far out, then floats toward the player,
 *            growing (rules.js cardPath), to the edge, where it waits a moment
 *            and dissolves softly (rules.js edgeLook; no payload any more).
 * What nobody shoots just leaves: 'miss' is emitted and nothing else changes.
 *
 * ROUND 5, lane APPROACH (the owner: "bubbles should come toward us and be
 * poppable throughout, the later we pop them, the less time we got when
 * things spown or the longer the effect and stronger lasts"). A bubble no
 * longer floats in place: from the frame it appears it comes straight at the
 * player (rules.js approachAt), its body shrinking as it nears so it grows to
 * the eye without filling the view, to the edge the cards use (edgeOf,
 * strikeDist), reached PLAY.approachBeats beats after its kick (approachEnd).
 * Its ring still closes on its kick. Its POWER is its share of that way when it
 * pops (powerAt): 'pop' and 'payload' carry it, payload.js plays the effect
 * stronger and longer with it, and a flash bubble throws its cards from where
 * it is, so a near one leaves them a short flight (flashArrive). A bubble
 * nobody shot pops itself at the edge at power 1 ('pop' by 'edge': no score,
 * no 'miss', the streak left alone, its effect in full, a flash bubble's cards
 * bursting out there). A hand-made plan entry's aim { az, el } places its
 * target (cleanEntry). While cut.recording is true nothing is dealt and no
 * shot fires; the aims are still written to cut.live.aim.
 *
 * ROUND 8, lane FAR (the owner: "the bubbles always drop the images to close
 * to us, and we got not much time to pop them, lets have the bubbles star more
 * far away"). A bubble starts at the video's own face, its whole ball just in
 * front of the picture (rules.js farStart), hangs far out most of its flight
 * and comes in toward the end (approachShare; power is still its share of the
 * way's time, so the later the more it costs), and a flash bubble's cards fly
 * at least FLASH.leastS wherever it popped, far ones much longer, near ones
 * thrown out toward the video and back (flashArrive, flashOut, cardPath's
 * away). Recording OVER a level (cut.overdub, contract ROUND 7): the plan is
 * dealt as in play, no shot fires, each bubble pops itself on its kick with
 * the quiet CCP pop and no effect (selfPop: 'pop' by 'overdub', power 0, no
 * payload, a flash throws no cards), each lone card breaks softly on its kick
 * (breakCard, no 'cut'), nothing is scored, no 'miss', the streak untouched.
 *
 * ROUND 9, lane STAGE (theater mode, contract ROUND 9). cut.mode is read
 * every frame (the picker changes it between runs, with no reload). In every
 * theater mode nothing of the shooter plan is dealt, no aim line shows,
 * nothing is scored, no 'miss', no streak, no PERFECT (the branches record
 * mode already had); recording wins over a theater mode. 'deeper' performs
 * cut.show: stage.js decides on 'cue' and 'cueend' and this file draws its
 * cues (a short text through payload.say, a flash as a picture card out
 * of the video in state 'show' that holds and dissolves softly and is never a
 * target, a spiral band through payload.bandOn, a bubbles span as plain
 * bubbles that pop themselves softly with no effect; round 11, lane BIRTH: a
 * glitch as the heads up picture through payload.washOn, one covering effect
 * at a time with the spiral).
 *
 * ROUND 10, lane BIRTH (contract ROUND 10; the owner: "add some effects on
 * the spown, so they are noticeable"). Every bubble and lone card this lane
 * deals in 'play' is BORN (birth.js): a
 * scale pop, its own glow, a soft bloom of the room's tone and motes of the
 * tone gathering in onto it, all over in under half a second, all on the
 * sprite layer and the bubble and card draws there already. The deeper
 * performance and a take keep their entrance. A bubble flies in over the
 * difficulty's beats (birth.js approachBeatsFor, read at the start of each
 * run; easy is today's 8). The performance's flash cards and plain bubbles
 * come out of the picture as it is now (birth.js pictureK), so a smaller
 * video keeps them on it.
 *
 * Words riding cards: a card may carry a word from cut.words (its `card`
 * 'planIndex.cardIndex'; a lone card is '<planIndex>.0'); 'cut' carries it and
 * the shot books it too. Every 'wordcut' is booked here once.
 *
 * Everything is timed on cut.time(); only the juice's own animation (sparks,
 * rings, bolts, the floating text, the shake, the haptic echo) runs on the
 * frame's dt. Comfort: the camera and the rig are never moved in the headset
 * (the shake moves the play field and the room's world group by millimetres,
 * nothing at low motion); the flat page's camera looks straight at the play
 * window and takes the shake.
 *
 * Kit options (the stick-press picker): `shake` soft | strong | off, `buzz`
 * firm | soft | off, `sparks` some | lots | few. ?auto=1 plays a ghost that
 * aims a hand at targets and fires: mostly on the kick, some off the beat, some
 * on a later beat as they travel, one in ten in the frame it appears and one in
 * ten in its last moment, and about one in five left unshot (rules.js
 * ghostShot); it shoots words through cut.live.words the same way.
 *
 * PASS 15, lane JUICE (the owner: "add juice and feel to the shooting, some
 * screenshake on hit, and make the projectiles visible and big - also add
 * flair to them, particles"). The shot is drawn by shotFx.js: a big bright
 * head that lands within four frames, a long tapered trail that pours into the
 * hit and sheds motes, a muzzle flash with sparks at the hand; the hit adds a
 * flash at the hit point and sparks in the target's own colour; the points
 * pop; the streak makes all of it brighter and firms the hand's tick; the
 * video screen takes its own bigger push. Every number is in shotFx.js FEEL.
 *
 * PASS 16, lane SHOT2 (the owner: "the projectiles arent visible when they
 * travel, we should prob slow them down a bit, and make them visible when they
 * start from the hands ... also make the impact FX less noticeable"). The shot
 * is a solid ball you can follow from the hand (shotFx.js flightTime: about a
 * quarter of a second to the video). The hit is still decided at the press
 * (which target, the judgement, a bubble's power): the target is CLAIMED (no
 * other shot takes it, and it is held for its shot: a bubble never pops itself
 * at its edge nor a card leaves while its shot flies, at most FEEL.headMaxS),
 * the shot is steered onto where that target is drawn every frame, and the hit,
 * its sound, the tick in the hand, the jolt and the burst all happen in the
 * frame the shot lands (landShot). A word the words lane takes away mid-flight
 * still counts, played where it was last drawn; a seek, a take or the end of the
 * run drops the shots in flight with nothing booked (clearAll). An early on-beat
 * press still has its sound on the beat when the shot lands before it. The
 * impact is about half of pass 15 to the eye (FEEL impact rows), with no white
 * flash; the points text is smaller.
 *
 * Draw calls: the bubbles 1 (the dome's instanced bubble wrapped by
 * bubbleLook.js), the cards 1 (cards.js, plus its own light layer), sparks,
 * rings, dots and bolts 1 (the Descent's fxSprites), the text 1 (text.js), and
 * in the headset the two aim lines 1; while a bubble's effect shows, the
 * dome's effect (payload.js).
 * ==========================================================================*/

import { PLAY, THEATER } from '../core/contract.js';
import { createStage, STAGE, flashSpot } from './stage.js';   // round 9 (STAGE): the performance of 'deeper'
import { thinPlan, ownTheater, placeClear, rayDisc, makeGaze, gazeStep, gazeFill, gazeRing, createAim, dirDeg, THEATER_CAP, GAZE } from './theater.js';   // round 9: 'bubbles' and the gaze
import { createBubbles } from './bubbleLook.js';   // SOLID: the dome's bubbles wrapped (no square, the cards inside, droplets at the pop)
import { KIND_LOOKS, cellOf } from '../../air/kinds.js';
import { BUBBLES } from '../../air/curves.js';
import { fullPalette } from '../../air/tones.js';
import { rgbOf, DEFAULT_PALETTE_ID } from '../../core/palette.js';
import { motionK } from '../../core/motion.js';
import { createSprites } from '../../../dtrh/engine/xr/field/fxSprites.js';
import { createParticlePool, envelope } from '../../../dtrh/engine/xr/field/fxPool.js';
import * as switches from '../../../dtrh/engine/xr/switches.js';
import {
  bookHit, comboEased, ripen, pointAt, bubbleDist, strikeDist, edgeOf, cleanEntry, ownTarget, firstOwnBeat,
  travelEnd, cardPath, growAt, edgeLook, EDGE_S, FLIGHT, aimBall, aimBox, aimR, betterAim, AIM, floatLook, FLOAT, farK, ghostShot,
  pitchFor, soundDelay, hapticsFor, shakeAmp, shakeAt, SHAKE, sparkCount, clamp01, seeded, RIPEN,
  approachEnd, powerAt, approachR, approachAt, flashArrive, POWER,
  farStart, approachShare, flashOut,
} from './rules.js';
import { createShots, streakK, popScale, flightTime, FEEL } from './shotFx.js';   // pass 15 (JUICE): the shot you can see, and the feel table
import { createPictures } from './pictures.js';
import { createCards, CARD } from './cards.js';
import { createText } from './text.js';
import { createSound, SOUND } from './sound.js';
import { createPayload } from './payload.js';
import { TARGET } from './targetLook.js';
import { heartFaceDeg, hazeBus } from '../haze/bus.js';   // round 6 (lane TUNE): where the video hangs, for the own plan's spread; round 8 (FAR): its distance
import { BIRTH, birthLook, birthMotes, strengthFor, kickAt, toneRGB, approachBeatsFor, pictureK, towardMiddle } from './birth.js';   // round 10 (BIRTH)

const NB = 10;            // bubbles alive at once at most
const NC = 16;            // cards alive at once at most (lone cards and a flash bubble's thrown ones)
const NW = 16;            // words the ghost keeps track of
const BUBBLE_R = TARGET.bubbleR;   // director: the size lane TARGETS drew the kind faces and the burst for
const FLAT_PITCH = 0.05;  // the flat page's camera looks a touch up, at the middle of the play window
const AIM_LINE_M = 3.2;   // a hand's faint aim line reaches this far when it meets nothing
const CARD_HIT_S = 0.4;   // a shot card is put this long more, dissolving (the TARGETS lane's shatter may take over: see the handback)
/** Which dome kind look each bubble kind wears (dome/air/kinds.js KIND_LOOKS). */
const DOME_LOOK = Object.freeze({ subliminal: 'subword', spiral: 'spiral', glitch: 'glitch', flash: 'flash' });
/** The flat page's stand-in hand: where its bolt starts (field metres, the camera at the field's origin). */
const FLAT_HAND = Object.freeze({ x: 0.13, y: -0.15, z: -0.3 });
/** The ghost's hands when no controller is tracked. */
const GHOST_HAND = Object.freeze({ left: { x: -0.17, y: -0.3, z: -0.28 }, right: { x: 0.17, y: -0.3, z: -0.28 } });
/** The deck's scale for a card whose half height is `share` of PLAY.cardHalfH (CARD.hh is the deck's unit card). */
const deckScale = (share) => share * PLAY.cardHalfH / CARD.hh;

export const OPTIONS = Object.freeze({ shake: ['soft', 'strong', 'off'], buzz: ['firm', 'soft', 'off'], sparks: ['some', 'lots', 'few'] });

export async function mount({ THREE, renderer, scene, world, field, xr, dome, media, cut, boot, params }) {
  if (!THREE || !field || !cut) throw new Error('cut play: mount needs THREE, field and cut');
  const opt = {};
  for (const k of Object.keys(OPTIONS)) opt[k] = switches.option(k, OPTIONS[k], OPTIONS[k][0]);
  const offs = [];
  for (const k of Object.keys(OPTIONS)) offs.push(switches.onOption(k, (v) => { opt[k] = v; }));
  const auto = !!(params && params.get('auto') === '1');
  const camera = boot && boot.camera;
  const motion = boot && boot.motion;
  const isLow = () => !!(motion && motion.level === 'low');

  // ---- palette ---------------------------------------------------------------------------------------------------
  let pal = fullPalette(dome && dome.preset && dome.preset.palette, (dome && dome.preset && dome.preset.id) || DEFAULT_PALETTE_ID);
  const C = { accent: [0, 0, 0], pale: [0, 0, 0], hot: [0, 0, 0], second: [0, 0, 0], soft: [0, 0, 0], gold: [255, 226, 150], white: [255, 250, 244] };
  const TINT = {};
  function paint(p) {
    pal = fullPalette(p && p.palette, (p && p.id) || DEFAULT_PALETTE_ID);
    for (const k of ['accent', 'pale', 'hot', 'second', 'soft']) C[k] = rgbOf(pal[k]);
    if (bubbleKit) {
      bubbleKit.setPalette(pal, true);
      const kinds = bubbleKit.tones().kinds;
      for (const k of Object.keys(DOME_LOOK)) TINT[k] = (kinds[DOME_LOOK[k]] || kinds.flash).slice();
    }
    if (cards) cards.setPalette(pal);
    if (lines) lines.setColours(C.accent, C.white);
  }

  // ---- the parts -------------------------------------------------------------------------------------------------
  const bubbleKit = createBubbles({ THREE, palette: pal });
  if (bubbleKit.solid && typeof bubbleKit.solid.listen === 'function') { const offB = bubbleKit.solid.listen(cut); if (typeof offB === 'function') offs.push(offB); }   // director: the bubbles hear 'pop' (their burst) and 'spawn' (their kind)
  bubbleKit.uniforms.uGlobal.value = 1;
  const bubbleMesh = bubbleKit.mesh;
  bubbleMesh.name = 'cut-bubbles';
  bubbleMesh.raycast = function raycast() { /* the shot is resolved here (rules.js aimBall), never by the session's ray */ };
  field.add(bubbleMesh);
  const bg = bubbleMesh.geometry;
  const A = { bub: bg.getAttribute('aBub'), look: bg.getAttribute('aLook'), tint: bg.getAttribute('aTint'), label: bg.getAttribute('aLabel') };
  const FACE = {}, LABEL = {};
  for (const k of Object.keys(DOME_LOOK)) {
    FACE[k] = Math.max(0, cellOf(DOME_LOOK[k]));
    LABEL[k] = [0, 0, 0, 0];
    try { const L = KIND_LOOKS[DOME_LOOK[k]]; const lc = L && L.label ? bubbleKit.glyphs.cellFor(L.label) : null; if (lc && lc.length === 4) LABEL[k] = lc; } catch (e) { /* no glyph */ }
  }
  try { bubbleKit.glyphs.flush(); } catch (e) { /* no glyph */ }

  const pics = createPictures({ THREE, media, renderer });
  const cards = createCards({ THREE, texture: pics.texture });
  field.add(cards.mesh);
  // the deck (lane TARGETS' files) hears the game through the contract's events: 'cut', 'pop', 'beat', the energy
  if (typeof cards.listen === 'function') { const off = cards.listen(cut); if (typeof off === 'function') offs.push(off); }
  // pass 15 (JUICE): room for the trails (FEEL.shots of them, two sprites a dot) and the bigger bursts
  const sprites = createSprites({ THREE, cap: 1200, renderOrder: 10, name: 'cut-sparks' });
  field.add(sprites.mesh);
  const parts = createParticlePool(480);
  const text = createText({ THREE });
  field.add(text.mesh);
  const sound = createSound({ cut });
  const lines = createLines(THREE);
  field.add(lines.mesh);
  const payload = createPayload({ THREE, renderer, scene, world, xr, dome, media, cut, camera, rand: seeded(31) });
  paint(dome && dome.preset);
  if (dome && typeof dome.on === 'function') offs.push(dome.on('preset', (p) => paint(p)));

  // ---- records (pooled) ------------------------------------------------------------------------------------------
  const V = () => ({ x: 0, y: 0, z: 0 });
  const bubbles = [];
  for (let i = 0; i < NB; i++) {
    // round 5: from (far out) and to (the edge) are its way, edgeAt when it gets there, e its share of the way now
    // (its power if it pops now), r0 its far radius and r its radius now
    // round 8: s its share of the way's distance now (approachShare of e, which is its share of the way's time)
    bubbles.push({ i, state: 'dead', id: '', kind: 'subliminal', entry: null, planIdx: -1, from: V(), to: V(), q: V(), r0: 0.3, r: 0.3, e: 0, s: 0,
      phase: 0, age: 0, edgeAt: 0, endAt: 0, pics: [], scale: 0, alpha: 0, born: 0, ghost: null,
      look: { scale: 1, bright: 1, ring: 1, ringA: 0, ripe: 0 },
      birthS: 0, birthK: 0, bl: { floor: 0, glow: 0, ring: 0, done: true } });   // round 10: its birth's strength, kick and look now
  }
  const cardRecs = [];
  for (let i = 0; i < NC; i++) {
    cardRecs.push({ i, state: 'dead', id: '', src: 'lone', bubble: '', layer: -1, colour: [1, 1, 1], word: null, wordId: '', from: V(), to: V(),
      at: 0, popAt: 0, t0: 0, t1: 0, endAt: 0, pos: V(), path: { x: 0, y: 0, z: 0, u: 0, e: 0, spin: 0, scale: 1, edge: false }, bow: 0, away: 0,
      r: V(), u: V(), f: V(), scale: 1, fade: 1, glow: 0, pop: 0, flash: 0, soft: false, age: 0, born: 0, ghost: null,
      look: { scale: 1, bright: 1, ring: 1, ringA: 0, ripe: 0 }, edge: { scale: 1, fade: 1, glow: 0, pop: 0, done: false },
      birthS: 0, birthK: 0, bl: { floor: 0, glow: 0, ring: 0, done: true } });   // round 10: as a bubble's
  }
  const rings = [];
  for (let i = 0; i < 28; i++) rings.push({ live: false, x: 0, y: 0, z: 0, r0: 0, r1: 0, w: 0.004, age: 0, life: 0.4, c: [255, 255, 255], a: 1 });
  const floats = [];
  for (let i = 0; i < 10; i++) floats.push({ live: false, x: 0, y: 0, z: 0, value: 0, age: 0, h: 0.03, beat: false });
  // pass 15 (JUICE): the shots in flight (head, trail, shed motes, muzzle), its own random so the targets draw as before
  const shots = createShots({ mote, rand: seeded(53), C, THREE });
  if (shots.mesh) field.add(shots.mesh);
  if (shots.trailMesh) field.add(shots.trailMesh);   // pass 18 (TRAIL): every shot's particle trail, one draw
  // pass 16 (SHOT2): a hit decided at the press waits here for its shot to land (landShot); its target is claimed
  const flights = [];
  for (let i = 0; i < 12; i++) {
    flights.push({ live: false, age: 0, flight: 0, type: '', ref: null, id: '', wid: '', theater: false, shot: null, seq: 0, power: 0, t: 0,
      j: { t: 0, err: 0, onBeat: false, flown: 0 }, s: { hand: 'right', by: '', origin: V(), dir: V() }, off: V(), point: V() });
  }
  const jolts = [];
  for (let i = 0; i < 4; i++) jolts.push({ live: false, age: 0, amp: 0, x: 0, y: 0, z: 0 });
  const echoes = [];
  for (let i = 0; i < 6; i++) echoes.push({ live: false, wait: 0, hand: 'right', i: 0, ms: 0 });
  const wordGhosts = [];
  for (let i = 0; i < NW; i++) wordGhosts.push({ id: '', seen: -1, ghost: null });

  const st = { spawned: 0, bubbles: 0, cards: 0, flashCards: 0, kinds: { subliminal: 0, spiral: 0, glitch: 0, flash: 0 }, shots: 0, empty: 0,
    hits: { bubble: 0, card: 0, word: 0 }, perfect: 0, firstFrame: 0, lastFrame: 0, left: { bubble: 0, card: 0 }, noPicture: 0, words: 0,
    cardWords: 0, seeks: 0, plan: 'own', lastErr: null, hitDist: { near: 0, mid: 0, far: 0 },
    ghost: { first: 0, beat: 0, off: 0, later: 0, late: 0, last: 0, unshot: 0, words: 0 },
    // round 5: bubbles popping by their power (shot early, mid way, late, or by themselves at the edge), the edge pops,
    // the aimed (hand-made) targets, and the frames spent recording a take (nothing dealt)
    power: { early: 0, mid: 0, late: 0, edge: 0 }, edgePops: 0, aimed: 0, recFrames: 0, lastPower: null,
    // round 8 (FAR): recording over a level, the bubbles that popped and the cards that broke by themselves
    overdub: { pops: 0, breaks: 0, frames: 0 },
    // round 9 (STAGE): theater mode, the frames spent in each, the performance's flash cards and plain bubbles
    theater: { frames: { watch: 0, bubbles: 0, deeper: 0 }, flashCards: 0, flashEnded: 0, noPicture: 0, stageBubbles: 0, selfPops: 0, shots: 0,
      dealt: 0, full: 0, placedAway: 0, pops: { shot: 0, gaze: 0, edge: 0 }, armed: 0, slidUnder: 0, coveredFrames: 0 },
    // round 10 (BIRTH): the births (on a kick, the motes they gathered), the targets a full pool turned away, the flight
    births: { bubble: 0, card: 0, kick: 0, motes: 0 }, dropped: { bubble: 0, card: 0 }, peak: { bubbles: 0, cards: 0, lent: 0 } };
  let seq = 0, ghostSeq = 0, cardSeq = 0, frames = 0;
  // round 10 (BIRTH): the beats a bubble flies in on this run's difficulty, read at the start of each run (and while
  // no run plays, when the picker sets the difficulty or the mode); birthOn is a probe's switch to compare the cost
  let flightBeats = approachBeatsFor(cut.difficulty, cut.mode, cut.recording), birthOn = true;
  const readFlight = () => { flightBeats = approachBeatsFor(cut.difficulty, cut.mode, cut.recording); };
  let lastT = cut.time();
  let ownB = -1, ownNext = null, planIdx = 0;
  let beatPulse = 0;
  let comboBase = 0, comboIdle = 0, knownCombo = cut.score.combo;
  const rand = seeded(7);

  // ---- words riding cards (the words lane's plan) and words already booked -----------------------------------------
  const cardWords = new Map();   // 'planIndex.cardIndex' -> { id, text, strong }
  const wordInfo = new Map();    // word id -> { text, strong, flyAt }
  const booked = new Set();      // word ids booked this run (a card's word, or a 'wordcut')
  function readWords(list) {
    cardWords.clear(); wordInfo.clear();
    if (!Array.isArray(list)) return;
    for (const w of list) {
      if (!w || !w.text) continue;
      const id = String(w.id != null ? w.id : w.text);
      wordInfo.set(id, { text: String(w.text), strong: !!w.strong, flyAt: Number(w.flyAt) });
      if (w.card != null) cardWords.set(String(w.card), { id, text: String(w.text), strong: !!w.strong });
    }
  }
  readWords(cut.words);
  offs.push(cut.on('words', readWords));

  // ---- helpers -----------------------------------------------------------------------------------------------------
  const eye = new THREE.Vector3();          // the eye in the field
  const eyeW = new THREE.Vector3();
  const _inv = new THREE.Matrix4(), _ray = new THREE.Ray(), _v = new THREE.Vector3(), _w = new THREE.Vector3();
  const _d = V();
  function readEye() {
    if (xr.presenting) { eye.copy(xr.head.position); xr.head.getWorldPosition(eyeW); }
    else { eye.set(0, 0, 0); if (camera) camera.getWorldPosition(eyeW); else eyeW.set(0, 0, 0); }
  }
  function emitScore() { cut.emit('score', cut.score); }
  function faceFrame(pos, r, u, f) {
    // facing the eye, upright in the field
    f.x = eye.x - pos.x; f.y = eye.y - pos.y; f.z = eye.z - pos.z;
    let L = Math.hypot(f.x, f.y, f.z) || 1; f.x /= L; f.y /= L; f.z /= L;
    r.x = f.z; r.y = 0; r.z = -f.x;
    L = Math.hypot(r.x, r.z) || 1; r.x /= L; r.z /= L;
    u.x = f.y * r.z - f.z * r.y; u.y = f.z * r.x - f.x * r.z; u.z = f.x * r.y - f.y * r.x;
  }
  function rotAbout(v, k, a) {
    const c = Math.cos(a), s = Math.sin(a), d = (k.x * v.x + k.y * v.y + k.z * v.z) * (1 - c);
    const x = v.x * c + (k.y * v.z - k.z * v.y) * s + k.x * d;
    const y = v.y * c + (k.z * v.x - k.x * v.z) * s + k.y * d;
    const z = v.z * c + (k.x * v.y - k.y * v.x) * s + k.z * d;
    v.x = x; v.y = y; v.z = z;
  }
  const copy = (a, b) => { a.x = b.x; a.y = b.y; a.z = b.z; return a; };
  const isHand = (h) => h === 'left' || h === 'right';
  const distEye = (p) => Math.hypot(p.x - eye.x, p.y - eye.y, p.z - eye.z);

  // ---- juice -----------------------------------------------------------------------------------------------------
  function ring(x, y, z, r0, r1, w, life, c, a) {
    let k = rings.find((q) => !q.live);
    if (!k) k = rings.reduce((m, q) => (q.age > m.age ? q : m));
    Object.assign(k, { live: true, x, y, z, r0, r1, w, age: 0, life, a });
    k.c = c;
  }
  function mote(x, y, z, vx, vy, vz, size, c, a, life, drag = 2.5, g = 0.4, env = 0) {
    const p = parts.take();
    p.x = x; p.y = y; p.z = z; p.vx = vx; p.vy = vy; p.vz = vz; p.size = size; p.cr = c[0]; p.cg = c[1]; p.cb = c[2]; p.a = a;
    p.life = life; p.drag = drag; p.g = g; p.env = env;
  }
  function floatText(pt, value, beat) {
    let k = floats.find((q) => !q.live);
    if (!k) k = floats.reduce((m, q) => (q.age > m.age ? q : m));
    k.live = true; k.x = pt.x; k.y = pt.y; k.z = pt.z; k.value = value; k.age = 0; k.beat = beat; k.h = FLOAT.h * FEEL.pointsK * farK(distEye(pt));
  }
  function jolt(dir, amp) {
    if (!(amp > 0)) return;
    let k = jolts.find((q) => !q.live);
    if (!k) k = jolts.reduce((m, q) => (q.age > m.age ? q : m));
    const L = Math.hypot(dir.x, dir.y, dir.z) || 1;
    k.live = true; k.age = 0; k.amp = amp; k.x = dir.x / L; k.y = dir.y / L; k.z = dir.z / L;
  }
  function buzz(kind, onBeat, hand, streak = 0) {
    if (!isHand(hand) || typeof xr.haptic !== 'function') return;
    for (const h of hapticsFor(kind, onBeat, opt.buzz, streak)) {
      if (!h.afterMs) { try { xr.haptic(hand, h.intensity, h.ms); } catch (e) { /* ignore */ } continue; }
      const k = echoes.find((q) => !q.live);
      if (k) { k.live = true; k.wait = h.afterMs / 1000; k.hand = hand; k.i = h.intensity; k.ms = h.ms; }
    }
  }
  /** Three answers in the same frame: the hand, the sound, the picture. delay is when the sound starts (s from now). */
  const _tc = [0, 0, 0];
  const jrand = seeded(59);   // pass 15: the hit's sparks on their own random, so the targets draw the same whatever is hit
  function hitJuice(kind, pt, onBeat, dir, hand, colour, combo, delay, size) {
    const sk = streakK(combo);
    buzz(kind, onBeat, hand, sk);
    sound.hit(kind, { rate: pitchFor(combo), delay, onBeat, pan: pt.x / 0.7 });
    jolt(dir, shakeAmp(kind, onBeat, opt.shake, isLow()));
    const n = sparkCount(kind, onBeat, combo, opt.sparks);
    const hot = onBeat ? C.gold : C.accent;
    const k = farK(distEye(pt));   // a hit four metres out answers as big to the eye as one at hand
    // pass 15 (JUICE): the target's own colour for a share of the sparks (the preset's accent when it has none), and a
    // flash at the hit point: white and quick, or at low motion (Gentle Visuals) a soft swell of the pale colour only
    const tc = colour ? (_tc[0] = colour[0] * 255, _tc[1] = colour[1] * 255, _tc[2] = colour[2] * 255, _tc) : C.accent;
    const fd = Math.max(0.6, distEye(pt));
    // pass 16 (SHOT2): no white flash: one soft swell of the hit's colour (pale and slower at low motion)
    const sz = FEEL.sparkSize, sa = FEEL.sparkA, ra = FEEL.ringA, rw = FEEL.ringW, pf = FEEL.puff;
    if (isLow()) mote(pt.x, pt.y, pt.z, 0, 0, 0, FEEL.impactGlow * fd, C.pale, FEEL.impactA, FEEL.impactS * 1.4, 0, 0, 1);
    else mote(pt.x, pt.y, pt.z, 0, 0, 0, FEEL.impactGlow * fd * (onBeat ? 1.25 : 1), hot, FEEL.impactA * (1 + 0.5 * sk), FEEL.impactS, 0, 0, 0);
    if (kind === 'pop') {
      for (let q = 0; q < n; q++) {
        const a = jrand() * Math.PI * 2, b = (jrand() - 0.5) * Math.PI;
        const ux = Math.cos(a) * Math.cos(b), uy = Math.sin(b), uz = Math.sin(a) * Math.cos(b);
        const sp = (0.45 + 0.7 * jrand()) * Math.sqrt(k);
        mote(pt.x + ux * size * 0.8, pt.y + uy * size * 0.8, pt.z + uz * size * 0.8, ux * sp, uy * sp + 0.1, uz * sp,
          (0.018 + 0.016 * jrand()) * Math.sqrt(k) * sz, q % 3 === 0 ? hot : jrand() < FEEL.colourShare ? tc : C.pale, 0.85 * sa, 0.5 + 0.45 * jrand(), 2.2, 0.25);
      }
      ring(pt.x, pt.y, pt.z, size, size * 2.4, 0.012 * Math.sqrt(k) * rw, 0.42, onBeat ? C.gold : C.pale, 0.6 * ra);
      if (onBeat) ring(pt.x, pt.y, pt.z, size * 1.2, size * 3.2, 0.008 * Math.sqrt(k) * rw, 0.5, C.pale, 0.45 * ra);
      return;
    }
    // a card or a word: sparks thrown back along the shot and outward from the hit
    for (let q = 0; q < n; q++) {
      const sp = (0.5 + 1.1 * jrand()) * k;
      const jx = (jrand() - 0.5) * 1.2 * k, jy = (jrand() - 0.5) * 1.2 * k, jz = (jrand() - 0.5) * 1.2 * k;
      mote(pt.x, pt.y, pt.z, dir.x * sp * 0.4 + jx, dir.y * sp * 0.4 + jy + 0.1 * k, dir.z * sp * 0.4 + jz,
        (0.004 + 0.006 * jrand()) * k * sz, q % 4 === 0 ? C.pale : jrand() < FEEL.colourShare ? tc : hot, sa, 0.3 + 0.35 * jrand(), 3.2, 0.7 * k);
    }
    ring(pt.x, pt.y, pt.z, 0.02 * k, (onBeat ? 0.19 : 0.13) * k, (onBeat ? 0.006 : 0.004) * k * rw, 0.3, hot, (onBeat ? 1 : 0.7) * ra);
    if (onBeat) {
      ring(pt.x, pt.y, pt.z, 0.05 * k, 0.3 * k, 0.003 * k * rw, 0.45, C.pale, 0.5 * ra);
      mote(pt.x, pt.y, pt.z, 0, 0.02 * k, 0, 0.11 * k * pf, C.gold, 0.34 * pf, 0.38, 1, 0, 1);
    }
    if (kind === 'word') ring(pt.x, pt.y, pt.z, 0.03 * k, 0.24 * k, 0.004 * k * rw, 0.5, C.pale, 0.6 * ra);
    if (colour) mote(pt.x, pt.y, pt.z, -dir.x * 0.08 * k, 0.03 * k, -dir.z * 0.08 * k, 0.2 * k * pf, tc, 0.2 * pf, 1.1, 0.6, 0, 1);
  }
  /**
   * Round 10 (BIRTH): a target is born at p with its radius R as it pops in (metres), strength s, kick k (birth.js).
   * A soft bloom of the room's tone swells behind it and is gone in a third of a second, and motes of the tone's two
   * ends start BIRTH.gatherK radii out round it (in the plane facing the eye) and gather in onto it, fading as they
   * arrive. Nothing flies outward: a hit shatters, a birth gathers. On the sprite layer, no draw of its own. Its own
   * random, so the targets' sizes and paths draw exactly what they drew before births existed.
   */
  const toneA = [255, 105, 180], toneB = [160, 92, 255];
  const brand = seeded(41);
  function bornAt(p, R, s, k, type) {
    st.births[type]++;
    if (k >= 0.5) st.births.kick++;
    const tone = cut.tone || {};
    toneRGB(tone.a, 0.12 + 0.3 * k, toneA); toneRGB(tone.b, 0.12 + 0.3 * k, toneB);
    const fk = Math.sqrt(farK(distEye(p)));
    // the bloom: one soft dot of the tone behind it, quick in and long out (fxPool envelope 0)
    mote(p.x, p.y, p.z, 0, 0, 0, R * BIRTH.bloomK, toneA, s * (BIRTH.bloomA + (BIRTH.kickBloomA - BIRTH.bloomA) * k), BIRTH.bloomS, 0, 0, 0);
    // the plane facing the eye: right and up
    let fx = eye.x - p.x, fy = eye.y - p.y, fz = eye.z - p.z;
    const fl = Math.hypot(fx, fy, fz) || 1; fx /= fl; fy /= fl; fz /= fl;
    let rx = fz, rz = -fx; const rl = Math.hypot(rx, rz) || 1; rx /= rl; rz /= rl;
    const ux = fy * rz, uy = fz * rx - fx * rz, uz = -fy * rx;
    const n = birthMotes(s, k), from = R * BIRTH.gatherK;
    const turn = brand() * Math.PI * 2;
    for (let q = 0; q < n; q++) {
      const a = turn + (q / n) * Math.PI * 2 + (brand() - 0.5) * 0.4;
      const rr = from * (0.85 + 0.3 * brand());
      const ca = Math.cos(a), sa = Math.sin(a);
      const ox = (rx * ca + ux * sa) * rr, oy = uy * sa * rr, oz = (rz * ca + uz * sa) * rr;
      const life = BIRTH.gatherS * (0.85 + 0.15 * brand());
      const go = 0.9 / life;   // nine tenths of the way in over its life, straight at the middle
      mote(p.x + ox, p.y + oy, p.z + oz, -ox * go, -oy * go, -oz * go, (0.011 + 0.009 * brand()) * fk * (0.75 + 0.25 * s),
        q % 2 ? toneB : toneA, 0.85 * (0.6 + 0.4 * s), life, 0, 0, 1);
    }
    st.births.motes += n;
  }
  function judgeAt(t) { const j = cut.judge(t); return { t, err: j.err, onBeat: j.onBeat }; }
  function hitDist(pt) { const d = distEye(pt); if (d < 1.2) st.hitDist.near++; else if (d < 2.6) st.hitDist.mid++; else st.hitDist.far++; }

  // ---- the combo: it grows with every hit and eases down only with time while targets are in the air ------------------
  function comboHit() { comboBase = cut.score.combo; comboIdle = 0; knownCombo = cut.score.combo; }
  function easeCombo(step, up) {
    const s = cut.score;
    if (s.combo !== knownCombo) { comboBase = s.combo; comboIdle = 0; knownCombo = s.combo; }   // set from outside (a reset)
    if (up > 0) comboIdle += step;
    const v = comboEased(comboBase, comboIdle);
    if (v !== s.combo) { s.combo = v; knownCombo = v; emitScore(); }
  }

  // ---- spawning --------------------------------------------------------------------------------------------------
  function ghostFor(at, popAt, end) {
    if (!auto) return null;
    const g = ghostShot(ghostSeq++, at, popAt, end, cut.grid);
    if (!g) st.ghost.unshot++;
    return g;
  }
  function spawnBubble(e, t, pIdx, birthS = 0) {
    const b = bubbles.find((q) => q.state === 'dead');
    if (!b) { st.dropped.bubble++; return null; }
    b.state = 'live'; b.entry = e; b.kind = e.kind; b.planIdx = pIdx; b.id = 'b' + (++seq); b.age = 0; b.born = frames;
    b.stage = null; b.gaze = null;   // round 9: 'deeper' for a performance's plain bubble, 'bubbles' for a theater bubble (set by the caller)
    // round 5: its way, from far out (its hand-made aim when the level gives one) to the edge the cards use, reached
    // PLAY.approachBeats beats after its kick, where it pops itself. Round 8 (FAR): far out is the video's own face,
    // its whole ball just in front of the picture (rules.js farStart, the heart's distance from haze/bus.js)
    b.r0 = BUBBLE_R[0] + (BUBBLE_R[1] - BUBBLE_R[0]) * rand();
    pointAt(e.az, e.el, farStart(b.r0, hazeBus.heart.r), b.from);
    const to = edgeOf(e.az, e.el);
    pointAt(to.az, to.el, strikeDist(to.el), b.to);
    b.phase = rand();
    b.edgeAt = approachEnd(cut.grid, e.popAt, flightBeats);   // round 10: the difficulty's flight (easy: today's)
    b.endAt = b.edgeAt;
    if (e.aimed) st.aimed++;
    b.birthS = birthOn ? birthS : 0; b.birthK = b.birthS > 0 ? kickAt(cut.level, cut.energy, t) : 0;
    moveBubble(b, t, motionK());
    // a flash bubble's pictures, lent now so its throw never waits (they ride inside it until then: bubbleLook.js)
    b.pics.length = 0;
    if (e.kind === 'flash') for (let k = 0; k < e.cards.length; k++) { const p = pics.lend(); if (p) b.pics.push(p); else st.noPicture++; }
    b.ghost = ghostFor(e.at, e.popAt, b.endAt);
    st.spawned++; st.bubbles++; st.kinds[e.kind]++;
    if (b.birthS > 0) bornAt(b.q, b.r0 * BIRTH.popTo, b.birthS, b.birthK, 'bubble');
    cut.emit('spawn', { id: b.id, type: 'bubble', kind: e.kind, at: e.at, popAt: e.popAt, point: { x: b.q.x, y: b.q.y, z: b.q.z } });
    return b;
  }
  /** Where a bubble is now on its way, its size and its ripening: so a shot tests it right in this same frame. */
  function moveBubble(b, t, mk) {
    ripen(t, b.entry.at, b.entry.popAt, b.look);
    // round 10 (BIRTH): the pop of its birth holds it at least this big until the ripening passes it
    birthLook(b.age, b.birthS, b.birthK, b.bl);
    if (b.bl.floor > b.look.scale && b.look.ripe < 1) b.look.scale = b.bl.floor;
    b.e = powerAt(t, b.entry.at, b.edgeAt);
    // round 8: it hangs far out most of its flight and comes in toward the end (rules.js approachShare)
    b.s = approachShare(b.e);
    b.r = approachR(b.r0, b.s);
    approachAt(b.q, b.from, b.to, b.s, Math.sin(t * 1.3 + b.phase * 9) * mk * b.look.ripe);
    const kick = cut.energy ? cut.energy.kick || 0 : 0;
    b.scale = b.look.scale * (1 + (0.04 * beatPulse + 0.04 * kick) * mk * b.look.ripe);
    b.alpha = 1;
  }
  function notePower(p, edge) {
    st.lastPower = Math.round(p * 1000) / 1000;
    if (edge) st.power.edge++;
    else if (p < POWER.early) st.power.early++;
    else if (p < POWER.late) st.power.mid++;
    else st.power.late++;
  }
  function freeCard() { return cardRecs.find((q) => q.state === 'dead') || null; }
  function setCardWord(c, key) {
    const w = key ? cardWords.get(key) : null;
    c.word = w && !booked.has(w.id) ? w.text : null; c.wordId = c.word ? w.id : '';
  }
  function spawnCard(e, t, pIdx, birthS = 0) {
    const c = freeCard();
    if (!c) { st.dropped.card++; return null; }
    const p = pics.lend();
    if (!p) { st.noPicture++; return null; }
    c.state = 'up'; c.src = 'lone'; c.id = 'c' + (++seq); c.bubble = ''; c.layer = p.layer; c.colour = p.colour;
    setCardWord(c, pIdx >= 0 ? pIdx + '.0' : null);
    // it floats to the edge where and when the plan says (a word may ride it there), else by the lane's own rule
    c.at = e.at; c.popAt = e.popAt; c.t0 = e.popAt; c.t1 = e.edge ? e.edge.cutAt : travelEnd(cut.grid, e.popAt); c.endAt = c.t1 + EDGE_S;
    pointAt(e.az, e.el, bubbleDist(e.az, e.el), c.from);
    const to = e.edge || edgeOf(e.az, e.el);
    pointAt(to.az, to.el, strikeDist(to.el), c.to);
    c.bow = ((cardSeq & 1) ? 1 : -1) * FLIGHT.bowM * (0.4 + 0.4 * rand());
    c.away = 0;
    cardSeq++;
    c.age = 0; c.flash = 0; c.born = frames;
    c.ghost = ghostFor(e.at, e.popAt, c.endAt);
    c.birthS = birthOn ? birthS : 0; c.birthK = c.birthS > 0 ? kickAt(cut.level, cut.energy, t) : 0;
    placeCard(c, t);
    st.spawned++; st.cards++;
    if (e.aimed) st.aimed++;
    if (c.birthS > 0) bornAt(c.pos, Math.hypot(CARD.hw, CARD.hh) * deckScale(growAt(0) * BIRTH.popTo), c.birthS, c.birthK, 'card');
    cut.emit('spawn', { id: c.id, type: 'card', kind: null, at: e.at, popAt: e.popAt, point: { x: c.pos.x, y: c.pos.y, z: c.pos.z } });
    return c;
  }
  /**
   * A shot flash bubble throws its cards: each flies from where the bubble is now at the player, arriving at the edge
   * on a beat. Round 5: the nearer it was, the shorter their flight (rules.js flashArrive); one that popped itself at
   * the edge bursts them out there, and they wait and dissolve as unshot cards do. Round 8 (FAR): near is the share of
   * its way's distance it had come; their flight is never under FLASH.leastS and much longer from far out, and from
   * near they are thrown out toward the video and come back in (rules.js flashOut, cardPath's away).
   */
  function throwCards(b, t, near) {
    const list = b.entry.cards;
    for (let k = 0; k < b.pics.length && k < list.length; k++) {
      const c = freeCard();
      if (!c) { pics.giveBack(b.pics[k].layer); continue; }
      const ce = list[k];
      c.state = 'up'; c.src = 'flash'; c.id = b.id + '.' + k; c.bubble = b.id; c.layer = b.pics[k].layer; c.colour = b.pics[k].colour;
      setCardWord(c, b.planIdx >= 0 ? b.planIdx + '.' + ce.i : null);
      copy(c.from, b.q);
      pointAt(ce.az, ce.el, strikeDist(ce.el), c.to);
      c.at = t; c.popAt = t; c.t0 = t;
      c.t1 = flashArrive(cut.grid, t, ce.flyS, near);
      c.endAt = c.t1 + EDGE_S;
      c.away = flashOut(near);
      c.bow = ((cardSeq & 1) ? 1 : -1) * FLIGHT.bowM * (0.55 + 0.45 * rand()) * (1 - 0.7 * clamp01(near));
      cardSeq++;
      c.age = 0; c.flash = 0; c.born = frames;
      c.ghost = ghostFor(t, t + Math.min(0.6, (c.t1 - t) * 0.4), c.endAt);
      c.birthS = 0; c.birthK = 0;   // round 10: a thrown card keeps its own flourish (cardFx), it is no 'spawn'
      placeCard(c, t);
      st.flashCards++;
    }
    b.pics.length = 0;
  }
  function giveBackBubble(b) { for (const p of b.pics) pics.giveBack(p.layer); b.pics.length = 0; }

  /** Where a card is now, its size and facing: so a shot tests it right in this same frame. */
  function placeCard(c, t) {
    let share;
    birthLook(c.age, c.birthS, c.birthK, c.bl);   // round 10 (BIRTH): its birth's look now (all zero for a card never born)
    if (c.src === 'lone' && t < c.popAt) {
      // ripening far out: it swells in from nothing to its far size, exactly full on its kick
      ripen(t, c.at, c.popAt, c.look);
      // round 10 (BIRTH): the pop of its birth holds it at least this big until the ripening passes it
      if (c.bl.floor > c.look.scale) c.look.scale = c.bl.floor;
      copy(c.pos, c.from);
      share = growAt(0) * c.look.scale;
      c.path.spin = 0;
    } else {
      cardPath(c.path, c.from, c.to, c.t0, c.t1, t, c.bow, c.src !== 'lone', c.away);
      c.pos.x = c.path.x; c.pos.y = c.path.y; c.pos.z = c.path.z;
      share = c.path.scale;
      if (c.src === 'lone') ripen(t, c.at, c.popAt, c.look); else { c.look.ringA = 0; c.look.ripe = 1; }
    }
    faceFrame(c.pos, c.r, c.u, c.f);
    if (c.path.spin) { rotAbout(c.r, c.f, c.path.spin); rotAbout(c.u, c.f, c.path.spin); }
    c.fade = 1; c.glow = 0; c.pop = 0;
    if (t >= c.t1) {
      edgeLook(t - c.t1, c.edge);
      share *= c.edge.scale; c.fade = c.edge.fade; c.glow = c.edge.glow; c.pop = c.edge.pop;
    } else {
      c.glow = Math.max(0.6 * c.path.e * c.path.e, 0.5 * (cut.energy ? cut.energy.level || 0 : 0) * motionK(), beatPulse * 0.5, 0.7 * c.look.ringA * (c.look.ripe >= 1 ? 1 : 0));
      if (c.src === 'lone' && c.bl.glow > 0 && !c.bl.done) c.glow = Math.max(c.glow, Math.min(1, c.bl.glow));   // round 10: its birth's glow
      share *= 1 + 0.03 * beatPulse * motionK();
    }
    c.scale = deckScale(share);
  }

  function clearAll() {
    dropFlights();
    for (const b of bubbles) { if (b.state !== 'dead') { giveBackBubble(b); b.state = 'dead'; } }
    for (const c of cardRecs) { if (c.state !== 'dead') { pics.giveBack(c.layer); c.state = 'dead'; } }
    for (const w of wordGhosts) { w.id = ''; w.ghost = null; }
    cut.live.cards.n = 0; cut.live.bubbles.n = 0;
  }
  function resetCursor(t) {
    ownB = firstOwnBeat(cut.grid, t); ownNext = null;
    planIdx = 0;
    if (cut.plan) while (planIdx < cut.plan.length && cut.plan[planIdx].popAt < t) planIdx++;
  }
  offs.push(cut.on('plan', () => { resetCursor(cut.time()); }));
  offs.push(cut.on('grid', () => { resetCursor(cut.time()); }));
  offs.push(cut.on('phase', (p) => { if (p === 'play') { readFlight(); clearAll(); booked.clear(); resetCursor(cut.time()); lastT = cut.time(); knownCombo = -1; } }));
  /**
   * Pass 15 (JUICE, director's note): when a run ends, nothing of Play may draw over the results card (lane SCORE's
   * score/card.js, an opaque panel about 1.6 m out at 2 degrees up). The sparks, rings and shots (fxSprites) and the
   * points (text.js) are transparent layers that ignore depth, and so is the subliminal word of a shot bubble, so
   * they are all cleared in the frame the phase leaves 'play': the targets, the shots, every mote, ring and points
   * text, the jolt (the field, the room and the screen are back at rest on the next step), a pending second tick in
   * the hand, and the bubble effect in flight or waiting (payload.hush).
   */
  let wasPlay = cut.phase === 'play';
  function endRun() {
    clearAll();
    shots.clear();
    for (const p of parts.parts) p.live = false;
    for (const list of [rings, floats, jolts, echoes]) for (const k of list) k.live = false;
    payload.hush();
    st.runEnds = (st.runEnds || 0) + 1;
  }
  offs.push(cut.on('phase', (p) => { if (p !== 'play' && wasPlay) endRun(); wasPlay = p === 'play'; }));
  // round 10 (BIRTH): the picker sets the difficulty and the mode before a run; a change during a run waits for the next
  offs.push(cut.on('difficulty', () => { if (cut.phase !== 'play') readFlight(); }));
  offs.push(cut.on('mode', () => { if (cut.phase !== 'play') readFlight(); }));
  offs.push(cut.on('beat', (b) => { beatPulse = b && b.downbeat ? 1 : 0.6; }));
  resetCursor(cut.time());

  function spawn(raw, t, pIdx) {
    const e = cleanEntry(raw);
    if (!e || t >= e.popAt + 0.05) return;   // a target whose kick has passed is not dealt late
    const born = strengthFor(cut);   // round 10 (BIRTH): 1 in play, 0 while a take is recorded (over a level too)
    if (e.type === 'card') spawnCard(e, t, pIdx, born); else spawnBubble(e, t, pIdx, born);
  }
  function feed(t) {
    if (cut.plan) {
      st.plan = 'sync';
      const P = cut.plan;
      while (planIdx < P.length && P[planIdx].at <= t) { spawn(P[planIdx], t, planIdx); planIdx++; }
      return;
    }
    st.plan = 'own';
    for (let guard = 0; guard < 4; guard++) {
      if (!ownNext) ownNext = ownTarget(cut.grid, ownB, heartFaceDeg() || undefined);   // round 6: spread over the video as it hangs
      if (!ownNext || ownNext.at > t) return;
      spawn(ownNext, t, -1);
      ownB = ownNext.next; ownNext = null;
    }
  }

  // ---- moving everything and retiring what is over -----------------------------------------------------------------
  function stepTargets(t, step, mk, over = false) {
    for (const b of bubbles) {
      if (b.state === 'dead') continue;
      b.age += step;
      if (b.state === 'pop') { if (b.age >= BUBBLES.popS) b.state = 'dead'; continue; }
      // round 9 (STAGE): a performance's plain bubble pops itself softly on its time, with no effect
      if (b.stage === 'deeper') {
        if (cut.phase !== 'play') { giveBackBubble(b); b.state = 'dead'; continue; }
        if (t >= b.entry.popAt) { moveBubble(b, b.entry.popAt, mk); selfPop(b, t, 'edge'); continue; }
        moveBubble(b, t, mk);
        continue;
      }
      // round 8 (FAR): recording over a level, nobody shoots: the bubble pops itself on its kick, softly
      if (over && cut.phase === 'play' && t >= b.entry.popAt) { moveBubble(b, b.entry.popAt, mk); selfPop(b, t); continue; }
      // pass 16 (SHOT2): a bubble a shot is flying at waits at its edge for it (at most FEEL.headMaxS)
      if (b.claim && t >= b.edgeAt && cut.phase === 'play') { moveBubble(b, b.edgeAt, mk); continue; }
      if (t >= b.edgeAt) {
        // nobody shot it: it reached the edge and pops itself there, at full power (round 5)
        if (cut.phase === 'play') { moveBubble(b, b.edgeAt, mk); edgePop(b, t); }
        else { giveBackBubble(b); b.state = 'dead'; }
        continue;
      }
      moveBubble(b, t, mk);
    }
    for (const c of cardRecs) {
      if (c.state === 'dead') continue;
      c.age += step;
      if (c.state === 'hit') {
        if (c.age >= CARD_HIT_S) { pics.giveBack(c.layer); c.state = 'dead'; }
        continue;
      }
      // round 9 (STAGE): a performance's flash card holds until its cue ends (stage.js), or dissolves when that never came
      if (c.state === 'show') {
        if (cut.phase !== 'play') { pics.giveBack(c.layer); c.state = 'dead'; continue; }
        placeShow(c, t);
        if (t >= c.endAt) endShowCard(c.id);
        continue;
      }
      // round 8 (FAR): recording over a level, a card breaks by itself on its kick (a thrown one never comes: selfPop)
      if (over && cut.phase === 'play' && t >= c.popAt) { placeCard(c, Math.min(t, c.popAt)); breakCard(c); continue; }
      // pass 16 (SHOT2): a card a shot is flying at stays where it is for it (at most FEEL.headMaxS)
      if (c.claim && cut.phase === 'play' && t >= c.endAt) continue;
      if (cut.phase !== 'play' || t >= c.endAt) {
        if (cut.phase === 'play' && !over) { cut.emit('miss', { id: c.id, kind: 'card', point: { x: c.pos.x, y: c.pos.y, z: c.pos.z } }); st.left.card++; }
        pics.giveBack(c.layer); c.state = 'dead'; continue;
      }
      placeCard(c, t);
    }
  }

  // ---- the shot ------------------------------------------------------------------------------------------------------
  const live = cut.live;
  const AIM_HANDS = ['left', 'right', 'mouse'];
  const best = { type: '', ref: null, wi: -1, s: 0, gap: 0, point: V() };
  const tryA = { s: 0, gap: 0, point: V() };
  const wordC = V(), wordR = V(), wordU = V();
  /** The target a shot along o + s d takes now, written into best (type '' when it meets nothing). No side effects. */
  function aimAt(o, d) {
    best.type = ''; best.ref = null; best.wi = -1;
    let have = null;
    const take = (type, ref, wi) => { best.type = type; best.ref = ref; best.wi = wi; best.s = tryA.s; best.gap = tryA.gap; copy(best.point, tryA.point); have = best; };
    for (const b of bubbles) {
      if (b.state !== 'live' || b.claim) continue;
      const R = aimR(b.r * b.scale);
      if (aimBall(o, d, b.q, R, tryA) && betterAim(tryA, have)) take('bubble', b, -1);
    }
    for (const c of cardRecs) {
      if (c.state !== 'up' || c.claim) continue;
      if (aimBox(o, d, c.pos, c.r, c.u, CARD.hw * c.scale, CARD.hh * c.scale, tryA) && betterAim(tryA, have)) take('card', c, -1);
    }
    const W = live.words;
    if (W && W.list) {
      for (let i = 0; i < W.n && i < W.list.length; i++) {
        const w = W.list[i];
        if (!w || !w.id || !(w.hw > 0) || !(w.hh > 0) || wordClaimed(String(w.id))) continue;
        copy(wordC, w.pos); copy(wordR, w.right); copy(wordU, w.up);
        if (aimBox(o, d, wordC, wordR, wordU, w.hw, w.hh, tryA) && betterAim(tryA, have)) take('word', null, i);
      }
    }
    return have;
  }

  const presses = [];   // { hand, origin, dir, by } waiting for this frame's resolve
  function queueShot(hand, o, d, by) {
    const L = Math.hypot(d.x, d.y, d.z) || 1;
    presses.push({ hand, by, origin: { x: o.x, y: o.y, z: o.z }, dir: { x: d.x / L, y: d.y / L, z: d.z / L } });
  }
  function boltFrom(hand, origin) {
    // the bolt starts at the hand; the flat page's click starts at the eye, so its bolt starts at a stand-in hand
    return hand === 'mouse' || (!xr.presenting && hand !== 'left' && hand !== 'right') ? FLAT_HAND : origin;
  }
  /** Pass 15 (JUICE): the shot you can see, from the hand to its end, with its muzzle flash (shotFx.js). */
  function bolt(o, p, hit, beat, streak = 0) { return shots.fire(o, p, { hit, beat, streak, low: isLow() }); }
  /**
   * Pass 16 (SHOT2): the hit decided at the press flies with its shot. The target is claimed, the judgement and a
   * bubble's power are kept from the press, and the point is kept as an offset from the target's centre so the shot
   * lands on the same spot of it wherever it has moved.
   */
  function wordClaimed(id) { for (const f of flights) if (f.live && f.type === 'word' && f.wid === id) return true; return false; }
  function launch(shot, type, ref, wid, point, s, j, t, theater) {
    let f = flights.find((q) => !q.live);
    if (!f) { f = flights.reduce((m, q) => (q.age / (q.flight || 1) > m.age / (m.flight || 1) ? q : m)); landShot(f); }
    f.live = true; f.age = 0; f.fresh = true; f.flight = flightTime(shot.len); f.shot = shot; f.seq = shot.seq;
    f.type = type; f.ref = ref; f.wid = wid || ''; f.id = ref ? ref.id : f.wid; f.theater = !!theater; f.t = t;
    f.power = type === 'bubble' ? ref.e : 0;
    if (j) { f.j.t = j.t; f.j.err = j.err; f.j.onBeat = j.onBeat; } else { f.j.t = t; f.j.err = 0; f.j.onBeat = false; }
    f.j.flown = 0;
    f.s.hand = s.hand; f.s.by = s.by; copy(f.s.origin, s.origin); copy(f.s.dir, s.dir);
    const c = targetCentre(f);
    if (c) { f.off.x = point.x - c.x; f.off.y = point.y - c.y; f.off.z = point.z - c.z; } else { f.off.x = 0; f.off.y = 0; f.off.z = 0; }
    copy(f.point, point);
    if (ref) ref.claim = f;
    if (ref && !theater) firstLast(ref, ref.endAt, f.j.t);   // the first and last frame are the press's
  }
  function targetCentre(f) {
    if (f.type === 'bubble') return f.ref.q;
    if (f.type === 'card') return f.ref.pos;
    const W = live.words;
    if (W && W.list) for (let i = 0; i < W.n && i < W.list.length; i++) { const w = W.list[i]; if (w && String(w.id) === f.wid) return w.pos; }
    return null;
  }
  /** Every frame: steer each shot onto its target as drawn now, and play the hit of every shot that has landed. */
  function flyShots(dt) {
    for (const f of flights) {
      if (!f.live) continue;
      if (f.fresh) f.fresh = false; else f.age += dt;   // aged from the frame after its press, as its shot is
      const gone = (f.type === 'bubble' && (f.ref.state !== 'live' || f.ref.id !== f.id)) || (f.type === 'card' && (f.ref.state !== 'up' || f.ref.id !== f.id));
      const c = gone ? null : targetCentre(f);
      if (c) { f.point.x = c.x + f.off.x; f.point.y = c.y + f.off.y; f.point.z = c.z + f.off.z; }
      if (f.shot.live && f.shot.seq === f.seq) shots.aim(f.shot, f.point.x, f.point.y, f.point.z);
      if (f.age >= f.flight) landShot(f);
    }
  }
  function landShot(f) {
    f.live = false;
    if (f.ref && f.ref.claim === f) f.ref.claim = null;
    const s = f.s, j = f.j, pt = { x: f.point.x, y: f.point.y, z: f.point.z };
    j.flown = f.age;
    if (f.type === 'bubble') {
      const b = f.ref;
      if (b.state !== 'live' || b.id !== f.id) return;   // taken another way (the gaze in theater): the shot lands on nothing
      if (f.theater) theaterPop(b, 'shot', pt, s.hand, f.t);
      else shootBubble(b, pt, s, j, f.power);
    } else if (f.type === 'card') {
      const c = f.ref;
      if (c.state !== 'up' || c.id !== f.id) return;
      shootCard(c, pt, s, j);
    } else if (f.type === 'word') shootWord({ id: f.wid }, pt, s, j);
  }
  function dropFlights() {
    for (const f of flights) { if (f.live && f.ref && f.ref.claim === f) f.ref.claim = null; f.live = false; }
    for (const b of bubbles) b.claim = null;
    for (const c of cardRecs) c.claim = null;
  }
  /** The sound's wait for an early on-beat press, less the time the shot already flew. */
  const landDelay = (j) => Math.max(0, soundDelay(j.err, j.onBeat) - (j.flown || 0));
  function resolve(s, t) {
    st.shots++;
    const got = aimAt(s.origin, s.dir);
    const start = boltFrom(s.hand, s.origin);
    let hit = null;
    if (got) hit = { type: best.type, id: best.type === 'word' ? String(live.words.list[best.wi].id) : best.ref.id, point: { x: best.point.x, y: best.point.y, z: best.point.z } };
    cut.emit('shot', { hand: s.hand, origin: s.origin, dir: s.dir, t, hit });
    const end = hit ? hit.point : { x: s.origin.x + s.dir.x * AIM.maxM, y: s.origin.y + s.dir.y * AIM.maxM, z: s.origin.z + s.dir.z * AIM.maxM };
    const j = hit ? judgeAt(t) : null;
    const shot = bolt(start, end, !!hit, !!(j && j.onBeat), hit ? streakK(cut.score.combo + 1) : 0);
    buzz('shot', false, s.hand);
    sound.shot(start.x / 0.7);
    if (isHand(s.hand)) lines.flash(s.hand === 'left' ? 0 : 1, hit ? 1 : 0.5);
    if (!hit) { st.empty++; return; }
    // pass 16 (SHOT2): decided now, played when the shot lands (flyShots)
    launch(shot, best.type, best.type === 'word' ? null : best.ref, best.type === 'word' ? hit.id : '', hit.point, s, j, t, false);
  }
  function firstLast(rec, end, t) {
    if (rec.born === frames) st.firstFrame++;
    if (t + lastStep >= end - 1e-9) st.lastFrame++;
  }
  function shootBubble(b, point, s, j, power = b.e) {
    const sc = cut.score;
    const pts = bookHit(sc, 'pop', j.onBeat);
    comboHit();
    st.hits.bubble++; if (j.onBeat) st.perfect++;
    st.lastErr = Math.round(j.err * 1000) / 1000;
    hitDist(point);
    // round 5: its power is how far along its way it was (b.e, set for this very frame by moveBubble); pass 16: at the press
    notePower(power, false);
    b.state = 'pop'; b.age = 0;
    cut.emit('pop', { id: b.id, kind: b.kind, t: j.t, err: j.err, onBeat: j.onBeat, point, hand: s.hand, by: 'shot', power });
    emitScore();
    hitJuice('pop', b.q, j.onBeat, s.dir, s.hand, TINT[b.kind] || null, sc.combo, landDelay(j), b.r * Math.max(0.3, b.scale));
    floatText(point, pts, j.onBeat);
    if (b.kind === 'flash') throwCards(b, j.t, b.s);
    else { giveBackBubble(b); payload.fire({ id: b.id, kind: b.kind, point, word: (b.entry && b.entry.text) || null, t: j.t, power }); }
  }
  /**
   * Round 5: a bubble nobody shot reaches the edge and pops itself there at power 1: its effect plays in full (a flash
   * bubble's cards burst out at the edge), with the same CCP pop, quieter and a little lower (sound.js SOUND.edgeGain),
   * and the bubble's own burst (bubbleLook hears 'pop'). No score, no 'miss', no PERFECT, no shake, no haptic: the
   * streak is left alone.
   */
  function edgePop(b, t) {
    const j = cut.judge(t);
    const point = { x: b.q.x, y: b.q.y, z: b.q.z };
    // round 9 (STAGE): a theater bubble nobody popped goes off softly (owner: "Go off softly"), under the theater cap
    const soft = b.stage === 'bubbles';
    const power = soft ? THEATER.softPower : 1;
    b.e = 1; b.s = 1;
    notePower(1, true);
    st.edgePops++;
    if (soft) st.theater.pops.edge++;
    b.state = 'pop'; b.age = 0;
    cut.emit('pop', { id: b.id, kind: b.kind, t, err: j.err, onBeat: false, point, hand: null, by: 'edge', power });
    sound.hit('pop', { rate: SOUND.edgeRate, gain: SOUND.edgeGain, pan: point.x / 0.7 });
    if (b.kind === 'flash') throwCards(b, t, 1);
    else { giveBackBubble(b); payload.fire({ id: b.id, kind: b.kind, point, word: (b.entry && b.entry.text) || null, t, power, cap: soft ? THEATER_CAP : 1 }); }
  }
  /**
   * Round 8, lane FAR (contract ROUND 7, cut.overdub): the owner records over a level, so nobody shoots and every
   * target pops itself on time. A bubble pops on its kick at the mildest (power 0, its effect's strength would be
   * PLAY.powerFloor) with its usual small pop (the edge's quiet CCP pop) and the bubble's own burst (bubbleLook hears
   * 'pop'), and NO effect: no payload, so nothing full-view hides the video from him; a flash bubble throws no cards
   * (its pictures go back). No score, no streak, no 'miss', no PERFECT, no shake, no haptic.
   */
  function selfPop(b, t, by = 'overdub') {
    const point = { x: b.q.x, y: b.q.y, z: b.q.z };
    if (by === 'overdub') st.overdub.pops++; else st.theater.selfPops++;
    b.state = 'pop'; b.age = 0;
    cut.emit('pop', { id: b.id, kind: b.kind, t, err: cut.judge(t).err, onBeat: false, point, hand: null, by, power: 0 });
    sound.hit('pop', { rate: SOUND.edgeRate, gain: SOUND.edgeGain, pan: point.x / 0.7 });
    giveBackBubble(b);
  }
  /** Round 8 (overdub): a lone card breaks by itself on its kick, softly (the deck's own dissolve, no flash, no shatter
   *  and no 'cut': nothing booked), with a quiet card pop. */
  function breakCard(c) {
    st.overdub.breaks++;
    c.state = 'hit'; c.age = 0; c.flash = 0; c.soft = true;
    sound.hit('cut', { rate: SOUND.edgeRate, gain: SOUND.edgeGain * 0.6, pan: c.pos.x / 0.7 });
  }
  function shootCard(c, point, s, j) {
    const sc = cut.score;
    let pts = bookHit(sc, 'cut', j.onBeat);
    let word = null;
    if (c.word && c.wordId && !booked.has(c.wordId)) {
      booked.add(c.wordId); word = c.word;
      pts += bookHit(sc, 'word', j.onBeat);
      st.cardWords++;
    }
    comboHit();
    st.hits.card++; if (j.onBeat) st.perfect++;
    st.lastErr = Math.round(j.err * 1000) / 1000;
    hitDist(point);
    c.state = 'hit'; c.age = 0; c.flash = 1; c.soft = false;
    cut.emit('cut', { id: c.id, bubble: c.bubble, t: j.t, err: j.err, onBeat: j.onBeat, point, dir: s.dir, speed: AIM.boltMps, hand: s.hand, by: 'shot', word });
    emitScore();
    hitJuice(word ? 'word' : 'cut', point, j.onBeat, s.dir, s.hand, c.colour, sc.combo, landDelay(j), 0);
    floatText(point, pts, j.onBeat);
  }
  function shootWord(w, point, s, j) {
    const id = String(w.id);
    const info = wordInfo.get(id);
    st.hits.word++; if (j.onBeat) st.perfect++;
    hitDist(point);
    // the words lane breaks its word when it hears this; the booking (points, juice, the text) is bookWord's
    cut.emit('wordcut', { id, text: info ? info.text : '', t: j.t, err: j.err, onBeat: j.onBeat, point, dir: s.dir, speed: AIM.boltMps, hand: s.hand,
      strong: !!(info && info.strong), by: 'shot', flown: j.flown || 0 });
  }

  /** Every 'wordcut' (this lane's own shots, or a words lane that still emits one): booked once, with the beat's bonus. */
  function bookWord(e) {
    if (!e || cut.phase !== 'play' || cut.recording || cut.theater) return;   // round 8: nothing is scored while he records (overdub too); round 9: nor in theater
    const id = String(e.id != null ? e.id : e.text);
    if (booked.has(id)) return;
    booked.add(id);
    const t = Number.isFinite(Number(e.t)) ? Number(e.t) : cut.time();
    const onBeat = typeof e.onBeat === 'boolean' ? e.onBeat : cut.judge(t).onBeat;
    const err = Number.isFinite(Number(e.err)) ? Number(e.err) : cut.judge(t).err;
    const sc = cut.score;
    const pts = bookHit(sc, 'word', onBeat);
    comboHit();
    st.words++;
    emitScore();
    const pt = e.point && Number.isFinite(e.point.x) ? e.point : pointAt(0, 0, 0.6);
    const dir = e.dir && Number.isFinite(e.dir.x) ? e.dir : { x: 0, y: 0, z: -1 };
    hitJuice('word', pt, onBeat, dir, e.hand, null, sc.combo, Math.max(0, soundDelay(err, onBeat) - (Number(e.flown) || 0)), 0);
    floatText(pt, pts, onBeat);
  }
  offs.push(cut.on('wordcut', bookWord));

  // ---- round 9 (lane STAGE): the performance of 'deeper' (stage.js decides, this draws) -------------------------------
  const _from = V(), _to = V();
  const _pk = { az: 1, el: 1 }, _pl = { az: 0, el: 0 };   // round 10 (BIRTH): the picture's share and a place on it
  let flashSeq = 0;
  /** A flash cue's picture card comes out of the video: whole on the cue's time, holding until its end. Never a target. */
  function showCard(e, t, late) {
    const c = freeCard();
    if (!c) { st.theater.noPicture++; return false; }
    const p = pics.lend();
    if (!p) { st.theater.noPicture++; st.noPicture++; return false; }
    const spot = flashSpot(flashSeq++);
    const face = heartFaceDeg();
    const midEl = face ? face.el : 18;
    // round 10 (BIRTH): out of the picture as it is now, drawn in toward its middle by its own size (birth.js)
    towardMiddle(spot.az, midEl + spot.el * 0.6, midEl, pictureK(face, _pk), _pl);
    pointAt(_pl.az, _pl.el, farStart(0.2, hazeBus.heart.r), _from);
    pointAt(spot.az * 0.7, 3 + spot.el * 0.7, STAGE.flashHoldM, _to);
    c.state = 'show'; c.src = 'stage'; c.id = String(e.id); c.bubble = ''; c.layer = p.layer; c.colour = p.colour;
    c.word = null; c.wordId = '';
    copy(c.from, _from); copy(c.to, _to);
    // it leaves the video STAGE.flashLeadS before its cue (a late one, after a seek or a lost lead, comes out quicker)
    c.t0 = t; c.t1 = late ? t + 0.3 : Math.max(t + 0.05, Number(e.at)); c.at = c.t1; c.popAt = c.t1;
    c.endAt = Number(e.end) + STAGE.flashLateS;
    c.age = 0; c.flash = 0; c.born = frames; c.ghost = null; c.soft = true;
    c.birthS = 0; c.birthK = 0;   // round 10: the performance's card keeps the entrance it had
    placeShow(c, t);
    st.theater.flashCards++;
    return true;
  }
  function placeShow(c, t) {
    const u = clamp01((t - c.t0) / Math.max(0.05, c.t1 - c.t0));
    const e = 1 - (1 - u) * (1 - u) * (1 - u);
    c.pos.x = c.from.x + (c.to.x - c.from.x) * e;
    c.pos.y = c.from.y + (c.to.y - c.from.y) * e + Math.sin((t - c.t0) * 0.7) * 0.01 * u;
    c.pos.z = c.from.z + (c.to.z - c.from.z) * e;
    faceFrame(c.pos, c.r, c.u, c.f);
    c.fade = u * u * (3 - 2 * u); c.glow = 0.15; c.pop = 0;
    c.scale = deckScale(STAGE.flashShare[0] + (STAGE.flashShare[1] - STAGE.flashShare[0]) * e);
  }
  /** Its cue is over: it dissolves by itself, the soft way an overdub card breaks (no flash, no sound, no 'cut'). */
  function endShowCard(id) {
    const c = cardRecs.find((q) => q.state === 'show' && q.id === String(id));
    if (!c) return;
    c.state = 'hit'; c.age = 0; c.flash = 0; c.soft = true;
    st.theater.flashEnded++;
  }
  /** A bubbles cue's plain bubble: out of the video, drifting toward the seat, popping itself softly. Never a target. */
  function stageBubble(b, t) {
    const face = heartFaceDeg();
    towardMiddle((rand() * 2 - 1) * 30, 2 + rand() * 18, face ? face.el : null, pictureK(face, _pk), _pl);   // round 10: on the picture as it is now
    const e = cleanEntry({ type: 'bubble', kind: 'subliminal', at: b.at, popAt: b.popAt, az: _pl.az, el: _pl.el, cards: [] });
    if (!e) return false;
    const r = spawnBubble(e, t, -1);
    if (!r) return false;
    r.stage = 'deeper';
    r.edgeAt = r.endAt = e.popAt + 2 * (60 / ((cut.grid && cut.grid.bpm) || 100));   // it drifts a third of the way in before it pops
    st.theater.stageBubbles++;
    return true;
  }
  const stage = createStage({
    say: (text, k) => payload.say(text, k),
    spiralOn: ({ k, ramp }) => payload.bandOn({ k, ramp, cap: THEATER.bandCap }),
    spiralTo: (k) => payload.bandTo(k),
    spiralOff: () => payload.bandOff(),
    // round 11 (BIRTH): the heads up picture, the glitch bubble's own effect held for its span under the band cap
    glitchOn: ({ k, ramp }) => payload.washOn({ k, ramp, cap: THEATER.bandCap }),
    glitchTo: (k) => payload.washTo(k),
    glitchOff: () => payload.washOff(),
    cardOut: (e, t, late) => showCard(e, t, late),
    cardEnd: (id) => endShowCard(id),
    bubble: (b) => stageBubble(b, cut.time()),
    beatS: () => 60 / ((cut.grid && cut.grid.bpm) || 100),
    liveBubbles: () => bubbles.reduce((n, b) => n + (b.state === 'live' && b.stage ? 1 : 0), 0),
  });
  // ---- round 9 (lane STAGE): theater mode 'bubbles', and the gaze (theater.js decides) ---------------------------------
  let thinned = null, thinFor = null, tIdx = 0, tB = 0, tNext = null, tSeq = 0;
  const headAim = createAim();
  function resetTheater(t) {
    thinned = null; thinFor = null; tNext = null;
    tB = firstOwnBeat(cut.grid, t);
    tIdx = -1;   // found again against the thinned plan on the next deal
  }
  function theaterLive() { let n = 0; for (const b of bubbles) if (b.state === 'live' && b.stage === 'bubbles') n++; return n; }
  /** A theater bubble: one of THEATER.kinds, placed so its way stays out of the rest cone, at most THEATER.maxInAir. */
  function dealTheater(raw, t) {
    const e = cleanEntry(raw);
    if (!e || t >= e.popAt + 0.05) return;
    if (theaterLive() >= THEATER.maxInAir) { st.theater.full++; return; }
    const p = placeClear(e.az, e.el, headAim.rest, (a, l) => edgeOf(a, l));
    if (p.moved) st.theater.placedAway++;
    e.az = p.az; e.el = p.el; e.cards = [];
    const b = spawnBubble(e, t, -1);
    if (!b) return;
    b.stage = 'bubbles'; b.gaze = makeGaze();
    st.theater.dealt++;
  }
  function feedTheater(t) {
    if (cut.plan) {
      if (thinFor !== cut.plan) { thinned = thinPlan(cut.plan, cut.grid); thinFor = cut.plan; tIdx = -1; }
      if (tIdx < 0) { tIdx = 0; while (tIdx < thinned.length && thinned[tIdx].popAt < t) tIdx++; }
      while (tIdx < thinned.length && thinned[tIdx].at <= t) dealTheater(thinned[tIdx++], t);
      return;
    }
    for (let guard = 0; guard < 4; guard++) {
      if (!tNext) tNext = ownTheater(cut.grid, Math.max(tB, firstOwnBeat(cut.grid, t)), tSeq);
      if (!tNext || tNext.at > t) return;
      dealTheater(tNext, t);
      tB = tNext.next; tNext = null; tSeq++;
    }
  }
  /** A theater bubble popped by a shot or by the gaze: no score, its effect stronger the later, under the theater cap. */
  function theaterPop(b, by, point, hand, t) {
    const j = cut.judge(t);
    const power = b.e;
    notePower(power, false);
    st.theater.pops[by] = (st.theater.pops[by] || 0) + 1;
    b.state = 'pop'; b.age = 0;
    cut.emit('pop', { id: b.id, kind: b.kind, t, err: j.err, onBeat: j.onBeat, point, hand, by, power });
    sound.hit('pop', { rate: by === 'gaze' ? SOUND.edgeRate : 1, gain: by === 'gaze' ? SOUND.edgeGain : undefined, pan: point.x / 0.7 });
    const size = b.r * Math.max(0.3, b.scale);
    ring(b.q.x, b.q.y, b.q.z, size, size * 2.4, 0.012 * Math.sqrt(farK(distEye(b.q))), 0.42, C.pale, 0.55);
    if (by === 'shot') buzz('pop', false, hand);
    giveBackBubble(b);
    payload.fire({ id: b.id, kind: b.kind, point, word: (b.entry && b.entry.text) || null, t, power, cap: THEATER_CAP });
  }
  /** A shot in 'bubbles': the bolt and the snap as in play; it pops the bubble it meets at once, and scores nothing. */
  function resolveTheater(s, t) {
    st.theater.shots++;
    const got = aimAt(s.origin, s.dir);
    const start = boltFrom(s.hand, s.origin);
    const hitB = got && best.type === 'bubble' && best.ref.stage === 'bubbles' ? best.ref : null;
    const hit = hitB ? { type: 'bubble', id: hitB.id, point: { x: best.point.x, y: best.point.y, z: best.point.z } } : null;
    cut.emit('shot', { hand: s.hand, origin: s.origin, dir: s.dir, t, hit });
    const end = hit ? hit.point : { x: s.origin.x + s.dir.x * AIM.maxM, y: s.origin.y + s.dir.y * AIM.maxM, z: s.origin.z + s.dir.z * AIM.maxM };
    const shot = bolt(start, end, !!hit, false);
    buzz('shot', false, s.hand);
    sound.shot(start.x / 0.7);
    if (hitB) launch(shot, 'bubble', hitB, '', hit.point, s, null, t, true);
  }
  // the gaze: where the head (the pointer on the flat page) points, and the dot shown only near a bubble
  const gzO = V(), gzD = V(), gzDot = V();
  let gzDotOn = false;
  const _hq = new THREE.Vector3();
  function gazeRay() {
    if (xr.presenting) {
      if (!xr.head) return false;
      copy(gzO, xr.head.position);
      _hq.set(0, 0, -1).applyQuaternion(xr.head.quaternion);
      gzD.x = _hq.x; gzD.y = _hq.y; gzD.z = _hq.z;
      return true;
    }
    const a = live.aim[2];
    if (!a || !a.on) return false;
    copy(gzO, a.origin); copy(gzD, a.dir);
    return true;
  }
  function gazeFrame(t, step) {
    gzDotOn = false;
    const has = gazeRay();
    if (!has) { for (const b of bubbles) if (b.state === 'live' && b.stage === 'bubbles' && b.gaze) gazeStep(b.gaze, { on: false, dt: step }); return; }
    headAim.push(dirDeg(gzD), t, step);
    const moved = headAim.moved(t);
    const covered = payload.covering();
    if (covered) st.theater.coveredFrames++;
    // the one bubble the ray is on (the nearest), and the nearest within GAZE.dotDeg for the dot
    let on = null, onD = Infinity, nearB = null, nearA = Infinity;
    for (const b of bubbles) {
      if (b.state !== 'live' || b.stage !== 'bubbles') continue;
      const r = rayDisc(gzO, gzD, b.q, b.r * Math.max(0.15, b.scale));
      const d = Math.hypot(b.q.x - gzO.x, b.q.y - gzO.y, b.q.z - gzO.z);
      if (r.hit && d < onD) { on = b; onD = d; }
      if (r.ang < GAZE.dotDeg && r.ang < nearA) { nearA = r.ang; nearB = b; }
    }
    for (const b of bubbles) {
      if (b.state !== 'live' || b.stage !== 'bubbles' || !b.gaze) continue;
      const g = b.gaze, wasOn = g.on;
      const pop = gazeStep(g, { on: b === on, moved, covered, dt: step });
      if (!wasOn && g.on) { if (g.armed) st.theater.armed++; else st.theater.slidUnder++; }
      // its ring closes as the dwell fills and reopens when the head leaves
      const fill = gazeFill(g);
      b.look.ring = gazeRing(g);
      b.look.ringA = Math.max(b.look.ripe >= 1 ? 0 : b.look.ringA * 0.5, 0.22 + 0.7 * fill);
      if (pop && !b.claim) theaterPop(b, 'gaze', { x: b.q.x, y: b.q.y, z: b.q.z }, null, t);   // pass 16: a shot already flies at it
    }
    if (nearB && nearB.state === 'live') {
      const d = Math.hypot(nearB.q.x - gzO.x, nearB.q.y - gzO.y, nearB.q.z - gzO.z);
      gzDot.x = gzO.x + gzD.x * d; gzDot.y = gzO.y + gzD.y * d; gzDot.z = gzO.z + gzD.z * d;
      gzDotOn = true;
    }
  }
  offs.push(cut.on('plan', () => { thinFor = null; }));
  offs.push(cut.on('grid', () => { thinFor = null; tNext = null; }));
  offs.push(cut.on('phase', (p) => { if (p === 'play') resetTheater(cut.time()); }));

  const performing = () => cut.mode === 'deeper' && !cut.recording && cut.phase === 'play';
  // round 9b: the cues are taken in the next frame, in order, after that frame's clearing (the contract REJOINS a span at
  // the start of play just before 'phase' is heard, so a rejoined flash card must outlive the start's clearAll)
  const cueQ = [];
  offs.push(cut.on('cue', (c) => { if (c) cueQ.push(['cue', c]); }));
  offs.push(cut.on('cueend', (c) => { if (c) cueQ.push(['end', c]); }));
  function drainCues(t) {
    for (let i = 0; i < cueQ.length; i++) { const [k, c] = cueQ[i]; if (k === 'end') stage.cueend(c, t); else if (performing()) stage.cue(c, t); }
    cueQ.length = 0;
  }
  offs.push(cut.on('mode', () => { clearAll(); stage.clear(cut.time()); payload.bandOff(); payload.washOff(); resetTheater(cut.time()); }));
  offs.push(cut.on('show', () => { stage.clear(cut.time()); }));
  offs.push(cut.on('phase', (p) => { if (p === 'play') stage.clear(cut.time()); }));

  // ---- the hands (headset): each controller's aim, its trigger, and the session's laser set aside while playing -------
  const ctls = [0, 1].map((i) => ({ i, ctl: renderer && renderer.xr ? renderer.xr.getController(i) : null, hand: i === 0 ? 'left' : 'right',
    o: V(), d: V(), valid: false, dot: V(), dotOn: false, pressed: 0 }));
  for (const h of ctls) {
    if (!h.ctl || typeof h.ctl.addEventListener !== 'function') continue;
    const on = (e) => { const s = e && e.data && e.data.handedness; if (s === 'left' || s === 'right') h.hand = s; };
    const press = () => { if (cut.phase === 'play' && xr.presenting) h.pressed = (h.pressed || 0) + 1; };
    h.ctl.addEventListener('connected', on);
    h.ctl.addEventListener('selectstart', press);
    offs.push(() => { h.ctl.removeEventListener('connected', on); h.ctl.removeEventListener('selectstart', press); });
  }
  const _o = new THREE.Vector3(), _f = new THREE.Vector3();
  function readHands() {
    field.updateWorldMatrix(true, false);
    _inv.copy(field.matrixWorld).invert();
    for (const h of ctls) {
      const c = h.ctl;
      h.valid = !!(xr.presenting && c && c.visible !== false && c.parent);
      if (!h.valid) { h.pressed = 0; continue; }
      _o.setFromMatrixPosition(c.matrixWorld);
      _f.set(0, 0, -1).transformDirection(c.matrixWorld);
      _v.copy(_o).applyMatrix4(_inv);
      _w.copy(_f).add(_o).applyMatrix4(_inv).sub(_v).normalize();
      copy(h.o, _v); copy(h.d, _w);
      if (h.pressed) { for (let k = 0; k < h.pressed; k++) queueShot(h.hand, h.o, h.d, 'ray'); h.pressed = 0; }
    }
  }
  const hidden = new Set();
  function laser(playing) {
    // the session's own white pointer line: set aside while the level plays (the faint aim line is drawn here), shown
    // again for the panels (the picker, the result)
    for (const h of ctls) {
      if (!h.ctl || !h.ctl.children) continue;
      for (const ch of h.ctl.children) {
        if (!ch || !ch.isLine) continue;
        if (playing && xr.presenting) { if (ch.visible) { ch.visible = false; hidden.add(ch); } }
        else if (hidden.has(ch)) { ch.visible = true; hidden.delete(ch); }
      }
    }
  }

  // ---- the pointer (flat page): a click fires along its ray ----------------------------------------------------------
  const canvas = renderer && renderer.domElement;
  const mouse = { x: 0, y: 0, has: false, clicks: [] };
  const raycaster = new THREE.Raycaster();
  const _ndc = new THREE.Vector2();
  const mo = V(), md = V();
  function mouseRay(cx, cy, oOut, dOut) {
    if (!camera || !canvas || typeof canvas.getBoundingClientRect !== 'function') return false;
    const rect = canvas.getBoundingClientRect();
    _ndc.set(((cx - rect.left) / Math.max(1, rect.width)) * 2 - 1, -((cy - rect.top) / Math.max(1, rect.height)) * 2 + 1);
    camera.updateMatrixWorld(true);
    raycaster.setFromCamera(_ndc, camera);
    field.updateWorldMatrix(true, false);
    _inv.copy(field.matrixWorld).invert();
    _ray.copy(raycaster.ray).applyMatrix4(_inv);
    oOut.x = _ray.origin.x; oOut.y = _ray.origin.y; oOut.z = _ray.origin.z;
    const L = _ray.direction.length() || 1;
    dOut.x = _ray.direction.x / L; dOut.y = _ray.direction.y / L; dOut.z = _ray.direction.z / L;
    return true;
  }
  const onMove = (e) => { mouse.x = e.clientX; mouse.y = e.clientY; mouse.has = true; };
  const onLeave = () => { mouse.has = false; };
  const onDown = (e) => {
    if (xr.presenting || cut.phase !== 'play' || (e && e.button != null && e.button !== 0)) return;
    mouse.x = e.clientX; mouse.y = e.clientY; mouse.has = true;
    mouse.clicks.push(e.clientX, e.clientY);
  };
  if (canvas && canvas.addEventListener) {
    canvas.addEventListener('pointermove', onMove);
    canvas.addEventListener('pointerleave', onLeave);
    canvas.addEventListener('pointerdown', onDown);
    offs.push(() => { canvas.removeEventListener('pointermove', onMove); canvas.removeEventListener('pointerleave', onLeave); canvas.removeEventListener('pointerdown', onDown); });
  }
  const mdot = V(); let mdotOn = false;
  function readMouse() {
    const a = live.aim[2];
    a.on = false;
    if (xr.presenting || !camera) { mouse.clicks.length = 0; return; }
    for (let k = 0; k + 1 < mouse.clicks.length; k += 2) if (mouseRay(mouse.clicks[k], mouse.clicks[k + 1], mo, md)) queueShot('mouse', mo, md, 'mouse');
    mouse.clicks.length = 0;
    if (mouse.has && mouseRay(mouse.x, mouse.y, mo, md)) { a.on = true; copy(a.origin, mo); copy(a.dir, md); }
  }

  // ---- the ghost (?auto=1): aims a hand at a target and fires (rules.js ghostShot) ------------------------------------
  const gd = V();
  function ghostFire(hand, pt, why) {
    const h = ctls.find((q) => q.hand === hand && q.valid);
    const o = h ? h.o : GHOST_HAND[hand];
    gd.x = pt.x - o.x; gd.y = pt.y - o.y; gd.z = pt.z - o.z;
    queueShot(hand, o, gd, 'auto');
    st.ghost[why] = (st.ghost[why] || 0) + 1;
  }
  function stepGhost(t) {
    if (!auto || cut.phase !== 'play') return;
    for (const b of bubbles) {
      if (b.state !== 'live' || !b.ghost || t < b.ghost.at) continue;
      const g = b.ghost; b.ghost = null;
      ghostFire(b.q.x < 0 ? 'left' : 'right', b.q, g.why);
    }
    for (const c of cardRecs) {
      if (c.state !== 'up' || !c.ghost || t < c.ghost.at) continue;
      const g = c.ghost; c.ghost = null;
      ghostFire(c.pos.x < 0 ? 'left' : 'right', c.pos, g.why);
    }
    // the words in the air: each new one gets its own ghost decision, timed on its kick (lift plus the lead)
    const W = live.words;
    if (!W || !W.list) return;
    for (let i = 0; i < W.n && i < W.list.length; i++) {
      const w = W.list[i];
      if (!w || !w.id) continue;
      const id = String(w.id);
      let g = wordGhosts.find((q) => q.id === id);
      if (!g) {
        g = wordGhosts.find((q) => !q.id) || wordGhosts.reduce((m, q) => (q.seen < m.seen ? q : m));
        g.id = id;
        const info = wordInfo.get(id);
        const lift = info && Number.isFinite(info.flyAt) ? info.flyAt : t;
        const kick = Math.max(t, lift + PLAY.leadS);
        g.ghost = ghostShot(ghostSeq++, t, kick, kick + 4, cut.grid);
        if (!g.ghost) st.ghost.unshot++;
      }
      g.seen = frames;
      if (g.ghost && t >= g.ghost.at && !booked.has(id)) {
        const why = g.ghost.why; g.ghost = null;
        ghostFire(w.pos.x < 0 ? 'left' : 'right', w.pos, why);
        st.ghost.words++;
      }
    }
  }

  // ---- the shake --------------------------------------------------------------------------------------------------
  const worldBase = new THREE.Vector3(); let worldMine = null;
  const sum = V();
  /**
   * Pass 15 (JUICE): the video screen (sync/heart.js hangs its picture and steam in the field by these names, at the
   * field's origin) takes its own push along the shot, SHAKE.screenK times the field's, so at 5 m the jolt reads (about
   * 0.2 degrees) while the near targets move only millimetres. Never the camera or the rig; nothing at low motion
   * (the jolt is 0 there). Looked up only while a jolt runs, and put back at the origin when it settles.
   */
  let screens = null, screenMoved = false;
  const SCREEN_NAMES = ['cut-heart', 'cut-heart-steam'];
  function pushScreen() {
    const moving = !!(sum.x || sum.y || sum.z);
    if (!moving && !screenMoved) return;
    let stale = !screens;
    if (screens) for (const m of screens) if (m.parent !== field) stale = true;
    if (stale && moving) { screens = []; for (const n of SCREEN_NAMES) { const m = field.getObjectByName(n); if (m && m.parent === field) screens.push(m); } }
    const k = SHAKE.screenK;
    if (screens) for (const m of screens) if (m.parent === field) m.position.set(sum.x * k, sum.y * k, sum.z * k);
    screenMoved = moving;
  }
  function stepShake(dt) {
    sum.x = 0; sum.y = 0; sum.z = 0;
    for (const k of jolts) {
      if (!k.live) continue;
      k.age += dt;
      if (k.age >= SHAKE.lifeS) { k.live = false; continue; }
      const s = shakeAt(k.age) * k.amp;
      sum.x += k.x * s; sum.y += k.y * s; sum.z += k.z * s;
    }
    pushScreen();
    if (xr.presenting) {
      field.position.set(sum.x, sum.y, sum.z);
      if (world) {
        if (!worldMine || world.position.distanceToSquared(worldMine) > 1e-12) worldBase.copy(world.position);
        world.position.set(worldBase.x + sum.x * SHAKE.roomK, worldBase.y + sum.y * SHAKE.roomK, worldBase.z + sum.z * SHAKE.roomK);
        if (!worldMine) worldMine = new THREE.Vector3();
        worldMine.copy(world.position);
      }
    } else {
      if (field.position.x || field.position.y || field.position.z) field.position.set(0, 0, 0);
      if (world && worldMine) { world.position.copy(worldBase); worldMine = null; }
      if (camera) {
        camera.position.set(0, 0, 0);
        camera.rotation.set(FLAT_PITCH + sum.y * SHAKE.flatRadPerM, -sum.x * SHAKE.flatRadPerM, 0, 'YXZ');
        camera.updateMatrixWorld(true);
      }
    }
  }

  // ---- the contract's live lists ------------------------------------------------------------------------------------
  function writeLive() {
    const LB = live.bubbles, LC = live.cards;
    let n = 0;
    for (const b of bubbles) {
      if (b.state !== 'live' || n >= LB.list.length) continue;
      const e = LB.list[n++];
      e.id = b.id; e.kind = b.kind; copy(e.pos, b.q); e.r = b.r * b.scale;
    }
    LB.n = n;
    n = 0;
    for (const c of cardRecs) {
      if (c.state !== 'up' || n >= LC.list.length) continue;
      const e = LC.list[n++];
      e.id = c.id; copy(e.pos, c.pos); copy(e.right, c.r); copy(e.up, c.u);
      e.hw = CARD.hw * c.scale; e.hh = CARD.hh * c.scale; e.word = c.word;
    }
    LC.n = n;
    for (let i = 0; i < 2; i++) {
      const a = live.aim[i];
      const h = ctls.find((q) => q.hand === a.hand && q.valid);
      a.on = !!h;
      if (h) { copy(a.origin, h.o); copy(a.dir, h.d); }
    }
    for (const b of live.blades) b.on = false;
    return LB.n + LC.n;
  }
  /** Round 10 (BIRTH): the most bubble and card records held at once (live, popping, hit, showing), for the pool check. */
  function notePeaks() {
    let nb = 0, nc = 0;
    for (const b of bubbles) if (b.state !== 'dead') nb++;
    for (const c of cardRecs) if (c.state !== 'dead') nc++;
    if (nb > st.peak.bubbles) st.peak.bubbles = nb;
    if (nc > st.peak.cards) st.peak.cards = nc;
  }
  /** Where each aim meets its first target now: the soft dots, and each hand's faint line. */
  function stepAims(shooting = true) {
    // round 8: no dot on a target while recording over a level (nothing can be shot; the aim lines stay for his taps)
    for (const h of ctls) {
      h.dotOn = false;
      if (!h.valid) continue;
      if (shooting && cut.phase === 'play' && aimAt(h.o, h.d)) { copy(h.dot, best.point); h.dotOn = true; }
    }
    mdotOn = false;
    const a = live.aim[2];
    if (shooting && a.on && cut.phase === 'play' && aimAt(a.origin, a.dir)) { copy(mdot, best.point); mdotOn = true; }
  }

  // ---- drawing -----------------------------------------------------------------------------------------------------
  const order = new Int32Array(NB), far = new Float32Array(NB);
  function drawBubbles(dt, mk) {
    const bub = A.bub.array, look = A.look.array, tn = A.tint.array, lab = A.label.array;
    const nslots = bub.length / 4;
    let n = 0;
    for (let i = 0; i < NB; i++) { order[i] = i; const b = bubbles[i]; far[i] = b.state === 'dead' ? -1 : (b.q.x - eye.x) ** 2 + (b.q.y - eye.y) ** 2 + (b.q.z - eye.z) ** 2; }
    for (let i = 1; i < NB; i++) { const k = order[i], kd = far[k]; let j = i - 1; while (j >= 0 && far[order[j]] < kd) { order[j + 1] = order[j]; j--; } order[j + 1] = k; }
    for (let s = 0; s < NB; s++) {
      const b = bubbles[order[s]];
      if (b.state === 'dead') continue;
      let scale = b.scale, alpha = b.alpha, bright = b.look.bright;
      if (b.state === 'pop') {
        const u = clamp01(b.age / BUBBLES.popS);
        scale = Math.max(0.3, b.scale) * (1.38 + 0.3 * (1 - (1 - u) * (1 - u))); alpha = (1 - u) * (1 - u); bright = 1.9;
      } else {
        alpha *= clamp01(0.25 + b.look.ripe * 1.5 + 1.2 * b.bl.floor);   // round 10: a bubble being born shows at once
        if (!b.bl.done) bright *= 1 + b.bl.glow;                         // and glows as it is born
      }
      if (!(alpha > 0.002)) continue;
      const o4 = n * 4, o3 = n * 3;
      const tint = TINT[b.kind] || TINT.flash;
      bub[o4] = b.q.x; bub[o4 + 1] = b.q.y; bub[o4 + 2] = b.q.z; bub[o4 + 3] = (b.r / 0.47) * scale;
      look[o4] = alpha; look[o4 + 1] = b.phase; look[o4 + 2] = FACE[b.kind] || 0; look[o4 + 3] = 0;
      tn[o3] = Math.min(2, tint[0] * bright); tn[o3 + 1] = Math.min(2, tint[1] * bright); tn[o3 + 2] = Math.min(2, tint[2] * bright);
      const L = LABEL[b.kind] || LABEL.flash;
      lab[o4] = L[0]; lab[o4 + 1] = L[1]; lab[o4 + 2] = L[2]; lab[o4 + 3] = L[3];
      n++;
    }
    for (let k = n; k < nslots; k++) look[k * 4] = 0;
    A.bub.needsUpdate = true; A.look.needsUpdate = true; A.tint.needsUpdate = true; A.label.needsUpdate = true;
    bubbleKit.shared.uTime.value = (bubbleKit.shared.uTime.value + dt) % 4096;
    bubbleKit.shared.uOrigin.value.copy(eyeW);
    bubbleKit.shared.uUpW.value.set(0, 1, 0);
    bubbleKit.shared.uField.value.set(1, 1);
    void mk;
  }
  function drawCards() {
    cards.begin();
    for (const c of cardRecs) {
      if (c.state === 'up' || c.state === 'show') cards.put(c.pos, c.r, c.u, c.f, c.scale, c.layer, c.fade, c.flash, c.glow, null, c.pop);
      else if (c.state === 'hit') {
        // the stand-in hit: a flash of warm light and a quick dissolve from the middle (the deck's own pop look)
        const u = clamp01(c.age / CARD_HIT_S);
        c.flash = c.soft ? 0 : Math.max(0, 1 - c.age / 0.1);   // round 8: a card breaking by itself (overdub) has no flash
        cards.put(c.pos, c.r, c.u, c.f, c.scale * (1 + 0.15 * u), c.layer, 1 - u * u, c.flash, 1, null, Math.min(1, 0.35 + u));
      }
    }
    cards.end();
  }

  function stepSprites(dt, presenting) {
    parts.step(dt);
    sprites.begin();
    // the ripening: a ring closing onto each target exactly on its kick
    // round 10 (BIRTH): drawn bright in the room's tone for the first moment of its birth
    for (const b of bubbles) {
      const born = b.state === 'live' && !b.bl.done ? b.bl.ring : 0;
      if (b.state !== 'live' || !(Math.max(b.look.ringA, born) > 0.01)) continue;
      const R = b.r * Math.max(0.15, b.scale) * b.look.ring * 1.05;
      ringTone(born, _rc);
      sprites.ring(b.q.x, b.q.y, b.q.z, R, RIPEN.ringW * farK(distEye(b.q)) * (0.5 + born), _rc[0], _rc[1], _rc[2], Math.max(b.look.ringA * b.alpha, born));
    }
    for (const c of cardRecs) {
      const born = c.state === 'up' && !c.bl.done ? c.bl.ring : 0;
      if (c.state !== 'up' || c.src !== 'lone' || !(Math.max(c.look.ringA, born) > 0.01)) continue;
      const R = Math.hypot(CARD.hw, CARD.hh) * c.scale * c.look.ring;
      ringTone(born, _rc);
      sprites.ring(c.pos.x, c.pos.y, c.pos.z, R, RIPEN.ringW * farK(distEye(c.pos)) * (0.5 + born), _rc[0], _rc[1], _rc[2], Math.max(c.look.ringA, born));
    }
    // the soft dots where each aim meets its first target (about half a degree to the eye)
    for (const h of ctls) if (h.dotOn) aimDot(h.dot);
    if (mdotOn && !presenting) aimDot(mdot);
    if (gzDotOn) gazeDot(gzDot);   // round 9: where the head points, only while a theater bubble is near
    // pass 15 (JUICE): the shots: head, trail pouring into the hit, shed motes, muzzle flash (shotFx.js)
    shots.draw(sprites, eye, 0);
    // the aim lines (headset): one faint ribbon per hand to its dot, or a short way into the room
    for (const h of ctls) {
      const show = presenting && h.valid && cut.phase === 'play' && !theaterNow;   // round 9: no aim lines in theater
      if (!show) { lines.set(h.hand === 'left' ? 0 : 1, false); continue; }
      const L = h.dotOn ? Math.hypot(h.dot.x - h.o.x, h.dot.y - h.o.y, h.dot.z - h.o.z) : AIM_LINE_M;
      _d.x = h.o.x + h.d.x * L; _d.y = h.o.y + h.d.y * L; _d.z = h.o.z + h.d.z * L;
      lines.set(h.hand === 'left' ? 0 : 1, true, h.o, _d, h.dotOn ? 0.32 : 0.18);
    }
    lines.step(dt);
    for (const k of rings) {
      if (!k.live) continue;
      k.age += dt;
      const u = k.age / k.life;
      if (u >= 1) { k.live = false; continue; }
      const e = 1 - (1 - u) * (1 - u);
      sprites.ring(k.x, k.y, k.z, k.r0 + (k.r1 - k.r0) * e, k.w * (1 - 0.5 * u), k.c[0], k.c[1], k.c[2], k.a * (1 - u));
    }
    for (const p of parts.parts) {
      if (!p.live) continue;
      sprites.dot(p.x, p.y, p.z, p.size, p.cr, p.cg, p.cb, p.a * envelope(p.env, p.age / p.life));
    }
    sprites.end();
  }
  /** Round 10: the ripening ring's colour, the pale mixed toward the room's tone by its birth's share (0 none). */
  const _rc = [0, 0, 0];
  function ringTone(born, out) {
    const w = clamp01(born / BIRTH.ringA);
    for (let i = 0; i < 3; i++) out[i] = C.pale[i] + (toneB[i] - C.pale[i]) * w;
    return out;
  }
  function gazeDot(p) {
    const d = Math.max(0.3, distEye(p));
    sprites.dot(p.x, p.y, p.z, 0.007 * d, C.pale[0], C.pale[1], C.pale[2], 0.22);
    sprites.dot(p.x, p.y, p.z, 0.0025 * d, C.white[0], C.white[1], C.white[2], 0.42);
  }
  function aimDot(p) {
    const d = Math.max(0.3, distEye(p));
    sprites.dot(p.x, p.y, p.z, 0.009 * d, C.accent[0], C.accent[1], C.accent[2], 0.28);
    sprites.dot(p.x, p.y, p.z, 0.0035 * d, C.white[0], C.white[1], C.white[2], 0.6);
  }

  const tok = new Array(14);
  const PERFECT = ['PERFECT'];
  const _q = V();
  const look = { alpha: 0, rise: 0, done: false };
  function stepText(dt) {
    text.begin(eye);
    for (const k of floats) {
      if (!k.live) continue;
      k.age += dt;
      floatLook(k.age, look);
      if (look.done) { k.live = false; continue; }
      const y = k.y + k.h * 0.9 + k.h * FLOAT.riseK * look.rise;
      // the line's right, square to the eye
      _q.x = eye.z - k.z; _q.y = 0; _q.z = -(eye.x - k.x);
      const L = Math.hypot(_q.x, _q.z) || 1; _q.x /= L; _q.z /= L;
      const m = text.numberTokens(k.value, '+', tok);
      const H = k.h * popScale(k.age, k.beat);   // pass 15 (JUICE): the points pop, a quick swell past their size and back
      if (k.beat) {
        // PERFECT with its points beside it, the pair centred on the hit point
        const hp = H, hn = H * 0.78, gap = H * 0.25;
        const w1 = text.widthOf(PERFECT, 1, hp), w2 = text.widthOf(tok, m, hn);
        const x0 = -(w1 + gap + w2) / 2;
        text.line(PERFECT, 1, k.x + _q.x * x0, y, k.z + _q.z * x0, _q.x, 0, _q.z, hp, C.gold[0] / 255, C.gold[1] / 255, C.gold[2] / 255, look.alpha, 1);
        const x1 = x0 + w1 + gap;
        text.line(tok, m, k.x + _q.x * x1, y - (hp - hn) * 0.3, k.z + _q.z * x1, _q.x, 0, _q.z, hn, C.white[0] / 255, C.white[1] / 255, C.white[2] / 255, look.alpha, 1);
      } else {
        text.line(tok, m, k.x, y, k.z, _q.x, 0, _q.z, H * 0.78, C.pale[0] / 255, C.pale[1] / 255, C.pale[2] / 255, look.alpha * 0.9);
      }
    }
    text.end();
  }

  // ---- the frame -------------------------------------------------------------------------------------------------
  let lastStep = 1 / 60;
  let theaterNow = false;
  let juiceK = 1;   // pass 15 (JUICE): 1, or less while a probe holds the shots, sparks, rings and text for a still
  function frame(dt) {
    const step = Math.max(0, Math.min(0.05, Number(dt) || 0));
    frames++;
    lastStep = step || lastStep;
    const presenting = !!xr.presenting;
    const t = cut.time();
    // a seek or a jump: what was alive belongs to another moment of the track
    if (t < lastT - 0.25 || t > lastT + 1.5) { clearAll(); booked.clear(); resetCursor(t); st.seeks++; presses.length = 0; stage.clear(t); resetTheater(t); }
    lastT = t;
    const mk = motionK();
    readEye();
    pics.frame();
    sound.warm();
    const playing = cut.phase === 'play';
    // round 5: while the owner records a take nothing is dealt, nothing shows and no shot is fired (the aims are still
    // written to cut.live.aim and the faint aim lines still drawn, so the take lane knows where he points)
    const rec = !!cut.recording;
    // round 8 (FAR, contract ROUND 7): recording OVER a level deals it as in play, but nobody shoots and every target
    // pops itself on time (selfPop, breakCard); his presses are the take lane's taps
    const over = rec && !!cut.overdub;
    if (rec) {
      st.recFrames++;
      if (over) st.overdub.frames++;
      else if (cut.live.bubbles.n || cut.live.cards.n || bubbles.some((b) => b.state !== 'dead')) clearAll();
    }
    // round 9 (STAGE, contract ROUND 9): theater mode, read every frame (the picker changes it between runs). In every
    // theater mode nothing of the shooter plan is dealt, no aim line shows, nothing is scored, no 'miss', no streak (the
    // branches record mode has); 'deeper' performs cut.show (stage.js). Recording wins over a theater mode.
    const theater = !rec && !!cut.theater;
    const mode = theater ? cut.mode : 'play';
    theaterNow = theater;
    if (theater && playing && st.theater.frames[mode] != null) st.theater.frames[mode]++;
    beatPulse = Math.max(0, beatPulse - step / 0.16);
    // 1. deal what appears now, 2. move everything and retire what is over, 3. resolve every shot against what is left
    if (playing && !theater && (!rec || over)) feed(t);
    drainCues(t);
    if (playing && mode === 'deeper') stage.frame(t, cut.show);
    if (playing && mode === 'bubbles') feedTheater(t);
    stepTargets(t, step, mk, over);
    readHands();
    readMouse();
    laser(playing);
    if (playing && !rec && !theater) {
      stepGhost(t);
      for (const s of presses) resolve(s, t);
    } else if (playing && mode === 'bubbles') {
      for (const s of presses) resolveTheater(s, t);
    }
    presses.length = 0;
    // pass 16 (SHOT2): the shots age, follow their targets and land (each landing plays its hit in this frame, before
    // cut.live is written, so the other lanes see the target gone in the same frame)
    shots.step(step * juiceK, eye);
    flyShots(step * juiceK);
    const up = writeLive();
    notePeaks();
    if (playing && mode === 'bubbles') gazeFrame(t, Math.max(0, Math.min(0.1, Number(dt) || 0))); else gzDotOn = false;   // the dwell on the frame's own time, not the lane's 0.05 s step
    stepAims(!rec && !theater);
    if (playing && !rec && !theater) easeCombo(step, up);
    for (const k of echoes) { if (!k.live) continue; k.wait -= step; if (k.wait <= 0) { k.live = false; try { xr.haptic(k.hand, k.i, k.ms); } catch (e) { /* ignore */ } } }
    stepShake(step);
    readEye();
    drawBubbles(step, mk);
    drawCards();
    stepSprites(step * juiceK, presenting);   // pass 15: a probe may slow or hold the juice for a still (api.juiceSpeed)
    stepText(step * juiceK);
    // the dome's effects run on the frame's own time (the dome clamps it at 0.1 s), not on the lane's 0.05 s step
    payload.frame(Math.max(0, Math.min(0.1, Number(dt) || 0)), presenting);
  }

  try { pics.warm(); sound.warm(); } catch (e) { /* ignore */ }

  const _s = new THREE.Vector3();
  function onCanvas(p, o, rect) {
    if (!rect) return;
    _s.set(p.x, p.y, p.z).applyMatrix4(field.matrixWorld).project(camera);
    o.sx = rect.left + (_s.x + 1) / 2 * rect.width; o.sy = rect.top + (1 - _s.y) / 2 * rect.height;
  }
  const api = {
    stats() {
      return { ...st, kinds: { ...st.kinds }, hits: { ...st.hits }, left: { ...st.left }, hitDist: { ...st.hitDist }, ghost: { ...st.ghost },
        power: { ...st.power }, births: { ...st.births }, dropped: { ...st.dropped }, peak: { ...st.peak }, flightBeats, birthOn, recording: !!cut.recording, overdub: { ...st.overdub, on: !!(cut.recording && cut.overdub) }, frames,
        theater: { ...st.theater, frames: { ...st.theater.frames }, mode: cut.mode, on: theaterNow, showCards: cardRecs.filter((c) => c.state === 'show').length }, stage: stage.stats(),
        liveBubbles: bubbles.filter((b) => b.state === 'live').length, liveCards: cardRecs.filter((c) => c.state === 'up').length,
        payload: payload.stats(), lines: lines.stats(), pictures: pics.stats(), sound: sound.stats(), sparks: sprites.count, glyphs: text.count,
        options: { ...opt }, auto, aims: live.aim.map((a) => a.on), floats: floats.filter((f) => f.live).length,
        shake: Math.round(Math.hypot(sum.x, sum.y, sum.z) * 10000) / 10,
        // pass 15 (JUICE): the shots drawn (fired, in the air, peak, motes shed) and the screen's own push now (mm)
        shotFx: { ...shots.stats(), now: shots.now() }, flights: flights.filter((f) => f.live).length, screens: screens ? screens.length : 0, juiceK,
        screenMm: Math.round(Math.hypot(sum.x, sum.y, sum.z) * SHAKE.screenK * 10000) / 10 };
    },
    /** The renderer's draw calls in the last frame drawn (the whole page, not this lane alone). */
    drawCalls() { return renderer && renderer.info ? renderer.info.render.calls : null; },
    /**
     * For a probe: every target in the air now, numbers only, with when it appeared, ripens and is gone; on the flat
     * page each also says where it is on the canvas (sx, sy in CSS pixels), so a probe can click it.
     */
    targets() {
      let rect = null;
      if (!xr.presenting && camera && canvas && typeof canvas.getBoundingClientRect === 'function') rect = canvas.getBoundingClientRect();
      if (rect) { field.updateWorldMatrix(true, false); camera.updateMatrixWorld(true); }
      const t = cut.time();
      return {
        t,
        bubbles: bubbles.filter((b) => b.state === 'live').map((b) => {
          const o = { id: b.id, kind: b.kind, at: b.entry.at, popAt: b.entry.popAt, edgeAt: b.edgeAt, endAt: b.endAt, power: Math.round(b.e * 1000) / 1000,
            near: Math.round(b.s * 1000) / 1000, stage: b.stage || null, gaze: b.gaze ? Math.round(gazeFill(b.gaze) * 1000) / 1000 : null, armed: b.gaze ? b.gaze.armed : null,
            x: b.q.x, y: b.q.y, z: b.q.z, r: b.r * b.scale, claimed: !!b.claim,
            dist: Math.round(distEye(b.q) * 1000) / 1000, born: b.born === frames };
          onCanvas(b.q, o, rect);
          return o;
        }),
        cards: cardRecs.filter((c) => c.state === 'up').map((c) => {
          const o = { id: c.id, src: c.src, at: c.at, popAt: c.popAt, edgeAt: c.t1, endAt: c.endAt, x: c.pos.x, y: c.pos.y, z: c.pos.z, word: c.word, away: c.away, claimed: !!c.claim,
            hh: CARD.hh * c.scale, dist: Math.round(distEye(c.pos) * 1000) / 1000, born: c.born === frames };
          onCanvas(c.pos, o, rect);
          return o;
        }),
      };
    },
    /** Round 9: the performance's flash cards up now (never targets), numbers only: { id, fade, x, y, z, hh, dist, endAt }. */
    shows() {
      return cardRecs.filter((c) => c.state === 'show' || (c.state === 'hit' && c.src === 'stage')).map((c) => ({ id: c.id, state: c.state,
        fade: Math.round(c.fade * 1000) / 1000, x: c.pos.x, y: c.pos.y, z: c.pos.z, hh: CARD.hh * c.scale, dist: Math.round(distEye(c.pos) * 1000) / 1000, at: c.t1, endAt: c.endAt }));
    },
    /** Round 10 (BIRTH), for a probe: births on or off (to measure what they cost), and each target's birth now. */
    setBirth(on) { birthOn = !!on; return birthOn; },
    births() {
      const out = [];
      for (const b of bubbles) if (b.state === 'live' && b.birthS > 0 && !b.bl.done) out.push({ id: b.id, type: 'bubble', age: b.age, floor: b.bl.floor, glow: b.bl.glow, ring: b.bl.ring, kick: b.birthK, scale: b.scale });
      for (const c of cardRecs) if (c.state === 'up' && c.birthS > 0 && !c.bl.done) out.push({ id: c.id, type: 'card', age: c.age, floor: c.bl.floor, glow: c.bl.glow, ring: c.bl.ring, kick: c.birthK, scale: c.scale });
      return { ...st.births, flightBeats, on: birthOn, now: out };
    },
    /** For a probe or a test: fire one shot now, resolved in the next frame (origin and dir in the field). */
    fire(hand, origin, dir) { queueShot(hand || 'right', origin, dir, 'probe'); },
    /** Fire from a hand point straight at a field point. */
    fireAt(point, hand = 'right', from = null) {
      const o = from || GHOST_HAND[hand === 'left' ? 'left' : 'right'];
      queueShot(hand, o, { x: point.x - o.x, y: point.y - o.y, z: point.z - o.z }, 'probe');
    },
    /** Pass 15, for a probe's still: the juice's own clock (shots, sparks, rings, text) at k of real time, 0 holds it. */
    juiceSpeed(k) { juiceK = Math.max(0, Math.min(1, Number(k) || 0)); return juiceK; },
    /** Pass 16, for a probe: where a controller is and points now, in the field ({ valid, o, d }). */
    handPose(hand = 'right') { const h = ctls.find((q) => q.hand === hand); return h ? { valid: !!h.valid, o: { ...h.o }, d: { ...h.d } } : null; },
  };

  return {
    api, frame,
    dispose() {
      for (const o of offs) { try { o(); } catch (e) { /* ignore */ } }
      laser(false);
      clearAll();
      for (const p of [bubbleKit, pics, cards, sprites, text, sound, lines, payload, shots]) { try { p.dispose(); } catch (e) { /* ignore */ } }
      if (sprites.mesh.parent) sprites.mesh.parent.remove(sprites.mesh);
      field.position.set(0, 0, 0);
      if (screens) for (const m of screens) m.position.set(0, 0, 0);
      if (world && worldMine) world.position.copy(worldBase);
      for (const a of live.aim) a.on = false;
    },
  };
}

// ---- the aim lines -------------------------------------------------------------------------------------------------
/**
 * The two hands' faint aim lines in ONE draw: each a thin ribbon from the hand to where its aim meets a target (or a
 * short way into the room), turned to face the eye about its own line in the vertex shader, a pale core in a soft
 * glow of the preset's accent, fading toward its far end. Additive, depth tested, drawing no depth. A shot flares
 * that hand's line for a moment.
 */
const LINE = Object.freeze({ rows: 16, widthM: 0.0032, widen: 1.6, flareS: 0.2 });
const LINE_VERT = /* glsl */`
attribute float aS;
attribute float aSide;
attribute float aHand;
uniform vec3 uB0; uniform vec3 uT0; uniform vec3 uB1; uniform vec3 uT1;
uniform vec4 uLook0; uniform vec4 uLook1;   // on, strength, flare, width
varying float vS; varying float vX; varying float vA; varying float vF;
void main() {
  bool left = aHand < 0.5;
  vec3 b = left ? uB0 : uB1; vec3 t = left ? uT0 : uT1; vec4 L = left ? uLook0 : uLook1;
  float s = aS;
  vec4 wp = modelMatrix * vec4(mix(b, t, s), 1.0);
  vec3 wd = normalize(mat3(modelMatrix) * (t - b));
  vec3 toEye = wp.xyz - cameraPosition;
  vec3 side = cross(wd, toEye);
  float sl = length(side);
  side = sl > 1e-6 ? side / sl : vec3(1.0, 0.0, 0.0);
  float w = L.w * (1.0 + ${LINE.widen.toFixed(2)} * s) * (1.0 + 0.8 * L.z);
  wp.xyz += side * aSide * w * L.x;
  vS = s; vX = aSide; vA = L.x * L.y; vF = L.z;
  gl_Position = projectionMatrix * viewMatrix * wp;
}`;
const LINE_FRAG = /* glsl */`
uniform vec3 uCore;
uniform vec3 uGlow;
varying float vS; varying float vX; varying float vA; varying float vF;
void main() {
  float x = abs(vX);
  float core = exp(-x * x * 30.0);
  float glow = exp(-x * x * 3.2) * 0.45;
  float along = mix(0.25, 1.0, pow(1.0 - vS, 1.2)) * smoothstep(0.0, 0.03, vS);
  float a = (core + glow) * along * vA * (1.0 + 2.0 * vF);
  if (a < 0.003) discard;
  vec3 col = mix(uGlow, uCore, clamp(core + 0.5 * vF, 0.0, 1.0));
  gl_FragColor = vec4(col, clamp(a, 0.0, 1.0));
  #include <colorspace_fragment>
}`;

function createLines(THREE) {
  const R = LINE.rows, per = (R + 1) * 2, n = per * 2;
  const aS = new Float32Array(n), aSide = new Float32Array(n), aHand = new Float32Array(n);
  const index = [];
  for (let h = 0; h < 2; h++) {
    for (let r = 0; r <= R; r++) {
      const v = h * per + r * 2;
      aS[v] = aS[v + 1] = r / R; aSide[v] = -1; aSide[v + 1] = 1; aHand[v] = aHand[v + 1] = h;
      if (r < R) index.push(v, v + 1, v + 2, v + 1, v + 3, v + 2);
    }
  }
  const geo = new THREE.BufferGeometry();
  geo.setAttribute('position', new THREE.BufferAttribute(new Float32Array(n * 3), 3));
  geo.setAttribute('aS', new THREE.BufferAttribute(aS, 1));
  geo.setAttribute('aSide', new THREE.BufferAttribute(aSide, 1));
  geo.setAttribute('aHand', new THREE.BufferAttribute(aHand, 1));
  geo.setIndex(index);
  const U = {
    uB0: { value: new THREE.Vector3() }, uT0: { value: new THREE.Vector3(0, 0, -1) },
    uB1: { value: new THREE.Vector3() }, uT1: { value: new THREE.Vector3(0, 0, -1) },
    uLook0: { value: new THREE.Vector4(0, 0, 0, LINE.widthM) }, uLook1: { value: new THREE.Vector4(0, 0, 0, LINE.widthM) },
    uCore: { value: new THREE.Color(1, 0.98, 0.96) }, uGlow: { value: new THREE.Color(1, 0.41, 0.7) },
  };
  const mat = new THREE.ShaderMaterial({ uniforms: U, vertexShader: LINE_VERT, fragmentShader: LINE_FRAG, transparent: true,
    depthTest: true, depthWrite: false, blending: THREE.AdditiveBlending, side: THREE.DoubleSide });
  mat.toneMapped = false;
  const mesh = new THREE.Mesh(geo, mat);
  mesh.name = 'cut-aims';
  mesh.frustumCulled = false;
  mesh.renderOrder = 9;
  mesh.visible = false;
  const flare = [0, 0], on = [false, false];
  let flares = 0;
  const B = [U.uB0.value, U.uB1.value], T = [U.uT0.value, U.uT1.value], L = [U.uLook0.value, U.uLook1.value];
  return {
    mesh,
    /** Hand i (0 left, 1 right): shown or not, its start and end in the field, its strength 0..1. */
    set(i, show, base, tip, strength) {
      on[i] = !!show;
      if (!show) { L[i].x = 0; return; }
      B[i].set(base.x, base.y, base.z); T[i].set(tip.x, tip.y, tip.z);
      L[i].x = 1; L[i].y = strength;
    },
    flash(i, k = 1) { flare[i] = Math.max(flare[i], k); flares++; },
    step(dt) {
      for (let i = 0; i < 2; i++) { flare[i] = Math.max(0, flare[i] - dt / LINE.flareS); L[i].z = flare[i]; }
      mesh.visible = on[0] || on[1];
    },
    setColours(accent, white) {
      if (accent) U.uGlow.value.setRGB(accent[0] / 255, accent[1] / 255, accent[2] / 255, THREE.SRGBColorSpace);
      if (white) U.uCore.value.setRGB(white[0] / 255, white[1] / 255, white[2] / 255, THREE.SRGBColorSpace);
    },
    stats: () => ({ on: on.slice(), flares, rows: R, tris: index.length / 3 }),
    dispose() { if (mesh.parent) mesh.parent.remove(mesh); geo.dispose(); mat.dispose(); },
  };
}
