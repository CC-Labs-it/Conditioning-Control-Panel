/* ============================================================================
 * dome/sound/controls.js - the seam between the sound module and the menu.
 *
 * Lane A mounts dome/sound/index.js and dome/menu/index.js separately, in any
 * order, and either may be missing. The sound module registers what the menu
 * may ask of it here, keyed by the dome object; the menu looks it up at the
 * moment of each press, so mount order never matters and a page without the
 * sound module shows its rows as not there. Nothing in dome/core/state.js
 * changes for this.
 *
 * The controls object (all optional, the menu checks each):
 *   layer(name)      -> { on, level, value }   name 'lofi' | 'speech' | 'binaural'
 *   toggle(name)     switch a layer on or off
 *   step(name, dir)  next or previous track, voice or preset (dir +1 | -1)
 *   clip()           -> { mode, label, on, level, percent, routed, audio }
 *                       mode 'under' | 'duck' | 'solo' | 'off'; on = the Clip sound toggle and a heard mode
 *   stepClip(dir)    the next heard mode (under, duck, solo)
 *   toggleClip()     Clip sound on or off (from the picker's off it comes back on in the last heard mode)
 *   stepClipLevel(dir)  Clip volume 5 percent up or down
 * ==========================================================================*/

const registry = new WeakMap();

export function setControls(dome, controls) {
  if (!dome || typeof dome !== 'object') return;
  if (controls) registry.set(dome, controls); else registry.delete(dome);
}

export function getControls(dome) {
  return (dome && typeof dome === 'object' && registry.get(dome)) || null;
}
