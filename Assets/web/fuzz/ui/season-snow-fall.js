/* ui/season-snow-fall.js - the air and the falling snow (lane SNOW2, Christmas update round 2, 2026-12-16). A port of
 * CCP's Services/Season/SnowFall.cs (release 7.4.7, SnowWind + SnowFall) with its numbers: a slow drift, a curl-noise
 * turbulence field on a coarse grid sampled by every flake, gust FRONTS that enter from one side and sweep across, the
 * pointer's wake (flakes part around it and swirl in the eddies it leaves), and three depth bands (far dust, flakes on
 * the page's plane that land on edges, a few soft close ones) whose spawn follows a slow noise field so the density is
 * patchy. Pure: no DOM, its own seeded random. Units: page px and seconds. No sound (CCP raises a gust cue here; the
 * game's snow is silent by the owner's word). */

import { rnd } from './season-snow-ledge.js';

/* sprite ids, the same rows as CCP SnowSprites */
export const FLAKE = 0, CLUMP0 = 1, CRYSTAL0 = 4, BOKEH = 6, SPARKLE = 7, CHUNK0 = 8, PUFF = 10, DUST = 11;

/* ---- 3D value noise (hash lattice, quintic fade), as CCP ---- */
function hash(x, y, z) {
  let h = (Math.imul(x, 374761393) + Math.imul(y, 668265263) + Math.imul(z, 2147483647)) >>> 0;
  h = Math.imul(h ^ (h >>> 13), 1274126177) >>> 0;
  h ^= h >>> 16;
  return ((h & 0xFFFFFF) / 0xFFFFFF) * 2 - 1;
}
const fade = (t) => t * t * t * (t * (t * 6 - 15) + 10);
const L = (a, b, t) => a + (b - a) * t;
export function noise(x, y, z) {
  const xi = Math.floor(x), yi = Math.floor(y), zi = Math.floor(z);
  const u = fade(x - xi), v = fade(y - yi), w = fade(z - zi);
  const x00 = L(hash(xi, yi, zi), hash(xi + 1, yi, zi), u);
  const x10 = L(hash(xi, yi + 1, zi), hash(xi + 1, yi + 1, zi), u);
  const x01 = L(hash(xi, yi, zi + 1), hash(xi + 1, yi, zi + 1), u);
  const x11 = L(hash(xi, yi + 1, zi + 1), hash(xi + 1, yi + 1, zi + 1), u);
  return L(L(x00, x10, v), L(x01, x11, v), w);
}
const smooth = (t) => t * t * (3 - 2 * t);
/** The pointer's wake radius (CCP WakeR). */
export const WAKE_R = 105;

export function createWind(r, now) {
  const W = {
    r, seed: r() * 200, w: 1, h: 1, cs: 100, gx: 0, gy: 0, psi: null, vx: null, vy: null, bx: 0,
    gustOn: false, dir: 1, gs: 0, gSpeed: 0, gRamp: 0, gStartX: 0, gT0: 0, gHoldUntil: Infinity, gNext: now + 4 + r() * 4, gEnv: 0,
    ptrOn: false, px: 0, py: 0, pvx: 0, pvy: 0, eddies: [], nextEddy: 0, eddySide: 1,
  };
  return W;
}

const frontX = (W, now) => W.gStartX + W.dir * W.gSpeed * (now - W.gT0);

