/* ============================================================================
 * dome/sound/lofi.js - the lo-fi layer (lane C point 2, family `lofi`).
 *
 * The 38 T&C lo-fi tracks of fuzz/assets/lofi/tracks.js, in list order from a
 * saved or random start, next and back, unplaced stereo into the mixer's lofi
 * bus. Two <audio> decks crossfade over LOFI.crossfadeS (2 s): the next track
 * starts on the idle deck that long before the playing one ends, and a press
 * of next or back crossfades the same way, so the bed never stops.
 *
 * Where the files come from (checked from node on 2026-12-06): 24 tracks ship
 * in the installed app (Resources/web/fuzz/assets/lofi/audio), which lane C's
 * kit wrapper serves read-only at /__lofi/<id>.mp3; the other 14 live only on
 * https://media.cclabs.app/tc/lofi/v1/<id>.mp3 (the base the desktop host
 * names in caps.media.lofi), which answers CORS with "*" and allows the Range
 * header. So every deck element is crossOrigin "anonymous" and is routed into
 * the Web Audio graph: the local copy is tried first, the remote one after a
 * load error, and a track that neither has is skipped.
 * ==========================================================================*/

import { remoteFile } from '../../fuzz/ui/media-base.js';

export const LOFI = Object.freeze({
  crossfadeS: 2,
  leadS: 0.2,                 // how much earlier than the crossfade the next deck is told to start
  tracksUrl: '/fuzz/assets/lofi/tracks.js',
  localBase: '/__lofi/',
  remoteBase: 'https://media.cclabs.app/tc/lofi/v1/',
  pauseAfterS: 0.6,           // a layer switched off pauses its decks once the mixer has faded it
});

/** tracks.js is a classic script that sets window.FUZZ_TRACKS to a JSON array; read the array without running it. */
export function parseTracks(text) {
  const s = String(text || '');
  const a = s.indexOf('[');
  const b = s.lastIndexOf(']');
  if (a < 0 || b <= a) return [];
  let list;
  try { list = JSON.parse(s.slice(a, b + 1)); } catch (e) { return []; }
  return (Array.isArray(list) ? list : [])
    .filter((t) => t && typeof t.id === 'string' && typeof t.src === 'string')
    .map((t) => ({ id: t.id, title: String(t.title || t.id), station: t.station || '', src: t.src, duration: Number(t.duration) || 0 }));
}

/** The urls to try for one track, local copy first. A track the host handed over (core/input.js) plays its url. */
export function urlsFor(track, { localBase = LOFI.localBase, remoteBase = LOFI.remoteBase } = {}) {
  if (track && typeof track.url === 'string' && track.url) return [track.url];
  const name = String(track.src || '').split('/').pop();
  const out = [];
  if (name && /^[\w.-]+$/.test(name)) out.push(localBase + name);
  const r = remoteFile(remoteBase, track.src);
  if (r) out.push(r);
  return out;
}

export const nextIndex = (i, dir, n) => (n > 0 ? (((i + (dir < 0 ? -1 : 1)) % n) + n) % n : 0);

/** The indices of the tracks on one station, in list order; every index when the station has none (or is null). */
export function stationRing(tracks, station) {
  const all = tracks.map((_, i) => i);
  if (!station) return all;
  const ring = all.filter((i) => tracks[i].station === station);
  return ring.length ? ring : all;
}

/** The next index after i inside a ring (i itself need not be in it: then the ring's first after it, or its first). */
export function nextInRing(ring, i, dir = 1) {
  if (!ring.length) return 0;
  const at = ring.indexOf(i);
  if (at >= 0) return ring[nextIndex(at, dir, ring.length)];
  if (dir < 0) { for (let k = ring.length - 1; k >= 0; k--) if (ring[k] < i) return ring[k]; return ring[ring.length - 1]; }
  for (const k of ring) if (k > i) return k;
  return ring[0];
}

/**
 * createLofi({ ctx, bus, tracks, startId?, station?, makeAudio?, onTrack? })
 * Returns { start(), stop(), step(dir), tick(dt), setOn(on), setStation(s), setTracks(list, s), current(), stats(),
 *   dispose() }.
 *
 * Wave 5, the station: the preset's station (tracks.js tags every track with one) is the ring the layer plays in,
 * in list order from a random start, and rolls on inside it. A step by hand (the menu's left and right) walks the
 * whole list and leaves the ring: the hand's choice stands, rolling on through the whole list, until the next
 * setStation (the next pick). A saved track that is not on the station starts the layer in that hand mode.
 */
