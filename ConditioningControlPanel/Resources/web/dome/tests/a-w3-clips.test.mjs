// Lane A, wave 3: what counts as a real clip (read from the file's own head, an mp4 movie box or a WebM header),
// which clip the watched tile takes next, and what a watched tile needs.
import test from 'node:test';
import assert from 'node:assert/strict';
import { parseMp4Head, parseWebmHead, parseHead, clipClass, clipScore, nextClip, poolCounts, CLIP } from '../feed/clips.js';
import { elementHasAudio, itemsOf, createSoundWait, SOUND_WAIT_MS } from '../feed/media.js';
import { needOf, meltCut } from '../feed/dealer.js';

// ---- a tiny mp4 writer, enough for the boxes the reader looks at ----
const be32 = (v) => [(v >>> 24) & 255, (v >>> 16) & 255, (v >>> 8) & 255, v & 255];
const cc = (s) => [...s].map((c) => c.charCodeAt(0));
function box(type, ...parts) {
  const body = parts.flat();
  return [...be32(8 + body.length), ...cc(type), ...body];
}
const mvhd = (scale, dur) => box('mvhd', [0, 0, 0, 0], be32(0), be32(0), be32(scale), be32(dur), new Array(80).fill(0));
const mdhd = (scale, dur) => box('mdhd', [0, 0, 0, 0], be32(0), be32(0), be32(scale), be32(dur), new Array(4).fill(0));
const hdlr = (kind) => box('hdlr', [0, 0, 0, 0], be32(0), cc(kind), new Array(12).fill(0), [0]);
const trak = (kind, scale, dur) => box('trak', box('tkhd', new Array(84).fill(0)), box('mdia', mdhd(scale, dur), hdlr(kind)));
const ftyp = box('ftyp', cc('isom'), be32(512), cc('isomiso2avc1mp41'));
const u8 = (a) => Uint8Array.from(a);

test('an mp4 with its movie box first gives its length and its sound track', () => {
  const file = u8([...ftyp, ...box('moov', mvhd(1000, 45600), trak('vide', 15360, 700416), trak('soun', 44100, 2010960)), ...box('mdat', new Array(64).fill(7))]);
  const h = parseMp4Head(file, 0);
  assert.equal(h.found, true);
  assert.equal(h.complete, true);
  assert.ok(Math.abs(h.durationSec - 45.6) < 1e-6);
  assert.equal(h.hasAudio, true);
  assert.equal(h.hasVideo, true);
  assert.equal(h.tracks, 2);
  assert.deepEqual(parseHead(file, 0), h);
});

test('an mp4 without a sound track reads as silent, and one with no movie length takes its longest track', () => {
  const silent = u8([...ftyp, ...box('moov', mvhd(600, 3600), trak('vide', 600, 3600))]);
  assert.equal(parseMp4Head(silent).hasAudio, false);
  assert.equal(parseMp4Head(silent).durationSec, 6);
  const noMovieLen = u8([...ftyp, ...box('moov', mvhd(1000, 0), trak('vide', 30, 600), trak('soun', 48000, 960000))]);
  assert.equal(parseMp4Head(noMovieLen).durationSec, 20);
});

test('an mp4 that keeps its movie box at the end says where to read next, and the second read finds it', () => {
  const mdatBody = new Array(5000).fill(1);
  const moov = box('moov', mvhd(1000, 61000), trak('vide', 1000, 61000), trak('soun', 1000, 61000));
  const file = [...ftyp, ...box('mdat', mdatBody), ...moov];
  const head = u8(file.slice(0, 1024));   // the first read holds the ftyp and the start of the mdat only
  const first = parseMp4Head(head, 0);
  assert.equal(first.found, false);
  assert.equal(first.moovAt, ftyp.length + 8 + mdatBody.length);
  const second = parseHead(u8(file.slice(first.moovAt)), first.moovAt);
  assert.equal(second.found, true);
  assert.equal(second.durationSec, 61);
  assert.equal(second.hasAudio, true);
});

