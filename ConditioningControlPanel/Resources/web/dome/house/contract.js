/* ============================================================================
 * dome/house/contract.js - the fixed contract of the house page (the doors).
 *
 * Owner 2026-12-10: the Hypnodrome and Deep Cut are one thing with modes. One
 * headset page (dome/house/) boots the room ONCE and swaps between the doors,
 * Drift (the dome on its own), a Session (one Deeper catalogue video, plain or
 * deeper) and Play (Deep Cut, easy / medium / hard) without a page load,
 * because a page load ends the immersive session. Approved mockup:
 * C:/wt-vr-kit/dome/mockup-doors/index.html.
 *
 * Two lanes build on this file and never import each other:
 *   HOUSE  dome/house/ page, the doors and niche row, the mode swap, the
 *          pausables of every mode, the moments
 *   HELP   dome/house/help/: the four pause cards, the Y options panel, the
 *          Y line on every panel
 * Pure: no three.js, no DOM; node tests import it bare. The director owns it;
 * a lane that needs a change asks in its log.
 *
 *   const house = createHouse({ storage });   // storage: localStorage-like or null
 *
 * Values (read anywhere; written only through the calls below):
 *   house.where       'doors' | 'drift' | 'session' | 'play'
 *   house.session     'plain' | 'deeper'      (the session picker's switch)
 *   house.difficulty  'easy' | 'medium' | 'hard'
 *   house.paused      true while any holder keeps the room paused
 *   house.options     true while the Y options panel is open
 *
 * Calls:
 *   go(where, opts)      HOUSE moves the player; emits 'go' { from, to, opts }.
 *                        opts carries { track, session, difficulty } as the
 *                        picker chose them. HELP calls go('doors') from the
 *                        options panel.
 *   pause(by) / resume(by)   by is a holder name ('card' | 'options' | 'niche'
 *                        | a lane's own). Counted per holder: the room runs
 *                        again only when no holder is left. Emits 'pause' /
 *                        'resume' { by } on the edges only, and calls every
 *                        pausable's pause() / resume() there.
 *                        The page lets the room come to rest gently (lane
 *                        SMOOTH, house/still.js, the numbers in PAUSE below):
 *                        on the pause edge the sound ducks and everything
 *                        that moves slows to a stop over PAUSE.slowS, and the
 *                        pausables' pause() run only once the room is still;
 *                        on the resume edge their resume() run at once and
 *                        the room speeds back up and the sound fades back in
 *                        over PAUSE.wakeS. house.paused itself flips at the
 *                        edge, so a card or the options take a press at once.
 *   addPausable(p)       p = { pause(), resume() }; every running thing of a
 *                        mode registers one (videos, tile clips, bubbles and the
 *                        air, the show clock, the cut clock and its audio, the
 *                        dome's sound layers). Returns an unsubscribe; a mode
 *                        unsubscribes all of its own when it is swapped out.
 *   moment(name)         a mode says a card moment has come (MOMENTS below).
 *                        Emits 'moment' { name }. HELP decides whether a card
 *                        shows (once per player, SEEN_KEY).
 *   seen(id) / markSeen(id) / unsee(id)   the cards already shown; kept in storage.
 *   setOptions(open)     HELP only. Emits 'options' { open }.
 *   exit()               HELP's exit row. Emits 'exit'; HOUSE ends the session
 *                        gently (the dome's own surface()).
 *
 * Events, house.on(name, fn) returns an unsubscribe:
 *   'go' 'pause' 'resume' 'moment' 'options' 'exit'
 * ==========================================================================*/

export const WHERE = Object.freeze(['doors', 'drift', 'session', 'play']);
export const SESSIONS = Object.freeze(['plain', 'deeper']);
export const DIFFICULTIES = Object.freeze(['easy', 'medium', 'hard']);
export const CARD_IDS = Object.freeze(['c1', 'c2', 'c3', 'c4']);
/**
 * Pass 22 (lane CARDS, owner 2026-12-13: "we add cards that explain what to do when they reach the powerup"): three
 * moment cards in Play, each once per player, beside the four (CARD_IDS stays four, so the four keep their count line).
 * The recap card ('recap', every control and power-up of Play) is never a moment and never marked seen: the options
 * menu's help row shows it in Play (helpCardFor).
 */
export const POWER_CARD_IDS = Object.freeze(['c5', 'c6', 'c7']);
export const RECAP_ID = 'recap';
/** Every card id that is kept as seen. */
export const SEEN_IDS = Object.freeze([...CARD_IDS, ...POWER_CARD_IDS]);

