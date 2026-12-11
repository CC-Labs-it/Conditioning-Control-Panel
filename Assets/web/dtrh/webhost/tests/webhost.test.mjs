// Node tests for the browser stand-in host's C# ports (webhost/meta.js, webhost/runConfig.js).
// Run: node --test ConditioningControlPanel/Resources/web/dtrh/webhost/tests/
// The expected numbers are worked by hand from DtrhMetaBridge.cs, ChaosUpgrades.cs (AwardRunRewards),
// DtrhRunPayoutRule.cs and DtrhHostService.OnRunEnded / BuildRunConfig at main 19cf63a29d.
import test from 'node:test';
import assert from 'node:assert/strict';
import { createMetaStore, defaultMeta, roundHalfEven, rankFor, STORAGE_KEY } from '../meta.js';
import { dealRun, computePayout, payoutFor, defaultSinChance, buildRunSetup } from '../runConfig.js';

function memStorage(init) {
  const m = new Map(init ? Object.entries(init) : []);
  return { getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => m.set(k, String(v)), map: m };
}
function store(initMeta) {
  const storage = memStorage(initMeta ? { [STORAGE_KEY]: JSON.stringify({ v: 1, meta: initMeta, settings: null }) } : null);
  const sent = [];
  const logs = [];
  const meta = createMetaStore({ storage, broadcast: (m) => sent.push(m), log: (k, d) => logs.push([k, d]) });
  return { meta, sent, logs, storage };
}
const cmd = (meta, o) => meta.handle(Object.assign({ type: 'meta-command' }, o));

test('a fresh save is the ChaosMetaState default and snapshots at rev 0', () => {
  const { meta } = store();
  const snap = meta.snapshotMessage();
  assert.equal(snap.type, 'meta');
  assert.equal(snap.rev, 0);
  assert.equal(snap.testMode, false);
  assert.deepEqual(snap.state, defaultMeta());
});

test('every accepted command bumps rev, re-sends meta and saves; a rejected one does neither', () => {
  const { meta, sent, storage } = store();
  assert.equal(cmd(meta, { op: 'add-gold', amount: 40 }), true);
  assert.equal(sent.length, 1);
  assert.equal(sent[0].rev, 1);
  assert.equal(sent[0].state.gold, 40);
  assert.equal(JSON.parse(storage.getItem(STORAGE_KEY)).meta.gold, 40);
  assert.equal(cmd(meta, { op: 'add-gold', amount: 0 }), false);
  assert.equal(cmd(meta, { op: 'add-gold', amount: 100001 }), false);
  assert.equal(cmd(meta, { op: 'spend-gold', amount: 41 }), false);
  assert.equal(sent.length, 1);
  assert.equal(cmd(meta, { op: 'spend-gold', amount: 15 }), true);
  assert.equal(meta.state.gold, 25);
  assert.equal(sent.at(-1).rev, 2);
});

test('the m2test script: retired and unknown ops are ignored', () => {
  const { meta, logs } = store();
  assert.equal(cmd(meta, { op: 'buy-pocket', kind: 'toy', cost: 10 }), false);
  assert.equal(cmd(meta, { op: 'bench-purchase', id: 'stats_panel', cost: 10 }), false);
  assert.equal(cmd(meta, { op: 'definitely-not-an-op' }), false);
  assert.ok(logs.some(([k, d]) => k === 'meta-unknown-op' && d.op === 'buy-pocket'));
});

test('set-flag is one-way and only for real bool fields; set-num climbs inside its bounds', () => {
  const { meta } = store();
  assert.equal(cmd(meta, { op: 'set-flag', key: 'seenIntroGuide' }), true);
  assert.equal(cmd(meta, { op: 'set-flag', key: 'seenIntroGuide' }), false);
  assert.equal(cmd(meta, { op: 'set-flag', key: 'SeenIntroGuide' }), false);   // reflection is case-sensitive after the first letter
  assert.equal(cmd(meta, { op: 'set-flag', key: 'gold' }), false);
  assert.equal(cmd(meta, { op: 'set-num', key: 'tutorialStage', value: 3 }), true);
  assert.equal(cmd(meta, { op: 'set-num', key: 'tutorialStage', value: 2 }), false);
  assert.equal(cmd(meta, { op: 'set-num', key: 'tutorialStage', value: 17 }), false);
  assert.equal(cmd(meta, { op: 'set-num', key: 'lastRankSeen', value: 64 }), false);
  assert.equal(cmd(meta, { op: 'set-num', key: 'lastRankSeen', value: 2 }), true);
});

