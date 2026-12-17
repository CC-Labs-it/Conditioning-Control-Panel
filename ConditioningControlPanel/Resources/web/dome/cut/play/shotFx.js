/* ============================================================================
 * dome/cut/play/shotFx.js - the shot you can see (pass 15, lane JUICE; pass 16, lane SHOT2).
 *
 * The owner, after the final preview in his Quest 3: "We should add juice and
 * feel to the shooting, some screenshake on hit, and make the projectiles
 * visible and big - also add flair to them, particles, etc".
 *
 * Pass 16, after he tested pass 15: "the projectiles arent visible when they
 * travel, we should prob slow them down a bit, and make them visible when they
 * start from the hands, atm i just see them when they are far away - also make
 * the impact FX less noticeable, since its quite overwhelming - in general we
 * should have bigger projectiles visible right off the bat when they leave the
 * hands". And from his headset's frame log: Play missed the frame on half its
 * frames with the CPU well inside its budget, so the soft glow sprites near the
 * eye (fill) are the cost to cut.
 *
 * THE FEEL TABLE below holds every number that matters for the shot, the hit,
 * the jolt and the hand: rules.js builds its HAPTICS, SHAKE, SPARKS and FLOAT
 * pop from it, and the play lane's hit effects read their sizes from it, so this
 * one table is where the owner tunes the feel. Nobody has worn, felt or heard
 * any of it: every value is a starting point. Each pass-16 change keeps the
 * pass-15 value in its comment.
 *
 * The shot (pass 16). A real ball, a solid low-poly mesh (one instanced draw
 * for every shot, opaque, so it costs its own pixels once), FEEL.headM metres
 * in radius at the hand and growing by FEEL.headPerM for every metre from the
 * eye, so it reads at the hand and stays bigger than before all the way out. It
 * flies at FEEL.headMps (about a quarter of a second to the video), never
 * landing sooner than FEEL.headMinS nor later than FEEL.headMaxS (flightTime).
 * A trail runs behind it from the hand (pass 18: particles, below). A soft halo rides
 * the head only once it is FEEL.haloNearM from the eye (no big soft glow close
 * to the eye). The hit is decided at the press by the play lane, which then
 * steers the shot onto where that target is drawn (aim) and plays the hit, its
 * sound and the tick in the hand in the frame the shot lands. A miss flies at
 * the same speed and fades at the end of FEEL.headMaxS of flight. A small muzzle
 * puff and a few sparks leave the hand at the press. On the beat the shot is
 * gold and bigger; a streak makes it brighter, bigger and hotter in colour; a
 * shot into the room is dimmer and thinner (a miss is quiet subtraction). At low
 * motion (the page's Gentle Visuals) the muzzle never flashes white.
 *
 * Pooled: FEEL.shots records made once, the dots drawn into the play lane's one
 * sprite layer (fxSprites), the motes taken from its one particle pool, the
 * heads one InstancedMesh (only with THREE given). Nothing is allocated in a
 * frame. No DOM.
 *
 * Pass 18 (lane TRAIL), after he played pass 16: "works nicely, tho the shoots
 * are meaby a smidge too big and they lac trail, we need a real dense trail
 * made of particles, flair and colors". The ball is a fifth smaller at every
 * distance, and the ten trail dots gave way to a dense ribbon of small
 * particles (shotTrail.js, its own single draw): shed every FEEL.trailGap
 * particle radii along the way from the hand, so it is as dense at the hand as
 * at the target, each a little off the line, drifting, shrinking and fading
 * over FEEL.trailLifeS, white-pink hot by the ball, cooling through the shot's
 * colour (each a little hue apart) to a deeper tint, with a few glints. It
 * outlives the ball, so the path hangs in the air after the hit. At low motion
 * (Gentle Visuals) the glints hold steady.
 *
 * Pass 19 (lane COMET), after he played pass 18: "trail: shorter by about a
 * third, also slightly smaller in size of the particles, so the head of the
 * shoot is more visible, in general they should be denser around the shot and
 * fading gradually on the rest of the trail, like a real trail form a comet".
 * The tail is a third shorter on the clock (FEEL.trailLifeS) and its particles
 * a sixth smaller; most particles die young (trailLife), so the trail is
 * densest right behind the ball and thins along its length, and every
 * particle's size, alpha and colour fall with its share of the tail
 * (shotTrail.js), so it fades smoothly to sparse faint motes. The ball is
 * pass 18's.
 * ==========================================================================*/

import { createTrail } from './shotTrail.js';