export function createLofi({ ctx, bus, tracks: tracksIn, startId = null, station = null, makeAudio = () => new Audio(), onTrack = null, rand = Math.random }) {
  let tracks = tracksIn.slice();
  let n = tracks.length;
  let stationNow = station || null;
  let ring = stationRing(tracks, stationNow);
  let byHand = false;
  let index = tracks.findIndex((t) => t.id === startId);
  if (index < 0) index = ring.length ? ring[Math.floor(rand() * ring.length)] : 0;
  else if (!ring.includes(index)) byHand = true;   // he chose it by hand last time: it stands
  const decks = [0, 1].map(() => {
    const el = makeAudio();
    el.preload = 'auto';
    el.crossOrigin = 'anonymous';
    let src = null;
    try { src = ctx.createMediaElementSource(el); } catch (e) { src = null; }
    const gain = ctx.createGain();
    gain.gain.value = 0;
    if (src) src.connect(gain);
    gain.connect(bus);
    return { el, src, gain, trackIndex: -1, tries: [], loading: false };
  });
  let active = -1;
  let on = false;
  let advancing = false;
  let pauseTimer = 0;
  const counts = { started: 0, crossfades: 0, failed: 0, remote: 0, local: 0, stations: 0 };

  function ramp(param, to, sec) {
    const t = ctx.currentTime || 0;
    try { param.cancelScheduledValues(t); param.setValueAtTime(param.value, t); param.linearRampToValueAtTime(to, t + sec); }
    catch (e) { param.value = to; }
  }

  function load(deck, i, tries) {
    deck.trackIndex = i;
    deck.tries = tries;
    deck.loading = true;
    const url = tries.shift();
    if (!url) { deck.loading = false; counts.failed++; return false; }
    if (url.startsWith(LOFI.localBase)) counts.local++; else counts.remote++;
    deck.el.src = url;
    const p = deck.el.play();
    if (p && typeof p.then === 'function') p.then(() => { deck.loading = false; }).catch(() => {});
    return true;
  }

  for (const deck of decks) {
    const el = deck.el;
    const onErr = () => {
      if (deck.tries.length) { load(deck, deck.trackIndex, deck.tries); return; }
      counts.failed++;
      deck.loading = false;
      if (decks[active] === deck && on) { advancing = false; play(after(deck.trackIndex)); }
    };
    if (typeof el.addEventListener === 'function') {
      el.addEventListener('error', onErr);
      el.addEventListener('ended', () => { if (decks[active] === deck && on && !advancing) play(after(index)); });
    }
  }

  /** The track that rolls on after i: the next on the station, or the next in the whole list once the hand chose. */
  function after(i) { return byHand ? nextIndex(i, 1, n) : nextInRing(ring, i, 1); }

  /** Crossfade to track i on the idle deck. */
  function play(i) {
    if (!n) return;
    index = i;
    const prev = active >= 0 ? decks[active] : null;
    active = active === 0 ? 1 : 0;
    const deck = decks[active];
    try { deck.el.pause(); } catch (e) { /* ignore */ }
    deck.gain.gain.value = 0;
    load(deck, i, urlsFor(tracks[i]));
    ramp(deck.gain.gain, 1, LOFI.crossfadeS);
    if (prev) {
      ramp(prev.gain.gain, 0, LOFI.crossfadeS);
      const el = prev.el;
      setTimeout(() => { if (decks[active] !== prev) { try { el.pause(); } catch (e) { /* ignore */ } } }, (LOFI.crossfadeS + 0.2) * 1000);
      counts.crossfades++;
    }
    counts.started++;
    advancing = false;
    if (onTrack) { try { onTrack(tracks[i]); } catch (e) { /* ignore */ } }
  }

  function tick(dt) {
    if (pauseTimer > 0) {
      pauseTimer -= Math.max(0, Number(dt) || 0);
      if (pauseTimer <= 0 && !on) for (const d of decks) { try { d.el.pause(); } catch (e) { /* ignore */ } }
    }
    if (!on || active < 0 || advancing) return;
    const el = decks[active].el;
    const dur = Number(el.duration);
    if (dur > LOFI.crossfadeS * 2 && Number.isFinite(dur) && el.currentTime >= dur - LOFI.crossfadeS - LOFI.leadS) {
      advancing = true;
      play(after(index));
    }
  }

  /** The preset's station (wave 5): the ring the layer plays in from now; the hand's choice is let go. A track
   *  already on the station keeps playing; otherwise a random one of the station crossfades in (when on). */
  function setStation(s) {
    stationNow = s || null;
    ring = stationRing(tracks, stationNow);
    byHand = false;
    counts.stations++;
    if (ring.includes(index) && active >= 0) return tracks[index] || null;
    const i = ring.length ? ring[Math.floor(rand() * ring.length)] : 0;
    if (on && active >= 0) play(i); else index = i;
    return tracks[index] || null;
  }

  /** The host's own list (core/input.js audio.tracks) in place of tracks.js, then the station as setStation. */
  function setTracks(list, s = stationNow) {
    if (!Array.isArray(list) || !list.length) return null;
    tracks = list.slice();
    n = tracks.length;
    stationNow = s || null;
    ring = stationRing(tracks, stationNow);
    byHand = false;
    counts.stations++;
    const i = ring[Math.floor(rand() * ring.length)];
    if (on && active >= 0) play(i); else index = i;   // the old list's track never plays on under a new list's index
    return tracks[index] || null;
  }

  function setOn(v) {
    on = !!v;
    if (on) {
      pauseTimer = 0;
      if (active < 0) play(index);
      else { const d = decks[active]; const p = d.el.play && d.el.play(); if (p && p.catch) p.catch(() => {}); }
    } else pauseTimer = LOFI.pauseAfterS;
  }

  return {
    start: () => setOn(true),
    stop: () => setOn(false),
    setOn,
    step(dir) { if (!n) return null; byHand = true; play(nextIndex(index, dir, n)); if (!on) setOn(true); return tracks[index]; },
    tick, setStation, setTracks,
    current: () => tracks[index] || null,
    get index() { return index; },
    get station() { return stationNow; },
    get byHand() { return byHand; },
    decks,
    stats: () => ({ on, index, id: tracks[index] ? tracks[index].id : null, active, tracks: n, station: stationNow, ring: ring.length, byHand, ...counts,
      playing: active >= 0 ? !decks[active].el.paused : false, src: active >= 0 ? (String(decks[active].el.src || '').includes(LOFI.localBase) ? 'local' : 'remote') : null }),
    dispose() {
      for (const d of decks) {
        try { d.el.pause(); d.el.removeAttribute('src'); d.el.load && d.el.load(); } catch (e) { /* ignore */ }
        try { if (d.src) d.src.disconnect(); d.gain.disconnect(); } catch (e) { /* ignore */ }
      }
    },
  };
}
