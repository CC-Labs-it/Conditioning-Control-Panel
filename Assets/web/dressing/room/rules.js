// The dressing room's pure rules, kept out of room.js so node can test them without a page (tests/rules.test.mjs):
// which slot a piece fills, what putting a piece on takes off, and the app's master volume law for the room's sounds.
// room.js is the only caller; nothing here touches the DOM, her model or the host.

// The slot a piece fills, from the slot its file names.
export const SLOT = { top: 'top', bottom: 'bottom', dress: 'dress', full: 'full', legwear: 'legs', legs: 'legs', feet: 'shoes', shoes: 'shoes',
  hands: 'hands', belt: 'belt', neck: 'neck', ears: 'ears', head: 'head', under_top: 'utop', underwear_top: 'utop', under_bottom: 'ubot', underwear_bottom: 'ubot', underwear: 'uset' };
// What a piece in a slot replaces, and what a piece of underwear put on takes off because it would hide it. A slot not
// listed here replaces only its own kind: one hat, head band or pair of ears on her head at a time (slot head, 2026-12-15).
export const CLASH = { top: ['top', 'dress', 'full'], bottom: ['bottom', 'dress', 'full'], dress: ['dress', 'top', 'bottom', 'full'], full: ['full', 'dress', 'top', 'bottom'],
  utop: ['utop', 'uset'], ubot: ['ubot', 'uset'], uset: ['uset', 'utop', 'ubot'] };
export const UNCOVER = { utop: ['top', 'dress', 'full'], ubot: ['bottom', 'dress', 'full'], uset: ['top', 'bottom', 'dress', 'full'] };
export const isUnder = (s) => s === 'utop' || s === 'ubot' || s === 'uset';

/** The pieces she wears after `id` is put on: the same slot out, what the piece covers or replaces out, and a piece of
 * underwear put on takes off what would hide it. `cat` maps an id to { slot, base, clears }. A base piece is never listed. */
export function putOnPieces(pieces, id, cat) {
  const it = cat.get(id);
  if (!it) return [...pieces];
  const clash = [...(CLASH[it.slot] || [it.slot]), ...(it.clears || []), ...(!it.base ? UNCOVER[it.slot] || [] : [])];
  const out = pieces.filter((p) => { const q = cat.get(p); return q && !clash.includes(q.slot) && !(q.clears || []).includes(it.slot); });
  if (!it.base) out.push(id);
  return out;
}

// ----- the wear index's own rules, as the viewer's add-ons apply them (viewer/addons/addons.js setWear and clashes):
// one piece per slot (slot plus sub), and one per layer and shared zone or per `excludes` pair; a later piece replaces
// an earlier one. The add-ons take a piece off after the pick; the room says so on the card before it.
const slotKey = (e) => (e?.slot ? e.slot + (e.sub ? ':' + e.sub : '') : null);
function clashes(a, b) {
  if (!a || !b || a.id === b.id) return false;
  if ((a.excludes || []).includes(b.id) || (b.excludes || []).includes(a.id)) return true;
  return !!a.layer && a.layer === b.layer && (a.zones || []).some((z) => (b.zones || []).includes(z));
}
/** The wear ids that stay on, in order, when `ids` are put on in that order. `rule(id)` is the wear index entry. */
export function wearKept(ids, rule) {
  const bySlot = new Map();
  for (const id of ids) { const k = slotKey(rule(id)) || 'piece:' + id; bySlot.delete(k); bySlot.set(k, id); }
  const kept = [];
  for (const id of bySlot.values()) {
    const e = rule(id);
    for (let i = kept.length - 1; i >= 0; i--) if (clashes(rule(kept[i]), e)) kept.splice(i, 1);
    kept.push(id);
  }
  return kept;
}

// Pairs the app keeps apart on top of her wear index, as extra `excludes` (one side is enough, the check runs both
// ways). Owner pick 2026-12-13, preview bug 28: the harness collar's back plate stands off her back over the leather
// catsuit (a flat black panel behind the shoulder), so the two are not worn together.
export const APP_EXCLUDES = { harness_collar: ['leather_catsuit'] };
/** A wear index entry with the app's own pairs added to its `excludes` (any other entry comes back as it was). */
export function withAppExcludes(entry) {
  const extra = entry ? APP_EXCLUDES[entry.id] : null;
  return extra ? { ...entry, excludes: [...new Set([...(entry.excludes || []), ...extra])] } : entry;
}

