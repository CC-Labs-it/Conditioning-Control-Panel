/* ============================================================================
 * dome/core/input.js - the dome's ONE way in (wave 5, lane P). Everything that
 * decides what the dome shows (the niche preset, its pictures' niches, its
 * words, its colours, its music and voice) is resolved here into one object, so
 * the CCP app can drive the dome later by sending one message. Pure apart from
 * listenHost(), which takes the bridge it is handed: node tests run all of it.
 *
 * Sources, strongest first:
 *   1. the host message (the app, through window.chrome.webview; below)
 *   2. the address: ?preset=<id> picks without the card, ?niches=a,b,c sets the
 *      pictures' niches
 *   3. the stored choice: the dome's own key `dome.preset.v1`, else DtRH's pick
 *      (`dtrh.vr.pack.v1`, dtrh/webhost/packs.js) when the dome has none, which
 *      colours the room behind the card but still asks the card (wave 12)
 *   4. the kit server's routes: /__dome/subliminals.json, the owner's own active
 *      set, used when the picker option `words` is `mine`
 *   5. the table (dome/presets/table.js), trance when nothing else speaks
 *
 * ---------------------------------------------------------------------------
 * THE HOST MESSAGE: the handover to the desktop work (no C# exists yet).
 *
 * Modelled on what the FYP window already exchanges with the app
 * (Services/Fyp/FypHostService.cs OnReady, Resources/web/fyp/main.js
 * onHostMessage). The page reaches the host through window.chrome.webview
 * (WebView2): postMessage(object) out, a 'message' event in, data = the object
 * (the host posts it with CoreWebView2.PostWebMessageAsJson).
 *
 *   page -> host  { type: 'ready', page: 'dome', v: 1 }
 *                 once, after the listener is installed. The host answers with init.
 *
 *   host -> page  { type: 'init',
 *                   assets:   [FypAssetManifest.Entry, ...]   the FYP's own list: { id, url, type: 'video'|'gif'|
 *                             'image', filename, folder, durationMs?, width?, height?, origin?: 'online',
 *                             posterUrl?, smallUrl? }. Kept on the resolved object (input.assets) for the media
 *                             lane; the dome's media still comes from the kit routes this wave.
 *                   settings: { ...the FYP settings block as sent today (source, onlineRatio, onlineConsented,
 *                             muted, volume, ...) }, kept as given (input.settings).
 *                   online:   { niches: [{ id, label, subs, selected }], library, customSubs }
 *                             catalog ids as FypOnlineCoordinator.Catalog; the ids with selected: true are
 *                             what the preset niche `own` stands for (input.ownNiches).
 *                   stats:    as today (ignored by the dome).
 *                   dome: {                                  NEW, optional, every field optional:
 *                     preset:   'trance'|'bimbo'|'sissy'|'drone'|'goon'|'chastity'|'censored'
 *                               the app's pick; the card is not shown. Unknown ids are ignored.
 *                     words:    [string, ...]   the subliminal words to use instead of the preset's
 *                               (the app's own active SubliminalPool, its custom words ...); trimmed,
 *                               at most 48 characters each, 400 in all, repeats dropped.
 *                     bouncing: [string, ...]   the bouncing text pool, same rules.
 *                     palette:  { accent?, hot?, pale?, soft?, second?, deep?, ground?, ink? }
 *                               '#rrggbb' strings laid over the preset's palette role by role
 *                               (core/palette.js names the roles); anything else is ignored.
 *                     audio: {
 *                       station: string | null   the lo-fi station tag (null: no music)
 *                       voice:   'sissy' | 'circe' | null   the speech voice (null: the layer stays off)
 *                       tracks:  [{ id, title, station, url, duration? }, ...]   the app's own lo-fi list;
 *                                url is a page-reachable address (a virtual host path); when given it
 *                                replaces fuzz/assets/lofi/tracks.js.
 *                     }
 *                   } }
 *
 *   host -> page  { type: 'dome', dome: { ...the same block } }
 *                 a live change (the app's own picker): merged over what init gave, applied at once
 *                 through the dome's 'preset' event; a dome block with `preset` counts as a pick.
 *
 *   page -> host  { type: 'dome-preset', id, by: 'card'|'menu'|'host' }
 *                 after every pick in the headset, so the app can save it.
 *
 * Nothing in a host message is ever logged: stats name sources and counts only.
 * ---------------------------------------------------------------------------
 *
 * The resolved object (resolveInput below):
 *   { preset,            the frozen dome.preset (dome/presets/table.js presetOf)
 *     card,              true when the dome has no choice of its own yet (first entry, or only the Descent's pick
 *                        stored): the headset shows the niche card
 *     sources: { preset, niches, words, palette, audio },  which source won each part (names, never values)
 *     audio: { station, voice, tracks|null },
 *     assets: [...]|null, settings: {...}|null, ownNiches: [...]|null }
 * ==========================================================================*/

