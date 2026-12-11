/* ============================================================================
 * dome/house/ownLate.js - the player's own pictures and words when the CCP
 * app's bridge comes on after the page loaded (lane OWNLATE, 2026-12-11).
 *
 * On the website the house reads the manifest and the words once at its start
 * (main.js media.load, presets), and the bridge (core/bridge.js) mostly turns
 * on later: at the Enter press or after the trust step. Those reads had none of
 * the PC's own pictures or phrases, and nothing read them again, so "my media"
 * and "my words" stayed off with the PC connected.
 *
 * followOwn hears the bridge: each time it turns on, the PC's own pictures are
 * asked for once (feed/media.js syncOwn) and the words once (presets
 * refreshOwnWords); when it goes (refused, forgotten, unreached, unpaired) the
 * PC's pictures leave and the words fall back. A check that runs again while
 * on ('trying') is not a drop. Nothing loops: a fetch happens at a change only.
 * On the kit syncOwn does nothing (the kit already is the PC).
 * ==========================================================================*/

/**
 * followOwn({ bridge, media, presets, onPictures, onOffer, wordsOnAtStart }) -> { check(), dispose(), stats() }
 *   bridge     core/bridge.js createBridge (state, onChange)
 *   media      feed/media.js (syncOwn, pcOn)
 *   presets    presets/index.js (refreshOwnWords), or null
 *   onPictures called with syncOwn's answer when the pictures moved (the house wires a dome that had none at load)
 *   onOffer    called once a change was read (the pictures or the words), so an open menu shows the new offers
 *   wordsOnAtStart  whether the bridge was on when the presets read the words at the start (null: not known)
 * check() reads the bridge now: the house calls it once after media.load(), so a bridge that came on while the page
 * loaded is caught too; every bridge change calls it after that.
 */
export function followOwn({ bridge, media, presets = null, onPictures = null, onOffer = null, wordsOnAtStart = null } = {}) {
  const st = { ons: 0, offs: 0, added: 0, shed: 0, words: 0, failed: 0 };
  // what the words were last read for (true: the bridge on), null when not known before the first check
  let wordsOn = typeof wordsOnAtStart === 'boolean' ? wordsOnAtStart : null;
  let off = null;
  async function pictures() {
    if (!media || typeof media.syncOwn !== 'function') return;
    let r = null;
    try { r = await media.syncOwn(); } catch (e) { st.failed++; return; }
    if (!r || r.same || r.superseded) return;
    st.added += r.added ? r.added.length : 0;
    st.shed += r.shed | 0;
    if (onPictures) { try { onPictures(r); } catch (e) { /* the walls keep what they have */ } }
  }
  async function words(on) {
    if (wordsOn === on || !presets || typeof presets.refreshOwnWords !== 'function') return;
    wordsOn = on;
    st.words++;
    try { await presets.refreshOwnWords(); } catch (e) { st.failed++; }
  }
  function check() {
    const state = bridge ? bridge.state : 'none';
    if (state === 'trying') return Promise.resolve();   // a check running again is not a drop
    const on = state === 'on';
    const pcOn = !!(media && media.pcOn);
    const jobs = [];
    if (on !== pcOn) { if (on) st.ons++; else st.offs++; jobs.push(pictures()); }
    // the words: read again at a change only; the first check reads them only when the bridge is on (the start
    // already read them for a bridge that was not)
    if (wordsOn == null) { if (on) jobs.push(words(true)); else wordsOn = false; } else if (on !== wordsOn) jobs.push(words(on));
    if (!jobs.length) return Promise.resolve();
    return Promise.all(jobs).then(() => { if (onOffer) { try { onOffer(); } catch (e) { /* the menu keeps its rows */ } } });
  }
  if (bridge && typeof bridge.onChange === 'function') off = bridge.onChange(() => { check(); });
  return {
    check,
    dispose() { if (off) { try { off(); } catch (e) { /* ignore */ } off = null; } },
    stats: () => ({ ...st }),
  };
}
