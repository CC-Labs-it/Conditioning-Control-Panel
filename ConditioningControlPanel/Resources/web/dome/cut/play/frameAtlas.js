/* ============================================================================
 * dome/cut/play/frameAtlas.js - the playing video's own frames, for the frame
 * cards (pass 30, lane FRAMES).
 *
 * The kit's analyze/frames.mjs cuts up to 48 stills of a video into one JPEG
 * atlas (frames.jpg, never over 2048 px a side, cells in the card's 3:4) and an
 * index (frames.json, the level contract's `frames` field: { count, cols, rows,
 * cell, at }). The kit server serves them at /__cut/frames/<id>.jpg|json; the
 * address knob `framesbase=<address>` points the page at another place (a probe's
 * own static server), and with neither (the website tonight) there are no frame
 * cards and nothing is asked.
 *
 * pictures.js asks this file for a frame when it fills a card layer: the atlas
 * is decoded once into one ImageBitmap and a cell is drawn into the layer the
 * same way a Scrolller picture is, so a frame card is a picture card like any
 * other (no new texture on the GPU, no new draw, its shatter keeps the frame).
 *
 * A frame card is a memory of the video, never a spoiler and never the picture
 * on screen: only a frame taken at least FRAMECARDS.pastS before the video's
 * time now is chosen, and where the level knows its scene cuts, only one with a
 * strong cut between it and now (a new shot is on screen). Among those the one
 * worn least, then the newest.
 *
 * The knob `framecards=off|half|all` (default half): how many of the picture
 * cards wear a frame when an atlas exists for the playing video.
 * ==========================================================================*/

import { domeHost } from '../../core/webhost.js';

export const FRAMECARDS = Object.freeze({
  modes: Object.freeze(['half', 'all', 'off']),
  pastS: 4,          // a frame is chosen only this long after the video showed it
  cutPastS: 0.5,     // where the level has cuts: one at least this strong and this old lies between the frame and now
  strongCut: 0.25,
  readyAhead: 2,     // frame layers kept ready ahead (they count in PICS.keepReady)
  maxPx: 2048,       // an atlas larger than this a side is refused
});

const isId = (id) => /^\d{1,9}$/.test(String(id));

/** The frame card share from the address: 'half' (default), 'all' or 'off'. */
export function framecardsKnob(search) {
  let v = null;
  try { v = new URLSearchParams(search || '').get('framecards'); } catch (e) { v = null; }
  return FRAMECARDS.modes.includes(v) ? v : 'half';
}

/** Where a video's atlas is read: the knob's address, else the kit server's route, else null (no frame cards). */
export function framesBase(search, host = null) {
  let b = null;
  try { b = new URLSearchParams(search || '').get('framesbase'); } catch (e) { b = null; }
  if (b) return /\/$/.test(b) ? b : b + '/';
  let mode = null;
  try { mode = (host || domeHost()).mode; } catch (e) { mode = null; }
  return mode === 'kit' ? '/__cut/frames/' : null;
}

/** An index read from frames.json, checked: { count, cols, rows, cell, at } or null. Pure. */
export function checkIndex(j) {
  if (!j || typeof j !== 'object') return null;
  const count = j.count | 0, cols = j.cols | 0, rows = j.rows | 0;
  if (count < 1 || cols < 1 || rows < 1 || cols * rows < count || !Array.isArray(j.at) || j.at.length !== count) return null;
  const at = j.at.map(Number);
  for (let i = 0; i < count; i++) if (!Number.isFinite(at[i]) || (i && at[i] < at[i - 1])) return null;
  return { count, cols, rows, cell: Number(j.cell) || 0, at };
}

/** The source rectangle [sx, sy, sw, sh] of cell i in an atlas of imgW x imgH, cover-cropped to the card's aspect. Pure. */
export function cellRect(i, index, imgW, imgH, aspect = 0.75, out = [0, 0, 0, 0]) {
  const cw = imgW / index.cols, ch = imgH / index.rows;
  let sx = (i % index.cols) * cw, sy = Math.floor(i / index.cols) * ch, sw = cw, sh = ch;
  const have = cw / Math.max(1, ch);
  if (have > aspect + 1e-3) { const w = ch * aspect; sx += (cw - w) / 2; sw = w; }
  else if (have < aspect - 1e-3) { const h = cw / aspect; sy += (ch - h) * 0.35; sh = h; }
  out[0] = sx; out[1] = sy; out[2] = sw; out[3] = sh;
  return out;
}

