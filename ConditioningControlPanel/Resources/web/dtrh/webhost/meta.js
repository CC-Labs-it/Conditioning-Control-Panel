/* ============================================================================
 * webhost/meta.js - the chaos_meta save for the browser stand-in host.
 *
 * Inside the desktop app chaos_meta.json is C#-owned (ChaosMetaState.cs, kept
 * by ChaosMetaStore.cs) and the page only ever sends COMMANDS that
 * DtrhMetaBridge.cs validates. In web mode (index.html?host=web, no WebView2
 * host) this module plays that C# side: the same default state, the same
 * meta-command validation, the same end-of-run banking (ChaosMeta.AwardRunRewards)
 * and the same reveal sync (RevealService.Sync), so the page cannot tell the
 * difference. The save lives in localStorage under one versioned key.
 *
 * Pure on purpose: no window, no DOM, no network. The storage object and the
 * logger are handed in, so node tests can drive it with a plain Map.
 *
 * Port notes, kept beside the code they explain:
 *  - C# rounds with Math.Round, which is banker's rounding (half to even), and
 *    casts with truncation; roundHalfEven() and Math.trunc() keep the numbers
 *    identical to the app's.
 *  - Newtonsoft's camelCase contract resolver writes the snapshot, so property
 *    names here are the camelCase forms of the C# ones, and HashSet<string>
 *    fields travel as arrays (insertion order, like the C# HashSet in practice).
 *  - Barks and the gift bark C# fires from here have no voice in a browser;
 *    they are handed to log() and nothing else.
 * ==========================================================================*/

export const STORAGE_KEY = 'dtrh.webhost.v1';

/** ChaosMetaState.cs defaults, field for field (SchemaVersion 3). */
export function defaultMeta() {
  return {
    schemaVersion: 3,
    sparks: 0,
    purchasedUpgrades: [],
    purchasedDials: [],
    disabledUpgrades: [],
    extremeUnlocked: false,
    equippedStartBoon: null,
    discoveredCodexIds: [],
    lifetimeBoonLevels: {},
    activeLifetimeBoons: [],
    seenDefuseTutorial: false,
    seenBarkDefuseFirst: false,
    seenBarkDefuseNoFocus: false,
    seenBarkDefuseRelease: false,
    seenBarkClickDetonate: false,
    seenEcho: false,
    seenChaperone: false,
    seenTease: false,
    seenBound: false,
    seenBrittle: false,
    seenBraindrain: false,
    gold: 0,
    toyPockets: 0,
    accessoryPockets: 0,
    consumableSlots: 1,
    benchPurchases: [],
    giftGiven: false,
    lessonProgress: {},
    lessonsComplete: [],
    pendingReveals: [],
    seenReveals: [],
    firstTimesAwarded: [],
    seenIntroGuide: false,
    seenDuoDemo: false,
    seenSkipDebut: false,
    seenGoldFirst: false,
    seenDollhouse: false,
    seenFirstSin: false,
    seenFocusTip: false,
    seenRippleTeach: false,
    seenHeatTeach: false,
    seenWarrenWelcome: false,
    seenFirstReturn: false,
    forceScriptedRun: false,
    bubbleHintsLearned: [],
    lastRankSeen: 0,
    tutorialStage: 0,
    seenNarrativeLines: [],
    narrativeCooldownEnds: {},
    materials: {},
    discoveredRecipes: [],
    craftedItems: {},
    pinnedBoon: null,
    denialArmed: false,
    seenBoudoirIntro: false,
    paperwallSketches: [],
    runPresets: [],
    runsCompleted: 0,
    bestScore: 0,
    bestCombo: 0,
    totalDefused: 0,
    totalRunSeconds: 0,
    totalChannelSeconds: 0,
    // ---- web host only (VR wave 10), not a ChaosMetaState field: set by skip-tutorial below ----
    tutorialSkipped: false,
  };
}