import { carrier } from '../../shared/carrier.js';
import { presetOf, isPresetId, DEFAULT_PRESET_ID } from '../presets/table.js';
import { PALETTE_ROLES } from './palette.js';

export const PRESET_KEY = 'dome.preset.v1';
export const DTRH_PACK_KEY = 'dtrh.vr.pack.v1';   // dtrh/webhost/packs.js PACK_KEY (read only, never written here)
export const WORDS_CHOICES = Object.freeze(['preset', 'mine']);
export const WORDS_DEFAULT = 'preset';
export const OWN_WORDS_ROUTE = '/__dome/subliminals.json';
export const HOST_VERSION = 1;

export const MAX_PHRASES = 400;
export const MAX_LEN = 48;
const NICHE_RX = /^[a-z0-9_-]{1,32}$/;
const HEX_RX = /^#[0-9a-f]{6}$/i;

/** Strings only, whitespace folded, trimmed, non-empty, at most MAX_LEN, no repeats, at most MAX_PHRASES. */
export function cleanPhrases(list) {
  if (!Array.isArray(list)) return [];
  const out = [], seen = new Set();
  for (const p of list) {
    if (typeof p !== 'string') continue;
    const s = p.replace(/\s+/g, ' ').trim();
    if (!s || s.length > MAX_LEN || seen.has(s)) continue;
    seen.add(s);
    out.push(s);
    if (out.length >= MAX_PHRASES) break;
  }
  return out;
}

/** Niche ids: lower case, short, distinct (the media lane checks them against its catalog). */
export function cleanNicheIds(list) {
  const raw = Array.isArray(list) ? list : String(list || '').split(',');
  const out = [];
  for (const r of raw) {
    const k = String(r == null ? '' : r).trim().toLowerCase();
    if (NICHE_RX.test(k) && !out.includes(k)) out.push(k);
    if (out.length >= 12) break;
  }
  return out;
}

/** A partial palette: only known roles with a '#rrggbb' value; null when nothing is left. */
export function cleanPalette(p) {
  if (!p || typeof p !== 'object') return null;
  const out = {};
  for (const r of PALETTE_ROLES) if (typeof p[r] === 'string' && HEX_RX.test(p[r])) out[r] = p[r].toLowerCase();
  return Object.keys(out).length ? out : null;
}

/** The app's lo-fi list: [{ id, title, station, url, duration }], entries without an id and a url dropped. */
export function cleanTracks(list) {
  if (!Array.isArray(list)) return null;
  const out = [];
  for (const t of list) {
    if (!t || typeof t !== 'object' || typeof t.id !== 'string' || typeof t.url !== 'string' || !t.id || !t.url) continue;
    out.push({ id: t.id.slice(0, 80), title: String(t.title || t.id).slice(0, 120), station: typeof t.station === 'string' ? t.station : '',
      url: t.url, src: t.url, duration: Number(t.duration) || 0 });
    if (out.length >= 500) break;
  }
  return out.length ? out : null;
}

