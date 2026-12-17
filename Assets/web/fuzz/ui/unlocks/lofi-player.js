// The game owns movement, scaling, audio routing and the lifetime of this object.
import { mountVolumeSlider } from './volume-slider.js';
import { phoneTag, phoneToyCss } from './phone-toy.js';  // phone cockpit
import { readMedia, remoteFile } from '../media-base.js';  // CCP 7.4.3: tracks the host keeps off disk
import { frameRect } from '../perf.js';
import { isChristmas } from '../../sim/season.js';  // lane X (Christmas): the stations' seasonal songs, in season only
/* Phone cockpit (handoff-1129/tc-phone-cockpit, owner: "make its waveform bigger with play/pause and skip clearly visible on
 * it, the animation below unchanged"): the pill fills the width, play/pause and skip sit on a tall waveform, the desk art
 * under it is untouched. Back stays on the opened radio. */
/* lane T (2026-12-01, handoff-1130/tc-playtest/FIX-BRIEF.md call 5, owner: "make them bigger (44 px tap pads with a gap
 * between them). The art is styled to them, so enlarging the art is fine. NO topmost behaviour"): Play, Next and Back are
 * 44 px buttons whose 44 px pads never touch (an 8 px gap), the Play disc and the Next and Back marks drawn to that size;
 * the buttons stand on the waveform, which fills the row behind them (the owner's earlier "play/pause and skip clearly visible on it"); the track line
 * keeps a 12 px floor (call 7). Phone cockpit only: the desktop radio is untouched, and it is never raised over anything. */
/* The resting radio is the pill over the desk art, its track line on one line; on a short screen (an iPhone SE: its slot
 * is about 104 x 100 px) there is no room for the art under 44 px buttons, so the resting radio is the pill alone there
 * and the art comes back when it is pinched open. Its phone aspect follows (measured: about 107 x 158 with the art). */
const RADIO_SHORT = '(max-height: 700px)';
export const RADIO_ASPECT = Object.freeze({ withArt: 0.675, pillOnly: 1.35 });
const radioAspect = () => (globalThis.matchMedia?.(RADIO_SHORT)?.matches ? RADIO_ASPECT.pillOnly : RADIO_ASPECT.withArt);
const LANE_T_RADIO_CSS = `
body.phone-cockpit .dk[data-phone-state] .fm-object .fm-pill{padding-left:3px;padding-right:3px}
body.phone-cockpit .dk[data-phone-state] .fm-object .fm-controls{position:relative;gap:8px;flex-wrap:nowrap;justify-content:flex-start;min-height:44px}
body.phone-cockpit .dk[data-phone-state] .fm-object .fm-pill .fm-controls :is(.fm-toggle,.fm-next,.fm-prev){z-index:1;width:44px;height:44px;font-size:21px}
body.phone-cockpit .dk[data-phone-state] .fm-object .fm-pill .fm-controls :is(.fm-next,.fm-prev){background:#ece4dae6;color:var(--fm-ink,#39303a)}
body.phone-cockpit .dk[data-phone-state] .fm-object .fm-wave{position:absolute;inset:0;width:100%;height:100%;margin:0}
body.phone-cockpit .dk[data-phone-state] .fm-object .fm-display{font-size:max(12px,.82em)}
body.phone-cockpit .dk[data-phone-state=prop] .fm-object.fm-still .fm-entry{white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
@media ${RADIO_SHORT}{
body.phone-cockpit .dk[data-phone-state=prop] .fm-object .fm-art{display:none}
}
`;
const PHONE_CSS = `
body.phone-cockpit .dk[data-phone-state] .fm-object .fm-pill{width:100%;padding:.3em .55em .35em;border-radius:1.1em;font-size:clamp(11px,7.6cqw,22px)}
body.phone-cockpit .dk[data-phone-state] .fm-object .fm-display{margin:0 .2em;font-size:.82em}
body.phone-cockpit .dk[data-phone-state] .fm-object .fm-controls{gap:.25em}
body.phone-cockpit .dk[data-phone-state] .fm-object .fm-pill button{width:2.3em;height:2.3em}
body.phone-cockpit .dk[data-phone-state] .fm-object .fm-wave{height:2.3em;margin-left:.3em}
body.phone-cockpit .dk[data-phone-state=prop] .fm-object .fm-prev,body.phone-cockpit .dk[data-phone-state=prop] .fm-object .vs-row{display:none}
${LANE_T_RADIO_CSS}
`;
const assets = new URL('../../assets/lofi/', import.meta.url);

