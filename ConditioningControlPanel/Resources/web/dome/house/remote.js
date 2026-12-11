/* ============================================================================
 * dome/house/remote.js - the house page listens for the CCP app (lane LISTEN,
 * 2026-12-10). Pure: no three.js, no DOM; fetch, storage and the timers are
 * handed in, so node tests drive it bare. Routes: C:/wt-vr-kit/ccp/API.md
 * (headset side, cookie session, same origin).
 *
 *   GET  /api/vr/intent?after=<last id>  every REMOTE.pollMs; the last id seen
 *        is kept in storage (REMOTE.lastKey). 429 waits its retry_after, a
 *        network error or a refusal backs off (doubling, capped at capMs).
 *        401 (signed out) or 404 (no routes on this host, e.g. the Wi-Fi kit
 *        without the mock) stops everything: the page works as it always did.
 *   POST /api/vr/headset { state, where }  every REMOTE.beatMs, and at once
 *        when nudge() sees the state or the place change.
 *
 * Lane LOBBY2 (VR first, 2026-12-10): the intent answer also carries the
 * account's live bridge ({ intent, bridge: { url, token } | null }): the CCP
 * app posts its bridge address to the website while it runs, so the headset
 * finds the PC with no send from the PC at all. onBridge hears it on the first
 * answer and on every change (null: no CCP app running for this account, or
 * the routes are gone: { dead } says why). An answer without the field (an
 * older website) says nothing about it.
 *
 * Lane LINKDOOR (2026-12-10): whether this headset is linked to a CCP account is the first thing the doors show, so
 * the remote says it: status 'unknown' until the first answer, 'linked' once the intent poll answered, 'signed-out'
 * (a 401: the button "Link with the CCP app" stands over the doors) or 'no-routes' (a 404: nothing to link to here).
 * revive() starts again after a 401, once the typed-code sign-in (house/link.js) signed this browser in.
 *
 * createRemote({ fetchFn, storage, setTimer, clearTimer, now, getState, onIntent, onBridge, onStatus })
 *   getState() -> { state: 'idle' | 'inside', where }
 *   onIntent(intent, { first })  first: the first answer since the page opened
 *   onBridge(bridge | null, { first, dead })
 *   onStatus(status)  on every change of status
 *   -> { start(), stop(), nudge(), revive(), stats(), get dead, get last, get status }
 * The pure rules beside it: readIntent, readLiveBridge, intentAction (all three, the poll and createRemote itself live in
 * ../../dtrh/engine/xr/remote.js since lane DESCENT-PANIC and are re-exported here), pickWords, gentlePlan.
 * ==========================================================================*/

import { COPY } from './contract.js';

// Lane DESCENT-PANIC (2026-12-11): the rules that hear the CCP app (the poll, its backoff, 401 and 404, readIntent,
// intentAction) moved unchanged to the DtRH headset kit, so the Descent and the house keep ONE rule set; this file
// re-exports them and keeps the house's words on top.
export { REMOTE, INTENT_MODES, STOP_REASONS, intentUrl, backoffMs, retryAfterMs, readLiveBridge, readIntent, intentAction, createRemote }
  from '../../dtrh/engine/xr/remote.js';

const clip = (s, n) => (s.length > n ? s.slice(0, n - 3).trimEnd() + '...' : s);
/** The pick in words, for the line in the room and the enter button: "Play, <title>, medium". */
export function pickWords(intent, { nicheName = null, max = 60 } = {}) {
  const R = COPY.remote;
  if (!intent) return '';
  if (intent.mode === 'drift') return nicheName ? R.drift + ', ' + nicheName : R.drift;
  const title = clip(intent.title || R.video.replace('{id}', intent.track || ''), max);
  if (intent.mode === 'play') return [R.play, title, intent.difficulty || 'medium'].join(', ');
  return [R.session, title, intent.show === 'deeper' ? R.deeper : R.plain].join(', ');
}
export const sentLine = (intent, o) => COPY.remote.sent.replace('{what}', pickWords(intent, o));
export const enterLabel = (intent, o) => COPY.remote.enter.replace('{what}', pickWords(intent, { max: 40, ...(o || {}) }));
/**
 * Round 14 (lane POOL-A): the line in the room when the CCP app asked for the Deeper show on a video that has none (a
 * level made from the beat of a pool video): the session plays the video plain. Words the owner reads before they stay.
 */
export const NO_SHOW_LINE = '{title} has no Deeper show, so the video plays without the show';
export const noShowLine = (intent) => NO_SHOW_LINE.replace('{title}', clip((intent && intent.title) || COPY.remote.video.replace('{id}', (intent && intent.track) || ''), 60));
export const missingLine = (intent) => COPY.remote.missing.replace('{title}', clip(intent.title || COPY.remote.video.replace('{id}', intent.track || ''), 60));

/**
 * Gentle Visuals from the PC on the dome's one motion setting (core/motion.js: low = no flash brighter than a soft
 * pulse, subliminals faded in): on lowers full to low and remembers the PC did it; off gives back only what the PC
 * lowered, never a low the player chose. -> { set: 'low' | 'full' | null, lowered }
 */
export function gentlePlan(gentle, level, lowered) {
  if (gentle) return level === 'low' ? { set: null, lowered: !!lowered } : { set: 'low', lowered: true };
  if (lowered && level === 'low') return { set: 'full', lowered: false };
  return { set: null, lowered: false };
}