/** One host `dome` block made safe: only the known fields, each checked. */
export function cleanDomeBlock(d) {
  if (!d || typeof d !== 'object') return {};
  const out = {};
  if (isPresetId(d.preset)) out.preset = d.preset;
  const w = cleanPhrases(d.words); if (w.length) out.words = w;
  const b = cleanPhrases(d.bouncing); if (b.length) out.bouncing = b;
  const p = cleanPalette(d.palette); if (p) out.palette = p;
  if (d.audio && typeof d.audio === 'object') {
    const a = {};
    if (d.audio.station === null || (typeof d.audio.station === 'string' && /^[a-z0-9_-]{1,32}$/i.test(d.audio.station))) a.station = d.audio.station;
    if (d.audio.voice === null || d.audio.voice === 'sissy' || d.audio.voice === 'circe') a.voice = d.audio.voice;
    const t = cleanTracks(d.audio.tracks); if (t) a.tracks = t;
    if (Object.keys(a).length) out.audio = a;
  }
  return out;
}

/** What the host has said so far, folded: init sets everything, a later 'dome' message merges over it. */
export function foldHost(prev, msg) {
  const base = prev || { dome: {}, assets: null, settings: null, ownNiches: null, seen: 0 };
  if (!msg || typeof msg !== 'object') return base;
  if (msg.type === 'init') {
    const sel = msg.online && Array.isArray(msg.online.niches)
      ? cleanNicheIds(msg.online.niches.filter((n) => n && n.selected).map((n) => n.id)) : null;
    return { dome: cleanDomeBlock(msg.dome), assets: Array.isArray(msg.assets) ? msg.assets : null,
      settings: msg.settings && typeof msg.settings === 'object' ? msg.settings : null, ownNiches: sel, seen: base.seen + 1 };
  }
  if (msg.type === 'dome') {
    const d = cleanDomeBlock(msg.dome);
    const audio = d.audio || base.dome.audio ? { ...(base.dome.audio || {}), ...(d.audio || {}) } : undefined;
    const dome = { ...base.dome, ...d };
    if (audio) dome.audio = audio;
    return { ...base, dome, seen: base.seen + 1 };
  }
  return base;
}

/** ?preset= and ?niches= from an address's search string. */
export function readAddress(search) {
  let q;
  try { q = new URLSearchParams(search || ''); } catch (e) { q = new URLSearchParams(''); }
  const preset = q.get('preset');
  const niches = q.get('niches');
  return { preset: isPresetId(preset) ? preset : null, niches: niches ? cleanNicheIds(niches) : null };
}

/** The stored choice: the dome's own key, else DtRH's pick. storage is a localStorage-like or null. */
export function readStored(storage) {
  const get = (k) => { try { return storage ? storage.getItem(k) : null; } catch (e) { return null; } };
  const own = get(PRESET_KEY);
  if (isPresetId(own)) return { id: own, from: 'dome' };
  const dtrh = get(DTRH_PACK_KEY);
  if (isPresetId(dtrh)) return { id: dtrh, from: 'dtrh' };
  return { id: null, from: null };
}

/** `own` in a niche list stands for the host's selected niches when the host sent them. */
export function expandOwn(niches, ownNiches) {
  if (!Array.isArray(ownNiches) || !ownNiches.length) return niches;
  const out = [];
  for (const n of niches) for (const k of (n === 'own' ? ownNiches : [n])) if (!out.includes(k)) out.push(k);
  return out;
}

/**
 * resolveInput({ host, search, stored, picked, wordsMode, ownWords }) -> the resolved object (top comment).
 *   host      foldHost()'s value, or null
 *   search    location.search
 *   stored    readStored()'s value
 *   picked    the preset id picked in this page (the card, the menu), or null: it beats everything but a later
 *             host pick, so the caller passes it only while it is the newest word
 *   wordsMode the `words` option: 'preset' | 'mine'
 *   ownWords  the kit route's phrases (the owner's active set), or null
 */