/** Is cell i a memory at video time now: shown at least pastS ago, and (with cuts) a strong cut since. Pure. */
export function isMemory(at, i, now, cuts = null, F = FRAMECARDS) {
  const t = at[i];
  if (!(t <= now - F.pastS)) return false;
  if (!Array.isArray(cuts) || !cuts.length) return true;
  for (const c of cuts) {
    const ct = Array.isArray(c) ? c[0] : NaN;
    if (ct > t && ct <= now - F.cutPastS && Number(c[1]) >= F.strongCut) return true;
  }
  return false;
}

/**
 * The cell to wear next at video time now: a memory, not in `busy` (a Set of cells on cards or ready), worn least
 * (`worn`, counts per cell), then the newest. -1 when none. Pure.
 */
export function pickFrame(at, now, worn, busy = null, cuts = null, F = FRAMECARDS) {
  let best = -1;
  for (let i = 0; i < at.length; i++) {
    if (busy && busy.has(i)) continue;
    if (!isMemory(at, i, now, cuts, F)) continue;
    if (best < 0 || worn[i] < worn[best] || (worn[i] === worn[best] && at[i] > at[best])) best = i;
  }
  return best;
}

/**
 * The atlas of the playing video. load(id) reads it (a later load wins); ready says whether it can be drawn.
 * -> { load(id), ready, id, index, bitmap, worn, why, dispose() }
 */
export function createFrameAtlas({ base = null, fetchImpl = null, decode = null } = {}) {
  const f = fetchImpl || (typeof fetch === 'function' ? fetch : null);
  const dec = decode || ((blob) => createImageBitmap(blob));
  const A = { id: null, index: null, bitmap: null, worn: null, why: 'none', loads: 0, get ready() { return !!(A.bitmap && A.index); } };
  let gen = 0;
  function drop() {
    if (A.bitmap) { try { A.bitmap.close(); } catch (e) { /* ignore */ } }
    A.bitmap = null; A.index = null; A.worn = null;
  }
  A.load = async (id) => {
    const mine = ++gen;
    drop();
    A.id = id == null ? null : String(id);
    if (!A.id || !isId(A.id)) { A.why = 'no id'; return false; }
    if (!base || !f) { A.why = 'no route'; return false; }
    A.why = 'loading'; A.loads++;
    try {
      const rj = await f(base + encodeURIComponent(A.id) + '.json', { cache: 'no-cache' });
      if (mine !== gen) return false;
      if (!rj.ok) { A.why = 'no atlas (' + rj.status + ')'; return false; }
      const index = checkIndex(await rj.json());
      if (mine !== gen) return false;
      if (!index) { A.why = 'bad index'; return false; }
      const ri = await f(base + encodeURIComponent(A.id) + '.jpg', { cache: 'no-cache' });
      if (mine !== gen) return false;
      if (!ri.ok) { A.why = 'no atlas image (' + ri.status + ')'; return false; }
      const bmp = await dec(await ri.blob());
      if (mine !== gen) { try { bmp.close(); } catch (e) { /* ignore */ } return false; }
      if (!bmp || bmp.width > FRAMECARDS.maxPx || bmp.height > FRAMECARDS.maxPx || bmp.width < index.cols || bmp.height < index.rows) {
        try { if (bmp) bmp.close(); } catch (e) { /* ignore */ }
        A.why = 'atlas too large or too small'; return false;
      }
      A.index = index; A.bitmap = bmp; A.worn = new Uint16Array(index.count); A.why = 'ready';
      return true;
    } catch (e) {
      if (mine === gen) A.why = 'error: ' + String(e && e.message || e);
      return false;
    }
  };
  A.dispose = () => { gen++; drop(); A.why = 'disposed'; };
  return A;
}
