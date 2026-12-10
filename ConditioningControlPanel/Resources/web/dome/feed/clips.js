/* ============================================================================
 * dome/feed/clips.js - what counts as a real clip, and which clip the watched
 * tile takes next (lane A, wave 3). Pure: no DOM and no three.js, so the node
 * tests import it bare.
 *
 * The owner, after wave 2: "i've noticed 0 videos, only stills and gifs, we
 * should have always videos on the ones we are focussing on". The dome dealt
 * plenty of video items, but most were LOOPS: the kit pool keeps three kinds
 * apart (stills, loops and clips, serve-dtrh.mjs fill()), and on the page a
 * Scrolller loop carries "loop:" in its manifest name while a clip does not.
 * The clip tenant alternates Scrolller's VIDEO and GIF filters, so half of the
 * "clips" are GIF pages served as short silent mp4s, and Scrolller's own
 * hasAudio never reaches the page (the kit drops it). So the page reads each
 * clip's head itself: one small Range request of the file's first bytes (and
 * a second at the movie box when the file keeps it at the end), parsed here in
 * memory for the movie's length and for a sound track. Nothing is stored.
 *
 * A real clip is a video that is not a loop and either has a sound track and
 * runs at least CLIP.audioMinS, or runs at least CLIP.minS. The watched tile
 * takes the best real clip it has not shown lately: sound first, then length
 * up to CLIP.longS, a tie broken by the caller's random draw. A pool that holds
 * no real clip at all falls back to the longest video whose length is known.
 * ==========================================================================*/

export const CLIP = Object.freeze({
  minS: 12,             // a silent video this long is a clip
  audioMinS: 5,         // a video with a sound track this long is a clip
  longS: 90,            // length counts up to here in the ranking
  recentS: 180,         // a clip shown this recently ranks last
  headBytes: 65536,     // the first read of a file
  moovBytes: 262144,    // the second read, at the movie box, when the first had none
  scoutConcurrency: 2,
});

const u32 = (b, o) => ((b[o] << 24) >>> 0) + (b[o + 1] << 16) + (b[o + 2] << 8) + b[o + 3];
const u64 = (b, o) => u32(b, o) * 4294967296 + u32(b, o + 4);
const fourcc = (b, o) => String.fromCharCode(b[o], b[o + 1], b[o + 2], b[o + 3]);

/** The boxes between start and end of b: [{ type, at, head, size }]; size is clipped to what b holds. */
export function boxes(b, start, end) {
  const out = [];
  let p = start;
  while (p + 8 <= end) {
    let size = u32(b, p);
    const type = fourcc(b, p + 4);
    let head = 8;
    if (size === 1) { if (p + 16 > end) break; size = u64(b, p + 8); head = 16; }
    else if (size === 0) size = end - p;
    if (size < head) break;
    out.push({ type, at: p, head, size });
    p += size;
  }
  return out;
}

function readMoov(b, start, end, info) {
  const tracks = [];
  let movieScale = 0, movieDur = 0, fragDur = 0;
  for (const x of boxes(b, start, end)) {
    const s = x.at + x.head, e = Math.min(end, x.at + x.size);
    if (x.type === 'mvhd' && s + 32 <= e) {
      const v = b[s];
      if (v === 1) { movieScale = u32(b, s + 20); movieDur = u64(b, s + 24); }
      else { movieScale = u32(b, s + 12); movieDur = u32(b, s + 16); }
    } else if (x.type === 'mvex') {
      for (const y of boxes(b, s, e)) {
        const ys = y.at + y.head;
        if (y.type === 'mehd' && ys + 8 <= e) fragDur = b[ys] === 1 ? u64(b, ys + 4) : u32(b, ys + 4);
      }
    } else if (x.type === 'trak') {
      const t = { handler: '', scale: 0, dur: 0 };
      for (const y of boxes(b, s, e)) {
        if (y.type !== 'mdia') continue;
        const ms = y.at + y.head, me = Math.min(e, y.at + y.size);
        for (const z of boxes(b, ms, me)) {
          const zs = z.at + z.head;
          if (z.type === 'hdlr' && zs + 12 <= me) t.handler = fourcc(b, zs + 8);
          else if (z.type === 'mdhd' && zs + 24 <= me) {
            if (b[zs] === 1) { t.scale = u32(b, zs + 20); t.dur = u64(b, zs + 24); }
            else { t.scale = u32(b, zs + 12); t.dur = u32(b, zs + 16); }
          }
        }
      }
      tracks.push(t);
    }
  }
  let d = movieScale > 0 && movieDur > 0 && movieDur < 0xffffffff ? movieDur / movieScale : 0;
  if (!(d > 0) && movieScale > 0 && fragDur > 0) d = fragDur / movieScale;
  if (!(d > 0)) for (const t of tracks) if (t.scale > 0 && t.dur > 0 && t.dur < 0xffffffff) d = Math.max(d, t.dur / t.scale);
  info.durationSec = d > 0 && isFinite(d) ? d : 0;
  info.hasAudio = tracks.some((t) => t.handler === 'soun');
  info.hasVideo = tracks.some((t) => t.handler === 'vide');
  info.tracks = tracks.length;
}