export function stepWind(W, now, dt, w, h, falling) {
  W.w = Math.max(1, w); W.h = Math.max(1, h);
  W.bx = 9 * Math.sin(now * 0.07 + W.seed) + 6 * Math.sin(now * 0.023 + 1.3);
  // turbulence grid: stream function psi on the nodes, velocity = curl(psi) by central differences
  W.cs = Math.max(48, Math.max(W.w, W.h) / 22);
  const gx = Math.ceil(W.w / W.cs) + 3, gy = Math.ceil(W.h / W.cs) + 3;
  if (gx !== W.gx || gy !== W.gy) {
    W.gx = gx; W.gy = gy;
    W.psi = new Float32Array(gx * gy); W.vx = new Float32Array(gx * gy); W.vy = new Float32Array(gx * gy);
  }
  for (let j = 0; j < gy; j++) {
    for (let i = 0; i < gx; i++) {
      const x = (i - 1) * W.cs, y = (j - 1) * W.cs;
      W.psi[j * gx + i] = noise(x / 380, y / 380, now * 0.10 + W.seed) + 0.45 * noise(x / 150 + 31, y / 150 + 17, now * 0.22 + W.seed * 0.5);
    }
  }
  const T = 24, k = T * 380 / (2 * W.cs);   // turbulence speed scale, px/s
  for (let j = 1; j < gy - 1; j++) {
    for (let i = 1; i < gx - 1; i++) {
      const c = j * gx + i;
      W.vx[c] = (W.psi[c + gx] - W.psi[c - gx]) * k;
      W.vy[c] = -(W.psi[c + 1] - W.psi[c - 1]) * k * 0.55;
    }
  }
  // gust fronts
  if (!W.gustOn && falling && now >= W.gNext) {
    const r = W.r;
    W.gustOn = true;
    W.dir = r() < 0.5 ? -1 : 1;
    W.gs = 60 + r() * 110;
    W.gSpeed = 380 + r() * 380;
    W.gRamp = 160 + r() * 200;
    W.gStartX = W.dir > 0 ? -W.gRamp : W.w + W.gRamp;
    W.gT0 = now; W.gHoldUntil = Infinity; W.gEnv = 1;
  }
  if (W.gustOn) {
    const fx = frontX(W, now);
    const crossed = W.dir > 0 ? fx - W.gRamp > W.w : fx + W.gRamp < 0;
    if (crossed && W.gHoldUntil === Infinity) W.gHoldUntil = now + 0.8 + W.r() * 2.2;
    if (now > W.gHoldUntil || !falling) W.gEnv -= dt / 1.3;
    if (W.gEnv <= 0) { W.gustOn = false; W.gEnv = 0; W.gNext = now + 5 + W.r() * 9; }
  }
}

/** Wind at a page point: drift + turbulence + gust, px/s, into out[0], out[1]. */
export function windAt(W, x, y, now, out) {
  if (!W.vx) { out[0] = W.bx; out[1] = 0; return out; }
  let fx = x / W.cs + 1, fy = y / W.cs + 1;
  if (fx < 0) fx = 0; else if (fx > W.gx - 1.001) fx = W.gx - 1.001;
  if (fy < 0) fy = 0; else if (fy > W.gy - 1.001) fy = W.gy - 1.001;
  const i = Math.floor(fx), j = Math.floor(fy), u = fx - i, v = fy - j, c = j * W.gx + i, gx = W.gx;
  let a = W.vx[c] + (W.vx[c + 1] - W.vx[c]) * u, b = W.vx[c + gx] + (W.vx[c + gx + 1] - W.vx[c + gx]) * u;
  let vx = W.bx + a + (b - a) * v;
  a = W.vy[c] + (W.vy[c + 1] - W.vy[c]) * u; b = W.vy[c + gx] + (W.vy[c + gx + 1] - W.vy[c + gx]) * u;
  let vy = a + (b - a) * v;
  if (W.gustOn) {
    const behind = (frontX(W, now) - x) * W.dir;
    if (behind > 0) {
      const ramp = behind >= W.gRamp ? 1 : smooth(behind / W.gRamp);
      const g = W.gs * ramp * W.gEnv * (0.78 + 0.22 * Math.sin(y * 0.011 + now * 2.1 + W.seed));
      vx += W.dir * g;
      vy += (ramp < 1 ? -0.22 : 0.08) * g;   // the leading edge lifts the air a little, the body pushes it down
    }
  }
  out[0] = vx; out[1] = vy;
  return out;
}

/** Follow the pointer once a frame: its smoothed velocity, and the eddies it sheds behind it while it moves. */
export function pointer(W, inside, x, y, dt, now) {
  if (!inside) { W.ptrOn = false; W.pvx = W.pvy = 0; }
  else {
    if (W.ptrOn && dt > 0) {
      const vx = Math.max(-1600, Math.min(1600, (x - W.px) / dt)), vy = Math.max(-1600, Math.min(1600, (y - W.py) / dt));
      const k = Math.min(1, dt * 14);
      W.pvx += (vx - W.pvx) * k; W.pvy += (vy - W.pvy) * k;
    }
    W.ptrOn = true; W.px = x; W.py = y;
  }
  for (let i = W.eddies.length - 1; i >= 0; i--) {
    const e = W.eddies[i];
    e.age += dt;
    if (e.age >= e.life) W.eddies.splice(i, 1);
  }
  const sp = Math.hypot(W.pvx, W.pvy);
  if (W.ptrOn && sp > 70 && now >= W.nextEddy && W.eddies.length < 32) {
    W.nextEddy = now + 0.055;
    const ux = W.pvx / sp, uy = W.pvy / sp, nx = -uy, ny = ux;
    W.eddySide = -W.eddySide;
    const str = Math.min(1, sp / 650) * 150;
    W.eddies.push({ x: x - ux * 34 + nx * 24 * W.eddySide, y: y - uy * 34 + ny * 24 * W.eddySide, s: str * W.eddySide, age: 0, life: 0.6 + W.r() * 0.5 });
  }
}
export const stirring = (W) => W.ptrOn || W.eddies.length > 0;

