/* ============================================================================
 * dome/main.js - the FYP dome headset page (lane A).
 *
 * Boots the renderer, the world and the DtRH session (core/boot.js), loads the
 * media (feed/media.js), starts the desktop FYP's feed with the dome's stats
 * (feed/domeFeed.js), builds the shell (shell/), deals the first page and
 * follows the watched tile (focus/). Then the other lanes are mounted by
 * dynamic import, each inside its own try/catch, so a lane that is missing or
 * throws is skipped and the dome still runs:
 *   ./air/index.js (lane B), ./sound/index.js and ./menu/index.js (lane C),
 * each called as mount({ THREE, renderer, scene, world, xr, dome, media }).
 *
 * Wave 5: before the media loads, dome/presets/ resolves the niche preset
 * (core/input.js: the host message, the address, the stored choice, the kit's
 * routes, the table) onto dome.preset, and the media's first pool asks for the
 * preset's niches. After every lane has mounted, the niche card
 * (dome/presets/card.js) is mounted and 'preset' is emitted once with
 * first: true.
 *
 * window.__dome is the probe's window into the page: numbers and states only,
 * never an address. Wave 6: window.__dome.frames() is the frame meter the
 * director reads on the real headset (core/frames.js).
 * ==========================================================================*/

import { boot } from './core/boot.js';
import { createMedia } from './feed/media.js';
import { createDomeFeed, mergeStats, STATS_KEY } from './feed/domeFeed.js';
import { createDealer } from './feed/dealer.js';
import { mountShell, depthNorm } from './shell/index.js';
import { mountFocus } from './focus/index.js';
import { installPresets } from './presets/index.js';
import { mountCard } from './presets/card.js';
import { domeHost } from './core/webhost.js';
import { mountOnboard, followFillLine } from './onboard/index.js';

const LANES = ['air', 'sound', 'menu'];

async function readStats() {
  let desktop = null, local = null;
  // ship wave: the desktop FYP's stats exist only beside the kit server (core/webhost.js statsUrl; null on the site)
  const statsUrl = domeHost().statsUrl;
  if (statsUrl) {
    try {
      const r = await fetch(statsUrl, { cache: 'no-store' });
      if (r.ok) desktop = await r.json();
    } catch (e) { desktop = null; }
  }
  try { local = JSON.parse(localStorage.getItem(STATS_KEY) || 'null'); } catch (e) { local = null; }
  const count = (o) => (o && typeof o === 'object' ? Object.keys(o).length : 0);
  return { seed: mergeStats(desktop, local), desktop: count(desktop), local: count(local) };
}
function saveStats(s) { try { localStorage.setItem(STATS_KEY, JSON.stringify(s)); } catch (e) { /* private mode: the session's own */ } }