/** Fields only the browser host keeps (WEB_ONLY): never reachable through set-flag, only through their own op. */
const WEB_ONLY = new Set(['tutorialSkipped']);
/** Every writable bool on ChaosMetaState: DtrhMetaBridge.FlagProp finds these by reflection. */
const BOOL_PROPS = new Set(Object.entries(defaultMeta()).filter(([k, v]) => typeof v === 'boolean' && !WEB_ONLY.has(k)).map(([k]) => k));

/** cheshireGuide.js TUTORIAL_STAGE.ARC_DONE: the Cheshire arc is over. */
export const TUTORIAL_DONE = 6;
/** The page event the skip fires after it applied (cheshireGuide.js listens for it on the web page only). */
export const TUTORIAL_SKIP_EVENT = 'dtrh:tutorial-skip';

/**
 * Is the tutorial still ahead of this save? True while a replay is pending, while the scripted first run would
 * be dealt (no descent banked and no skip), or while the Cheshire arc is short of done; a save from before the
 * tutorial (descents banked, stage 0) is not, because the guide stamps it done on its first read.
 */
export function tutorialOpen(S) {
  if (!S || typeof S !== 'object') return false;
  if (S.forceScriptedRun) return true;
  const runs = S.runsCompleted | 0;
  const stage = S.tutorialStage | 0;
  if (runs === 0 && !S.tutorialSkipped) return true;
  if (stage >= TUTORIAL_DONE) return false;
  return !(stage === 0 && runs > 0);
}
/** Every HashSet<string> on ChaosMetaState: DtrhMetaBridge.SetProp finds these by reflection. */
const SET_PROPS = new Set([
  'purchasedUpgrades', 'purchasedDials', 'disabledUpgrades', 'discoveredCodexIds', 'activeLifetimeBoons',
  'benchPurchases', 'lessonsComplete', 'pendingReveals', 'seenReveals', 'firstTimesAwarded',
  'bubbleHintsLearned', 'seenNarrativeLines', 'discoveredRecipes', 'paperwallSketches',
]);
const MAP_PROPS = ['lifetimeBoonLevels', 'lessonProgress', 'narrativeCooldownEnds', 'materials', 'craftedItems'];

// ---- id tables ported from C# ----
/** ChaosCraftingIds.cs */
export const CRAFT_MATERIALS = new Set(['silicone', 'makeup', 'pills', 'lace', 'lube', 'chrome']);
export const CRAFT_RECIPES = new Set([
  'slippery_slope', 'rubber_up', 'skeleton_key', 'locked_collar', 'the_cage',
  'ragdoll', 'porcelain', 'the_ballerina', 'the_compact', 'the_loom',
  'extensions', 'lipstick', 'the_hourglass', 'the_timepiece', 'the_ring_box',
  'the_corset', 'sugar_cube', 'the_shot', 'headphones', 'the_padlock',
  'the_pink_heart',
]);
export const CRAFT_CONSUMABLES = new Set(['slippery_slope', 'rubber_up', 'sugar_cube']);
/** ChaosLessons.cs ChaosFirstTimes.Amounts */
export const FIRST_TIME_AMOUNTS = { first_taste: 5, first_snap: 10, first_whisper: 10, first_yes: 15, first_play: 15 };
/** ChaosRevealService.cs BenchIds, the three console extras bench-buy still sells. */
const BENCH_EXTRAS = new Set(['start_mantra', 'diary', 'stats_panel']);
/** ChaosUpgrades.cs ChaosMeta.MAX_CONSUMABLE_SLOTS */
export const MAX_CONSUMABLE_SLOTS = 5;
/** DtrhMetaBridge.MaxRunPresets */
export const MAX_RUN_PRESETS = 5;
const PRESET_KEYS = [
  'difficulty', 'durationSec', 'waveCount', 'endless', 'key1', 'key2',
  'motion', 'effectIntensity', 'colorFlashes', 'boonDraftEnabled',
  'allowCurses', 'dartersEnabled', 'enabledVariants',
];
/** DtrhMetaBridge.OnboardingFlagNames, camelCased. */
const ONBOARDING_FLAGS = [
  'seenWarrenWelcome', 'seenFirstReturn', 'seenIntroGuide', 'seenDollhouse',
  'seenDefuseTutorial', 'seenFocusTip', 'seenRippleTeach', 'seenHeatTeach', 'seenGoldFirst',
  'seenBarkDefuseFirst', 'seenBarkDefuseNoFocus', 'seenBarkDefuseRelease', 'seenBarkClickDetonate',
  'seenEcho', 'seenChaperone', 'seenTease', 'seenBound', 'seenBrittle', 'seenBraindrain',
  'seenFirstSin', 'seenDuoDemo', 'seenSkipDebut',
  'seenBoudoirIntro',
];

