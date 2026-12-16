// The dressing room: her real model on the stage, the rack with the tabs Looks, Clothes, Hair, Body and Face, the stage
// gestures, her reactions and the app's three bubble pops. Nothing is bought or owned and the tube is never changed,
// but what she wears is SAVED (owner 2026-12-10): the host keeps it as the look record (Core Avatar3dLookRecord,
// AppSettings.Avatar3dLook), hands it back in every init, and she opens in it after a close or a restart. Everything
// about her is read at load from ../build/ (manifest, hair index, wear index), which the app serves from a private folder.
//
// Host frames (the counter sheet's page bridge, CounterSheetView): out { type:'ready', protocol:1 } { type:'close' }
// { type:'log', level, msg } { type:'look', look: <record> } (after each settled change, before close, on reset);
// in { type:'init', gentle, look: <record> | null } on every open, { type:'reset' } after every close.
import { carrier } from '../../shared/carrier.js';
import { bootStage, TINTS, HAIR_PRESETS, EYE_PRESETS, START_OUTFIT, timeline, mark, breath } from './boot.js';
import { createShop, refusalText } from './shop.js';
import { SLOT, CLASH, isUnder, putOnPieces, takesOff, takesOffLine, masterGain, cheapestOf, lookStep, putSlot, SLOTS_BASIC, SLOTS_PRIME,
  putOnWorn, keepWearable, setWearable, withAppExcludes, shouldRunLoop, canTakeThumbnails, photoFrames } from './rules.js';
import { SKIN_PRESETS, NAIL_PRESETS, LIP_PRESETS, BLUSH_PRESETS, SHADOW_PRESETS } from '../viewer/stage/makeup.js';

const $ = (id) => document.getElementById(id);
const el = (tag, cls, ...kids) => {
  const e = document.createElement(tag);
  if (cls) e.className = cls;
  for (const k of kids) if (k != null && k !== false) e.append(k);
  return e;
};
const svg = (d, { fill = false, w = 2.4, vb = 24 } = {}) =>
  `<svg viewBox="0 0 ${vb} ${vb}" aria-hidden="true"><path d="${d}" fill="${fill ? 'currentColor' : 'none'}" stroke="${fill ? 'none' : 'currentColor'}" stroke-width="${w}" stroke-linecap="round" stroke-linejoin="round"/></svg>`;
const ICON = {
  soundOn: svg('M4 9.5h3.5L12 6v12l-4.5-3.5H4zM15.5 9a4 4 0 0 1 0 6M18 6.5a7.5 7.5 0 0 1 0 11'),
  soundOff: svg('M4 9.5h3.5L12 6v12l-4.5-3.5H4zM16 9.5l5 5M21 9.5l-5 5'),
  undo: svg('M9 7L4.5 11.5 9 16M5 11.5h9.5a5 5 0 0 1 0 10H11'),
  dice: svg('M5 4.5h14a.5.5 0 0 1 .5.5v14a.5.5 0 0 1-.5.5H5a.5.5 0 0 1-.5-.5V5a.5.5 0 0 1 .5-.5zM8.6 8.6h.01M15.4 8.6h.01M12 12h.01M8.6 15.4h.01M15.4 15.4h.01', { w: 2.6 }),
  full: svg('M12 3.2a1.9 1.9 0 1 0 .01 0M9 8.5h6l1 6h-1.6l-.6 6.3h-3.6l-.6-6.3H8z', { fill: true }),
  half: svg('M12 3.4a2.6 2.6 0 1 0 .01 0M6.5 20.5c0-6 2-9.5 5.5-9.5s5.5 3.5 5.5 9.5z', { fill: true }),
  face: svg('M12 3.5c4.2 0 7 3 7 7.6 0 5-3.2 9.4-7 9.4s-7-4.4-7-9.4c0-4.6 2.8-7.6 7-7.6zM9 11h.01M15 11h.01M9.5 15.2c1.6 1.2 3.4 1.2 5 0'),
  feet: svg('M9 3.5v9.2L4.6 15c-1 .5-1.6 1.4-1.6 2.5V19h18v-1.6c0-1.5-1.1-2.6-2.6-2.8L14 14V3.5z', { fill: true }),
  turn: svg('M19.5 12a7.5 7.5 0 1 1-2.6-5.7M19.8 3.8v3.4h-3.4'),
  photo: svg('M4 8.5h3.2L8.8 6h6.4l1.6 2.5H20v10H4zM12 11a3 3 0 1 0 .01 0'),
  wave: svg('M8 13V6.2a1.4 1.4 0 0 1 2.8 0V11m0-.5V4.6a1.4 1.4 0 0 1 2.8 0V11m0-.4V6a1.4 1.4 0 0 1 2.8 0v8.2c0 3.6-2.4 6.3-5.9 6.3-2.6 0-4-1-5.4-3.4L4 13.4a1.5 1.5 0 0 1 2.6-1.5L8 14'),
  giggle: svg('M12 3.5a8.5 8.5 0 1 0 .01 0M8 10.5c.8-1 1.7-1 2.5 0M13.5 10.5c.8-1 1.7-1 2.5 0M7.8 14c2.4 3.3 6 3.3 8.4 0z'),
  cheer: svg('M12 3.5l2.3 5.2 5.7.6-4.3 3.8 1.3 5.6-5-3-5 3 1.3-5.6L4 9.3l5.7-.6z'),
  tick: svg('M5 12.5l4.5 4.5L19 7.5', { w: 3.4 }),
  x: svg('M6 6l12 12M18 6L6 18', { w: 3.6 }),
  save: svg('M5 4.5h11.5l3 3V19.5H5zM8 4.5v5h7v-5M8 19.5v-6h8v6'),
  lock: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M7.5 11V8.2a4.5 4.5 0 0 1 9 0V11" fill="none" stroke="currentColor" stroke-width="3" stroke-linecap="round"/><rect x="4.5" y="10.5" width="15" height="11" rx="2.5" fill="currentColor"/></svg>',
  wheel: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 2a10 10 0 0 1 10 10H12z" fill="#ff6fb1"/><path d="M22 12a10 10 0 0 1-10 10V12z" fill="#ffc93c"/><path d="M12 22A10 10 0 0 1 2 12h10z" fill="#4fe0a8"/><path d="M2 12A10 10 0 0 1 12 2v10z" fill="#5cc6ff"/></svg>',
  moves: '<svg viewBox="0 0 24 18" aria-hidden="true"><path d="M2 6c3-4 6 4 9 0s6 4 9 0M2 13c3-4 6 4 9 0s6 4 9 0" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round"/></svg>',
  hintTurn: '<svg viewBox="0 0 96 44" aria-hidden="true"><path d="M10 26c22-16 54-16 76 0M10 26l1-11M10 26l11 1M86 26l-1-11M86 26l-11 1" fill="none" stroke="currentColor" stroke-width="4" stroke-linecap="round" stroke-linejoin="round"/></svg>',
};
const html = (node, s) => { node.innerHTML = s; return node; };
// Motion Off in the app reaches the page as the browser's reduced motion; Gentle visuals comes in init.
const reduced = matchMedia('(prefers-reduced-motion: reduce)').matches;
let gentle = false;
const calm = () => reduced || gentle;

// ============================================================ the host
const host = carrier(window);
const post = (m) => { try { host?.postMessage(m); } catch { /* host gone */ } };
const log = (level, msg) => post({ type: 'log', level, msg: String(msg) });
host?.addEventListener('message', (e) => {
  const m = e.data;
  if (!m || typeof m.type !== 'string') return;
  if (m.type === 'init') {
    gentle = !!m.gentle; document.body.classList.toggle('gentle', gentle); setMaster(m.master);
    if ('saveForLook' in m || !isOpen) saveLook = m.saveForLook || null;
    if (Array.isArray(m.slots) || !isOpen) slots = Array.isArray(m.slots) ? m.slots : [];
    // An init while the room is open is the host's Refresh (the account's copy of her look came back), never a new
    // open: the tab, the camera and what she is trying on stay (avfix-1215 fault 5).
    if (isOpen) refreshSaved(m.look || null);
    else { holdFor(wearSaved(m.look || null)); opened(); }
    shop.refresh();
  }
  else if (m.type === 'volume') setMaster(m.master);
  else if (m.type === 'pause') setHostPaused(!!m.on);
  else if (m.type === 'photo-saved') photoSaved(m);
  else if (m.type === 'reset') { hostPaused = false; endReveal(); putBack(); post({ type: 'ready', protocol: 1 }); }
});
// her shop: which pieces are sold, their prices, what the account owns (./shop.js, through the same host)
const shop = createShop(host);
shop.onChange(() => { if (st && look) { paintRack(0); paintDock(); advanceSaveLook(); } });

// ============================================================ loading behind the scenes (lane zroomload)
// The page may be loaded before anyone opens the room (the host warms it while the app is idle), and an open may come
// before she is ready. Until she is, the whole room under the header is the loading card; her stage, the rack and the
// frame loop stay behind it. The card goes (OUT) only when the page is open, her model, first look and first pictures
// are in, and her first frames on screen are smooth; then the curtain over the stage rises.
let isOpen = false;            // init came and no reset since: the room is on screen
let coreDone = false;          // her model, start look and built-in pictures are in
let revealed = false, revealing = false;
let hostPaused = false;        // host paused the 3D loop (e.g. a video is playing)
let pauseTimer = 0, snapPoll = 0;
const pageHidden = () => typeof document !== 'undefined' && document.visibilityState === 'hidden';
function syncRun() {
  if (!st) return;
  if (shouldRunLoop({ open: isOpen, revealed, hostPaused, hidden: pageHidden() })) {
    clearTimeout(pauseTimer);
    st.run(true);
  } else {
    st.run(false);
  }
}
function setHostPaused(on) {
  on = !!on;
  if (hostPaused === on) return;
  hostPaused = on;
  clearTimeout(pauseTimer);
  if (on) {
    clearTimeout(snapPoll);
    snapPoll = 0;
  }
  syncRun();
  if (!on) {
    wakeSnaps();
    if (isOpen && !revealed && coreDone) maybeReveal();
  }
}
// What is loaded before the card goes, as ?reveal= for measuring: 'core', 'looks' (the Looks tab's pictures too, for
// at most LOOKS_CAP_MS of card) or 'all'.
const REVEAL = new URLSearchParams(location.search).get('reveal') || 'looks';
const LOOKS_CAP_MS = 6000;
const STEP = {
  files: ['Fetching her files', 0.04], model: ['Dressing her', 0.5], shaders: ['Dressing her', 0.56], textures: ['Dressing her', 0.64],
  'first-frame': ['Dressing her', 0.7], look: ['Dressing her', 0.74], pictures: ['Hanging up the clothes', 0.8],
};
function cardStep(name, k) {
  const s = STEP[name];
  if (s) { $('load-s').textContent = s[0]; k = k ?? s[1]; }
  if (typeof k === 'number') $('load-bar').style.transform = `scaleX(${Math.max(0.02, Math.min(1, k)).toFixed(3)})`;
}
// The first frames on screen: six in a row under 24 ms (or 1.5 s at most; a page the browser hides draws none).
function smoothFrames() {
  return new Promise((resolve) => {
    let last = 0, good = 0, done = false;
    const end = () => { if (!done) { done = true; resolve(); } };
    setTimeout(end, 1500);
    const tick = (t) => { if (done) return; if (last && t - last < 24) good++; else if (last) good = 0; last = t; if (good >= 6) end(); else requestAnimationFrame(tick); };
    requestAnimationFrame(tick);
  });
}
// The look an open brought, while it is still going on her (its files, her height and heels), or null.
let dressing = null;
function holdFor(p) {
  if (!p) return;
  const mine = p.catch(() => {}).then(() => { if (dressing === mine) dressing = null; });
  dressing = mine;
}
// The cover back over a room set behind the scenes, at once (no slide), while her look is put on.
function coverAgain() {
  const card = $('load');
  card.hidden = false; card.classList.remove('out', 'quiet');
  cardStep('look');
  const veil = $('veil');
  veil.classList.add('now'); veil.classList.remove('up');
  delete document.body.dataset.set;
}
async function maybeReveal() {
  if (revealed || revealing || !isOpen || !coreDone || !st || hostPaused || pageHidden()) return;
  // A room warmed and drawn behind the scenes (warmGpu) opens on her at once: the card and the curtain went when the
  // warm-up ended, and her first frames have nothing left to build (lane zwarm).
  let atOnce = stageSet;
  revealing = true;
  // The open brought another look than the one she was set in behind the scenes: nobody sees her change into it
  // piece by piece. When it is not on her within one task (a file still loading, a picture in the line), the cover
  // comes back and stays until she stands in it once (avfix-1215 fault 3).
  if (dressing) {
    await breath();
    if (dressing) {
      if (atOnce) { coverAgain(); atOnce = false; }
      await dressing;
      try { await st.upload(); } catch { /* drawn with the first frame instead */ }
    }
  }
  if (!isOpen || hostPaused || pageHidden()) { revealing = false; if (!isOpen) pauseSoon(); else syncRun(); return; }
  st.run(true);
  if (!atOnce) await smoothFrames();
  revealing = false;
  if (!isOpen || hostPaused || pageHidden()) { if (!isOpen) pauseSoon(); else syncRun(); return; }   // closed or paused while her first frames came
  revealed = true;
  lastInput = performance.now();   // the pictures still owed wait for a quiet moment after her first seconds on screen (lane zfix5)
  mark('revealed');
  cardStep(null, 1);
  const card = $('load');
  if (!atOnce) {
    card.classList.add('out');
    setTimeout(() => { card.hidden = true; }, calm() ? 700 : 420);
    setTimeout(() => { const v = $('veil'); v.classList.remove('now'); v.classList.add('up'); }, calm() ? 0 : 160);
  }
  if (!calm()) fx.append(html(el('div', 'hint'), ICON.hintTurn));
  setTimeout(() => document.querySelector('.hint')?.remove(), 4600);
  document.body.dataset.ready = '1';
  log('info', `dressing room ready: ${items('piece').length} pieces, ${items('hair').length} hairstyles, ${sets.length} looks`);
  log('info', 'dressing room load (ms since the page started): ' + timeline.map(([n, ms]) => `${n} ${ms}`).join(', '));
}
// After a close the frame loop stops (a kept or warmed page draws nothing while nobody looks); a quick reopen keeps it.
function pauseSoon() {
  clearTimeout(pauseTimer);
  if (hostPaused || pageHidden()) { st?.run(false); return; }
  pauseTimer = setTimeout(() => { if (!isOpen && !revealing) st?.run(false); }, 5000);
}

