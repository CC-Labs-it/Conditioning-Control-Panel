/* ============================================================================
 * webhost/runConfig.js - the run setup, the per-descent config and the payout,
 * the way DtrhHostService.cs builds them, for the browser stand-in host.
 *
 * Pure: everything reads the meta store handed in (webhost/meta.js) and returns
 * plain objects, so node tests can check the numbers against the C# formulas.
 *
 * Sources, so the next reader can diff them:
 *   settings defaults      Models/AppSettings.cs (Chaos* fields, BouncingTextPool, MasterVolume)
 *   persistRunSetup        DtrhHostService.PersistRunSetup
 *   buildRunSetup          DtrhHostService.BuildRunSetup
 *   firstRunConfig         ChaosHappyPath.BuildFirstRunConfig
 *   configFromSettings     ChaosRunConfig.FromSettings + ChaosMeta.ApplyTo (ChaosUpgrades.cs)
 *   buildRunConfig         DtrhHostService.BuildRunConfig
 *   payoutFor              DtrhRunPayoutRule.For
 *   computePayout          DtrhHostService.OnRunEnded (the XP and Sparks numbers)
 * ==========================================================================*/

import { rankFor, asInt, asNum, asBool, asStr } from './meta.js';

/** AppSettings defaults for the fields the hub's setup writes. */
export function defaultSettings() {
  return {
    chaosDifficulty: 'Easy',
    chaosRunDurationSec: 180,
    chaosEndless: false,
    chaosMotionMode: 'Mixed',
    chaosWaveCount: 5,
    chaosEnabledVariants: null,
    chaosScreenShakeEnabled: true,
    chaosColorFlashesEnabled: true,
    chaosShakeIntensity: 0.8,
    chaosEffectIntensity: 0.85,
    chaosBoonDraftEnabled: true,
    chaosAllowCurses: true,
    chaosDartersEnabled: true,
    chaosAccessoryKey1: 'Q',
    chaosAccessoryKey2: 'E',
    // AppSettings._bouncingTextPool: the Intrusive Thoughts phrase pool, every line enabled.
    bouncingTextPool: {
      DEEPER: true, OBEY: true, SUBMIT: true, BLANK: true, EMPTY: true,
      MINDLESS: true, OBEDIENT: true, RELAX: true, SINK: true, DROP: true,
    },
    masterVolume: 32,
  };
}

const clamp = (v, lo, hi) => Math.min(hi, Math.max(lo, v));

export function normalizeSettings(raw) {
  const d = defaultSettings();
  const s = (raw && typeof raw === 'object') ? raw : {};
  for (const k of Object.keys(d)) if (!(k in s) || s[k] === undefined) s[k] = d[k];
  return s;
}

const DIFFICULTIES = ['Easy', 'Medium', 'Hard', 'Extreme'];
const MOTIONS = ['FloatUp', 'RainDown', 'RoamBounce', 'SideDrift'];
/** ChaosUpgrades.All ids (ChaosUpgrades.ById != null). */
const UPGRADE_IDS = new Set(['slow_fuses', 'silk_touch', 'popup_notification', 'pendulum_swing', 'draft4', 'extreme_tier', 'custom_duration', 'endless_mode']);
/** Enum.TryParse<ChaosDifficulty>: case-sensitive names, and C# also accepts the numeric form. */
function parseDifficulty(v) {
  if (typeof v === 'string' && DIFFICULTIES.includes(v)) return v;
  if (typeof v === 'string' && /^\s*\d+\s*$/.test(v)) { const n = Number(v); if (n >= 0 && n < DIFFICULTIES.length) return DIFFICULTIES[n]; }
  return null;
}
function parseMotion(v) {
  if (typeof v === 'string' && MOTIONS.includes(v)) return v;
  return null;   // "Mixed" (the default) and anything unknown = per-variant motion
}
const DIFFICULTY_MULT = { Easy: 1.0, Medium: 1.3, Hard: 1.7, Extreme: 2.2 };

