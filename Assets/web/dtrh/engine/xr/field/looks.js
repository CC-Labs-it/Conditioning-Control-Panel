/* ============================================================================
 * engine/xr/field/looks.js - what one bubble looks like this frame, read from
 * the field's own state, as plain numbers the bubble shader takes.
 *
 * Every colour, size and proportion here is copied from the rule that draws
 * it on the flat page (styles.css, feel-field.css), and each constant names
 * that rule. The headset keeps the trance rules: a CSS animation that steps
 * or strobes (the fuse ring's flash phase, the darter's telegraph flare, the
 * brittle's glint, the enraged throb, the shatter's white-out) becomes a slow
 * smooth version or is left out, and a detonation only drains: the bubble
 * deflates, greys and fades, and the field dims. Motion level (shared/
 * motion.js) scales every movement the way the CSS does: reduced halves it,
 * off keeps the fades only.
 *
 * Pure: bubbleLook() and exitLook() write into an `out` object the caller
 * keeps per slot, so a frame allocates nothing.
 * ==========================================================================*/

const rgb = (r, g, b) => Object.freeze([r / 255, g / 255, b / 255]);

/** Colours (sRGB 0..1), each from the rule that paints it. */
export const LOOK_COLORS = Object.freeze({
  fuseBurn: rgb(255, 215, 94),     // .cf-fuse-ring --ringcol #ffd75e
  fuseFlash: rgb(255, 138, 94),    // .cf-fuse-ring.is-flash #ff8a5e
  fuseBrink: rgb(255, 47, 74),     // .cf-fuse-ring.is-brink #ff2f4a
  chan: rgb(122, 224, 255),        // .cf-chan-ring #7ae0ff, the channel halo and glow
  white: rgb(255, 255, 255),       // .cf-bubble-label
  teaseLabel: rgb(255, 43, 74),    // .cf-bubble--tease .cf-bubble-label #ff2b4a
  enraged: rgb(255, 40, 40),       // .is-enraged box-shadow
  sweeper: rgb(255, 77, 196),      // .cf-bubble--sweeper / --darter box-shadow
  tease: rgb(255, 20, 60),         // .cf-bubble--tease box-shadow
  warm: rgb(255, 200, 120),        // .cf-bubble--heart / --droplet box-shadow
  shieldRing: rgb(255, 150, 190),  // .is-shielded 3px ring
  shieldGlow: rgb(255, 105, 180),  // .is-shielded glow
  gilded: rgb(255, 215, 0),        // .cf-gilded drop-shadow
  frozen: rgb(150, 210, 255),      // .cf-layer.cf-frozen drop-shadow
  echo: rgb(201, 196, 232),        // .cf-bubble--echo ghost copies
  spot: rgb(255, 238, 150),        // .cf-spotlight border
  haloGolden: rgb(255, 240, 190),  // .cf-bubble--golden::before
  haloHeart: rgb(255, 170, 150),   // .cf-bubble--heart::before
  haloDarter: rgb(255, 200, 240),  // .cf-bubble--darter::before
  haloTease: rgb(255, 120, 150),   // .cf-bubble--tease::before
  haloPrism: rgb(220, 238, 255),   // .cf-bubble--prism::before sheen (white and pale blue)
});
const C = LOOK_COLORS;

/** Geometry of a bubble in units of its size (the wrap's width), from the CSS insets. */
export const LOOK_GEOM = Object.freeze({
  body: 0.88,          // .cf-bubble-body inset 6 %
  halo: 1.7,           // bubbleLife HALO: a material's picture reaches 1.7x the body
  fuseR: 0.54,         // .cf-fuse-ring inset -4 %
  fusePx: 7,           // its mask band, CSS px
  chanR: 0.59,         // .cf-chan-ring inset -9 %
  chanPx: 6,
  spotR: 0.70,         // .cf-spotlight inset -20 %
  spotPx: 3,
  shieldPx: 3,         // .is-shielded 0 0 0 3px
  span: 1.6,           // the quad each bubble draws on, wide enough for every ring and halo
  labelPx: 25.6,       // .cf-bubble-label 1.6rem
  tintGlowPx: 10,      // .cf-bubble-body drop-shadow 10px var(--tint)
});

