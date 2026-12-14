/* ============================================================================
 * dome/cut/stream/livelevel.js - lane LIVE (pass 30): a level for a video
 * nobody has played, and the videos sent from the PC.
 *
 * The kit server (C:/wt-vr-kit/deepcut/serve-cut.mjs) builds a level for any
 * HypnoTube video on demand: GET /__cut/level/<id>.json starts (or joins) the
 * build and answers 202 while it runs, /__cut/level/<id>/state says which step
 * it is on and how far the whole build is (share 0..1). The PC's /send page
 * puts a pasted address at the front of /__cut/sent.json.
 *
 *   waitForLevel({ id, fetchImpl, now, sleep, alive, onState, startedAt })
 *     -> { state: 'ready'|'failed'|'late'|'none'|'gone', ms, step }
 *     waits for a video's level when it has none yet: the stream lane shows one
 *     calm waiting card with the real step and a bar that fills, and starts the
 *     run when the level is ready, or on the live plan when the build failed
 *     or LIVE_WAIT.maxS passed since the pick (the built level is used from the
 *     next play).
 *   sentFirst(sent, all) -> the house picker's cards with the sent videos first.
 *   waitLine(step), WAIT_COPY: the waiting card's words (lowercase, the thing
 *     named, no dash, no exclamation mark: the owner's copy rules).
 *
 * Pure but for the fetch it is handed; no three.js, no DOM.
 * ==========================================================================*/

export const LIVE_WAIT = Object.freeze({ maxS: 60, pollMs: 700, sentPollMs: 4000, lineHoldMs: 4000 });

/** Pass 31 (lane HOUSE): the late or failed line stays on the waiting card at least LIVE_WAIT.lineHoldMs from when it
 *  showed (it was replaced by the buffering line and the countdown in under a second): the ms still to wait. Pure. */
export function lineHoldLeft(shownAt, nowMs, holdMs = LIVE_WAIT.lineHoldMs) {
  if (!Number.isFinite(shownAt) || !Number.isFinite(nowMs)) return 0;
  return Math.max(0, Math.min(holdMs, Math.round(shownAt + holdMs - nowMs)));
}

/** Where each build step sits in the whole build's share: serve-cut.mjs LIVE_SPAN, and how fast the bar creeps inside
 *  a step that reports nothing (seconds to two thirds of the step, never past 90 % of it). */
export const WAIT_SPAN = Object.freeze({ wait: [0, 0, 1], fetch: [0, 0.35, 6], decode: [0.35, 0.45, 3], analyse: [0.45, 0.85, 8], level: [0.85, 0.95, 2], frames: [0.95, 1, 3] });

export const WAIT_COPY = Object.freeze({
  heading: 'making a level for this video',
  wait: 'waiting while the level of another video is made',
  fetch: 'fetching the video',
  decode: 'reading the sound',
  analyse: 'finding the beat and the parts of the song',
  level: 'placing the targets on the beat',
  frames: 'cutting cards from the video',
  ready: 'the level is ready',
  late: 'the level is not ready yet, so this run follows the beat as the video plays',
  failed: 'no level could be made, so this run follows the beat as the video plays',
  sentTitle: 'the video you sent',
});

/** The waiting card's line for a build step. */
export const waitLine = (step) => (step && Object.prototype.hasOwnProperty.call(WAIT_COPY, step) && WAIT_SPAN[step] ? WAIT_COPY[step] : WAIT_COPY.analyse);

/** The bar's share: the server's, crept forward inside a step that reports nothing, never backward. */
export function creepShare(step, share, inStepS, was = 0) {
  const sp = WAIT_SPAN[step];
  const s = Number.isFinite(share) ? Math.max(0, Math.min(1, share)) : 0;
  if (!sp) return Math.max(was, s);
  const t = Math.max(0, Number(inStepS) || 0);
  const crept = sp[0] + (sp[1] - sp[0]) * 0.9 * (1 - Math.exp(-t / sp[2]));
  return Math.round(Math.max(was, s, Math.min(crept, sp[1])) * 1000) / 1000;
}

/** The level file shipped beside the page (dome/cut/levels/<id>.json). */
const staticLevelUrl = (id) => new URL('../levels/' + encodeURIComponent(id) + '.json', import.meta.url).href;

/**
 * Wait for one video's level. Answers at once when the kit has no build route here (base null), when the level is
 * already built, or when a level file ships beside the page. Otherwise asks for the build and polls its state until it
 * is ready, it failed, or maxS passed since startedAt (then 'late'). alive() false stops the wait ('gone').
 */
