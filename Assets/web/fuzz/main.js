/* ============================================================================
 * main.js - boot: bridge -> init (or unhosted at once) -> save -> contract -> engine -> unlocks -> the loop. Also the
 * debug door: ?pace=N ?buy=id,id ?mood=m_x ?fresh=1 ?pictures=x and window.fuzz (ENGINE.md).
 * ==========================================================================*/

import * as bridge from './bridge.js';
import { createHostEscape } from './host-escape.js';
import { showSlip } from './sparkles-slip.js';
import { BRAND, brandText } from './data/brand.js';
import { BY_ID, ITEMS, FORKS } from './data/items.js';
import { CONFIG } from './data/config.js';
import { createKit } from './audio/kit.js';
import * as E from './sim/economy.js';
import { CHAIN as EMI_UPGRADES } from './sim/takeover.js';  // featured after the pick only: go_tx is a fate seed and sits level with the others
import { MOODS, hasMoodRing, rollMoods } from './sim/moods.js';
import { moodPickSpec } from './ui/mood-pick.js';
import { renewNudge } from './ui/renewal-nudge.js';   // the Renewal nudge (owner 2026-12-01)   // the Mood Ring's start card (owner 2026-12-01)
import { createLife, patchMenuSave, forget, load, parse, serialize, store, JOURNEY_PREVIEW, PLAYER_PREVIEW, SAVE_KEY, sleepingSky, saveSleepDue } from './sim/save.js';
import { mountSaveSleep, openSkyAsleep } from './ui/save-sleep.js';   // small: the save-sleep note and the asleep Sky card
import { createUi } from './ui/app.js';
import { isKineticWave } from './ui/kinetic-waves.js';
import { createEngine } from './ui/engine.js';
import { bindPalette } from './ui/palette.js';
import { REGISTRY } from './ui/unlocks/index.js';
import { openIntro } from './ui/intro.js';
import { openPictureCard } from './ui/picture-card.js';
import { openNicheCard, themeNames } from './ui/niche-card.js';
import { createKeep } from './ui/keep-files.js';   // T&C 1.0.1: Keep them on this device, the plain web and phone page only
import { readPreviewPreferences, writePreviewPreferences, PREVIEW_PREFS_KEY } from './ui/preferences.js';
import { createTips, TIPS_KEY, PREVIEW_TIPS_KEY } from './ui/tips.js';
import { loadPrestige, prestigeNow, openRenewal, openSky, SKY_CURRENCY } from './ui/prestige-sky.js';
import { applyLooks } from './sim/prestige-looks.js';
import { canKeepPlaying as keepPlayingOk, keepPlaying as keepPlayingRun } from './sim/prestige-endings.js';   // Endless (onemore)
import { sealedFor, showSeal } from './ui/seal.js';
import { setEdition, expoArrived, editionState, renewalAllowed, sendNudge, isSmall, saveSlotOn } from './ui/edition.js';
import { mountSaveCarry } from './ui/save-carry.js';   // the pause card's carry to and from the account (CONTRACT.md 6.3)
import { mountLlamaPen, herdOf } from './ui/llama-pen.js';
import { findLlama, mountShopLlama } from './ui/llama-drops.js';
import { mountTransmission } from './ui/transmission.js';
import { endingNudge } from './ui/nudges.js';
import { endAnswerHook } from './ui/recap/ask.js';   // lane S, Christmas update item 7: the one optional question on the recap
import { mountLockedTile, doorOpener } from './ui/shop-locked.js';
import { runLinks } from './ui/run-links.js';   // small: one outside link a run, ads and doors together (lane D)   // small: one greyed tile at the end of the shop   // small: the ending and pause doors to the full game   // the transmission card, the pen sign and the llama-8 card
import { mountHomeTip } from './ui/phone.js';
import { previewBarAllowed, devConsoleAllowed, devChord } from './ui/preview-bar-model.js';
import { menuDue, menuRows, MENU_REUSED, MENU_SOUNDS, menuSoundFile, sideStickers, llamaReached } from './ui/menu-model.js';   // the main menu, from the second launch on
import { openMainMenu } from './ui/main-menu.js';
import { menuRadio, MENU_RADIO_KEY } from './ui/menu-radio.js';   // the lo-fi radio on the menu (owner 2026-12-17), all year
import { BOOK_EVENT, stickerArt } from './ui/sticker-book.js';
import { STICKER_BY_ID } from './data/content/stickers.js';
import { herdRoster, llamaPortrait } from './data/content/llamas.js';
import { expoFromMenu } from './ui/unlocks/fate/llama/ending.js';   // the menu's ready row: the ending's own entry
import { TRANSMISSION_AT_LLAMAS } from './data/editions.js';
import { devSpeedDoor } from './ui/dev-speed.js';   // the phone bench's speedrun lever, tune hosts only
import { PHONE_SHELL } from './ui/perf.js';   // feedback round 2: the phone cockpit's device reading for the Journey
import { devicePlatform } from './ui/platform.js';
import { GAME_VERSION, NOTES_COPY } from './data/content/changelog.js';   // the changelog notepad (owner 2026-12-01, T&C 1.0)
import { createNotesDesk } from './ui/notes-card.js';
import { startStaleCheck } from './ui/stale-check.js';
import { BUILD_TREE } from './data/build-stamp.js';
import { isChristmas } from './sim/season.js';   // lane X (Christmas): the one season switch
import { setHostSeason } from './sim/season.js';   // the host's caps.season, latched once in onInit (CONTRACT.md 3.1)
import { keepSeasonUps, markSeasonUp, seasonMarks } from './sim/season.js';   // lane UPGRADES (Christmas): the lifetime mark of a bought Christmas look

const qs = new URLSearchParams(location.search);
/* Dev doors (jumps, granted items, cheat wallets, the age-gate skip they carry) open only on a local preview.
   On any public host the params are ignored, so a shared link can never skip the contract. */