// ---- ranks (ChaosRanks.cs) ----
export const RANK_NAMES = ['Curious', 'Tempted', 'Slipping', 'Entranced', 'Devoted', 'Claimed'];
const RANK_THRESHOLDS = [0, 3, 10, 25, 50, 100];
export const RANK = { Curious: 0, Tempted: 1, Slipping: 2, Entranced: 3, Devoted: 4, Claimed: 5 };
export function rankFor(runsCompleted) {
  for (let i = RANK_THRESHOLDS.length - 1; i >= 0; i--) if (runsCompleted >= RANK_THRESHOLDS[i]) return i;
  return 0;
}

// ---- C# number semantics ----
/** System.Math.Round(double): midpoint to even. */
export function roundHalfEven(x) {
  if (!Number.isFinite(x)) return x;
  const f = Math.floor(x);
  const d = x - f;
  if (d > 0.5) return f + 1;
  if (d < 0.5) return f;
  return (f % 2 === 0) ? f : f + 1;
}
/** Newtonsoft (int?)/(long?) on a token: null when absent, a number when it reads as one.
 *  A float token goes through Convert.ToInt32/64, which rounds half to even. Anything that
 *  will not convert throws, exactly as the C# cast would inside its try block. */
export function asInt(v) {
  if (v === undefined || v === null) return null;
  if (typeof v === 'number') { if (!Number.isFinite(v)) throw new Error('not a number'); return roundHalfEven(v); }
  if (typeof v === 'boolean') return v ? 1 : 0;
  if (typeof v === 'string' && v.trim() !== '' && Number.isFinite(Number(v))) return roundHalfEven(Number(v));
  throw new Error('cannot convert to integer: ' + typeof v);
}
export function asNum(v) {
  if (v === undefined || v === null) return null;
  if (typeof v === 'number') return v;
  if (typeof v === 'boolean') return v ? 1 : 0;
  if (typeof v === 'string' && v.trim() !== '' && Number.isFinite(Number(v))) return Number(v);
  throw new Error('cannot convert to number: ' + typeof v);
}
export function asBool(v) {
  if (v === undefined || v === null) return null;
  if (typeof v === 'boolean') return v;
  if (typeof v === 'number') return v !== 0;
  if (typeof v === 'string') { const s = v.trim().toLowerCase(); if (s === 'true') return true; if (s === 'false') return false; }
  throw new Error('cannot convert to bool: ' + typeof v);
}
/** (string?)token: numbers and bools read as their text, objects throw. */
export function asStr(v) {
  if (v === undefined || v === null) return null;
  if (typeof v === 'string') return v;
  if (typeof v === 'number' || typeof v === 'boolean') return String(v);
  throw new Error('cannot convert to string: ' + typeof v);
}
const isBlank = (s) => s == null || String(s).trim() === '';
/** DtrhMetaBridge.RequireId */
function requireId(o) {
  const id = asStr(o.id);
  return isBlank(id) || id.length > 128 ? null : id;
}
/** DtrhMetaBridge.Cost */
const cost = (o) => Math.max(0, asInt(o.cost) ?? 0);
const own = (obj, k) => Object.prototype.hasOwnProperty.call(obj, k);