/** The moment each card waits for, and who says it (HOUSE emits all seven). */
export const MOMENTS = Object.freeze({
  c1: 'doors-filled',        // the doors screen, about 4 s after the dome has filled, first arrival ever
  c2: 'drift-20s',           // Drift, 20 s in, once a few bubbles are floating
  c3: 'show-first-cue',      // a deeper session, the first show cue (word, flash, spiral)
  c4: 'play-first-targets',  // Play, the first targets in the air
  c5: 'play-still-ready',    // pass 22: Play, the Stillness first ready (house/flow.js createMoments power)
  c6: 'play-first-rush',     // pass 22: Play, the first Rush, inside its first bar
  c7: 'play-laser-ready',    // pass 22: Play, the Laser first ready
});
export const CARD_FOR_MOMENT = Object.freeze(Object.fromEntries(Object.entries(MOMENTS).map(([id, m]) => [m, id])));

/** The options button: Y on the left controller, which the session reports as hand 'left', name 'b'. */
export const OPTIONS_BUTTON = Object.freeze({ hand: 'left', name: 'b' });

/**
 * Lane SMOOTH (owner 2026-12-10, the pause "feels like a jumpscare": "duck the audio and slow to stop the rest of the
 * things, instead of cutting the audio and freezing"). How the room comes to rest behind a card or the options menu
 * and how it comes back, read by house/still.js and the help lane's grey:
 *   slowS       seconds from full speed to still on the pause edge (the grey fades in over the same time)
 *   wakeS       seconds from still back to full speed on the resume edge (the grey fades out over the same time)
 *   quietAt     the room speed at which the sound has faded right out, a little before the room stops, so the media
 *               pause on silence
 *   videoFloor  the slowest a video picture plays before it holds still (browsers refuse much under half speed)
 *   duckTauS    the time constant of the sound's level as it follows the room speed (smooths the frame steps)
 */
export const PAUSE = Object.freeze({ slowS: 1.0, wakeS: 1.0, quietAt: 0.06, videoFloor: 0.5, duckTauS: 0.03 });

export const SEEN_KEY = 'dome.house.seen.v1';
export const NICHE_KEY_NOTE = 'the niche pick is the dome presets own stored choice; the doors row reads and writes it through dome/presets, never a second key';