/** DtrhHostService.PersistRunSetup: absent fields are left alone; ownership re-checked here. */
export function persistRunSetup(meta, setup) {
  if (!setup || typeof setup !== 'object') return;
  const S = meta.state;
  const s = normalizeSettings(meta.settings);
  const has = (k) => Object.prototype.hasOwnProperty.call(setup, k);
  if (has('difficulty')) s.chaosDifficulty = asStr(setup.difficulty) ?? s.chaosDifficulty;
  if (has('durationSec')) {
    const durMax = S.purchasedUpgrades.includes('custom_duration') ? 7200 : 1200;
    s.chaosRunDurationSec = clamp(asInt(setup.durationSec) ?? 960, 60, durMax);
  }
  if (has('waveCount')) s.chaosWaveCount = clamp(asInt(setup.waveCount) ?? 5, 1, 12);
  if (has('endless')) s.chaosEndless = (asBool(setup.endless) ?? false) && S.purchasedUpgrades.includes('endless_mode');
  if (has('motion')) s.chaosMotionMode = asStr(setup.motion) ?? s.chaosMotionMode;
  if (has('enabledVariants')) {
    s.chaosEnabledVariants = setup.enabledVariants === null ? null
      : (Array.isArray(setup.enabledVariants) ? setup.enabledVariants.map((v) => String(v)) : s.chaosEnabledVariants);
  }
  if (has('effectIntensity')) s.chaosEffectIntensity = clamp(asNum(setup.effectIntensity) ?? 0.85, 0.2, 1.5);
  if (has('colorFlashes')) s.chaosColorFlashesEnabled = asBool(setup.colorFlashes) ?? true;
  if (has('boonDraftEnabled')) s.chaosBoonDraftEnabled = asBool(setup.boonDraftEnabled) ?? true;
  if (has('allowCurses')) s.chaosAllowCurses = asBool(setup.allowCurses) ?? true;
  if (has('dartersEnabled')) s.chaosDartersEnabled = asBool(setup.dartersEnabled) ?? true;
  if (has('key1')) s.chaosAccessoryKey1 = asStr(setup.key1) ?? s.chaosAccessoryKey1;
  if (has('key2')) s.chaosAccessoryKey2 = asStr(setup.key2) ?? s.chaosAccessoryKey2;
  meta.setSettings(s);
}

/** DtrhHostService.BuildRunSetup: the raw saved choices (the hub gates them visually). */
export function buildRunSetup(meta) {
  const s = normalizeSettings(meta.settings);
  return {
    difficulty: s.chaosDifficulty,
    durationSec: s.chaosRunDurationSec,
    endless: s.chaosEndless,
    waveCount: s.chaosWaveCount,
    motion: s.chaosMotionMode,
    enabledVariants: s.chaosEnabledVariants,
    effectIntensity: s.chaosEffectIntensity,
    colorFlashes: s.chaosColorFlashesEnabled,
    boonDraftEnabled: s.chaosBoonDraftEnabled,
    allowCurses: s.chaosAllowCurses,
    dartersEnabled: s.chaosDartersEnabled,
    key1: s.chaosAccessoryKey1,
    key2: s.chaosAccessoryKey2,
  };
}

/** ChaosRunConfig's defaults (every knob neutral). */
function baseConfig() {
  return {
    difficulty: 'Easy',
    durationSec: 180,
    waveCount: 5,
    endless: false,
    motionOverride: null,
    enabledVariants: null,
    screenShakeEnabled: true,
    colorFlashesEnabled: true,
    shakeIntensity: 0.8,
    effectIntensity: 0.85,
    boonDraftEnabled: true,
    allowCurses: true,
    dartersEnabled: true,
    draftAutoResumeSec: 15,   // ChaosModeService.DraftAutoResumeSecDefault
    fuseTimeMult: 1.0,
    magnetEnabled: false,
    baseMult: 1.0,
    sparkGainMult: 1.0,
    draftChoices: 3,
    hitboxScale: 1.0,
    popupHeartEnabled: false,
    pendulumSwing: false,
    spawnRateMult: 1.0,
    sinChance: 0.5,
    scriptedFirstRun: false,
  };
}

