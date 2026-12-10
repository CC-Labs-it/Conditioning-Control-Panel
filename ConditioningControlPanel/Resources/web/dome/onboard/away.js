/* ============================================================================
 * dome/onboard/away.js - the line under a Quest window (wave 9, step 5).
 *
 * While a Quest window sits over the dome (dome 'away', core/host.js, wave 8)
 * the controllers' rays are gone, and nothing said why. One small line, locked
 * to the head in the style of the "via Scrolller" mark (engine/xr/credit.js:
 * the kit's small step, white, no glow, opacity only over 300 ms, never a ray
 * target), says the aim comes back when the window closes. It rises with
 * 'away' and leaves when 'away' ends or the session does.
 *
 * Centred and low in the view, above the credit mark's row, where a window
 * straight ahead leaves it showing.
 * ==========================================================================*/

export const AWAY_COPY = Object.freeze({ line: 'the aim comes back when the window closes' });
export const AWAY_LAYOUT = Object.freeze({ az: 0, el: -24, distanceM: 1.0 });
export const AWAY_FADE_MS = 300;
export const AWAY_OPACITY = 0.85;

/** createAwayLine({ THREE, kit, dome, createCanvas? }) -> { mount(parent), unmount(), tick(dt), get want, state() } */
export function createAwayLine({ THREE, kit, dome, createCanvas = null } = {}) {
  const T = kit.textPx('small');
  const W = Math.round(T * 22);
  const H = Math.round(T * 1.6);
  let panel = null, opacity = 0, want = false, shownFrames = 0, risen = 0;
  const off = dome && typeof dome.on === 'function' ? dome.on('away', (c) => {
    const next = !!(c && c.away);
    if (next && !want) risen++;
    want = next;
  }) : null;

  function mount(parent) {
    if (panel || !parent) return;
    panel = kit.createPanel({ THREE, width: W, height: H, name: 'dome-away-line', background: null, overlay: true,
      ...(createCanvas ? { createCanvas } : {}) });
    const line = panel.add(kit.text({ x: 0, y: 0, w: W, h: H, text: AWAY_COPY.line, size: 'small', weight: 500, color: '#fff',
      align: 'center', letterSpacing: 0.02 }));
    line.hit = () => null;
    panel.placeAt(AWAY_LAYOUT);
    opacity = 0;
    panel.setOpacity(0);
    panel.update(0);
    parent.add(panel.mesh);
  }
  function unmount() {
    if (!panel) return;
    panel.dispose();
    panel = null;
    opacity = 0;
    want = false;
  }
  /** One frame: ease toward 'away'. dt in seconds. */
  function tick(dt) {
    if (!panel) return;
    const target = want ? AWAY_OPACITY : 0;
    const step = (Math.max(0, Number(dt) || 0) * 1000 / AWAY_FADE_MS) * AWAY_OPACITY;
    if (opacity < target) opacity = Math.min(target, opacity + step);
    else if (opacity > target) opacity = Math.max(target, opacity - step);
    panel.setOpacity(opacity);
    if (opacity > 0) shownFrames++;
  }
  return {
    mount, unmount, tick,
    get want() { return want; },
    get panel() { return panel; },
    state: () => ({ mounted: !!panel, want, opacity: Math.round(opacity * 100) / 100, shownFrames, risen }),
    dispose() { unmount(); if (off) off(); },
  };
}

/** Wire it to the session: mount in xr.headLocked on 'start', tick on 'frame', free it on 'end'. */
export function installAwayLine({ THREE, kit, xr, dome, createCanvas = null } = {}) {
  if (!xr || typeof xr.on !== 'function') return null;
  const line = createAwayLine({ THREE, kit, dome, createCanvas });
  const offs = [];
  const onStart = () => line.mount(xr.headLocked);
  offs.push(xr.on('start', onStart));
  offs.push(xr.on('frame', (dt) => line.tick(dt)));
  offs.push(xr.on('end', () => line.unmount()));
  if (xr.presenting) onStart();
  return {
    line,
    state: () => line.state(),
    dispose() { for (const o of offs) { try { o(); } catch (e) { /* ignore */ } } line.dispose(); },
  };
}