// The id a piece goes by in the wear index's rules: a wear piece's own id, or a built-in piece's manifest id (the
// index's `builtIn` rules and every `excludes` name them that way). Base underwear is never ruled on here.
const ruleId = (q) => (q?.src === 'wear' ? q.wid : q && q.src === 'builtin' && !q.base ? q.id : null);
// A wear piece always takes part; a built-in piece only when `rule` knows it (the room's rule reads the index's builtIn).
const ruled = (q, rule) => (q?.src === 'wear' ? q.wid : ruleId(q) && rule(ruleId(q)) ? ruleId(q) : null);

/** `pieces` (room ids, in the order she wears them) with what the wear rules part removed: of two pieces that clash
 * the later one stays. Built-in pieces count too when `rule` knows them (avfix-1215: a bought jumper whose sleeves
 * cross the built-in gloves took the gloves out of sight while the room still called them worn, and her hands went
 * with them; the leather catsuit over the built-in boots was hidden whole). Other pieces pass as they are. */
export function keepWearable(pieces, cat, rule) {
  const ids = pieces.map((p) => ruled(cat.get(p), rule)).filter(Boolean);
  const kept = new Set(wearKept(ids, rule));
  return pieces.filter((p) => { const id = ruled(cat.get(p), rule); return !id || kept.has(id); });
}

/** The pieces of a ready-made look that are worn together (avfix-1215 fault 6: the Catsuit look holds the leather
 * catsuit and the harness collar, which are never worn together, and "the later stays" took the suit off its own look,
 * leaving the collar, the boots and her underwear). Of two of the look's own pieces that clash, the one that covers more
 * of her stays (more zones); a tie keeps the later one, as a pick does. Order kept. */
export function setWearable(pieces, cat, rule) {
  const entry = (p) => { const id = ruled(cat.get(p), rule); return id ? rule(id) || { id } : null; };
  const zones = (p) => (entry(p)?.zones || []).length;
  const out = [];
  for (const p of pieces) {
    const e = entry(p);
    let keep = true;
    for (let i = out.length - 1; i >= 0; i--) {
      if (!clashes(entry(out[i]), e)) continue;
      if (zones(out[i]) > zones(p)) { keep = false; break; }
      out.splice(i, 1);
    }
    if (keep) out.push(p);
  }
  return out;
}

/** The pieces she wears after `id` is put on: the room's slot rules first (putOnPieces), then the wear index's. */
export function putOnWorn(pieces, id, cat, rule) {
  return keepWearable(putOnPieces(pieces, id, cat), cat, rule);
}

// Only an explicit removal changes the fallback. Trying on a different item must leave it intact.
export function removeWorn(look, previous, remove) {
  look.pieces = look.pieces.filter((id) => !remove(id));
  if (previous) previous.pieces = previous.pieces.filter((id) => !remove(id));
}

// A partial purchase leaves some pieces on trial. Restore the last outfit under the pieces she can now keep,
// so a successful purchase wins over an older item in the same slot or one the wear index excludes.
export function keptPieces(pieces, previous, mayKeep, cat, rule) {
  const current = pieces.filter(mayKeep);
  if (!previous || current.length === pieces.length) return current;
  let kept = previous.filter(mayKeep);
  for (const id of current) if (!kept.includes(id)) kept = putOnWorn(kept, id, cat, rule);
  return kept;
}

/** What putting `id` on takes off of `pieces` (room ids, in the order she wears them): the room's slot rules first,
 * then the wear index's. Empty when `id` is worn already, unknown or a base piece. `cat` maps a room id to
 * { slot, base, clears, src, wid }; `rule(wid)` is the wear index entry of a wear piece. */