export async function waitForLevel({ id, base = '/__cut/level/', fetchImpl = (typeof fetch === 'function' ? fetch : null), now = () => Date.now(),
  sleep = (ms) => new Promise((r) => setTimeout(r, ms)), alive = () => true, onState = () => {}, startedAt = null, maxS = LIVE_WAIT.maxS,
  pollMs = LIVE_WAIT.pollMs, staticUrl = staticLevelUrl } = {}) {
  const t0 = startedAt == null ? now() : startedAt;
  const done = (state, step = null) => ({ state, ms: Math.round(now() - t0), step });
  if (!base || !fetchImpl || !/^\d{1,9}$/.test(String(id))) return done('none');
  const stateUrl = base + encodeURIComponent(id) + '/state';
  const ask = async (url, init) => { try { return await fetchImpl(url, { cache: 'no-store', ...init }); } catch (e) { return null; } };
  const json = async (r) => { try { return await r.json(); } catch (e) { return null; } };
  // already built here?
  let r = await ask(stateUrl);
  if (!alive()) return done('gone');
  let s = r && r.ok ? await json(r) : null;
  if (s && s.state === 'ready') return done('ready', 'done');
  if (!r) return done('none');
  // a level file beside the page: the sync lane plays that, nothing to build
  const st = staticUrl ? await ask(staticUrl(String(id)), { method: 'HEAD' }) : null;
  if (!alive()) return done('gone');
  if (st && st.ok) return done('none');
  // ask for the build (or join it), then follow its state
  r = await ask(base + encodeURIComponent(id) + '.json');
  if (!alive()) return done('gone');
  if (!r) return done('none');
  if (r.status === 200) return done('ready', 'done');
  s = await json(r);
  let step = s && s.step ? s.step : 'wait', stepAt = now(), shown = 0;
  for (;;) {
    if (!s || (s.state === 'none' && r.status !== 202)) return done('none', step);
    if (s.state === 'ready') { onState({ state: 'ready', step: 'done', share: 1, line: WAIT_COPY.ready }); return done('ready', 'done'); }
    if (s.state === 'failed') { onState({ state: 'failed', step: s.step, share: shown, line: WAIT_COPY.failed }); return done('failed', s.step || step); }
    if (s.step && s.step !== step) { step = s.step; stepAt = now(); }
    shown = creepShare(step, Number(s.share), (now() - stepAt) / 1000, shown);
    onState({ state: 'building', step, share: shown, line: waitLine(step) });
    if (now() - t0 >= maxS * 1000) { onState({ state: 'late', step, share: shown, line: WAIT_COPY.late }); return done('late', step); }
    await sleep(pollMs);
    if (!alive()) return done('gone', step);
    r = await ask(stateUrl);
    if (!alive()) return done('gone', step);
    s = r && r.ok ? await json(r) : s;
  }
}

/**
 * The house picker's list with the sent videos first (newest first), each one once: a sent video that already is a
 * level keeps its own card and moves to the front; one that is not gets a card of its own (no track: its level is the
 * built one, or the live plan). sent: /__cut/sent.json's videos.
 */
export function sentFirst(sent, all) {
  const list = Array.isArray(all) ? all : [];
  const byId = new Map(list.filter(Boolean).map((v) => [String(v.id), v]));
  const front = [];
  const seen = new Set();
  for (const s of Array.isArray(sent) ? sent : []) {
    const id = s && /^\d{1,9}$/.test(String(s.id)) ? String(s.id) : null;
    if (!id || seen.has(id)) continue;
    seen.add(id);
    const have = byId.get(id);
    front.push(have ? { ...have, sent: true } : { id, title: typeof s.title === 'string' && s.title ? s.title : WAIT_COPY.sentTitle, pageUrl: typeof s.pageUrl === 'string' ? s.pageUrl : id,
      duration: Number.isFinite(s.duration) && s.duration > 0 ? s.duration : null, mark: null, bpm: null, picked: false, track: null, take: null, sent: true });
  }
  return front.length ? [...front, ...list.filter((v) => v && !seen.has(String(v.id)))] : list;
}

/** A short key of the sent list: what changed between two polls (ids and titles, newest first). */
export const sentKey = (sent) => (Array.isArray(sent) ? sent.map((s) => (s && s.id) + ':' + (s && s.title ? 1 : 0)).join(',') : '');