/** ChaosHappyPath.BuildFirstRunConfig: the naked scripted classroom for the very first descent. */
export function firstRunConfig() {
  return Object.assign(baseConfig(), {
    scriptedFirstRun: true,
    difficulty: 'Easy',
    durationSec: 180,
    waveCount: 5,
    enabledVariants: ['flash', 'subliminal'],
    boonDraftEnabled: false,
    allowCurses: false,
    dartersEnabled: false,
    spawnRateMult: 0.6,
    sinChance: 0.0,
  });
}

/** ChaosRunConfig.DefaultSinChance: 0 before run 2, then 0.25 -> 0.5 by run 10. */
export function defaultSinChance(runsCompleted) {
  if (runsCompleted < 2) return 0.0;
  if (runsCompleted >= 10) return 0.5;
  const t = (runsCompleted - 2) / (10 - 2);
  return 0.25 + (0.5 - 0.25) * t;
}

const isUpgradeActive = (S, id) => S.purchasedUpgrades.includes(id) && !S.disabledUpgrades.includes(id);

/** ChaosMeta.ApplyTo: every owned and switched-on habit shapes the config. */
function applyUpgrades(S, cfg) {
  for (const id of S.purchasedUpgrades) {
    if (!isUpgradeActive(S, id)) continue;
    switch (id) {
      case 'slow_fuses': cfg.fuseTimeMult *= 1.15; break;
      case 'silk_touch': cfg.hitboxScale = 1.25; cfg.magnetEnabled = true; break;
      case 'popup_notification': cfg.popupHeartEnabled = true; break;
      case 'pendulum_swing': cfg.pendulumSwing = true; break;
      case 'draft4': cfg.draftChoices = 4; break;
      default: break;   // extreme_tier / custom_duration / endless_mode: Apply is a no-op
    }
  }
}

/** ChaosRunConfig.FromSettings. */
export function configFromSettings(meta) {
  const S = meta.state;
  const s = normalizeSettings(meta.settings);
  const cfg = baseConfig();
  cfg.sinChance = defaultSinChance(S.runsCompleted);
  // UNLOCK GATE LEFT OPEN (web wave 1): C# runs the saved pill through
  // ChaosRunConfig.ClampDifficulty, which walks it down while
  // RevealService.IsUnlocked(PillTeasing / PillRelentless / PillInescapable) is false.
  cfg.difficulty = parseDifficulty(s.chaosDifficulty) || 'Easy';
  const durMax = S.purchasedUpgrades.includes('custom_duration') ? 7200 : 1200;
  cfg.durationSec = clamp(Math.trunc(s.chaosRunDurationSec), 60, durMax);
  cfg.waveCount = clamp(Math.trunc(s.chaosWaveCount), 1, 12);
  cfg.endless = !!s.chaosEndless && S.purchasedUpgrades.includes('endless_mode');
  cfg.motionOverride = parseMotion(s.chaosMotionMode);
  // ChaosRunConfig.ClampVariants: both RevealIds.VariantVideo / VariantHtlink predicates are
  // `() => true` since 2026-07, so the saved list passes through untouched, as here.
  cfg.enabledVariants = s.chaosEnabledVariants;
  cfg.screenShakeEnabled = !!s.chaosScreenShakeEnabled;
  // UNLOCK GATE LEFT OPEN: C# passes this through Safety.GentleVisuals.ColourFlashes (off while
  // the app's photosensitivity switch is on); the browser has no such app setting yet.
  cfg.colorFlashesEnabled = !!s.chaosColorFlashesEnabled;
  cfg.shakeIntensity = clamp(s.chaosShakeIntensity, 0.0, 1.0);
  cfg.effectIntensity = clamp(s.chaosEffectIntensity, 0.2, 1.5);
  cfg.boonDraftEnabled = !!s.chaosBoonDraftEnabled;
  cfg.allowCurses = !!s.chaosAllowCurses;
  cfg.dartersEnabled = !!s.chaosDartersEnabled;
  applyUpgrades(S, cfg);
  return cfg;
}