export function resolveInput({ host = null, search = '', stored = { id: null, from: null }, picked = null, wordsMode = WORDS_DEFAULT, ownWords = null } = {}) {
  const h = (host && host.dome) || {};
  const addr = readAddress(search);
  const sources = {};
  let id = null;
  if (isPresetId(picked)) { id = picked; sources.preset = 'picked'; }
  else if (isPresetId(h.preset)) { id = h.preset; sources.preset = 'host'; }
  else if (addr.preset) { id = addr.preset; sources.preset = 'address'; }
  else if (stored && isPresetId(stored.id)) { id = stored.id; sources.preset = stored.from === 'dtrh' ? 'stored-dtrh' : 'stored'; }
  else { id = DEFAULT_PRESET_ID; sources.preset = 'table'; }
  // wave 12: a pick carried over from the Descent (same origin, its own key) only colours the room behind the
  // card; it never answers the card's question, the dome keeps its own pick under dome.preset.v1
  const card = sources.preset === 'table' || sources.preset === 'stored-dtrh';

  const over = {};
  const table = presetOf(id);
  let niches = addr.niches && addr.niches.length ? addr.niches : null;
  sources.niches = niches ? 'address' : 'table';
  niches = expandOwn(niches || table.niches.slice(), host && host.ownNiches);
  over.niches = niches;

  const own = cleanPhrases(ownWords);
  if (h.words && h.words.length) { over.words = h.words; sources.words = 'host'; }
  else if (wordsMode === 'mine' && own.length) { over.words = own; sources.words = 'route'; }
  else sources.words = wordsMode === 'mine' ? 'table (no own set)' : 'table';
  if (h.bouncing && h.bouncing.length) over.bouncing = h.bouncing;

  if (h.palette) { over.palette = h.palette; sources.palette = 'host'; } else sources.palette = 'table';

  const a = h.audio || {};
  if (a.station !== undefined) over.station = a.station;
  if (a.voice !== undefined) over.voice = a.voice;
  sources.audio = a.station !== undefined || a.voice !== undefined || a.tracks ? 'host' : 'table';

  const preset = presetOf(id, over);
  return {
    preset, card, sources,
    audio: { station: preset.station, voice: preset.voice, tracks: a.tracks || null },
    assets: host && host.assets ? host.assets : null,
    settings: host && host.settings ? host.settings : null,
    ownNiches: host && host.ownNiches ? host.ownNiches : null,
  };
}

/** The bridge WebView2 gives a page, or null in a plain browser. */
export function hostBridge(win = (typeof window !== 'undefined' ? window : null)) {
  try {
    const b = carrier(win || null);
    return b && typeof b.addEventListener === 'function' ? b : null;
  } catch (e) { return null; }
}

/**
 * listenHost({ bridge, onMessage }) -> { post(msg), dispose() } | null
 * Hears 'init' and 'dome' messages (anything else is left alone) and says ready once.
 */
export function listenHost({ bridge = hostBridge(), onMessage } = {}) {
  if (!bridge) return null;
  const h = (e) => {
    let d = e && e.data;
    if (typeof d === 'string') { try { d = JSON.parse(d); } catch (err) { return; } }
    if (!d || typeof d !== 'object' || (d.type !== 'init' && d.type !== 'dome')) return;
    try { onMessage(d); } catch (err) { /* a bad message never stops the page */ }
  };
  bridge.addEventListener('message', h);
  const post = (msg) => { try { if (typeof bridge.postMessage === 'function') bridge.postMessage(msg); } catch (e) { /* host gone */ } };
  post({ type: 'ready', page: 'dome', v: HOST_VERSION });
  return { post, dispose() { try { bridge.removeEventListener('message', h); } catch (e) { /* ignore */ } } };
}
