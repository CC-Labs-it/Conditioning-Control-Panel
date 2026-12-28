/* ============================================================================
 * dome/house/doorPics.js - the four door pictures: GIFs that play and stills,
 * picked from what the player's pictures choice lets through (lane GIFDOORS,
 * owner go 2026-12-11, "do doors gif and stills from gifs on the cards").
 *
 * The owner's headset on "my media" showed the same spiral on both doors: the
 * doors took stills only, and his own library holds one still and several
 * GIFs. Now the Watch door, the Play door, the Drift card and the session card
 * each wear a picture of the pool's GIFs and stills (media.items, which holds
 * only what the pictures choice lets through: Scrolller, my media or both),
 * the two pictures of a screen never the same item while another exists, all
 * four different when four exist (pickDoorItems).
 *
 * A GIF plays through feed/media.js loadGif (320 px CanvasTexture) on the
 * door's own picture quad (doors.js setPicture): a new frame marks that
 * texture alone for upload, never the door's art nor the screen's canvas. Only
 * the shown screen's GIFs advance, on a clock run at the room's speed (the
 * pause cards and the Y menu freeze and ease them as the rest of the room).
 * The GIF sources are disposed when the doors hide (the house leaves for Drift
 * or a session) and loaded again when they come back; a pick that changes
 * disposes what it replaces. Stills (media.loadStill) stay while their pick
 * stands. Memory is counted by media's stats.mem as for the dome.
 *
 *   const dp = createDoorPictures({ media, doors, onChange })
 *   dp.deal()            pick again from media.items (start, a pictures change)
 *   dp.frame(dt, speed)  once a frame: hide/show, the shown screen's GIFs
 *   dp.remote            whether a shown picture is a Scrolller one (the credit)
 *   dp.stats(), dp.dispose()
 * ==========================================================================*/

export const DOORPICS = Object.freeze({ kinds: Object.freeze(['still', 'gif']), stillMax: 1024, gifFps: 20, tries: 3 });

/** Four items for the four pictures from `items` (GIFs and stills only): a screen's two pictures differ whenever two
 *  items exist, all four differ when four exist. [] when there is no picture. Pure but for rand. */
export function pickDoorItems(items, rand = Math.random) {
  const cands = (Array.isArray(items) ? items : []).filter((it) => it && DOORPICS.kinds.includes(it.kind));
  const seen = new Set(), list = [];
  for (const it of cands) if (!seen.has(it.id)) { seen.add(it.id); list.push(it); }
  if (!list.length) return [];
  for (let i = list.length - 1; i > 0; i--) { const j = Math.floor(rand() * (i + 1)); const t = list[i]; list[i] = list[j]; list[j] = t; }
  const out = [];
  for (let i = 0; i < 4; i++) out.push(list[i % list.length]);
  return out;
}

export function createDoorPictures({ media, doors, onChange = null, rand = Math.random } = {}) {
  const slots = [0, 1, 2, 3].map((i) => ({ i, item: null, src: null, gen: 0, clock: 0, tries: 0 }));
  const st = { deals: 0, loads: 0, gifs: 0, stills: 0, failed: 0, disposed: 0, hides: 0, ticks: 0, frames: 0 };
  let active = false, disposed = false;
  const changed = () => { if (typeof onChange === 'function') { try { onChange(); } catch (e) { /* the doors keep going */ } } };

  function drop(s) {
    s.gen++;
    if (s.src) {
      doors.setPicture(s.i, null);
      try { s.src.dispose(); } catch (e) { /* ignore */ }
      s.src = null;
      st.disposed++;
    }
  }

  async function load(s) {
    const it = s.item;
    if (!it || disposed) return;
    const gen = ++s.gen;
    st.loads++;
    let src = null;
    try {
      src = it.kind === 'gif' ? await media.loadGif(it, DOORPICS.gifFps)
        : media.loadPicture ? await media.loadPicture(it, DOORPICS.stillMax, DOORPICS.gifFps) : await media.loadStill(it, DOORPICS.stillMax);
    } catch (e) {
      if (gen !== s.gen || disposed) return;
      st.failed++;
      // another picture the four do not wear yet, a few times at most
      if (++s.tries <= DOORPICS.tries) {
        const used = new Set(slots.map((x) => x.item && x.item.id));
        const others = (media.items || []).filter((x) => x && DOORPICS.kinds.includes(x.kind) && !used.has(x.id));
        if (others.length) { s.item = others[Math.floor(rand() * others.length)]; load(s); }
      }
      return;
    }
    // a pick that changed, doors that hid (a GIF), or a page that went while it loaded: not shown
    if (gen !== s.gen || disposed || (it.kind === 'gif' && !active)) { try { src.dispose(); } catch (e) { /* ignore */ } return; }
    s.src = src;
    s.clock = 0;
    s.tries = 0;
    if (it.kind === 'gif') st.gifs++; else st.stills++;
    doors.setPicture(s.i, src);
    changed();
  }

  function deal() {
    if (disposed) return false;
    const pick = pickDoorItems(media && media.items, rand);
    if (!pick.length) return false;
    st.deals++;
    for (const s of slots) {
      const it = pick[s.i];
      if (s.item && it && s.item.id === it.id) continue;   // the same picture stays (loaded, loading or a GIF asleep)
      drop(s);
      s.item = it;
      s.tries = 0;
      if (it.kind !== 'gif' || active) load(s);
    }
    changed();
    return true;
  }

  function frame(dt, speed = 1) {
    if (disposed) return;
    const on = doors.screen != null;
    if (on !== active) {
      active = on;
      if (!on) { st.hides++; for (const s of slots) if (s.item && s.item.kind === 'gif') drop(s); changed(); }
      else for (const s of slots) if (s.item && s.item.kind === 'gif' && !s.src) load(s);
    }
    if (!on || !(speed > 0)) return;
    const shown = doors.screen;
    const step = Math.max(0, Math.min(0.1, Number(dt) || 0)) * speed * 1000;
    for (const s of slots) {
      const src = s.src;
      if (!src || !src.animated || typeof src.tick !== 'function' || doors.screenOf(s.i) !== shown) continue;
      s.clock += step;
      st.ticks++;
      if (src.tick(s.clock)) { src.tex.needsUpdate = true; st.frames++; }
    }
  }

  return {
    deal, frame,
    /** Whether a picture on the doors or the watch screen is a Scrolller one (the house holds the credit for it). */
    get remote() { return slots.some((s) => s.src && s.item && s.item.remote); },
    /** The four items' ids (tests and probes only: counts and kinds go to the logs, never an id). */
    ids: () => slots.map((s) => (s.item ? s.item.id : null)),
    stats: () => ({ ...st, kinds: slots.map((s) => (s.item ? s.item.kind : null)), loaded: slots.map((s) => !!s.src), active,
      distinctShown: new Set(slots.filter((s) => s.item).map((s) => s.item.id)).size }),
    dispose() { if (disposed) return; for (const s of slots) drop(s); disposed = true; },
  };
}
