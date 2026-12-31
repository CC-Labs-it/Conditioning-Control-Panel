/* ============================================================================
 * dome/feed/uploads.js - new pictures reach the GPU a few at a time (wave 6,
 * lane FRAMES).
 *
 * Until wave 6 a picture became a texture the first time a tile drew it: three
 * uploaded it inside render(), mipmaps and all, in whatever frame the deal's
 * timer happened to land, and a page turn or a niche switch could land several
 * in one frame. On the headset a frame that runs late is repeated by the
 * compositor, which shows as doubling on everything that moves; the director
 * read 71 frames a second while pictures loaded against 85 without.
 *
 * The queue: ready(tex, fn) runs fn at once when the texture is already in the
 * GPU, else queues it and runs fn in the frame that uploads it (before that
 * frame's render, so the tile that shows it costs no upload there). warm(tex)
 * queues an upload with nothing waiting on it (the next page's pictures, loaded
 * ahead). frame() is called once a frame, before render: it uploads the waiting
 * ones first, then the warm ones, at most UPLOAD.maxPerFrame and about
 * UPLOAD.texelsPerFrame texels a frame (the first one always goes, whatever its
 * size, so nothing waits for ever). A texture disposed while queued is dropped
 * without an upload (an upload after dispose would leak a GPU texture), and any
 * fn still waiting on it runs as before. Pure but for the injected upload: node
 * tests drive it with fakes.
 * ==========================================================================*/

/** A frame's budget: a 768 px still with its mipmaps is about 0.52 M texels, a 512 px poster 0.26 M. */
export const UPLOAD = Object.freeze({ maxPerFrame: 3, texelsPerFrame: 600000 });

/** Texels a texture's upload writes (its image's size, a third more with mipmaps), 0 when unknown. Pure. */
export function texelsOf(tex) {
  const im = tex && tex.image;
  if (!im) return 0;
  const w = im.videoWidth || im.naturalWidth || im.width || 0, h = im.videoHeight || im.naturalHeight || im.height || 0;
  const d = im.depth > 1 ? im.depth : 1;
  const n = (Number(w) || 0) * (Number(h) || 0) * d;
  return Math.round(tex.generateMipmaps ? n * 4 / 3 : n);
}

/**
 * createUploadQueue({ upload, isUploaded, budget? }) -> { ready(tex, fn), warm(tex), frame(), isUploaded(tex), stats(), flush() }
 *   upload(tex) puts the texture's current version in the GPU (renderer.initTexture); isUploaded(tex) says it is there.
 */
export function createUploadQueue({ upload, isUploaded, budget = UPLOAD }) {
  const urgent = [], later = [];
  const byTex = new Map();         // tex -> entry
  const st = { queued: 0, uploaded: 0, warmed: 0, ranAtOnce: 0, dropped: 0, frames: 0, busyFrames: 0, peakQueue: 0,
    peakWaitFrames: 0, worstFrameN: 0, worstFrameTexels: 0 };
  let frameNo = 0;

  function call(fns) { for (const f of fns) { try { f(); } catch (e) { /* the caller's problem */ } } }
  function settle(e) {
    byTex.delete(e.tex);
    if (e.off) { try { e.tex.removeEventListener('dispose', e.off); } catch (err) { /* ignore */ } e.off = null; }
  }
  function enqueue(tex) {
    let e = byTex.get(tex);
    if (e) return e;
    e = { tex, fns: [], dead: false, texels: texelsOf(tex), since: frameNo, off: null, urgent: false };
    e.off = () => { e.dead = true; };
    try { if (typeof tex.addEventListener === 'function') tex.addEventListener('dispose', e.off); else e.off = null; } catch (err) { e.off = null; }
    byTex.set(tex, e);
    st.queued++;
    return e;
  }
  const uploaded = (tex) => { try { return !!isUploaded(tex); } catch (e) { return false; } };

  return {
    /** fn runs once tex is in the GPU: now when it already is (returns true), else in the frame that uploads it. */
    ready(tex, fn) {
      if (!tex || uploaded(tex)) { st.ranAtOnce++; if (fn) call([fn]); return true; }
      const e = enqueue(tex);
      if (fn) e.fns.push(fn);
      if (!e.urgent) {
        e.urgent = true;
        const k = later.indexOf(e);
        if (k >= 0) later.splice(k, 1);
        urgent.push(e);
      }
      const n = urgent.length + later.length;
      if (n > st.peakQueue) st.peakQueue = n;
      return false;
    },
    /** Upload tex in a frame with room to spare, nothing waiting on it. */
    warm(tex) {
      if (!tex || uploaded(tex) || byTex.has(tex)) return;
      later.push(enqueue(tex));
      const n = urgent.length + later.length;
      if (n > st.peakQueue) st.peakQueue = n;
    },
    /** Once a frame, before render: the waiting first, then the warm, inside the budget (the first always goes). */
    frame() {
      frameNo++;
      st.frames++;
      let n = 0, texels = 0;
      for (const list of [urgent, later]) {
        while (list.length) {
          const e = list[0];
          if (e.dead) { list.shift(); settle(e); st.dropped++; call(e.fns); continue; }
          if (n > 0 && (n >= budget.maxPerFrame || texels + e.texels > budget.texelsPerFrame)) break;
          list.shift();
          settle(e);
          if (!uploaded(e.tex)) {
            try { upload(e.tex); } catch (err) { /* drawn later, uploaded by render() as before */ }
            n++; texels += e.texels;
            if (e.urgent) st.uploaded++; else st.warmed++;
          }
          const waited = frameNo - e.since;
          if (waited > st.peakWaitFrames) st.peakWaitFrames = waited;
          call(e.fns);
        }
        if (n >= budget.maxPerFrame || urgent.length) break;   // a warm one never goes ahead of a waiting one
      }
      if (n) {
        st.busyFrames++;
        if (n > st.worstFrameN) st.worstFrameN = n;
        if (texels > st.worstFrameTexels) st.worstFrameTexels = texels;
      }
      return n;
    },
    /** Is this texture's current version in the GPU. */
    isUploaded: uploaded,
    /** Numbers only. */
    stats() { return { ...st, waiting: urgent.length, warm: later.length }; },
    /** Teardown: every waiting fn runs, nothing is uploaded. */
    flush() {
      for (const list of [urgent, later]) { for (const e of list.splice(0)) { settle(e); call(e.fns); } }
    },
  };
}