// ============================================================ the catalogue, read from her files at load
// SLOT, CLASH, UNCOVER and isUnder live in ./rules.js (with what a pick takes off), so node tests them.
// The Clothes rack and the On her list sort by slot (avfix-1215, owner pick B "On her"): the group, its word on the
// rack, and the word under a piece's name in the list. Sets live in the Looks tab only.
const GROUPS = [['top', 'Tops', 'Top'], ['bottom', 'Bottoms', 'Bottom'], ['dress', 'Dresses', 'Dress'], ['legs', 'Legs', 'Legs'], ['shoes', 'Shoes', 'Shoes'],
  ['extra', 'Extras', 'Extras'], ['under', 'Underwear', 'Under']];
const filterOf = (slot) => (slot === 'full' ? 'dress' : isUnder(slot) ? 'under' : ['top', 'bottom', 'dress', 'legs', 'shoes'].includes(slot) ? slot : 'extra');
// What the picture of a piece shows: centre as a share of her height, metres covered, degrees round her.
const VIEW = {
  top: { y: 0.71, span: 0.74 }, dress: { y: 0.6, span: 1.18 }, full: { y: 0.52, span: 2.0 }, bottom: { y: 0.36, span: 1.2 }, legs: { y: 0.27, span: 1.05 },
  shoes: { y: 0.07, span: 0.44, yaw: 30 }, hands: { y: 0.49, span: 0.8 }, belt: { y: 0.585, span: 0.52 }, neck: { y: 0.84, span: 0.4 }, ears: { y: 0.9, span: 0.3, yaw: 42 }, head: { y: 0.94, span: 0.42, yaw: 20 },
  utop: { y: 0.72, span: 0.56 }, ubot: { y: 0.515, span: 0.52 }, uset: { y: 0.62, span: 0.95 }, other: { y: 0.52, span: 2.0 },
  hair: { y: 0.855, span: 0.62, yaw: 24 }, shape: { y: 0.63, span: 1.1, aspect: 0.75, px: 300 }, look: { y: 0.515, span: 2.02, aspect: 0.75, px: 300 }, face: { y: 0.915, span: 0.34, yaw: 10 },
};

let st = null;                 // the stage (boot.js)
let absent = false;            // her files did not load: the room stays quiet
const cat = new Map();         // item id -> item
const sets = [];               // { id, label, pieces: [item ids] }
let baseTop = null, baseBottom = null;

function readWearSets(raw) {
  // accept a list or a map, and pieces under any of the likely names
  const list = Array.isArray(raw) ? raw : raw && typeof raw === 'object' ? Object.entries(raw).map(([id, v]) => (Array.isArray(v) ? { id, pieces: v } : { id, ...v })) : [];
  return list.map((s) => ({ id: s.id, label: s.label || s.name || s.id, pieces: (s.pieces || s.items || s.wear || s.parts || []).map((p) => (typeof p === 'string' ? p : p.id)) }))
    .filter((s) => s.id && s.pieces.length);
}

function buildCatalogue() {
  const m = st.manifest;
  const dyeable = new Set(st.parts.tintable().map((p) => p.id));   // pieces that take a colour (viewer/stage/dyes.js)
  for (const p of st.parts.outfits()) {
    const slot = SLOT[p.slot] || 'other';
    const it = { id: p.id, kind: 'piece', src: 'builtin', label: p.label || p.id, slot, base: p.default === true, tint: dyeable.has(p.id) };
    if (it.base && slot === 'utop') baseTop = it.id;
    if (it.base && slot === 'ubot') baseBottom = it.id;
    cat.set(it.id, it);
  }
  for (const w of st.wearIndex.items || []) {
    wearRules.set(w.id, w);
    // a bikini piece says slot "underwear" and sub "top" or "bottom"; what it hides tells the same story
    const hides = w.hides || [];
    let slot = SLOT[w.slot] || 'other';
    if (slot === 'uset') {
      const t = w.sub === 'top' || (hides.includes(baseTop) && !hides.includes(baseBottom)), b = w.sub === 'bottom' || (hides.includes(baseBottom) && !hides.includes(baseTop));
      slot = t ? 'utop' : b ? 'ubot' : 'uset';
    }
    const clears = [];
    if (hides.includes('hands')) clears.push('hands');
    if (hides.includes('legs') && slot !== 'legs') clears.push('legs');     // trousers and skirts that bring their own legs: no stockings
    if (!isUnder(slot) && hides.includes(baseTop)) clears.push('utop', 'uset');
    if (!isUnder(slot) && hides.includes(baseBottom)) clears.push('ubot', 'uset');
    cat.set('w:' + w.id, { id: 'w:' + w.id, wid: w.id, kind: 'piece', src: 'wear', label: w.label || w.id, slot, clears, tint: !!st.addons.tintable?.(w.id) });
  }
  for (const l of m.looks || []) {
    const pieces = (l.parts || []).filter((id) => cat.has(id));
    if (pieces.length) sets.push({ id: 's:' + l.id, label: l.label || l.id, pieces, builtin: true });
  }
  for (const s of readWearSets(st.wearIndex.sets)) {
    const pieces = s.pieces.map((id) => 'w:' + id).filter((id) => cat.has(id));
    if (pieces.length) sets.push({ id: 's:w:' + s.id, label: s.label, pieces });
  }
  for (const s of sets) for (const id of s.pieces) if (!cat.get(id).set) cat.get(id).set = s.id;
  // what each look puts on her: its own pieces that are worn together (avfix-1215 fault 6); the Clothes tab still
  // groups every piece of it under its name
  for (const s of sets) s.wear = setWearable(s.pieces, cat, wearRule);
  // hair: the updo she came with, then every other style
  const own = (m.hair || [])[0];
  cat.set('h:own', { id: 'h:own', hid: null, kind: 'hair', label: own?.label || 'Updo', length: 'short' });
  for (const h of st.hairIndex.items || []) cat.set('h:' + h.id, { id: 'h:' + h.id, hid: h.id, kind: 'hair', label: h.label || h.id, length: h.length || '', moves: !!h.moves });
  // our own names (./items.json) over the ones her files carry
  for (const it of cat.values()) { const l = shop.label(it.id); if (l) it.label = l; }
  for (const s of sets) { const l = s.id.startsWith('s:w:') ? shop.setLabel(s.id.slice(4)) : null; if (l) s.label = l; }
}
const items = (kind) => [...cat.values()].filter((i) => i.kind === kind);

// ============================================================ the look she has on
// She starts in the built-in look her tube shows, with the hairstyle the hair index's defaults give that look.
function startHair(pieces) {
  for (const r of st.hairIndex.defaults?.rules || []) if (pieces.includes(r.whenWorn) && cat.has('h:' + r.hair)) return 'h:' + r.hair;
  return 'h:own';
}
// Her resting mood (the Face tab): part of a look, saved with it when it is not the soft smile she starts with.
const START_MOOD = 'softSmile';
const knownMood = (id) => { try { return (st.life?.list()?.emotions || []).some((e) => (typeof e === 'string' ? e : e.id ?? e.name) === id); } catch { return false; } };
const restMood = () => { try { st.life?.setEmotion(look.mood); } catch { /* fine */ } };
function defaultLook() {
  const pieces = [...(sets.find((s) => s.id === 's:' + START_OUTFIT)?.pieces || [])].filter((id) => !cat.get(id).base);
  return { pieces, hair: startHair(pieces), hairColor: HAIR_PRESETS[0].hex, eye: null, tints: {}, mk: {}, body: {}, face: {}, mood: START_MOOD };
}
const clone = (o) => JSON.parse(JSON.stringify(o));
let look = null, start = null;
const keyOf = (l) => JSON.stringify([[...l.pieces].sort(), l.hair, l.hairColor, l.eye, l.tints, l.mk || {}, roundMap(l.body), roundMap(l.face), l.mood]);
const roundMap = (m) => Object.fromEntries(Object.entries(m || {}).filter(([, v]) => Math.abs(v) > 0.004).map(([k, v]) => [k, +v.toFixed(2)]).sort());
const dirty = () => !!look && keyOf(look) !== keyOf(start);
// What she may keep (owner 2026-12-10): a sold piece or hairstyle the account does not own is only tried on. It comes
// off when the room saves or closes. What she wore last with nothing only tried on is remembered, so a closed room puts
// her back in that outfit (a dress tried on over a bought one gives the bought one back), with every colour and shape
// change kept.
const tried = (l = look) => [...l.pieces.filter((id) => !shop.mayKeep(id)), ...(shop.mayKeep(l.hair) ? [] : [l.hair])];
let lastKept = null;           // { pieces, hair } of the last look with nothing only tried on
function noteKept() { if (look && !tried().length) lastKept = { pieces: [...look.pieces], hair: look.hair }; }
function kept(l) {
  const k = clone(l);
  if (k.pieces.some((id) => !shop.mayKeep(id))) k.pieces = (lastKept?.pieces || k.pieces).filter((id) => shop.mayKeep(id));
  if (!shop.mayKeep(k.hair)) k.hair = lastKept && shop.mayKeep(lastKept.hair) ? lastKept.hair : 'h:own';
  return k;
}
const worn = (id) => (cat.get(id)?.kind === 'hair' ? look.hair === id : cat.get(id)?.base ? !underReplaced(cat.get(id).slot) : look.pieces.includes(id));
const underReplaced = (slot) => look.pieces.some((id) => { const s = cat.get(id).slot; return s === slot || s === 'uset'; });

// same slot out; what the piece covers or replaces out; and a piece of underwear put on takes off what would hide it
// then the wear index's pairs (her own and the app's, bug 28), so the add-ons get only what can be worn together
function putOn(id) { look.pieces = putOnWorn(look.pieces, id, cat, wearRule); }
// What a pick would take off her, the room's slot rules and the wear index's excludes together (preview bug 16: the
// over-knee boots took the jeans and belt off with no word). The card names it before the pick.
const wearRules = new Map();
// A built-in piece answers with the index's `builtIn` rule (layer, zones), so a bought piece that crosses one takes it
// off by the same rule as two bought pieces (avfix-1215 faults 4 and 6), and the card names it before the pick.
const builtInRule = (id) => { const b = st?.wearIndex?.builtIn?.[id]; return b && cat.get(id)?.src === 'builtin' ? { id, ...b } : null; };
const wearRule = (wid) => withAppExcludes(wearRules.get(wid) || builtInRule(wid) || null);
const offFor = (id) => (look && cat.get(id)?.kind === 'piece' ? takesOff(look.pieces, id, cat, wearRule) : []);
function takeOff(id) { look.pieces = look.pieces.filter((p) => p !== id); }

// ----- applying it to her. Built-in pieces, colours and sliders answer in the same frame; a hairstyle or a wear piece
// that has not been loaded yet takes its download first. The latest wish always wins.
const hairHid = () => cat.get(look.hair)?.hid || null;
const wearIds = () => look.pieces.map((id) => cat.get(id)).filter((i) => i.src === 'wear').map((i) => i.wid);
// How high she stands: the page settles the built-in heels; while a wear piece is on, the add-ons do (its shoes carry
// their own lift), and when the last one comes off the page settles her again.
const heels = () => st.settleHeels(st.addons.wear().length > 0);
async function setWear(ids) { await st.addons.setWear(ids); heels(); }
function applySync() {
  st.parts.wearSet(look.pieces.filter((id) => cat.get(id).src === 'builtin'));
  heels();
  st.look.setHairColor(look.hairColor);
  if (look.eye) st.look.setEyeColor(look.eye); else st.look.resetEyes?.();
  const mk = look.mk || {};
  st.look.setSkinTone?.(mk.skin || null); st.look.setNails?.(mk.nails || null); st.look.setLips?.(mk.lips || null);
  st.look.setBlush?.(mk.blush || null); st.look.setEyeshadow?.(mk.shadow || null);
  for (const p of st.parts.tintable()) st.parts.setTint(p.id, look.tints[p.id] || null);
  // bought pieces take theirs as they load (viewer/addons setTint keeps it until then)
  for (const it of cat.values()) if (it.src === 'wear' && it.tint) st.addons.setTint(it.wid, look.tints[it.id] || null);
}
// Everything that swaps a loaded file on her goes through one line, so a picture being taken in the background and
// a click never cross: the click waits for at most one download.
let chain = Promise.resolve();
const inLine = (fn) => (chain = chain.catch(() => {}).then(fn));
function applyAll() {
  applySync();
  return inLine(async () => {
    applySync();
    await setWear(wearIds());
    // The add-ons keep her wear index's layer, zone and excludes rules and may take a piece off: the cards follow her.
    look.pieces = look.pieces.filter((id) => cat.get(id).src !== 'wear' || st.addons.wear().includes(cat.get(id).wid));
    if ((st.addons.hair() || null) !== hairHid()) await st.addons.setHair(hairHid() || 'own');
  });
}
const morphTarget = () => ({ ...zeroMorphs, ...look.body, ...look.face });
let zeroMorphs = {};
let tween = null;
function tweenMorphs(ms = 380) {
  const to = morphTarget(), from = {};
  for (const n of Object.keys(to)) from[n] = st.morphs.getMorph(n) || 0;
  tween = { t: 0, ms: reduced ? 1 : ms, from, to };
}
function setMorphsNow() { const to = morphTarget(); for (const [n, v] of Object.entries(to)) st.morphs.setMorph(n, v); tween = null; }