/** The pointer's own push on a particle (px/s): parting, drag along its path, swirl in its eddies. */
export function local(W, x, y, out) {
  let vx = 0, vy = 0;
  if (W.ptrOn) {
    const dx = x - W.px, dy = y - W.py, r2 = dx * dx + dy * dy;
    if (r2 < WAKE_R * WAKE_R && r2 > 0.25) {
      const r = Math.sqrt(r2);
      let k = 1 - r / WAKE_R; k *= k;
      vx += dx / r * 190 * k + W.pvx * 0.6 * k;
      vy += dy / r * 190 * k + W.pvy * 0.6 * k;
    }
  }
  const rc = 42;
  for (const e of W.eddies) {
    const dx = x - e.x, dy = y - e.y, r2 = dx * dx + dy * dy;
    if (r2 > 9 * rc * rc || r2 < 0.25) continue;
    const r = Math.sqrt(r2), q = r / rc, life = 1 - e.age / e.life;
    const vt = e.s * life * life * 2.33 * q * Math.exp(-q * q);
    vx += -dy / r * vt; vy += dx / r * vt;
  }
  out[0] = vx; out[1] = vy;
  return out;
}

/** Per megapixel at density 1 (CCP: far dust, plane flakes, close flakes; "a tiny bit less", 85 %). */
export const DUST_PER_MP = 365, PLANE_PER_MP = 340, CLOSE_PER_MP = 4;
/** The most far dust and plane flakes together, whatever the screen (review correction 2026-12-17: a 4K page asked for
 *  about 5,800). A page below the ceiling gets the count it always got (a 1920 x 1080 page keeps its 1,461); above it the
 *  two bands keep their ratio. The ceiling is for very large screens only. */
export const FALL_CEILING = 1500;
/** How many flakes of each band a page of w x h px wants. `bands` scales each band (the phone's own numbers). */
export function wantFor(w, h, density = 1, bands = { dust: 1, plane: 1, close: 1 }) {
  const mp = Math.max(0, w) * Math.max(0, h) / 1e6;
  let dust = Math.floor(DUST_PER_MP * mp * density * bands.dust);
  let plane = Math.floor(PLANE_PER_MP * mp * density * bands.plane);
  if (dust + plane > FALL_CEILING) {
    const d = Math.floor(dust * FALL_CEILING / (dust + plane));
    plane = FALL_CEILING - d; dust = d;
  }
  return {
    dust,
    plane,
    close: Math.min(70, Math.ceil(CLOSE_PER_MP * mp * density * bands.close)),
  };
}

export function createFall(r, now, bands) {
  return { r, seed: r() * 100, flakes: [], wind: createWind(r, now), density: 1, bands, want: { dust: 0, plane: 0, close: 0 }, nextSpark: 0 };
}

function spawnX(F, w, now) {
  const r = F.r;
  for (let k = 0; k < 8; k++) {
    const x = r() * (w + 120) - 60;
    const n = 0.5 + 0.5 * Math.sin(x * 0.0034 + now * 0.11 + F.seed) * Math.sin(x * 0.0013 - now * 0.05 + F.seed * 2);
    if (r() < 0.3 + 0.7 * n * n) return x;
  }
  return r() * w;
}

