/* ============================================================================
 * dome/house/help/device.js - what the player holds, and what each control is
 * called and drawn as on it (lane ONBOARD, owner 2026-12-10: "consider what
 * device do they got attached, is it a meta quest? do we need to customize the
 * onboarding for other devices?").
 *
 * detectDevice reads the session's input sources (XRInputSource.profiles,
 * handedness, hand, gamepad). A letter is only ever named for a profile whose
 * printed letters are known; everything else is named by role, from what the
 * gamepad really has:
 *   letters  X Y on the left, A B on the right: Meta Quest touch (Quest 3, 3S,
 *            2, Pro, Rift), Pico 4 and Neo 3, Vive Focus 3 and Cosmos, Reverb G2
 *   generic  any other controller: "the upper button on the left controller"
 *            when the left gamepad has that button, else the yellow options
 *            line and the trigger (the Valve Index: its profile reports no such
 *            button); "touchpad" when the gamepad has no stick
 *   hands    hand tracking: pinch, no buttons, no stick
 *   gaze     Apple Vision Pro's look and pinch (lane HSUX, owner 2026-12-10): a
 *            transient-pointer source (targetRayMode 'transient-pointer', the
 *            'generic-hand-select' profile, no gamepad) that exists only while
 *            the fingers pinch; look at a thing and pinch, never a stick or a
 *            button, the options reach is the yellow options line. Safari on
 *            visionOS reports a Mac user agent, and no Mac browser presents
 *            immersive-vr, so a Mac user agent inside VR reads as gaze too
 *            (between pinches, and with only tracked hands showing)
 *   desk     the flat page: the mouse and the keyboard's Y
 * A headset with no controller awake yet reads as letters in the Quest browser
 * (by its user agent) and as generic anywhere else. Pure: node tests feed it
 * plain objects.
 * ==========================================================================*/

import { COPY } from '../contract.js';

/** One colour per control, the same on every card, the Y line, the options menu and the chip. */
// pass 22 (lane CARDS): still is the Stillness's grip, a warm amber nearer the charge ring's gold than the options
// yellow; laser is the Laser's grip and swing, a coral red (the beam itself takes the niche's second colour, which no
// card can follow, so this is a fixed stand-in for the owner to judge)
export const INK = Object.freeze({ options: '#ffe14d', trigger: '#5ee6ff', stick: '#8dff9d', look: '#c8a8ff', info: '#ffb3d9',
  still: '#4d94ff', laser: '#ff7a1f' });   // pass 24 (director): the ready colours of the game, blue for the slow-mo and orange for the Laser
const HUE = Object.freeze({ look: 'look', aim: 'look', trigger: 'trigger', stickLR: 'stick', stickUD: 'stick', options: 'options',
  gripL: 'still', gripR: 'laser', swing: 'laser' });
export const colorOf = (control) => INK[HUE[control] || 'info'];

const LETTERS = /^(meta-quest-touch|oculus-touch|pico-4|pico-neo3|htc-vive-focus-3|htc-vive-cosmos|hp-mixed-reality)/;
const dev = (o) => Object.freeze({ kind: 'generic', key: null, button: false, stick: null, ...o });
export const DESK = dev({ kind: 'desk', key: 'Y' });
export const QUEST = dev({ kind: 'letters', key: 'Y', button: true, stick: 'stick' });

export const GAZE = dev({ kind: 'gaze' });
/** A look-and-pinch input: the transient pointer (Apple Vision Pro), no gamepad. */
export const isGazeSource = (s) => !!s && !s.gamepad && (s.targetRayMode === 'transient-pointer' || [...(s.profiles || [])].includes('generic-hand-select'));