if (!['127.0.0.1', 'localhost'].includes(location.hostname)) {
  for (const key of ['fresh', 'buy', 'pace', 'mood', 'theme', 'focus', 'waveStudy', 'shop', 'wallet', 'equip', 'style', 'icons', 'sky']) qs.delete(key);
  if (['combined', 'toys', 'waves'].includes(qs.get('preview'))) qs.delete('preview');
}
const combinedPreview = qs.get('preview') === 'combined';
if (combinedPreview || PLAYER_PREVIEW) document.documentElement.dataset.combinedPreview = '';
if (combinedPreview) {
  const defaults = {waveStudy:'harp', theme:'bimbo', icons:'plain', shop:'trails', equip:'comet', wallet:'unlimited', style:'electric'};
  for (const [key,value] of Object.entries(defaults)) if (!qs.has(key)) qs.set(key,value);
}
const toyPreview = combinedPreview || qs.get('preview') === 'toys';
const buttonPreview = toyPreview && qs.get('focus') === 'buttons';
const feedPreview = toyPreview && qs.get('focus') === 'feed';
const waveOnly = qs.get('preview') === 'waves';
const requestedStudy = qs.get('waveStudy');
// Keep links from the earlier study round playable with their replacements.
const priorStudies = new Map([['cinder','chroma'],['infinity','chroma'],['comets','chroma'],['echo','pyramid'],['octave','pyramid'],['plumes','pyramid']]);
const study = priorStudies.get(requestedStudy) ?? requestedStudy;
const waveStudy = (toyPreview || waveOnly) && isKineticWave(study) ? study : waveOnly ? 'harp' : null;
const equipWave = combinedPreview || buttonPreview || qs.get('focus') === 'wave' || Boolean(waveStudy);
const equipHeat = combinedPreview || ['score','race'].includes(qs.get('focus'));
const trailPreview = toyPreview && qs.get('shop') === 'trails';
const refillWallet = trailPreview && qs.get('wallet') === 'unlimited';
const previewFunds = 10000000;
const paceArg = Number(qs.get('pace')) || 0;
const buyArg = buttonPreview ? ['colour','bubble','stray','e_bounce','tr_skin'] : toyPreview
  ? ['colour', 'font', 'sound', 'rounded', 'softw', 'a_rain', feedPreview ? 'd_scroll' : 'v_frame', ...(equipWave ? ['bubble'] : []), 'wheel', 'quiz', 'toy_box', ...(equipHeat ? ['score_heat'] : []), 'mini_breakout', 'mini_race', 'mini_slots', 'dispenser_faster', ...(trailPreview ? [qs.get('equip') === 'comet' ? 'word_comet' : 'trail', 'taste2'] : [])]
  : waveOnly ? ['bubble', 'a_hum'] : (qs.get('buy') || '').split(',').map((s) => s.trim()).filter(Boolean);
const moodArg = qs.get('mood');
/* ?sky=demo (local only): opens the Renewal Sky three renewals in, to look at it. Saves nothing. */
const skyDemo = qs.get('sky') === 'demo';
const fresh = qs.has('fresh') || buyArg.length > 0 || skyDemo;
const devDoor = fresh || paceArg > 0 || !!moodArg;

/** Fresh mode keeps nothing: a dev jump never touches the real save. */
function memoryStorage() {
  const m = new Map();
  return { getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => m.set(k, String(v)), removeItem: (k) => m.delete(k) };
}
let storage;
try { storage = fresh ? memoryStorage() : window.localStorage; } catch { storage = memoryStorage(); }
let preferenceStorage;
try { preferenceStorage = window.localStorage; } catch { preferenceStorage = memoryStorage(); }

/* Until the anniversary the app's small edition sees only the notice (ui/seal.js); the website never does. ?seal=1 shows it on a local preview. */
/* The Expo download landed mid-run (CONTRACT.md 6.5): the edition switch learns it here, first. Cards that show the
 * progress listen for the same frame on their own. A base the switch refuses changes nothing. */
bridge.on('expo-ready', (frame) => { expoArrived(frame?.base); });
bridge.boot({ onInit: (init) => {
  /* Small or full (ui/edition.js): read once here, before anything draws. */
  const ed = setEdition(init, { hostname: location.hostname, search: location.search, hosted: bridge.isHosted, origin: location.origin });
  setHostSeason(init?.caps?.season);   // once, before anything seasonal asks: one answer for the whole page load
  if (!sealedFor(init, Date.now(), location.hostname, qs.get('seal') === '1', ed)) return start(init);
  /* Sealed: only the notice. In the app its one button asks the host for the plan card, and the window still closes
   * cleanly (the game never started, so nothing else answers the host's close). */
  bridge.on('close', () => bridge.send('exit-done'));
  return showSeal(document, {
    desktop: ed.platform === 'desktop',
    onPlans: (ev) => sendNudge('locked-tile', { inPress: () => !!ev?.isTrusted, send: bridge.send, ed }),
  });
} });

