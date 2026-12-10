/* ============================================================================
 * dome/feed/clipDeck.js - the real clips the watched tile plays (lane A,
 * wave 3). Used by dealer.js.
 *
 * At load every video item's head is read in the background, two at a time
 * (media.readHead: a Range read of its first bytes, parsed in memory by
 * clips.js for its length and a sound track; nothing is stored), and what a
 * poster capture or a live element learns later is noted on top. clips.js
 * decides what a real clip is and which one comes next.
 *
 * The deck keeps ONE clip ready for the next glance: a muted element loaded
 * and held at its start through a decoder slot (media.wakeVideo held), so the
 * tile the eyes settle on can take it and be moving almost at once. The dealer
 * claims it when a tile that is not already a real clip turns warm, starts it,
 * and melts it into the tile once the focus lands; a claim the eyes leave
 * before that goes back to being the ready clip. The ready clip gives way to
 * the watched and warm tiles' own decoders, and the deck makes a new one when
 * a slot is free again.
 * ==========================================================================*/

import { CLIP, clipClass, nextClip, poolCounts } from './clips.js';

/** Wave 4: the head reads' pacing (see pump). At most 40 a minute past the first 24. */
export const SCOUT = Object.freeze({ first: 24, gapS: 1.5, ahead: 24 });

export function createClipDeck({ media, now = () => performance.now() / 1000, rng = Math.random }) {
  const infos = new Map();   // item id -> { id, item, loop, durationSec, hasAudio, scouted, shownAt }
  const queue = [];
  let scouting = 0, disposed = false;
  let ready = null;          // { handle, item, fallback }
  const counts = { readyMade: 0, readyRetired: 0, picks: 0, fallbackPicks: 0, noClip: 0 };

  // the clip tenant's posts first (they are the likelier clips), then the rest
  function addItems(list) {
    const fresh = [];
    for (const it of list) {
      if (!it || it.kind !== 'video' || infos.has(it.id)) continue;
      const inf = { id: it.id, item: it, loop: !!it.loop, durationSec: 0, hasAudio: null, scouted: false, shownAt: null };
      infos.set(it.id, inf);
      fresh.push(inf);
    }
    for (const inf of fresh) if (!inf.loop) queue.push(inf);
    for (const inf of fresh) if (inf.loop) queue.push(inf);
    return fresh.length;
  }
  addItems(media.items);

  // Wave 4: the dome pool brings hundreds of videos, and every head read is a request to the CDN, so past the
  // first SCOUT.first the reads are paced (one every SCOUT.gapS at most) and stop while SCOUT.ahead real clips
  // that were never shown are known; deck.frame() picks the pacing up again.
  let started = 0, lastAt = -1e9;
  function unshownClips() {
    let k = 0;
    for (const inf of infos.values()) if (inf.shownAt == null && clipClass(inf) === 'clip' && ++k >= SCOUT.ahead) break;
    return k;
  }
  function pump() {
    while (!disposed && scouting < CLIP.scoutConcurrency && queue.length) {
      if (started >= SCOUT.first && (now() - lastAt < SCOUT.gapS || scouting > 0 || unshownClips() >= SCOUT.ahead)) break;
      const inf = queue.shift();
      scouting++; started++; lastAt = now();
      media.readHead(inf.item).then((h) => {
        if (h.read) {
          if (h.durationSec > 0) inf.durationSec = h.durationSec;
          if (h.hasAudio === true || h.hasAudio === false) inf.hasAudio = h.hasAudio;
        }
        inf.scouted = true;
      }, () => { inf.scouted = true; }).finally(() => { scouting--; pump(); });
    }
  }
  if (media.readHead) pump();

  const infoOf = (item) => (item ? infos.get(item.id) || null : null);

  return {
    infoOf,
    /** Wave 4: new video items from the dome pool's top-up join the deck and have their heads read. */
    add(list) { const k = addItems(list || []); if (k && media.readHead) pump(); return k; },
    /** Wave 5, a niche switch: the clips `keep(item)` no longer wants leave the deck (and the ready clip, if it is
     *  one of them, gives its slot up), so the next watched tile melts in a clip of the new niches. */
    shed(keep) {
      let gone = 0;
      for (const [id, inf] of infos) if (!keep(inf.item)) { infos.delete(id); gone++; }
      for (let k = queue.length - 1; k >= 0; k--) if (!infos.has(queue[k].id)) queue.splice(k, 1);
      if (ready && !keep(ready.item)) this.retireReady();
      return gone;
    },
    /** What a poster or a live element learnt about an item: { durationSec?, hasAudio? }. The file's own head wins
     *  on sound (a muted element may decode none), the element's length fills in an unread one. */
    note(item, { durationSec = 0, hasAudio = null } = {}) {
      const inf = infoOf(item);
      if (!inf) return;
      if (durationSec > 0 && !(inf.durationSec > 0)) inf.durationSec = durationSec;
      if (hasAudio === true && inf.hasAudio !== true) inf.hasAudio = true;
      else if (hasAudio === false && inf.hasAudio == null) inf.hasAudio = false;
    },
    /** Is this video item a real clip, by what is known now. */
    isClip(item) { const inf = infoOf(item); return !!inf && clipClass(inf) === 'clip'; },
    /** The next clip for a watched tile, never one in `exclude` (ids on the dome or held). { item, info, fallback } | null */
    pick(exclude) {
      if (ready) exclude.add(ready.item.id);
      const got = nextClip(infos.values(), { exclude, now: now(), rng });
      if (!got) { counts.noClip++; return null; }
      counts.picks++;
      if (got.fallback) counts.fallbackPicks++;
      const inf = infos.get(got.id);
      return { item: inf.item, info: inf, fallback: got.fallback };
    },
    shown(item) { const inf = infoOf(item); if (inf) inf.shownAt = now(); },
    get ready() { return ready; },
    /** Make the ready clip if there is none and a decoder slot is free. Returns true when one exists. */
    makeReady(exclude) {
      if (ready) return true;
      if (!media.gate.canReserve()) return false;
      const p = this.pick(exclude);
      if (!p) return false;
      const handle = media.wakeVideo(p.item, 0, 0, { held: true });
      if (!handle) return false;
      media.hold(p.item);
      ready = { handle, item: p.item, info: p.info, fallback: p.fallback };
      counts.readyMade++;
      return true;
    },
    /** Hand the ready clip over (the caller now owns its handle and its credit hold). */
    take() { const r = ready; ready = null; return r; },
    /** Take a claimed clip back as the ready one (its handle wound back), or retire it when one is ready already. */
    giveBack(r) {
      if (!r) return;
      if (ready || disposed) { r.handle.retire(); media.drop(r.item); counts.readyRetired++; return; }
      r.handle.hold();
      ready = r;
    },
    /** The ready clip gives its slot up. */
    retireReady() {
      if (!ready) return;
      ready.handle.retire(); media.drop(ready.item);
      ready = null; counts.readyRetired++;
    },
    /** Once a frame: the ready clip's gate tick (it uploads nothing while held). */
    frame() {
      if (ready) ready.handle.tick(1 / 30);
      if (queue.length && !scouting && media.readHead && now() - lastAt >= SCOUT.gapS) pump();
    },
    stats() {
      return { pool: poolCounts(infos.values()), scouting: scouting + queue.length, ready: !!ready, readyIsClip: ready ? !ready.fallback : null, ...counts };
    },
    dispose() { disposed = true; queue.length = 0; this.retireReady(); },
  };
}
