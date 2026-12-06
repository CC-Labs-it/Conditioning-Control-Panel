/* dev/phone-bench/crumbs.js - the breadcrumb trail of a measured run (2026-11-29, crash lane). DEV ONLY.
 *
 * While a run measures, the bench reads the game copy's probe (game-host.js installProbe) once a second and keeps the
 * last few readings in its localStorage crumb, so a tab iOS kills still says, on the next load, what was happening in
 * its last seconds. Pure text helpers, so the tests need no page. */

/** How many readings the crumb keeps, and how many a dead run prints under its "TAB DIED" line. */
export const TRAIL_KEEP = 8;
export const TRAIL_PRINT = 5;

/** One reading as one plain line. `s` = a probe sample, `at` = seconds into the measured window. */
export function crumbText(s, at) {
  if (!s) return `+${at}s no probe`;
  const parts = [`+${at}s`, `ev ${s.ev || '-'}`, `open ${s.open || '-'}`, `cards ${s.cards ?? '?'}`,
    `canvas ${s.cv} ${s.mpx}Mpx (all ${s.mpxAll}, biggest ${s.bigMpx})`, `anims ${s.anims}`, `video ${s.vids}`, `dom ${s.nodes}`,
    `gap ${s.gap}ms`, `ro ${s.ro}` + (s.roTop ? ` (${s.roTop})` : ''), `zoom ${s.zc}/${s.zw}` + (s.zcTop ? ` (${s.zcTop})` : '')];
  if (s.err) parts.push(`err ${s.err}`);
  return parts.join(' | ');
}

/** Keeps the last TRAIL_KEEP lines. */
export const pushTrail = (trail, line) => [...(Array.isArray(trail) ? trail : []), line].slice(-TRAIL_KEEP);

/** The lines a dead run prints under "TAB DIED": its last TRAIL_PRINT readings, oldest first. */
export const diedLines = (trail) => (Array.isArray(trail) ? trail.slice(-TRAIL_PRINT) : []).map((l) => '  last: ' + l);

/** A live run's one probe line: the worst second of observer callbacks and zoom changes, the longest frame gap. */
export function probeLine(samples) {
  const ok = (samples || []).filter(Boolean);
  if (!ok.length) return '';
  const max = (k) => Math.max(0, ...ok.map((s) => Number(s[k]) || 0));
  const sum = (k) => ok.reduce((a, s) => a + (Number(s[k]) || 0), 0);
  const errs = ok.map((s) => s.err).filter(Boolean);
  return ` probe ro max ${max('ro')}/s total ${sum('ro')} | zoom changes max ${max('zc')}/s total ${sum('zc')} | longest gap ${max('gap')}ms` + (errs.length ? ` | err ${errs[errs.length - 1]}` : '');
}