async function main() {
  const canvas = document.getElementById('dome');
  // wave 12 (slow fill on a Quest 2): when each step of the fill landed, in ms since the page began loading, for
  // window.__dome.state().fill on the headset (numbers only)
  const fill = { boot: null, presets: null, media: null, dealAsked: null, firstTile: null, halfTiles: null, allTiles: null };
  const mark = (k) => { if (fill[k] == null) fill[k] = Math.round(performance.now()); };
  // wave 9: the 2D entry page's title carries a fill line fed by these marks (index.html #note-fill); it only reads
  const page = { dealt: 0, total: 0, pictures: true };
  followFillLine({ el: document.getElementById('note-fill'), read: () => ({ fill, ...page }) });
  const b = await boot({ canvas });
  mark('boot');
  const { THREE, renderer, scene, world, xr, dome, switches } = b;
  const dbg = { lanes: {}, statsFrom: null, mediaCounts: null, error: null };

  // wave 5: the preset in force, resolved through core/input.js, is set on dome.preset before anything mounts
  let presets = null;
  try { presets = await installPresets({ dome, switches }); } catch (e) { dbg.error = 'presets: ' + (e && e.message); }
  mark('presets');
  dome.on('preset', (p) => {   // the flat page's own colours (index.html) follow the palette too
    if (!p || !p.palette || typeof document === 'undefined') return;
    document.documentElement.style.setProperty('--dome-ink', p.palette.ink);
    document.documentElement.style.setProperty('--dome-pale', p.palette.pale);
  });

  const media = createMedia({ THREE, renderer, dome });   // the media reads dome.preset itself, so its first pool ask is the preset's niches
  if (dome.preset && typeof media.setNiches === 'function') media.setNiches(dome.preset.niches);   // the first pool asks for them
  try { dbg.mediaCounts = await media.load(); } catch (e) { dbg.error = 'manifest: ' + (e && e.message); }
  mark('media');
  page.pictures = media.items.length > 0;
  const st = await readStats();
  dbg.statsFrom = { desktop: st.desktop, local: st.local };

  let dealer = null, focus = null;
  const dfeed = createDomeFeed({ items: media.items, count: 24, statsSeed: st.seed, save: saveStats });
  // focus talks to whichever dealer is current (a density pick builds a new one)
  const dealerRef = {
    swap: (...a) => (dealer ? dealer.swap(...a) : null),
    turnPage: (...a) => (dealer ? dealer.turnPage(...a) : null),
    setFocused: (i) => { if (dealer) dealer.setFocused(i); },
    setWarm: (i) => { if (dealer) dealer.setWarm(i); },
    setGaze: (az, el) => { if (dealer) dealer.setGaze(az, el); },
    slot: (i) => (dealer ? dealer.slot(i) : null),
    videoOf: (i) => (dealer ? dealer.videoOf(i) : null),
  };
  function wire(tileSet) {
    dealer = createDealer({ media, dfeed, shell, dome });
    dealer.bind(tileSet);
    dfeed.setCount(tileSet.tiles.length);
    mark('dealAsked');
    dealer.dealPage(dfeed.turn('next'), 0, 0.2);   // the first page spreads from straight ahead
  }
  // wave 6 (lane FRAMES): every tile program compiled before it is first drawn (shell/tiles.js warm), at mount, at each
  // session start and for each density rebuild, so watching a tile for the first time never compiles in that frame
  const warmTiles = (set) => { if (set && set.warm) set.warm(renderer, b.activeCamera(), scene); };
  const shell = mountShell({ THREE, world, dome, switches, onRebuild: (tileSet) => {
    if (focus) focus.reset();
    if (dealer) dealer.dispose();
    warmTiles(tileSet);
    wire(tileSet);
  } });
  warmTiles(shell.tiles);
  if (shell.tiles && media.items.length) wire(shell.tiles);
  focus = switches.familyOff('focus') ? null
    : mountFocus({ THREE, xr, dome, world, boot: b, getTiles: () => shell.tiles, dealer: dealerRef, dfeed });

  b.onFrame((dt) => {
    if (fill.allTiles == null && dealer && shell.tiles) {
      const n = (dealer.counts && dealer.counts.dealt) || 0, all = shell.tiles.tiles.length;
      page.dealt = n; page.total = all;
      if (n >= 1) mark('firstTile');
      if (n >= all / 2) mark('halfTiles');
      if (n >= all) mark('allTiles');
    }
    if (focus) focus.frame(dt);
    if (dealer) dealer.frame(dt, depthNorm(dome.depth));
    shell.frame(dt);
  });

  const tilt = parseInt(b.params.get('tilt'), 10);
  if (tilt > 0) dome.setTilt(tilt);

  // ---- the other lanes -------------------------------------------------------------------
  const lanes = [];
  const apis = {};   // the lanes' own probe handles (air: popNearestGaze, stats ...), for window.__dome
  for (const area of LANES) {
    try {
      const m = await import(`./${area}/index.js`);
      if (!m || typeof m.mount !== 'function') { dbg.lanes[area] = 'no mount'; continue; }
      const h = await m.mount({ THREE, renderer, scene, world, xr, dome, media });
      lanes.push(h);
      if (h && h.api) apis[area] = h.api;
      dbg.lanes[area] = 'mounted';
    } catch (e) {
      dbg.lanes[area] = 'skipped';
    }
  }

  // wave 5: the niche card (asked for on the session's start when nothing chose a preset), then the one first
  // 'preset' with first: true, heard by every lane that mounted above
  let card = null;
  if (presets) {
    try { card = mountCard({ THREE, xr, dome, boot: b }); lanes.push(card); dbg.lanes.card = 'mounted'; } catch (e) { dbg.lanes.card = 'skipped'; }
    presets.start();
  }

  // wave 9 (dome/onboard): the title and fill bar over the hold while the dome fills (per deal: a niche pick starts
  // the count again), the welcome card once per device when the hold lets go, the line under a Quest window. After
  // the card, so on a first visit the card is up before the title asks where to stand.
  let onboard = null;
  try {
    onboard = mountOnboard({ THREE, xr, dome, boot: b, card,
      getDeal: () => (dealer && shell.tiles ? { dealt: (dealer.counts && dealer.counts.dealt) || 0, total: shell.tiles.tiles.length,
        sw: dealer.switchStats ? dealer.switchStats() : null } : null) });
    lanes.push(onboard);
    dbg.lanes.onboard = 'mounted';
  } catch (e) { dbg.lanes.onboard = 'skipped'; }

  // wave 6 (lane FRAMES): at each session start, after every lane has built its things for it (their 'start' listeners
  // were added above, so they run first), every material in the scene gets its program, hidden ones included
  // (renderer.compile walks them all): the credit mark, a panel or a depth copy shown later then costs no compile in
  // the frame it first appears. Under the session's entry fade; a program already made is only looked up.
  const warmScene = () => { try { renderer.compile(scene, b.activeCamera()); } catch (e) { /* compiled on first use */ } };
  xr.on('start', warmScene);
  warmScene();

  window.addEventListener('pagehide', () => {
    dfeed.flush();
    for (const h of lanes) { try { if (h && h.dispose) h.dispose(); } catch (e) { /* ignore */ } }
  });

  window.__dome = {
    dome,
    boot: b,   // the probe measures the eye views and projects tiles through it
    state() {
      return {
        presenting: !!xr.presenting, depth: dome.depth, dim: dome.dim, tiltStep: dome.tiltStep,
        focus: dome.focus ? { kind: dome.focus.kind, pinned: dome.focus.pinned, distance: dome.focus.distance, live: !!dome.focus.media, tile: dome.focus.tile } : null,
        density: shell.density, page: dfeed.pageIndex, candidates: dfeed.candidateCount, statCount: dfeed.statCount(),
        dealer: dealer ? dealer.stats() : null, focusState: focus ? { ...focus.state } : null,
        media: { ...dbg.mediaCounts, ...media.stats }, video: { ...media.video }, statsFrom: dbg.statsFrom, lanes: { ...dbg.lanes },
        options: switches.listOptions().map((o) => ({ name: o.name, value: o.value })), error: dbg.error,
        turn: b.turnState(), fill: { ...fill }, host: b.host ? b.host() : null,
        preset: presets ? presets.stats() : null, card: card ? card.stats() : null,
        onboard: onboard ? onboard.stats() : null, holds: b.holds ? b.holds() : null,
        clear: '#' + b.clearColour.toString(16).padStart(6, '0'), hold: +b.holdLevel.toFixed(3),
      };
    },
    presets,
    /** For the probe: look at tile i (its live angles), as the head would. */
    tileAngles(i) { const t = shell.tiles && shell.tiles.tiles[i]; return t ? { ...t.cur } : null; },
    tileCount() { return shell.tiles ? shell.tiles.tiles.length : 0; },
    /**
     * Wave 6 (lane FRAMES): the frame meter for the real headset, numbers only (core/frames.js, core/boot.js frames()),
     * with the picture upload queue's counts (feed/uploads.js), the clips' live uploads so far, the tiles and the
     * density. Cheap: read it as often as you like; nothing here is computed until it is asked for.
     */
    frames() {
      const f = b.frames();
      if (!f) return null;
      f.queue = media.uploads ? media.uploads.stats() : null;
      f.videoUploads = media.video ? media.video.uploads : null;
      f.tiles = shell.tiles ? shell.tiles.tiles.length : 0;
      f.density = Number(shell.density) || null;
      return f;
    },
    lanes: apis,
  };
}

main().catch((e) => { console.error(e); window.__domeBootError = String(e && e.message || e); });