/**
 * Read an mp4's head: `b` holds the file's bytes from `offset` on. Returns
 *   { found: true, complete, durationSec, hasAudio, hasVideo, tracks }   the movie box was in b (complete: wholly)
 *   { found: false, moovAt }                                             it starts at moovAt, past b
 *   null                                                                  not an mp4 (or nothing to go on)
 */
export function parseMp4Head(b, offset = 0) {
  if (!b || b.length < 8) return null;
  const list = boxes(b, 0, b.length);
  if (!list.length) return null;
  if (offset === 0 && list[0].type !== 'ftyp' && list[0].type !== 'moov' && list[0].type !== 'free' && list[0].type !== 'styp') return null;
  for (const x of list) {
    if (x.type !== 'moov') continue;
    const end = Math.min(b.length, x.at + x.size);
    const info = { found: true, complete: x.at + x.size <= b.length };
    readMoov(b, x.at + x.head, end, info);
    return info;
  }
  const last = list[list.length - 1];
  const next = last.at + last.size;
  return { found: false, moovAt: offset + next };
}

// ---- WebM (EBML): Segment > Info (TimecodeScale, Duration) and Tracks > TrackEntry > TrackType ----
const EBML_ID = 0x1a45dfa3, SEGMENT = 0x18538067, INFO = 0x1549a966, TRACKS = 0x1654ae6b, CLUSTER = 0x1f43b675;
const TRACK_ENTRY = 0xae, TRACK_TYPE = 0x83, TIMECODE_SCALE = 0x2ad7b1, DURATION = 0x4489;

/** An EBML element head at o: { id, size (-1 when unknown), data } or null past the end. */
function ebmlHead(b, o, end) {
  if (o >= end) return null;
  const first = b[o];
  let n = 1;
  while (n <= 4 && !(first & (0x80 >> (n - 1)))) n++;
  if (n > 4 || o + n > end) return null;
  let id = 0;
  for (let k = 0; k < n; k++) id = id * 256 + b[o + k];
  const s0 = b[o + n];
  if (o + n >= end) return null;
  let m = 1;
  while (m <= 8 && !(s0 & (0x80 >> (m - 1)))) m++;
  if (m > 8 || o + n + m > end) return null;
  let size = s0 & (0xff >> m), allOnes = size === (0xff >> m);
  for (let k = 1; k < m; k++) { const v = b[o + n + k]; size = size * 256 + v; if (v !== 0xff) allOnes = false; }
  return { id, size: allOnes ? -1 : size, data: o + n + m };
}
function ebmlUint(b, o, len) { let v = 0; for (let k = 0; k < len; k++) v = v * 256 + b[o + k]; return v; }
function ebmlFloat(b, o, len) {
  const dv = new DataView(b.buffer, b.byteOffset + o, len);
  return len === 4 ? dv.getFloat32(0) : len === 8 ? dv.getFloat64(0) : 0;
}