// halo gradients: [inner edge, peak, tail, tail alpha as a fraction of the peak] of the closest-side radius
const STOPS_VARIANT = Object.freeze({
  heart: [0.62, 0.78, 0.99, 0], darter: [0.58, 0.74, 0.99, 0], tease: [0.60, 0.76, 0.99, 0],
  prism: [0.70, 0.82, 0.99, 0], golden: [0.62, 0.86, 0.99, 0],
});
const STOPS_CHAN = Object.freeze([0.56, 0.70, 0.86, 0.12 / 0.55]);   // .cf-bubble.is-channeling::before
const VAR_HALO = 0.42;                // --cf-var-halo
const RING_FLASH_FROM_MS = 2400;      // variants.js
const RING_BRINK_MS = 800;
const DEFUSE_HOLD_MS = 1000;          // chaosField DEFUSE_HOLD_MS
const CHANNEL_MIN_SCALE = 0.55;       // chaosField CHANNEL_MIN_SCALE
const TAU = Math.PI * 2;

/** Motion-level amplitudes, the CSS custom properties per html[data-motion]. m = 1 full, 0.5 reduced, 0 off. */
export function motionAmps(m) {
  if (m >= 1) return { breath: 0.028, gather: 0.38, swell: 0.10, squashX: 1.25, squashY: 0.78, grow: 1.45, jelly: 0.14, exhale: 1.7, sigh: 1.45, varRing: 1.75 };
  if (m > 0) return { breath: 0.014, gather: 0.19, swell: 0.05, squashX: 1.125, squashY: 0.89, grow: 1.22, jelly: 0.07, exhale: 1.35, sigh: 1.22, varRing: 1.38 };
  return { breath: 0, gather: 0, swell: 0, squashX: 1, squashY: 1, grow: 1, jelly: 0, exhale: 1, sigh: 1, varRing: 1 };
}

/** A fresh look record (one per slot, reused every frame). */
export function newLook() {
  return {
    opacity: 1, bx: 1, by: 1, sat: 1, bright: 1, hue: 0,
    glowA: 0.7, glowPx: LOOK_GEOM.tintGlowPx,
    glow2: C.white, glow2A: 0, glow2Px: 14,
    fuseFrac: -1, fuseCol: C.fuseBurn, fuseA: 0,
    chan: -1,
    halo: C.white, haloA: 0, haloR: 0.62, haloStops: STOPS_VARIANT.heart,
    ringA: 0,
    spotA: 0, spotScale: 1,
    labelA: 0, labelCol: C.white, labelScale: 1,
    hover: 0,
    film: 1,            // the soap film's strength (wave 6): 1 while live, thinning to 0 as a pop lets go
  };
}

const smooth = (u) => u * u * (3 - 2 * u);
const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);

/** Wrap opacity as the field wrote it (Blindfold dim, the rot fade, the sonar reveal); 1 when unset. */
export function wrapOpacity(b) {
  const s = b && b.wrap && b.wrap.style ? b.wrap.style.opacity : '';
  if (s === '' || s == null) return 1;
  const v = parseFloat(s);
  return isFinite(v) ? clamp01(v) : 1;
}

/**
 * The look of a live bubble this frame.
 * env = { t: seconds, m: motion scale, frozen, held, breathDur, breathDelay, spot (0..1 eased), hover (0..1 eased) }
 */