// ---- set helpers (HashSet<string> semantics over arrays) ----
function setAdd(arr, id) { if (arr.includes(id)) return false; arr.push(id); return true; }
function setRemove(arr, id) { const i = arr.indexOf(id); if (i < 0) return false; arr.splice(i, 1); return true; }

/** ChaosMetaStore.Load: fill every missing field from the defaults (the save is additive-only),
 *  repair nulls the way the loader does, clamp ConsumableSlots, then run the v3 migration. */
export function normalizeMeta(raw) {
  const d = defaultMeta();
  const s = (raw && typeof raw === 'object') ? raw : {};
  for (const k of Object.keys(d)) {
    if (!own(s, k) || s[k] === undefined) { s[k] = d[k]; continue; }
    if (SET_PROPS.has(k) && !Array.isArray(s[k])) s[k] = d[k];
    else if (MAP_PROPS.includes(k) && (s[k] === null || typeof s[k] !== 'object' || Array.isArray(s[k]))) s[k] = d[k];
    else if (k === 'runPresets' && !Array.isArray(s[k])) s[k] = [];
  }
  if (s.consumableSlots < 1) s.consumableSlots = 1;
  migrateToV3(s);
  return s;
}

/** ChaosMetaStore.MigrateToV3 (gold cutover): refund retired pockets, prune dead reveal ids. */
function migrateToV3(s) {
  if (s.schemaVersion >= 3) return;
  const refunds = [['toy_pocket_1', 50], ['accessory_pocket_1', 150], ['toy_pocket_2', 2000], ['accessory_pocket_2', 2500]];
  let refund = 0;
  for (const [id, gold] of refunds) if (setRemove(s.benchPurchases, id)) refund += gold;
  if (refund > 0) {
    s.gold += refund;
    if (s.giftGiven) s.giftGiven = false;
  }
  s.toyPockets = 0;
  s.accessoryPockets = 0;
  for (const dead of ['toybox_her_corner', 'bench_toy_pocket_2', 'bench_acc_pocket_2']) {
    setRemove(s.pendingReveals, dead);
    setRemove(s.seenReveals, dead);
  }
  s.schemaVersion = 3;
}

/** The reveal registry (ChaosRevealService.cs RevealService._registry), predicates over one state. */
const REVEALS = [
  ['dollhouse', (s) => s.runsCompleted >= 1],
  ['tab_looking_glass', (s) => rankFor(s.runsCompleted) >= RANK.Slipping],
  ['toybox_toys', (s) => s.runsCompleted >= 1],
  ['toybox_accessories', (s) => s.runsCompleted >= 1],
  ['pill_teasing', (s) => rankFor(s.runsCompleted) >= RANK.Tempted],
  ['pill_relentless', (s) => rankFor(s.runsCompleted) >= RANK.Entranced],
  ['pill_inescapable', (s) => s.extremeUnlocked],
  ['draft_skip', (s) => s.runsCompleted >= 2],
  ['start_picker', (s) => s.benchPurchases.includes('start_mantra')],
  ['diary', (s) => s.benchPurchases.includes('diary')],
  ['stats_panel', (s) => s.benchPurchases.includes('stats_panel')],
  ['variant_video', () => true],
  ['variant_htlink', () => true],
  ['capstones', (s) => rankFor(s.runsCompleted) >= RANK.Devoted],
  ['extreme_tier_buyable', (s) => rankFor(s.runsCompleted) >= RANK.Devoted],
];

/**
 * The whole C# meta side for one page session.
 *   storage: { getItem, setItem } (window.localStorage in the page, a Map shim in tests)
 *   broadcast(msg): posts {type:'meta'} to the page
 *   log(kind, data): the stand-in's record (barks, rejections, unknown ops)
 */