function start(init) {
  document.title = BRAND.game;
  /* The edition rides on the run (sim/economy.js runEdition): a small run sleeps its cut rows and its Renewal stamp. */
  const ed = editionState(), renewal = renewalAllowed(ed);
  const saved = load(storage, { ed });
  const life = saved?.life || createLife();
  /* The changelog notepad (ui/notes-model.js): a fresh player (no save, or a fresh / memory session) has read this
     version from the start, so only a returning save ever gets the "What changed" card. */
  if (!saved) life.notesRead = GAME_VERSION;
  // The Expo launcher creates a disposable run. Its lifetime flags have a private preview slot.
  const expoPreview = fresh && qs.get('expoPreview') === '1';
  const flagKey = (item,key) => (expoPreview ? 'fuzz.dev.expo' : SAVE_KEY+'.once')+'.'+item+'.'+key;
  function claimLifetime(item,key,record) {
    const shelf=expoPreview?preferenceStorage:storage, name=flagKey(item,key);
    const claim=()=>{
      try {
        if(shelf.getItem(name)==='1'){record();return false;}
        // Keep the one-time visit independent of an older save open in another tab.
        shelf.setItem(name,'1');
      } catch { /* The current save can still record the claim. */ }
      return record();
    };
    return navigator.locks?.request ? navigator.locks.request(name,claim).catch(()=>false) : claim();
  }
  const extras = toyPreview ? readPreviewPreferences(preferenceStorage) : saved?.extras || {};
  /* New run reloads the page: that is not a visit, so it does not ask again. One shot, set only by newRun below. */
  const newRunReload = !!extras.again && life.contract;
  delete extras.again;
  // Explicit local fixtures keep the standalone development drives repeatable.
  // A saved preference or a shared Scrolller link never opts this visit in.
  const pictureDoor = devDoor && (!combinedPreview || qs.get('pictures') === 'none')
    && qs.get('pictures') !== 'scrolller' ? qs.get('pictures') || (toyPreview ? 'online' : 'none') : null;
  /* No mood is rolled onto a run any more (owner 2026-12-01): a Mood Ring owner picks one on the start card below. A saved
     run that already carries a mood keeps it for that run. */
  const mood = MOODS[moodArg] ? moodArg : null;
  const run = saved?.run || E.createRun({ pace: paceArg || 1, mood, seed: Math.floor(Math.random() * 2 ** 32), perk: life.perk, ed, later: life.runs > 0 });
  /* The Panel (data/fate.js HERD_SETS): the sim reads the herd live from the life save, so an opt-out on this visit's
     terms counts at once. A getter, so it is never saved with the run. ?herd=12 sets a fresh (unsaved) life's herd. */
  if (fresh && Number(qs.get('herd')) > 0) life.llamas = Math.min(12, Math.floor(Number(qs.get('herd'))));
  Object.defineProperty(run, 'herd', { get: () => Number(life.llamas) || 0, configurable: true, enumerable: false });
  /* A saved run's pace already carries its Renewal Sky pay (sim/save.js); a dev ?pace keeps it on a reload. */
  if (paceArg) run.pace = Math.min(CONFIG.MAX_PACE, paceArg) * (saved?.run && run.prestige?.pay > 0 ? run.prestige.pay : 1);
  /* PRESTIGE LOOKS HOOK (sim/prestige-looks.js): looks bought in the Sky after the core are owned from the first second of
     every run. Writes ownership flags only (never equips), idempotent, so it runs on every boot, fresh or saved. */
  if (life.prestige && renewal) applyLooks(run, life.prestige);   // small: the Sky's looks sleep with the rest of Renewal
  /* A Sky visit still open when the page went away (a reload or a closed tab between Renew and Sign and start): the
     renewal is already applied and saved, so the Sky reopens as it was instead of a run starting under it. */
  const skyVisit = renewal && !saved?.run && life.prestige && extras.sky && typeof extras.sky === 'object' ? extras.sky : null;
  if (moodArg && MOODS[moodArg]) { run.mood = moodArg; E.recalc(run); }

  const audio = createKit({ oggAudio: init.caps?.oggAudio !== false });
  const ui = createUi({ init, audio, extras });
  let engine = null;
  let leaving = false;   // set before a reload that replaces the save, so pagehide cannot write the old run back
  /* Nothing is written until the window is accepted: a declined player leaves no save, and a returning one keeps theirs as it was. */
  let accepted = devDoor || newRunReload;
  if (skyVisit) leaving = true;   // the run under a reopened Sky is a stand-in: it is never saved
  /* Small (sim/save.js sleepingSky): an open Sky visit sleeps. The run here is a stand-in, never saved, until the player's
     own New run keeps it, with extras.sky written back untouched (owner 2026-11-22). */
  const skySleeps = sleepingSky(saved, ed);
  if (skySleeps) leaving = true;
  /* A visit from the main menu (ui/main-menu.js, Play Llama Expo 2037) saves like a visit inside a run: the menu only
     shows to a player who signed the contract once. With no saved run the visit keeps no run (life and extras only). */
  let menuVisit = false;
  const persist = () => {
    if (leaving || !(accepted || menuVisit)) return;
    if (menuVisit && !accepted) { if (engine && !pictureDoor) extras.pictures = engine.pictures.source; store(storage, saved?.run ? run : null, life, extras); return; }
    if (refillWallet && run.fuzz < previewFunds) E.lump(run, previewFunds-run.fuzz, 'dev');
    if (engine && !pictureDoor) extras.pictures = engine.pictures.source;
    store(storage, run, life, extras);
    if (toyPreview) {
      const {choice,bouncer,emiPose} = run.store.bubble || {};
      if (choice || bouncer || emiPose) extras.buttonWardrobe = {choice,bouncer,emiPose};
      writePreviewPreferences(preferenceStorage,extras);
    }
  };
  /* The changelog notepad's save (owner 2026-12-01): read notes are remembered at once, on the main menu too, where
     persist() writes nothing yet. A returning save is written back as it was loaded, with the new marker. */
  const saveLife = () => {
    if (leaving) return;
    if (accepted || menuVisit) { persist(); return; }
    if (saved) patchMenuSave(storage, 'life', 'notesRead', life.notesRead);
  };
  const saveRadio = () => {
    if (!leaving && saved) patchMenuSave(storage, 'extras', MENU_RADIO_KEY, extras[MENU_RADIO_KEY]);
  };
  let menuNow = null;   // the main menu while it shows (showMenu below): the notepad's dot is repainted on it
  const notes = createNotesDesk({
    doc: document, win: window, cards: ui.cards, life, hasSave: !!saved, save: saveLife, caps: init.caps || {},
    phone: () => PHONE_SHELL || !!window.matchMedia?.('(max-width: 620px)').matches,
    guard: () => ui.arrivalGuard || null,
    small: () => isSmall(ed),   // the edition read at boot (ui/edition.js): the small edition sees only the everyone lines
    onChange: () => menuNow?.paintNotepad?.(),
    reload: () => { saveLife(); leaving = true; location.reload(); },
  });
  notes.wirePauseLine(document.getElementById('made-version-text'));   // the pause card's version line opens the notes too
  /* The website only (hosted builds skip it): a tab left open across a deploy learns a newer build is live (ui/stale-check.js). */
  if (!bridge.isHosted) startStaleCheck({ doc: document, win: window, version: GAME_VERSION, tree: BUILD_TREE, onStale: () => notes.setStale(true) });

  /* Feedback round 2 (2026-12-01): on the phone cockpit the Journey passes over a row this device cannot use (Double
   * Wielding needs a mouse), so its shop never runs dry before the ending (sim/journey.js createJourney canOffer). */
  const phoneOffer = PHONE_SHELL ? devicePlatform(window, () => init.caps || {}).canOffer : null;
  engine = createEngine({
    run, life, ui, audio, registry: REGISTRY, save: persist,
    host: { send: bridge.send, isHosted: bridge.isHosted, on: bridge.on },
    /* lofi_radio (owner 2026-11-30, phone beta): the radio always reaches the shelf in the first minutes, whatever path.
     * Without it the plain shop lists open rows in data order and on the Watch path the eye rows filled every tile. */
    env: { journey: JOURNEY_PREVIEW, canOffer: phoneOffer, featuredShop: ['lofi_radio', ...EMI_UPGRADES.slice(1), ...(feedPreview ? ['d_autoscroll'] : []), ...(trailPreview ? ['starburst', 'word_comet'] : [])], caps: init.caps || {}, identity: typeof init.identity?.displayName === 'string' && init.identity.displayName.trim() ? { displayName: init.identity.displayName.trim().slice(0, 40) } : null, mod: init.mod || 'default', hosted: bridge.isHosted, pictureSource: pictureDoor || 'none' },
  });
  engine.env.claimLifetime = claimLifetime;
  engine.subscribe('wave-equipped', persist);
  engine.subscribe('wardrobe-equipped',persist);
  engine.subscribe('bounce-equipped',persist);
  audio.mixer?.restore(extras.audioMix);
  bridge.on('scrolller-feed', frame => engine.pictures.receiveScrolller(frame));
  bridge.on('setting', frame => {
    if (frame.key === 'media.remoteConsent') engine.pictures.setRemoteConsent(frame.value, frame.reason);
  });
  audio.mixer?.subscribe(() => { extras.audioMix = audio.mixer.snapshot(); persist(); });

  /* ---- the pictures card ---- */
  let pictureCard = null, nicheCard = null, keepStore;
  /* Keep them on this device (ui/keep-files.js): only where the host keeps no folder and hands over no library, so the
     standalone and the CCP app are exactly as they were. Made on first use. */
  const keepFiles = () => {
    if (ui.options?.canPickFolder || ui.options?.canUseLibrary) return null;
    if (keepStore === undefined) { try { keepStore = createKeep(); } catch { keepStore = null; } }
    return keepStore?.available ? keepStore : null;
  };
  /* A screen's own Add button (ui/screens.js) adds files: with Keep ticked they join what is kept. */
  const addOwn = engine.pictures.addOwn;
  engine.pictures.addOwn = (files) => {
    const n = addOwn.call(engine.pictures, files);
    const keep = n ? keepFiles() : null;
    if (keep?.on) keep.add(files).then((got) => { if (got.kept && engine.pictures.source === 'own') engine.pictures.markOwnKept(true); });
    return n;
  };
  function askPictures({ above = false, onClose = () => {} } = {}) {
    if (pictureCard?.open) return;
    pictureCard = openPictureCard({
      pictures: engine.pictures,
      above,
      gentle: ui.gentle,
      onChoice: persist,
      onClose,
      pickFolder: ui.options?.canPickFolder ? ui.options.pickFolder : null,   // a host that keeps the folder (ui/options.js)
      useLibrary: ui.options?.canUseLibrary ? ui.options.useLibrary : null,   // a host that hands over the app's own pictures
      keep: keepFiles(),   // the plain web and phone page: Keep them on this device
    });
  }
  engine.subscribe('choose-pictures', () => {
    if (pictureCard?.open || engine.suspended) return;
    if (engine.prestige?.run?.rules?.includes('blank')) return;   // Fine Print: Blank, no pictures this run
    ui.pause();
    askPictures({ above: true, onClose: ui.resume });
  });

  const plainNewRun = () => { leaving = true; extras.again = 1; store(storage, null, life, extras); location.reload(); };
  /* The Renewal nudge (owner 2026-12-01): New run from the recap, by a player who owns Renewal and can afford at least
     one star, opens the Renewal Sky first; its own Sign and start begins the run. Nothing affordable: start as before. */
  const newRun = () => {
    const P = prestigeNow();
    if (!renewNudge({ renewal, ended: !!run.ended, prestige: life.prestige, P })) { plainNewRun(); return; }
    leaving = true;
    const visit = { caught: 0 };
    saveSky(visit);
    try {
      openSky({ doc: document, win: window, life, P, audio, gentle: ui.gentle, visit,
        frozen: () => engine.paused || engine.suspended, save: () => saveSky(visit), start: () => { saveSky(null); location.reload(); } });
    } catch (err) { console.error(err); saveSky(null); location.reload(); }
  };
  /* Endless ending star (onemore, Renewal Sky; Endings lane): Keep playing on the credits card. The same run is saved no
     longer ended (its ending lights now) and reloads, so every unlock mounts again as a restored run, at full pay. */
  const keepPlaying = () => {
    if (!keepPlayingOk(life, run)) return;
    keepPlayingRun(life, run);
    leaving = true; extras.again = 1; store(storage, run, life, extras); location.reload();
  };
  /* Renew (prestige, ui/prestige-sky.js): the renewal is applied and saved at once with no run, so neither a reload nor
     pagehide can write the finished run back or renew it twice. The Sky opens; its Next run sheet starts the run the way
     New run does. A paused or suspended game freezes the Sky (its pause card and Wake Up sit above it). */
  loadPrestige();
  let renewing = false;
  const renew = async () => {
    if (renewing || !run.ended) return;
    renewing = true;
    leaving = true;
    const visit = { caught: 0 };
    try {
      await openRenewal({ doc: document, win: window, life, run, audio, gentle: ui.gentle, visit,
        frozen: () => engine.paused || engine.suspended, save: () => saveSky(visit), start: () => { saveSky(null); location.reload(); } });
    } catch (err) { console.error(err); plainNewRun(); }
  };
  /* The Sky's saves: life with no run, the New run reload flag, and the open visit (null once Sign and start is pressed). */
  const saveSky = (visit) => {
    extras.again = 1;
    if (visit) extras.sky = { caught: visit.caught || 0 }; else delete extras.sky;
    store(storage, null, life, extras);
  };
  const reopenSky = () => {
    try {
      openSky({ doc: document, win: window, life, P: prestigeNow(), audio, gentle: ui.gentle, visit: skyVisit,
        frozen: () => engine.paused || engine.suspended, save: () => saveSky(skyVisit), start: () => { saveSky(null); location.reload(); } });
    } catch (err) { console.error(err); saveSky(null); location.reload(); }
  };
  const hooks = {
    newRun,
    renew: renewal ? renew : null,                          // small: no Renewal, the ending leads to New run
    nudge: isSmall(ed) ? endingNudge({ win: window, send: bridge.send, ed }) : null,   // small: the ending's nudge (ui/nudges.js)
    endAnswer: endAnswerHook({ caps: init.caps, hosted: bridge.isHosted, send: bridge.send, extras, save: persist, runNo: () => life.runs }),   // lane S: only a host that counts it (caps.endAnswer)
    keepPlaying: renewal ? keepPlaying : null,                                          // Endless (onemore): the credits card's Keep playing
    canKeepPlaying: () => renewal && keepPlayingOk(life, run),
    renewCurrency: SKY_CURRENCY,
    renewDust() {
      const P = prestigeNow();
      if (!renewal || !P || !run.ended) return null;
      try { return P.dustFor(run, life.prestige || P.createPrestige()); } catch { return null; }
    },
    changePictures(redraw) {
      if (pictureCard?.open) { ui.resume(); return; }   // the route's own card is already waiting under the pause card
      askPictures({ above: true, onClose: redraw });
    },
    /* The pictures choice beside the theme (ui/niche-card.js), from the Niches row in Options. */
    changeNiches(redraw) {
      if (nicheCard?.open || pictureCard?.open) return;
      nicheCard = openNicheCard({ pictures: engine.pictures, theme: themeNames(run), gentle: ui.gentle, onClose: redraw });
    },
    escapeTaken() {
      if (nicheCard?.open) { nicheCard.close(); return true; }
      if (!pictureCard?.open || !pictureCard.above) return false;
      pictureCard.close();
      return true;
    },
    forget() {
      leaving=true;forget(storage);
      if(toyPreview)preferenceStorage.removeItem(PREVIEW_PREFS_KEY);
      try{(expoPreview?preferenceStorage:storage).removeItem(flagKey('ll_end','planterDetour'));}catch{}
      location.reload();
    },
    exportSave: () => serialize(run, life, extras),
    importSave(text) {
      if (!parse(text, { ed })) return false;
      try { storage.setItem(SAVE_KEY, text); } catch { return false; }
      leaving = true;
      location.reload();
      return true;
    },
    leave: bridge.isHosted ? () => bridge.send('exit', { reason: 'back' }) : null,
    /* The pause card's Main menu (ui/app.js #to-menu): the run is saved, then the page starts over, and a player who
       has accepted the contract lands on the menu (ui/menu-model.js menuDue) with Continue on it. */
    mainMenu: () => { persist(); leaving = true; location.reload(); },
    routeNames: (r) => Object.keys(FORKS).filter((f) => r.picks[f]).map((f) => brandText(FORKS[f].opts[r.picks[f]].name)).join(', '),
  };
  ui.attach(engine, hooks);
  /* A run from the account, after the player's yes (ui/save-carry.js): the game's own load path. It must parse here (in
     small the SLEEP rule keeps cut rows asleep, nothing is deleted); the local save is kept as the .bak first. */
  const acceptCarried = (text) => {
    if (!parse(text, { ed })) return false;
    try { storage.setItem(SAVE_KEY + '.bak', serialize(run, life, extras)); storage.setItem(SAVE_KEY, text); } catch { return false; }
    leaving = true;
    location.reload();
    return true;
  };
  let playing = false;
  let endingMedia = false;
  const syncMedia = () => engine.pictures.setGameplayActive(playing && !document.hidden && !engine.paused && !engine.suspended && (!engine.stopped || endingMedia));
  for (const event of ['pause','resume','suspend','ending']) engine.subscribe(event,syncMedia);
  engine.subscribe('ending-media', active => { endingMedia = active; syncMedia(); });
  document.addEventListener('visibilitychange',syncMedia);
  window.addEventListener('pagehide',() => engine.pictures.setGameplayActive(false));
  window.addEventListener('pageshow',syncMedia);

  /* Host wire. */
  const escape = createHostEscape();
  let intro = null;
  bridge.on('kept-escape', () => escape.kept());
  bridge.on('suspend', (f) => {
    if (f.on) {
      if (pictureCard?.open && pictureCard.above) pictureCard.close();
      ui.pause(true);
      engine.setSuspended(true, f.reason);
    } else engine.setSuspended(false, f.reason);
    intro?.suspend(f.on);
  });
  bridge.on('close', () => { playing=false; syncMedia(); intro?.close(); audio.hold(true); persist(); bridge.send('exit-done'); });
  bridge.on('setting', (f) => {
    if (f.key === 'gentle') ui.setInit({ gentle: !!f.value });
    else if (f.key === 'lighter') ui.applyLighter({ lighter: !!f.value });
    else if (f.key === 'shmCompositor') ui.applyLighter({ shmCompositor: !!f.value });
  });
  bridge.on('sparkles-receipt', showSlip);
  window.addEventListener('pagehide', persist);
  document.addEventListener('visibilitychange', () => { if (document.hidden) persist(); });

  /* The debug door. */
  if (waveStudy) document.documentElement.dataset.waveStudy = waveStudy;
  if (waveOnly) {
    run.store.bubble = { choice:'round' };
    for (const id of ['stray','wallpop','confetti']) run.off[id] = true;
  }
  if (toyPreview) {
    const theme = qs.get('theme');
    // Toy prerequisites grant Glossy. Let the art preview open on the plain set.
    if (equipWave) {
      run.store.bubble = { ...run.store.bubble, waveStyles: { prism:true }, waveStyle:'prism' };
    }
    if (qs.get('icons') === 'plain') run.off.glossy = true;
    if (extras.buttonWardrobe) {
      const {choice,bouncer,emiPose} = extras.buttonWardrobe;
      run.store.bubble = {...run.store.bubble,choice,bouncer,emiPose};
    }
    run.picks.f1 = buttonPreview ? 'eyes' : 'ears';
    run.picks.f3 = feedPreview ? 'scroll' : 'slides';
    run.picks.f5 = FORKS.f5.opts[theme] ? theme : 'trance';
    if (trailPreview && !buttonPreview) run.store.taste2 = { theme: run.picks.f5 === 'bimbo' ? 'trance' : 'bimbo' };
    if (refillWallet && qs.get('style') === 'electric') {
      run.store.cursorKit = {wordEditor:true,words:true,wordLook:{style:'electric',palette:'lagoon',size:'large'}};
    }
    run.store.a_phones = { on: true };
    run.store.mini_slots = { machine: { coins: 3, last: [1, 3, 0] } };
    run.store.mini_race = { race: { leftMs: 0 } };
    E.lump(run, refillWallet ? previewFunds : 100000, 'dev');
  }
  for (const id of buyArg) {
    if (!BY_ID[id]) console.warn(`?buy: no item ${id}`);
    else if (!E.grant(run, id).length && !E.has(run, id)) console.warn(`?buy: ${id} is on a lane this route locked`);
  }
  window.fuzz = {
    engine, ui, life, items: ITEMS, forks: FORKS,
    get state() { return run; },
    buy: (id, option) => engine.buy(id, option),
    pick: (fork, lane) => engine.choose(fork, lane),
    add(n) { E.lump(run, n, 'dev'); ui.draw(true); },
    grant: (id) => engine.grant(id),
    tap(n = 1) { for (let i = 0; i < n; i++) engine.tap({}); },
    end(id = 'drop') { E.grant(run, id); run.ended = { id, at: run.clock }; engine.end(id); },
    newRun,
    /** The phone bench's speedrun (ui/dev-speed.js): an income multiplier 1, 10 or 100, on a tune host only (null
     *  elsewhere), never saved; and the rows owned / rows this run can own. */
    speed: devSpeedDoor(location.hostname, E.setDevSpeed),
    tally: () => E.ownableTally(run),
    /** Round ten: the audio context's reported latency (ms), read by the phone bench's result line. */
    get audioLatency() { return audio.latency; },
    prestige: { get p() { return life.prestige; }, get view() { return engine.prestige; }, renew: () => engine.renew() },
  };

  /* The dev preview bar (ui/preview-bar.js): local and *.pages.dev previews only, loaded only there. Never saved. */
  const pen = () => mountLlamaPen({ doc: document, life, extras, gentle: ui.gentle, frozen: () => engine.paused || engine.suspended || engine.stopped, save: persist });
  const previewBar = () => {
    let framed = false;
    try { framed = window.top !== window.self; } catch { framed = true; }
    if (!previewBarAllowed(location, { framed, framedBy: framed ? bridge.pickParentOrigin(window) : '', hosted: bridge.isHosted, automated: !!navigator.webdriver })) return;
    import('./ui/preview-bar.js')
      .then((m) => { window.fuzz.bar = m.mountPreviewBar({ doc: document, win: window, engine, ui, life, hooks, remountPen: pen }); })
      .catch((err) => console.error('preview bar:', err));
  };
  /* The hidden dev console (owner 2026-11-23; rules in ui/preview-bar-model.js): the same bar, on a host that hands it
     over with caps.dev (the standalone program; never the website, never the CCP app), behind Ctrl + Alt + Shift + T.
     Armed from boot, so it also answers on the main menu and inside an Expo visit; nothing is fetched until the chord. */
  const armDevConsole = () => {
    if (!devConsoleAllowed(init.caps, { hosted: bridge.isHosted })) return;
    document.documentElement.dataset.devConsole = '';   // the Expo hands its visit over as window.__expo (ending.js)
    let bar = null, loading = false;
    /* A phone has no chord: there the console shows its chip from boot (folded), still only for a host sending caps.dev. */
    let touch = false;
    try { touch = window.matchMedia('(pointer: coarse)').matches; } catch { touch = false; }
    if (touch) {
      import('./ui/preview-bar.js')
        .then((m) => { bar = m.mountPreviewBar({ doc: document, win: window, engine, ui, life, hooks, remountPen: pen, live: () => playing }); window.fuzz.bar = bar; })
        .catch((err) => console.error('dev console:', err));
      return;
    }
    window.addEventListener('keydown', (ev) => {
      if (!devChord(ev)) return;
      ev.preventDefault(); ev.stopPropagation();
      if (bar) { bar.toggle(); return; }
      if (loading) return;
      loading = true;
      import('./ui/preview-bar.js')
        .then((m) => { bar = window.fuzz.bar = m.mountPreviewBar({ doc: document, win: window, engine, ui, life, hooks, remountPen: pen, secret: true, live: () => playing }); bar.toggle(true); })
        .catch((err) => { loading = false; console.error('dev console:', err); });
    }, true);
  };
  /* small: the door card (ui/door-card.js) and the run's one outside link, shared with the ad cards (lane D) */
  const doorLinks = runLinks(() => engine.run, ed);
  const doorGentle = () => ui.gentle();
  const go = () => {
    bindPalette(engine, document);
    previewBar();
    /* Small: once per save, a quiet note that some of it sleeps here (sim/save.js saveSleepDue, extras.sleepSeen). */
    if (saveSleepDue(saved, ed, extras)) mountSaveSleep({ cards: ui.cards, win: window, extras, send: bridge.send, ed, save: persist });
    playing = true;
    if (run.ended) { engine.end(run.ended.id, { restored: true }); ui.start(); return; }
    syncMedia();
    /* Buy once, keep forever, without waiting on ui/season-ups.js (review correction 2026-12-17): what the player bought in a
       season is this run's before the first unlock mounts, and a Bauble bought in the Button Shop writes its lifetime mark at
       the moment of the buy. Both run all year; the later keepSeasonUps inside ui/season-ups.js then changes nothing. */
    if (keepSeasonUps(run, life)) persist();
    engine.subscribe('season-up-bought', ({ id } = {}) => { if (markSeasonUp(life, id)) persist(); });
    engine.mountAll(!!saved?.run);
    mountSaveCarry({ doc: document, win: window, cards: ui.cards, on: bridge.on, send: bridge.send, slot: saveSlotOn(ed), small: isSmall(ed), exportSave: () => serialize(run, life, extras), accept: acceptCarried, ed });
    if (isSmall(ed)) mountLockedTile({ doc: document, win: window, send: bridge.send, ed, links: doorLinks, gentle: doorGentle });   // small: the one locked tile, late, opening the door card
    /* small: the pause card's nudge line (ui/nudges.js mountPauseNudge) is no longer mounted (lane D, owner 2026-11-24). */
    pen();   // the herd, top left, from the first second
    if (isChristmas()) import('./ui/season-snow.js').then((m) => m.mountSeasonSnow({ doc: document, win: window, gentle: ui.gentle, frozen: () => engine.paused || engine.suspended || engine.stopped })).catch((err) => console.error('snow:', err));   // lane S: settled snow on the counter and the shop tiles
    /* The transmission (CONTRACT.md 6.5): at 4 llamas the card, then the pen sign; in small the nudge and the llama-8 card.
       The pen is read live: a llama found mid-run remounts it. */
    mountTransmission({ doc: document, win: window, cards: ui.cards, on: bridge.on, send: bridge.send, llamas: () => run.herd, clock: () => run.clock, extras, save: persist, pen: () => document.getElementById('llama-pen') });
    /* Llamas found during a run (ui/llama-drops.js, owner 2026-11-30): the golden llama and the shop llama. Each finds one
       more llama for the herd (life.llamas), saves, and the pen walks the newcomer in. */
    const llamaFound = (herd) => { if (herd > 0) { persist(); pen(); } };
    engine.subscribe('golden-llama', () => llamaFound(findLlama(life)));
    mountShopLlama({ doc: document, life, onFind: llamaFound, gentle: ui.gentle });
    if (isChristmas()) import('./ui/season-antler.js').then((m) => m.mountAntler({ engine })).catch((err) => console.error('antler llama:', err));   // lane X (Christmas): the antler llama, fetched in season only
    if (isChristmas()) import('./ui/season-dress.js').then((m) => m.mountSeasonDress({ doc: document, win: window, gentle: ui.gentle })).catch((err) => console.error('dress:', err));   // lane DRESS (Christmas round 2): candy canes on the counter, mistletoe over the button
    if (isChristmas() || seasonMarks(life).length) import('./ui/season-ups.js').then((m) => m.mountSeasonUps({ engine })).catch((err) => console.error('season ups:', err));   // lane UPGRADES (Christmas): Snow Shovel and Fairy Lights, in season or for a player who bought one in a season
    mountHomeTip({ doc: document, win: window, storage: fresh ? memoryStorage() : preferenceStorage });   // iPhone Safari, once
    engine.syncQuiet();
    ui.drawPhrase();
    /* The Mood Ring (Renewal star pay_3): a fresh run offers two moods or none. Without the star there is no card and no
       mood. Picked once at the start; a reload in the first half second asks again. */
    if (!run.mood && run.clock < 500 && renewal && hasMoodRing(life.prestige)) {
      ui.cards.open(moodPickSpec({ ids: rollMoods(true), doc: document, brand: brandText, onPick: (id) => {
        if (!id || run.mood || run.ended) return;
        run.mood = id;
        E.recalc(run);
        engine.mount(id);
        engine.syncQuiet();
        persist();
        ui.draw(true);
      } }));
    }
    ui.draw(true);
    ui.start();
    /* First-run tips (ui/tips.js): once per device, ?tips=reset plays them again. Fresh dev loads keep nothing. */
    window.fuzz.tips = createTips({ doc: document, engine, ui, audio, storage: fresh ? memoryStorage() : preferenceStorage,
      key: toyPreview || PLAYER_PREVIEW ? PREVIEW_TIPS_KEY : TIPS_KEY, reset: qs.get('tips') === 'reset' });
    if (toyPreview && qs.get('focus') === 'buttons') engine.emit('open-button-shop',{tab:'Button'});
    if (toyPreview && qs.get('focus') === 'wave') engine.emit('open-button-shop',{tab:'Wave'});
    if (toyPreview && qs.get('focus') === 'race') engine.scopes.get('mini_race')?.ret.show?.();
    if (feedPreview) engine.scopes.get('d_scroll')?.ret.show?.();
    else if ((combinedPreview && !buttonPreview) || (toyPreview && qs.get('focus') === 'wheel')) engine.scopes.get('wheel')?.ret.show?.();
    if(trailPreview && ['words','trails'].includes(qs.get('menu'))) engine.emit('open-cursor-shop',{category:qs.get('menu')==='words'?'Words':'Trails'});
    persist();
    bridge.log('info', `booted pace=${run.pace} hosted=${bridge.isHosted}`);
  };

  function beginIntro() {
    intro = openIntro({
      life,
      skip: devDoor || newRunReload,
      hosted: bridge.isHosted,
      leave: hooks.leave,
      gentle: ui.gentle,
      base: run.fuzz,
      showCount: ui.showCount,
    });
    if (intro.wake) ui.setWakeGate(intro.wake);
    intro.done.then(({ points }) => {
      ui.setWakeGate(null);
      accepted = true;
      intro = null;
      if (points) {
        E.lump(run, points, 'intro');
        ui.paid(points, { x: window.innerWidth / 2, y: window.innerHeight * 0.7 });
      }
      go();
    });
  }
  armDevConsole();
  if (skyVisit) reopenSky();
  else if (skySleeps) openSkyAsleep({ cards: ui.cards, win: window, send: bridge.send, ed,
    newRun: () => { leaving = true; extras.again = 1; store(storage, run, life, extras); location.reload(); } });
  else if (skyDemo && renewal) {
    const P = prestigeNow();
    const p = P.createPrestige();
    p.depth = 4; p.dust = 1400;
    for (const id of ['pay_1', 'pay_2', 'pay_3', 'head_1', 'head_2', 'idle_1', 'idle_2', 'active_1', 'active_2', 'trig_1', 'trig_2', 'luck_1', 'ghost_1', 'ghost_2', 'fine_1', 'fine_2']) p.own[id] = 1;
    p.lit = { drop: 1, bi_end: 1 };
    p.last = { route: {}, toys: ['wheel', 'toy_box'], ms: 5_400_000 };
    life.prestige = p;
    leaving = true;
    openSky({ doc: document, win: window, life, P, audio, gentle: ui.gentle, visit: { caught: 0 },
      frozen: () => engine.paused || engine.suspended, save: () => {}, start: () => location.reload() });
  }
  else if (menuDue({ life, devDoor, newRunReload, skyVisit: !!skyVisit, skySleeps, skyDemo })) showMenu();
  else proceed();

  /* The boot as it always was: the pictures card, then the contract (the short window for a returning player). */
  function proceed() {
    if (pictureDoor) { beginIntro(); return; }
    ui.setWakeGate(() => pictureCard?.wake());
    askPictures({ onClose: () => { ui.setWakeGate(null); beginIntro(); } });
  }

  /* The main menu (ui/main-menu.js, rules in ui/menu-model.js): from the second launch on, before the boot goes on.
     Nothing is saved while it shows (accepted is still false). Its doors are the game's own cards and sheets. */
  function showMenu() {
    const liveRun = !!saved?.run && !saved.run.ended;
    let menu = null, tx = null, sure = 0;
    const offReady = bridge.on('expo-ready', () => menu?.refresh());   // after expoArrived above: the row becomes the way in
    const leave = () => { offReady?.(); menuNow = null; return menu.close(); };
    const rowEl = (id) => menu.el.querySelector(`[data-row="${id}"] .mm-lab`);
    /* The menu's sounds: files the game already ships (ui/menu-model.js MENU_SOUNDS), on its sfx bus (the mixer's existing Effects row), so the game's mute and mixer hold. */
    const sound = (name) => { const file = menuSoundFile(name); if (file) audio.play(file, { bus: 'sfx', gain: MENU_SOUNDS[name][1] }); };
    /* A door that opens a sheet or card over the menu: the leave first, the entrance again when it goes. */
    const over = (id, fn) => menu.leave(id, { back: true }).then(fn);
    menu = openMainMenu({
      doc: document,
      gentle: ui.gentle,
      sound,
      /* The flying llamas: the pen's own herd, once the llama ending is reached (every edition). */
      llamas: () => (llamaReached(life) ? herdRoster(herdOf(life)).map((l) => l.prop) : null),
      /* The player's own collection either side (ui/menu-model.js sideStickers): the book's pictures, the herd's portraits. */
      sides: () => sideStickers({ life, ed: editionState(), herd: herdRoster(life.llamas).map((l) => l.id) }).map((it) => {
        if (it.kind === 'portrait') return { ...it, src: llamaPortrait(it.id), cls: 'round' };
        const art = stickerArt(STICKER_BY_ID[it.id], life);
        return { ...it, src: art.src, cls: art.cls };
      }),
      rows: () => menuRows({ life, run: saved?.run || null, ed: editionState() }),
      /* The changelog notepad bottom-left (ui/notes-card.js): its dot while there are notes to read, a tap opens them. */
      notepad: { version: GAME_VERSION, dot: notes.dot, open: () => notes.openNotes(), phone: PHONE_SHELL,
        label: (dot) => (dot ? NOTES_COPY.padUnread : NOTES_COPY.pad) },
      /* The lo-fi radio bottom-right (ui/menu-radio.js): the run's own radio player on the game's kit, the saved run's
         theme first. A play or pause press changes only the menu preference on the newest save. */
      radio: menuRadio({ audio, caps: init.caps || {}, niche: saved?.run?.picks?.f5 || null, showLevel: E.has(run, 'lofi_radio'), extras, save: saveRadio }),
      actions: {
        continue: () => { menu.leave('continue').then(leave).then(proceed); },
        /* A live run: the pause card's own two taps. An ended run starts over at once; no run goes on into the contract. */
        new: () => {
          if (engine.suspended) return;
          if (saved?.run?.ended || (liveRun && sure)) { menu.leave('new').then(newRun); return; }
          if (!liveRun) { menu.leave('new').then(leave).then(proceed); return; }
          menu.flash('new');
          const lab = rowEl('new');
          if (lab) lab.textContent = MENU_REUSED.newRunSure;
          sure = setTimeout(() => { sure = 0; if (lab) lab.textContent = MENU_REUSED.newRun; }, 4000);
        },
        stickers: () => over('stickers', () => document.dispatchEvent(new CustomEvent(BOOK_EVENT))),
        endings: () => over('endings', () => document.dispatchEvent(new CustomEvent(BOOK_EVENT, { detail: { page: 'endings' } }))),
        renewal: () => over('renewal', () => { ui.pause(); document.getElementById('renewal-door')?.click(); }),
        options: () => over('options', () => ui.openOptions()),   // straight into the Options view (ui/options.js)
        account: () => {
          menu.flash('account');
          mountSaveCarry({ doc: document, win: window, cards: ui.cards, on: bridge.on, send: bridge.send, slot: saveSlotOn(ed), small: isSmall(ed), exportSave: () => serialize(run, life, extras), accept: acceptCarried, ed });
          ui.pause();
          document.getElementById('save-carry')?.scrollIntoView?.({ block: 'nearest' });
        },
        expo: (ev, el, row) => {
          if (row.kind === 'ready') {
            /* The ending's own entry, minus the wormhole (ui/unlocks/fate/llama/ending.js expoFromMenu), on its own
               engine scope (engine.visit). Leaving it comes back here, and what the visit wrote is saved then. */
            menu.leave('expo').then(() => {
              menu.hide();
              menuVisit = true;
              return engine.visit('ll_end', expoFromMenu);
            }).then(() => { persist(); menuVisit = false; menu.show(); });
          } else if (row.kind === 'wait') {
            /* This player has been to the Expo: the run's own conditions (four llamas, the run clock) do not apply here,
               only the host's size (no size, no offer: the row rattles). Clock 0 keeps the card from opening by itself. */
            tx ||= mountTransmission({ doc: document, win: window, cards: ui.cards, on: bridge.on, send: bridge.send,
              llamas: () => Math.max(run.herd, TRANSMISSION_AT_LLAMAS), clock: () => 0, extras, save: persist });
            if (tx.open()) menu.flash('expo'); else menu.rattle('expo');
          } else if (row.kind === 'door') {
            /* The small edition's door (lane D, owner 2026-11-24): the door card first, never a link from this press; its
               link button sends the pause door's nudge and spends the run's one link. */
            menu.flash('expo');
            doorOpener({ doc: document, win: window, send: bridge.send, ed, links: doorLinks, gentle: doorGentle })((o) => sendNudge('pause', o))();
          } else menu.rattle('expo');   // sealed
        },
      },
    });
    menuNow = menu;
    if (isChristmas()) import('./ui/season-menu.js').then((m) => m.dressMenu({ menu, doc: document, win: window, gentle: ui.gentle })).catch((err) => console.error('menu dress:', err));   // lane TC-MENU (Christmas): falling snow and the logo's canes and mistletoe, in season only
    /* A returning player's "What changed" card (ui/notes-card.js), once: after the entrance, with nothing over the menu.
       It waits through a visit and gives up when the menu leaves for a run, so it never shows during one. */
    notes.welcomeWhen({
      alive: () => menu.open,
      ready: () => menu.open && !menu.busy && !menu.el.hidden && !document.hidden
        && !document.querySelector('#cards .backdrop:not(.clear), #pause:not([hidden]), #sticker-book:not([hidden]), #renewal-menu:not([hidden]), #ps-sky'),
    });
  }
}
