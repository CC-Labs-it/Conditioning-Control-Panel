/* data/config.js - switches and tunables that are not one item's numbers. Open owner calls live here so flipping one
 * is a one-line change. */

export const CONFIG = Object.freeze({
  /** Owner call open. One payment per ad, worth this many seconds of rate. */
  AD_CLICK_PAYS_SECONDS: 10,
  /** Owner 2026-11-08: real CCP ads open at most this many tabs a run (more was annoying); a click past it still pays. */
  AD_TABS_PER_RUN: 2,
  /** Owner call open. Bambi clips never play on the web build while this is false. */
  BAMBI_VOICE_ON_WEB: false,

  /** Wall hits per second per bouncing button, and what a tap rate is measured against in the route test. */
  WALLS_PER_STRAY: 0.35,
  /** Share of one second of base passive income added to an eligible hit. */
  BOUNCE_PASSIVE_SHARE: 0.01,
  /** Owner 2026-11-07: staying and clicking must pay more than idling. A manual tap earns this share of one second of base
   *  passive income; in Journey, plus JOURNEY_TAP_SHARE and TAP_SHARE_PER_LOOK for every new button look owned (like the
   *  mouse upgrades in Cookie Clicker). The standard run keeps its own tuning (tests/routes.test.mjs). */
  ROUND_TAP_PASSIVE_SHARE: 0.005,
  /** Journey (the long preview) only: a manual tap carries this much more, so a staying player is about 1.5x an idle one. */
  JOURNEY_TAP_SHARE: 0.005,
  TAP_SHARE_PER_LOOK: 0.005,
  TAP_SHARE_LOOKS: Object.freeze(['bubble', 'bigbtn', 'tinybtn']),
  /** Golden Button (owner 2026-11-07): only for a present player, every GOLD_MIN_S to GOLD_MAX_S seconds. */
  GOLD_MIN_S: 78,
  GOLD_MAX_S: 195,
  GOLD_PRESENT_S: 60,
  /** Away pay (owner 2026-11-08): per-second pay keeps counting while the page is open but not drawn (tab hidden, window
   *  minimised, frame off screen). A frame gap over AWAY_MIN_MS counts as away; one absence pays at most AWAY_CAP_MS;
   *  the timer beat that pays while frames are stopped runs every AWAY_BEAT_MS; the return note needs AWAY_NOTICE_MS. */
  AWAY_MIN_MS: 2000,
  AWAY_CAP_MS: 8 * 3600 * 1000,
  AWAY_BEAT_MS: 5000,
  AWAY_NOTICE_MS: 10000,
  /** The route test's greedy player stops stacking strays once one takes longer than this to pay back. */
  STRAY_PAYBACK_S: 45,
  /** Bouncing Button rally (owner pick 2026-11-29 from the candidates in handoff-1129/tc-phone-cockpit/bounce/NOTES.md).
   *  BOUNCE_TUNE names the row of BOUNCE_TUNES the game plays; 'off' is the game before the rally to the last digit, and
   *  gentle and bold stay for the measure scripts.
   *  Each scales only the share of per-second pay a wall hit carries (BOUNCE_PASSIVE_SHARE plus the Journey ranks),
   *  never the flat wall pay:
   *    growth: that share is multiplied by (1 + growth) ** (copies - 1), for everyone, idle included;
   *    rally: each copy carries a rally multi from x1 up to 1 + rally * copies, climbing rallyStep a wall hit while the
   *           player pressed in the last RALLY_PRESENT_S, jumping to its cap on a corner, falling rallyStep a hit once
   *           the player is gone. The number a hit pops is the number it pays (sim/economy.js hitAt, wallHit `multi`);
   *    journeyRally: the rally strength in a Journey run instead of rally. 0 = OFF: the Journey is the run the owner
   *           balanced by hand to 90 minutes, and the rally was picked on plain-shop numbers. 0.15 was measured on
   *           2026-11-29 (bounce/NOTES.md): stay-to-idle at the end 1.77-1.98 -> 2.32-2.53, copies 10% -> 22% of late
   *           income, and it broke two pins ("the full Journey stays at 90 minutes, to the tenth", 89.96-90.20, and
   *           "every non-game rank lifts a staying player about 3-6%", smallest lift 1.24), so it stays off for now;
   *    price: the row's own retune of every plain-shop price (CONFIG.PRICE_SCALE stays, the Journey never takes it);
   *    journeyGrowth: growth in a Journey run instead of growth (0 keeps the Journey as balanced by hand);
   *    copyPayback: a further copy costs at least this many seconds of its income-linked pay (round ten);
   *    copyRatio: the plain shop's price step per Bouncing Button copy instead of the row's 1.5 (round twelve, owner pick
   *           "Earn more, cost more": copy n is priced like the tiles on offer when the run reaches it);
   *    copyTake: the reference route player (sim/route.js) takes a copy that pays back within this many seconds, the
   *           range of the shop's other buys. Numbers and the milder row: bounce/NOTES.md "Copy worth". */
  BOUNCE_TUNE: 'rally',
  BOUNCE_TUNES: Object.freeze({
    off: Object.freeze({ growth: 0, rally: 0, rallyStep: 0, price: 1 }),
    gentle: Object.freeze({ growth: 0.06, rally: 0, rallyStep: 0, price: 1 }),
    rally: Object.freeze({ growth: 0.09, journeyGrowth: 0, rally: 0.25, journeyRally: 0, rallyStep: 0.25, price: 1.07, copyPayback: 300, copyRatio: 2.6, copyTake: 330 }),
    bold: Object.freeze({ growth: 0.15, rally: 0.25, rallyStep: 0.25, price: 1.4 }),
  }),
  RALLY_PRESENT_S: 3,
  /** The multi a copy shows (its badge, and the tag on a hit's pop) is the real ratio of what the hit pays to what it
   *  would pay with no rally, to one decimal; under this nothing is shown at all. */
  RALLY_TAG_MIN: 1.1,

  /** Where pictures come from until the player chooses: online, own or none (ui/pictures.js). */
  PICTURES_DEFAULT: 'none',

  /** How many rows of one plain lane stretch are sold as one purchase (data/folds.js). 1 = no bundles. */
  FOLD_SIZE: 3,
  /** Every price, bundles included, is multiplied by this. Tuned with dev/measure.mjs, not the route test. */
  PRICE_SCALE: 1.5,

  /** The terms card every unlock asks you to accept (ui/clause.js, owner 2026-11-07). false = buy at once, as before. */
  TERMS_CARD: true,

  /** Rows in the shop window. The goal row is extra. */
  SHOP_MIN: 3,
  SHOP_MAX: 8,

  /** Side money: everything ctx.pay hands out (prizes, lumps, ad clicks) except the toys in TOY_SHARE shares a budget of
   * this much of what taps, walls and per-second pay earned, so it stays about a fifth of a run's income. */
  SIDE_SHARE: 0.25,
  /** How much of the budget a prize can claim, per unit it asks for. A choice the player got right should not shrink like a
   * corner hit nobody pressed for. Sources not named here are 1. */
  SIDE_WEIGHT: Object.freeze({ levels: 4, golden: 3 }),
  /** Sources that pay their ask in full, outside every budget. The toys left this list when they got their own budgets
   *  (2026-11-10). The Christmas Snow Shovel is on it (owner 2026-12-16, "about one tap's worth per pile"): its ask is one
   *  hand tap per pile and three piles a press at most, and inside the shared budget it would shrink every other prize. */
  FULL_PRIZE_SOURCES: Object.freeze(['shovel']),
  /** Toy budgets (owner 2026-11-10, "active toys pay for attention"): each on-screen game has its own budget, this share of
   *  what taps, walls and per-second pay earned while the game is owned and switched on, sized by the attention it takes.
   *  The shares add up to 1, so a player who plays every toy roughly doubles the base income. A toy nobody plays pays
   *  nothing, and its unused budget never goes to another toy or to the shared side budget. These sources never touch
   *  SIDE_SHARE: Golden Button, boxes, levels, ads and every other prize keep that one. */
  TOY_SHARE: Object.freeze({
    wheel: 0.06, mini_slots: 0.08, quiz: 0.08, mini_race: 0.10,
    mini_deep: 0.14, mini_breakout: 0.16, dispenser: 0.16, toy_box: 0.22,
  }),
  /** A toy's unused budget stops growing at this many seconds of its share of recent income (the last TOY_CAP_S of
   *  play), so a neglected toy cannot dump a fortune later. */
  TOY_CAP_S: 180,
  /** A toy just bought starts with this many seconds of its share of recent income, so its first play pays something. */
  TOY_START_S: 60,
  /** A prize never pays less than this part of what it asked for, so a press always shows something. */
  SIDE_FLOOR: 0.05,
  /** Value modifiers keep working past these multiples of the plan, at MOD_SLOPE of their strength. A modifier marked
   *  `timed: true` (a short buff the player earned by being there: Golden Button, toy buffs) skips the knee and multiplies
   *  on top, so a good combo can break a run open (owner 2026-11-07). */
  MOD_FPS_KNEE: 1.1,
  MOD_CLICK_KNEE: 1.5,
  MOD_SLOPE: 0.2,

  /** Pace is a dev door: it multiplies income, not the clock. */
  MAX_PACE: 500,

  /** ctx.speed is held inside these, however many unlocks multiply it. */
  SPEED_MIN: 0.1,
  SPEED_MAX: 4,

  /** A guarded row goes through after this many refusals, whatever the guard says. */
  GUARD_MAX_REFUSALS: 3,

  /** An unlock's card nobody answers lets go after this long of game time, counted from the last press on it. */
  CARD_GIVE_UP_MS: 15000,

  /** A button lock is always temporary. */
  LOCK_MAX_MS: 30000,
  /** How long an ending's own show may hold the credits back. */
  ENDING_SHOW_MAX_MS: 90000,
  /** How long an ending's take phase (before the fade, the page still up) may run, game clock. Bimbodoll pops by 100 s. */
  ENDING_TAKE_MAX_MS: 110000,
  /** Live flying numbers and floats, across every unlock. */
  MAX_PARTICLES: 40,
});
