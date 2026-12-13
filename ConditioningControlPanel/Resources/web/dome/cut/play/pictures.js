/* ============================================================================
 * dome/cut/play/pictures.js - the real Scrolller stills the cards wear.
 *
 * The pictures come from the page's own media pool (`media`, the dome's feed:
 * media.pick({ kind: 'still' }) hands out same-origin, texture-safe urls and
 * holds the page's one "via Scrolller" mark for each picture until
 * media.release(id), so the mark is up while a card shows one). Each is
 * decoded off the main thread to the card's shape (cover crop, 3:4 portrait,
 * 384 x 512) and written into ONE array texture, a layer a picture, at most one
 * layer a frame, the way the dome's flash batch does (dome/air/flashbatch.js).
 * A few pictures are kept ready ahead, so a pop never waits for the network.
 * Its mean colour is read from a tiny copy (the cut's puff of fog and the
 * sparks wear it).
 *
 * Layer states: free -> loading -> staged (decoded, waiting for its frame) ->
 * ready -> lent (a card wears it) -> free (on giveBack, which releases the
 * credit hold). Never a placeholder: no picture ready means no card.
 *
 * Round 2 (lane SOLID): the layers lent since the last frame() are listed in
 * `justLent` (the bubble look shows a new bubble's own pictures small inside
 * it), and isLent(layer) says whether a layer is still out; the pictures put
 * themselves in solidLink.js for that. Nothing else changed.
 *
 * Round 4 (lane TARGETS): a shot card shatters, and its pieces still wear its
 * picture for most of a second after the play lane is done with the card. A
 * layer given back while the deck says its pieces still fly (cards.js holds)
 * is HELD: not lent again and its "via Scrolller" hold kept, until the pieces
 * are gone, then freed as before. A layer lent anew is told to the deck
 * (cards.js relent), so the new card that wears it is drawn.
 *
 * Lane GIFDOORS (owner go 2026-12-11, "stills from gifs on the cards"): a card
 * may wear a GIF of the pool as well as a still: the GIF's first frame, decoded
 * once into its layer exactly as a still is (the same cover crop, no upload
 * after that, nothing plays), and its shatter pieces keep that frame. And no
 * picture rides two cards in the air while another is to be had: a load takes
 * a picture no layer holds and none shown since the last round through the
 * pool (pickFresh), and lend() gives a card a layer whose picture no other card
 * in the air wears when one is ready. With fewer than two pictures it is as
 * before.
 * ==========================================================================*/

import { linkOf } from './solidLink.js';
import { dominantOf } from './cardJuice.js';

/**
 * Round 3 (lane CARDS): a card at the edge is 0.42 m tall at 0.5 to 0.85 m, 28 to 46 degrees of the view, which on
 * a Quest 3 (about 20 to 25 pixels a degree in the middle) is 600 to 1100 pixels. The layers grew from 384 x 512 to
 * 576 x 768 (1.77 MB a layer, 24.8 MB for the 14, plus a third for the mip chain on the GPU, and the same 24.8 MB
 * held on the CPU side for the layer uploads), and they now carry mipmaps, so a card half size four metres out
 * (about 3 degrees, 70 pixels) is filtered rather than shimmering.
 * Round 10 (lane BIRTH): 18 layers (31.9 MB, the same again on the CPU side). A hard plan at the contract's most
 * (eight in the air, a flash bubble every fourth bubble) held all 14 at once with the ghost shooting, and one with a
 * flash bubble every other bubble ran out (7 cards not dealt for want of a picture); with 18 the second peaks at 17
 * and loses none (tests/birth-play.test.mjs).
 * Pass 27 (lane FLIGHT): 22 layers (38.9 MB, plus a third on the GPU for the mips: about 9.4 MB of video memory more
 * than 18). Every target flies about 40 % longer, so more are in the air at once; with 18, the dealt levels ran out
 * of a picture a few times a level in auto mode (shot cards hold theirs while they fly).
 */
export const PICS = Object.freeze({ layers: 22, w: 576, h: 768, keepReady: 6, inFlight: 3, kinds: Object.freeze(['still', 'gif']) });

function canvasOf(w, h) {
  if (typeof OffscreenCanvas !== 'undefined') return new OffscreenCanvas(w, h);
  const c = document.createElement('canvas'); c.width = w; c.height = h; return c;
}

