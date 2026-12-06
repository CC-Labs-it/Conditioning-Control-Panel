/* ============================================================================
 * webhost/packMusic.js - the chosen niche pack's lo-fi station under the fall
 * (VR wave 10, lane S).
 *
 * The lo-fi radio lives on Cloudflare R2: RADIO_URL lists every track with its
 * `playlist` (the station) and its `url` on the same bucket. Nothing of it is
 * copied into the game or the website: one plain <audio> element streams the
 * station's tracks from the bucket, shuffled, one after another. A plain element
 * needs no CORS to play (the bucket does answer `Access-Control-Allow-Origin: *`,
 * which the list's fetch needs), and it is not routed through Web Audio, so the
 * biome muffle and the headset's placed sound do not touch it: it is a flat bed.
 *
 * When it plays: from the first run that starts after the player has touched the
 * page (a browser refuses sound before that; Enter VR and FALL IN are touches),
 * through the Warren between runs, until the headset session ends or the page
 * goes away. A pack chosen later takes its station at the next run.
 *
 * How loud: the `music` slider (0 to 1, MUSIC_RANGE, registered by packSound.js
 * through engine/xr/switches.js) times the app's master volume, times
 * MUSIC_TRIM, so at the defaults (0.35, master 32) the element plays at 0.067,
 * under the stingers (master x scale, about 0.19) and far under the drift voice
 * (0.85 on the Web Audio bus). While a drift line or the Cheshire speaks it sits
 * at DUCK_VOICE of that, and for STINGER_HOLD_MS after a stinger at DUCK_STINGER;
 * every change eases over EASE_MS. A slider at 0 is off: nothing is fetched,
 * the element is emptied.
 *
 * Station fallback: a station with no track on the bucket today plays trance;
 * if trance has none either, the music stays silent.
 *
 * Only ever imported by webhost/packSound.js and its tests; the desktop app
 * never runs a line of it. Debug: window.__dtrhPackSound.state().music.
 * ==========================================================================*/

export const RADIO_URL = 'https://media.cclabs.app/radio/radio.json';
/** Only tracks on this bucket path play (the list itself is trusted no further than that). */
export const TRACK_PREFIX = 'https://media.cclabs.app/radio/';
export const FALLBACK_STATION = 'trance';
export const MUSIC_RANGE = Object.freeze({ min: 0, max: 1, step: 0.05, fallback: 0.35, label: 'music' });
export const MUSIC_TRIM = 0.6;
export const DUCK_VOICE = 0.45;
export const DUCK_STINGER = 0.6;
export const STINGER_HOLD_MS = 1500;
export const EASE_MS = 400;
export const TICK_MS = 100;
export const RETRY_MS = 1500;
const DEFAULT_MASTER = 32;

function playable(t) {
  return !!(t && typeof t.url === 'string' && t.url.startsWith(TRACK_PREFIX) && /\.mp3$/i.test(t.url)
    && typeof t.playlist === 'string');
}

/** The tracks one station plays from a radio list: { station, tracks, fellBack } (station null = silence). */
export function stationTracks(radio, station) {
  const list = radio && Array.isArray(radio.tracks) ? radio.tracks.filter(playable) : [];
  const of = (s) => list.filter((t) => t.playlist === s);
  const want = typeof station === 'string' && station ? station : FALLBACK_STATION;
  const own = of(want);
  if (own.length) return { station: want, tracks: own, fellBack: false };
  const fb = want === FALLBACK_STATION ? [] : of(FALLBACK_STATION);
  if (fb.length) return { station: FALLBACK_STATION, tracks: fb, fellBack: true };
  return { station: null, tracks: [], fellBack: want !== FALLBACK_STATION };
}

/** Station by station: how many tracks the list holds and which station actually plays. */
export function stationReport(radio, stations) {
  return stations.map((s) => {
    const r = stationTracks(radio, s);
    const live = radio && Array.isArray(radio.tracks) ? radio.tracks.filter((t) => playable(t) && t.playlist === s).length : 0;
    return { station: s, live, plays: r.station, fellBack: r.fellBack };
  });
}

