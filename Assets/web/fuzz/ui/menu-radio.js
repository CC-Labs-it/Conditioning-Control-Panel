/* ui/menu-radio.js - the lo-fi radio on the opening menu (owner 2026-12-17, after testing the menu in the app: "I think we
 * could have the lofi playing on the main menu (add also a little player to skip/pause/goback, etc - a simple one like the
 * one in game").
 *
 *   One engine: the in-game radio's own player (assets/lofi/player.js FuzzFM, its queue, its markup and CSS, pill only, no
 *   desk art) on the game's one audio kit, bus `podcast`, mixer source `lofi_radio` (the shop row's id, as in game), so the
 *   game's mute, master volume, the Lo-fi Radio level, pause, panic and host close all reach it the way they reach the run's
 *   radio. No new file, no new word.
 *   Everyone who sees the menu hears it. The radio is a shop row bought in a run, but what it plays is never unlocked bit by
 *   bit (the row says "plays every track, starting with your chosen theme"), so the menu plays the same queue: the saved
 *   run's theme first, the radio's own first station (Trance) when there is none. Nothing is granted, marked or counted: no
 *   sticker, no run or life write; the one write is the player's own play or pause, kept in extras.menuRadio beside the
 *   game's other sound choices (extras.muted, masterVolume, audioMix).
 *   Autoplay: a page may refuse sound before a press. The radio starts only when the page allows it (the kit already has a
 *   running context, or the first file's own play() is let through); refused, it shows paused and the play button starts it.
 *   Christmas: the in-game queue rule (assets/lofi/player.js queueFor), asked once per mount, the same as in game.
 *   Handover: stop() ends the player, its file and its frame loop and takes the source's row back out of the mixer, so a
 *   run never inherits either. The menu calls it when it hides for a visit and when it closes for a run. */

import { loadFm, fmMedia, fmCss, LOFI_BASE, RADIO_SOURCE } from './unlocks/lofi-player.js';
import { isChristmas } from '../sim/season.js';
import { BY_ID } from '../data/items.js';
import { brandText } from '../data/brand.js';

/** extras.menuRadio: false once the player paused the menu radio with its own button, true once they played it again. */
export const MENU_RADIO_KEY = 'menuRadio';
/** Whether the menu radio starts by itself: unless the player's last press on the menu paused it. */
export const menuRadioWanted = (extras) => extras?.[MENU_RADIO_KEY] !== false;
/** The frame budget of the wave and the title line: 30 a second, as the rest of the menu's drawing. */
export const MENU_RADIO_FRAME_MS = 33;
/** A missing or offline radio gives up after this many songs in a row that play from neither copy, and rests paused until a
 * press (assets/lofi/player.js options.maxMissed). The in-game radio passes none and walks the queue once round. */
export const MENU_RADIO_MAX_MISSED = 3;

/**
 * The menu's radio. audio: the game's kit (audio/kit.js). caps: the host's caps (caps.media). niche: the saved run's theme
 * (run.picks.f5) or null. extras / save: where the player's own choice is kept and how it is written (main.js saveRadio).
 * Answers { mount(slot, { win, calm, still, ready }) -> { stop() } }: one player at a time, carried across a hide and a show
 * (same track, playing or not as it was).
 */
export function menuRadio({ audio, caps = {}, niche = null, showLevel = true, extras = {}, save = () => {}, load = loadFm, christmas = isChristmas,
  label = brandText(BY_ID[RADIO_SOURCE]?.name || 'Lo-fi Radio') } = {}) {
  let index = 0, playing = menuRadioWanted(extras), live = null;
  return {
    mount(slot, { win = slot.ownerDocument?.defaultView, calm = () => false, still = () => false, ready = () => {} } = {}) {
      live?.stop();
      const want = playing;
      audio.mixer?.setListed?.(RADIO_SOURCE, showLevel);
      let player = null, dead = false, decided = !want, current = null, raf = 0, last = -Infinity;
      /* The start the page allows. A muted element proves nothing (a page lets muted sound through), so a muted game or
       * radio level shows paused; any other refusal than NotAllowedError is the file's own (the player's error path opens
       * the next one, and that is tried in turn). */
      function tryStart(s) {
        if (dead || decided || s !== current || !player || player.playing) return;
        if (audio.armed && !audio.needsGesture) { decided = true; player.play(); return; }
        const el = s?.el;
        if (!el || el.muted || !(el.volume > 0)) { decided = true; return; }
        let p;
        try { p = el.play(); } catch { decided = true; return; }
        Promise.resolve(p).then(() => {
          if (dead || s !== current) return;
          if (decided) { if (!player.playing) s.pause(); return; }   // the player pressed first: their press stands
          decided = true;
          audio.arm();
          player.play();
        }, (err) => { if (err?.name === 'NotAllowedError') decided = true; });
      }
      const season = christmas() ? 'christmas' : null;
      fmCss(slot.ownerDocument);
      load(season).then((FM) => {
        if (dead) return;
        player = FM.mount(slot, {
          niche, season, base: LOFI_BASE, ...fmMedia(caps),
          art: false, start: index, autoplay: false, maxMissed: MENU_RADIO_MAX_MISSED,
          onIntent: (on) => { decided = true; playing = on; extras[MENU_RADIO_KEY] = on; save(); },
          /* A saved pause (the player's own last press on the menu paused it) fetches nothing: the file is opened with
           * preload none, so no audio request is made until a play press. A page that refused sound keeps 'metadata', as the
           * player may press play at once. */
          openStream: (url) => {
            const preload = extras[MENU_RADIO_KEY] === false ? 'none' : 'metadata';
            const s = audio.stream(url, { bus: 'podcast', autoplay: false, preload, source: RADIO_SOURCE, sourceLabel: label });
            current = s;
            if (!decided) Promise.resolve().then(() => tryStart(s));
            return s;
          },
        });
        const frame = (t) => {
          raf = win.requestAnimationFrame(frame);
          if (t - last < MENU_RADIO_FRAME_MS || still()) return;
          last = t;
          player?.tick(t, !!calm());
        };
        raf = win.requestAnimationFrame(frame);
        ready();
      }).catch((err) => { if (!dead) console.error('menu radio:', err); });
      const me = {
        stop() {
          if (dead) return;
          dead = true;
          if (raf) win.cancelAnimationFrame(raf);
          if (player) { index = player.index; if (decided) playing = player.playing; player.destroy(); }
          player = null; current = null;
          slot.replaceChildren?.();
          audio.mixer?.unregister?.(RADIO_SOURCE);
          if (live === me) live = null;
        },
        get player() { return player; },
      };
      live = me;
      return me;
    },
    get state() { return { index, playing }; },
  };
}