export function createPictures({ THREE, media, renderer = null }) {
  const N = PICS.layers, W = PICS.w, H = PICS.h, LAYER = W * H * 4;
  const data = new Uint8Array(LAYER * N);
  const tex = new THREE.DataArrayTexture(data, W, H, N);
  tex.format = THREE.RGBAFormat;
  tex.type = THREE.UnsignedByteType;
  tex.minFilter = THREE.LinearMipmapLinearFilter;
  tex.magFilter = THREE.LinearFilter;
  tex.generateMipmaps = true;
  if ('colorSpace' in tex && THREE.SRGBColorSpace) tex.colorSpace = THREE.SRGBColorSpace;
  tex.needsUpdate = true;
  const scratch = canvasOf(W, H);
  const ctx = scratch.getContext('2d', { willReadFrequently: true });
  const tiny = canvasOf(4, 4);
  const tctx = tiny.getContext('2d', { willReadFrequently: true });

  const slots = [];
  for (let i = 0; i < N; i++) slots.push({ i, state: 'free', id: null, kind: null, lentAt: -1, bmp: null, colour: [1, 0.6, 0.8], vivid: [1, 0.75, 0.88] });
  const st = { picked: 0, loaded: 0, failed: 0, uploads: 0, lent: 0, given: 0, held: 0, empty: 0, gifFrames: 0, fresh: 0, rounds: 0, inUse: 0, repeats: 0, lentTwice: 0, twiceWhileOthers: 0, kept: 0 };
  const seen = new Set();   // lane GIFDOORS: the pictures loaded since the last round through the pool
  let lends = 0;            // a count of lends: each layer remembers when it was last lent
  const justLent = [];   // the layers lent since the last frame(), in order (reused, never reallocated)
  let disposed = false, rest = 0;   // frames to wait after a failed load (a pool with no stills is not asked every frame)

  const count = (s) => slots.reduce((n, x) => n + (x.state === s ? 1 : 0), 0);

  // lane GIFDOORS: the ids a layer holds (loading, waiting, ready, on a card or its pieces), and those on cards in the air
  const idsOf = (pred) => { const out = new Set(); for (const x of slots) if (x.id != null && pred(x)) out.add(x.id); return out; };
  const inAir = (x) => x.state === 'lent' || x.state === 'held';
  /** A picture for a layer: one no layer holds and not shown this round; then one no layer holds (a new round);
   *  then one no card in the air wears; then any (fewer pictures than layers want, or a pool of one). Loads overlap,
   *  so each answer is checked against what the layers hold when it lands, and asked again if another took it. */
  async function pickFresh(slot) {
    const kind = PICS.kinds;
    const busy = () => idsOf((x) => x !== slot && x.state !== 'free');
    const air = () => idsOf((x) => x !== slot && inAir(x));
    const ask = async (avoidOf, ok) => {
      for (let k = 0; k < 3; k++) {
        const l = await media.pick({ kind, count: 1, avoid: avoidOf() });
        const got = (l && l[0]) || null;
        if (!got) return null;
        if (ok(got.id)) { seen.add(got.id); slot.id = got.id; return got; }   // claimed at once: an overlapping load sees it
        try { media.release(got.id); } catch (e) { /* ignore */ }   // taken meanwhile (or a picker that ignores avoid)
      }
      return null;
    };
    let got = await ask(() => new Set([...busy(), ...seen]), (id) => !busy().has(id) && !seen.has(id));
    if (!got && seen.size) {
      seen.clear(); st.rounds++;
      got = await ask(busy, (id) => !busy().has(id));
    }
    if (got) st.fresh++;
    else {
      got = await ask(air, (id) => !air().has(id));
      if (got) st.inUse++;
      else {
        const l = await media.pick({ kind, count: 1 });
        got = (l && l[0]) || null;
        if (got) { st.repeats++; seen.add(got.id); slot.id = got.id; }
      }
    }
    return got;
  }

  async function loadOne(slot) {
    slot.state = 'loading';
    let got = null;
    try {
      got = await pickFresh(slot);
      if (!got || !got.url) throw new Error('no picture');
      slot.id = got.id;
      slot.kind = got.kind || 'still';
      st.picked++;
      const res = await fetch(got.url, { credentials: 'same-origin' });
      if (!res.ok) throw new Error('still ' + res.status);
      const blob = await res.blob();
      // a GIF's first frame: createImageBitmap decodes one frame of an animated image, once, as for a still
      const full = await createImageBitmap(blob);
      // cover crop to the card's 3:4, a little above the middle (faces sit high in most pictures)
      const want = W / H, have = full.width / Math.max(1, full.height);
      let sx = 0, sy = 0, sw = full.width, sh = full.height;
      if (have > want) { sw = Math.round(full.height * want); sx = Math.round((full.width - sw) / 2); }
      else { sh = Math.round(full.width / want); sy = Math.round((full.height - sh) * 0.35); }
      let bmp = null;
      try { bmp = await createImageBitmap(full, sx, sy, Math.max(2, sw), Math.max(2, sh), { resizeWidth: W, resizeHeight: H, resizeQuality: 'high' }); }
      catch (e) { bmp = null; }
      if (!bmp) { slot.crop = [sx, sy, sw, sh]; bmp = full; } else { slot.crop = null; try { full.close(); } catch (e) { /* ignore */ } }
      if (disposed) { try { bmp.close(); } catch (e) { /* ignore */ } media.release(got.id); return; }
      slot.bmp = bmp; slot.id = got.id; slot.state = 'staged'; slot.lentAt = -1;
      st.loaded++;
      if (slot.kind === 'gif') st.gifFrames++;
    } catch (e) {
      st.failed++;
      rest = 45;
      if (got && got.id != null) { try { media.release(got.id); } catch (err) { /* ignore */ } }
      slot.state = 'free'; slot.id = null; slot.kind = null; slot.bmp = null;
    }
  }

  /** Once a frame: keep pictures coming, and write at most one staged picture into its layer. */
  function frame() {
    justLent.length = 0;
    if (disposed) return;
    // a held layer (its shot card's pieces were still flying when it was given back) is freed once they are gone
    const cards = link.cards;
    for (const s of slots) {
      if (s.state !== 'held') continue;
      if (cards && typeof cards.holds === 'function' && cards.holds(s.i)) continue;
      freeSlot(s);
    }
    // top up: enough ready or on the way, a few loads at a time
    if (rest > 0) rest--;
    else if (media && typeof media.pick === 'function' && media.items && media.items.length) {
      const ahead = count('ready') + count('staged') + count('loading');
      const loading = count('loading');
      if (ahead < PICS.keepReady && loading < PICS.inFlight) {
        const free = slots.find((s) => s.state === 'free');
        if (free) loadOne(free);   // marks itself loading at once
      }
    }
    const s = slots.find((x) => x.state === 'staged');
    if (!s) return;
    try {
      ctx.clearRect(0, 0, W, H);
      if (s.crop) ctx.drawImage(s.bmp, s.crop[0], s.crop[1], s.crop[2], s.crop[3], 0, 0, W, H);
      else ctx.drawImage(s.bmp, 0, 0, W, H);
      const px = ctx.getImageData(0, 0, W, H).data;
      data.set(px.length === LAYER ? px : px.subarray(0, LAYER), s.i * LAYER);
      if (typeof tex.addLayerUpdate === 'function') tex.addLayerUpdate(s.i);
      tex.needsUpdate = true;
      st.uploads++;
      // the picture's mean colour, from a 4 x 4 copy (sRGB 0..1)
      tctx.clearRect(0, 0, 4, 4);
      tctx.drawImage(scratch, 0, 0, 4, 4);
      const t = tctx.getImageData(0, 0, 4, 4).data;
      let r = 0, g = 0, b = 0;
      for (let k = 0; k < 64; k += 4) { r += t[k]; g += t[k + 1]; b += t[k + 2]; }
      s.colour = [r / 16 / 255, g / 16 / 255, b / 16 / 255];
      s.vivid = dominantOf(t);   // its most vivid colour, lifted for light (the slice's sparks and ring wear it)
      s.state = 'ready';
    } catch (e) {
      st.failed++;
      try { media.release(s.id); } catch (err) { /* ignore */ }
      s.state = 'free'; s.id = null; s.kind = null;
    }
    try { s.bmp.close(); } catch (e) { /* ignore */ }
    s.bmp = null;
  }

  /** A ready picture for a card: { layer, colour } (the layer is lent until giveBack), or null when none is ready. */
  function lend() {
    // lane GIFDOORS: a picture no card in the air wears first; one that does only when no other is ready
    // (the one lent longest ago, a fresh one before all: with a small library the cards go round its pictures)
    let s = null, twice = null;
    for (const x of slots) {
      if (x.state !== 'ready') continue;
      if (!slots.some((y) => y !== x && inAir(y) && y.id === x.id)) { if (!s || x.lentAt < s.lentAt) s = x; }
      else if (!twice || x.lentAt < twice.lentAt) twice = x;
    }
    if (!s && twice) {
      s = twice; st.lentTwice++;
      // probes: a repeat while the pool held a picture no card in the air wore (it was not decoded and ready in time)
      const l = media && media.items, airIds = idsOf(inAir);
      if (l && l.some((it) => PICS.kinds.includes(it.kind) && !airIds.has(it.id))) st.twiceWhileOthers++;
    }
    if (!s) { st.empty++; return null; }
    s.state = 'lent'; st.lent++; s.lentAt = ++lends;
    justLent.push(s.i);
    const cards = link.cards;
    if (cards && typeof cards.relent === 'function') { try { cards.relent(s.i); } catch (e) { /* ignore */ } }
    return { layer: s.i, colour: s.colour };
  }
  // lane GIFDOORS: a small library (no more pictures than layers) keeps every picture it holds once in a layer
  const smallPool = () => { const l = media && media.items; if (!l) return false; let n = 0; for (const it of l) if (PICS.kinds.includes(it.kind) && ++n > N) return false; return n > 0; };
  function freeSlot(s) {
    // lane GIFDOORS: with a small library (smallPool) a picture back from the air stays ready in its layer (its pixels are still
    // there, its credit hold kept) unless another layer holds it: a picture the pool has nothing to replace with is
    // not let go only to be loaded again, and the cards go round all of them (lend: the one lent longest ago)
    if (s.id != null && !slots.some((y) => y !== s && y.state !== 'free' && y.id === s.id) && smallPool()) { s.state = 'ready'; st.kept++; return; }
    try { if (s.id != null) media.release(s.id); } catch (e) { /* ignore */ }
    s.state = 'free'; s.id = null; s.kind = null;
  }
  /** The card is gone: its layer is free again and its credit hold is let go (held first while its pieces fly). */
  function giveBack(layer) {
    const s = slots[layer];
    if (!s || s.state !== 'lent') return;
    st.given++;
    const cards = link.cards;
    if (cards && typeof cards.holds === 'function' && cards.holds(layer)) { s.state = 'held'; st.held++; return; }
    freeSlot(s);
  }

  function warm() { try { if (renderer && renderer.initTexture) renderer.initTexture(tex); } catch (e) { /* uploaded on first use */ } }

  const isLent = (layer) => !!(slots[layer] && slots[layer].state === 'lent');
  /** The picture's own vivid colour (0..1), for the light of its slice; a soft pink when the layer is unknown. */
  const colourOf = (layer) => (slots[layer] ? slots[layer].vivid : null);
  const out = {
    texture: tex, frame, lend, giveBack, warm, isLent, colourOf, justLent,
    get ready() { return count('ready'); },
    stats: () => ({ ...st, ready: count('ready'), staged: count('staged'), loading: count('loading'), lentNow: count('lent'), heldNow: count('held'), free: count('free'),
      gifNow: slots.filter((x) => x.kind === 'gif' && x.state !== 'free').length, airDistinct: idsOf(inAir).size, airNow: slots.filter(inAir).length }),
    dispose() {
      disposed = true;
      for (const s of slots) {
        if (s.bmp) { try { s.bmp.close(); } catch (e) { /* ignore */ } s.bmp = null; }
        if (s.id != null && s.state !== 'loading') { try { media.release(s.id); } catch (e) { /* ignore */ } }
        s.state = 'free'; s.id = null;
      }
      tex.dispose();
      if (link.pictures === out) link.pictures = null;
    },
  };
  const link = linkOf(THREE);
  link.pictures = out;
  return out;
}