// ============================================================ sound: the app's own bubble pops, on unless the player muted them
// The switch changes only when the player presses the switch itself, and the page keeps that choice for the next open
// (desk1210c: a first click anywhere in the page used to switch the sound on, over a mute the player had chosen). Every
// pop follows a press in the page, so the default of on never needs an autoplay unlock.
const SOUND_KEY = 'ccp.dressingRoom.sound';
let soundOn = (() => { try { return localStorage.getItem(SOUND_KEY) !== 'off'; } catch { return true; } })();
function keepSound() { try { localStorage.setItem(SOUND_KEY, soundOn ? 'on' : 'off'); } catch { /* not kept: on again next open */ } }
// The app's master volume (preview bug 47: the page played at full volume with the app's master at 0). The host sends
// it in init and in a volume frame when it moves; every pop and her recorded laughs are scaled by it, and at 0 nothing
// plays at all. Until a host says, full volume.
let master = 1;
function setMaster(v) { if (typeof v === 'number' && !Number.isNaN(v)) master = Math.min(1, Math.max(0, v)); }
const roomGain = () => masterGain(master);
const POPS = ['Pop.mp3', 'Pop2.mp3', 'Pop3.mp3'].map((f) => { const a = new Audio('./sfx/' + f); a.preload = 'auto'; return a; });
function pop(i = 0, rate = 1, vol = 0.5, delay = 0) {
  if (hostPaused) return;
  if (!soundOn || roomGain() <= 0) return;
  const go = () => { if (hostPaused) return; const g = roomGain(); if (g <= 0) return; const a = POPS[i % 3].cloneNode(); a.volume = Math.min(1, vol * g); a.preservesPitch = false; a.playbackRate = rate; a.play().catch(() => {}); };
  if (delay) setTimeout(go, delay); else go();
}
function paintSound() { const b = $('sound'); b.setAttribute('aria-pressed', String(soundOn)); b.innerHTML = soundOn ? ICON.soundOn : ICON.soundOff; b.title = soundOn ? 'Sound on' : 'Sound off'; }

// ============================================================ her reactions
let lastReact = 0, reactN = 0;
// Her giggle (owner pick 2026-12-10): the recorded light laugh, hand to her mouth, with one of her nine recorded laughs
// (acting.json giggleStyles.M, picked by LIFE, never the same one twice in a row). Aloud on every mod while the room's
// sound is on; with it off she plays the same laugh silent. Returns LIFE's answer for a giggle (its sound and timing).
function emote(name, withSound = false) {
  if (!st?.life) return null;
  try {
    if (name === 'giggle') return st.life.giggle({ sound: withSound && soundOn && !hostPaused && roomGain() > 0 });
    st.life.playEmote(name, null);
  } catch (e) { console.warn(e); }
  return null;
}
function act(name) { if (!st?.life) return; try { st.life.act(name); } catch (e) { console.warn(e); } }
function react(kind) {
  const now = performance.now();
  if (now - lastReact < 1100) return;
  lastReact = now; reactN++;
  if (kind === 'look') { if (reactN % 2) emote('giggle', true); else emote('blowKiss'); }
  else if (kind === 'bare') act('shy');
  else if (kind === 'hair') emote('headTilt');
  else if (kind === 'eyes') return; // her eyes and makeup are what the player is looking at: she keeps them open (owner 2026-12-15)
  else if (reactN % 4 === 0) emote('giggle', true);
  else emote(['headTilt', 'nod'][reactN % 2]);
}

// ============================================================ stage effects (each one comes in and goes out by itself)
const fx = $('fx');
const BONE = { top: ['spine_04', 0], dress: ['spine_03', 0], full: ['spine_03', 0], bottom: ['pelvis', -0.12], legs: ['calf_l', 0], shoes: ['foot_l', 0], hands: ['hand_r', 0],
  belt: ['pelvis', 0.06], neck: ['neck_01', 0], ears: ['head', 0.04], head: ['head', 0.14], utop: ['spine_04', 0], ubot: ['pelvis', 0], uset: ['spine_02', 0], other: ['spine_03', 0], hair: ['head', 0.12] };
function pointFor(slot) {
  const [b, lift] = BONE[slot] || BONE.other;
  return st.project(b, lift) || { x: fx.clientWidth / 2, y: fx.clientHeight / 2 };
}
// Stars burst where the piece sits and fade in 0.6 s. With reduced motion or Gentle visuals there is no burst at all.
function burst(p, n = 7) {
  if (calm()) return;
  const b = el('div', 'burst');
  b.style.left = p.x + 'px'; b.style.top = p.y + 'px';
  b.append(el('b'));
  for (let i = 0; i < n; i++) {
    const s = el('i'), a = (i / n) * Math.PI * 2 + Math.random() * 0.5, r = 46 + Math.random() * 34;
    s.style.setProperty('--dx', Math.cos(a) * r + 'px'); s.style.setProperty('--dy', Math.sin(a) * r + 'px'); s.style.setProperty('--r', (Math.random() * 240 - 120) + 'deg');
    s.style.animationDelay = Math.random() * 60 + 'ms';
    b.append(s);
  }
  fx.append(b);
  setTimeout(() => b.remove(), 900);
}
function kick(node, cls = 'kick') { node.classList.remove(cls); void node.offsetWidth; node.classList.add(cls); }

// ============================================================ pictures of the pieces (taken from her, between frames)
// Each picture is copied off the frame on the GPU in the task that dressed her for it, and scaled and encoded later
// (boot.js snapAsync), so taking one never stalls a frame for its encode (lane zroomload).
const thumbs = new Map();
function setThumb(id, url) {
  if (!url) return;
  const was = thumbs.get(id);
  thumbs.set(id, url);
  for (const n of document.querySelectorAll(`[data-thumb="${CSS.escape(id)}"]`)) {
    const old = n.querySelector('img');
    if (old) { old.src = url; continue; }
    n.querySelector('.wait')?.remove();
    const img = el('img', 'fresh'); img.src = url; img.alt = '';
    n.prepend(img);
  }
  if (was && was !== url && was.startsWith('blob:')) setTimeout(() => URL.revokeObjectURL(was), 2000);
}
function takeShot(view) {
  if (!canSnap()) return Promise.resolve(null);
  const g = st.scene.getObjectByName('__ground'), gv = g?.visible;
  if (g) g.visible = false;
  const url = st.snapAsync(view);
  if (g) g.visible = gv;
  return url;
}
// Built-in pieces, shapes and colours: dress her for the picture, take it, dress her back, all inside one task, so
// the screen never shows it. Returns the picture's promise.
function snapWith(view, setup) {
  setup?.();
  heels();
  const url = takeShot(view);
  applySync();
  return url;
}
// Built-in pictures are taken at once when the canvas draws; on a page the host keeps hidden (its pre-warm) they wait
// in the queue as jobs, and one that comes back empty goes back into the queue (lane zfix5).
async function builtinThumbs() {
  const out = [], later = [];
  const shoot = async (id, tab, view, setup, after) => {
    const shot = () => { const u = snapWith(view, setup); after?.(); return u; };
    // a piece the page cannot photograph yet is still drawn once while it waits (warmGpu); shapes and faces need not be
    const draw = tab === 'clothes' || tab === 'looks' ? () => drawWith(setup) : null;
    if (!canSnap()) { later.push({ tab, id, shot, draw, tries: 0 }); return; }
    out.push(shot().then((u) => (u ? setThumb(id, u) : jobs.push({ tab, id, shot, tries: 1 }))));
    await breath();
  };
  for (const it of items('piece').filter((i) => i.src === 'builtin')) await shoot(it.id, 'clothes', VIEW[it.slot] || VIEW.other, () => st.parts.wearSet(it.base ? [] : [it.id]));
  for (const s of sets.filter((x) => x.pieces.every((id) => cat.get(id).src === 'builtin'))) {
    await shoot(s.id, 'looks', VIEW.look, () => st.parts.wearSet(s.pieces.filter((id) => !cat.get(id).base)));
  }
  for (const p of BODY_PRESETS) await shoot('body:' + p.id, 'body', VIEW.shape, () => { st.parts.wearSet([]); for (const [n, v] of Object.entries({ ...zeroMorphs, ...p.m })) st.morphs.setMorph(n, v); }, setMorphsNow);
  for (const p of FACE_PRESETS) await shoot('face:' + p.id, 'face', { ...VIEW.face }, () => { for (const [n, v] of Object.entries({ ...zeroMorphs, ...look.body, ...p.m })) st.morphs.setMorph(n, v); }, setMorphsNow);
  await shoot(look.hair, 'hair', VIEW.hair);
  await Promise.all(out);
  jobs.unshift(...later);
}
function drawWith(setup) {
  setup?.();
  heels();
  st.drawOnce();
  applySync();
}
// A hairstyle or a wear piece has to be on her to be photographed. The file is loaded first; then she is dressed for
// the picture, photographed and dressed back with no frame drawn in between, so the screen never shows it.
async function shootWear(view, wids, builtinIds = []) {
  const back = st.addons.wear();
  await setWear(wids);                       // downloads what is missing
  st.parts.wearSet(builtinIds); heels();
  await setWear(wids);                       // loaded now: only works out what shows
  const url = takeShot(view);
  applySync();
  await setWear(back);
  if (st.shouldEvictUnworn?.()) st.addons.evictUnworn?.();
  return url;
}
async function shootHair(hid) {
  const back = st.addons.hair() || 'own';
  await st.addons.setHair(hid || 'own');
  const url = takeShot(VIEW.hair);
  await st.addons.setHair(back);
  if (st.shouldEvictUnworn?.()) st.addons.evictUnworn?.();
  return url;
}
const pause = (ms) => new Promise((r) => setTimeout(r, ms));
// The same dressing for a frame drawn and thrown away instead of a picture (warmGpu).
async function drawWear(wids, builtinIds = []) {
  const back = st.addons.wear();
  await setWear(wids);
  st.parts.wearSet(builtinIds); heels();
  await setWear(wids);
  st.drawOnce();
  applySync();
  await setWear(back);
}
async function drawHair(hid) {
  const back = st.addons.hair() || 'own';
  await st.addons.setHair(hid || 'own');
  st.drawOnce();
  await st.addons.setHair(back);
}

// ----- the GPU warm-up of a page that cannot take pictures yet (lane zwarm, desk1210e). The host pre-warms the room
// hidden and unsized, and such a page draws no frame of its own: everything a first frame needs (her look's textures,
// the shadow pass, the GPU's own shader variants for each draw, made on first use) was left to the open, so a warmed
// room opened on an empty sheet for about a second, then the loading card, then her. Here, while nobody looks, she is
// drawn once in her look and once in every piece and hairstyle waiting for its picture (dressed and dressed back in
// one task, as for a picture), and each draw waits for the GPU to finish before the next. An open stops it at once;
// what was not drawn yet is drawn with its picture, as before.
let gpuWarmed = false, stageSet = false;
const cannotWarm = () => isOpen || hostPaused || canSnap();
async function warmGpu() {
  if (gpuWarmed || cannotWarm()) return;
  gpuWarmed = true;
  const t0 = performance.now();
  let n = 0;
  await inLine(async () => { if (!cannotWarm()) { st.drawOnce(); n++; } });
  await st.gpuIdle();
  for (const job of [...jobs]) {
    if (cannotWarm()) break;
    const draw = job.draw || (job.wids ? () => drawWear(job.wids, job.builtin || []) : job.hid !== undefined ? () => drawHair(job.hid) : null);
    if (!draw) continue;
    await inLine(async () => { if (cannotWarm()) return; try { await draw(); n++; } catch (e) { console.warn('[room] warm draw:', e); } });
    await st.gpuIdle();
  }
  mark('gpu');
  log('info', `dressing room: drawn ${n} times behind the scenes in ${Math.round(performance.now() - t0)} ms${cannotWarm() ? ' (cut short by the open)' : ''}`);
  if (cannotWarm()) return;
  // Done with nobody looking: the stage is set now, so the open's first paint is her on stage (no card, no curtain).
  stageSet = true;
  $('load').hidden = true;
  const veil = $('veil');
  veil.classList.add('now', 'up');
  document.body.dataset.set = '1';
}

// ----- when a picture can be taken at all (lane zfix5, desk1210d): the host pre-warms the room with its web view hidden
// and unsized, so the canvas is 2 by 2 and the page draws nothing; every picture taken then came back empty and was
// dropped for good. Pictures wait until the canvas draws (the room shown), and the jobs stay queued until then.
const canvasEl = $('canvas');
const canSnap = () => canTakeThumbnails({ hostPaused, hidden: pageHidden(), width: canvasEl.width, height: canvasEl.height });
let snapWaiters = [];
function wakeSnaps() {
  if (!snapWaiters.length) return;
  if (!canSnap()) {
    clearTimeout(snapPoll);
    snapPoll = 0;
    // Skip periodic polling while paused or hidden: resume and visibilitychange wake waiters explicitly.
    if (!hostPaused && !pageHidden()) snapPoll = setTimeout(wakeSnaps, 1000);
    return;
  }
  clearTimeout(snapPoll);
  snapPoll = 0;
  const w = snapWaiters; snapWaiters = [];
  for (const r of w) r();
}
// the stage's own resize sets the canvas size after this page's observers run, so look a moment later
const wakeSoon = () => setTimeout(wakeSnaps, 60);
document.addEventListener('visibilitychange', () => {
  syncRun();
  wakeSoon();
  if (!hostPaused && !pageHidden() && isOpen && !revealed && coreDone) maybeReveal();
});
new ResizeObserver(wakeSoon).observe(canvasEl);
const whenSnap = () => (canSnap() ? Promise.resolve() : new Promise((r) => { snapWaiters.push(r); wakeSoon(); }));

