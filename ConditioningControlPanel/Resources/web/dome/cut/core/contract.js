/* ============================================================================
 * dome/cut/core/contract.js - the one shared object of the cut game (working
 * title Deep Cut), the pop-and-slice game played seated inside the Hypnodrome.
 *
 * The game is built by three lanes that never import each other:
 *   dome/cut/play/    the bubbles, the cards, the hands, the score, the juice
 *   dome/cut/stream/  the HypnoTube video: the picker, the length, the
 *                     countdown, the video element and its sound
 *   dome/cut/sync/    the beat: the analysis, the level (spawn plan), the video
 *                     in the dome and every dome layer that moves to the sound
 * Everything they need to know about each other goes through this object, so
 * this file is the fixed contract. It stays free of three.js and of the DOM
 * (node tests import it bare). A lane that needs something this file lacks
 * asks the director in its progress log; it never adds a field on its own.
 *
 *   const cut = createCut();
 *
 * THE CLOCK. One clock for everything: cut.time(), seconds on the track (the
 * video's own media time, handed in by the stream lane with setClock). With no
 * track it runs free from 0 while the phase is 'play'. Every spawn, beat and
 * judgement is timed on it, never on performance.now().
 *
 * Values (read anywhere, written only through the setter named):
 *   cut.phase    'idle' | 'pick' | 'loading' | 'countdown' | 'play' | 'done'
 *                setPhase(p). The stream lane owns the flow once it has called
 *                claimFlow(); if no lane claims it, main.js starts 'play' at
 *                once (free play on the pulse grid, for the play lane alone).
 *   cut.track    null, or { id, title, pageUrl, duration, capS, video, audio }
 *                id the HypnoTube video id (string), duration in seconds, capS
 *                one of LENGTHS (null = the full video), video the playing
 *                HTMLVideoElement (same-origin or CORS-clean, so a texture and
 *                an analyser may read it), audio the AudioNode that carries its
 *                sound (already connected to cut.audio.music by the stream
 *                lane; the sync lane taps it). setTrack(t).
 *   cut.grid     the beat grid in force, never null: { bpm, offset, beats,
 *                beatsPerBar, sections, source }. beats is a sorted array of
 *                beat times in seconds, or null for an even grid (offset + n *
 *                60 / bpm). sections is [{ t, kind, energy }] (kind 'intro' |
 *                'build' | 'drop' | 'break' | 'outro' | string, energy 0..1),
 *                may be empty. source 'pulse' (the default 100 BPM stand-in) |
 *                'file' (a level file) | 'analysis' (made from the sound).
 *                setGrid(g) by the sync lane. beatAt(grid, t) reads it.
 *   cut.energy   { level, kick, bass, mid, high } each 0..1, the sound right
 *                now, written in place every frame by the sync lane (all 0
 *                without it). Read it in a frame; do not keep the numbers.
 *   cut.plan     null, or the level: a time-sorted array of bubbles
 *                  { at      when the bubble appears (s)
 *                    popAt   the beat it wants popping on (s); its fuse ends
 *                            PLAY.fuseGraceS after
 *                    az, el  where, in degrees about straight ahead (+az to the
 *                            right, +el up), inside PLAY.spawnAzDeg / spawnElDeg
 *                    cards   [{ cutAt, az, el }]  2 or 3 of them: the time each
 *                            card reaches the strike zone and where in it }
 *                setPlan(list) by the sync lane. With no plan the play lane
 *                makes its own from the grid (one bubble every 4 beats).
 *   cut.score    { score, combo, best, pops, cuts, misses }, written in place
 *                by the play lane, which emits 'score' after each change.
 *   cut.audio    the sound bus (core/audio.js), set once by main.js:
 *                { ctx, music, sfx, master, resume() }. music takes the
 *                track's sound, sfx the game's own (pops, cuts). null in node.
 *
 * ROUND 2 (owner, 2026-12-09 night). The rules changed and the game grew; all
 * of it is ADDED here, nothing above was renamed:
 *   - A bubble pops ITSELF at its popAt. Nobody pops it: 'pop' is emitted by
 *     the play lane on the clock, with by 'beat'. There is no fuse and no
 *     bubble miss any more.
 *   - Touch is a cut. A card (or a word) is cut the moment a blade touches it,
 *     at any time of its flight and at any blade speed. A cut that lands on a
 *     beat pays a bonus; nothing asks for it. A card's cutAt is only the time
 *     it ARRIVES at arm's length.
 *   - Zen. Nothing is punished: what passes uncut melts away, 'miss' means
 *     "it passed" and changes no score and no combo.
 *
 *   cut.energy   gains, written by the sync (music) lane like the rest:
 *                snare, hat      0..1, the backbeat and the fine top, each
 *                                peaking ON its hit when a level file knows it
 *                build           0..1, rising through a build toward a drop
 *                drop            1 on a drop, falling to 0 over a few bars
 *                beatPhase       0..1 between the last beat and the next
 *                barPhase        0..1 through the bar
 *                section         0..1, the energy of the section in force
 *   cut.level    null, or the loaded level file (`cut-level/2`), read only:
 *                the whole song known ahead (grid, sections, curves, onsets).
 *                An effect that wants to act BEFORE a hit reads it here.
 *                setLevel(l) by the sync lane.
 *   cut.words    null, or the word plan: a time-sorted array of
 *                  { id, text
 *                    showAt   when it appears flat on the video picture (s)
 *                    flyAt    when it lifts off toward the player, on a beat
 *                    cutAt    when it arrives at arm's length
 *                    az, el   where it arrives, as for a card
 *                    strong   true for a trigger or a word worth a big effect
 *                    src      'heard' (the video says it then) | 'placed'
 *                    card     null, or 'bubbleIndex.cardIndex' of the plan: the
 *                             word rides that picture card and never flies alone }
 *                setWords(list) by the words lane.
 *   cut.live     what is in the air this frame, written in place by the play
 *                lane, read by the words and effect lanes (never kept):
 *                blades  [{ on, hand, tip, base, prevTip, prevBase, speed }]
 *                        one per hand (and one for the flat page's pointer),
 *                        points in the field group, speed in m/s
 *                cards   { n, list: [{ id, pos, right, up, hw, hh, word }] }
 *                        the first n entries are the cards flying now
 *                The words lane tests its own words against blades and emits
 *                'wordcut'; the play lane books the score for it.
 *
 * ROUND 3 (owner, 2026-12-09 night, after playing wave 1 in the headset:
 * "the images are too small and too close to the pov, also they arent
 * sliceable when in flight"). Added, nothing renamed:
 *   - Far to near. A card leaves its bubble far out (PLAY.farDist) and
 *     flies at the player, growing all the way (PLAY.cardGrow of
 *     PLAY.cardHalfH), to the EDGE (PLAY.strikeDist, where cards stopped
 *     before). Its cutAt is the time it reaches the edge.
 *   - Sliceable the whole flight. From PLAY.spawnGraceS after it leaves the
 *     bubble until it reaches the edge, a blade's touch cuts it. A blade is a
 *     long beam of light from the hand (PLAY.bladeM), so a far card is cut as
 *     the beam sweeps over it. At the edge it can no longer be cut.
 *   - The edge. An uncut card lingers at the edge for PLAY.lingerS, then pops
 *     in the player's face, expanding and dissolving, and sets off one of the
 *     dome's own effects: the play lane emits 'payload' and plays it. Still
 *     no punishment: 'miss' is emitted as before and changes no score.
 *   cut.rush     { on, level, since } written in place by the hud lane: the
 *                streak mode. on while the player holds a streak, level 0..1
 *                how deep into it, since the clock time it began. Effects may
 *                read it (more speed, more light); it changes no rule.
 *   'payload'  { id, kind, point, t }   kind 'subliminal' | 'spiral' | 'image'
 *              | 'gif', dealt in rotation so the same one never comes twice
 *              running
 *   'rush'     { on, level }            the streak mode began, deepened or ended
 *
 * ROUND 4 (owner, 2026-12-09 night: "I dont like the saber slicing gameplay,
 * lets make it a shooter"; "you can shoot things at any time, tho in synch
 * with the beat gives a bonus and a perfect"). This replaces the blades:
 *   - A SHOOTER. A trigger press (a click on the flat page) fires one shot
 *     along that hand's aim. Whatever it hits is destroyed. ANYTHING CAN BE
 *     SHOT AT ANY MOMENT it is in the air: far, near or travelling, from the
 *     frame it appears to the frame it is gone. No grace, no window.
 *   - A shot that lands on a beat (cut.judge) is PERFECT: a bonus, and a
 *     small 'PERFECT' at the hit point that fades at once. Nothing demands
 *     it and nothing is punished.
 *   - Three things to shoot. BUBBLES, each of a kind that it shows and that
 *     plays when it is shot: 'subliminal', 'spiral' (the Descent's deep
 *     spiral), 'glitch' (the Descent's glitch bubble: a full-view gif or
 *     image) and 'flash' (it throws 3 picture cards at the player). WORDS,
 *     3D, coming out of the video. CARDS, big picture cards that appear far
 *     out and come at the player.
 *   - Everything appears a little BEFORE a bass beat (PLAY.leadS before a
 *     kick) and ripens exactly on it, so the natural shot lands on the beat.
 *   - What nobody shot just leaves: a bubble fades after PLAY.bubbleLifeBeats,
 *     a card reaches the edge and dissolves softly, a word melts.
 *   cut.plan     entries gain: type 'bubble' | 'card' (a card on its own, no
 *                bubble; absent means 'bubble'), kind (a bubble's kind, above),
 *                and popAt now means THE KICK THE TARGET RIPENS ON; at is
 *                popAt - PLAY.leadS. Only a 'flash' bubble has cards, and it
 *                throws them when it is shot.
 *   cut.live     aim    [{ on, hand, origin, dir }] one per hand and one for the
 *                       flat page's pointer: where each would shoot now
 *                words  { n, list: [{ id, pos, right, up, hw, hh }] } written by
 *                       the WORDS lane: the words in the air, so the play lane,
 *                       which resolves every shot, can hit them
 *                bubbles { n, list: [{ id, kind, pos, r }] } the bubbles in the air
 *                blades stay in the object and are never on.
 *   The play lane resolves every shot (the nearest thing on the aim wins,
 *   with a generous cone) and emits ALL of these; the words lane no longer
 *   emits 'wordcut', it breaks its word when it hears it:
 *   'shot'     { hand, origin, dir, t, hit }   hit null (a miss into the room,
 *              no penalty) or { type: 'bubble' | 'card' | 'word', id, point }
 *   'pop'      now { id, kind, t, err, onBeat, point, hand, by: 'shot' }: a
 *              bubble was shot
 *   'cut'      a card was shot (the fields as before; dir is the shot's)
 *   'wordcut'  a word was shot (the fields as before)
 *   'payload'  kinds are now 'subliminal' | 'spiral' | 'glitch'
 *
 * ROUND 5 (owner, 2026-12-09 late, after playing the shooter: "bubbles should
 * come toward us and be poppable throughout, the later we pop them, the less
 * time we got when things spown or the longer the effect and stronger lasts";
 * "we need to make the levels by hand ... have me actually play a level,
 * pressing the buttons when i think there should be a bubble or something to
 * pop, then we can map out the level and the words"):
 *   - BUBBLES COME AT THE PLAYER. A bubble still appears far out PLAY.leadS
 *     before its kick, and from that frame it travels toward the player,
 *     growing, to reach the edge (where cards stop) PLAY.approachBeats beats
 *     after its kick. It can be shot in every frame of that, the first and
 *     the last included.
 *   - POWER, 0..1: how far along its way a bubble was when it popped (0 as it
 *     appears, 1 at the edge). The later, the more it costs: an effect
 *     bubble's payload is stronger and lasts longer with power (never under
 *     PLAY.powerFloor of its full self), and a flash bubble throws its cards
 *     from where it is, so the nearer it is the less time they leave.
 *   - A bubble nobody shot no longer fades: at the edge it pops itself at
 *     power 1 (by 'edge', no score, no miss, nothing punished beyond the
 *     effect itself).
 *   'pop'      gains power, and by is 'shot' | 'edge'
 *   'payload'  gains power
 *   cut.plan   an entry may carry aim: { az, el } in degrees about straight
 *              ahead (a hand-made level says where a target appears); absent,
 *              the play lane picks the place as before
 *              pass 30: and fig, a whole number 1 to 255 shared by one figure's targets (sync/choreo.js), so its cards take one bow; absent or 0, as before
 *   - HAND-MADE LEVELS. cut.recording is true while the owner records a take
 *     (the video plays, the room reacts, and the play and words lanes deal
 *     NOTHING); the take lane emits
 *     'tap'    { t, hand, button, az, el }   one press of his, at the clock's time
 *     A level made from a take arrives through cut.setLevel like any other,
 *     with level.hand true; its plan entries are his taps. The take lane
 *     (take/level.js makes it, sync/hand.js loads it) adds two fields:
 *     level.handWords  the hand level's words, the only words the words lane
 *                places: a popAt-sorted array of { text, popAt (the time it
 *                should be shot, s), at (popAt - PLAY.leadS), src 'heard' |
 *                'placed', strong, heardAt (when the video says it, or null),
 *                aim? { az, el } (where he pointed, inside the seated window) }
 *     level.handInfo   { take (its number, or null), offsetS (the constant lag
 *                taken off his presses, s), counts (null, or { presses, bubble,
 *                card, word, merged, snapped, aimed, unmapped }) }
 *
 * ROUND 6 (owner, 2026-12-09 late: "we should change the hue of the dome when
 * the different segments start ... we might wanna shift the tone drastically
 * during those"; and of the seam motes: "too regular ... what i want is kind
 * of lightning of neon bright color ranging between two gradients - that
 * irregularly fracture, among the seams of the collage"):
 *   cut.tone   { index, a: { r, g, b }, b: { r, g, b }, k, since } written by the
 *              sync lane alone: the room's tone for the section the song is
 *              in. a and b are the two ends of its neon gradient (linear 0..1),
 *              k runs 0..1 as the room crosses over from the tone before (a
 *              fade over beats, never a cut; during it a and b already hold
 *              the blended colours, so a reader may ignore k), since is the
 *              clock's time it began. Every lane that lights the room (collage, steam, shafts,
 *              floor, seams, hud glow) takes its colour from here; the video
 *              and the picture cards keep their true colours.
 *   'tone'     { index, a, b, t }   a new tone began (with a section of the
 *              analysed song, or with a named region of a catalogue track)
 *
 * ROUND 7 (owner, 2026-12-09 night: "give me the option to actually record
 * over them with the tool we made earlier, so I can tell you where to put
 * bubbles and images"):
 *   cut.overdub  true while the owner records OVER a level that exists (set
 *                once by main.js from the knobs record=1 and over=1, before
 *                the lanes mount; cut.recording is true as well). The level's
 *                own targets are dealt and shown as in play, so he sees and
 *                hears what is already there, but nobody shoots: each target
 *                pops ITSELF on its popAt (a bubble softly at PLAY.powerFloor,
 *                a card and a word just break), nothing is scored, no streak,
 *                no 'miss'. His presses are taps as in any take ('tap').
 *
 * ROUND 9 (owner, 2026-12-10: a "theater mode", "this is a simple variation on
 * an existing system, so make it all togheter - 1 and 2 are subsets of 3, so we
 * start with the real deeper theater mode"; an unpopped bubble: "Go off softly"):
 *   cut.mode     'play' | 'watch' | 'bubbles' | 'deeper' (MODES). RUNTIME: the
 *                stream lane calls cut.setMode at pick time (a pill row in the
 *                picker), main.js only seeds it from the knob mode=. A lane
 *                reads cut.mode per run (at 'count' or 'play'), never once at
 *                mount, and hears 'mode'. cut.theater is true off 'play'.
 *   In every theater mode: nothing is scored, no streak, no rush, no 'miss',
 *   no aim lines, no score on the hud, no PERFECT text, no words to shoot and
 *   no picture cards to shoot. The room reacts to the sound as in play.
 *     'watch'    nothing is dealt at all.
 *     'bubbles'  bubbles of THEATER.kinds only (never flash), thinned to one
 *                every THEATER.everyBeats beats and THEATER.maxInAir in the air.
 *                A shot pops one at once (by 'shot'), and so does the head (or
 *                the flat page's pointer) resting on it for THEATER.gazeDwellS
 *                (by 'gaze'). The later it is popped the stronger, as in play.
 *                One nobody pops goes off by itself, softly, at
 *                THEATER.softPower (by 'edge'). Long covering effects are held
 *                under THEATER.bandCap.
 *     'deeper'   the room PERFORMS the catalogue track by itself, on the
 *                author's own times: no snap to the beat, no cap, no filler.
 *                The plan and the words of the shooter level are NOT dealt.
 *   cut.show     the performance, sorted by at, or null: entries
 *                { id, at, end, cue, k, ramp, text, pattern } with cue one of
 *                SHOW_CUES, at and end in media seconds (end >= at), k 0..1
 *                the authored strength, ramp seconds of fade in (0 = none),
 *                text the author's words (text, label, say) or null, pattern
 *                the toy pattern's name (haptic) or null. It comes from the
 *                level file's show list (level.show, written by the kit's
 *                track converter); the sync lane hands it in with cut.setShow
 *                when the mode is 'deeper', and null otherwise.
 *   cut.tick() steps it: 'cue' { id, cue, t, end, k, ramp, text, pattern } as
 *                the clock crosses an entry's at, 'cueend' { id, cue, t } as it
 *                crosses its end (an entry whose end is its at gets both in
 *                one tick). A seek, a jump, the start of play or a new list
 *                ends what is running ('cueend'), starts no moment it jumped
 *                over, and REJOINS a span it landed inside with SHOW.rejoinS
 *                or more left: that span's 'cue' is emitted again with its
 *                own t (in the past) and end. A lane that needs a lead
 *                (a card that must leave the video BEFORE its at) reads
 *                cut.show itself.
 *   Who performs what (lanes never import each other, each hears 'cue'):
 *     play   text shorter than SHOW.printS (the subliminal effect with the
 *            author's text), flash (one picture card out of the video that
 *            holds to its end and dissolves by itself), spiral (the near
 *            spiral for the band's length, capped), bubbles (plain bubbles
 *            that pop themselves softly for the span)
 *     words  text of SHOW.printS or longer, label and say: printed flat on
 *            the video for the span, never a target
 *     sync   drain and melt (the video's own picture softens, melt adds a
 *            slow warp), pink (the room takes the pink tone pair for the band)
 *     show   shake (the ROOM is pushed and one large seam strike fires; the
 *            view never moves)
 *     haze   pink (the steam swells), haptic (a pulse of light in the steam
 *            along the pattern; the page reaches no toy)
 *     hud    quiet: no score, no streak, no corner score; the waveform soft
 *   'pop'      by gains 'gaze'
 *   'mode'     { mode, theater }
 *   'show'     show | null
 *
 * ROUND 10 (owner, 2026-12-10, after playing the catalogue levels: "we should
 * have 3 levels of difficulty, this one is the first one (easy) adapt the levels
 * adding more effects and targets to pop on beat for the other 2 (more hectic
 * the more difficult it is)"; "shrink by about 10 the screen of the video";
 * "keep the bubbles and targets slightly closer to the center when they spown";
 * "add some effects on the spown, so they are noticeable"):
 *   cut.difficulty  'easy' | 'medium' | 'hard' (DIFFICULTIES). RUNTIME, as the
 *                mode is: the stream lane calls cut.setDifficulty at pick time
 *                (a pill row in the picker, shown in mode 'play' only), main.js
 *                seeds it from the knob diff=. A lane reads it per run and hears
 *                'difficulty'. It only matters in mode 'play'; a take is always
 *                recorded on 'easy'.
 *   'easy'       the level exactly as it is today: the same plan, entry for entry.
 *   'medium', 'hard'  the sync lane ADDS to the plan in force (an analysed level,
 *                a catalogue track level, the owner's hand level): more targets,
 *                each one ON A BEAT the analysis knows (a kick first, then a
 *                snare, then a beat of the grid), never off the beat, and more
 *                of them effect bubbles. Every entry of the easy plan is kept as
 *                it is. DIFFICULTY[d] gives the numbers: targets (the plan's
 *                size as a multiple of easy), effects (the share of the ADDED
 *                targets that are bubbles of the four kinds, the rest picture
 *                cards), perBar (the most targets whose popAt falls in one
 *                bar), inAir (the most the planner lets fly at once), approach
 *                (a multiple of PLAY.approachBeats the play lane flies a
 *                bubble in: under 1 is faster). The additions are the same on
 *                every run (seeded by the level's id and the difficulty) and
 *                are placed by the same spread as the rest.
 *   'spawn'      unchanged, and now every lane may dress it: the play lane owes
 *                a noticeable birth to each target (round 10), other lanes may
 *                answer it lightly.
 *   'difficulty' { difficulty }
 *
 * ROUND 11 (owner, 2026-12-10, after trying theater mode: "lets cut the bubble
 * mode, but lets add to the deeper those effects - anything unusable from the
 * deeper script that we might wanna sub for spiral/heads up image (glitch bubble
 * and spiral bubble's effs, jusst as deeper additions, since they werent really
 * used much and those two effs are cool)"):
 *   - The picker offers three modes: play, watch, deeper. 'bubbles' stays a
 *     value of MODES so nothing that names it breaks, but no pill offers it
 *     and a remembered 'bubbles' pick reads as 'watch'. Its code sleeps.
 *   - SHOW_CUES gains 'glitch': the HEADS UP PICTURE, the glitch bubble's own
 *     effect (a picture or a gif from the Scrolller pool laid over the view),
 *     for the entry's span, drawn under THEATER.bandCap * k so the video still
 *     shows through. The play lane performs it, as it performs 'spiral'.
 *   - SUBSTITUTIONS, made by the kit's track converter when it writes a show
 *     list, never at run time: a moment the dome cannot perform as authored (a
 *     toy pattern, a webcam rule, a speak prompt) may be written as a 'spiral'
 *     or a 'glitch' entry instead, the two taking turns, at the author's own
 *     time. They are spaced so the video is never buried: SUB.gapS apart from
 *     each other and from any authored covering effect, SUB.minS to SUB.maxS
 *     long, at most SUB.share of the video's length covered by them. A toy
 *     moment that is not picked stays a 'haptic' entry (the light in the
 *     steam), a webcam span keeps its 'label', a speak prompt its 'say'.
 *
 * ROUND 12 (owner, 2026-12-13: "Time slow (like instinct, a small time slow for a
 * few moments when we aim, I was imagining shooting multiple targets on air
 * while time slowed, then when the timeslow ends they all pop, like the classic
 * samurai stile time still"; "combos, multipliers ... an almost Zen shooter";
 * "a reward for a combo streak ... kinda like a berserker mode after X shot
 * chained togheter they gain some kind of buff that changes the gameplay a
 * bit"; and of all of it: "provided we dont fuck up the performances").
 * The rules live in core/flow.js (pure, the director's) and the contract runs
 * them from its own events, so NO lane calls a rule: the play lane goes on
 * emitting 'shot', 'pop', 'cut' and 'wordcut' and the numbers below follow.
 * Nothing here runs in a theater mode, in a take, or with the knob flow=off
 * (cut.flowOn false): then the three objects stay at rest and no event comes.
 *
 *   cut.mult     { step, x, k } the multiplier (the owner calls it Depth; the
 *                dome already has dome.depth). step 1..MULT.top, climbed by
 *                MULT.perStep hits on the beat (a hit off it adds MULT.offBeat
 *                of one), lowered ONE step by a trigger press that hits
 *                nothing or by a bubble that goes off at the edge, never under
 *                1 and never to zero. x is the multiplier in force: the step,
 *                or MULT.top while a Rush runs. k 0..1 is the way to the next
 *                step. THE PLAY LANE multiplies every hit's points by cut.mult.x
 *                as it books them (read before it emits the hit).
 *   cut.still    { ready, charge, on, catching, since, until, left, marks, lag,
 *                rate } the Stillness. charge 0..1 fills with hits
 *                (STILL.chargeHits on the beat); ready when full. The play lane
 *                calls cut.stillStart(hand) on a grip squeeze (the flat page:
 *                the right mouse button or Space); it answers false unless
 *                ready. THE HOLD then runs until 'until', a beat STILL.beats
 *                beats after the first beat that follows the squeeze. In it:
 *                - THE SONG AND THE VIDEO NEVER SLOW. cut.time() is untouched
 *                  and every beat and judgement stays on it.
 *                - THE FIELD SLOWS: cut.fieldTime() falls behind cut.time()
 *                  (STILL.rate of real speed, eased in over STILL.easeS) and
 *                  after the hold catches up again over STILL.catchBeats beats
 *                  (catching true), ending exactly equal. Everything that
 *                  FLIES is timed on cut.fieldTime(): the deal cursor, a
 *                  bubble's approach, a card's and a word's flight, a shot's
 *                  travel and its trail. It never runs backwards.
 *                  cut.still.rate is its speed now (1 at rest, STILL.rate in
 *                  the hold, over 1 while catching up); the room's own layers
 *                  scale their dt by it, capped at STILL.roomMax (main.js
 *                  already does so for the shell and the dealer).
 *                - A SHOT MARKS. A shot that reaches a target does not destroy
 *                  it: the play lane calls cut.mark({ type, id, hand, point })
 *                  (true when taken: STILL.maxMarks at most, one per target),
 *                  emits 'shot' as always and nothing else. A marked target
 *                  (cut.marked(type, id)) is HELD by its lane: it never leaves,
 *                  never reaches the edge and cannot be marked or shot again
 *                  until its 'markpop'. A press that hits nothing costs
 *                  nothing in a hold.
 *                - THE RELEASE. At 'until' the contract emits 'release', then
 *                  one 'markpop' per mark as the clock crosses its time, in
 *                  the order they were shot, within RELEASE.spanS of the hold's
 *                  end (pass 24: the shots streak in; the field stands still
 *                  until the last pop, then catches up). On each, the play lane destroys that target as a
 *                  shot would, books its points times cut.mult.x times the
 *                  event's mul, and emits the usual 'pop', 'cut' or 'wordcut'
 *                  with by 'still' and onBeat true (the words lane breaks its
 *                  word when it hears it, as today). Of the marked effect
 *                  bubbles only the LAST one plays its payload; the others pop
 *                  without one. A flash bubble throws its cards as always.
 *                  A bubble the catch-up carries to the edge goes off softly
 *                  (PLAY.powerFloor) and lowers nothing.
 *                left is the beats of hold remaining (STILL.beats down to 0),
 *                marks the count, lag seconds the field is behind.
 *   cut.buff     { on, kind, since, until, left, count } the Rush's rule (the
 *                room's look stays cut.rush, the hud's). count is the hits in
 *                a row; at RUSH.hits a Rush begins and lasts RUSH.bars bars.
 *                Every hit adds RUSH.hitBeats (never past RUSH.bars from now),
 *                a press that hits nothing takes RUSH.missBars away, and it
 *                ends by itself when its time is out; nothing cuts it short.
 *                kind is the buff this Rush deals, in turn (RUSH.buffs; the
 *                knob buff= pins one). left 0..1 is the share of its time left.
 *                While it runs cut.mult.x is MULT.top and the step is held.
 *                THE PLAY LANE gives the shots their buff:
 *                  'chain'   a pop arcs to the nearest target within
 *                            CHAIN.reachM and destroys it too after CHAIN.hopS,
 *                            CHAIN.hops jumps at most ('chain' event, then the
 *                            usual hit event with by 'chain')
 *                  'pierce'  the shot destroys every target along its line
 *                            (a cone PIERCE.coneK wider), PIERCE.max at most,
 *                            nearest first (the usual hit events, by 'pierce')
 *                  'stream'  while the trigger is held a shot fires by itself
 *                            on every STREAM.stepBeats of the grid; those
 *                            shots carry auto true and a miss of theirs costs
 *                            nothing
 *   'mult'     { step, x, dir }   dir 'up' | 'down' | 'rush' | 'reset'; on a
 *              change of step or of x only (read k from cut.mult in a frame)
 *   'charge'   { ready, t }
 *   'still'    { on: true, t, since, until, hand, beats } the hold began;
 *              { on: false, t, cancelled? } the field has caught up and all is
 *              as before (cancelled: a seek or the run's end cut it short, the
 *              marks are dropped without a pop)
 *   'mark'     { i, n, type, id, hand, point, t }
 *   'release'  { t, n, last, catchEnd, marks: [{ type, id, at }] }
 *   'markpop'  { i, n, type, id, hand, point, t, last, mul, end? }   (pass 32: end true when the level's end pops it, pay it at once)
 *   'buff'     { on, kind, t, until }
 *   'chain'    { from, to, type, id, hop, t }   (play lane) an arc from point to point
 *   'phrase'   { t, point, points }   a bubble, a card and a word were hit in a
 *              row (PHRASE.gapS apart at least): the play lane books points,
 *              the room answers with ONE small effect
 *   'shot'     gains auto (a Stream shot) and still (fired in a hold)
 *   'pop', 'cut', 'wordcut'   by gains 'still' | 'chain' | 'pierce'
 *   cut.audio  gains setMuffle(k, rampS): the song under a low pass, k 0..1
 *              (0 clear, 1 down to STILL.muffleHz); the sync lane calls it on
 *              'still' and 'release'. Nobody has heard it.
 *   Dev knobs (main.js): flow=off, buff=chain|pierce|stream (pin),
 *   flowdev=charge,step5,chain (any of: the charge always ready, the step
 *   held at 5, a Rush of that buff always running), for stills and probes.
 *
 * ROUND 13, lane CARDS's part (pass 22, owner 2026-12-13: "we add cards that
 * explain what to do when they reach the powerup"). The house shows a pause
 * card the first time the Stillness is ready (c5), the first Rush (c6) and the
 * Laser ready (c7), once per player; the play lane's prompts at the hand step
 * back once a card has taught the rule.
 *   cut.taught   { still, rush, laser } true once the player has seen that
 *                power-up's card (the house's seen list). Never written by a
 *                lane; read by the play lane's prompts (play/teach.js). The
 *                cut page (main.js) has no cards and leaves all three false.
 *   cut.setTaught(o)   the house (house/cutMode.js), each frame of a level:
 *                any of still, rush, laser in o is copied in as a boolean;
 *                the others are left as they are. No event.
 *
 * ROUND 13, lane BLADE (pass 22, owner 2026-12-13: "we could actually spown a
 * laser that we can swing around, cutting images like in fruit ninja , and
 * popping bubbles on touch - lets make it with flair and cool special fx since
 * its a power up"). LEFT grip = the Stillness, RIGHT grip = the Laser; the
 * flat page: Space and F. Like round 12, nothing here runs with flow=off, in a
 * theater mode or in a take.
 *   cut.laser    { ready, charge, on, since, until, left } the Laser. charge
 *                0..1 fills by 1/LASER.chargeCuts for every picture card ('cut')
 *                and word ('wordcut') the player destroys that the laser did
 *                not (on or off the beat; never while the laser runs or is
 *                ready). The Stillness's charge is apart: the two rings share
 *                nothing. The play lane calls cut.laserStart(hand) on a right
 *                grip squeeze; it answers false unless ready. The laser then
 *                runs until 'until', a beat LASER.bars bars after the squeeze;
 *                left is the beats remaining. While it runs:
 *                - a press that hits nothing and a bubble at the edge cost
 *                  nothing;
 *                - the play lane's beam cuts what it touches and emits the
 *                  usual 'pop', 'cut', 'wordcut' with by 'laser' ('cut' also
 *                  carries line { a, b }, the stroke's ends on the card's face
 *                  in the field); its points are the usual ones times
 *                  cut.mult.x times sweepMul(i), i the cut's place in its swing
 *                  (cuts at most LASER.sweepBeats apart are one swing);
 *                - a laser cut climbs the multiplier, adds nothing to either
 *                  ring and counts toward no Rush;
 *                - in a Stillness a laser touch marks (cut.mark) and the mark
 *                  pops at the release by 'laser'; the laser's clock runs on.
 *                A seek or the run's end cuts it short ('laser' cancelled).
 *   'lasercharge' { ready, t }
 *   'laser'    { on, t, since, until, hand, cancelled }
 *   'pop', 'cut', 'wordcut'   by gains 'laser'; 'cut' gains line
 *   LASER      { chargeCuts 10, bars 4, sweepBeats 0.5, sweepStep 0.5, sweepMax 8 }
 *   flowdev    gains laser (the ring always full) and laseron (the laser
 *              always running), for stills and probes.
 * ROUND 13, lane SCORE's part (owner, 2026-12-13: "make clear, on the hud and
 * visually, that we are on a streak, or we lost a streak, or we are using a
 * power up ... scorepoints that go up and change effects, kinda like the
 * balatro scoreboard in view on top of the video"). Run by core/flow.js from
 * the same events as round 12, never in a theater mode, a take or flow=off.
 *   cut.streak   { n } the hits in a row: +1 on every hit whatever its by
 *                (a shot, a mark's pop, a chain, a pierce, the laser). PASS 27
 *                (owner: "we lose the streak when we get hit, not when we miss
 *                a shot"): back to 0 when the player is HIT, a bubble that goes
 *                off by itself at the edge ('pop' by 'edge') or a card that
 *                arrives uncut ('miss' kind 'card'), outside a hold and its
 *                catch-up; a press that hits nothing leaves it alone. The count
 *                toward a Rush (cut.buff.count) follows the same rule. 0 on a
 *                fresh run (no event then)
 *   'struck'     { by: 'bubble' | 'card', point }  pass 29: a target reached
 *                the player unshot (never in a hold or its catch-up); the
 *                play lane shakes the field and plays the thud on it
 *   'streak'     { n, dir: 'up' | 'lost', was, by }  on every hit (up) and
 *                when a streak of one or more is lost (by 'bubble' | 'card')
 *   Knobs (read from the lane's params, else the page address): board=on|off
 *   (default on; off restores the HUD of pass 21 exactly), boarddev=x5,lost,
 *   rush (the board held at that multiplier, a lost streak of 14 shown every
 *   few seconds, the Rush's look) for stills and probes.
 *
 * Events, cut.on(name, fn) returns an unsubscribe; a listener that throws is
 * caught and reported once:
 *   'phase'  phase
 *   'track'  track | null
 *   'grid'   grid
 *   'plan'   plan | null
 *   'beat'   { n, t, downbeat, bar }   emitted by cut.tick() as the clock
 *            crosses each beat of the grid (never by a lane); nothing is
 *            emitted across a seek or a jump of more than MAX_CATCHUP beats
 *   'spawn'  { id, at, popAt, point }                  a bubble appeared
 *   'pop'    { id, t, err, onBeat, point, hand, by }   the player popped it;
 *            err is seconds from the nearest beat (signed), onBeat is
 *            |err| <= ONBEAT_S, by 'ray' | 'touch' | 'mouse'
 *   'cut'    { id, bubble, t, err, onBeat, point, dir, speed, hand }  a card
 *            was cut: dir the blade's unit direction, speed in m/s
 *   'miss'   { id, kind, point }   kind 'bubble' (fuse ran out) | 'card' (it
 *            passed the player uncut)
 *   'score'  cut.score
 * Round 2 events:
 *   'level'    level | null
 *   'words'    words | null
 *   'onset'    { band, t, strength }   band 'kick' | 'snare' | 'hat', emitted by
 *              the sync lane as the clock crosses each hit the level knows
 *   'section'  { index, kind, energy, t }   a new section of the song began
 *   'drop'     { t, strength }              the song dropped
 *   'wordshow' { id, text }                 a word appeared on the video
 *   'wordfly'  { id, text, point }          it lifted off
 *   'wordcut'  { id, text, t, err, onBeat, point, dir, speed, hand, strong }
 *   'wordpass' { id, text, point }          it passed uncut and melted
 *   'cut' also carries word (the text a card carried, or null), and
 *   cut.score also counts words.
 * Every point and dir is { x, y, z } in metres in the FIELD group that main.js
 * hands each lane: it hangs in the session's rig (the body, which never turns
 * or tilts), origin at the seated eye, -Z straight ahead, +Y up.
 * ==========================================================================*/