test('sets: add-to-set on any HashSet field, remove-from-set only on pendingReveals', () => {
  const { meta } = store();
  assert.equal(cmd(meta, { op: 'add-to-set', set: 'discoveredCodexIds', id: 'bubble:live' }), true);
  assert.equal(cmd(meta, { op: 'add-to-set', set: 'discoveredCodexIds', id: 'bubble:live' }), false);
  assert.equal(cmd(meta, { op: 'add-to-set', set: 'materials', id: 'lace' }), false);   // a map, not a set
  assert.equal(cmd(meta, { op: 'add-to-set', set: 'pendingReveals', id: 'diary' }), true);
  assert.equal(cmd(meta, { op: 'remove-from-set', set: 'seenReveals', id: 'diary' }), false);
  assert.equal(cmd(meta, { op: 'remove-from-set', set: 'pendingReveals', id: 'diary' }), true);
  assert.equal(cmd(meta, { op: 'add-to-set', set: 'seenNarrativeLines', id: 'x'.repeat(129) }), false);
});

test('crafting: whitelisted materials, a 1..9 cell spend, holdings cover it, consumables decrement', () => {
  const { meta } = store();
  assert.equal(cmd(meta, { op: 'material-add', id: 'lace', amount: 31 }), false);
  assert.equal(cmd(meta, { op: 'material-add', id: 'glitter', amount: 1 }), false);
  assert.equal(cmd(meta, { op: 'material-add', id: 'lace', amount: 3 }), true);
  assert.equal(cmd(meta, { op: 'material-add', id: 'lube', amount: 2 }), true);
  assert.equal(cmd(meta, { op: 'craft', id: 'sugar_cube', cost: { lace: 4 } }), false);    // short
  assert.equal(cmd(meta, { op: 'craft', id: 'not_a_recipe', cost: { lace: 1 } }), false);
  assert.equal(cmd(meta, { op: 'craft', id: 'sugar_cube', cost: { lace: 2, lube: 1 } }), true);
  assert.deepEqual(meta.state.materials, { lace: 1, lube: 1 });
  assert.deepEqual(meta.state.craftedItems, { sugar_cube: 1 });
  assert.deepEqual(meta.state.discoveredRecipes, ['sugar_cube']);
  assert.equal(cmd(meta, { op: 'consume-crafted', id: 'sugar_cube' }), true);
  assert.deepEqual(meta.state.craftedItems, {});
  assert.equal(cmd(meta, { op: 'consume-crafted', id: 'sugar_cube' }), false);
});

test('dials: gold buys, the one gift covers the first dial when short, feral dials wait for Entranced', () => {
  const { meta, logs } = store();
  assert.equal(cmd(meta, { op: 'purchase-dial', id: 'hydra', cost: 5 }), false);
  assert.equal(cmd(meta, { op: 'purchase-dial', id: 'speed', cost: 500 }), true);   // the gift
  assert.equal(meta.state.giftGiven, true);
  assert.ok(logs.some(([k, d]) => k === 'bark' && d.event === 'gift-given'));
  assert.equal(cmd(meta, { op: 'purchase-dial', id: 'fog', cost: 500 }), false);
  cmd(meta, { op: 'add-gold', amount: 600 });
  assert.equal(cmd(meta, { op: 'purchase-dial', id: 'fog', cost: 500 }), true);
  assert.equal(meta.state.gold, 100);
});

test('reset-onboarding re-arms teaching only and forces the classroom deal', () => {
  const { meta } = store(Object.assign(defaultMeta(), {
    runsCompleted: 4, sparks: 99, seenIntroGuide: true, seenWarrenWelcome: true, tutorialStage: 6,
    discoveredCodexIds: ['boon:golden_touch', 'bubble:live'], seenReveals: ['dollhouse', 'diary'],
    seenNarrativeLines: ['cheshire:aw01', 'madam:x'], narrativeCooldownEnds: { 'cheshire:pool': 5, 'madam:y': 6 },
  }));
  assert.equal(cmd(meta, { op: 'reset-onboarding' }), true);
  const s = meta.state;
  assert.equal(s.seenIntroGuide, false);
  assert.equal(s.tutorialStage, 0);
  assert.deepEqual(s.discoveredCodexIds, ['boon:golden_touch']);
  assert.deepEqual(s.seenReveals, ['diary']);
  assert.deepEqual(s.seenNarrativeLines, ['madam:x']);
  assert.deepEqual(s.narrativeCooldownEnds, { 'madam:y': 6 });
  assert.equal(s.forceScriptedRun, true);
  assert.equal(s.sparks, 99);
  const dealt = dealRun(meta, null);
  assert.equal(dealt.scripted, true);
  assert.equal(dealt.rebroadcast, true);
  assert.equal(meta.state.forceScriptedRun, false);
});