// ----- when background work may run. Hidden (warming before an open, or after a close) or behind the loading card:
// at once. While she is on screen: in a quiet moment only, nobody touching the room and the camera still, so her frames
// stay smooth; a job never waits more than about half a minute.
let lastInput = -1e9;
for (const t of ['pointerdown', 'wheel', 'keydown']) window.addEventListener(t, () => { lastInput = performance.now(); }, { capture: true, passive: true });
window.addEventListener('pointermove', (e) => { if (e.buttons) lastInput = performance.now(); }, { capture: true, passive: true });
const onScreen = () => isOpen && revealed && document.visibilityState !== 'hidden';
const idle = (ms) => new Promise((r) => (typeof requestIdleCallback === 'function' ? requestIdleCallback(() => r(), { timeout: ms }) : setTimeout(r, 80)));
async function quietSlot() {
  for (let i = 0; i < 40 && onScreen(); i++) {
    await idle(600);
    if (!onScreen()) return;
    if (performance.now() - lastInput > 1600 && !st.cam.moving()) return;
    await pause(300);
  }
}

// ----- the warm-up: every hairstyle and wear piece is fetched one after another in the background and gets its
// picture on the way, so a first try-on answers at once. The tab on screen goes first.
const jobs = [];
function queueWarm() {
  const queued = new Set(jobs.map((j) => j.id));
  for (const s of sets.filter((x) => !thumbs.has(x.id))) {
    const of = s.wear.map((id) => cat.get(id));
    if (queued.has(s.id)) continue;
    jobs.push({ tab: 'looks', id: s.id, tries: 0, wids: of.filter((i) => i.src === 'wear').map((i) => i.wid), builtin: of.filter((i) => i.src === 'builtin' && !i.base).map((i) => i.id), shot: () => shootWear(VIEW.look, of.filter((i) => i.src === 'wear').map((i) => i.wid), of.filter((i) => i.src === 'builtin' && !i.base).map((i) => i.id)) });
  }
  for (const it of items('piece').filter((i) => i.src === 'wear')) jobs.push({ tab: 'clothes', id: it.id, tries: 0, wids: [it.wid], shot: () => shootWear(VIEW[it.slot] || VIEW.other, [it.wid]) });
  thumbHue = look.hairColor.toLowerCase();
  for (const it of items('hair').filter((h) => !thumbs.has(h.id) && !queued.has(h.id))) jobs.push({ tab: 'hair', id: it.id, tries: 0, hid: it.hid, shot: () => shootHair(it.hid) });
}
const jobsFor = (tab) => jobs.filter((j) => j.tab === tab).length;
// Nobody is looking (behind the card, or the page warmed before an open): fetch, parse and build the files of these
// jobs a few at a time first, so the pictures after it are quick.
async function preloadFor(list) {
  if (onScreen() || st.shouldEvictUnworn?.()) return;
  await st.addons.preload('wear', list.flatMap((j) => j.wids || []));
  if (!onScreen()) await st.addons.preload('hair', list.map((j) => j.hid).filter(Boolean));
}
// only: run the jobs of that tab and stop (the pictures behind the loading card); until: stop when it says so.
// A hidden page takes no picture: behind the card (only) it goes on without them, the jobs stay queued; the background
// run waits until the room is shown, and until her reveal is over. An empty picture goes back into the queue (three
// tries; a page hidden while it was taken does not count one).
const MAX_TRIES = 3;
let heldSaid = false;
async function warm({ only = null, until = () => false } = {}) {
  while (jobs.length && !until()) {
    if (only && !jobsFor(only)) return;
    if (!canSnap()) {
      if (only) return;
      await warmGpu();
      if (canSnap()) continue;
      if (!heldSaid) { heldSaid = true; document.body.dataset.held = '1'; log('info', `dressing room: ${jobs.length} pictures wait until the room is shown (page ${document.visibilityState}, canvas ${canvasEl.width}x${canvasEl.height}, laid out ${canvasEl.clientWidth}x${canvasEl.clientHeight})`); }
      await whenSnap();
      continue;
    }
    if (!only && isOpen && !revealed) { await pause(120); continue; }   // her first frames on screen go first
    await quietSlot();
    if (!canSnap()) continue;
    const want = only || state.tab;
    let i = jobs.findIndex((j) => j.tab === want);
    if (i < 0) { if (only) return; i = 0; }
    const job = jobs.splice(i, 1)[0];
    await inLine(async () => {
      if (!canSnap()) { jobs.unshift(job); return; }
      let url = null;
      try { url = await job.shot(); } catch (e) { console.warn('[room] no picture:', e); }
      if (url) { setThumb(job.id, url); return; }
      if (!canSnap()) jobs.unshift(job);                       // hidden while it was taken: as good as untried
      else if (++job.tries < MAX_TRIES) jobs.push(job);
      else log('warn', 'dressing room: no picture of ' + job.id);
    });
    await breath();
  }
}
// Started again whenever a job comes back to the queue after the first run ended.
let pumping = null;
function pump() {
  if (!pumping) pumping = warm().finally(() => { pumping = null; if (jobs.length && coreDone) pump(); });
  return pumping;
}
// The style cards show her own colour: a new colour takes every picture again.
let hairRun = 0, thumbHue = null;
const hairThumbsIfStale = () => { if (thumbHue !== null && look.hairColor.toLowerCase() !== thumbHue) hairThumbs(); };
async function hairThumbs() {
  const run = ++hairRun;
  thumbHue = look.hairColor.toLowerCase();
  for (const it of items('hair')) {
    if (run !== hairRun) return;
    await whenSnap();
    if (run !== hairRun) return;
    await quietSlot();
    if (run !== hairRun) return;
    if (!canSnap()) {
      await whenSnap();
      if (run !== hairRun) return;
    }
    await inLine(async () => {
      if (!canSnap()) {
        if (coreDone && !jobs.some((j) => j.id === it.id)) { jobs.push({ tab: 'hair', id: it.id, tries: 0, hid: it.hid, shot: () => shootHair(it.hid) }); pump(); }
        return;
      }
      let url = null;
      try { url = await shootHair(it.hid); } catch (e) { console.warn('[room] no picture of', it.id, e); }
      if (url) setThumb(it.id, url);
      else if (coreDone && !jobs.some((j) => j.id === it.id)) { jobs.push({ tab: 'hair', id: it.id, tries: 1, hid: it.hid, shot: () => shootHair(it.hid) }); pump(); }
    });
    await pause(30);
  }
}

// ============================================================ body and face: presets first, sliders behind a fold
const BODY_PRESETS = [
  { id: 'made', label: 'As made', m: {} },
  { id: 'slim', label: 'Slim', m: { Body_ChestSizeNeg: 0.5, Body_HipSizeNeg: 0.7 } },
  { id: 'curvy', label: 'Curvy', m: { Body_ChestSizePos: 0.55, Body_Cleavage: 0.4, Body_HipsBigger: 0.7, Body_ButtSizePos: 0.6 } },
  { id: 'fit', label: 'Athletic', m: { Body_Athletic: 0.85, Body_ChestSizeNeg: 0.2 } },
  { id: 'soft', label: 'Soft', m: { Body_WeightPos: 0.6, Body_HipsBigger: 0.35, Body_ChestSizePos: 0.3 } },
  { id: 'bimbo', label: 'Bimbo', m: { Body_ChestSizePos: 1, Body_Cleavage: 0.8, Body_ButtSizePos: 0.85, Body_HipsBigger: 0.55 } },
];
const FACE_PRESETS = [
  { id: 'made', label: 'As made', m: {} },
  { id: 'doll', label: 'Doll', m: { EyeSizePos: 0.6, LipUpperSizePos: 0.5, LipLowerSizePos: 0.5, NoseSizeNeg: 0.45, CheekBulgePos: 0.25 } },
  { id: 'fox', label: 'Fox', m: { EyelidOuterHeightPos: 0.7, CheekboneSizePos: 0.6, NoseWidthNeg: 0.4, LipCornerHeightPos: 0.4 } },
  { id: 'elf', label: 'Elf', m: { ElfEarsLong: 1, EyeSizePos: 0.25, CheekboneSizePos: 0.35 } },
];
// One slider for a pair of opposite shapes (Chest - and Chest +), so there is half as much to drag.
const BODY_SLIDERS = [
  ['Chest', 'Body_ChestSizeNeg', 'Body_ChestSizePos'], ['Cleavage', null, 'Body_Cleavage'], ['Waist', null, 'Body_WaistSizePos'], ['Hips', 'Body_HipSizeNeg', 'Body_HipsBigger'],
  ['Butt', null, 'Body_ButtSizePos'], ['Legs', null, 'Body_LegSizePos'], ['Arms', null, 'Body_ArmSizePos'], ['Weight', null, 'Body_WeightPos'], ['Toned', null, 'Body_Athletic'],
];
const FACE_WORDS = { 'eye seperate': 'eye spacing', 'brows rounded': 'brow arch', 'elf ears long': 'elf ears', 'elf ears down': 'ear tilt', aging: 'age' };
function faceSliders() {
  // Pair the face shapes by name (NoseWidthNeg / NoseWidthPos, NostrilHeightDown / NostrilHeightUp) and group them by feature.
  const names = (st.manifest.morphs?.face || []).filter((n) => st.morphs.hasMorph(n));
  const used = new Set(), out = [];
  const groupOf = (n) => (/^(Eye|Eyelid|Brows)/.test(n) ? 'Eyes' : /^(Nose|Nostril)/.test(n) ? 'Nose' : /^Lip/.test(n) ? 'Lips' : /^(Cheek|Jaw|Chin)/.test(n) ? 'Cheeks and jaw' : /^Elf/.test(n) ? 'Ears' : 'Age');
  for (const n of names) {
    if (used.has(n)) continue;
    let neg = null, pos = n, base = n;
    const m = n.match(/^(.*?)(Pos|Neg|Up|Down)$/);
    if (m) {
      base = m[1];
      const other = base + { Pos: 'Neg', Neg: 'Pos', Up: 'Down', Down: 'Up' }[m[2]];
      if (names.includes(other)) { neg = m[2] === 'Neg' || m[2] === 'Down' ? n : other; pos = neg === n ? other : n; used.add(other); }
      else if (m[2] === 'Neg' || m[2] === 'Down') { neg = n; pos = null; }
    }
    used.add(n);
    const words = base.replace(/([a-z])([A-Z])/g, '$1 $2').toLowerCase();
    const label = FACE_WORDS[words] || words;
    out.push({ group: groupOf(n), label: label.charAt(0).toUpperCase() + label.slice(1), neg, pos });
  }
  return out;
}

// ============================================================ painting the sheet
const state = { tab: 'looks', filter: 'all', faceGroup: 'Eyes', fresh: new Set(), busy: new Set() };
const TABS = [['looks', 'Looks', 'pink'], ['clothes', 'Clothes', 'tang'], ['hair', 'Hair', 'gold'], ['body', 'Body', 'mint'], ['face', 'Face', 'sky']];
const COLOR = { pink: '#ff6fb1', tang: '#ff9440', gold: '#ffc93c', mint: '#4fe0a8', sky: '#5cc6ff' };
const CAM = { looks: 'full', clothes: 'full', hair: 'portrait', body: 'full', face: 'face' };

function paintTabs(popId) {
  const nav = $('tabs');
  nav.replaceChildren();
  for (const [id, label, col] of TABS) {
    const b = el('button', 's-tab', label);
    b.style.setProperty('--tc', COLOR[col]);
    b.setAttribute('aria-selected', String(state.tab === id));
    if (id === popId) b.classList.add('pop');
    b.addEventListener('click', () => goTab(id));
    nav.append(b);
    if (state.tab === id) nav.style.setProperty('--tabc', COLOR[col]);
  }
}
function goTab(id) {
  if (state.tab === id) return;
  const order = TABS.map((t) => t[0]);
  const dir = order.indexOf(id) > order.indexOf(state.tab) ? 1 : -1;
  state.tab = id;
  pop(1, 1.25, 0.25);
  if (CAM[id] && st) st.cam.go(CAM[id]);
  paintTabs(id);
  paintRack(dir);
  paintCam();
  paintDock();
}

function niche(id) {
  const n = el('span', 'niche');
  n.dataset.thumb = id;
  if (thumbs.has(id)) { const img = el('img'); img.src = thumbs.get(id); img.alt = ''; n.append(img); }
  else n.append(el('span', 'wait'));
  return n;
}
// The price on a card: Sparkles, the star the counter uses, and Prime on the two Prime pieces.
const fmt = (n) => Number(n || 0).toLocaleString('en-US');
function priceTag(sp, prime = false) {
  const t = el('span', 'tag' + (prime ? ' prime' : ''));
  const img = el('img'); img.src = './star.png'; img.alt = '';
  t.append(img, (prime ? 'Prime ' : '') + fmt(sp));
  t.title = (prime ? 'For Prime members, ' : '') + fmt(sp) + ' Sparkles';
  return t;
}
function card(it) {
  const on = worn(it.id), lockd = shop.locked(it.id);
  const b = el('button', 'it' + (on ? (lockd ? ' is-try' : ' is-on') : '') + (lockd ? ' locked' : '') + (state.fresh.has('pick:' + it.id) ? ' bounce' : ''));
  b.dataset.id = it.id;
  const n = niche(it.id);
  if (state.busy.has(it.id)) n.classList.add('busy');
  if (on) n.append(html(el('span', 'pin' + (lockd ? ' try' : '') + (state.fresh.has('pick:' + it.id) ? ' kick' : '')), ICON.tick));
  else if (lockd) n.append(html(el('span', 'lk'), ICON.lock));
  if (it.moves) n.append(html(el('span', 'moves'), ICON.moves));
  const off = on ? null : takesOffLine(offFor(it.id).map((id) => cat.get(id)?.label || id));
  b.append(el('span', 'stand', n), el('span', 'meta', el('span', 'nm', it.label), lockd ? priceTag(shop.priceOf(it.id), shop.primeOnly(it.id)) : null));
  b.title = (lockd ? `${it.label}: try it on here, buy it to keep it` : it.label) + (off ? '. ' + off : '');
  b.addEventListener('click', () => pick(it.id, b));
  return b;
}
function head(title, fam, ...extra) {
  return el('div', 'sh ' + fam, el('h2', null, title), el('span', 'rule'), ...extra);
}

