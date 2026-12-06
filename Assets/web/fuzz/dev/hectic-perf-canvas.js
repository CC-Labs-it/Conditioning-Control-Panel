// dev/hectic-perf-canvas.js - a page probe for dev/hectic-perf.mjs (PROBE=dev/hectic-perf-canvas.js). DEV ONLY.
// Counts the 2D paints that LAND on every canvas, per second of the run, and splits them into the canvases the phone's
// live budget rests (data-seat-rest, ui/live-budget.js) and the rest. A frozen context's drawing calls are own no-ops or
// gates that never reach the prototype, so a call seen here is one that drew. A "paint" is a frame of the page's own
// rAF in which at least one drawing call landed on that canvas. If another probe already set window.__probeRead, its
// answer comes first (cat two probes into one file to run both in one window).
(() => {
  if (window.__canvasProbe) return 'already';
  const CALLS = ['clearRect', 'fillRect', 'strokeRect', 'fillText', 'strokeText', 'drawImage', 'putImageData', 'fill', 'stroke'];
  const P = window.CanvasRenderingContext2D?.prototype;
  if (!P) return 'no 2d';
  const t0 = performance.now();
  let frame = 0;
  const tick = () => { frame++; requestAnimationFrame(tick); };
  requestAnimationFrame(tick);
  const per = new Map();   // canvas -> { calls, paints, last, rest, restPaints, frames }
  const restFrames = new Map();
  for (const m of CALLS) {
    const orig = P[m];
    if (typeof orig !== 'function') continue;
    P[m] = function (...a) {
      const c = this.canvas;
      if (c) {
        let r = per.get(c);
        if (!r) per.set(c, r = { calls: 0, paints: 0, last: -1, restPaints: 0 });
        r.calls++;
        if (r.last !== frame) { r.last = frame; r.paints++; if (c.hasAttribute('data-seat-rest')) r.restPaints++; }
      }
      return orig.apply(this, a);
    };
  }
  /* frames each canvas spent resting, sampled once a frame */
  const sample = () => { for (const c of document.querySelectorAll('canvas[data-seat-rest]')) restFrames.set(c, (restFrames.get(c) || 0) + 1); requestAnimationFrame(sample); };
  requestAnimationFrame(sample);
  const name = (c) => {
    const own = c.closest?.('[data-fz-owner]')?.dataset?.fzOwner;
    return `${own || c.id || c.className || 'canvas'} ${c.width}x${c.height}`;
  };
  const prev = window.__probeRead;
  window.__canvasProbe = true;
  window.__probeRead = () => {
    const secs = (performance.now() - t0) / 1000;
    const rows = [];
    let restPaints = 0, restCanvasFrames = 0, allPaints = 0, restMpPaints = 0, allMpPaints = 0;
    const keys = new Set([...per.keys(), ...restFrames.keys()]);
    for (const c of keys) {
      const r = per.get(c) || { calls: 0, paints: 0, restPaints: 0 };
      const rf = restFrames.get(c) || 0;
      const mp = (c.width * c.height) / 1e6;
      allPaints += r.paints; allMpPaints += r.paints * mp;
      restPaints += r.restPaints; restMpPaints += r.restPaints * mp; restCanvasFrames += rf;
      rows.push({ name: name(c), paintsPerS: +(r.paints / secs).toFixed(2), restingPaintsPerS: +(r.restPaints / secs).toFixed(2), restingFramesPerS: +(rf / secs).toFixed(1), landedShare: rf ? +(r.restPaints / rf).toFixed(2) : null });
    }
    rows.sort((a, b) => b.paintsPerS - a.paintsPerS);
    const out = {
      seconds: +secs.toFixed(1), fps: +(frame / secs).toFixed(1),
      paintsPerS: +(allPaints / secs).toFixed(1), paintedMpPerS: +(allMpPaints / secs).toFixed(2),
      restingPaintsPerS: +(restPaints / secs).toFixed(1), restingPaintedMpPerS: +(restMpPaints / secs).toFixed(2),
      restingCanvasFramesPerS: +(restCanvasFrames / secs).toFixed(1),
      canvases: rows.slice(0, 20),
    };
    return prev ? { first: prev(), canvas: out } : out;
  };
  return 'canvas paints watched';
})()