function make(F, f, band, w, h, top, now) {
  const r = F.r;
  f.band = band; f.spark = 0; f.spin = 0; f.rot = 0; f.land = false; f.vx = 0;
  if (band === 0) {
    f.z = rnd(r, 0, 0.3); f.size = rnd(r, 0.6, 1.2); f.vy = rnd(r, 13, 26); f.a = rnd(r, 0.25, 0.5);
    f.amp = rnd(r, 2, 6); f.fq = rnd(r, 0.6, 1.6); f.sprite = DUST;
  } else if (band === 1) {
    // fine powder: most flakes 1 to 2.2 px, a few larger, a rare clump
    const u = r();
    f.z = rnd(r, 0.38, 0.75); f.size = u < 0.85 ? rnd(r, 1, 2.2) : u < 0.99 ? rnd(r, 2.2, 3.4) : rnd(r, 5, 7);
    f.vy = 30 + f.size * 4 + rnd(r, -6, 10); f.a = rnd(r, 0.75, 1);
    f.amp = rnd(r, 7, 22); f.fq = rnd(r, 1.1, 3.2); f.spin = rnd(r, -1.2, 1.2); f.rot = rnd(r, 0, 6.28);
    f.land = f.z < 0.47;   // about a quarter land; the rest pass in front of the edges
    f.sprite = f.size < 4.2 ? FLAKE : r() < 0.3 ? CRYSTAL0 + r.int(2) : CLUMP0 + r.int(3);
  } else {
    f.z = rnd(r, 0.85, 1); f.size = rnd(r, 16, 38); f.vy = rnd(r, 95, 165); f.a = rnd(r, 0.1, 0.2);
    f.amp = rnd(r, 10, 26); f.fq = rnd(r, 0.6, 1.4); f.sprite = BOKEH;
  }
  f.ph = rnd(r, 0, 6.28);
  f.x = spawnX(F, w, now);
  f.y = top ? -f.size - r() * 80 : r() * h;
  return f;
}

const tmpA = [0, 0], tmpB = [0, 0];
/**
 * Step every flake. spawn false lets no new flake in. A landing flake calls land(x, prevY, y, flake), which answers
 * true when a ledge took it.
 */
export function stepFall(F, now, dt, w, h, spawn, start, land) {
  stepWind(F.wind, now, dt, w, h, spawn);
  const want = wantFor(w, h, F.density, F.bands);
  F.want = want;
  const total = want.dust + want.plane + want.close;
  const fl = F.flakes;
  if (spawn) {
    let c0 = 0, c1 = 0, c2 = 0;
    for (const f of fl) { if (f.band === 0) c0++; else if (f.band === 1) c1++; else c2++; }
    while (c0 < want.dust) { fl.push(make(F, {}, 0, w, h, !start, now)); c0++; }
    while (c1 < want.plane) { fl.push(make(F, {}, 1, w, h, !start, now)); c1++; }
    while (c2 < want.close) { fl.push(make(F, {}, 2, w, h, !start, now)); c2++; }
    // light catching: now and then one flake in the light turns its face and flashes, about once a second
    if (now >= F.nextSpark && fl.length) {
      F.nextSpark = now + 0.3 + F.r() * 1.1;
      for (let tries = 0; tries < 12; tries++) {
        const f = fl[F.r.int(fl.length)];
        if (f.band >= 1 && f.size > 3 && f.spark <= 0) { f.spark = 0.5; break; }
      }
    }
  }
  const W = F.wind, stir = stirring(W);
  for (let i = fl.length - 1; i >= 0; i--) {
    const f = fl[i];
    const d = 0.3 + 1.3 * f.z;   // parallax: nearer moves more
    f.ph += f.fq * dt;
    windAt(W, f.x, f.y, now, tmpA);
    const resp = 1.4 + 3.5 / (1 + f.size * 0.4);   // light flakes answer the air fast
    f.vx += (tmpA[0] * d - f.vx) * Math.min(1, dt * resp);
    let lx = 0, ly = 0;
    if (stir) {
      local(W, f.x, f.y, tmpB);
      const bw = f.band === 2 ? 0.3 : f.band === 0 ? 0.6 : 1;
      lx = tmpB[0] * bw; ly = tmpB[1] * bw;
      f.vx += lx * dt * 1.5;
    }
    const sway = Math.sin(f.ph) * f.amp * d;
    const glide = 1 + 0.24 * Math.cos(2 * f.ph);
    const py = f.y;
    f.x += (f.vx + sway + lx) * dt;
    f.y += (f.vy * glide + tmpA[1] * d + ly) * dt;
    f.rot += (f.spin + 0.9 * Math.cos(f.ph)) * dt;
    if (f.spark > 0) f.spark -= dt;
    if (f.x < -60) f.x += w + 120; else if (f.x > w + 60) f.x -= w + 120;
    let gone = f.y > h + f.size + 4 || f.y < -260;
    if (!gone && f.land && land && land(f.x, py, f.y, f)) gone = true;
    if (gone) {
      const bandWant = f.band === 0 ? want.dust : f.band === 1 ? want.plane : want.close;
      if (spawn && bandWant > 0 && fl.length <= total) make(F, f, f.band, w, h, true, now);
      else { fl[i] = fl[fl.length - 1]; fl.pop(); }
    }
  }
}