/** Read a WebM head (the file's first bytes): { found, complete, durationSec, hasAudio, hasVideo, tracks } or null. */
export function parseWebmHead(b) {
  if (!b || b.length < 8) return null;
  const top = ebmlHead(b, 0, b.length);
  if (!top || top.id !== EBML_ID || top.size < 0) return null;
  const seg = ebmlHead(b, top.data + top.size, b.length);
  if (!seg || seg.id !== SEGMENT) return null;
  const end = seg.size < 0 ? b.length : Math.min(b.length, seg.data + seg.size);
  let scale = 1000000, dur = 0, sawInfo = false, sawTracks = false;
  const types = [];
  let o = seg.data;
  while (o < end) {
    const e = ebmlHead(b, o, end);
    if (!e || e.id === CLUSTER) break;
    const eEnd = e.size < 0 ? end : e.data + e.size;
    if (e.id === INFO) {
      sawInfo = true;
      for (let p = e.data; p < Math.min(eEnd, end);) {
        const c = ebmlHead(b, p, Math.min(eEnd, end));
        if (!c || c.size < 0) break;
        if (c.id === TIMECODE_SCALE && c.size <= 8) scale = ebmlUint(b, c.data, c.size) || scale;
        else if (c.id === DURATION && c.data + c.size <= end) dur = ebmlFloat(b, c.data, c.size);
        p = c.data + c.size;
      }
    } else if (e.id === TRACKS) {
      sawTracks = true;
      for (let p = e.data; p < Math.min(eEnd, end);) {
        const t = ebmlHead(b, p, Math.min(eEnd, end));
        if (!t || t.size < 0) break;
        if (t.id === TRACK_ENTRY) {
          for (let q = t.data; q < Math.min(t.data + t.size, end);) {
            const c = ebmlHead(b, q, Math.min(t.data + t.size, end));
            if (!c || c.size < 0) break;
            if (c.id === TRACK_TYPE && c.size <= 8) types.push(ebmlUint(b, c.data, c.size));
            q = c.data + c.size;
          }
        }
        p = t.data + t.size;
      }
    }
    if (e.size < 0) break;
    o = eEnd;
  }
  if (!sawInfo && !sawTracks) return null;
  const d = dur > 0 ? (dur * scale) / 1e9 : 0;
  return { found: true, complete: sawInfo && sawTracks, durationSec: d > 0 && isFinite(d) ? d : 0,
    hasAudio: sawTracks ? types.includes(2) : null, hasVideo: types.includes(1), tracks: types.length };
}

/** Either container: a WebM head when the bytes start with the EBML magic, else an mp4 head. */
export function parseHead(b, offset = 0) {
  if (offset === 0 && b && b.length >= 4 && ebmlUint(b, 0, 4) === EBML_ID) return parseWebmHead(b);
  return parseMp4Head(b, offset);
}

/**
 * 'clip' | 'loop' | 'unknown' for what is known of a video: { loop, durationSec, hasAudio }. What was read
 * from the file wins over the kit's kind: its "loops" are often a minute long with sound (a Scrolller GIF
 * page is a short video), so the tag only decides while nothing has been read.
 */
export function clipClass({ loop = false, durationSec = 0, hasAudio = null } = {}) {
  const d = durationSec > 0 ? durationSec : 0;
  if (hasAudio === true && d >= CLIP.audioMinS) return 'clip';
  if (d >= CLIP.minS) return 'clip';
  if (d > 0 || loop) return 'loop';
  return 'unknown';
}

/** How much the watched tile wants this clip: sound first, then length, a recent showing last. */
export function clipScore({ durationSec = 0, hasAudio = null } = {}, { shownAt = -Infinity, now = 0, jitter = 0 } = {}) {
  let s = (hasAudio === true ? 2 : 0) + Math.min(CLIP.longS, Math.max(0, durationSec)) / (CLIP.longS / 2);
  if (now - shownAt < CLIP.recentS) s -= 10;
  return s + 0.25 * jitter;
}

/**
 * The clip the watched tile takes next. cands: [{ id, loop, durationSec, hasAudio, shownAt }];
 * exclude: ids on the dome or held already; rng() in [0, 1). Returns { id, fallback } or null.
 * fallback is true when no real clip was there and the longest known video stands in.
 */
export function nextClip(cands, { exclude = null, now = 0, rng = Math.random } = {}) {
  let best = null, bestS = -Infinity;
  let long = null, longD = 0;
  for (const c of cands) {
    if (!c || (exclude && exclude.has(c.id))) continue;
    if (clipClass(c) === 'clip') {
      const s = clipScore(c, { shownAt: c.shownAt == null ? -Infinity : c.shownAt, now, jitter: rng() });
      if (s > bestS) { bestS = s; best = c; }
    } else if (c.durationSec > longD) { longD = c.durationSec; long = c; }
  }
  if (best) return { id: best.id, fallback: false };
  if (long) return { id: long.id, fallback: true };
  return null;
}

/** Numbers for the probe: what the scouted pool holds. infos: iterable of { loop, durationSec, hasAudio }. */
export function poolCounts(infos) {
  const out = { videos: 0, scouted: 0, clips: 0, withAudio: 0, loops: 0, unknown: 0, longestS: 0 };
  for (const c of infos) {
    out.videos++;
    if (c.scouted) out.scouted++;
    const k = clipClass(c);
    if (k === 'clip') out.clips++; else if (k === 'loop') out.loops++; else out.unknown++;
    if (c.hasAudio === true) out.withAudio++;
    if (c.durationSec > out.longestS) out.longestS = Math.round(c.durationSec * 10) / 10;
  }
  return out;
}
