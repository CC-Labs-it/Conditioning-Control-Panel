import { createLinuxScale, linuxGameRenderer } from '../../shared/linux-render.js';

/** Conservative defaults plus a resolution fallback for slow devices. */
export function createRenderBudget(device = {}, pixelRatio = 1) {
  const adaptive = linuxGameRenderer(device) ? createLinuxScale() : null;
  const mobile = /Android|iPhone|iPad|Mobile/i.test(device.userAgent || '') ||
    (device.maxTouchPoints > 1 && /Macintosh/i.test(device.userAgent || '')) ||
    (device.deviceMemory > 0 && device.deviceMemory <= 4) ||
    (device.hardwareConcurrency > 0 && device.hardwareConcurrency <= 4);
  let scale = 1, samples = 0, slow = 0;
  return {
    mobile,
    dpr(width = 1, height = 1) {
      const pixels = mobile ? 900000 : 1500000;
      return Math.min(pixelRatio, mobile ? 1 : 1.25, Math.sqrt(pixels / Math.max(1, width * height))) * scale;
    },
    sample(elapsed, target, mode = 'auto', opts) {
      const transient = !!opts?.mediaBusy;
      if (adaptive) {
        if (mode === 'full') {
          if (scale === 1) return false;
          adaptive.reset();
        } else if (!adaptive.sample(elapsed, Math.max(target, 1000 / 30), { transient })) return false;
        scale = adaptive.scale;
        return true;
      }
      // Ignore loading/resume stalls; avoid oscillating quality and allocation churn.
      if (transient) { samples = slow = 0; return false; }
      if (elapsed > 250 || elapsed <= 0) return false;
      samples++; if (elapsed > target * 1.45) slow++;
      if (samples < 150) return false;
      const reduce = slow / samples > .3 && scale > .6;
      samples = slow = 0;
      if (reduce) scale = Math.max(.6, scale * .85);
      return reduce;
    },
    debug: () => ({mobile, scale}),
  };
}
