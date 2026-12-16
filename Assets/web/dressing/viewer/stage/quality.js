// Dressing Room quality tier table and dynamic resolution adapter over shared/quality.js and shared/deviceClass.js.
// Pure (zero three.js dependency) so bare node tests exercise every hardware profile directly.
import { pickTier, isSoftwareGpu, createDynRes, dynLines } from '../../../shared/quality.js';
import { deviceClass, setDevice, setDeviceFlags, memoryGuard, memoryTier, parseSimProfile } from '../../../shared/deviceClass.js';

export { pickTier, createDynRes, dynLines, deviceClass, setDevice, setDeviceFlags, memoryTier, parseSimProfile };

/** Detect Linux WebKitGTK (shared-memory compositor fallback, matching shared/mediaAtlas.js). */
export function isLinuxWebKit(ua = globalThis.navigator?.userAgent || '') {
  const s = String(ua || '');
  return /Linux/.test(s) && /AppleWebKit\//.test(s) && !/(Chrome|Chromium|Edg|Firefox)\//.test(s);
}

/** Resolve Dressing Room rendering knobs from shared quality/device pillars. Look Bake passes bake:true for deterministic output. */
export function resolveDressingQuality({
  search = '',
  gpu = '',
  coarse = false,
  platform = null,
  ua = '',
  devicePixelRatio = 1,
  bake = false,
  hw = null,
} = {}) {
  if (bake) {
    return Object.freeze({
      tier: 'high',
      device: 'desktop',
      quality: 'high',
      swRender: false,
      shmCompositor: false,
      dprMax: 1,
      antialias: true,
      shadows: true,
      shadowMapPx: 2048,
      shadowBlurSamples: 12,
      hairPasses: 2,
      hairRate: 120,
      evictUnworn: false,
      dynRes: false,
    });
  }

  const params = new URLSearchParams(search || '');
  const qParam = (params.get('q') || '').toLowerCase();
  const qualityParam = (params.get('quality') || '').toLowerCase();
  const override = qualityParam === 'phone' || qualityParam === 'mid' || qualityParam === 'high'
    ? qualityParam
    : (qParam === 'low' ? 'phone' : (qParam === 'mid' || qParam === 'high' ? qParam : null));
  const ssParam = params.get('ss');
  const sim = parseSimProfile(search);
  const shmCompositor = Boolean(hw?.shmCompositor || sim?.hw?.shmCompositor || isLinuxWebKit(ua));
  const swRender = isSoftwareGpu(gpu, hw || sim?.hw || null);
  const effectiveHw = { ...(sim?.hw || {}), ...(hw || {}), swRender, shmCompositor };
  const device = deviceClass({ coarse, platform, simProfile: sim });
  const tier = pickTier({ override, coarse, webgl2: true, gpu, hw: effectiveHw });
  const dpr = Number.isFinite(devicePixelRatio) && devicePixelRatio > 0 ? devicePixelRatio : 1;

  let dprMax, shadows, shadowMapPx, shadowBlurSamples, antialias, hairPasses, hairRate;
  if (tier === 'high') {
    // Drop forced 2x supersampling on 1x displays unless ?ss=2 is explicitly requested.
    dprMax = ssParam === '1' ? 1 : (ssParam === '2' ? 2 : Math.min(Math.max(dpr, 1), 2));
    shadows = true;
    shadowMapPx = 2048;
    shadowBlurSamples = 12;
    antialias = true;
    hairPasses = 2;
    hairRate = 120;
  } else if (tier === 'mid') {
    dprMax = 1.0;
    shadows = true;
    shadowMapPx = 1024;
    shadowBlurSamples = 6;
    antialias = !shmCompositor;
    hairPasses = shmCompositor ? 1 : 2;
    hairRate = 60;
  } else {
    dprMax = 1.0;
    shadows = !swRender;
    shadowMapPx = swRender ? 0 : 512;
    shadowBlurSamples = 4;
    antialias = false;
    hairPasses = 1;
    hairRate = 60;
  }

  const quality = tier === 'phone' || swRender || shmCompositor ? 'low' : (tier === 'mid' ? 'mid' : 'high');
  const evictUnworn = memoryGuard(device, tier) === 'phone' || shmCompositor;

  return Object.freeze({
    tier,
    device,
    quality,
    swRender,
    shmCompositor,
    dprMax,
    antialias,
    shadows,
    shadowMapPx,
    shadowBlurSamples,
    hairPasses,
    hairRate,
    evictUnworn,
    dynRes: true,
  });
}

/** Publish the resolved device class and flags into shared/deviceClass.js live state. */
export function applyDeviceProfile(profile) {
  setDevice(profile.device);
  setDeviceFlags({ shmCompositor: profile.shmCompositor, swRender: profile.swRender });
  return profile;
}

/** Whether unworn addon GLBs should be evicted after thumbnail capture on the current live device. */
export function shouldEvictUnworn(profile) {
  if (!profile) return false;
  return memoryTier(profile.tier) === 'phone' || !!profile.shmCompositor;
}

/**
 * Dynamic resolution controller for Dressing Room's frame loop: samples only active non-paused frames,
 * resets its frame clock cleanly on resume so paused gaps never downscale, and guards against DPR thrashing.
 */
export function createDressingDynRes({ baseDpr = 1, onDpr = () => {}, rules } = {}) {
  const dyn = createDynRes(rules ? { rules } : {});
  const lines = dynLines(0);
  const base = Number.isFinite(baseDpr) && baseDpr > 0 ? baseDpr : 1;
  let lastTime = 0;
  let appliedDpr = base;
  const calcDpr = (scale) => Math.round(Math.max(0.5, base * scale) * 100) / 100;

  return {
    get scale() { return dyn.scale; },
    get dpr() { return appliedDpr; },
    reset(scale) {
      lastTime = 0;
      dyn.reset(scale);
      if (scale !== undefined) {
        const next = calcDpr(dyn.scale);
        if (Math.abs(next - appliedDpr) >= 0.01) {
          appliedDpr = next;
          onDpr(next);
        }
      }
    },
    sample(timeMs, active = true) {
      if (!active || !(timeMs > 0)) {
        lastTime = 0;
        return null;
      }
      if (!lastTime) {
        lastTime = timeMs;
        return null;
      }
      const frameMs = timeMs - lastTime;
      lastTime = timeMs;
      const nextScale = dyn.sample(frameMs, lines.target, lines.slow);
      if (nextScale == null) return null;
      const nextDpr = calcDpr(nextScale);
      if (Math.abs(nextDpr - appliedDpr) < 0.01) return null;
      appliedDpr = nextDpr;
      onDpr(nextDpr);
      return nextDpr;
    },
  };
}
