// Linux desktop WebKitGTK and the optional Electron game shell can land on
// software WebGL. Sample the work the player actually sees, including slow
// frames above 250 ms, without guessing the GPU from the renderer string.
export function linuxGameRenderer(device) {
  const ua = device.userAgent || '';
  return /Linux/.test(ua) && !/Android|Mobile/.test(ua) &&
    (/Electron\//.test(ua) || (/AppleWebKit\//.test(ua) && !/Chrom(e|ium)\//.test(ua)));
}

export function createLinuxScale() {
  const levels = [1, .8, .65];
  let index = 0, count = 0, slow = 0, time = 0, clear = 0;
  function reset() { count = slow = time = clear = 0; }
  return {
    get scale() { return levels[index]; },
    sample(ms, target, opts) {
      if (opts?.transient) { reset(); return false; }
      if (!(ms > 0 && ms <= 1000)) { reset(); return false; }
      time += ms;
      count++;
      if (ms > target * 1.5) slow++;
      if (time < 2000 || count < 6) return false;
      const before = index;
      clear = slow / count < .05 && time / count < target * 1.1 ? clear + time : 0;
      if (slow / count >= .4) index = Math.min(index + 1, levels.length - 1);
      else if (clear >= 10000) { index = Math.max(0, index - 1); clear = 0; }
      count = slow = time = 0;
      return index !== before;
    },
    reset() { reset(); index = 0; },
  };
}