/** Every word the player reads, approved by the owner in the mockup (frozen: never reworded without him). */
export const COPY = Object.freeze({
  yLine: 'options and exit',
  title: 'hypnodrome',
  doorsSub: 'look at a door, press the trigger',
  nicheRow: 'niche', nicheChange: 'change',
  nicheTitle: 'pick your niche', nicheSub: 'it sets the words, the pictures and the sound, in every mode',
  doors: Object.freeze({
    watch: Object.freeze({ name: 'Watch', line: 'sit back and watch: the dome on its own, or a video from the Deeper catalogue' }),
    play: Object.freeze({ name: 'Play', line: 'a Deeper catalogue video turned into a level: shoot what its music throws' }),
  }),
  watchTitle: 'watch', watchSub: 'the dome on its own, or a video on the big screen',
  watch: Object.freeze({
    drift: Object.freeze({ name: 'Drift', line: 'the dome on its own: pictures and clips melt around you, bubbles float, no main video' }),
    session: Object.freeze({ name: 'A session', line: 'one video from the Deeper catalogue on the big screen, with or without its show' }),
  }),
  back: 'back', backToDoors: 'back to the doors',
  sessionPicker: Object.freeze({ title: 'pick a video', sub: 'every video from the Deeper catalogue, any length', row: 'show',
    plain: 'just the video, with the dome around the video.',
    deeper: 'the room performs the Deeper catalogue track: its words, flashes and spirals.' }),
  playPicker: Object.freeze({ title: 'pick a level', sub: 'every level is a video from the Deeper catalogue', row: 'difficulty',
    hint: 'press the trigger on a video to start its level. the music of the video sets the beat.' }),
  paused: 'paused: video, walls, bubbles and sound',
  cardCount: '{n} of {total}',
  // lane ONBOARD (2026-12-10, the owner: "use color coded words and gliphs ... make this super easy to learn"): the card
  // words are rewritten, one action a line. A rule is [control, words]: {} stands for what the control is called on the
  // device the player holds (controls below), [word] is drawn in the control's colour, 'info' is a plain line.
  cardFoot: '{} to close this card and start {resume} again',
  // pass 22 (CARDS, director 2026-12-13): a card that opens mid-level (c5, c6, c7, the recap) resumes, never restarts
  cardFootOn: '{} to close this card and carry on with {resume}',
  gotIt: 'got it',
  cards: Object.freeze({
    c1: Object.freeze({ resume: 'the dome', title: 'before you pick', lede: null, rules: Object.freeze([
      ['aim', '{} a door'],
      ['trigger', '{} to open the door'],
      ['options', '{} for the options menu and the exit, in every mode']]) }),
    c2: Object.freeze({ resume: 'the dome', title: 'the dome', lede: null, rules: Object.freeze([
      ['look', '{} a picture to make the picture big'],
      ['trigger', '{} to keep the picture in front of you'],
      ['stickLR', '{} for the next picture'],
      ['stickUD', '{} to turn the whole dome']]) }),
    c3: Object.freeze({ resume: 'the video', title: 'that was the Deeper show', lede: 'a video from the Deeper catalogue, with its own show', rules: Object.freeze([
      ['info', 'the Deeper track of this video plays in the dome: its words, flashes and spirals'],
      ['look', 'no buttons to press, just [watch] the video'],
      ['info', 'pick plain in the video picker to watch the video without the show']]) }),
    // pass 32 (lane SHOW): the level carries on behind c4 (the video ran on across the card), so its foot says so
    c4: Object.freeze({ resume: 'the level', carryOn: true, title: 'shoot what the music throws', lede: 'every level is a video from the Deeper catalogue', rules: Object.freeze([
      ['aim', '{} a bubble, a word or a card flying in the air'],
      ['trigger', '{} to shoot the bubble, word or card'],
      ['info', 'a shot on the beat of the music scores a perfect'],
      ['info', 'a bubble shot up close gives a stronger effect than a bubble shot far away']]) }),
    // pass 22 (lane CARDS): the power-up cards and the recap. Every number here is pinned by a test against the cut
    // contract's constants (STILL, RUSH, MULT, LASER), so a later tuning never leaves a card lying.
    c5: Object.freeze({ resume: 'the level', carryOn: true, title: 'the Stillness is ready', lede: 'the ring at your left hand is full', rules: Object.freeze([
      ['gripL', '{} to stop the targets for 4 beats'],
      ['trigger', '{} to mark a stopped target, up to 8 targets'],
      ['info', 'the marked targets pop together when the 4 beats end, each target worth more than the target before'],
      ['info', 'the song and the video never stop']]) }),
    c6: Object.freeze({ resume: 'the level', carryOn: true, title: 'a Rush began', lede: '12 hits in a row start a Rush', rules: Object.freeze([
      ['info', 'a Rush lasts 8 bars and every hit scores x8'],
      ['trigger', 'every [hit] adds time to the Rush, a [shot] that hits nothing takes 1 bar away'],
      ['info', 'each Rush gives your shots one buff, named at your hand: chain, pierce or stream']]) }),
    c7: Object.freeze({ resume: 'the level', carryOn: true, title: 'the laser is ready', lede: 'the ring at your right hand is full', rules: Object.freeze([
      ['gripR', '{} to draw the laser for 4 bars'],
      ['swing', '[swing] the laser through a picture card to cut the card'],
      ['info', 'a bubble pops when the laser touches the bubble'],
      ['info', 'picture cards and words you shoot fill the ring at your right hand']]) }),
    recap: Object.freeze({ resume: 'the level', carryOn: true, title: 'play: controls and power-ups', lede: 'a level cannot be failed', rules: Object.freeze([
      ['aim', '{} a bubble, a word or a card'],
      ['trigger', '{} to shoot, on the beat for a perfect and a higher multiplier'],
      ['gripL', '{} when the left ring is full: the targets stop for 4 beats and the marked targets pop together'],
      ['gripR', '{} when the right ring is full: [swing] the laser to cut cards and pop bubbles'],
      ['info', '12 hits in a row start a Rush: 8 bars at x8 with chain, pierce or stream shots']]) }),
  }),
  // lane ONBOARD: what each control is called per device (help/device.js picks the column; {key} is the letter printed
  // on the button; a control the device does not have leaves its rule out), and the two lines of the options menu.
  controls: Object.freeze({
    look: Object.freeze({ any: '[look] at', desk: '[point] the mouse at' }),
    // gaze (lane HSUX): Apple Vision Pro, look at a thing and pinch (help/device.js)
    aim: Object.freeze({ any: '[point] the controller at', hands: '[point] your hand at', gaze: '[look] at', desk: '[point] the mouse at' }),
    trigger: Object.freeze({ any: 'press the [trigger]', hands: '[pinch] thumb and finger', gaze: '[pinch] thumb and finger', desk: '[click]' }),
    stickLR: Object.freeze({ stick: 'push the [stick] left or right', touchpad: 'press the [touchpad] left or right' }),
    stickUD: Object.freeze({ stick: 'push the [stick] up or down', touchpad: 'press the [touchpad] up or down' }),
    options: Object.freeze({ letter: 'press [{key}] on the left controller', button: 'press the [upper button] on the left controller',
      none: 'point at the [yellow options line] and press the trigger', hands: 'pinch the [yellow options line]',
      gaze: 'look at the [yellow options line] and pinch', desk: 'press the [Y] key' }),
    // pass 22 (lane CARDS): the two power-up grips. null: the device has no grip (hands, gaze), so a rule that names
    // the grip is left out (help/device.js phraseOf honours null)
    gripL: Object.freeze({ any: 'squeeze the [left grip]', desk: 'press [Space]', hands: null, gaze: null }),
    gripR: Object.freeze({ any: 'squeeze the [right grip]', desk: 'press [F]', hands: null, gaze: null }),
  }),
  optionsHow: Object.freeze(['trigger', 'point at a row, then {}']),
  optionsFoot: Object.freeze(['options', '{} again to close the options menu']),
  options: Object.freeze({ title: 'options', close: 'close the options menu', help: 'show the help card again',
    helpPlay: 'show the controls and power-ups',   // pass 22 (lane CARDS): the help row in Play, which shows the recap card
    doors: 'back to the doors', exit: 'exit the hypnodrome', foot: 'press Y again to close the options menu' }),
  // lane LISTEN (2026-12-10): a pick from the CCP app reaching the headset, and the PC's stop (words wait on the owner)
  remote: Object.freeze({
    sent: 'the CCP app sent: {what}',
    enter: 'Enter VR: {what}',
    drift: 'Drift', session: 'A session', play: 'Play',
    plain: 'just the video', deeper: 'with the Deeper show',
    video: 'catalogue video {id}',
    missing: 'this headset cannot find {title}, so the video picker is open instead',
    stop: Object.freeze({ title: 'the CCP app stopped the hypnodrome', lede: 'the video, the pictures on the walls and the sound stopped together',
      rules: Object.freeze([
        ['info', 'the panic key or the stop button in the CCP app on the PC stopped everything'],
        ['trigger', 'you are back at the doors: look at a door and {} to start again']]),   // ONBOARD: the trigger's glyph and words
      foot: '{} to close this card and go back to the doors' }),
  }),
});