/** DtrhHostService.BuildRunConfig: the wire runConfig for one descent. */
export function buildRunConfig(meta, cfg) {
  const S = meta.state;
  const s = normalizeSettings(meta.settings);
  const thoughts = [];
  for (const [k, on] of Object.entries(s.bouncingTextPool || {})) if (on) thoughts.push(k);
  const flags = {};
  for (const k of ['seenDefuseTutorial', 'seenFocusTip', 'seenHeatTeach', 'seenRippleTeach', 'seenEcho', 'seenChaperone',
    'seenTease', 'seenBound', 'seenBrittle', 'seenGoldFirst', 'seenBarkDefuseFirst', 'seenBarkDefuseNoFocus',
    'seenBarkDefuseRelease', 'seenBarkClickDetonate', 'seenBraindrain', 'seenFirstSin', 'seenDuoDemo']) flags[k] = !!S[k];
  return {
    difficulty: cfg.difficulty,
    difficultyMult: DIFFICULTY_MULT[cfg.difficulty] || 1.0,
    durationSec: cfg.durationSec,
    waveCount: cfg.waveCount,
    endless: cfg.endless,
    effectIntensity: cfg.effectIntensity,
    enabledVariants: cfg.enabledVariants,
    motionOverride: cfg.motionOverride,
    fuseTimeMult: cfg.fuseTimeMult,
    baseMult: cfg.baseMult,
    sparkGainMult: cfg.sparkGainMult,
    spawnRateMult: cfg.spawnRateMult,
    colorFlashes: cfg.colorFlashesEnabled,
    screenShake: cfg.screenShakeEnabled,
    shakeIntensity: cfg.shakeIntensity,
    boonDraftEnabled: cfg.boonDraftEnabled,
    allowCurses: cfg.allowCurses,
    dartersEnabled: cfg.dartersEnabled,
    draftChoices: cfg.draftChoices,
    draftAutoResumeSec: cfg.draftAutoResumeSec,
    sinChance: cfg.sinChance,
    scriptedFirstRun: cfg.scriptedFirstRun,
    hitboxScale: cfg.hitboxScale,
    magnetEnabled: cfg.magnetEnabled,
    popupHeartEnabled: cfg.popupHeartEnabled,
    pendulumSwing: cfg.pendulumSwing,
    ownedHabitIds: S.purchasedUpgrades.filter((id) => isUpgradeActive(S, id)
      && id !== 'extreme_tier' && id !== 'custom_duration' && id !== 'endless_mode' && UPGRADE_IDS.has(id)),
    rankIndex: rankFor(S.runsCompleted),
    runsCompleted: S.runsCompleted,
    equippedStartBoon: S.equippedStartBoon,
    thoughtTexts: thoughts,
    levels: JSON.parse(JSON.stringify(S.lifetimeBoonLevels || {})),
    consumableSlots: S.consumableSlots,
    discoveredCodexIds: S.discoveredCodexIds.slice(),
    craftedItems: JSON.parse(JSON.stringify(S.craftedItems || {})),
    pinnedBoonId: S.pinnedBoon,
    denialArmed: S.denialArmed,
    flags,
  };
}

/** DtrhHostService.OnRequestRun: persist the setup, then deal the classroom or the settings run.
 *  Returns { runConfig, scripted, rebroadcast } so the caller can mirror the C# message order. */
