/* ui/notes-model.js - the rules behind the changelog notepad (owner 2026-12-01, T&C 1.0): which notes a player has not
 * read, who gets the returning player's card, the footer's version line and the website's stale-tab check. Pure: no
 * page, no storage. The words and the list live in data/content/changelog.js, the drawing in ui/main-menu.js (the
 * notepad) and ui/notes-card.js (the cards). */

import { BRAND } from '../data/brand.js';
import { NOTES_COPY as N } from '../data/content/changelog.js';

/** A version the save may hold: dotted numbers, short. Anything else reads as none. */
export const cleanVersion = (v) => (typeof v === 'string' && /^\d{1,4}(\.\d{1,4}){0,3}$/.test(v.trim()) ? v.trim() : null);

/** Numeric dotted compare: <0, 0 or >0. '1.0' > '0.1.3', '1.0' == '1', '1.10' > '1.9'. A part that is not a number is 0. */
export function cmpVersion(a, b) {
  const pa = String(a ?? '').split('.'), pb = String(b ?? '').split('.');
  for (let i = 0; i < Math.max(pa.length, pb.length); i++) {
    const x = Number.parseInt(pa[i], 10) || 0, y = Number.parseInt(pb[i], 10) || 0;
    if (x !== y) return x < y ? -1 : 1;
  }
  return 0;
}

/** The first version that carries notes: a save from before the notepad (no lastRead) has read nothing from here on. */
export const FIRST_NOTES = '1.0';

/** One changelog line as { t, ed }: a plain string is a line for everyone ('all'); anything but 'full' reads as 'all'. */
export function noteLine(line) {
  if (typeof line === 'string') return line.trim() ? { t: line, ed: 'all' } : null;
  if (!line || typeof line !== 'object' || typeof line.t !== 'string' || !line.t.trim()) return null;
  return { t: line.t, ed: line.ed === 'full' ? 'full' : 'all' };
}

/** The list as one edition sees it (owner 2026-12-01): each version as { v, date, all, full }, the everyone lines and the
 *  full-only lines apart. small: the small edition (ui/edition.js isSmall) sees only the everyone lines, and a version
 *  with none of those is not there for it at all. A version with no line to show is left out for either edition. */
export function editionView(list, { small = false } = {}) {
  const out = [];
  for (const e of Array.isArray(list) ? list : []) {
    const lines = (Array.isArray(e?.lines) ? e.lines : []).map(noteLine).filter(Boolean);
    const all = lines.filter((l) => l.ed === 'all').map((l) => l.t);
    const full = small ? [] : lines.filter((l) => l.ed === 'full').map((l) => l.t);
    if (all.length || full.length) out.push({ v: e.v, date: e.date, all, full });
  }
  return out;
}

/** The versions newer than lastRead, newest first as the list is, as this edition sees them (editionView). lastRead null
 *  or absent: everything from 1.0 (a save from before the notepad counts as returning). */
export function unread(lastRead, list, { small = false } = {}) {
  const from = cleanVersion(lastRead);
  return editionView(list, { small }).filter((e) => (from ? cmpVersion(e.v, from) > 0 : cmpVersion(e.v, FIRST_NOTES) >= 0));
}

/** The returning player's card: only for an existing save whose last read version is older than this one, or missing.
 *  A fresh player (no save) never gets it; their lastRead is set to the current version at once. Given the list, it also
 *  needs something this edition can read: a small player is never shown a card of full-only notes. */
export function wantCard({ hasSave = false, lastRead = null, current, list = null, small = false } = {}) {
  if (!hasSave) return false;
  const read = cleanVersion(lastRead);
  if (read && cmpVersion(read, current) >= 0) return false;
  return list ? unread(read, list, { small }).length > 0 : true;
}

/** The card stays short: the newest versions (editionView entries) whose lines fit in maxLines, both groups counted; the
 *  newest always shows, cut to fit (everyone lines first). The notes card shows all. Answers { entries, more }. */
export function cardEntries(list, maxLines = 6) {
  const out = [];
  let used = 0, more = false;
  const size = (e) => (e.all?.length || 0) + (e.full?.length || 0);
  for (const e of Array.isArray(list) ? list : []) {
    if (!out.length) {
      const all = (e.all || []).slice(0, maxLines), full = (e.full || []).slice(0, maxLines - all.length);
      out.push({ ...e, all, full });
      used = all.length + full.length;
      if (used < size(e)) more = true;
      continue;
    }
    if (used + size(e) > maxLines) { more = true; break; }
    out.push(e);
    used += size(e);
  }
  if (out.length < (Array.isArray(list) ? list.length : 0)) more = true;
  return { entries: out, more };
}

const hostText = (v) => (typeof v === 'string' && v.trim() ? v.trim().slice(0, 24) : '');

/** The notes card's footer: "Terms & Conditioning 1.0", plus the host's own version when it sends one: the standalone
 *  program's (caps.update.current, "app 1.0.0") or the CCP app's (caps.host.version, "in CCP 7.4.3"). */
export function footerLine(version, caps = {}) {
  const base = N.footer.replace('{game}', BRAND.game).replace('{v}', version);
  const app = hostText(caps?.update?.current), ccp = hostText(caps?.host?.version);
  if (app) return `${base} · ${N.inApp.replace('{v}', app)}`;
  if (ccp) return `${base} · ${N.inCcp.replace('{v}', ccp)}`;
  return base;
}

/** The website's stale tab: version.json (written by the deploy) says another build is live. Absent, unreadable or odd
 *  answers are never stale. The tree is compared only when both sides have one (the deploy stamps data/build-stamp.js). */
export function staleFrom(remote, { v, tree = '' } = {}) {
  if (!remote || typeof remote !== 'object' || Array.isArray(remote)) return false;
  const rv = cleanVersion(remote.v);
  if (!rv) return false;
  if (cmpVersion(rv, v) !== 0) return true;
  const rt = typeof remote.tree === 'string' ? remote.tree.trim() : '';
  return !!(rt && tree && rt !== tree);
}

/** How often the website looks again while the tab stays open. */
export const STALE_EVERY_MS = 10 * 60 * 1000;