/* Shared with the opening menu's radio (ui/menu-radio.js, owner 2026-12-17), so one engine and one queue serve both. */
/** The mixer source the radio plays on: the shop row's id, as ui/context.js names an unlock's sound. */
export const RADIO_SOURCE = 'lofi_radio';
/** Where the radio's files live (tracks.js src paths are relative to it). */
export const LOFI_BASE = assets.href;
/** Loads the radio's scripts (in season the seasonal envelopes too) and answers the player, globalThis.FuzzFM. */
export function loadFm(season) {
  const files = ['tracks.js', 'art.js', 'waveforms.js', 'player.js', ...(season ? ['christmas-waves.js'] : [])];
  return Promise.all(files.map(name => import(new URL(name, assets).href))).then(() => globalThis.FuzzFM);
}
/** CCP 7.4.3: a track not shipped plays from caps.media.lofi; with caps.media but no base (Offline Mode) it is skipped. */
export function fmMedia(caps) {
  const media = readMedia(caps);
  return { remote: media.lofi ? track => remoteFile(media.lofi, track.src) : null, skipMissing: media.known };
}
/** The radio's stylesheet, once per page. */
export function fmCss(doc) {
  if (doc.querySelector('link[data-lofi-css]')) return;
  const css = doc.createElement('link');
  css.rel = 'stylesheet';
  css.href = new URL('player.css', assets).href;
  css.dataset.lofiCss = '';
  doc.head.append(css);
}

export function mountLofi(ctx) {
  // Phone cockpit: alive, always on screen as the whole prop while it holds a place.
  const host = ctx.dock({ title: 'Lo-fi Radio', width: 292, reserveHeight: 274, phone: { kind: 'alive', fits: true, get aspect() { return radioAspect(); }, minW: 120 }   /* measured whole at slot width: the pill over the desk art (113 x 137); lane T 2026-12-01: read per layout (RADIO_ASPECT) */ });
  ctx.css(PHONE_CSS); phoneToyCss(ctx);
  fmCss(host.ownerDocument);
  let player = null, removed = false;
  /* lane X (Christmas, 2026-12-16): asked once at mount; off season the seasonal envelopes are never fetched and the
   * player leaves the seasonal rows out of every queue (assets/lofi/player.js queueFor). */
  const season = isChristmas() ? 'christmas' : null;
  loadFm(season).then((FM) => {
    if (removed) return;
    player = FM.mount(host, {
      niche: ctx.pick('f5'),
      season,
      base: LOFI_BASE,
      ...fmMedia(ctx.caps),   // CCP 7.4.3: remote and skipMissing from caps.media
      autoplay: ctx.store.get('playing') !== false,
      onIntent: playing => ctx.store.set('playing', playing),
      openStream: (url) => {
        const s = ctx.audio.stream(url, { bus: 'podcast', autoplay: false });
        s.el?.addEventListener('ended', () => ctx.emit('sticker', { key: 'track' }));   // Sticker Book: Tuned In
        return s;
      },
    });
    /* Owner 2026-11-08: a quiet volume line under the controls, the same level as the HUD mixer's Lo-fi Radio row. */
    for (const b of host.querySelectorAll('.fm-toggle, .fm-next, .fm-prev')) b.classList.add('ph-hit');
    const pill = host.querySelector('.fm-pill');
    if (pill) mountVolumeSlider(ctx, pill, { label: 'Radio volume', ink: 'var(--fm-ink)', ring: '#fffaf0' });
  }).catch(() => {
    if (!removed) ctx.toast('Lo-fi Radio could not load.');
  });
  ctx.frame((_dt, now) => {
    if ((host.dock?.visible ?? frameRect(host).width > 0) && !phoneTag(host)) player?.tick(now, ctx.gentle || ctx.reduced);
  });
  return { off() { removed = true; player?.destroy(); } };
}