export function detectDevice({ sources = null, presenting = false, userAgent = '' } = {}) {
  if (!presenting) return DESK;
  const list = [...(sources || [])].filter(Boolean);
  const ctrl = list.filter((s) => !s.hand && s.gamepad);
  if (!ctrl.length) {
    if (list.some(isGazeSource) || /Macintosh|visionOS/i.test(userAgent)) return GAZE;
    if (list.some((s) => s.hand)) return dev({ kind: 'hands' });
    return /OculusBrowser|Quest/i.test(userAgent) ? QUEST : dev({ stick: 'stick' });
  }
  const profiles = ctrl.flatMap((s) => [...(s.profiles || [])]);
  const kind = profiles.some((p) => LETTERS.test(p)) ? 'letters' : 'generic';
  const buttons = (s) => ((s && s.gamepad && s.gamepad.buttons) || []).length;
  const axes = Math.max(...ctrl.map((s) => ((s.gamepad.axes) || []).length));
  const button = buttons(ctrl.find((s) => s.handedness === 'left')) > 5;     // OPTIONS_BUTTON: the left gamepad's button 5
  return dev({ kind, button, stick: axes >= 4 ? 'stick' : axes >= 2 ? 'touchpad' : null,
    key: !button ? null : kind === 'letters' ? 'Y' : null });
}
export const sigOf = (d) => [d.kind, d.key, d.button, d.stick].join('|');

// ---- the device the help lane draws for (the Y line of every panel reads it when it draws) ----
let current = QUEST;
export const device = () => current;
/** Returns true when the device changed. */
export function setDevice(d) { if (!d || sigOf(d) === sigOf(current)) return false; current = d; return true; }

/** What control is called on d, with [word] marks; '' for a plain line, null when d has no such control. */
export function phraseOf(control, d = current) {
  const t = COPY.controls[control];
  if (!t) return '';
  let s;
  if (control === 'options') s = d.kind === 'desk' ? t.desk : d.key ? t.letter : d.button ? t.button : d.kind === 'hands' || d.kind === 'gaze' ? t[d.kind] : t.none;
  else if (control === 'stickLR' || control === 'stickUD') s = d.stick ? t[d.stick] : null;
  // pass 22: a device column set to null means the device has no such control (the grips on hands and gaze)
  else s = Object.prototype.hasOwnProperty.call(t, d.kind) ? t[d.kind] : t.any;
  return s == null ? null : s.replace('{key}', d.key);
}
/** A rule's words as runs for wrapRuns ({} filled, [word] bold in the control's colour); null leaves the rule out. */
export function runsOf(text, control, d = current) {
  let s = String(text);
  if (s.includes('{}')) { const p = phraseOf(control, d); if (p == null) return null; s = s.replace('{}', p); }
  const color = colorOf(control);
  return s.split(/\[([^\]]*)\]/).map((t, i) => (i % 2 ? { text: t, bold: true, color } : { text: t })).filter((r) => r.text);
}
export const plainOf = (runs) => (runs || []).map((r) => r.text).join('');

/** The glyph of a control on d (glyphs.js draws it): { name, key?, dir? }. */
export function glyphOf(control, d = current) {
  if (control === 'look') return { name: d.kind === 'desk' ? 'aim' : 'eye' };
  if (control === 'aim') return { name: d.kind === 'gaze' ? 'eye' : 'aim' };
  if (control === 'trigger') return { name: d.kind === 'hands' || d.kind === 'gaze' ? 'pinch' : d.kind === 'desk' ? 'mouse' : 'trigger' };
  if (control === 'stickLR' || control === 'stickUD') return { name: 'stick', dir: control === 'stickLR' ? 'lr' : 'ud' };
  if (control === 'options') return d.button && d.kind !== 'desk' ? { name: 'pad', key: d.key } : { name: 'key', key: d.key };
  // pass 22 (lane CARDS): the grip on the handle (mirrored for the left hand); the flat page's Space bar and F key
  if (control === 'gripL') return d.kind === 'desk' ? { name: 'spacebar' } : { name: 'grip', dir: 'l' };
  if (control === 'gripR') return d.kind === 'desk' ? { name: 'key', key: 'F' } : { name: 'grip', dir: 'r' };
  if (control === 'swing') return { name: 'swing' };
  return { name: 'spark' };
}