import { createFlow } from './flow.js';
export { MULT, STILL, RUSH, CHAIN, PIERCE, STREAM, PHRASE, LASER, sweepMul, holdLag, releaseTimes, RELEASE, flightShare, mostInWindow } from './flow.js';   // pass 24 (STILL): the release

export const ONBEAT_S = 0.09;         // a pop or cut this near a beat is on it
export const TAUGHT_KEYS = Object.freeze(['still', 'rush', 'laser']);   // round 13 (CARDS): cut.taught's fields
export const PULSE_BPM = 100;         // the stand-in grid with no track
export const MAX_CATCHUP = 4;         // beats emitted in one tick at most; more means a seek
export const PHASES = Object.freeze(['idle', 'pick', 'loading', 'countdown', 'play', 'done']);
export const LENGTHS = Object.freeze([300, 600, 1200, null]);   // 5, 10, 20 minutes, the full video
export const COUNTDOWN_S = 3;

// The seated play window (owner: "a limited space where the bubbles spawn, our pov basically, accounting for
// small turning of the head"). Degrees about straight ahead from the seated eye, metres from it.
export const PLAY = Object.freeze({
  spawnAzDeg: 42,              // bubbles appear within this much left or right
  spawnElDeg: [-8, 28],        // and between these elevations
  bubbleDist: [3.2, 4.2],      // how far out a bubble hangs (rounds 1 and 2; round 3 uses farDist)
  strikeAzDeg: 32,             // the strike zone, where cards are cut
  strikeElDeg: [-22, 18],
  strikeDist: [0.5, 0.85],     // arm's length, seated
  cardsPerBubble: [2, 3],
  cardFlightS: 1.2,            // the least time a card flies from its bubble to the strike zone (round 3 uses flightS)
  fuseGraceS: 0.35,            // a bubble still pops this long after its popAt
  passS: 0.25,                 // a card this long past its cutAt has passed (a miss)
  // round 3: far to near, sliceable the whole flight, the edge
  farDist: [3.8, 4.6],         // how far out a bubble hangs now: a little farther, still in front of the video at 5 m
  flightS: 1.8,                // the least time a card flies from its bubble to the edge (longer: it is cut on the way)
  cardHalfH: 0.21,             // a card's half height at the edge, metres (its half width is three quarters of it)
  cardGrow: [0.5, 1],          // its size as it leaves the bubble and as it reaches the edge, as a share of that
  spawnGraceS: 0.2,            // a card cannot be cut for this long after it leaves its bubble
  lingerS: 0.6,                // an uncut card waits this long at the edge, then pops and sets off a payload
  bladeM: 6,                   // the length of a hand's beam of light
  // round 4: the shooter
  leadS: 0.42,                 // a target appears this long before the kick it ripens on
  bubbleLifeBeats: 8,          // an unshot bubble fades after this many beats
  aimConeDeg: 2.5,             // a shot this near a target's edge still hits it (wider for the far ones is the lane's call)
  flashCards: 3,               // the cards a flash bubble throws when it is shot
  // round 5: bubbles come at the player, and the later one pops the more it costs
  approachBeats: 15,           // a bubble reaches the edge this many beats after its kick, and pops itself there (pass 25: 8 to 11, about 30 % slower; pass 27: 11 to 15, about 40 % longer in the air)
  powerFloor: 0.25,            // the mildest a payload gets (a bubble shot the frame it appears), as a share of full
});