function rackLooks(rack) {
  saveLookSection(rack);
  // the ready-made looks: each replaces the whole outfit in one tap
  const sec = el('section', 'sec fam-tang');
  sec.append(head('Ready to wear', 'fam-tang'));
  const g = el('div', 'grid wide');
  for (const s of sets) g.append(setCard(s));
  sec.append(g);
  rack.append(sec);
}
function setCard(s) {
  const bare = s.wear.every((id) => cat.get(id).base);
  const mine = s.wear.filter((id) => !cat.get(id).base);
  const on = bare ? look.pieces.length === 0 : mine.every((id) => worn(id)) && look.pieces.length === mine.length;
  // a ready-made look costs the pieces of it the account does not own yet
  const missing = mine.filter((id) => shop.locked(id));
  const lockd = missing.length > 0;
  const b = el('button', 'it' + (on ? (lockd ? ' is-try' : ' is-on') : '') + (lockd ? ' locked' : '') + (state.fresh.has('pick:' + s.id) ? ' bounce' : ''));
  const n = niche(s.id);
  if (on) n.append(html(el('span', 'pin' + (lockd ? ' try' : '')), ICON.tick));
  else if (lockd) n.append(html(el('span', 'lk'), ICON.lock));
  const tag = lockd ? priceTag(missing.reduce((a, id) => a + shop.priceOf(id), 0), missing.some((id) => shop.primeOnly(id))) : null;
  b.append(el('span', 'stand', n), el('span', 'meta', el('span', 'nm', s.label), tag));
  b.addEventListener('click', () => {
    look.pieces = [];                 // a ready-made look replaces the whole outfit
    for (const id of s.wear) putOn(id);
    state.fresh.add('pick:' + s.id);
    afterChange(s.wear.every((id) => isUnder(cat.get(id).slot)) ? 'bare' : 'look', 'full', b);
  });
  return b;
}

function rackClothes(rack) {
  // Every piece once, under its slot (owner pick B); the chips on top jump to a slot. Round 3 (Mort): "Owned" narrows
  // the rack to what she can keep, the free pieces and the bought ones, once the shop has answered.
  if (state.filter === 'owned' && !shop.known) state.filter = 'all';
  const show = (it) => state.filter === 'all' || (state.filter === 'owned' ? shop.isOwned(it.id) : true);
  const all = items('piece').filter(show);
  const jump = el('div', 'filters jump');
  rack.append(jump);
  let any = false;
  for (const [id, label] of GROUPS) {
    const list = all.filter((i) => filterOf(i.slot) === id);
    if (!list.length) continue;
    any = true;
    const sec = el('section', 'sec');
    sec.dataset.group = id;
    sec.append(head(label, ''));
    const grid = el('div', 'grid');
    for (const it of list) grid.append(card(it));
    sec.append(grid);
    // a colour for each worn piece of the group that takes one (lane COLOUR); the plain underwear's two pieces share one
    for (const row of colourRows(list)) sec.append(...row);
    rack.append(sec);
    const c = el('button', 'mini', label);
    c.addEventListener('click', () => { pop(1, 1.3, 0.22); rack.scrollTo({ top: Math.max(0, sec.offsetTop - jump.offsetHeight - 6), behavior: calm() ? 'auto' : 'smooth' }); });
    jump.append(c);
  }
  for (const [id, label] of [...(shop.known ? [['owned', 'Owned']] : [])]) {
    const c = el('button', 'mini own', label);
    c.setAttribute('aria-pressed', String(state.filter === id));
    c.addEventListener('click', () => { state.filter = state.filter === id ? 'all' : id; pop(1, 1.3, 0.22); paintRack(0); });
    jump.append(c);
  }
  if (!any) rack.append(el('p', 'note', 'Nothing of that kind on the rails yet.'));
}

// Piece colours (lane COLOUR, avwear-1215): one row for each worn piece that takes a colour, the same row as the hair's
// (As made, the ready colours free, the wheel for Prime members). The two pieces of the plain underwear share a row.
// A colour is kept in look.tints under the piece's room id for the session; the record keeps the worn pieces' only.
function colourRows(list) {
  const on = list.filter((i) => i.tint && worn(i.id));
  const rows = [];
  const base = on.filter((i) => i.base), own = on.filter((i) => !i.base);
  const groups = [...(base.length ? [base] : []), ...own.map((i) => [i])];
  for (const g of groups) {
    const key = 'tint:' + g[0].id;
    const cur = look.tints[g[0].id] || null;
    const name = groups.length > 1 ? (g.length > 1 ? 'Underwear' : g[0].label) : 'Colour';
    const row = el('div', 'swrow' + (name === 'Colour' ? '' : ' named'), el('span', 'swlabel', name));
    const set = (hex, node) => { for (const t of g) { if (hex) look.tints[t.id] = hex; else delete look.tints[t.id]; } afterChange('piece', null, node, g[0].slot); };
    const mk = (hex, title) => {
      const b = el('button', 'sw'); b.title = title; b.style.background = hex || 'linear-gradient(135deg, #f2eee9 50%, #d9cde6 50%)';
      b.setAttribute('aria-pressed', String((cur || null) === (hex || null)));
      b.addEventListener('click', () => set(hex, b));
      return b;
    };
    row.append(mk(null, 'As made'), ...TINTS.map((t) => mk(t.hex, t.label)), wheel(key, cur, TINTS, (hex, node) => set(hex, node)));
    const pn = primeNote(key);
    rows.push(pn ? [row, pn] : [row]);
  }
  return rows;
}

// Any colour (owner 2026-12-10): the ready colours are free, the colour wheel beside them is for Prime members.
function wheel(row, cur, presets, onPick) {
  const custom = !!cur && !presets.some((p) => p.hex.toLowerCase() === String(cur).toLowerCase());
  if (shop.prime) {
    const lab = html(el('label', 'sw wheel'), ICON.wheel);
    lab.title = 'Any colour';
    lab.setAttribute('aria-pressed', String(custom));
    if (custom) lab.style.background = cur;
    const inp = el('input'); inp.type = 'color'; inp.value = custom ? cur : '#ff6fb1';
    inp.addEventListener('change', () => onPick(inp.value.toLowerCase(), lab));
    lab.append(inp);
    return lab;
  }
  const b = html(el('button', 'sw wheel locked'), ICON.wheel);
  b.append(html(el('span', 'lk'), ICON.lock));
  b.title = 'Any colour is for Prime members';
  b.addEventListener('click', () => { state.primeNote = row; nopeSoft(b); paintRack(0); });
  return b;
}
const primeNote = (row) => (state.primeNote === row && !shop.prime ? el('p', 'note', 'The colour wheel is for Prime members. Every colour in this row is free.') : null);

function rackHair(rack) {
  const sec0 = el('section', 'sec fam-gold');
  sec0.append(head('Colour', 'fam-gold'));
  const row = el('div', 'swrow');
  for (const p of HAIR_PRESETS) {
    const s = el('button', 'sw'); s.title = p.label; s.style.background = p.hex;
    s.setAttribute('aria-pressed', String(look.hairColor.toLowerCase() === p.hex.toLowerCase()));
    s.addEventListener('click', () => { look.hairColor = p.hex; afterChange('hair', null, s, 'hair'); });
    row.append(s);
  }
  row.append(wheel('hair', look.hairColor, HAIR_PRESETS, (hex, node) => { look.hairColor = hex; afterChange('hair', null, node, 'hair'); }));
  sec0.append(row);
  const pn = primeNote('hair'); if (pn) sec0.append(pn);
  rack.append(sec0);

  const sec = el('section', 'sec fam-pink');
  sec.append(head('Styles', 'fam-pink'));
  const g = el('div', 'grid');
  for (const h of items('hair')) g.append(card(h));
  sec.append(g);
  rack.append(sec);
}

function slider(label, neg, pos, bag, fam) {
  // two opposite shapes share one slider with zero in the middle; a shape with no opposite is a plain 0 to 1
  const bi = !!(neg && pos), one = bi ? null : pos || neg;
  const cur = () => (bi ? (bag[pos] || 0) - (bag[neg] || 0) : bag[one] || 0);
  const row = el('label', 'sl' + (bi ? ' bi' : '') + ' ' + fam, el('span', null, label));
  const inp = el('input'); inp.type = 'range'; inp.min = bi ? '-1' : '0'; inp.max = '1'; inp.step = '0.01';
  const paint = () => {
    const v = +inp.value, min = +inp.min, pc = ((v - min) / (1 - min)) * 100, zero = ((0 - min) / (1 - min)) * 100;
    if (bi) { inp.style.setProperty('--a', Math.min(pc, zero) + '%'); inp.style.setProperty('--b', Math.max(pc, zero) + '%'); }
    else inp.style.setProperty('--v', pc + '%');
  };
  inp.value = String(cur()); paint();
  inp.addEventListener('input', () => {
    const v = +inp.value;
    if (bi) { if (v > 0) bag[pos] = v; else delete bag[pos]; if (v < 0) bag[neg] = -v; else delete bag[neg]; }
    else if (v > 0) bag[one] = v; else delete bag[one];
    setMorphsNow(); paint(); paintDock();
  });
  inp.addEventListener('change', () => { pop(2, 1.4, 0.2); });
  inp.addEventListener('dblclick', () => { inp.value = '0'; inp.dispatchEvent(new Event('input')); });
  row.append(inp);
  return row;
}
function presetGrid(list, prefix, bag, onPick, wide = true) {
  const g = el('div', 'grid' + (wide ? ' wide' : ''));
  const cur = JSON.stringify(roundMap(look[bag]));
  for (const p of list) {
    const on = JSON.stringify(roundMap(p.m)) === cur;
    const b = el('button', 'it' + (on ? ' is-on' : '') + (state.fresh.has('pick:' + prefix + p.id) ? ' bounce' : ''));
    const n = niche(prefix + p.id);
    if (on) n.append(html(el('span', 'pin'), ICON.tick));
    b.append(el('span', 'stand', n), el('span', 'meta', el('span', 'nm', p.label)));
    b.addEventListener('click', () => { look[bag] = { ...p.m }; tweenMorphs(); state.fresh.add('pick:' + prefix + p.id); onPick(b); });
    g.append(b);
  }
  return g;
}
// Skin and makeup (owner 2026-12-10): ready colours free, the wheel beside them for Prime members.
function mkSection(rack, title, fam, key, presets, noneLabel, react, cam, slot) {
  const sec = el('section', 'sec ' + fam);
  sec.append(head(title, fam));
  const row = el('div', 'swrow');
  const cur = look.mk?.[key] || null;
  const set = (hex, node) => { look.mk = { ...(look.mk || {}) }; if (hex) look.mk[key] = hex; else delete look.mk[key]; afterChange(react, cam, node, slot); };
  const list = presets[0]?.hex === null ? presets : [{ id: 'none', label: noneLabel, hex: null }, ...presets];
  for (const p of list) {
    const s = el('button', 'sw'); s.title = p.label;
    s.style.background = p.hex || 'linear-gradient(135deg, #f2e2d6 50%, #d8bfae 50%)';
    s.setAttribute('aria-pressed', String((cur || null) === (p.hex || null)));
    s.addEventListener('click', () => set(p.hex, s));
    row.append(s);
  }
  row.append(wheel(key, cur, presets.filter((p) => p.hex), (hex, node) => set(hex, node)));
  sec.append(row);
  const pn = primeNote(key); if (pn) sec.append(pn);
  rack.append(sec);
}
function rackBody(rack) {
  mkSection(rack, 'Skin', 'fam-tang', 'skin', SKIN_PRESETS, 'As made', 'piece', 'full', 'dress');
  mkSection(rack, 'Nails', 'fam-pink', 'nails', NAIL_PRESETS, 'Bare', 'piece', null, 'hands');
  const sec = el('section', 'sec fam-mint');
  sec.append(head('Shape', 'fam-mint'));
  sec.append(presetGrid(BODY_PRESETS, 'body:', 'body', (b) => afterChange('piece', 'full', b, 'dress')));
  rack.append(sec);
  const more = el('details', 'more fam-mint');
  more.open = !!state.bodyOpen;
  more.addEventListener('toggle', () => { state.bodyOpen = more.open; });
  more.append(el('summary', null, 'Fine tune'));
  const box = el('div', 'sliders');
  for (const [label, neg, pos] of BODY_SLIDERS) {
    const n = neg && st.morphs.hasMorph(neg) ? neg : null, p = pos && st.morphs.hasMorph(pos) ? pos : null;
    if (n || p) box.append(slider(label, n, p, look.body, 'fam-mint'));
  }
  more.append(box);
  rack.append(more);
}
function rackFace(rack) {
  const sec0 = el('section', 'sec fam-sky');
  sec0.append(head('Eyes', 'fam-sky'));
  const row = el('div', 'swrow');
  const mk = (hex, title) => {
    const s = el('button', 'sw'); s.title = title; s.style.background = hex || 'linear-gradient(135deg, #8fb4cf 50%, #6f93ad 50%)';
    s.setAttribute('aria-pressed', String((look.eye || null) === hex));
    s.addEventListener('click', () => { look.eye = hex; afterChange('eyes', 'face', s, 'hair'); });
    return s;
  };
  row.append(mk(null, 'As made'), ...EYE_PRESETS.map((p) => mk(p.hex, p.label)));
  row.append(wheel('eyes', look.eye, EYE_PRESETS, (hex, node) => { look.eye = hex; afterChange('eyes', 'face', node, 'hair'); }));
  sec0.append(row);
  const pn = primeNote('eyes'); if (pn) sec0.append(pn);
  rack.append(sec0);

  mkSection(rack, 'Lips', 'fam-pink', 'lips', LIP_PRESETS, 'As made', 'eyes', 'face', 'hair');
  mkSection(rack, 'Blush', 'fam-tang', 'blush', BLUSH_PRESETS, 'None', 'eyes', 'face', 'hair');
  mkSection(rack, 'Eyeshadow', 'fam-lilac', 'shadow', SHADOW_PRESETS, 'None', 'eyes', 'face', 'hair');

  const moods = (() => { try { const l = st.life?.list(); return (l?.emotions || []).map((e) => { const id = typeof e === 'string' ? e : e.id ?? e.name; const t = String(id).replace(/([a-z])([A-Z])/g, '$1 $2').toLowerCase(); return { id, label: t.charAt(0).toUpperCase() + t.slice(1) }; }); } catch { return []; } })();
  if (moods.length) {
    const secM = el('section', 'sec fam-pink');
    secM.append(head('Resting mood', 'fam-pink'));
    const fl = el('div', 'filters');
    for (const m of moods) {
      const c = el('button', 'mini', m.label);
      c.setAttribute('aria-pressed', String(look.mood === m.id));
      c.addEventListener('click', () => { look.mood = m.id; try { st.life.setEmotion(m.id); } catch (e) { console.warn(e); } pop(0, 1.1, 0.35); paintRack(0); paintDock(); });
      fl.append(c);
    }
    secM.append(fl);
    rack.append(secM);
  }

  const sec = el('section', 'sec fam-gold');
  const diceB = html(el('button', 'mini'), ICON.dice + '<span>Surprise me</span>');
  diceB.querySelector('svg').style.cssText = 'width:16px;height:16px';
  diceB.addEventListener('click', () => {
    const f = {};
    for (const s of faceSliders()) { if (Math.random() < 0.45) { const v = Math.random() * 0.6; const n = Math.random() < 0.5 && s.neg ? s.neg : s.pos || s.neg; if (n && n !== 'Aging' && !/^Elf/.test(n)) f[n] = +v.toFixed(2); } }
    look.face = f; tweenMorphs(450); afterChange('eyes', 'face', diceB, 'hair');
  });
  sec.append(head('Face', 'fam-gold', diceB));
  sec.append(presetGrid(FACE_PRESETS, 'face:', 'face', (b) => afterChange('eyes', 'face', b, 'hair'), false));
  rack.append(sec);
  const more = el('details', 'more fam-gold');
  more.open = !!state.faceOpen;
  more.addEventListener('toggle', () => { state.faceOpen = more.open; });
  more.append(el('summary', null, 'Fine tune'));
  const all = faceSliders();
  const fl = el('div', 'filters');
  for (const gname of [...new Set(all.map((s) => s.group))]) {
    const c = el('button', 'mini', gname);
    c.setAttribute('aria-pressed', String(state.faceGroup === gname));
    c.addEventListener('click', () => { state.faceGroup = gname; state.faceOpen = true; paintRack(0); });
    fl.append(c);
  }
  const box = el('div', 'sliders');
  box.style.marginTop = '12px';
  for (const s of all.filter((x) => x.group === state.faceGroup)) box.append(slider(s.label, s.neg, s.pos, look.face, 'fam-gold'));
  more.append(fl, box);
  rack.append(more);
}