export function bubbleLook(b, env, out) {
  const spec = b.spec, k = spec.kind, m = env.m, amps = motionAmps(m), t = env.t;
  const dis = b.look || null;

  // ---- opacity: the wrap's (dims, rot) and the body's own (brittle 0.75, a disguise) ----
  let op = wrapOpacity(b);
  if (k === 'brittle' && !dis) op *= 0.75;
  if (dis) op *= dis.fuse ? 0.82 : 0.5;
  out.opacity = op;

  // ---- the body's scale: breath, the hold squeeze, the brink breathe, the rabbit's telegraph ----
  let s = 1;
  if (amps.breath > 0 && env.breathDur > 0) {
    const ph = ((t + env.breathDelay) / env.breathDur) % 1;
    s *= 1 + amps.breath * 0.5 * (1 - Math.cos(ph * TAU));
  }
  if (b.channel) s *= 1 - (1 - CHANNEL_MIN_SCALE) * Math.min(1, b.channel.elapsed / DEFUSE_HOLD_MS);
  if (b.ringPhase === 'brink' && !b.channel && m > 0) {
    const per = m >= 1 ? 0.5 : 0.8;                  // cfBreathe 0.5s (reduced 0.8s)
    s *= 1 + 0.07 * 0.5 * (1 - Math.cos(((t % per) / per) * TAU));
  }
  if (k === 'darter' && b.telegraphLeft > 0 && m > 0) {
    // the flare becomes a calm arrival: it eases from 0.8 to full size, no brightness
    const tot = Math.max(1, spec.telegraphMs || 400);
    s *= 0.8 + 0.2 * smooth(clamp01(1 - b.telegraphLeft / tot));
  }
  out.bx = s; out.by = s;

  // ---- filters on the body (layer filters are applied by the caller) ----
  let sat = 1, bright = 1, hue = 0;
  if (b.channel) bright *= 1.25;                     // .is-channeling brightness(1.25)
  if (b.spec.gilded || b.gildUntil) { sat *= 1.5; bright *= 1.15; }
  if (b.sweeper && k === 'darter') { sat *= 1.6; bright *= 1.15; }
  if (b.enraged) { sat *= 1.6 + (m > 0 ? 0.3 * (0.5 - 0.5 * Math.cos(t * TAU / 2)) : 0); bright *= 1.1; }
  if (env.frozen) { sat *= 0.75; bright *= 1.15; }   // .cf-layer.cf-frozen .cf-bubble-body
  if (k === 'prism' && !dis) { sat *= 1.4; hue = m > 0 ? ((t / (m >= 1 ? 3 : 6)) % 1) * TAU : 0; }
  out.sat = sat; out.bright = bright; out.hue = hue;

  // ---- glows: the tint drop-shadow, and the one box-shadow the state wears ----
  out.glowA = 0.7; out.glowPx = LOOK_GEOM.tintGlowPx;
  let g2 = null, g2A = 0, g2Px = 14;
  if (b.channel) { g2 = C.chan; g2A = 1; g2Px = 14; }
  else if (b.enraged) { g2 = C.enraged; g2A = 0.85; g2Px = 26; }
  else if (b.escort && b.escort.state === 'live') { g2 = C.shieldGlow; g2A = 0.5; g2Px = 26; }
  else if (b.spec.gilded || b.gildUntil) { g2 = C.gilded; g2A = 0.95; g2Px = 14; }
  else if (env.frozen) { g2 = C.frozen; g2A = 0.9; g2Px = 14; }
  else if (!dis && k === 'darter') { g2 = C.sweeper; g2A = b.sweeper ? 0.9 : 0.75; g2Px = b.sweeper ? 22 : 18; }
  else if (!dis && k === 'tease') { g2 = C.tease; g2A = 0.55; g2Px = 20; }
  else if (!dis && (k === 'heart' || k === 'droplet')) { g2 = C.warm; g2A = 0.5; g2Px = 14; }
  else if (!dis && spec.isEcho) { g2 = C.echo; g2A = 0.25; g2Px = 8; }
  out.glow2 = g2 || C.white; out.glow2A = g2A; out.glow2Px = g2Px;

  // ---- the fuse ring: a countdown arc; the flash phase breathes instead of stepping ----
  if (b.ring && k === 'live') {
    const left = Math.max(0, b.fuseLeft);
    out.fuseFrac = left / Math.max(1, b.fuseTotal);
    if (left <= RING_BRINK_MS) { out.fuseCol = C.fuseBrink; out.fuseA = 1; }
    else if (left <= RING_FLASH_FROM_MS) {
      out.fuseCol = C.fuseFlash;
      out.fuseA = m > 0 ? 0.7 + 0.2 * Math.cos(t * TAU / 0.8) : 0.7;
    } else { out.fuseCol = C.fuseBurn; out.fuseA = 0.9; }
  } else { out.fuseFrac = -1; out.fuseA = 0; }

  // ---- the channel ring and the gathering halo ----
  if (b.channel) {
    const p = Math.min(1, b.channel.elapsed / DEFUSE_HOLD_MS);
    out.chan = p;
    out.halo = C.chan; out.haloStops = STOPS_CHAN;
    out.haloR = 0.84 * (1 + amps.gather * (1 - p));
    out.haloA = 0.75 * p * 0.55;
  } else {
    out.chan = -1;
    varHalo(k, dis, t, m, amps, env.breathDelay || 0, out);
  }

  // ---- the shield ring, the discovery spotlight ----
  out.ringA = b.escort && b.escort.state === 'live' ? 0.55 : 0;
  out.spotA = env.spot || 0;
  out.spotScale = m > 0 ? 1 + 0.06 * m * (0.5 - 0.5 * Math.cos(t * TAU / 1.8)) : 1;

  // ---- the label ----
  if (spec.label && !dis) {
    if (k === 'tease') {
      const ph = 0.5 - 0.5 * Math.cos(t * TAU / 1.8);
      out.labelCol = C.teaseLabel; out.labelA = 0.8 + 0.2 * ph; out.labelScale = m > 0 ? 1 + 0.15 * m * ph : 1;
    } else { out.labelCol = C.white; out.labelA = 0.92; out.labelScale = 1; }
  } else out.labelA = 0;

  out.hover = env.hover || 0;
  out.film = 1;
  return out;
}