test('a cut-off movie box still yields what it holds, and bytes that are not an mp4 give nothing', () => {
  const moov = box('moov', mvhd(1000, 30000), trak('vide', 1000, 30000), trak('soun', 1000, 30000));
  const file = u8([...ftyp, ...moov].slice(0, ftyp.length + 8 + 108 + 20));
  const h = parseMp4Head(file);
  assert.equal(h.found, true);
  assert.equal(h.complete, false);
  assert.equal(h.durationSec, 30);
  assert.equal(parseMp4Head(u8(cc('<!DOCTYPE html><html>'))), null);
  assert.equal(parseMp4Head(u8([1, 2, 3])), null);
  assert.equal(parseHead(null), null);
});

// ---- a tiny WebM writer ----
const vsize = (n) => (n < 127 ? [0x80 | n] : [0x40 | (n >> 8), n & 255]);
const el = (id, payload) => [...id, ...vsize(payload.length), ...payload];
const f64 = (v) => { const b = new DataView(new ArrayBuffer(8)); b.setFloat64(0, v); return [...new Uint8Array(b.buffer)]; };
function webm(durMs, types) {
  const ebml = el([0x1a, 0x45, 0xdf, 0xa3], el([0x42, 0x82], cc('webm')));
  const info = el([0x15, 0x49, 0xa9, 0x66], [...el([0x2a, 0xd7, 0xb1], [0x0f, 0x42, 0x40]), ...el([0x44, 0x89], f64(durMs))]);
  const tracks = el([0x16, 0x54, 0xae, 0x6b], types.flatMap((t) => el([0xae], el([0x83], [t]))));
  const cluster = [0x1f, 0x43, 0xb6, 0x75, 0x01, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 9, 9, 9];
  return u8([...ebml, 0x18, 0x53, 0x80, 0x67, 0x01, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, ...info, ...tracks, ...cluster]);
}

test('a WebM head gives its length and whether a sound track is listed', () => {
  const a = parseWebmHead(webm(30500, [1, 2]));
  assert.equal(a.found, true);
  assert.ok(Math.abs(a.durationSec - 30.5) < 1e-9);
  assert.equal(a.hasAudio, true);
  assert.equal(a.hasVideo, true);
  const b = parseHead(webm(4200, [1]), 0);
  assert.equal(b.hasAudio, false);
  assert.ok(Math.abs(b.durationSec - 4.2) < 1e-9);
  assert.equal(parseWebmHead(u8(cc('not a webm at all'))), null);
});

test('a real clip has sound and some length, or a good length; what was read beats the kit\'s loop tag', () => {
  assert.equal(clipClass({ durationSec: 45, hasAudio: true }), 'clip');
  assert.equal(clipClass({ durationSec: CLIP.audioMinS, hasAudio: true }), 'clip');
  assert.equal(clipClass({ durationSec: CLIP.audioMinS - 0.1, hasAudio: true }), 'loop');
  assert.equal(clipClass({ durationSec: CLIP.minS, hasAudio: false }), 'clip');
  assert.equal(clipClass({ durationSec: 8.8, hasAudio: false }), 'loop');
  assert.equal(clipClass({ loop: true, durationSec: 60, hasAudio: true }), 'clip', 'a minute-long "loop" with sound is a clip');
  assert.equal(clipClass({ loop: true }), 'loop', 'nothing read yet: the tag decides');
  assert.equal(clipClass({}), 'unknown');
});

test('the next clip: sound first, then length, never one on the dome, a recent one last, the longest video when there is no clip', () => {
  const cands = [
    { id: 'a', durationSec: 60, hasAudio: false },
    { id: 'b', durationSec: 20, hasAudio: true },
    { id: 'c', durationSec: 8, hasAudio: false },
    { id: 'd', durationSec: 59, hasAudio: true },
  ];
  const r0 = () => 0;
  assert.deepEqual(nextClip(cands, { rng: r0 }), { id: 'd', fallback: false });
  assert.deepEqual(nextClip(cands, { rng: r0, exclude: new Set(['d']) }), { id: 'b', fallback: false });
  const recent = cands.map((c) => (c.id === 'd' ? { ...c, shownAt: 100 } : c));
  assert.equal(nextClip(recent, { rng: r0, now: 120 }).id, 'b');
  assert.equal(nextClip(recent, { rng: r0, now: 100 + CLIP.recentS + 1 }).id, 'd');
  // no real clip in the pool: the longest video stands in, and says so
  assert.deepEqual(nextClip([{ id: 'x', durationSec: 4 }, { id: 'y', durationSec: 9 }, { id: 'z', loop: true }], { rng: r0 }), { id: 'y', fallback: true });
  assert.equal(nextClip([], {}), null);
  assert.ok(clipScore({ durationSec: 10, hasAudio: true }) > clipScore({ durationSec: 90, hasAudio: false }));
});