function paintRack(dir = 0) {
  const rack = $('rack');
  const keep = dir === 0 ? rack.scrollTop : 0;
  rack.replaceChildren();
  rack.classList.remove('swap');
  if (!st || !look) { rack.append(el('p', 'note', absent ? 'Nothing on the rails.' : 'Hanging things up.')); return; }
  if (dir !== 0) { rack.style.setProperty('--from', calm() ? '0px' : dir > 0 ? '34px' : '-34px'); void rack.offsetWidth; rack.classList.add('swap'); }
  if (state.tab === 'looks') rackLooks(rack);
  else if (state.tab === 'clothes') rackClothes(rack);
  else if (state.tab === 'hair') rackHair(rack);
  else if (state.tab === 'body') rackBody(rack);
  else if (state.tab === 'face') rackFace(rack);
  try { st?.life?.setFidgets?.(state.tab !== 'face'); } catch { /* fine */ }   // a close-up of her face: she keeps still
  rack.scrollTop = keep;
  state.fresh.clear();
}

// ----- after every change: the On her column (its list, the trying-on box, the saved outfits, Undo) and the save
function paintDock() { $('undo').disabled = !dirty(); noteKept(); paintOnHer(); paintBuy(); paintSlots(); saveSoon(); }

// ----- On her (avfix-1215, owner pick B): one row a piece she wears, by slot, with the slot under its name and a cross
// that takes that one piece off (the same as pressing its ticked card: the room's wear rules decide the rest). A piece
// only tried on is gold and says so. Her hairstyle and the underwear under it all close the list, with no cross.
let listed = null, focusCross = -1;
function paintOnHer() {
  const wl = $('wl');
  wl.replaceChildren();
  if (!st || !look) { $('count').textContent = ''; return; }
  const order = GROUPS.map((g) => g[0]);
  const rank = (id) => order.indexOf(filterOf(cat.get(id).slot));
  const pieces = look.pieces.filter((id) => cat.has(id) && !cat.get(id).base).sort((a, b) => rank(a) - rank(b));
  const was = listed, now = new Set();
  const row = (id, name, word, cls, cross) => {
    now.add(id);
    const r = el('div', 'wrow' + cls + (was && !was.has(id) ? ' fresh' : ''));
    const ph = el('span', 'ph');
    ph.dataset.thumb = id;
    if (thumbs.has(id)) { const img = el('img'); img.src = thumbs.get(id); img.alt = ''; ph.append(img); } else ph.append(el('span', 'wait'));
    r.append(ph, el('span', 't', el('b', null, name), el('i', null, word)));
    if (cross) {
      const x = html(el('button', 'x'), ICON.x);
      x.title = 'Take off: ' + name;
      x.setAttribute('aria-label', 'Take off: ' + name);
      x.addEventListener('click', () => { focusCross = [...wl.querySelectorAll('.x')].indexOf(x); pick(id, r); });
      r.append(x);
    } else r.append(el('span'));
    r.title = name;
    wl.append(r);
  };
  for (const id of pieces) {
    const it = cat.get(id), trying = shop.locked(id);
    row(id, it.label, trying ? 'Trying on' : GROUPS.find((g) => g[0] === filterOf(it.slot))[2], trying ? ' try' : '', true);
  }
  const hair = cat.get(look.hair);
  if (hair) row(hair.id, hair.label, shop.locked(hair.id) ? 'Trying on' : 'Hair', shop.locked(hair.id) ? ' try' : '', false);
  const base = items('piece').filter((i) => i.base && worn(i.id));
  if (base.length) row(base[0].id, base.map((i, k) => (k ? i.label.toLowerCase() : i.label)).join(' and '), 'Always on', ' base', false);
  listed = now;
  $('count').textContent = String(pieces.length + (hair ? 1 : 0));
  if (focusCross >= 0) {
    const xs = wl.querySelectorAll('.x');
    (xs[Math.min(focusCross, xs.length - 1)] || $('count')).focus?.();
    focusCross = -1;
  }
}

// ----- saved outfits (round 3, Mort): quick slots under the On her list (owner pick B; they sat in the header). An empty slot keeps what she wears now, a
// full one puts that outfit on her (pieces not owned yet come on as trying on, like any pick), its small x empties it.
// The host keeps the list (init slots, frame slots); the Mod Manager can name one per mod. Basic 3, Prime 6.
let slots = [];
function slotCount() { return shop.prime ? SLOTS_PRIME : SLOTS_BASIC; }
function paintSlots() {
  const row = $('slots');
  if (!row) return;
  row.replaceChildren();
  if (!st || !look) return;
  const now = JSON.stringify(toRecord(look));
  for (let i = 0; i < slotCount(); i++) {
    const rec = slots[i] || null;
    const on = !!rec && JSON.stringify(rec) === now;
    const b = el('button', 'slot' + (rec ? ' full' : ' empty') + (on ? ' on' : ''), rec ? String(i + 1) : null);
    b.title = rec ? `Outfit ${i + 1}: put it on` : `Outfit ${i + 1}: keep what she wears now`;
    b.setAttribute('aria-pressed', String(on));
    b.addEventListener('click', () => (rec ? wearSlot(i, b) : keepSlot(i, b)));
    const cell = el('span', 'slotcell', b);
    if (rec) {
      const x = el('button', 'slot-x', '×');
      x.title = `Empty outfit ${i + 1}`;
      x.addEventListener('click', () => { setSlot(i, null); pop(2, 0.9, 0.25); paintSlots(); });
      cell.append(x);
    }
    row.append(cell);
  }
}
function setSlot(i, rec) {
  slots = putSlot(slots, i, rec, SLOTS_PRIME);
  post({ type: 'slots', list: slots });
}
function keepSlot(i, node) {
  setSlot(i, toRecord(look));
  pop(0, 1.2, 0.35); burst(pointFor('dress'), 5); kick(node, 'kick');
  paintSlots();
}
function wearSlot(i, node) {
  const l = fromRecord(slots[i]);
  if (!l) return;
  look = l;
  setMorphsNow();
  restMood();
  afterChange('look', 'full', node);
}