/** The variant signatures (feel-field.css ::before halos), as slow steady versions. */
function varHalo(k, dis, t, m, amps, delay, out) {
  out.haloA = 0;
  if (dis) return;
  if (k === 'heart') {
    // cfFeelHeart 2.8s: a slow two-beat halo
    const ph = (((t + delay) / 2.8) % 1 + 1) % 1;
    const beat = Math.exp(-Math.pow((ph - 0.12) * 12, 2)) + 0.7 * Math.exp(-Math.pow((ph - 0.32) * 12, 2));
    out.halo = C.haloHeart; out.haloStops = STOPS_VARIANT.heart;
    out.haloR = 0.62 * (1 + amps.swell * beat);
    out.haloA = VAR_HALO * 0.5 * (0.45 + 0.55 * Math.min(1, beat));
  } else if (k === 'darter') {
    // cfFeelWake 1.6s: a pale wake opens and thins
    const ph = (t / 1.6) % 1;
    out.halo = C.haloDarter; out.haloStops = STOPS_VARIANT.darter;
    out.haloR = 0.62 * (m > 0 ? 0.92 + (amps.swell * 3 + 0.08) * ph : 1);
    out.haloA = VAR_HALO * 0.45 * (ph < 0.25 ? ph / 0.25 : 1 - (ph - 0.25) / 0.75);
  } else if (k === 'tease') {
    // cfFeelSway 4.6s: the come-here halo, its opacity breathing
    const ph = 0.5 - 0.5 * Math.cos(((t + delay) / 4.6) * TAU);
    out.halo = C.haloTease; out.haloStops = STOPS_VARIANT.tease;
    out.haloR = 0.62; out.haloA = VAR_HALO * 0.4 * (0.6 + 0.4 * ph);
  } else if (k === 'prism') {
    out.halo = C.haloPrism; out.haloStops = STOPS_VARIANT.prism;
    out.haloR = 0.48; out.haloA = VAR_HALO * 0.35;
  } else if (k === 'golden') {
    // cfFeelShimmer 5.5s: light comes and goes on the coin
    const ph = (((t + delay) / 5.5) % 1 + 1) % 1;
    const a = ph < 0.12 || ph > 0.88 ? 0 : ph < 0.3 ? (ph - 0.12) / 0.18 : ph > 0.7 ? (0.88 - ph) / 0.18 : 1;
    out.halo = C.haloGolden; out.haloStops = STOPS_VARIANT.golden;
    out.haloR = 0.5; out.haloA = VAR_HALO * 0.55 * a;
  }
}

/** How a bubble left the field, read from the classes chaosField put on its wrap. */
export function exitKindOf(b) {
  const cl = b && b.wrap && b.wrap.classList;
  if (!cl) return 'gone';
  if (cl.contains('is-shatter')) return 'shatter';
  if (cl.contains('is-detonate')) return 'detonate';
  if (cl.contains('is-pop')) return cl.contains('is-pop-jelly') ? 'popJelly' : 'pop';
  if (cl.contains('is-fade')) return 'fade';
  return 'gone';
}