/** Which card "show the help card again" replays where the player is. */
export function helpCardFor(where, session) {
  if (where === 'drift') return 'c2';
  if (where === 'session') return session === 'deeper' ? 'c3' : 'c1';
  if (where === 'play') return RECAP_ID;   // pass 22 (lane CARDS): every control and power-up of Play on one card
  return 'c1';
}

export function createHouse({ storage = null } = {}) {
  const fns = new Map();
  const on = (name, fn) => { if (!fns.has(name)) fns.set(name, new Set()); fns.get(name).add(fn); return () => fns.get(name).delete(fn); };
  const emit = (name, data) => { const s = fns.get(name); if (s) [...s].forEach((fn) => { try { fn(data); } catch (_) { /* a listener never breaks the house */ } }); };

  let seenSet = new Set();
  try { const raw = storage && storage.getItem(SEEN_KEY); if (raw) seenSet = new Set(JSON.parse(raw).filter((id) => SEEN_IDS.includes(id))); } catch (_) { seenSet = new Set(); }
  const saveSeen = () => { try { if (storage) storage.setItem(SEEN_KEY, JSON.stringify([...seenSet])); } catch (_) { /* storage may refuse */ } };

  const holders = new Map();
  const pausables = new Set();

  const house = {
    where: 'doors', session: 'deeper', difficulty: 'medium', paused: false, options: false,
    on, emit,
    go(where, opts = {}) {
      if (!WHERE.includes(where)) return false;
      if (opts.session && SESSIONS.includes(opts.session)) house.session = opts.session;
      if (opts.difficulty && DIFFICULTIES.includes(opts.difficulty)) house.difficulty = opts.difficulty;
      const from = house.where; house.where = where;
      emit('go', { from, to: where, opts: { ...opts } });
      return true;
    },
    pause(by = 'any') {
      holders.set(by, (holders.get(by) || 0) + 1);
      if (house.paused) return;
      house.paused = true;
      pausables.forEach((p) => { try { p.pause && p.pause(); } catch (_) { /* keep pausing the rest */ } });
      emit('pause', { by });
    },
    resume(by = 'any') {
      const n = holders.get(by) || 0;
      if (n <= 1) holders.delete(by); else holders.set(by, n - 1);
      if (!house.paused || holders.size) return;
      house.paused = false;
      pausables.forEach((p) => { try { p.resume && p.resume(); } catch (_) { /* keep resuming the rest */ } });
      emit('resume', { by });
    },
    addPausable(p) {
      pausables.add(p);
      if (house.paused) { try { p.pause && p.pause(); } catch (_) { /* fine */ } }
      return () => pausables.delete(p);
    },
    moment(name) { emit('moment', { name }); },
    seen: (id) => seenSet.has(id),
    markSeen(id) { if (SEEN_IDS.includes(id) &&!seenSet.has(id)) { seenSet.add(id); saveSeen(); } },
    unsee(id) { if (seenSet.delete(id)) saveSeen(); },
    setOptions(open) { open = !!open; if (open === house.options) return; house.options = open; emit('options', { open }); },
    exit() { emit('exit', {}); },
  };
  return house;
}