export function takesOff(pieces, id, cat, rule) {
  const it = cat.get(id);
  if (!it || it.base || pieces.includes(id)) return [];
  const after = putOnWorn(pieces, id, cat, rule);
  return pieces.filter((p) => !after.includes(p) && !cat.get(p)?.base);
}

/** The app's master volume (0..1, sent in init and in volume frames) as a gain on the room's sounds, by the app's own
 * one-shot law (Core CoreAudio.SoundGain): 0 is silent, anything above it follows a 1.5 curve with a 5 percent floor.
 * Anything that is not a number counts as full volume (an older host that does not send it). */
export function masterGain(master) {
  if (typeof master !== 'number' || Number.isNaN(master)) return 1;
  const level = Math.min(1, Math.max(0, master));
  return level <= 0 ? 0 : Math.max(0.05, level ** 1.5);
}

/** The line a card shows under its name before the pick, or null: "Takes off: Jeans and belt, Tank top". */
export function takesOffLine(labels) {
  return labels.length ? 'Takes off: ' + labels.join(', ') : null;
}

/** The piece a look's saving starts with or moves on to: the cheapest the account could buy now (ties keep the look's
 * order), so the first goal is reached soonest. null when there is none. */
export function cheapestOf(ids, priceOf) {
  let best = null;
  for (const id of ids) if (best === null || priceOf(id) < priceOf(best)) best = id;
  return best;
}

/** What a bookmarked look's saving does when the shop answers. missing: its pieces not owned yet; can: those the account
 * could buy now; goalMine: the counter's goal is one of the look's pieces; goalElsewhere: the goal is another row.
 * 'done' = every piece owned, drop the bookmark; 'wait' = leave the goal as it is; else { save: id }. */
export function lookStep({ missing, can, goalMine, goalElsewhere }, priceOf) {
  if (!missing.length) return 'done';
  if (goalMine || goalElsewhere || !can.length) return 'wait';
  return { save: cheapestOf(can, priceOf) };
}

/** Saved outfits (round 3, Mort): how many quick slots a Basic and a Prime account get. */
export const SLOTS_BASIC = 3, SLOTS_PRIME = 6;

/** The slot list with slot i set to rec (null empties it), as long as it needs to be and never past max; a trailing
 * run of empty slots is dropped, so the host keeps the shortest list. */
export function putSlot(list, i, rec, max = SLOTS_PRIME) {
  if (!Number.isInteger(i) || i < 0 || i >= max) return [...(list || [])].slice(0, max);
  const out = [...(list || [])].slice(0, max);
  while (out.length <= i) out.push(null);
  out[i] = rec || null;
  while (out.length && out[out.length - 1] == null) out.pop();
  return out;
}

/** Whether the 3D render loop should run right now: open, revealed or actively revealing, not paused by a video, and visible. */
export function shouldRunLoop({ open, revealed, revealing = false, hostPaused, hidden }) {
  return Boolean(open && (revealed || revealing) && !hostPaused && !hidden);
}

/** Whether off-screen thumbnail snapshots may draw on the GPU: never while paused for a video or hidden. */
export function canTakeThumbnails({ hostPaused, hidden, width, height }) {
  return Boolean(!hostPaused && !hidden && width >= 8 && height >= 8);
}

/** Max data URL slice per IPC frame so JSON lines stay well below the 64 KB Electron shell pipe cap. */
export const PHOTO_CHUNK_CHARS = 32 * 1024;

/** Build outbound photo frame(s): one `photo` frame for small payloads, or bounded `photo-chunk` frames for large PNGs. */
export function photoFrames(png, { id = 'p1', chunkSize = PHOTO_CHUNK_CHARS } = {}) {
  if (typeof png !== 'string' || !png.length) return [];
  const cap = Number.isInteger(chunkSize) && chunkSize > 0 ? chunkSize : PHOTO_CHUNK_CHARS;
  if (png.length <= cap) return [{ type: 'photo', png }];
  const tag = String(id || 'p1').slice(0, 64);
  const total = Math.ceil(png.length / cap);
  const out = [];
  for (let index = 0; index < total; index++) {
    out.push({ type: 'photo-chunk', id: tag, index, total, data: png.slice(index * cap, (index + 1) * cap) });
  }
  return out;
}