/** A shuffled play order of n tracks; the first is never `avoidFirst` when there is a choice. */
export function shuffleOrder(n, rand = Math.random, avoidFirst = -1) {
  const a = Array.from({ length: n }, (_, i) => i);
  for (let i = n - 1; i > 0; i--) {
    const j = Math.floor(rand() * (i + 1));
    const t = a[i]; a[i] = a[j]; a[j] = t;
  }
  if (n > 1 && a[0] === avoidFirst) { const t = a[0]; a[0] = a[1]; a[1] = t; }
  return a;
}

/** The element's volume for one moment. */
export function musicLevel({ slider, master = DEFAULT_MASTER, speaking = false, stingerAgoMs = Infinity, muted = false }) {
  const s = Number(slider);
  if (muted || !(s > 0)) return 0;
  const m = Number.isFinite(Number(master)) ? Math.min(100, Math.max(0, Number(master))) / 100 : DEFAULT_MASTER / 100;
  let v = Math.min(1, s) * m * MUSIC_TRIM;
  if (speaking) v *= DUCK_VOICE;
  else if (stingerAgoMs < STINGER_HOLD_MS) v *= DUCK_STINGER;
  return Math.min(1, Math.max(0, v));
}

/**
 * createPackMusic(deps) -> { runStarted(), sessionEnded(), stop(why), stinger(), setSlider(v), tick(), state() }
 *   fetchImpl(url)   the list's fetch (only ever RADIO_URL)
 *   makeAudio()      a fresh <audio> element (one, made on first play)
 *   station()        the station id of the pack in force
 *   slider()         the music slider's live value
 *   master()         the app's master volume, 0..100
 *   speaking()       a drift line or the Cheshire is speaking
 *   muted()          the page's master mute
 *   hidden()         the page is hidden
 *   now(), rand(), setInterval/clearInterval/setTimeout/clearTimeout, record(kind, data)
 */
