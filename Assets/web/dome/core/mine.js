/* ============================================================================
 * dome/core/mine.js - "Scrolller / my media" and "my words" (pass 17, lane MINE;
 * owner 2026-12-10: "Sure we should have a scroller/my media option").
 *
 * Two choices the player makes in the house's options menu (Y), remembered on
 * this headset and carried into every mode and every page of the dome:
 *
 *   pictures  scrolller | mine | both   what the dome's walls, the flashes and
 *             Play's cards and bubbles draw from: the live Scrolller pool, the
 *             pictures folder of the CCP app (App.EffectiveAssetsPath, unticked
 *             files left out by the kit), or both. Mirrors the app's own media
 *             source (online / local / mixed), which is the default.
 *   words     preset | mine             the niche preset's words, or the
 *             subliminal phrases switched on in the CCP app. Default: mine when
 *             at least one phrase is on, else preset.
 *
 * What is offered follows the CCP app's terms: Scrolller only when the app's
 * media source is not local, consent was given, the app is not offline and
 * the server switch is on (the kit reads all four; see readAppMedia), and only
 * once Scrolller pictures have arrived; my media only when the folder has
 * pictures; my words only when the app has a phrase switched on. Site mode
 * (the website's copy, ownFiles false) has no own files, so neither "mine"
 * choice is offered there and the hint says why.
 *
 * Pure but for createMine (which only calls what it is handed). The pictures
 * choice is stored here (PICTURES_KEY) only when the player picks; the words
 * choice is the existing `words` option of dtrh/engine/xr/switches.js
 * (presets/index.js), so the dome's A menu and this row stay one value.
 *
 * Every player-facing line below (MINE_COPY) is a PROPOSAL waiting on the
 * owner's approval of the words.
 * ==========================================================================*/

export const PICTURES = Object.freeze(['scrolller', 'mine', 'both']);
export const WORDS = Object.freeze(['preset', 'mine']);
export const PICTURES_KEY = 'dome.pictures.v1';
/** The app's MediaSource -> the pictures choice that mirrors it. */
export const FROM_APP = Object.freeze({ online: 'scrolller', mixed: 'both', local: 'mine' });

/** PROPOSAL (lane MINE, waiting on the owner): the words of the two rows. */
export const MINE_COPY = Object.freeze({
  pictures: Object.freeze({
    label: 'pictures',
    scrolller: 'Scrolller', mine: 'my media', both: 'both',
    about: 'my media is the pictures folder of the CCP app on your PC',
    why: Object.freeze({
      local: 'Scrolller is not offered because the media source in the CCP app is set to local files',
      consent: 'Scrolller is not offered until you agree to online pictures in the media settings of the CCP app',
      offline: 'Scrolller is not offered because the CCP app is in offline mode',
      switch: 'Scrolller is not offered right now because CC Labs has switched Scrolller off for a while',
      empty: 'Scrolller is not offered because no Scrolller pictures have arrived yet',
      none: 'Scrolller is not offered on this headset',
    }),
    mineWhy: Object.freeze({
      empty: 'my media is not offered because the pictures folder of the CCP app is empty',
      site: 'my media is offered only when the hypnodrome runs from the CCP app on your PC',
    }),
  }),
  words: Object.freeze({
    label: 'words',
    preset: 'niche words', mine: 'my words',
    about: 'my words are the subliminal phrases switched on in the CCP app',
    deeper: 'the Deeper show keeps the words its author wrote, and your pick shows again in Drift and Play',
    mineWhy: Object.freeze({
      empty: 'my words is not offered because no subliminal phrase is switched on in the CCP app',
      site: 'my words is offered only when the hypnodrome runs from the CCP app on your PC',
    }),
  }),
});

const SOURCES = ['online', 'mixed', 'local'];

/** Does a pictures choice let this media item show? A library item (not remote) is "mine", a Scrolller one is not.
 *  No choice (null) lets everything through. Pure. */
export function sourceAllows(choice, item) {
  if (!item) return false;
  if (choice === 'mine') return !item.remote;
  if (choice === 'scrolller') return !!item.remote;
  return true;
}

/**
 * What the kit (or the site) says about the app's media: { appSource, scrolller: { allowed, why } }. Pure.
 *   manifest   the inner manifest (the kit's carries web: { source, consent, offline, scrolllerState })
 *   poolState  the dome pool's last state ({ live, reason, switchOn }), or null
 *   site       the website's copy: no web block, the pool's state alone says
 *   remote     how many Scrolller items the page holds; remotePct the ratio the inner manifest's tail names
 */
export function readAppMedia(manifest, poolState = null, { site = false, remote = 0, remotePct = null } = {}) {
  const web = (manifest && typeof manifest === 'object' && manifest.web && typeof manifest.web === 'object') ? manifest.web : {};
  const st = web.scrolllerState && typeof web.scrolllerState === 'object' ? web.scrolllerState : null;
  const ps = poolState && typeof poolState === 'object' ? poolState : null;
  const reasons = [st && st.reason, ps && ps.reason].filter((r) => typeof r === 'string').join(' | ');
  let appSource = SOURCES.includes(web.source) ? web.source : null;
  if (!appSource) {
    const m = /media source (online|mixed)/.exec(reasons);
    if (m) appSource = m[1];
    else if (/local only/.test(reasons)) appSource = 'local';
    else if (remotePct != null) appSource = remotePct >= 100 ? 'online' : 'mixed';
  }
  const switchOff = (st && st.switchOn === false) || (ps && ps.switchOn === false);
  // the site's copy has no app settings to read: Scrolller pictures it was handed are its own host's to allow
  const allowed = !switchOff && (!!(ps && ps.live) || !!(st && st.wanted) || (site && remote > 0 && !(ps && ps.live === false)));
  let why = null;
  if (!allowed) {
    if (appSource === 'local') why = 'local';
    else if (web.consent === false || /consent was never given/.test(reasons)) why = 'consent';
    else if (web.offline === true || /offline/.test(reasons)) why = 'offline';
    else if (switchOff) why = 'switch';
    else why = 'none';
  }
  return { appSource, scrolller: { allowed, why } };
}

