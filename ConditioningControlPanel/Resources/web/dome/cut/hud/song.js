/* ============================================================================
 * dome/cut/hud/song.js - the song line's numbers (lane HUD, round 3): how long
 * the run is, where the clock is in it, and the sections marked along it so a
 * coming drop can be seen. Pure: no three.js, no DOM.
 *
 * The run's length is the track's cap when one was picked (5, 10 or 20
 * minutes), else the video's own length, else the level file's. Sections come
 * from the grid in force (cut.grid.sections, which the sync lane fills from
 * the level file), and the level's drops mark the moments a drop lands. A
 * section past the cap is cut at the cap. Each mark is packed as four numbers
 * for the shader: start and end as shares of the run, a kind code and the
 * section's energy.
 * ==========================================================================*/

export const MAX_MARKS = 24;
/** Kind codes the strip's shader knows: plain (intro, outro, float and anything else), build, drop, break. */
export const KIND_CODE = Object.freeze({ plain: 0, build: 1, drop: 2, break: 3 });

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);

/** The run's length in seconds, or 0 when nothing knows it. */
export function songLength(track, level) {
  const cap = track && Number(track.capS);
  const dur = track && Number(track.duration);
  const lvl = level && Number(level.duration);
  const full = dur > 0 ? dur : lvl > 0 ? lvl : 0;
  if (cap > 0) return full > 0 ? Math.min(cap, full) : cap;
  return full;
}

/** Where t sits in a run of length len, 0..1 (0 when the length is unknown). */
export function progressOf(t, len) {
  return len > 0 ? clamp01((Number(t) || 0) / len) : 0;
}

export function kindCode(kind) {
  const k = String(kind || '').toLowerCase();
  return k === 'build' ? KIND_CODE.build : k === 'drop' ? KIND_CODE.drop : k === 'break' ? KIND_CODE.break : KIND_CODE.plain;
}

/**
 * The marks along a run: [{ a, b, code, energy, kind }] sorted, a and b shares of the run, every one inside 0..1 and at
 * least a hair long, at most MAX_MARKS. sections = [{ t, kind, energy }]; drops = [{ t }] (a drop listed by the level
 * but not as a section start becomes a short drop mark of its own). Empty with no length.
 */
export function songMarks(sections, len, drops = null) {
  if (!(len > 0)) return [];
  const list = (Array.isArray(sections) ? sections : [])
    .filter((s) => s && Number.isFinite(Number(s.t)))
    .map((s) => ({ t: Number(s.t), kind: String(s.kind || ''), energy: clamp01(Number(s.energy) || 0) }))
    .sort((x, y) => x.t - y.t);
  const out = [];
  for (let i = 0; i < list.length; i++) {
    const s = list[i];
    const a = clamp01(s.t / len), b = clamp01((i + 1 < list.length ? list[i + 1].t : len) / len);
    if (a >= 1 || b - a < 1e-4) continue;
    out.push({ a, b, code: kindCode(s.kind), energy: s.energy, kind: s.kind });
  }
  if (Array.isArray(drops)) {
    for (const d of drops) {
      const t = d && Number(d.t);
      if (!Number.isFinite(t)) continue;
      const a = t / len;
      if (a < 0 || a >= 1) continue;
      const near = out.some((m) => m.code === KIND_CODE.drop && Math.abs(m.a - a) < 0.004);
      if (!near) out.push({ a, b: Math.min(1, a + 0.01), code: KIND_CODE.drop, energy: clamp01(Number(d.strength) || 0.9), kind: 'drop' });
    }
    out.sort((x, y) => x.a - y.a);
  }
  return out.slice(0, MAX_MARKS);
}

/** Pack marks into a Float32Array of MAX_MARKS * 4 (a, b, code, energy); answers the count. No allocation. */
export function packMarks(marks, out) {
  const n = Math.min(MAX_MARKS, marks ? marks.length : 0);
  for (let i = 0; i < n; i++) {
    const m = marks[i];
    out[i * 4] = m.a; out[i * 4 + 1] = m.b; out[i * 4 + 2] = m.code; out[i * 4 + 3] = m.energy;
  }
  for (let i = n; i < MAX_MARKS; i++) { out[i * 4] = 2; out[i * 4 + 1] = 2; out[i * 4 + 2] = 0; out[i * 4 + 3] = 0; }
  return n;
}

/** Seconds until the next drop mark starts after t (Infinity when none is ahead). */
export function nextDropIn(marks, t, len) {
  if (!(len > 0) || !marks) return Infinity;
  const u = (Number(t) || 0) / len;
  for (const m of marks) if (m.code === KIND_CODE.drop && m.a > u) return (m.a - u) * len;
  return Infinity;
}