export function createPackMusic({
  fetchImpl = (typeof fetch === 'function' ? (u) => fetch(u) : null),
  makeAudio = () => (typeof Audio === 'function' ? new Audio() : null),
  station = () => FALLBACK_STATION,
  slider = () => MUSIC_RANGE.fallback,
  master = () => DEFAULT_MASTER,
  speaking = () => false,
  muted = () => false,
  hidden = () => false,
  now = () => (typeof performance !== 'undefined' ? performance.now() : Date.now()),
  rand = Math.random,
  timers = {
    setInterval: (f, ms) => setInterval(f, ms), clearInterval: (h) => clearInterval(h),
    setTimeout: (f, ms) => setTimeout(f, ms), clearTimeout: (h) => clearTimeout(h),
  },
  record = () => {},
} = {}) {
  let radio = null;          // the parsed list, once fetched
  let radioAsk = null;       // the in-flight fetch
  let el = null;
  let active = false;        // a run started in this session and the session has not ended
  let playing = null;        // { station, tracks, order, at, fellBack }
  let level = 0;
  let lastStinger = -Infinity;
  let ticker = null;
  let retry = null;
  let errors = 0;
  let lastIndex = -1;
  const st = { fetches: 0, started: 0, tracks: [], errors: 0, stops: [] };

  function loadRadio() {
    if (radio) return Promise.resolve(radio);
    if (radioAsk) return radioAsk;
    if (!fetchImpl) return Promise.resolve(null);
    st.fetches++;
    radioAsk = Promise.resolve()
      .then(() => fetchImpl(RADIO_URL))
      .then((r) => (r && r.ok ? r.json() : null))
      .then((j) => { radio = j && Array.isArray(j.tracks) ? j : null; radioAsk = null; return radio; })
      .catch(() => { radioAsk = null; return null; });
    return radioAsk;
  }

  function element() {
    if (el) return el;
    el = makeAudio();
    if (!el) return null;
    try { el.preload = 'auto'; el.volume = 0; } catch (e) { /* ignore */ }
    el.addEventListener('ended', () => next());
    el.addEventListener('error', () => {
      if (!playing || !el.getAttribute || !el.getAttribute('src')) return;
      errors++; st.errors++;
      record('music-error', { station: playing.station, errors });
      if (errors >= playing.tracks.length) { stop('every track failed'); return; }
      clearRetry();
      retry = timers.setTimeout(() => { retry = null; next(); }, RETRY_MS);
    });
    return el;
  }

  function clearRetry() { if (retry != null) { timers.clearTimeout(retry); retry = null; } }

  function setTrack() {
    const e = element();
    if (!e || !playing) return;
    const t = playing.tracks[playing.order[playing.at]];
    lastIndex = playing.order[playing.at];
    try {
      e.src = t.url;
      const p = e.play();
      if (p && typeof p.catch === 'function') p.catch(() => record('music-play-refused', { id: t.id || null }));
    } catch (err) { /* the error event takes it */ }
    st.tracks.push(t.id || t.url);
    if (st.tracks.length > 50) st.tracks.splice(0, st.tracks.length - 50);
    record('music-track', { station: playing.station, id: t.id || null, fellBack: playing.fellBack });
  }

  function next() {
    if (!playing || !active) return;
    playing.at++;
    if (playing.at >= playing.order.length) {
      playing.order = shuffleOrder(playing.tracks.length, rand, lastIndex);
      playing.at = 0;
    }
    setTrack();
  }

  function ensureTicker() {
    if (ticker != null) return;
    ticker = timers.setInterval(tick, TICK_MS);
  }

  /** One level step: ease toward the moment's target; pause while the page is hidden. */
  function tick() {
    if (!el || !playing) return;
    const target = musicLevel({ slider: slider(), master: master(), speaking: !!speaking(), stingerAgoMs: now() - lastStinger, muted: !!muted() });
    const k = 1 - Math.exp(-TICK_MS / EASE_MS);
    level += (target - level) * k;
    if (Math.abs(target - level) < 0.002) level = target;
    try { el.volume = Math.min(1, Math.max(0, level)); } catch (e) { /* ignore */ }
    try {
      if (hidden()) { if (!el.paused) el.pause(); }
      else if (el.paused && active && el.getAttribute && el.getAttribute('src')) { const p = el.play(); if (p && p.catch) p.catch(() => {}); }
    } catch (e) { /* ignore */ }
  }

  async function begin() {
    if (!(Number(slider()) > 0)) return false;
    const list = await loadRadio();
    if (!active || !(Number(slider()) > 0)) return false;
    const pick = stationTracks(list, station());
    if (!pick.station) { record('music-silent', { station: station(), why: list ? 'no track on the station or trance' : 'the list did not answer' }); return false; }
    if (playing && playing.station === pick.station && el && el.getAttribute && el.getAttribute('src')) return true;
    errors = 0;
    clearRetry();
    playing = { station: pick.station, tracks: pick.tracks, fellBack: pick.fellBack, order: shuffleOrder(pick.tracks.length, rand, lastIndex), at: 0 };
    st.started++;
    level = 0;
    ensureTicker();
    setTrack();
    return true;
  }

  function empty() {
    clearRetry();
    if (el) {
      try { el.pause(); } catch (e) { /* ignore */ }
      try { el.removeAttribute('src'); if (typeof el.load === 'function') el.load(); } catch (e) { /* ignore */ }
    }
    if (ticker != null) { timers.clearInterval(ticker); ticker = null; }
    playing = null;
    level = 0;
  }

  function stop(why) {
    const was = !!playing;
    active = false;
    empty();
    if (was) { st.stops.push(why || 'stop'); record('music-stop', { why: why || 'stop' }); }
  }

  return {
    /** A run started (the caller has made sure the player touched the page). */
    runStarted() { active = true; return begin(); },
    /** The headset session ended: the music stops with it, until the next run. */
    sessionEnded() { stop('session ended'); },
    stop,
    stinger() { lastStinger = now(); },
    setSlider(v) {
      if (!(Number(v) > 0)) { const keep = active; empty(); active = keep; return; }
      if (active && !playing) begin();
    },
    tick,
    state() {
      return {
        active, station: playing ? playing.station : null, fellBack: playing ? playing.fellBack : null,
        level: Math.round(level * 1000) / 1000, slider: slider(), src: el && el.getAttribute ? el.getAttribute('src') : null,
        paused: el ? !!el.paused : null, listed: radio ? radio.tracks.length : null,
        fetches: st.fetches, started: st.started, tracks: st.tracks.slice(), errors: st.errors, stops: st.stops.slice(),
      };
    },
  };
}