export const FEEL = Object.freeze({
  // ---- the shot's head: a solid ball from the hand to the hit (pass 15: a white sprite core 0.02 and a soft glow 0.07,
  //      both metres per metre from the eye, at least 0.6 m, so 1.2 cm at the hand)
  headM: 0.0176,         // radius at the hand, m (a ball about 3.5 cm across; pass 16: 0.022)
  headPerM: 0.016,       // and this much more radius for every metre from the eye (9.8 cm at 5 m; pass 16: 0.02)
  haloK: 1.8,            // a soft halo this many head radii across...
  haloA: 0.3,            // ...this bright...
  haloNearM: 1.4,        // ...only from this far from the eye (it fades in over the next 0.6 m)
  headMps: 20,           // speed, m/s (was 45): the video, about 5 m out, in a quarter of a second
  headMinS: 0.08,        // never lands sooner than this, s (a near target still shows a flight)
  headMaxS: 0.3,         // never later than this (was 0.05); a miss fades at the end of this much flight
  launchEase: 1.5,       // the share of the way flown is (share of the time) to this power: it leaves the hand slowly
                         //   and lands at 1.5 times its mean speed (1 would be an even speed)
  // ---- the trail (pass 18): a dense ribbon of particles from the hand, in its own draw (shotTrail.js). Pass 16 drew ten
  //      soft dots 0.9 m behind the head (0.006 m + 0.01 per m from the eye) that ran into the hit over trailS
  //      Pass 19 (lane COMET): a comet, a third shorter and a sixth finer, densest and brightest right behind the ball
  trailS: 0.15,          // the shot's record lives this long after the head lands, s (the head's last moment, the motes)
  trailR0: 0.00125,      // a particle's radius, m... (pass 18: 0.0015)
  trailRPerM: 0.0045,    // ...plus this per metre from the eye (3.3 mm at the hand, 2.4 cm at 5 m; pass 18: 0.0055)
  trailGap: 0.6,         // one particle shed every this many particle radii along the way (pass 18: 0.75)
  trailSpread: 0.4,      // shed up to this share of the ball's radius off the line
  trailLifeS: 0.3,       // the tail's length on the clock, s: the longest a particle lives (pass 18: 0.5 each, 0.375 to
                         //   0.625; glints to 0.78). With the falls below, alive share times alpha is at half 0.09 s
                         //   behind the ball, a quarter at 0.13 s, a tenth at 0.17 s (pass 18: whole until 0.3 s, a
                         //   tenth at 0.48 s): at the landing of a 5 m shot the clearly seen trail covers 0.7 of the
                         //   way (pass 18: all of it), a third shorter...
  trailLifeLo: 0.2,      // ...the shortest lives this share of it, and past it...
  trailLifePow: 1.5,     // ...the share still alive falls as (1 - x) to this power, x across the rest of the tail: most die
                         //   young, so the density falls along it, smoothly (no step: the fall starts at a finite slope)
  trailFall: 1,          // the alpha falls as (1 - share of the tail) to this power (pass 18: full until half its life)
  trailDrift: 9,         // ...drifting up to this many of its own radii a second (so as far to the eye near or far)...
  trailDrag: 3,          // ...slowing by this much a second
  trailShrink: 0.7,      // the share of its radius gone at the tail's end (pass 18: 0.6 by the end of its own life)
  trailHot: 0.22,        // the share of the tail spent cooling from white-pink to its colour (pass 18: of its life)
  trailGlow: 0.5,        // the share of its core that adds light (the rest and its darker rim cover what is behind)
  trailHue: 0.3,         // its hue up to this far (radians) from the shot's colour
  trailGlint: 0.08,      // the share of particles that are glints (whiter, half as big again, twinkling), living
                         //   from 0.6 to 1 of the tail: the sparse faint motes at its end
  trailCap: 2048,        // particles alive at once, all shots together (the oldest slot is taken past it)
  trailMax: 220,         // the most one shot sheds in one frame
  shed: 3,               // motes the trail sheds on a hit, left hanging (was 6)
  shedStreak: 3,         // more at a full streak (was 6)
  shedS: 0.42,           // how long a shed mote hangs, s
  // ---- the muzzle at the hand (pass 15: glow 0.07 m, core 0.02 m, 0.13 s, 5 sparks)
  muzzleCore: 0.012,     // white core radius, m (none at low motion)
  muzzleGlow: 0.03,      // colour glow radius, m
  muzzleS: 0.1,          // s
  muzzleSparks: 3,       // sparks thrown forward out of the hand
  muzzleSparkMps: 1.3,
  // ---- the impact at the hit point (the play lane's hitJuice): about half of pass 15 to the eye
  impactGlow: 0.04,      // one soft swell of the hit's colour, m per m from the eye (pass 15: a white flash 0.03 plus a
  impactA: 0.22,         //   colour swell 0.078 at 0.35); no white flash at all now
  impactS: 0.2,          // its life, s
  sparksPop: 8,          // sparks of a bubble hit (was 16)
  sparksCard: 8,         // sparks of a card or word hit (was 16)
  sparksPerStreak: 0.75, // more per hit of the streak, up to streakFull (was 1.5)
  sparksBeat: 1.6,       // times as many on the beat
  sparkSize: 0.6,        // every hit spark this size of pass 15's
  sparkA: 0.7,           // and this bright (no white sparks: pale instead)
  ringA: 0.55,           // every hit ring this bright of pass 15's
  ringW: 0.7,            // and this thin
  puff: 0.6,             // the coloured puff and the beat's gold bloom: this size of pass 15's, and this bright
  colourShare: 0.4,      // the share of the sparks in the target's own colour
  // ---- the streak: hits in a row that make a full one, and what a full one adds
  streakFull: 12,
  streakBright: 0.6,     // trail and head brighter by this share
  streakSize: 0.35,      // and bigger by this share
  beatSize: 1.25,        // a shot on the beat is this much bigger
  missA: 0.45,           // a shot into the room: dimmer
  missSize: 0.7,         // and thinner
  // ---- the jolt (VR-JUICE rule 8): the field (targets and the video) and the room shell move along the shot; never
  //      the camera or the rig in the headset; nothing at low motion
  joltS: 0.14,           // settles inside this, s
  joltPopM: 0.0025,      // a bubble hit, m
  joltCardM: 0.0032,     // a card or word hit, m
  joltBeat: 1.4,         // times as much on the beat
  joltMaxM: 0.005,       // never more than this (times the option's size)
  screenK: 5,            // the video screen moves this many times the field's jolt more (5 m out: about 0.2 degrees)
  roomK: 1.2,            // the room shell moves this many times the field's jolt
  flatRadPerM: 2.2,      // the flat page's camera turns this many radians per metre of jolt (a few pixels)
  // ---- the hand (gamepad.hapticActuators through the kit's hands): intensity 0..1, ms. The shot's tick at the press,
  //      a hit's when its shot lands
  buzzShot: 0.35, buzzShotMs: 14,
  buzzPop: 0.55, buzzPopMs: 20,
  buzzCut: 0.7, buzzCutMs: 25,
  buzzEcho: 0.45, buzzEchoMs: 20, buzzEchoAfterMs: 60,   // the second tick on the beat
  buzzStreak: 0.2,       // a full streak adds this to a hit's tick
  // ---- the points popping at the hit point
  pointsK: 0.7,          // the points text this size of pass 15's
  textPopS: 0.13,        // the swell's length, s
  textPop: 0.25,         // how far it swells past its size at the top (was 0.4)
  textPopBeat: 0.4,      // on the beat (was 0.6)
  // ---- pass 20 (lane BUFF): the shot in a Rush, by the Rush look's strength 0..1 (eased in and out, thinned at its end)
  rushWhite: 0.3,        // white gold: the gold mixed this far toward white, for the glow and the trail
  rushTrail: 1.25,       // the trail this many times as long on the clock (a uniform: every trail in the air)
  pierceHead: 1.6,       // a pierce shot's head this many times as wide...
  pierceSpread: 1.5,     // ...and its trail this much wider off the line...
  pierceLife: 0.65,      // ...and each trail grain this long a life (it flies on to the farthest target: the fill stays)
  streamSize: 0.62,      // a stream dart this size of a shot...
  streamSpeed: 1.6,      // ...and this many times as quick
  // ---- pools
  shots: 12,
});

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : (v === v ? v : 0));