const clamp = (v, a, b) => (v < a ? a : v > b ? b : v);

/** An even grid, the stand-in when nothing has analysed a track. */
export function makeGrid({ bpm = PULSE_BPM, offset = 0, beats = null, beatsPerBar = 4, sections = [], source = 'pulse' } = {}) {
  return { bpm, offset, beats: Array.isArray(beats) && beats.length ? beats.slice().sort((a, b) => a - b) : null, beatsPerBar, sections, source };
}

/** How many beats of the grid lie at or before t (so the next beat is that index). */
export function beatCount(grid, t) {
  if (!grid) return 0;
  if (!grid.beats) {
    const step = 60 / (grid.bpm || PULSE_BPM);
    return t < grid.offset ? 0 : Math.floor((t - grid.offset) / step + 1e-9) + 1;
  }
  let lo = 0, hi = grid.beats.length;
  while (lo < hi) { const mid = (lo + hi) >> 1; if (grid.beats[mid] <= t) lo = mid + 1; else hi = mid; }
  return lo;
}

/** The time of beat n (0-based), or null past the end of a listed grid. */
export function beatTime(grid, n) {
  if (!grid || n < 0) return null;
  if (!grid.beats) return grid.offset + n * (60 / (grid.bpm || PULSE_BPM));
  return n < grid.beats.length ? grid.beats[n] : null;
}