test('the pool counts say how many real clips a pool holds', () => {
  const c = poolCounts([{ durationSec: 60, hasAudio: true, scouted: true }, { durationSec: 3, hasAudio: false, scouted: true }, { loop: true }, {}]);
  assert.deepEqual(c, { videos: 4, scouted: 2, clips: 1, withAudio: 1, loops: 2, unknown: 1, longestS: 60 });
});

test('the element tells sound only when it can', () => {
  assert.equal(elementHasAudio(null), null);
  assert.equal(elementHasAudio({ mozHasAudio: false }), false);
  assert.equal(elementHasAudio({ audioTracks: { length: 1 } }), true);
  assert.equal(elementHasAudio({ webkitAudioDecodedByteCount: 2048 }), true);
  assert.equal(elementHasAudio({ webkitAudioDecodedByteCount: 0, currentTime: 0.2, readyState: 4 }), null);
  assert.equal(elementHasAudio({ webkitAudioDecodedByteCount: 0, currentTime: 3, readyState: 4 }), false);
});

test('an element the sound lane is fading out is not paused or let go until its mark is gone, or the wait runs out', () => {
  const el = () => {
    const attrs = new Set();
    return { paused: false, attrs, pause() { this.paused = true; }, hasAttribute: (k) => attrs.has(k) };
  };
  let t = 0, waits = 0;
  const w = createSoundWait({ now: () => t, onWait: () => { waits++; } });
  // unmarked: at once
  const a = el(); let ranA = 0;
  w.whenQuiet(a, () => { ranA++; });
  w.pauseSoft(a);
  assert.equal(ranA, 1);
  assert.equal(a.paused, true);
  // marked fading: neither paused nor run until the mark goes
  const b = el(); b.attrs.add('data-dome-sound'); let ranB = 0;
  w.pauseSoft(b);
  w.whenQuiet(b, () => { ranB++; });
  assert.equal(b.paused, false);
  t = 300; w.step();
  assert.equal(ranB, 0);
  b.attrs.delete('data-dome-sound');
  t = 460; w.step();
  assert.equal(ranB, 1);
  assert.equal(waits, 1);
  // a mark that is never taken away holds the slot only so long
  const c = el(); c.attrs.add('data-dome-sound'); let ranC = 0;
  w.whenQuiet(c, () => { ranC++; });
  t += SOUND_WAIT_MS - 1; w.step();
  assert.equal(ranC, 0);
  t += 2; w.step();
  assert.equal(ranC, 1);
  assert.equal(w.waiting, 0);
  // dispose lets everything go at once
  const d = el(); d.attrs.add('data-dome-sound'); let ranD = 0;
  w.whenQuiet(d, () => { ranD++; });
  w.flush();
  assert.equal(ranD, 1);
});

test('a post the kit holds as a loop and as a clip is kept once, as a clip', () => {
  const url = 'https://cdn.example/a/b.mp4';   // a made-up address: the test needs any https url
  const items = itemsOf({ images: [], videos: [{ name: 'online100:loop:sub-1.mp4', url }, { name: 'online100:sub-1.mp4', url }] });
  assert.equal(items.length, 1);
  assert.equal(items[0].loop, false);
});

test('a watched tile plays its own clip when it shows a real one, and has one melted in otherwise', () => {
  const isClip = (c) => c.real === true;
  assert.equal(needOf(null, isClip), 'none');
  assert.equal(needOf({ kind: 'still' }, isClip), 'melt');
  assert.equal(needOf({ kind: 'gif' }, isClip), 'melt');
  assert.equal(needOf({ kind: 'video', real: false }, isClip), 'melt');
  assert.equal(needOf({ kind: 'video', real: true }, isClip), 'own');
  const cut = meltCut({ id: 'scrolller/x-1', remote: true }, 42);
  assert.equal(cut.melt, true);
  assert.equal(cut.segId, null, 'never scored as a feed view');
  assert.equal(cut.asset.domeKind, 'video');
  assert.equal(cut.asset.durationMs, 42000);
});