// the head's look: white-hot where the ball faces the eye, the shot's own colour toward its rim
const HEAD_VERT = /* glsl */`
varying vec3 vC;
varying float vF;
void main() {
  vec4 mv = modelViewMatrix * instanceMatrix * vec4(position, 1.0);
  vec3 n = normalize(mat3(modelViewMatrix) * mat3(instanceMatrix) * normal);
  vF = max(0.0, dot(n, normalize(-mv.xyz)));
  vC = instanceColor;
  gl_Position = projectionMatrix * mv;
}`;
const HEAD_FRAG = /* glsl */`
varying vec3 vC;
varying float vF;
void main() {
  vec3 c = mix(vC * (0.55 + 0.45 * vF), vec3(1.0), 0.85 * pow(vF, 2.5));
  gl_FragColor = vec4(c, 1.0);
  #include <colorspace_fragment>
}`;

/**
 * Pass 23 (lane FLAIR): a spark's shape and life. A spark (a mote that flies: it has drag) starts a little big and
 * pale, shrinks and cools into its own colour as it dies, and drags a short tail behind it while it is young and
 * fast, so it reads as a streak of light, never a flat dot. A glow that swells in place (no drag) is drawn as it
 * was. No white: pale, as pass 16 asked. The tail is left out when the sprite layer is nearly full.
 */