/**
 * Where t sits in the grid: { n, prev, next, phase, err, nearest }. n is the index of the beat at or before t
 * (-1 before the first), phase 0..1 between prev and next, err the signed seconds from the nearest beat
 * (negative = early), nearest that beat's index.
 */
export function beatAt(grid, t) {
  const c = beatCount(grid, t);
  const prev = c > 0 ? beatTime(grid, c - 1) : null;
  const next = beatTime(grid, c);
  const step = 60 / ((grid && grid.bpm) || PULSE_BPM);
  const a = prev == null ? (next == null ? t : next - step) : prev;
  const b = next == null ? a + step : next;
  const phase = clamp((t - a) / Math.max(1e-6, b - a), 0, 1);
  const toPrev = prev == null ? Infinity : t - prev, toNext = next == null ? Infinity : next - t;
  const usePrev = toPrev <= toNext;
  return { n: c - 1, prev, next, phase, err: usePrev ? toPrev : -toNext, nearest: usePrev ? c - 1 : c };
}

export const LIVE_CARDS = 28;         // the most cards in the air (the play lane's deck)
export const BLADES = 3;              // left hand, right hand, the flat page's pointer

const P = () => ({ x: 0, y: 0, z: 0 });
function makeBlades() {
  const hands = ['left', 'right', 'mouse'];
  return hands.map((hand) => ({ on: false, hand, tip: P(), base: P(), prevTip: P(), prevBase: P(), speed: 0 }));
}
export const LIVE_WORDS = 8;
export const LIVE_BUBBLES = 12;
function makeAim() { return ['left', 'right', 'mouse'].map((hand) => ({ on: false, hand, origin: P(), dir: { x: 0, y: 0, z: -1 } })); }
function makeLiveWords() { const l = []; for (let i = 0; i < LIVE_WORDS; i++) l.push({ id: '', pos: P(), right: P(), up: P(), hw: 0, hh: 0 }); return l; }
function makeLiveBubbles() { const l = []; for (let i = 0; i < LIVE_BUBBLES; i++) l.push({ id: '', kind: '', pos: P(), r: 0 }); return l; }
function makeLiveCards() {
  const list = [];
  for (let i = 0; i < LIVE_CARDS; i++) list.push({ id: '', pos: P(), right: P(), up: P(), hw: 0, hh: 0, word: null });
  return list;
}