// ----- the buy bar: what she is only trying on, and the button that keeps it (two presses: the price, then Buy)
let confirming = false, buying = false, buyNote = null;
function paintBuy() {
  const bar = $('buybar');
  const ids = st && look ? tried().filter((id) => shop.locked(id)) : [];
  if (!ids.length) { bar.hidden = true; confirming = false; buyNote = null; return; }
  bar.hidden = false;
  bar.replaceChildren();
  const name = (id) => cat.get(id)?.label || id;
  const can = ids.filter((id) => shop.canBuy(id));
  const total = can.reduce((a, id) => a + shop.priceOf(id), 0);
  const primeOnly = ids.filter((id) => shop.primeOnly(id) && !shop.prime);
  bar.append(confirming
    ? el('b', null, `Spend ${fmt(total)} Sparkles on ${can.map(name).join(', ')}?`)
    : el('b', 'l', el('span', 'dot'), `${ids.length} trying on`));
  bar.title = 'Trying on, not kept: ' + ids.map(name).join(', ');
  if (!shop.signedIn) bar.append(el('span', 'why', 'Sign in to buy her clothes and keep them.'));
  else if (can.length) {
    const row = el('div', 'row');
    const short = Number.isInteger(shop.sp) && shop.sp < total;
    if (confirming) {
      const yes = el('button', 'btn gold', buying ? 'Buying' : 'Buy');
      yes.disabled = buying;
      yes.addEventListener('click', buyTried);
      const no = el('button', 'btn line', 'Not now');
      no.disabled = buying;
      no.addEventListener('click', () => { confirming = false; pop(2, 0.9, 0.25); paintBuy(); });
      row.append(yes, no);
    } else {
      const keep = el('button', 'btn gold');
      const img = el('img'); img.src = './star.png'; img.alt = ''; img.className = 'star';
      keep.append('Buy for', img, fmt(total));
      keep.title = `Buy ${can.map(name).join(', ')}`;
      keep.style.display = 'inline-flex'; keep.style.alignItems = 'center'; keep.style.gap = '6px';
      keep.disabled = short;
      keep.addEventListener('click', () => { confirming = true; buyNote = null; pop(0, 1.2, 0.35); paintBuy(); });
      row.append(keep);
      const save = saveButton(can);
      if (save) row.append(save);
    }
    bar.append(row);
    if (short && !confirming) bar.append(el('span', 'why', `You have ${fmt(shop.sp)} Sparkles, and these cost ${fmt(total)}.`));
  }
  if (primeOnly.length) bar.append(el('span', 'why', `Only Prime members can buy the ${primeOnly.map(name).join(' and the ')}.`));
  // signed in, not Prime-only, and still not buyable: the shop has no row for it (her shop is not open yet)
  const off = shop.signedIn ? ids.filter((id) => !shop.canBuy(id) && !primeOnly.includes(id)) : [];
  if (off.length) bar.append(el('span', 'why', `The ${off.map(name).join(' and the ')} ${off.length === 1 ? "is" : "are"} not on sale yet and ${off.length === 1 ? "comes" : "come"} off her when the room closes.`));
  if (buyNote) bar.append(el('span', 'why', buyNote));
}
// Round 3 (SOD): "Save for this" puts the piece on the account's saving-for list, the Prize Counter's own one row, so
// the counter shows its progress; it replaces what was there. Only a piece the account could buy (on sale, Prime rule)
// and only where the host carries the list. Several pieces tried on at once (a rolled look, a ready-made look) get
// "Save for this look": the look is kept by the host as a bookmark and the counter's goal walks through its pieces,
// cheapest first, one at a time (the counter keeps one row).
let saving = false;
let saveLook = null;           // the bookmarked look record (host init saveForLook), or null
function saveButton(can) {
  if (!shop.savesFor || !can.length) return null;
  if (can.length > 1) {
    const b = el('button', 'btn line', saving ? 'Saving' : 'Save for this look');
    b.disabled = saving;
    b.title = 'The Prize Counter saves for one piece at a time, cheapest first, and moves to the next when you buy it.';
    b.addEventListener('click', () => bookmarkLook(can));
    return b;
  }
  const id = can[0], mine = shop.goalId() === id && !saveLook;
  const b = el('button', 'btn line', mine ? 'Saving for this' : saving ? 'Saving' : 'Save for this');
  b.disabled = mine || saving;
  b.title = mine ? 'The Prize Counter shows how close you are.' : shop.goalElsewhere || shop.goalId()
    ? 'Replaces what you are saving for now.' : 'The Prize Counter shows how close you are.';
  b.addEventListener('click', async () => {
    if (saving) return;
    saving = true; paintBuy();
    const r = await shop.saveFor(id);
    saving = false;
    buyNote = r.ok ? null : refusalText(r.reason);
    if (r.ok) { pop(1, 1.2, 0.35); keepSaveLook(null); } else kick($('buybar'), 'nope');   // one piece replaces a look
    paintBuy();
  });
  return b;
}
const cheapest = (ids) => cheapestOf(ids, shop.priceOf);
async function bookmarkLook(can) {
  if (saving) return;
  saving = true; paintBuy();
  const r = await shop.saveFor(cheapest(can));
  saving = false;
  buyNote = r.ok ? null : refusalText(r.reason);
  if (r.ok) { keepSaveLook(toRecord(look)); pop(1, 1.2, 0.35); burst(pointFor('dress'), 6); }
  else kick($('buybar'), 'nope');
  paintBuy(); if (state.tab === 'looks') paintRack(0);
}
function keepSaveLook(rec) {
  if (JSON.stringify(rec) === JSON.stringify(saveLook)) return;
  saveLook = rec;
  post({ type: 'save-for-look', look: rec });
}
// What of the bookmarked look the account does not own yet (room ids), and what of that it could buy now.
function lookMissing(rec = saveLook) {
  const l = rec && st ? fromRecord(rec) : null;
  if (!l) return { all: [], can: [] };
  const all = [...new Set([...l.pieces, l.hair])].filter((id) => id && shop.isSold(id) && !shop.isOwned(id));
  return { all, can: all.filter((id) => shop.canBuy(id)), look: l };
}
// The shop answered: a goal the account reached (bought, so the server cleared it) moves on to the look's next piece;
// a look owned whole is done. A goal the player moved to something else in the counter is left alone.
let advancing = false;
async function advanceSaveLook() {
  if (!saveLook || advancing || !st || !shop.known || !shop.savesFor) return;
  const m = lookMissing();
  const step = lookStep({ missing: m.all, can: m.can, goalMine: !!shop.goalId() && m.all.includes(shop.goalId()),
    goalElsewhere: shop.goalElsewhere || (!!shop.goalId() && !m.all.includes(shop.goalId())) }, shop.priceOf);
  if (step === 'done') { keepSaveLook(null); lookDone = true; paintRack(0); return; }
  if (step === 'wait') return;
  advancing = true;
  try { await shop.saveFor(step.save); } finally { advancing = false; }
}
let lookDone = false;
// The Looks tab: the bookmarked look on top, with how much is left, a try-on and a stop.
function saveLookSection(rack) {
  if (!saveLook && !lookDone) return;
  const sec = el('section', 'sec fam-gold');
  sec.append(head('Saving for', 'fam-gold'));
  if (!saveLook) { sec.append(el('p', 'note', 'You own every piece of the look you saved for.')); rack.append(sec); return; }
  const m = lookMissing();
  const left = m.all.reduce((a, id) => a + shop.priceOf(id), 0);
  const goal = shop.goalId();
  const name = (id) => cat.get(id)?.label || id;
  sec.append(el('p', 'note', `A look with ${m.all.length} ${m.all.length === 1 ? 'piece' : 'pieces'} left to buy, ${fmt(left)} Sparkles in all.`
    + (goal && m.all.includes(goal) ? ` The Prize Counter is saving for the ${name(goal)} now.`
      : shop.goalElsewhere ? ' The Prize Counter is saving for something else now.' : '')));
  const row = el('div', 'row');
  const tryOn = el('button', 'btn line', 'Try it on');
  tryOn.addEventListener('click', () => { if (!m.look) return; look = clone(m.look); setMorphsNow(); afterChange('look', 'full', tryOn); });
  const again = shop.goalElsewhere && m.can.length ? el('button', 'btn line', 'Save for it again') : null;
  again?.addEventListener('click', async () => { const r = await shop.saveFor(cheapest(m.can)); if (!r.ok) { buyNote = refusalText(r.reason); paintBuy(); } paintRack(0); });
  const stop = el('button', 'btn line', 'Stop saving');
  stop.addEventListener('click', async () => {
    if (goal && m.all.includes(goal)) await shop.saveFor(null);
    keepSaveLook(null); pop(2, 0.9, 0.25); paintRack(0);
  });
  row.append(tryOn, ...(again ? [again] : []), stop);
  sec.append(row);
  rack.append(sec);
}
async function buyTried() {
  if (buying) return;
  buying = true; paintBuy();
  const r = await shop.buyAll(tried().filter((id) => shop.canBuy(id)));
  buying = false; confirming = false;
  buyNote = r.ok ? null : refusalText(r.reason);
  if (r.ok) { pop(0, 1.1, 0.6); burst(pointFor('dress'), 12); react('look'); }
  else kick($('buybar'), 'nope');
  paintRack(0); paintDock();
}
function paintCam() {
  const row = $('camrow');
  if (!row.children.length) {
    const word = (b, w) => { b.append(el('span', null, w)); return b; };
    for (const [id, icon, title] of [['full', ICON.full, 'Whole'], ['portrait', ICON.half, 'Half'], ['face', ICON.face, 'Face'], ['feet', ICON.feet, 'Feet']]) {
      const b = html(el('button', 'lb'), icon); b.dataset.cam = id; b.title = title;
      b.addEventListener('click', () => { st.cam.go(id); pop(1, 1.3, 0.2); paintCam(); });
      row.append(word(b, title));
    }
    row.append(el('span', 'sep'));
    const t = html(el('button', 'lb'), ICON.turn); t.title = 'Turn her round';
    t.addEventListener('click', () => { st.turn(); pop(1, 0.9, 0.25); });
    row.append(word(t, 'Turn'));
    const ph = html(el('button', 'lb'), ICON.photo); ph.title = 'Take a photo of her';
    ph.addEventListener('click', () => takePhoto(ph));
    row.append(word(ph, 'Photo'));
    const col = $('actcol');
    for (const [icon, title, fn] of [[ICON.wave, 'Wave', () => act('greeting')], [ICON.giggle, 'Giggle', () => emote('giggle', true)], [ICON.cheer, 'Cheer', () => act('cheer')]]) {
      const b = html(el('button', 'lb'), icon); b.title = title;
      b.addEventListener('click', () => { fn(); pop(0, 1.15, 0.3); });
      col.append(word(b, title));
    }
  }
  for (const b of row.querySelectorAll('[data-cam]')) b.setAttribute('aria-pressed', String(!!st && st.cam.current() === b.dataset.cam));
}

// ----- a photo (round 3, Mort): what the camera shows now, her on a clear background, saved by the host as a PNG in
// the Pictures folder the season card uses, so it can be shared. Frame her first with the camera buttons or a drag.
let photoBusy = false, photoSeq = 0;
function sendPhoto(png) {
  const id = 'p' + (++photoSeq);
  for (const frame of photoFrames(png, { id })) post(frame);
}
function takePhoto(node) {
  if (!st || photoBusy) return;
  const png = st.photo();
  if (!png) { photoNote('The photo came out empty. Try again once she is on screen.'); return; }
  photoBusy = true;
  pop(1, 1.5, 0.3);
  if (!calm()) { const f = el('div', 'flash'); $('fx').append(f); setTimeout(() => f.remove(), 400); }
  kick(node, 'kick');
  sendPhoto(png);
  setTimeout(() => { photoBusy = false; }, 1500);
}
function photoSaved(m) {
  photoBusy = false;
  photoNote(m.ok ? `Photo saved in your Pictures folder, under ${m.folder || 'ConditioningControlPanel'}.` : 'The photo could not be saved.');
}
function photoNote(text) {
  const n = el('p', 'note photo-note', text);
  $('stage').append(n);
  setTimeout(() => n.remove(), 4200);
}

// ============================================================ what a click does
async function pick(id, node) {
  if (!st) return;
  const it = cat.get(id);
  if (it.kind === 'hair') {
    if (look.hair === id) { nopeSoft(node); return; }
    look.hair = id;
    if (it.hid && !st.addons.loaded().hair.includes(it.hid)) state.busy.add(id);
    state.fresh.add('pick:' + id);
    await afterChange('hair', null, node, 'hair');
    return;
  }
  if (it.base) { if (worn(id)) { nopeSoft(node); return; } look.pieces = look.pieces.filter((p) => !(CLASH[it.slot] || []).includes(cat.get(p).slot)); }
  else if (worn(id)) { takeOff(id); await afterChange(look.pieces.some((p) => !isUnder(cat.get(p).slot)) ? null : 'bare', null, node, it.slot, true); return; }
  else { putOn(id); if (it.src === 'wear' && !st.addons.loaded().wear.includes(it.wid)) state.busy.add(id); }
  state.fresh.add('pick:' + id);
  await afterChange('piece', null, node, it.slot);
}
function nopeSoft(node) { if (node) kick(node.querySelector('.niche') || node, 'kick'); }
// One place for everything that follows a change: dress her, the pop, the sparkle where the piece sits, her
// reaction, the cards and the dock.
async function afterChange(reaction, camTo, node, slot, off = false) {
  const p = applyAll();
  if (camTo && st.cam.current() !== camTo && state.tab !== 'hair' && state.tab !== 'face') { st.cam.go(camTo); paintCam(); }
  if (reaction !== null || off) pop(off ? 2 : Math.floor(Math.random() * 3), off ? 0.8 : 0.96 + Math.random() * 0.12, off ? 0.3 : 0.5);
  paintRack(0); paintDock();
  const before = look.pieces.length;
  await p;
  if (state.busy.size || look.pieces.length !== before) { state.busy.clear(); paintRack(0); paintDock(); }
  hairThumbsIfStale();
  if (reaction && !off) { if (slot || reaction === 'look' || reaction === 'bare') burst(pointFor(slot || 'dress')); react(reaction); }
}

function shuffle() {
  if (!st) return;
  const all = items('piece').filter((i) => !i.base);
  const by = (f) => all.filter((i) => f.includes(i.slot));
  const rnd = (a) => a[Math.floor(Math.random() * a.length)];
  look.pieces = [];
  const dresses = by(['dress', 'full']), tops = by(['top']), bottoms = by(['bottom']);
  if (dresses.length && (Math.random() < 0.5 || !tops.length)) putOn(rnd(dresses).id);
  else { if (tops.length) putOn(rnd(tops).id); if (bottoms.length) putOn(rnd(bottoms).id); }
  for (const s of ['legs', 'shoes', 'hands', 'belt', 'neck', 'utop', 'ubot']) { const l = by([s]); if (l.length && Math.random() < 0.6) putOn(rnd(l).id); }
  look.hair = rnd(items('hair')).id;
  look.hairColor = rnd(HAIR_PRESETS).hex;
  const d = $('dice'); d.querySelector('svg')?.animate([{ transform: 'rotate(0)' }, { transform: 'rotate(360deg)' }], { duration: calm() ? 1 : 420, easing: 'cubic-bezier(.3,1.45,.5,1)' });
  afterChange('look', 'full', d);
}

