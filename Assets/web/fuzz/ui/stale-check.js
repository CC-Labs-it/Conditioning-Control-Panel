/* ui/stale-check.js - the website's stale tab (owner 2026-12-01, T&C 1.0). A tab left open across a deploy keeps running
 * the old build: when the tab comes back into view, and every 10 minutes while it stays open, the page reads
 * ./version.json (written by the deploy) with a cache buster. Another version, or another stamped tree, and onStale()
 * runs once: the notepad's dot shows and the notes card offers a Reload (ui/notes-card.js). A missing or odd file does
 * nothing, silently. Hosted builds (the CCP app, the standalone program) never start it: main.js asks bridge.isHosted. */

import { staleFrom, STALE_EVERY_MS } from './notes-model.js';

/** Starts the check. Answers stop(). fetchFn: the page's fetch (a test hands a fake). */
export function startStaleCheck({ doc = document, win = doc.defaultView, fetchFn = win?.fetch?.bind(win), version, tree = '',
  onStale = () => {}, every = STALE_EVERY_MS, now = () => Date.now(), url = './version.json' } = {}) {
  if (typeof fetchFn !== 'function') return () => {};
  let busy = false, done = false;
  async function look() {
    if (busy || done) return;
    busy = true;
    try {
      const res = await fetchFn(`${url}?t=${now()}`, { cache: 'no-store' });
      if (!res?.ok) return;
      const body = await res.json();
      if (!done && staleFrom(body, { v: version, tree })) { done = true; stop(); onStale(); }
    } catch { /* no file, no network, not JSON: nothing to say */ } finally { busy = false; }
  }
  const onVisible = () => { if (doc.visibilityState === 'visible') look(); };
  doc.addEventListener('visibilitychange', onVisible);
  const timer = win.setInterval(look, every);
  function stop() { win.clearInterval(timer); doc.removeEventListener('visibilitychange', onVisible); }
  return () => { done = true; stop(); };
}