export const SPARK = Object.freeze({ big: 1.25, small: 0.5, pale: 0.6, paleU: 0.3, cool: 0.45, tailS: 0.024, tailMin: 0.3, tailU: 0.6, tailA: 0.45, tailSize: 0.7, room: 0.8 });
export function sparkDot(sprites, p, a, pale) {
  if (!(a > 0.003)) return;
  if (!(p.drag > 0)) { sprites.dot(p.x, p.y, p.z, p.size, p.cr, p.cg, p.cb, a); return; }
  const u = p.life > 0 ? clamp01(p.age / p.life) : 1;
  const w = u < SPARK.paleU ? SPARK.pale * (1 - u / SPARK.paleU) : 0, c = 1 - SPARK.cool * u;
  const r = (p.cr + (pale[0] - p.cr) * w) * c, g = (p.cg + (pale[1] - p.cg) * w) * c, b = (p.cb + (pale[2] - p.cb) * w) * c;
  const sz = p.size * (SPARK.big + (SPARK.small - SPARK.big) * u);
  sprites.dot(p.x, p.y, p.z, sz, r, g, b, a);
  if (u < SPARK.tailU && !(sprites.count >= sprites.cap * SPARK.room)) {
    const sp = Math.hypot(p.vx, p.vy, p.vz);
    if (sp > SPARK.tailMin) sprites.dot(p.x - p.vx * SPARK.tailS, p.y - p.vy * SPARK.tailS, p.z - p.vz * SPARK.tailS, sz * SPARK.tailSize, r, g, b, a * SPARK.tailA);
  }
}

/** The streak's share 0..1 for a combo (full at FEEL.streakFull hits in a row). */
export function streakK(combo) { return clamp01((Number(combo) || 0) / FEEL.streakFull); }

/** How long a shot flies to a point len metres away: at headMps, never under headMinS nor over headMaxS (s). */
export function flightTime(len) {
  const t = (Number(len) || 0) / FEEL.headMps;
  return t < FEEL.headMinS ? FEEL.headMinS : t > FEEL.headMaxS ? FEEL.headMaxS : t;
}

/** The share of its way a shot has flown at the share u of its flight time (eased out of the hand). */
export function along(u) { return u <= 0 ? 0 : u >= 1 ? 1 : Math.pow(u, FEEL.launchEase); }

/** The head's radius (m) d metres from the eye, before the shot's own size. */
export function headRadius(d) { return FEEL.headM + FEEL.headPerM * Math.max(0, Number(d) || 0); }

/** The points text's size at age a: a quick swell past its size and back (1 after textPopS). */
export function popScale(a, beat = false) {
  if (!(a > 0) || a >= FEEL.textPopS) return 1;
  const u = a / FEEL.textPopS;
  return 1 + (beat ? FEEL.textPopBeat : FEEL.textPop) * Math.sin(Math.PI * u) * (1 - 0.35 * u);
}

/** A shot's look from its hit, beat, streak (0..1): { size, alpha, shed } multipliers and counts. Pure. */
export function shotLook(hit, beat, streak, out = { size: 1, alpha: 1, shed: 0 }) {
  const k = clamp01(streak);
  out.size = (hit ? 1 : FEEL.missSize) * (beat ? FEEL.beatSize : 1) * (1 + FEEL.streakSize * k);
  out.alpha = hit ? Math.min(1.6, 1 + FEEL.streakBright * k) : FEEL.missA;
  out.shed = hit ? Math.round(FEEL.shed + FEEL.shedStreak * k) : 0;
  return out;
}

/**
 * Pass 19: a trail particle's life (s) for a draw r (0..1): the share alive past the shortest life (lo of the tail)
 * falls as (1 - x) ^ pow, so most die young and the trail thins along its length; a glint lives 0.6 to 1 of the tail
 * (the sparse motes at its end).
 */
export function trailLife(r, glint = 0) {
  const x = r < 0 ? 0 : r > 1 ? 1 : r;
  if (glint) return FEEL.trailLifeS * (0.6 + 0.4 * x);
  return FEEL.trailLifeS * (FEEL.trailLifeLo + (1 - FEEL.trailLifeLo) * (1 - Math.pow(x, 1 / FEEL.trailLifePow)));
}

/** How long a shot record lives: its flight, then the tail running in (or the muzzle, whichever is longer). */
export function shotLife(len) { return Math.max(FEEL.muzzleS, flightTime(len) + FEEL.trailS); }