// ============================================================ saving what she wears: the look record
// The record (Core Avatar3dLookRecord, fixed): { v:1, look:'<look id>'|'w:<wear set id>'|'custom', parts:[part ids and
// 'w:<wear id>'], hair:'own'|'<hair id>', tints:{ hair, eyes, <tintable part id>: '#rrggbb' }, morphs:{ <shape>: 0..1 } }.
// mood:'<emotion id>' is added last when she rests in anything but the soft smile she starts with (Mort 2026-12-14:
// an outfit lost its resting mood). Ids her files do not know are dropped when a record is put on her.
let savedRec = null;           // a record init brought before her files had loaded
let lastSent = null, saveTimer = 0;
const MK_KEYS = ['skin', 'nails', 'lips', 'blush', 'shadow'];   // record tints keys for her skin and makeup
// A piece of look l on her: the plain underwear while nothing replaces it, any other piece while it is in the list.
const wornIn = (l, id) => { const it = cat.get(id); if (!it || it.kind !== 'piece') return false; return it.base ? !l.pieces.some((p) => { const s = cat.get(p)?.slot; return s === it.slot || s === 'uset'; }) : l.pieces.includes(id); };
function toRecord(l) {
  const parts = [...l.pieces];
  const sorted = JSON.stringify([...parts].sort());
  const set = sets.find((s) => JSON.stringify(s.wear.filter((id) => !cat.get(id).base).sort()) === sorted);
  const tints = {};
  if (l.hairColor) tints.hair = String(l.hairColor).toLowerCase();
  if (l.eye) tints.eyes = String(l.eye).toLowerCase();
  for (const [k, v] of Object.entries(l.tints || {})) if (v && wornIn(l, k)) tints[k] = String(v).toLowerCase();   // worn pieces only (lane COLOUR)
  for (const k of MK_KEYS) if (l.mk?.[k]) tints[k] = String(l.mk[k]).toLowerCase();
  const morphs = {};
  for (const [k, v] of Object.entries({ ...l.body, ...l.face })) if (v > 0.0005) morphs[k] = Math.min(1, +v.toFixed(3));
  const rec = { v: 1, look: set ? set.id.slice(2) : 'custom', parts, hair: (l.hair || 'h:own').slice(2), tints, morphs };
  if (l.mood && l.mood !== START_MOOD) rec.mood = l.mood;
  return rec;
}
function fromRecord(rec) {
  if (!rec || rec.v !== 1 || !st) return null;
  const l = defaultLook();
  l.pieces = (Array.isArray(rec.parts) ? rec.parts : []).filter((id) => cat.get(id)?.kind === 'piece' && !cat.get(id).base);
  l.pieces = keepWearable(l.pieces, cat, wearRule);   // a saved look holding two pieces that clash keeps the later one
  const h = 'h:' + (rec.hair || 'own');
  l.hair = cat.get(h)?.kind === 'hair' ? h : startHair(l.pieces);
  const t = rec.tints || {};
  const hex = (v) => (typeof v === 'string' && /^#[0-9a-f]{6}$/i.test(v) ? v.toLowerCase() : null);
  if (hex(t.hair)) l.hairColor = hex(t.hair);
  l.eye = hex(t.eyes);
  l.mk = {};
  for (const k of MK_KEYS) if (hex(t[k])) l.mk[k] = hex(t[k]);
  for (const [k, v] of Object.entries(t)) if (cat.get(k)?.kind === 'piece' && cat.get(k).tint && hex(v)) l.tints[k] = hex(v);
  const bodyNames = new Set(st.manifest.morphs?.body || []);
  for (const [k, v] of Object.entries(rec.morphs || {})) {
    if (!(k in zeroMorphs) || typeof v !== 'number' || !(v > 0)) continue;
    (bodyNames.has(k) ? l.body : l.face)[k] = Math.min(1, v);
  }
  if (typeof rec.mood === 'string' && knownMood(rec.mood)) l.mood = rec.mood;
  return l;
}
// The host's saved record: put it on her now (or at load, when her files are not in yet). The open starts from it,
// so the undo button goes back to what she had on when the room opened.
// Returns the putting on (a promise) when she changes, else nothing.
function wearSaved(rec) {
  if (!st || !look) { savedRec = rec; return null; }
  const l = rec ? fromRecord(rec) : null;
  let p = null;
  if (l && keyOf(l) !== keyOf(look)) {
    look = l;
    setMorphsNow();
    restMood();
    p = applyAll();
    p.then(hairThumbsIfStale, () => {});
  }
  start = clone(look);
  lastSent = JSON.stringify(toRecord(look));
  return p;
}
// The host's Refresh while the room is open (avfix-1215 fault 5): the account's copy of her look came back from the
// server. Her own look coming back (the server keeps it without her resting mood) changes nothing. A look saved on
// another PC is put on her where she stands: the tab, the camera and her mood stay, and what she is only trying on
// stays on over it until the player takes it off or leaves.
const sortObj = (o) => Object.fromEntries(Object.entries(o || {}).sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0)));
const keptKey = (l) => keyOf({ ...l, tints: sortObj(l.tints), mk: sortObj(l.mk), mood: null });
function refreshSaved(rec) {
  if (!st || !look) { savedRec = rec; return; }
  const l = rec ? fromRecord(rec) : defaultLook();
  if (!l || keptKey(l) === keptKey(kept(look))) return;
  if (!(rec && typeof rec.mood === 'string')) l.mood = look.mood;
  for (const id of tried()) {
    if (cat.get(id)?.kind === 'hair') l.hair = id;
    else l.pieces = putOnWorn(l.pieces, id, cat, wearRule);
  }
  look = l;
  setMorphsNow();
  restMood();
  applyAll().then(hairThumbsIfStale, () => {});
  lastSent = JSON.stringify(toRecord(kept(look)));
  paintRack(0); paintDock();
}
function sendLook() {
  clearTimeout(saveTimer); saveTimer = 0;
  if (!st || !look) return;
  const rec = toRecord(kept(look)), json = JSON.stringify(rec);   // only what the account may keep is saved
  if (json === lastSent) return;
  lastSent = json;
  post({ type: 'look', look: rec });
}
// Every change ends in paintDock; a slider drag settles before it is sent.
function saveSoon() { if (!st || !look) return; clearTimeout(saveTimer); saveTimer = setTimeout(sendLook, 350); }

// ============================================================ open and close (the host's sheet)
// Every open starts on Looks with the whole of her in view. Before she is ready the open shows the loading card.
function opened() {
  isOpen = true;
  frameProbe();
  clearTimeout(pauseTimer);
  state.tab = 'looks';
  if (st) st.cam.go(CAM.looks, true);
  paintTabs(); if (st) { paintRack(1); paintDock(); paintCam(); }
  if (revealed) syncRun(); else maybeReveal();
}
// One log line per open for the desk: when her first frames came after the init, the longest of the first twelve, the
// canvas size by then, and whether the room was warmed and set behind the scenes (lane zwarm).
function frameProbe() {
  const t0 = performance.now(), ts = [];
  const tick = (t) => {
    ts.push(t);
    if (ts.length < 12 && performance.now() - t0 < 4000) { requestAnimationFrame(tick); return; }
    let worst = 0; for (let i = 1; i < ts.length; i++) worst = Math.max(worst, ts[i] - ts[i - 1]);
    log('info', `dressing room open: first frame +${Math.round(ts[0] - t0)} ms, longest of the next ${ts.length - 1} ${Math.round(worst)} ms, canvas ${canvasEl.width}x${canvasEl.height}, ${stageSet ? 'set behind the scenes' : gpuWarmed ? 'drawn behind the scenes, not set' : 'not drawn behind the scenes'}, ${revealed ? 'revealed' : 'not revealed yet'}`);
  };
  requestAnimationFrame(tick);
}
// After a close: what she has on is kept (and sent, in case the last change had not gone yet); the next open starts
// from it.
function putBack() {
  isOpen = false;
  pauseSoon();
  if (!st || !look) return;
  sendLook();
  confirming = false;
  // what was only tried on comes off, so she is in what she keeps when the room opens again
  if (tried().length) {
    look = kept(look);
    applyAll().then(hairThumbsIfStale);
  }
  start = clone(look);
  paintDock();
}
// The reveal on Close (owner pick 2026-12-10, "a small transition and show what we equip once closed the wardrobe"):
// when she leaves in another look than she came in with, the room shows it once before the sheet slides up. The camera
// pulls back to her whole figure, she turns once round and stars burst on her as she faces front again; then the room
// closes and the tube answers with its own puff. Gentle visuals: the same pull-back and a slower turn, no stars. Motion
// Off (reduced motion): it closes at once. A second press of Close, or the host closing the room, ends it at once.
let lookRevealRun = 0;
const sameLook = (a, b) => !a || !b || JSON.stringify(toRecord(a)) === JSON.stringify(toRecord(b));
const frames = (n) => new Promise((r) => { const f = () => (n-- <= 0 ? r() : requestAnimationFrame(f)); f(); });
const wait = (ms) => new Promise((r) => setTimeout(r, ms));
function closeNow() { endReveal(); post({ type: 'close', reason: 'back' }); }
function endReveal() { lookRevealRun = 0; document.body.classList.remove('revealing'); }
async function revealThenClose() {
  const run = ++lookRevealRun;
  document.body.classList.add('revealing');
  log('info', 'dressing room: reveal on close');
  if (st.cam.current?.() !== 'full' || st.cam.moving?.()) {
    st.cam.go('full');
    for (let i = 0; i < 60 && st.cam.moving?.(); i++) await frames(1);   // at most a second for the pull-back
  }
  if (run !== lookRevealRun) return;
  const turnS = gentle ? 2.2 : 1.5;
  st.turn(Math.PI * 2, turnS);
  await wait(turnS * 1000);
  // she faces front again: on a slow frame rate the turn runs behind the clock, so wait for it (at most as long again)
  for (const until = performance.now() + turnS * 1000; st.turning?.() && performance.now() < until;) await frames(1);
  await wait(60);
  if (run !== lookRevealRun) return;
  if (!calm()) { burst(pointFor('dress'), 9); pop(0, 1.2, 0.35); pop(1, 1.5, 0.25, 120); }
  await wait(laughHold(emote('giggle', true)));
  if (run === lookRevealRun) closeNow();
}
// How long the reveal stays up after her giggle: until her laugh has been heard (the sound starts faceAt into the
// giggle), at most 2.4 s; with the sound off, as before.
function laughHold(g) {
  const base = gentle ? 750 : 560;
  if (!g || !g.sound) return base;
  const s = st.life.sounds?.().giggle?.find((x) => x.file === g.sound);
  return s ? Math.min(2400, Math.max(base, Math.round(((g.faceAt || 0) + s.end) * 1000) + 120)) : base;
}
$('close').addEventListener('click', () => {
  if (lookRevealRun) { closeNow(); return; }
  pop(2, 0.7, 0.25); sendLook();
  if (reduced || !st || absent || sameLook(look, start)) { closeNow(); return; }
  revealThenClose().catch((e) => { log('warn', 'dressing room: reveal: ' + (e?.message || e)); closeNow(); });
});
$('sound').addEventListener('click', () => { soundOn = !soundOn; keepSound(); paintSound(); if (soundOn) pop(0, 1, 0.5); });
$('undo').innerHTML = ICON.undo + '<span>Undo</span>'; $('dice').innerHTML = ICON.dice + '<span>Surprise</span>'; $('saveic').innerHTML = ICON.save;
$('undo').addEventListener('click', () => { if (!st) return; look = clone(start); tweenMorphs(); try { st.life?.setEmotion(look.mood); } catch { /* fine */ } afterChange(null, null, null); pop(2, 0.8, 0.3); });
$('dice').addEventListener('click', shuffle);

// ============================================================ start
paintSound(); paintTabs(); $('rack').append(el('p', 'note', 'Hanging things up.'));
$('undo').disabled = true;
post({ type: 'ready', protocol: 1 });

(async () => {
  try {
    st = await bootStage($('canvas'), { onProgress: (k) => cardStep(null, 0.04 + k * 0.44), onStep: (name) => cardStep(name), audioVolume: roomGain });
  } catch (e) {
    // Without her files (a build that does not carry them) the room stays quiet: it says so and loads nothing more.
    absent = true;
    $('load').classList.add('quiet');
    paintRack(0);
    $('load-t').textContent = e?.notInstalled ? 'Her files are not installed.' : 'She did not load.';
    $('load-s').textContent = '';
    log(e?.notInstalled ? 'info' : 'warn', 'dressing room: ' + (e?.message || e));
    document.body.dataset.ready = e?.notInstalled ? 'absent' : 'failed';
    return;
  }
  await shop.ready;
  buildCatalogue();
  for (const n of [...(st.manifest.morphs?.body || []), ...(st.manifest.morphs?.face || [])]) if (st.morphs.hasMorph(n)) zeroMorphs[n] = 0;
  // she opens in the saved look when the host has one (init may come before her files are in)
  look = fromRecord(savedRec) || defaultLook();
  start = clone(look);
  lastSent = JSON.stringify(toRecord(look));
  savedRec = null;
  setMorphsNow();
  try { st.life?.setEmotion(look.mood); } catch { /* fine */ }
  cardStep('look');
  await applyAll();
  await st.upload();   // anything of her look not on the GPU yet goes up now, not inside her first frame (lane zwarm)
  await st.settle({ fidgets: state.tab !== 'face' });   // her stance, set once behind the cover (avfix-1215 fault 3)
  mark('look');
  st.hooks.add((dt) => {
    if (tween) {
      tween.t = Math.min(1, tween.t + (dt * 1000) / tween.ms);
      const e = 1 - (1 - tween.t) ** 3;
      for (const n of Object.keys(tween.to)) st.morphs.setMorph(n, tween.from[n] + (tween.to[n] - tween.from[n]) * e);
      if (tween.t >= 1) tween = null;
    }
    // the pool of light under her belongs to the whole-body view: it fades as the camera comes close
    $('pool').style.opacity = String(Math.max(0, Math.min(1, (st.zoomK() - 0.62) / 0.3)));
  });
  cardStep('pictures');
  await builtinThumbs();
  mark('pictures');
  paintTabs(); paintRack(1); paintDock(); paintCam();
  st.controls.addEventListener('start', () => { document.querySelector('.hint')?.remove(); });
  st.controls.addEventListener('end', paintCam);
  queueWarm();
  // Behind the card, the Looks tab's pictures too, so the first thing on screen is whole; someone waiting on the card
  // waits for them at most LOOKS_CAP_MS (the rest then arrive in quiet moments).
  if (REVEAL !== 'core') {
    const t0 = performance.now(), n0 = Math.max(1, REVEAL === 'all' ? jobs.length : jobsFor('looks'));
    const left = () => (REVEAL === 'all' ? jobs.length : jobsFor('looks'));
    await preloadFor(REVEAL === 'all' ? jobs : jobs.filter((j) => j.tab === 'looks'));
    mark('files');
    await warm({ only: REVEAL === 'all' ? null : 'looks', until: () => { cardStep(null, 0.8 + 0.18 * (1 - left() / n0)); return REVEAL !== 'all' && isOpen && performance.now() - t0 > LOOKS_CAP_MS; } });
    mark('looks');
  }
  paintRack(0);
  coreDone = true;
  document.body.dataset.stage = 'core';
  maybeReveal();
  while (revealing) await pause(120);   // her first frames on screen go first: the files of the rest load after (lane zwarm)
  await preloadFor(jobs);
  await pump();
  while (jobs.length) await pump();   // a job that came back while the run ended
  mark('warm');
  document.body.dataset.warm = '1';
  log('info', 'dressing room warm (ms since the page started): ' + timeline.slice(-3).map(([n, ms]) => `${n} ${ms}`).join(', '));
})();