test('presets: whitelisted keys, case-insensitive overwrite, capped at five', () => {
  const { meta } = store();
  assert.equal(cmd(meta, { op: 'save-preset', name: ' Slow ', setup: { difficulty: 'Easy', junk: 1, enabledVariants: ['a', 2, 'b'] } }), true);
  assert.deepEqual(meta.state.runPresets, [{ name: 'Slow', setup: { difficulty: 'Easy', enabledVariants: ['a', 'b'] } }]);
  assert.equal(cmd(meta, { op: 'save-preset', name: 'slow', setup: { difficulty: 'Hard' } }), true);
  assert.equal(meta.state.runPresets.length, 1);
  for (const n of ['b', 'c', 'd', 'e']) cmd(meta, { op: 'save-preset', name: n, setup: {} });
  assert.equal(cmd(meta, { op: 'save-preset', name: 'f', setup: {} }), false);
  assert.equal(cmd(meta, { op: 'delete-preset', name: 'SLOW' }), true);
  assert.equal(meta.state.runPresets.length, 4);
});

test('C# rounding: Math.Round is half to even', () => {
  assert.equal(roundHalfEven(2.5), 2);
  assert.equal(roundHalfEven(3.5), 4);
  assert.equal(roundHalfEven(-0.5) + 0, 0);
  assert.equal(roundHalfEven(-1.5), -2);
  assert.equal(roundHalfEven(1.4999), 1);
});

test('ranks and the sin ramp match ChaosRanks / DefaultSinChance', () => {
  assert.deepEqual([0, 2, 3, 9, 10, 25, 50, 100, 400].map(rankFor), [0, 0, 1, 1, 2, 3, 4, 5, 5]);
  assert.equal(defaultSinChance(1), 0);
  assert.equal(defaultSinChance(2), 0.25);
  assert.equal(defaultSinChance(6), 0.375);
  assert.equal(defaultSinChance(10), 0.5);
});

test('the first request deals the scripted classroom exactly like ChaosHappyPath.BuildFirstRunConfig', () => {
  const { meta } = store();
  const { runConfig, scripted, rebroadcast } = dealRun(meta, { difficulty: 'Hard', durationSec: 720 });
  assert.equal(scripted, true);
  assert.equal(rebroadcast, false);
  assert.equal(runConfig.scriptedFirstRun, true);
  assert.equal(runConfig.difficulty, 'Easy');
  assert.equal(runConfig.difficultyMult, 1.0);
  assert.equal(runConfig.durationSec, 180);
  assert.deepEqual(runConfig.enabledVariants, ['flash', 'subliminal']);
  assert.equal(runConfig.spawnRateMult, 0.6);
  assert.equal(runConfig.sinChance, 0);
  assert.equal(runConfig.boonDraftEnabled, false);
  assert.equal(runConfig.dartersEnabled, false);
  assert.equal(runConfig.draftAutoResumeSec, 15);
  assert.deepEqual(runConfig.thoughtTexts, ['DEEPER', 'OBEY', 'SUBMIT', 'BLANK', 'EMPTY', 'MINDLESS', 'OBEDIENT', 'RELAX', 'SINK', 'DROP']);
  // ...and the setup was still persisted for the next deal (PersistRunSetup runs first)
  assert.equal(buildRunSetup(meta).difficulty, 'Hard');
  assert.equal(buildRunSetup(meta).durationSec, 720);
});

test('a settings run applies habits, ownership clamps and the sin ramp', () => {
  const { meta } = store(Object.assign(defaultMeta(), {
    runsCompleted: 6, purchasedUpgrades: ['slow_fuses', 'draft4', 'silk_touch', 'endless_mode', 'mystery'], disabledUpgrades: ['silk_touch'],
  }));
  const { runConfig, scripted } = dealRun(meta, { difficulty: 'Medium', durationSec: 5000, endless: true, motion: 'RainDown' });
  assert.equal(scripted, false);
  assert.equal(runConfig.difficulty, 'Medium');
  assert.equal(runConfig.difficultyMult, 1.3);
  assert.equal(runConfig.durationSec, 1200);     // no custom_duration: the 20 minute ceiling holds
  assert.equal(runConfig.endless, true);
  assert.equal(runConfig.motionOverride, 'RainDown');
  assert.ok(Math.abs(runConfig.fuseTimeMult - 1.15) < 1e-12);
  assert.equal(runConfig.draftChoices, 4);
  assert.equal(runConfig.hitboxScale, 1.0);      // silk_touch switched off
  assert.equal(runConfig.sinChance, 0.375);
  assert.deepEqual(runConfig.ownedHabitIds, ['slow_fuses', 'draft4']);
  assert.equal(runConfig.rankIndex, 1);
});