/**
 * createShots({ mote, rand, C, THREE }) -> { fire, aim, step, draw, live, now, stats, clear, mesh, dispose }
 * mote(x, y, z, vx, vy, vz, size, rgb, alpha, life, drag, g, env): the play lane's particle pool.
 * C: the play lane's colours (accent, hot, gold, white: 0..255 arrays), read at each fire.
 * THREE (optional): the heads are drawn as one InstancedMesh (`mesh`, named 'cut-shot-heads'); without it, no heads.
 * The trail's particles are one more draw (`trailMesh`, named 'cut-shot-trail', only with THREE); `trail` is its layer.
 */
export function createShots({ mote, rand = Math.random, C, THREE = null }) {
  const V = () => ({ x: 0, y: 0, z: 0 });
  const recs = [];
  for (let i = 0; i < FEEL.shots; i++) {
    recs.push({ live: false, seq: 0, o: V(), p: V(), d: V(), len: 0, flight: 1, age: 0, life: 0, hit: false, beat: false,
      size: 1, alpha: 1, shedN: 0, shed: 0, next: 0, low: false, gc: [0, 0, 0], cc: [0, 0, 0], hc: [0, 0, 0], head: 1, spread: 1, grain: 1, quiet: false });
  }
  let tailK = 1;   // pass 20 (BUFF): the trail's length on the clock, 1 at rest, FEEL.rushTrail in a full Rush (setRush)
  const trail = createTrail({ THREE, cap: FEEL.trailCap, drag: FEEL.trailDrag, shrink: FEEL.trailShrink, hot: FEEL.trailHot, glow: FEEL.trailGlow,
    tail: FEEL.trailLifeS, fall: FEEL.trailFall });
  const tc = [0, 0, 0];
  const look = { size: 1, alpha: 1, shed: 0 };
  let fired = 0, sheds = 0, sparks = 0, peak = 0, seq = 0, heads = 0;

  // the heads: one instanced low-poly ball, opaque (its pixels drawn once), coloured per shot
  let mesh = null, mat4 = null, col = null;
  if (THREE) {
    const geo = new THREE.IcosahedronGeometry(1, 2);
    const mat = new THREE.ShaderMaterial({ vertexShader: HEAD_VERT, fragmentShader: HEAD_FRAG });
    mat.toneMapped = false;
    mesh = new THREE.InstancedMesh(geo, mat, FEEL.shots);
    mesh.name = 'cut-shot-heads';
    mesh.frustumCulled = false;
    mesh.count = 0;
    mesh.visible = false;
    if (THREE.DynamicDrawUsage != null) mesh.instanceMatrix.setUsage(THREE.DynamicDrawUsage);
    mat4 = new THREE.Matrix4();
    col = new THREE.Color();
    mesh.setColorAt(0, col.setRGB(1, 1, 1));
  }
  const lin = (v) => Math.pow(Math.max(0, Math.min(255, v)) / 255, 2.2);   // CSS colours are sRGB; the mesh colour is linear

  function mix(out, a, b, w) { for (let i = 0; i < 3; i++) out[i] = a[i] + (b[i] - a[i]) * w; return out; }
  function setLine(k) {
    const dx = k.p.x - k.o.x, dy = k.p.y - k.o.y, dz = k.p.z - k.o.z;
    k.len = Math.hypot(dx, dy, dz);
    const L = k.len || 1;
    k.d.x = dx / L; k.d.y = dy / L; k.d.z = dz / L;
  }

  /** Pass 20 (BUFF): rush 0..1 the Rush look now, kind its buff ('chain' | 'pierce' | 'stream'), auto a Stream shot. */
  function fire(o, p, { hit = false, beat = false, streak = 0, low = false, flight = 0, rush = 0, kind = null, auto = false } = {}) {
    let k = recs.find((q) => !q.live);
    if (!k) k = recs.reduce((m, q) => (q.age > m.age ? q : m));
    k.live = true; k.age = 0; k.hit = !!hit; k.beat = !!beat; k.low = !!low; k.seq = ++seq;
    const rk = clamp01(rush);
    k.quiet = !!auto; k.head = kind === 'pierce' ? 1 + (FEEL.pierceHead - 1) * rk : 1; k.spread = kind === 'pierce' ? 1 + (FEEL.pierceSpread - 1) * rk : 1;
    k.grain = kind === 'pierce' ? 1 + (FEEL.pierceLife - 1) * rk : 1;
    if (!(flight > 0) && kind === 'stream' && rk > 0) flight = flightTime(Math.hypot(p.x - o.x, p.y - o.y, p.z - o.z)) / (1 + (FEEL.streamSpeed - 1) * rk);
    k.fresh = true;   // drawn at the hand in the frame of its press, aged from the next
    k.o.x = o.x; k.o.y = o.y; k.o.z = o.z; k.p.x = p.x; k.p.y = p.y; k.p.z = p.z;
    setLine(k);
    // a miss flies at the same speed as a hit and fades where its flight time runs out
    const reach = FEEL.headMps * FEEL.headMaxS;
    if (!k.hit && k.len > reach) { k.p.x = k.o.x + k.d.x * reach; k.p.y = k.o.y + k.d.y * reach; k.p.z = k.o.z + k.d.z * reach; k.len = reach; }
    // pass 19: the house's menu shots give their own flight time (house/menuShots.js)
    k.flight = flight > 0 ? flight : flightTime(k.len);
    k.life = Math.max(FEEL.muzzleS, k.flight + FEEL.trailS);
    k.next = 0;
    shotLook(k.hit, k.beat, streak, look);
    k.size = look.size; k.alpha = look.alpha; k.shedN = look.shed; k.shed = 0;
    if (kind === 'stream' && rk > 0) k.size *= 1 + (FEEL.streamSize - 1) * rk;   // pass 20: a smaller, quicker dart
    // the glow: the room's accent, hotter with the streak, gold on the beat; the core: white, warm on the beat; the head
    // a bright tint of the glow
    if (k.beat) { mix(k.gc, C.gold, C.gold, 0); mix(k.cc, C.gold, C.white, 0.55); }
    else { mix(k.gc, C.accent, C.hot, 0.6 * clamp01(streak)); mix(k.cc, C.white, C.white, 0); }
    // pass 20 (BUFF): in a Rush the shot turns white gold, as far as the Rush look is in
    if (rk > 0) { mix(tc, C.gold, C.white, FEEL.rushWhite); mix(k.gc, k.gc, tc, rk); mix(k.cc, k.cc, C.white, rk); }
    mix(k.hc, k.gc, C.white, (k.hit ? 0.12 : 0.04) + 0.25 * rk);
    // sparks out of the hand, forward in a cone
    const n = low || k.quiet ? Math.ceil(FEEL.muzzleSparks / 2) : FEEL.muzzleSparks;   // pass 20: a Stream shot's muzzle is quiet
    for (let q = 0; q < n; q++) {
      const sp = FEEL.muzzleSparkMps * (0.6 + 0.8 * rand());
      const jx = (rand() - 0.5) * 0.9, jy = (rand() - 0.5) * 0.9 + 0.15, jz = (rand() - 0.5) * 0.9;
      mote(o.x + k.d.x * 0.02, o.y + k.d.y * 0.02, o.z + k.d.z * 0.02, (k.d.x + jx) * sp, (k.d.y + jy) * sp, (k.d.z + jz) * sp,
        0.003 + 0.003 * rand(), q % 2 ? k.gc : k.cc, 0.9 * Math.min(1, k.alpha), 0.16 + 0.08 * rand(), 5, 0.4, 0);
    }
    sparks += n;
    fired++;
    return k;
  }

  /** Steer a shot in flight onto where its target is drawn now (the play lane, every frame until it lands). */
  function aim(k, x, y, z) {
    if (!k || !k.live || k.age >= k.flight) return;
    k.p.x = x; k.p.y = y; k.p.z = z;
    setLine(k);
  }

  /** Motes the trail leaves as its head passes from a to b (metres along the way). */
  function shedAlong(k, a, b, eye) {
    if (!(k.shedN > 0) || k.len <= 0) return;
    const want = Math.min(k.shedN, Math.floor(k.shedN * b / k.len + 1e-9));
    for (; k.shed < want; k.shed++) {
      const s = a + (b - a) * rand();
      const x = k.o.x + k.d.x * s, y = k.o.y + k.d.y * s, z = k.o.z + k.d.z * s;
      const dd = Math.sqrt(Math.max(0.6, Math.hypot(x - eye.x, y - eye.y, z - eye.z)));
      const sp = 0.12 + 0.22 * rand();
      mote(x, y, z, (rand() - 0.5) * 2 * sp + k.d.x * 0.25, (rand() - 0.5) * 2 * sp + 0.05, (rand() - 0.5) * 2 * sp + k.d.z * 0.25,
        (0.004 + 0.004 * rand()) * dd * k.size, k.shed % 2 ? k.gc : k.cc, 0.8, FEEL.shedS * (0.7 + 0.6 * rand()), 2, 0.1, 0);
      sheds++;
    }
  }

  /**
   * Pass 18: the trail's particles the head sheds as it passes from a to b (metres along the way), one every
   * FEEL.trailGap particle radii, each born when the head was there (so the ribbon has no steps between frames).
   */
  function shedTrail(k, a, b, eye) {
    if (!(b > k.next) || k.len <= 0) return;
    const sz = Math.min(1.4, k.size);
    const fade = Math.min(1, k.alpha) * (k.hit ? 1 : Math.min(1, 5 * (1 - Math.min(1, k.age / k.flight))));
    const inv = 1 / FEEL.launchEase;
    let n = 0;
    while (k.next < b && n < FEEL.trailMax) {
      const s = Math.max(a, k.next);
      let x = k.o.x + k.d.x * s, y = k.o.y + k.d.y * s, z = k.o.z + k.d.z * s;
      const de = Math.hypot(x - eye.x, y - eye.y, z - eye.z);
      const r0 = (FEEL.trailR0 + FEEL.trailRPerM * de) * sz;
      // a little off the line: a random way square to the shot, up to trailSpread of the ball there
      let jx = rand() - 0.5, jy = rand() - 0.5, jz = rand() - 0.5;
      const dot = jx * k.d.x + jy * k.d.y + jz * k.d.z;
      jx -= dot * k.d.x; jy -= dot * k.d.y; jz -= dot * k.d.z;
      const jl = Math.hypot(jx, jy, jz) || 1, off = FEEL.trailSpread * k.spread * headRadius(de) * sz * Math.sqrt(rand()) / jl;
      x += jx * off; y += jy * off; z += jz * off;
      const dv = FEEL.trailDrift * r0 * (0.3 + 0.7 * rand());
      const glint = rand() < FEEL.trailGlint ? (k.low ? 2 : 1) : 0;
      const life = trailLife(rand(), glint) * tailK * k.grain;   // pass 20: longer in a Rush (setRush), shorter on a pierce
      hueTurn(k.gc, (rand() - 0.5) * 2 * FEEL.trailHue, tc);
      const ago = Math.max(0, k.age - k.flight * Math.pow(Math.min(1, s / k.len), inv));
      trail.emit(x, y, z, (rand() - 0.5) * 2 * dv, (rand() - 0.5) * 2 * dv, (rand() - 0.5) * 2 * dv, life,
        tc[0], tc[1], tc[2], r0 * (0.7 + 0.6 * rand()), glint, fade, rand(), ago);
      k.next = s + FEEL.trailGap * r0;
      n++;
    }
    if (n >= FEEL.trailMax) k.next = Math.max(k.next, b);
  }

  /** Age the shots by dt (s), shed their trail and their motes. */
  function step(dt, eye) {
    trail.tick(dt);
    for (const k of recs) {
      if (!k.live) continue;
      if (k.fresh) { k.fresh = false; continue; }
      const before = along(k.age / k.flight) * k.len;
      k.age += dt;
      const now = along(k.age / k.flight) * k.len;
      if (before < k.len) shedTrail(k, before, now, eye);
      if (k.age >= k.life) { k.live = false; continue; }
      shedAlong(k, before, now, eye);
    }
    trail.flush();
  }

  /**
   * Pass 24 (STILL): put a shot's head at `age` (the play lane's own pace for a marked shot), shedding its trail and
   * motes along what it passed, as step does. Never past its flight (it lands by the play lane's word).
   */
  function walk(k, age, eye) {
    if (!k || !k.live || !(k.flight > 0)) return;
    const before = along(k.age / k.flight) * k.len;
    k.age = Math.max(0, Math.min(k.flight * 0.999, Number(age) || 0));
    const now = along(k.age / k.flight) * k.len;
    if (now > before && before < k.len) { shedTrail(k, before, now, eye); shedAlong(k, before, now, eye); }
  }

  /** Draw the shots as they are now (and age them by dt first when it is given). */
  function draw(sprites, eye, dt = 0) {
    if (dt > 0) step(dt, eye);
    let n = 0, hn = 0;
    for (const k of recs) {
      if (!k.live) continue;
      n++;
      const flying = k.age < k.flight;
      const h = along(k.age / k.flight) * k.len;
      // after the landing the head lingers a moment, dimming (the trail's particles hang on in their own layer)
      let fade = flying ? 1 : 1 - 0.55 * clamp01((k.age - k.flight) / FEEL.trailS);
      // a miss fades out over its last fifth of flight
      if (!k.hit && flying) fade *= Math.min(1, 5 * (1 - k.age / k.flight));
      if (!k.hit && !flying) continue;
      // the head: the solid ball until a moment after it lands (the hit takes over there), and its halo when far enough
      if (k.age < k.flight + 0.03) {
        const x = k.o.x + k.d.x * h, y = k.o.y + k.d.y * h, z = k.o.z + k.d.z * h;
        const d = Math.hypot(x - eye.x, y - eye.y, z - eye.z);
        const r = headRadius(d) * Math.min(1.4, k.size) * (k.hit ? 1 : 0.85) * (flying ? 1 : 0.7) * k.head;
        const far = clamp01((d - FEEL.haloNearM) / 0.6);
        if (far > 0.1) sprites.dot(x, y, z, r * FEEL.haloK, k.gc[0], k.gc[1], k.gc[2], FEEL.haloA * far * Math.min(1, k.alpha) * fade);
        if (mesh && hn < FEEL.shots) {
          mat4.makeScale(r, r, r); mat4.setPosition(x, y, z);
          mesh.setMatrixAt(hn, mat4);
          const f = 0.35 + 0.65 * fade;
          mesh.setColorAt(hn, col.setRGB(lin(k.hc[0]) * f, lin(k.hc[1]) * f, lin(k.hc[2]) * f));
          hn++;
        }
      }
      // the muzzle: a small colour puff at the hand, with a white core unless the visuals are gentle
      if (k.age < FEEL.muzzleS) {
        const u = k.age / FEEL.muzzleS;
        const ga = (k.low ? 0.4 * Math.sin(Math.PI * u) : 0.7 * (1 - u)) * (k.quiet ? 0.5 : 1);
        sprites.dot(k.o.x, k.o.y, k.o.z, FEEL.muzzleGlow * (0.7 + 0.5 * u) * Math.min(1.15, k.size), k.gc[0], k.gc[1], k.gc[2], ga * Math.min(1, k.alpha));
        if (!k.low && !k.quiet) sprites.dot(k.o.x, k.o.y, k.o.z, FEEL.muzzleCore * (0.6 + 0.8 * u) * Math.min(1.15, k.size), k.cc[0], k.cc[1], k.cc[2], 0.9 * (1 - u) * (1 - u) * Math.min(1, k.alpha));
      }
    }
    if (mesh) {
      mesh.count = hn; mesh.visible = hn > 0;
      if (hn > 0) { mesh.instanceMatrix.needsUpdate = true; if (mesh.instanceColor) mesh.instanceColor.needsUpdate = true; }
    }
    heads = hn;
    if (n > peak) peak = n;
    return n;
  }

  /** Pass 20 (BUFF): the Rush look now (0..1): every trail in the air runs as long as FEEL.rushTrail at 1 (one uniform). */
  function setRush(k) {
    const v = 1 + (FEEL.rushTrail - 1) * clamp01(k);
    if (v === tailK) return;
    tailK = v;
    trail.setTail(FEEL.trailLifeS * tailK);
  }

  return {
    fire, aim, step, walk, draw, mesh, trail, trailMesh: trail.mesh, setRush,
    live: () => recs.reduce((m, k) => m + (k.live ? 1 : 0), 0),
    /** For a probe: the shots in the air now, numbers only. */
    now: () => recs.filter((k) => k.live).map((k) => ({ age: Math.round(k.age * 1000) / 1000, len: Math.round(k.len * 1000) / 1000, hit: k.hit, beat: k.beat,
      size: Math.round(k.size * 100) / 100, flight: Math.round(k.flight * 1000) / 1000, landed: k.age >= k.flight })),
    stats: () => ({ fired, live: recs.reduce((m, k) => m + (k.live ? 1 : 0), 0), peak, sheds, sparks, heads, trail: { ...trail.stats(), t: Math.round(trail.time * 1000) / 1000 } }),
    clear() { for (const k of recs) k.live = false; if (mesh) { mesh.count = 0; mesh.visible = false; } heads = 0; trail.clear(); },
    dispose() { if (mesh) { if (mesh.parent) mesh.parent.remove(mesh); mesh.geometry.dispose(); mesh.material.dispose(); } trail.dispose(); },
  };
}

/** Turn an sRGB colour (0..255) by `a` radians of hue about the grey axis, into out (clamped). */
export function hueTurn(c, a, out) {
  const cs = Math.cos(a), sn = Math.sin(a), k = (1 - cs) / 3, q = Math.sqrt(1 / 3) * sn;
  const r = c[0], g = c[1], b = c[2];
  const m0 = cs + k, m1 = k - q, m2 = k + q;
  out[0] = Math.max(0, Math.min(255, r * m0 + g * m1 + b * m2));
  out[1] = Math.max(0, Math.min(255, r * m2 + g * m0 + b * m1));
  out[2] = Math.max(0, Math.min(255, r * m1 + g * m2 + b * m0));
  return out;
}