export function dealRun(meta, setup) {
  if (setup && typeof setup === 'object') persistRunSetup(meta, setup);
  const S = meta.state;
  const force = !!S.forceScriptedRun;
  // web host only (VR wave 10): a save that skipped the tutorial (meta.js skip-tutorial) is dealt the ordinary descent
  const scripted = (S.runsCompleted === 0 && !S.tutorialSkipped) || force;
  const cfg = scripted ? firstRunConfig() : configFromSettings(meta);
  let rebroadcast = false;
  if (force) {
    // One-shot spent at deal time, persisted and rebroadcast so the page agrees.
    S.forceScriptedRun = false;
    meta.save();
    rebroadcast = true;
  }
  return { runConfig: buildRunConfig(meta, cfg), scripted, rebroadcast, difficulty: cfg.difficulty };
}

/** DtrhRunPayoutRule.For */
export function payoutFor(abandoned, configuredDurationSec, elapsedSec, hostElapsedSec = null) {
  const configured = Math.max(0, configuredDurationSec);
  if (!abandoned) return { paidDurationSec: configured, countsAsRun: true };
  let fallen = clamp(elapsedSec, 0, configured);
  if (typeof hostElapsedSec === 'number') fallen = Math.min(fallen, Math.max(0, hostElapsedSec) + 5.0);
  return { paidDurationSec: fallen, countsAsRun: fallen >= 60.0 };
}

/**
 * DtrhHostService.OnRunEnded's arithmetic, banked through the meta store. `o` is the page's
 * run-ended body; hostElapsedSec is our own clock since run-started (null when none was seen).
 * Returns the payout-result body plus the side records C# would have sent elsewhere.
 */
export function computePayout(meta, o, hostElapsedSec) {
  const S = meta.state;
  const score = asNum(o.score) ?? 0;
  const configuredSec = Math.max(1, asNum(o.durationSec) ?? 60);
  const elapsedSec = clamp(asNum(o.elapsedSec) ?? configuredSec, 0, configuredSec * 2);
  const diffMult = clamp(asNum(o.difficultyMult) ?? 1.0, 0.5, 5.0);
  const sparkGainMult = clamp(asNum(o.sparkGainMult) ?? 1.0, 0.5, 5.0);
  const diff = asStr(o.difficulty) ?? 'Gentle';
  const abandoned = asBool(o.abandoned) ?? false;
  const payout = payoutFor(abandoned, configuredSec, elapsedSec, hostElapsedSec);
  const durationSec = Math.max(1, payout.paidDurationSec);
  const durMin = durationSec / 60.0;
  const capBase = 250.0 * durMin * diffMult;
  const baseXp = Math.min(score, capBase);
  // App.SkillTree.GetTotalXpMultiplier() lives in the desktop app's skill tree; the browser has none.
  const skillMult = 1.0;
  const finalXp = baseXp * skillMult;
  const previousBest = S.bestScore;
  const sparksEarned = meta.awardRun({
    runDurationSec: durationSec,
    difficultyMult: diffMult,
    sparkGainMult,
    score,
    trickleDrops: asNum(o.trickleDrops) ?? 0,
    dripFeedMaxed: asBool(o.dripFeedMaxed) ?? false,
    bestCombo: asInt(o.bestCombo) ?? 0,
    defused: asInt(o.defused) ?? 0,
    elapsedSec,
  }, payout.countsAsRun);
  meta.syncReveals('run_end');
  let rankUp = null;
  const nowRank = rankFor(S.runsCompleted);
  if (nowRank > S.lastRankSeen) rankUp = ['Curious', 'Tempted', 'Slipping', 'Entranced', 'Devoted', 'Claimed'][nowRank];
  let bubblesPopped = 0;
  try { bubblesPopped = asInt(o.sessionStats && o.sessionStats.bubblesPopped) ?? 0; } catch (e) { bubblesPopped = 0; }
  return {
    result: {
      type: 'payout-result',
      baseXp,
      skillMult,
      finalXp,
      sparksEarned,
      previousBest,
      rankUp,
      dryRun: false,
      plan: null,
      daily_gift: false,
    },
    side: {
      abandoned, countsAsRun: payout.countsAsRun, paidDurationSec: durationSec, capBase,
      difficulty: diff, bubblesPopped,
    },
  };
}