/** Exit lengths in ms (feel-field.css; motion off keeps the shorter fades). */
export function exitMs(kind, m) {
  switch (kind) {
    case 'pop': case 'popJelly': return m > 0 ? 380 : 200;
    case 'detonate': return m > 0 ? 420 : 300;
    case 'fade': return 910;
    case 'shatter': return 550;
    default: return 0;
  }
}

/**
 * The exit, applied over the bubble's last look. Returns false once it is over.
 * pop: squash, then release and fade (cfFeelPop). popJelly: a finished hold springs out.
 * detonate: deflates to 0.72, drains to grey and fades (it subtracts). fade: settles to 0.85.
 * shatter: in the headset a calm swell and fade, without the flat page's white-out.
 */
export function exitLook(kind, ageMs, m, out) {
  const dur = exitMs(kind, m);
  if (!(dur > 0) || ageMs >= dur) { out.opacity = 0; return false; }
  const u = clamp01(ageMs / dur), a = motionAmps(m);
  let sx = 1, sy = 1, op = 1;
  if (kind === 'pop' || kind === 'popJelly') {
    if (m > 0) {
      if (kind === 'pop') {
        if (u < 0.21) { const v = smooth(u / 0.21); sx = 1 + (a.squashX - 1) * v; sy = 1 + (a.squashY - 1) * v; }
        else { const v = 1 - Math.pow(1 - (u - 0.21) / 0.79, 2); sx = a.squashX + (a.grow - a.squashX) * v; sy = a.squashY + (a.grow - a.squashY) * v; }
      } else {
        const j = a.jelly;
        if (u < 0.34) { const v = smooth(u / 0.34); sx = 0.82 + (1 + j - 0.82) * v; sy = 0.82 + (1 - j * 0.6 - 0.82) * v; }
        else { const v = (u - 0.34) / 0.66; sx = 1 + j + (a.grow - 1 - j) * v; sy = 1 - j * 0.6 + (a.grow - 1 + j * 0.6) * v; }
      }
      op = u < 0.21 ? 1 : 1 - (u - 0.21) / 0.79;
    } else op = 1 - u;
  } else if (kind === 'detonate') {
    const v = u * u;
    if (m > 0) { sx = sy = 1 - 0.28 * v; }
    op = 1 - u;
    out.sat *= 1 - 0.85 * u;
    out.bright *= 1 - 0.2 * u;
    out.glow2A = 0;
  } else if (kind === 'fade') {
    if (m > 0) sx = sy = 1 - 0.15 * (1 - Math.pow(1 - u, 2));
    op = 1 - (1 - Math.pow(1 - u, 2));
  } else if (kind === 'shatter') {
    if (m > 0) sx = sy = 1 + (m >= 1 ? 0.2 : 0.1) * (1 - Math.pow(1 - u, 2));
    op = 1 - u;
  }
  out.bx *= sx; out.by *= sy;
  out.opacity *= Math.max(0, op);
  out.fuseA *= Math.max(0, op);
  out.chan = -1;
  // the film: a pop or a shatter thins it and lets go early (the droplets carry the rest); a detonation
  // and a fade only dim it with the body (it subtracts, nothing bursts)
  if (kind === 'pop' || kind === 'popJelly' || kind === 'shatter') out.film *= 1 - smooth(clamp01(u / 0.55));
  else out.film *= Math.max(0, op);
  return true;
}

/**
 * The field after a detonation (feel-field.css cfFeelDim): colour and light drain in about 8 % of
 * the span, hold to 30 %, then ease back. lv = fieldFeel.dimLevels(...) { sat, bright, ms }.
 */
export function dimAt(ageMs, lv, out) {
  if (!lv || !(ageMs >= 0) || ageMs >= lv.ms) { out.sat = 1; out.bright = 1; return out; }
  const u = ageMs / lv.ms;
  let k;
  if (u < 0.08) k = 1 - Math.pow(1 - u / 0.08, 2);
  else if (u < 0.30) k = 1;
  else k = 1 - smooth((u - 0.30) / 0.70);
  out.sat = 1 - (1 - lv.sat) * k;
  out.bright = 1 - (1 - lv.bright) * k;
  return out;
}
