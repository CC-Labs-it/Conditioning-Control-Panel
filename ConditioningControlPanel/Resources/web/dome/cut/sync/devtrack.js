/* ============================================================================
 * dome/cut/sync/devtrack.js - the sync lane running alone (lane SYNC).
 *
 *   ?devtrack=<local address>   a video served on this PC (127.0.0.1 or
 *                               localhost only, with a CORS header so the
 *                               picture and the sound can be read)
 *   &devid=<id>                 the level to load (else the digits of the file's
 *                               name: 113466.mp4 is level 113466)
 *   &devstart=<seconds>         start there (a probe's still of a later part)
 *
 * It stands in for the stream lane and does only what that lane's contract
 * says: a <video> (crossOrigin, playsInline, not looped), its sound through
 * createMediaElementSource into cut.audio.music, cut.setTrack(...) and
 * cut.setClock(...) with a smooth clock. The element's own time advances in
 * steps, so the clock anchors on each step and carries forward by real time
 * between them. Playback waits for a gesture when the browser asks for one.
 * It never runs when a stream lane owns the flow.
 * ==========================================================================*/

const LOCAL = new Set(['127.0.0.1', 'localhost', '[::1]']);

/** The dev track's address when it is a local one, else null. Pure (given the page's address). */
export function devTrackUrl(value, pageHref) {
  if (!value) return null;
  try {
    const u = new URL(value, pageHref);
    if (u.protocol !== 'http:' && u.protocol !== 'https:') return null;
    return LOCAL.has(u.hostname) ? u : null;
  } catch (e) { return null; }
}
/** The level id a dev track names: ?devid, else the last run of digits in its file name, else 'dev'. Pure. */
export function devTrackId(url, devid) {
  if (devid && /^[\w-]{1,40}$/.test(devid)) return devid;
  const name = (url.pathname.split('/').pop() || '').replace(/\.[a-z0-9]+$/i, '');
  const m = name.match(/(\d{3,})(?!.*\d)/);
  return m ? m[1] : 'dev';
}

/**
 * A smooth media clock (pure but for `now`): feed it the element's time each frame with step(mediaTime, paused,
 * rate); time() carries forward from the last step the element made, never more than MAX_CARRY_S past it.
 */
export const MAX_CARRY_S = 0.25;
export function createSmoothClock(now = () => performance.now()) {
  let media = 0, at = now(), paused = true, rate = 1;
  return {
    step(mediaTime, isPaused, playbackRate = 1) {
      if (mediaTime !== media || isPaused !== paused) { media = mediaTime; at = now(); }
      paused = isPaused; rate = playbackRate || 1;
    },
    time() {
      if (paused) return media;
      const carry = ((now() - at) / 1000) * rate;
      return media + (carry < 0 ? 0 : carry > MAX_CARRY_S ? MAX_CARRY_S : carry);
    },
  };
}

export function startDevTrack({ cut, params, xr, doc = document }) {
  const url = devTrackUrl(params.get('devtrack'), location.href);
  if (!url || cut.flowClaimed) return null;
  const id = devTrackId(url, params.get('devid'));
  const startAt = Math.max(0, Number(params.get('devstart')) || 0);
  const video = doc.createElement('video');
  video.crossOrigin = 'anonymous';
  video.playsInline = true;
  video.setAttribute('playsinline', '');
  video.loop = false;
  video.preload = 'auto';
  video.src = url.href;
  const clock = createSmoothClock();
  const st = { id, state: 'loading', plays: 0, error: null };
  let node = null, disposed = false;

  function tryPlay() {
    if (disposed || st.state === 'error') return;
    if (cut.audio) cut.audio.resume();
    const p = video.play();
    if (p && p.then) p.then(() => { st.state = 'playing'; st.plays++; }, () => { st.state = 'waiting for a gesture'; });
  }
  video.addEventListener('loadedmetadata', () => {
    if (disposed) return;
    try {
      const ctx = cut.audio && cut.audio.ctx;
      if (ctx && !node) { node = ctx.createMediaElementSource(video); node.connect(cut.audio.music); }
    } catch (e) { st.error = 'sound: ' + (e && e.message); }
    if (startAt > 0 && startAt < video.duration) video.currentTime = startAt;
    cut.setTrack({ id, title: 'dev track', pageUrl: null, duration: video.duration, capS: null, video, audio: node });
    cut.setClock(() => clock.time());
    tryPlay();
  }, { once: true });
  video.addEventListener('error', () => { st.state = 'error'; st.error = 'media error ' + (video.error && video.error.code); });
  video.addEventListener('ended', () => { st.state = 'ended'; });
  const wake = () => { if (video.paused && !video.ended && st.state !== 'loading') tryPlay(); };
  window.addEventListener('pointerdown', wake);
  window.addEventListener('keydown', wake);
  const offXr = xr && xr.on ? xr.on('start', wake) : null;

  return {
    video, state: st,
    frame() { clock.step(video.currentTime, video.paused || video.ended, video.playbackRate); },
    dispose() {
      disposed = true;
      window.removeEventListener('pointerdown', wake);
      window.removeEventListener('keydown', wake);
      if (offXr) offXr();
      try { video.pause(); video.removeAttribute('src'); video.load(); } catch (e) { /* ignore */ }
      try { if (node) node.disconnect(); } catch (e) { /* ignore */ }
      if (cut.track && cut.track.video === video) { cut.setClock(null); cut.setTrack(null); }
    },
  };
}