/** Round 10: the three difficulties of mode 'play'. 'easy' is every level as it was made. */
export const DIFFICULTIES = Object.freeze(['easy', 'medium', 'hard']);
export const DIFFICULTY = Object.freeze({
  easy: Object.freeze({ targets: 2.1, cards: 0.72, perBar: 6, inAir: 17, approach: 1 }),
  medium: Object.freeze({ targets: 3.4, cards: 0.68, perBar: 8, inAir: 18, approach: 0.85 }),   // pass 25: guesses, to tune on the owner's hands
  hard: Object.freeze({ targets: 5.3, cards: 0.66, perBar: 10, inAir: 20, approach: 0.7 }),   // pass 27 (FLIGHT): inAir 12, 13, 15 to 17, 18, 20 (the flights about 40 % longer; hard 20 is what 22 picture layers and 20 cards hold)
});

/** Round 9: the modes. 'play' is the game; the other three are theater. */
export const MODES = Object.freeze(['play', 'watch', 'bubbles', 'deeper']);
/** Round 9: what a performance entry can be (level.show, cut.show, the 'cue' event). */
export const SHOW_CUES = Object.freeze(['text', 'flash', 'spiral', 'glitch', 'drain', 'melt', 'shake', 'pink', 'haptic', 'bubbles', 'label', 'say']);
/** Round 11: how the track converter spaces the spiral and heads up picture it writes in place of what the dome cannot perform. */
export const SUB = Object.freeze({
  gapS: 6,                     // at least this long between two substitutions, and between one and an authored covering effect (guesses, to tune on the owner's head)
  minS: 1.5,                   // a substitution lasts at least this long
  maxS: 4,                     // and at most this long
  share: 0.2,                  // the most of the video's length the substitutions may cover together
});
export const SHOW = Object.freeze({
  printS: 1,                   // a text held this long or longer is printed on the video (words); a shorter one is the subliminal effect (play)
  rejoinS: 0.5,                // a span the clock lands inside is rejoined when it has this much left
});
export const THEATER = Object.freeze({
  kinds: Object.freeze(['glitch', 'subliminal', 'spiral']),   // the bubbles of 'bubbles' mode, never flash
  everyBeats: 16,              // one bubble about this often (half that in a drop), a guess to tune on the owner's head
  maxInAir: 2,
  softPower: 0.25,             // an unpopped bubble goes off by itself this softly (owner: "Go off softly"); equals PLAY.powerFloor
  gazeDwellS: 0.8,             // the head (or the pointer) resting on a bubble this long pops it
  gazeArmDeg: 3,               // a dwell arms only when the head moved onto the bubble by this much in the half second before
  restConeDeg: 12,             // no theater bubble's path crosses this cone around where the head has been resting
  bandCap: 0.45,               // the most a long covering effect (a spiral band, a wash) may take of the view, so the video survives it
});

