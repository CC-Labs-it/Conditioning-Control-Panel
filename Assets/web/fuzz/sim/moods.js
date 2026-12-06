/* sim/moods.js - the Run Moods (lane `meta`). Pure numbers only. A mood's drawing (the start card, EMI early) belongs to
 * its registry entry; `state.mood` is what everything reads.
 *
 * Owner rework (2026-12-01, beta feedback): every mood is a perk plus a harmless quirk. NOTHING here may mute sound, hide
 * pictures, shrink the shop or raise a price; tests/moods-rework.test.mjs holds that line. */

const AD_LANES = new Set(['sell']);
const isAd = (item) => item.id === 'banner' || AD_LANES.has(item.lane);

export const MOODS = Object.freeze({
  /* Busy: bouncing buttons move 1.25x as fast, so they hit (and pay) 25% more. */
  m_static: { walls: 1.25 },
  /* Pink Day: looks half, Colour free, nothing else touched. The quirk is the pink blush (ui/unlocks/extras/moods.js). */
  m_pink: { price: (v, item) => (item.id === 'colour' ? 0 : item.lane === 'look' ? v * 0.5 : v) },
  /* Hushed: Rest pays +25% and the music sits at 0.8 of its level. Never muted. */
  m_quiet: { pay: (v, item) => (item.lane === 'sweet' ? v * 1.25 : v), music: 0.8 },
  /* Rush: everything 15% cheaper. */
  m_rush: { price: (v) => v * 0.85 },
  /* Lucky: the Golden Button comes twice as often (its gap halves). */
  m_lucky: { goldenEvery: 0.5 },
  /* Sponsored: ad cards pay double, nothing else changes. */
  m_broke: { pay: (v, item) => (isAd(item) ? v * 2 : v), adClick: 2 },
  /* Watched: EMI early, and each comment tips about 5 s of income, never more than 5% of income over time. */
  m_watch: { emiAt: 1000, tipSeconds: 5, tipShare: 0.05 },
});

export const MOOD_IDS = Object.freeze(Object.keys(MOODS));

export const moodOf = (s) => (s.mood && MOODS[s.mood]) || null;

/** What a press on an ad is worth against the plain price, in this run. */
export const adClickFactor = (s) => moodOf(s)?.adClick ?? 1;

/** The music's level under this run's mood (1 = as set, never 0). */
export const musicLevel = (s) => moodOf(s)?.music ?? 1;

/** The Golden Button's gap under this run's mood (1 = as usual). */
export const goldenGap = (s) => moodOf(s)?.goldenEvery ?? 1;

/** Watched: one comment's tip. perSecond = current income a second; sinceS = seconds since the last tip was paid. The
 *  tip is tipSeconds of income, but the budget fills at tipShare of income a second, so tips never pass 5% of income. */
export function watchTip(perSecond, sinceS, mood = MOODS.m_watch) {
  if (!(perSecond > 0) || !(sinceS > 0) || !mood?.tipSeconds) return 0;
  return perSecond * Math.min(mood.tipSeconds, mood.tipShare * sinceS);
}

/* MOOD RING (owner 2026-12-01): moods are an optional Renewal star, Pay lane star 3 (data/prestige.js, id pay_3 kept
 * for saves). Without it a run has no mood at all; with it the start card offers two different moods or none. */
export const MOOD_STAR = 'pay_3';
export const hasMoodRing = (prestige) => !!prestige?.own?.[MOOD_STAR];

/** No mood is ever rolled onto a player any more: a mood is only picked on the start card (rollMoods). Always null. */
export function rollMood() {
  return null;
}

/** The two moods the start card offers: two different ids, only with the Mood Ring owned ([] without it). */
export function rollMoods(hasRing, rng = Math.random) {
  if (!hasRing) return [];
  const n = MOOD_IDS.length;
  const a = Math.min(n - 1, Math.floor(rng() * n));
  let b = Math.min(n - 2, Math.floor(rng() * (n - 1)));
  if (b >= a) b += 1;
  return [MOOD_IDS[a], MOOD_IDS[b]];
}