/**
 * What the pictures row offers: { scrolller, mine, both } each { on, why }, and def (the choice that mirrors the app,
 * else the first one offered, else null). own / remote: the items the page holds of each. Pure.
 */
export function picturesOffer({ own = 0, remote = 0, app = { appSource: null, scrolller: { allowed: false, why: 'none' } }, site = false } = {}) {
  const sc = app && app.scrolller ? app.scrolller : { allowed: false, why: 'none' };
  const scrolller = sc.allowed ? (remote > 0 ? { on: true, why: null } : { on: false, why: 'empty' }) : { on: false, why: sc.why || 'none' };
  const mine = site ? { on: false, why: 'site' } : own > 0 ? { on: true, why: null } : { on: false, why: 'empty' };
  const both = { on: scrolller.on && mine.on, why: scrolller.on ? mine.why : scrolller.why };
  const choices = { scrolller, mine, both };
  const order = [FROM_APP[app && app.appSource], 'both', 'scrolller', 'mine'];
  const def = order.find((c) => c && choices[c].on) || null;
  return { choices, def };
}

/** What the words row offers: { preset, mine } each { on, why }, and def. own: the phrases switched on. Pure. */
export function wordsOffer({ own = 0, site = false } = {}) {
  const mine = site ? { on: false, why: 'site' } : own > 0 ? { on: true, why: null } : { on: false, why: 'empty' };
  return { choices: { preset: { on: true, why: null }, mine }, def: mine.on ? 'mine' : 'preset' };
}

/** The value in force: the stored pick while it is offered, else the default. Pure. */
export function pickValue(stored, offer) {
  if (stored && offer && offer.choices[stored] && offer.choices[stored].on) return stored;
  return offer ? offer.def : null;
}

export function readStoredPictures(storage) {
  try { const v = storage ? storage.getItem(PICTURES_KEY) : null; return PICTURES.includes(v) ? v : null; } catch (e) { return null; }
}
export function storePictures(storage, v) {
  try { if (storage && PICTURES.includes(v)) storage.setItem(PICTURES_KEY, v); } catch (e) { /* private mode: the pick lasts the page */ }
}

/**
 * The two rows for the options menu, as help/options.js draws them:
 *   [{ key, kind: 'choice', label, value, choices: [{ id, label, on }], hint }]
 * pictures / words: { value, offer } (null leaves the row out). where / session: the house's place, for the Deeper
 * hint. The hint names the first thing not offered and why, else says what "mine" means. Pure.
 */
export function mineRows({ pictures = null, words = null, where = 'doors', session = 'deeper' } = {}) {
  const rows = [];
  const P = MINE_COPY.pictures, W = MINE_COPY.words;
  if (pictures && pictures.offer) {
    const c = pictures.offer.choices;
    const hint = !c.scrolller.on ? P.why[c.scrolller.why] || P.why.none : !c.mine.on ? P.mineWhy[c.mine.why] || P.mineWhy.empty : P.about;
    rows.push({ key: 'pictures', kind: 'choice', label: P.label, value: pictures.value,
      choices: PICTURES.map((id) => ({ id, label: P[id], on: !!c[id].on })), hint });
  }
  if (words && words.offer) {
    const c = words.offer.choices;
    const hint = where === 'session' && session === 'deeper' ? W.deeper : !c.mine.on ? W.mineWhy[c.mine.why] || W.mineWhy.empty : W.about;
    rows.push({ key: 'words', kind: 'choice', label: W.label, value: words.value,
      choices: WORDS.map((id) => ({ id, label: W[id], on: !!c[id].on })), hint });
  }
  return rows;
}

/**
 * The provider the help lane reads: rows({ where, session }) and pick(key, id).
 * media: feed/media.js (pictures(), setPictures()); presets: presets/index.js (words()). Either may be null.
 */
export function createMine({ media = null, presets = null } = {}) {
  const counts = { picks: 0, refused: 0 };
  const pictures = () => (media && typeof media.pictures === 'function' ? media.pictures() : null);
  const words = () => (presets && presets.words ? presets.words() : null);
  return {
    rows: ({ where, session } = {}) => mineRows({ pictures: pictures(), words: words(), where, session }),
    pick(key, id) {
      let ok = false;
      if (key === 'pictures' && media && typeof media.setPictures === 'function') { const r = media.setPictures(id); ok = !!r && !r.refused; }
      else if (key === 'words' && presets && typeof presets.setWords === 'function') ok = !!presets.setWords(id);
      if (ok) counts.picks++; else counts.refused++;
      return ok;
    },
    stats() {
      const p = pictures(), w = words();
      return { pictures: p ? p.value : null, words: w ? w.value : null, own: p ? p.own : null, ownWords: w ? w.own : null, ...counts };
    },
  };
}