export function createMetaStore({ storage, broadcast, log }) {
  const say = (kind, data) => { try { log && log(kind, data); } catch (e) { /* ignore */ } };
  let blob = null;
  try { blob = JSON.parse((storage && storage.getItem(STORAGE_KEY)) || 'null'); } catch (e) { blob = null; say('save-unreadable', { error: String(e && e.message || e) }); }
  if (!blob || typeof blob !== 'object' || blob.v !== 1) blob = { v: 1, meta: null, settings: null };
  const S = normalizeMeta(blob.meta);
  blob.meta = S;
  let rev = 0;

  function save() {
    try { storage && storage.setItem(STORAGE_KEY, JSON.stringify(blob)); }
    catch (e) { say('save-failed', { error: String(e && e.message || e) }); }
  }

  /** DtrhMetaBridge.SnapshotMessage. A deep copy: the page must never hold our live object. */
  const snapshotMessage = () => ({ type: 'meta', rev, state: JSON.parse(JSON.stringify(S)), testMode: false });

  /** DtrhMetaBridge.Bump: rev + 1, then a fresh snapshot to the page. */
  function bump() {
    rev++;
    try { broadcast(snapshotMessage()); } catch (e) { /* ignore */ }
  }

  /** DtrhMetaBridge.Handle - every op, in C# order. Returns true when a mutation was applied. */
  function handle(o) {
    let op = null;
    try { op = asStr(o.op); } catch (e) { op = null; }
    let applied = false;
    try {
      switch (op) {
        case 'purchase-upgrade': {
          const id = requireId(o); const c = cost(o);
          if (id != null && S.sparks >= c && !S.purchasedUpgrades.includes(id)) {
            S.sparks -= c;
            S.purchasedUpgrades.push(id);
            if (id === 'extreme_tier') S.extremeUnlocked = true;
            applied = true;
          }
          break;
        }
        case 'toggle-upgrade': {
          const id = requireId(o); const on = asBool(o.on) ?? true;
          if (id != null) applied = on ? setRemove(S.disabledUpgrades, id) : setAdd(S.disabledUpgrades, id);
          break;
        }
        case 'purchase-dial': {
          const id = requireId(o); const c = cost(o);
          if (id == null || S.purchasedDials.includes(id)) break;
          const rankOk = (id !== 'hydra' && id !== 'glitchTimer') || rankFor(S.runsCompleted) >= RANK.Entranced;
          if (!rankOk) break;
          if (S.gold >= c) {
            S.gold -= c;
            S.purchasedDials.push(id);
            applied = true;
          } else if (!S.giftGiven && S.purchasedDials.length === 0) {
            S.giftGiven = true;
            S.gold = 0;
            S.purchasedDials.push(id);
            say('bark', { event: 'gift-given', note: 'App.Bark.NotifyChaosGiftGiven has no voice in the browser' });
            applied = true;
          }
          break;
        }
        case 'set-lifetime-boon': {
          const id = requireId(o);
          if (id == null) break;
          if (own(o, 'level')) {   // JToken presence, as C# o["level"] != null: an explicit null still enters
            const level = asInt(o.level) ?? 0;
            const c = cost(o);
            const cur = own(S.lifetimeBoonLevels, id) ? S.lifetimeBoonLevels[id] : 0;
            if (level === cur + 1 && S.sparks >= c) { S.sparks -= c; S.lifetimeBoonLevels[id] = level; applied = true; }
          }
          if (own(o, 'active')) {
            const active = asBool(o.active) ?? false;
            applied = (active ? setAdd(S.activeLifetimeBoons, id) : setRemove(S.activeLifetimeBoons, id)) || applied;
          }
          break;
        }
        case 'equip-boon': {
          const id = asStr(o.id);
          S.equippedStartBoon = (id == null || id === '') ? null : id;
          applied = true;
          break;
        }
        case 'add-gold': {
          const amount = asInt(o.amount) ?? 0;
          if (amount > 0 && amount <= 100000) { S.gold += amount; applied = true; }
          break;
        }
        case 'spend-gold': {
          const amount = asInt(o.amount) ?? 0;
          if (amount > 0 && S.gold >= amount) { S.gold -= amount; applied = true; }
          break;
        }
        case 'material-add': {
          const id = requireId(o);
          const amount = asInt(o.amount) ?? 0;
          if (id == null || !CRAFT_MATERIALS.has(id)) break;
          if (amount <= 0 || amount > 30) break;
          S.materials[id] = (own(S.materials, id) ? S.materials[id] : 0) + amount;
          applied = true;
          break;
        }
        case 'craft': {
          const id = requireId(o);
          if (id == null || !CRAFT_RECIPES.has(id)) break;
          const costObj = o.cost;
          if (!costObj || typeof costObj !== 'object' || Array.isArray(costObj)) break;
          const spend = {};
          let cells = 0;
          let shapeOk = true;
          for (const [name, value] of Object.entries(costObj)) {
            const n = asInt(value) ?? 0;
            if (!CRAFT_MATERIALS.has(name) || n <= 0 || n > 9) { shapeOk = false; break; }
            spend[name] = n;
            cells += n;
          }
          if (!shapeOk || cells < 1 || cells > 9) break;
          const affordable = Object.entries(spend).every(([k, n]) => own(S.materials, k) && S.materials[k] >= n);
          if (!affordable) break;
          for (const [k, n] of Object.entries(spend)) S.materials[k] -= n;
          setAdd(S.discoveredRecipes, id);
          S.craftedItems[id] = (own(S.craftedItems, id) ? S.craftedItems[id] : 0) + 1;
          say('crafted', { id, count: S.craftedItems[id] });
          applied = true;
          break;
        }
        case 'consume-crafted': {
          const id = requireId(o);
          if (id == null || !CRAFT_CONSUMABLES.has(id)) break;
          const held = own(S.craftedItems, id) ? S.craftedItems[id] : 0;
          if (held <= 0) break;
          if (held === 1) delete S.craftedItems[id];
          else S.craftedItems[id] = held - 1;
          applied = true;
          break;
        }
        case 'pin-boon': {
          if (!own(S.craftedItems, 'the_padlock')) break;
          const id = asStr(o.id);
          if (id != null && id.length > 64) break;
          S.pinnedBoon = (id == null || id === '') ? null : id;
          applied = true;
          break;
        }
        case 'set-denial': {
          const on = asBool(o.on) ?? false;
          if (on && !own(S.craftedItems, 'the_cage')) break;
          if (S.denialArmed === on) break;
          S.denialArmed = on;
          applied = true;
          break;
        }
        case 'buy-consumable-slot': {
          const c = cost(o);
          if (S.sparks >= c && S.consumableSlots < MAX_CONSUMABLE_SLOTS) { S.sparks -= c; S.consumableSlots++; applied = true; }
          break;
        }
        case 'bench-buy': {
          const id = requireId(o); const c = cost(o);
          if (!BENCH_EXTRAS.has(id)) break;
          if (S.benchPurchases.includes(id) || S.gold < c) break;
          S.gold -= c;
          S.benchPurchases.push(id);
          applied = true;
          break;
        }
        case 'first-time': {
          const id = requireId(o);
          if (id == null || !own(FIRST_TIME_AMOUNTS, id)) break;
          if (!setAdd(S.firstTimesAwarded, id)) break;
          S.sparks += FIRST_TIME_AMOUNTS[id];
          say('bark', { event: 'first-time', id, note: 'App.Bark.NotifyChaosFirstTime has no voice in the browser' });
          applied = true;
          break;
        }
        case 'lesson-progress': {
          const id = requireId(o);
          if (id == null) break;
          const value = asInt(o.value) ?? 0;
          const cur = own(S.lessonProgress, id) ? S.lessonProgress[id] : 0;
          if (value > cur) { S.lessonProgress[id] = value; applied = true; }
          if (asBool(o.complete) === true) applied = setAdd(S.lessonsComplete, id) || applied;
          break;
        }
        case 'set-flag': {
          const key = asStr(o.key);
          if (key && BOOL_PROPS.has(key) && S[key] === false) { S[key] = true; applied = true; }
          break;
        }
        case 'add-to-set': {
          const name = asStr(o.set);
          const id = requireId(o);
          if (name && SET_PROPS.has(name) && Array.isArray(S[name]) && id != null) applied = setAdd(S[name], id);
          break;
        }
        case 'remove-from-set': {
          const name = asStr(o.set);
          const id = requireId(o);
          if (name === 'pendingReveals' && id != null) applied = setRemove(S.pendingReveals, id);
          break;
        }
        case 'set-num': {
          const key = asStr(o.key);
          const value = asInt(o.value) ?? 0;
          if (key === 'lastRankSeen' && value > S.lastRankSeen && value < 64) { S.lastRankSeen = value; applied = true; }
          else if (key === 'tutorialStage' && value > S.tutorialStage && value <= 16) { S.tutorialStage = value; applied = true; }
          break;
        }
        case 'map-set': {
          const id = requireId(o);
          const value = asInt(o.value) ?? 0;
          if (asStr(o.map) === 'narrativeCooldownEnds' && id != null) { S.narrativeCooldownEnds[id] = value; applied = true; }
          break;
        }
        case 'add-channel-seconds': {
          const sec = asNum(o.seconds) ?? 0;
          if (sec > 0 && sec < 36000) { S.totalChannelSeconds += sec; applied = true; }
          break;
        }
        case 'reset-onboarding': {
          for (const name of ONBOARDING_FLAGS) S[name] = false;
          S.discoveredCodexIds = S.discoveredCodexIds.filter((id) => id.startsWith('boon:'));
          S.bubbleHintsLearned = [];
          setRemove(S.seenReveals, 'dollhouse');
          setRemove(S.pendingReveals, 'dollhouse');
          S.tutorialStage = 0;
          S.seenNarrativeLines = S.seenNarrativeLines.filter((id) => !id.startsWith('cheshire:'));
          for (const k of Object.keys(S.narrativeCooldownEnds)) if (k.startsWith('cheshire:')) delete S.narrativeCooldownEnds[k];
          S.forceScriptedRun = true;
          S.tutorialSkipped = false;   // web host only: a replay undoes a skip
          applied = true;
          break;
        }
        case 'skip-tutorial': {
          // Web host only (VR wave 10): the headset menu's "skip the tutorial". The Cheshire arc is marked done
          // (climb-only, as set-num), the flags she sets on her way through the hub and the intro primer go up with
          // it, a pending replay is dropped, and tutorialSkipped stops dealRun dealing the scripted first run.
          // Nothing else moves: no descent, wallet, rank or ledger is touched. Refused when there is nothing to skip.
          if (!tutorialOpen(S)) break;
          S.tutorialStage = Math.max(S.tutorialStage | 0, TUTORIAL_DONE);
          S.forceScriptedRun = false;
          S.tutorialSkipped = true;
          S.seenWarrenWelcome = true;
          S.seenFirstReturn = true;
          S.seenIntroGuide = true;
          applied = true;
          break;
        }
        case 'save-preset': {
          const name = (asStr(o.name) ?? '').trim();
          if (name.length === 0 || name.length > 40) break;
          const raw = o.setup;
          if (!raw || typeof raw !== 'object' || Array.isArray(raw)) break;
          const setup = filterPresetSetup(raw);
          const lower = name.toLowerCase();
          const idx = S.runPresets.findIndex((p) => String(p && p.name || '').toLowerCase() === lower);
          if (idx >= 0) S.runPresets[idx] = { name, setup };
          else if (S.runPresets.length < MAX_RUN_PRESETS) S.runPresets.push({ name, setup });
          else break;
          applied = true;
          break;
        }
        case 'delete-preset': {
          const name = (asStr(o.name) ?? '').trim();
          if (name.length === 0) break;
          const before = S.runPresets.length;
          const lower = name.toLowerCase();
          S.runPresets = S.runPresets.filter((p) => String(p && p.name || '').toLowerCase() !== lower);
          applied = S.runPresets.length !== before;
          break;
        }
        default:
          say('meta-unknown-op', { op });
          break;
      }
    } catch (e) {
      say('meta-op-failed', { op, error: String(e && e.message || e) });
    }
    if (applied) { bump(); save(); }
    else if (op != null) say('meta-rejected', { op });
    return applied;
  }

  /** DtrhMetaBridge.FilterPresetSetup: whitelisted keys only, enabledVariants capped at 64 strings. */
  function filterPresetSetup(src) {
    const out = {};
    for (const k of PRESET_KEYS) {
      if (!own(src, k) || src[k] === undefined) continue;
      const tok = src[k];
      if (k === 'enabledVariants' && Array.isArray(tok)) {
        const trimmed = [];
        for (const v of tok) { if (typeof v !== 'string') continue; trimmed.push(v); if (trimmed.length >= 64) break; }
        out[k] = trimmed;
      } else out[k] = JSON.parse(JSON.stringify(tok));
    }
    return out;
  }

  /** ChaosMeta.ShotSparkMult */
  const shotSparkMult = () => 1.0 + 0.04 * Math.min(10, own(S.craftedItems, 'the_shot') ? S.craftedItems.the_shot : 0);

  /** ChaosMeta.AwardRunRewards(in ChaosRunRewardInput, countsAsRun) + DtrhMetaBridge.AwardRun's Bump.
   *  Returns the Sparks banked. */
  function awardRun(run, countsAsRun = true) {
    const COMPLETION_BONUS_BASE = 35.0;
    const SCORE_SQRT_SCALE = 1.5;
    const FULL_BONUS_MINUTES = 3.0;
    const FIRST_FALL_BONUS = 25;
    const durationMin = Math.max(0, run.runDurationSec) / 60.0;
    const completionBonus = COMPLETION_BONUS_BASE * run.difficultyMult * Math.min(1.0, durationMin / FULL_BONUS_MINUTES);
    const scorePart = SCORE_SQRT_SCALE * Math.sqrt(Math.max(0, run.score));
    let sparks = Math.trunc(roundHalfEven((scorePart + completionBonus) * run.sparkGainMult));
    sparks += Math.trunc(Math.max(0, run.trickleDrops));
    if (run.dripFeedMaxed) sparks = Math.trunc(roundHalfEven(sparks * 1.10));
    sparks = Math.trunc(roundHalfEven(sparks * shotSparkMult()));
    if (countsAsRun && S.runsCompleted === 0) sparks += FIRST_FALL_BONUS;
    S.sparks += Math.max(0, sparks);
    if (countsAsRun) S.runsCompleted += 1;
    S.bestScore = Math.max(S.bestScore, Math.trunc(run.score));
    S.bestCombo = Math.max(S.bestCombo, run.bestCombo);
    S.totalDefused += run.defused;
    S.totalRunSeconds += Math.max(0, run.elapsedSec);
    save();
    bump();
    return Math.max(0, sparks);
  }

  /** RevealService.Sync: fresh unlocks (predicate true, never flashed, not pending) go pending. */
  function syncReveals(reason) {
    let changed = false;
    for (const [id, pred] of REVEALS) {
      let ok = false;
      try { ok = !!pred(S); } catch (e) { ok = false; }
      if (!ok) continue;
      if (S.seenReveals.includes(id)) continue;
      if (!setAdd(S.pendingReveals, id)) continue;
      changed = true;
      say('reveal-pending', { id, reason });
    }
    if (changed) save();
    return changed;
  }

  return {
    get state() { return S; },
    get rev() { return rev; },
    /** The run setup the C# side keeps in AppSettings (Chaos* fields); runConfig.js owns its shape. */
    get settings() { return blob.settings; },
    setSettings(next) { blob.settings = next; save(); },
    snapshotMessage,
    handle,
    awardRun,
    syncReveals,
    /** DtrhMetaBridge.Rebroadcast */
    rebroadcast: bump,
    save,
    shotSparkMult,
  };
}