/** A clean performance list from a level file's show: sorted by at, bad rows dropped, fields in range. */
export function makeShow(list) {
  if (!Array.isArray(list)) return null;
  const out = [];
  for (let i = 0; i < list.length; i++) {
    const e = list[i];
    if (!e || typeof e !== 'object' || !SHOW_CUES.includes(e.cue)) continue;
    const at = Number(e.at);
    if (!Number.isFinite(at) || at < 0) continue;
    const end = Number.isFinite(Number(e.end)) ? Math.max(at, Number(e.end)) : at;
    const k = Number.isFinite(Number(e.k)) ? Math.min(1, Math.max(0, Number(e.k))) : 1;
    const ramp = Number.isFinite(Number(e.ramp)) ? Math.max(0, Number(e.ramp)) : 0;
    out.push({
      id: e.id != null ? String(e.id) : 's' + i, at, end, cue: e.cue, k, ramp,
      text: typeof e.text === 'string' && e.text.trim() ? e.text.trim() : null,
      pattern: typeof e.pattern === 'string' && e.pattern ? e.pattern : null,
    });
  }
  out.sort((a, b) => a.at - b.at);
  return out.length ? out : null;
}

export function createCut() {
  const listeners = new Map();
  const reported = new Set();
  let clockFn = null;
  let free = 0;
  let lastCount = beatCount(makeGrid(), 0);   // the beat at 0 is the start itself and is never emitted
  let lastTime = 0;
  let flowClaimed = false;
  let showAt = 0;                 // round 9: the next entry of cut.show to start
  const showOn = [];              // round 9: the entries running now

  const cut = {
    phase: 'idle',
    track: null,
    grid: makeGrid(),
    energy: { level: 0, kick: 0, bass: 0, mid: 0, high: 0, snare: 0, hat: 0, build: 0, drop: 0, beatPhase: 0, barPhase: 0, section: 0 },
    plan: null,
    level: null,
    words: null,
    live: { blades: makeBlades(), cards: { n: 0, list: makeLiveCards() }, aim: makeAim(), words: { n: 0, list: makeLiveWords() }, bubbles: { n: 0, list: makeLiveBubbles() } },
    score: { score: 0, combo: 0, best: 0, pops: 0, cuts: 0, misses: 0, words: 0 },
    rush: { on: false, level: 0, since: 0 },
    mult: { step: 1, x: 1, k: 0 },   // round 12: the multiplier (core/flow.js writes it)
    still: { ready: false, charge: 0, on: false, catching: false, since: 0, until: 0, left: 0, marks: 0, lag: 0, rate: 1 },   // round 12: the Stillness
    buff: { on: false, kind: null, since: 0, until: 0, left: 0, count: 0 },   // round 12: the Rush's rule
    laser: { ready: false, charge: 0, on: false, since: 0, until: 0, left: 0 },   // round 13: the Laser (lane BLADE)
    streak: { n: 0 },            // round 13 (lane SCORE): the hits in a row (core/flow.js writes it)
    flowOn: true,                // round 12: false with the knob flow=off; then mult, still and buff stay at rest
    taught: { still: false, rush: false, laser: false },   // round 13 (CARDS): the power-up cards the player has seen
    recording: false,            // round 5: true while the owner records a take (set once by main.js, before the lanes mount)
    overdub: false,              // round 7: recording over a level that exists; its targets are dealt and pop themselves
    mode: 'play',                // round 9: 'play' | 'watch' | 'bubbles' | 'deeper', set at runtime with setMode
    difficulty: 'easy',          // round 10: 'easy' | 'medium' | 'hard', set at runtime with setDifficulty
    theater: false,              // round 9: true off 'play'
    show: null,                  // round 9: the performance of 'deeper', sorted by at, or null
    tone: { index: -1, a: { r: 1, g: 0.41, b: 0.71 }, b: { r: 0.62, g: 0.36, b: 1 }, k: 1, since: 0 },   // round 6: the room's tone; the stand-in is the pink the room has today
    audio: null,

    on(name, fn) {
      if (!listeners.has(name)) listeners.set(name, new Set());
      listeners.get(name).add(fn);
      return () => { const set = listeners.get(name); if (set) set.delete(fn); };
    },
    emit(name, data, ...rest) {
      const set = listeners.get(name);
      if (!set) return 0;
      let told = 0;
      for (const fn of [...set]) {
        try { fn(data, ...rest); told++; } catch (err) {
          const key = name + ':' + (err && err.message);
          if (!reported.has(key)) { reported.add(key); if (typeof console !== 'undefined') console.error('[cut] listener for ' + name + ' threw', err); }
        }
      }
      return told;
    },

    /** Seconds on the track clock (the video's media time), or the free clock with no track. */
    time() {
      if (clockFn) { const v = Number(clockFn()); if (Number.isFinite(v)) return v; }
      return free;
    },
    /** The stream lane hands in the track's clock (a function returning seconds); null goes back to the free clock. */
    setClock(fn) { clockFn = typeof fn === 'function' ? fn : null; cut.resync(); },
    /** Forget where the beat cursor was (after a seek, a new grid or a new clock): the next tick emits nothing. */
    resync() { lastTime = cut.time(); lastCount = beatCount(cut.grid, lastTime); },

    /** Called once a frame by main.js with dt in seconds: runs the free clock and emits the beats crossed. */
    tick(dt) {
      if (!clockFn && cut.phase === 'play' && dt > 0) free += dt;
      const t = cut.time();
      const c = beatCount(cut.grid, t);
      if (t < lastTime - 0.05 || c - lastCount > MAX_CATCHUP) { lastTime = t; lastCount = c; flow.jump(t); cut.reshow(); return; }
      const per = cut.grid.beatsPerBar || 4;
      for (let n = lastCount; n < c; n++) {
        cut.emit('beat', { n, t: beatTime(cut.grid, n), downbeat: n % per === 0, bar: Math.floor(n / per) });
      }
      lastTime = t; lastCount = c;
      if (cut.show && cut.phase === 'play') {
        while (showAt < cut.show.length && cut.show[showAt].at <= t) {
          const e = cut.show[showAt++];
          showOn.push(e);
          cut.emit('cue', { id: e.id, cue: e.cue, t: e.at, end: e.end, k: e.k, ramp: e.ramp, text: e.text, pattern: e.pattern });
        }
        for (let i = showOn.length - 1; i >= 0; i--) {
          if (showOn[i].end <= t) { const e = showOn[i]; showOn.splice(i, 1); cut.emit('cueend', { id: e.id, cue: e.cue, t: e.end }); }
        }
      }
      flow.tick(t);
    },
    /** Round 12: the clock everything that FLIES runs on. Equal to time() but in a Stillness and its catch-up. */
    fieldTime() { return flow.fieldTime(cut.time()); },
    /** Round 12: the play lane, on a grip squeeze. True when a hold began. */
    stillStart(hand) { return flow.stillStart(hand); },
    /** Round 12: the play lane, for a shot that reached a target in a hold. True when the mark was taken. */
    mark(m) { return flow.mark(m); },
    /** Round 13: the play lane, on a right grip squeeze (the flat page: F). True when the laser began. */
    laserStart(hand) { return flow.laserStart(hand); },
    /** Round 12: is this target marked and still waiting for its pop. */
    marked(type, id) { return flow.marked(type, id); },
    /** Round 12: the knob flow=off (main.js, before the lanes mount). */
    setFlow(on) { cut.flowOn = !!on; if (!cut.flowOn) flow.reset(); },
    /** Round 12: pin the Rush's buff (the knob buff=), and the dev holds for stills (the knob flowdev=). */
    pinBuff(kind) { flow.pin(kind); },
    flowDev(o) { flow.dev(o); },
    /** Round 13 (CARDS): the house says which power-up cards the player has seen (any of still, rush, laser). */
    setTaught(o) {
      if (!o || typeof o !== 'object') return;
      for (const k of TAUGHT_KEYS) if (k in o) cut.taught[k] = !!o[k];
    },
    /** Round 9: after a seek, a jump, the start of play or a new list: end what runs, rejoin a span the clock is inside, start no moment jumped over. */
    reshow() {
      const t = cut.time();
      while (showOn.length) { const e = showOn.pop(); cut.emit('cueend', { id: e.id, cue: e.cue, t }); }
      showAt = 0;
      if (cut.show) while (showAt < cut.show.length && cut.show[showAt].at <= t) {
        const e = cut.show[showAt++];
        if (cut.phase !== 'play' || e.end < t + SHOW.rejoinS) continue;
        showOn.push(e);
        cut.emit('cue', { id: e.id, cue: e.cue, t: e.at, end: e.end, k: e.k, ramp: e.ramp, text: e.text, pattern: e.pattern });
      }
    },

    /** Pass 32 (PLAY): the level ends: a running hold is released at once and every mark pops and pays (core/flow.js settle). */
    settle() { return flow.settle(cut.time()); },
    setPhase(p) {
      if (!PHASES.includes(p) || p === cut.phase) return;
      if (p === 'done' && cut.phase === 'play') flow.settle(cut.time());   // pass 32: the marks are paid before the run ends
      cut.phase = p;
      if (p === 'play') cut.resync();
      cut.reshow();
      cut.emit('phase', p);
    },
    /** The stream lane calls this at mount: it owns the phases from then on. */
    claimFlow() { flowClaimed = true; },
    get flowClaimed() { return flowClaimed; },

    setTrack(track) { cut.track = track || null; cut.emit('track', cut.track); },
    setGrid(grid) { cut.grid = grid && typeof grid === 'object' ? makeGrid(grid) : makeGrid(); cut.resync(); cut.emit('grid', cut.grid); },
    setPlan(plan) { cut.plan = Array.isArray(plan) && plan.length ? plan.slice().sort((a, b) => a.at - b.at) : null; cut.emit('plan', cut.plan); },
    /** The loaded level file, read only (the sync lane). */
    setRecording(on) { cut.recording = !!on; },
    setOverdub(on) { cut.overdub = !!on && cut.recording; },
    /** Round 9: the mode, at runtime (the stream lane at pick time, main.js from the knob). An unknown value is 'play'. */
    setMode(mode) {
      const m = MODES.includes(mode) ? mode : 'play';
      if (m === cut.mode) return;
      cut.mode = m; cut.theater = m !== 'play';
      cut.emit('mode', { mode: m, theater: cut.theater });
    },
    /** Round 10: the difficulty, at runtime (the stream lane at pick time, main.js from the knob). An unknown value is 'easy'. */
    setDifficulty(d) {
      const v = DIFFICULTIES.includes(d) ? d : 'easy';
      if (v === cut.difficulty) return;
      cut.difficulty = v;
      cut.emit('difficulty', { difficulty: v });
    },
    /** Round 9: the performance (the sync lane, from level.show, when the mode is 'deeper'; null otherwise). */
    setShow(list) { cut.show = makeShow(list); cut.reshow(); cut.emit('show', cut.show); },
    setLevel(level) { cut.level = level && typeof level === 'object' ? level : null; cut.emit('level', cut.level); },
    /** The word plan (the words lane), sorted by the time each word first shows. */
    setWords(words) { cut.words = Array.isArray(words) && words.length ? words.slice().sort((a, b) => a.showAt - b.showAt) : null; cut.emit('words', cut.words); },
    /** A fresh run: the score back to zero and the free clock back to 0 (the track's clock is the stream lane's). */
    reset() {
      Object.assign(cut.score, { score: 0, combo: 0, best: 0, pops: 0, cuts: 0, misses: 0, words: 0 });
      free = 0; cut.resync(); flow.reset(); cut.emit('score', cut.score);
    },
    /** Judge a time against the grid: { err, onBeat, n } (what 'pop' and 'cut' carry). */
    judge(t = cut.time()) { const b = beatAt(cut.grid, t); return { err: b.err, onBeat: Math.abs(b.err) <= ONBEAT_S, n: b.nearest }; },
  };
  // round 12: the rules hear the game's own events first (they are the first listeners), so no lane calls them
  const flow = createFlow(cut, { beatCount, beatTime });
  cut.on('pop', (e) => { if (!e) return; if (e.by === 'edge') flow.edge(e); else if (e.by !== 'beat' && e.by !== 'gaze') flow.hit('pop', !!e.onBeat, e); });
  cut.on('cut', (e) => { if (e) flow.hit('cut', !!e.onBeat, e); });
  cut.on('bar', (e) => { if (e) flow.hit('cut', !!e.onBeat, e); });   // pass 25: a bar knocked off a barred card is a hit (streak, multiplier, both charges)
  cut.on('wordcut', (e) => { if (e) flow.hit('word', !!e.onBeat, e); });
  cut.on('shot', (e) => { if (e && !e.hit && !e.auto) flow.miss(); });
  cut.on('miss', (e) => { if (e && e.kind === 'card') flow.pass(e); });   // pass 27 (STREAK): a card arrived uncut: the player is hit
  return cut;
}
