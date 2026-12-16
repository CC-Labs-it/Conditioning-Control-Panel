/* ui/live-hosts.js - the addresses that serve a build players reach (phone beta, 2026-11-30; handoff-1130/tc-phone-beta).
 *
 * The dev levers (ui/perf.js tuneHost: every heat- and budget number, ?phone-shell, ?safari-pinch, ?phone-caps, the
 * speed lever of ui/dev-speed.js; ui/preview-bar-model.js: the preview bar) open on localhost, LAN and *.pages.dev,
 * because the private previews live on pages.dev branch aliases. Two pages.dev addresses are not previews, they serve
 * what players get, and they never open a lever:
 *   - the live project's own address, terms-and-conditioning.pages.dev (the same files as tc.cclabs.app);
 *   - EVERY address of the beta project, tcb-ie7ra9cqnahq.pages.dev and its deployment and branch aliases (the beta at
 *     tc-beta.cclabs.app is the release candidate: no bench, no speed lever).
 * The bench previews (phone-bench.terms-and-conditioning.pages.dev and the other branch aliases of the live project)
 * keep their levers. tc.cclabs.app and tc-beta.cclabs.app are no tune host anyway (not local, not LAN, not pages.dev).
 * Pure, no DOM. */

/** The beta game's own address (a custom domain on the beta Pages project). */
export const BETA_HOST = 'tc-beta.cclabs.app';
/** The beta's Cloudflare Pages project: its pages.dev address and every alias under it serve the beta. */
export const BETA_PAGES_PROJECT = 'tcb-ie7ra9cqnahq';
/** The live game's Cloudflare Pages project (tc.cclabs.app); only its bare pages.dev address is the live build. */
export const LIVE_PAGES_PROJECT = 'terms-and-conditioning';

/** True for a pages.dev address that serves a build players reach: no dev lever opens there. */
export function livePagesHost(hostname) {
  const h = String(hostname || '').toLowerCase().replace(/\.$/, '');
  if (h === LIVE_PAGES_PROJECT + '.pages.dev') return true;
  const beta = BETA_PAGES_PROJECT + '.pages.dev';
  return h === beta || h.endsWith('.' + beta);
}