test('payout rule: a finished run is paid in full, a left one pro rata and bounded by the host clock', () => {
  assert.deepEqual(payoutFor(false, 180, 12, 3), { paidDurationSec: 180, countsAsRun: true });
  assert.deepEqual(payoutFor(true, 720, 90, null), { paidDurationSec: 90, countsAsRun: true });
  assert.deepEqual(payoutFor(true, 720, 90, 20), { paidDurationSec: 25, countsAsRun: false });
  assert.deepEqual(payoutFor(true, 180, 900, null), { paidDurationSec: 180, countsAsRun: true });
});

test('the first finished classroom pays like OnRunEnded + AwardRunRewards, first-fall bonus included', () => {
  const { meta, sent } = store();
  dealRun(meta, null);
  const { result, side } = computePayout(meta, {
    score: 1234, durationSec: 180, elapsedSec: 181, difficultyMult: 1.0, sparkGainMult: 1.0, difficulty: 'Easy',
    trickleDrops: 3.7, dripFeedMaxed: false, bestCombo: 9, defused: 2, sessionStats: { bubblesPopped: 41 },
  }, 182);
  // capBase = 250 * 3 * 1 = 750; baseXp = min(1234, 750)
  assert.equal(result.baseXp, 750);
  assert.equal(result.finalXp, 750);
  assert.equal(result.skillMult, 1);
  // sparks = round(1.5*sqrt(1234) + 35*1*min(1, 3/3)) = round(52.69 + 35) = 88; + trunc(3.7) = 91; x1.0 shot; + 25 first fall
  assert.equal(result.sparksEarned, 116);
  assert.equal(result.previousBest, 0);
  assert.equal(result.rankUp, null);
  assert.equal(side.bubblesPopped, 41);
  const s = meta.state;
  assert.equal(s.runsCompleted, 1);
  assert.equal(s.sparks, 116);
  assert.equal(s.bestScore, 1234);
  assert.equal(s.bestCombo, 9);
  assert.equal(s.totalDefused, 2);
  assert.equal(s.totalRunSeconds, 181);
  // RevealService.Sync('run_end') after the first run: the dollhouse and both toybox sections
  assert.deepEqual(s.pendingReveals, ['dollhouse', 'toybox_toys', 'toybox_accessories', 'variant_video', 'variant_htlink']);
  assert.equal(sent.at(-1).type, 'meta');
});

test('a bounce off the tutorial pays pro rata and does not count as a run', () => {
  const { meta } = store();
  const { result, side } = computePayout(meta, { score: 50, durationSec: 180, elapsedSec: 5, abandoned: true, difficultyMult: 1 }, 6);
  assert.equal(side.countsAsRun, false);
  assert.equal(side.paidDurationSec, 5);
  // capBase = 250 * (5/60) = 20.83; baseXp = 20.83
  assert.ok(Math.abs(result.baseXp - 250 * 5 / 60) < 1e-9);
  // sparks = round(1.5*sqrt(50) + 35*min(1, (5/60)/3)) = round(10.607 + 0.972) = 12; no first-fall bonus
  assert.equal(result.sparksEarned, 12);
  assert.equal(meta.state.runsCompleted, 0);
});

test('the third finished run reports the Tempted rank-up until the page acknowledges it', () => {
  const { meta } = store(Object.assign(defaultMeta(), { runsCompleted: 2, craftedItems: { the_shot: 3 } }));
  const { result } = computePayout(meta, { score: 0, durationSec: 60, elapsedSec: 60, difficultyMult: 1 }, 61);
  // sparks = round(0 + 35*min(1, 1/3)) = round(11.667) = 12; x1.12 shot = round(13.44) = 13
  assert.equal(result.sparksEarned, 13);
  assert.equal(result.rankUp, 'Tempted');
  cmd(meta, { op: 'set-num', key: 'lastRankSeen', value: 1 });
  const again = computePayout(meta, { score: 0, durationSec: 60, elapsedSec: 60, difficultyMult: 1 }, 61);
  assert.equal(again.result.rankUp, null);
});

test('an old v2 save migrates: pockets refunded as gold, the gift re-armed, dead reveals pruned', () => {
  const { meta } = store({ schemaVersion: 2, gold: 10, giftGiven: true, benchPurchases: ['toy_pocket_1', 'diary'], pendingReveals: ['toybox_her_corner', 'diary'], consumableSlots: 0 });
  const s = meta.state;
  assert.equal(s.schemaVersion, 3);
  assert.equal(s.gold, 60);
  assert.equal(s.giftGiven, false);
  assert.deepEqual(s.benchPurchases, ['diary']);
  assert.deepEqual(s.pendingReveals, ['diary']);
  assert.equal(s.consumableSlots, 1);
  assert.equal(s.purchasedUpgrades.length, 0);
});
