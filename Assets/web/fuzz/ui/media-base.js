/* ui/media-base.js - where the heavy music lives when the host keeps it off disk (CCP 7.4.3, 2026-12-01).
 *
 *   caps.media = { lofi?: <base>, podcast?: <base> }   desktop host only; the web game and the standalone send none.
 *
 * A base is https, has no login part and ends in a slash (the same shape check as the Expo pack base). The files under it are
 * named as in the tree: lofi `<base><id>.mp3` (the basename of a tracks.js src), podcast `<base><show>/<file>`.
 * A host that sends caps.media at all keeps some files remote; one that sends it with no base (CCP in Offline Mode)
 * says "those files are not here and will not be fetched": a lo-fi track that will not play is then skipped instead of
 * stopping the radio. No caps.media = today's behaviour exactly, every file from its relative path.
 * Pure: every reader takes the caps object, so tests need no page. */

/** A media base a host may name: https, no login part, ends in a slash. */
export function mediaBaseOk(base) {
  if (typeof base !== 'string' || !base.endsWith('/')) return false;
  let u;
  try { u = new URL(base); } catch { return false; }
  return u.protocol === 'https:' && !u.username && !u.password && !u.search && !u.hash;
}

const NONE = Object.freeze({ known: false, lofi: null, podcast: null });

/** The reading of caps.media: { known, lofi, podcast }. `known` = the host sent caps.media (an object). */
export function readMedia(caps) {
  const m = caps?.media;
  if (!m || typeof m !== 'object' || Array.isArray(m)) return NONE;
  return Object.freeze({
    known: true,
    lofi: mediaBaseOk(m.lofi) ? m.lofi : null,
    podcast: mediaBaseOk(m.podcast) ? m.podcast : null,
  });
}

/** The remote url of a file under a base, by its basename; null without a base. */
export function remoteFile(base, src) {
  if (!base || typeof src !== 'string') return null;
  const name = src.split('/').pop();
  return name && /^[\w.-]+$/.test(name) ? base + name : null;
}
