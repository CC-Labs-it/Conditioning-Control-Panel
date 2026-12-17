/* ============================================================================
 * dome/house/framelog.js - the house page's test switches and the frame
 * numbers it sends home to the kit (lane TEAR, 2026-12-10).
 *
 * The owner's headset reaches the PC over Wi-Fi only, so nothing on the PC can
 * read window.__house.frames() while he wears it. With ?frames=1 in the
 * address (the kit's short addresses /t0 to /t3 set it) the page POSTs a small
 * JSON of numbers to the kit's /__frames every FRAMELOG.everyS seconds while a
 * session presents; the kit server appends each one to a log file on the PC.
 * Never on the website: tearFlags answers frames false, and no switch, when
 * the host is the site (dome/core/webhost.js mode 'site'), and a server that
 * does not know the path (404, 405) is asked twice and then left alone.
 *
 * What one line holds (numbers and short labels only, never an address):
 *   t, seq, upS          the test's label (?t=), the line's number, seconds since the log began
 *   xr                   boot.xrInfo(): the session's rate, the eye buffer's size, foveation, whether the
 *                        compositor ignores the depth buffer, the framebuffer scale, draw calls, triangles
 *   buckets              the frames since the last line, by what the page showed (bucketKey: place / screen /
 *                        run, options, card or held): counts per period bin and per CPU bin (core/frames.js
 *                        PERIOD_BINS, CPU_BINS), the worst of each, uploads, megapixels, mipmaps, compiles, the
 *                        uploads of a megapixel or more (big: a whole panel) with the worst CPU time of their frame, and
 *                        the GPU time where the context has a timer
 *   pose                 createPoseCheck: frames checked, and how many had the head's own matrix differ from the
 *                        camera the frame was drawn through (headStale), the pause grey off the head (greyOff),
 *                        one eye moved without the other (eyeApart), the room moved while held (worldMoved),
 *                        an open card or menu moved in the room (panelMoved)
 *   help                 the help panels' canvas draws since the last line, device changes, buttons lit now
 *   room                 the pause clock's speed, the view's yaw in degrees and who turns it
 *
 * Lane PCVR (2026-12-10): a failed VR start never presents, so no frame line would carry it; startError(record)
 * sends one line at once instead, under the same switch and the same give-up rule: { v, t, seq, kind: 'start-error',
 * start: startLabels(record) }. The kit server keeps only numbers, true/false and labels of 32 plain characters (no dot,
 * no colon), so each text goes as a label: the error's name, the first words of its message, the step, the browser,
 * the runtime hints, the GPU's first words and the fallbacks' first words. The whole text stays on the flat page.
 *
 * tearFlags(search, { site }) -> { frames, label, old, grey }: ?tear=old is the build as it was before lane TEAR
 * (buttons light by redrawing the panel, the gaze turns a held room), ?tear=nogrey leaves the pause grey out.
 * Pure but for the injected post and clock: node tests drive it with fakes.
 * ==========================================================================*/

export const FRAMELOG = Object.freeze({ path: '/__frames', everyS: 4, giveUpAfter: 2 });

export function tearFlags(search, { site = false } = {}) {
  const p = new URLSearchParams(search || '');
  const list = site ? [] : String(p.get('tear') || '').split(',').map((s) => s.trim()).filter(Boolean);
  const label = String(p.get('t') || '').replace(/[^a-z0-9]/gi, '').slice(0, 8) || null;
  return { frames: !site && p.get('frames') === '1', label, old: list.includes('old'), grey: !list.includes('nogrey') };
}

/** What the page shows, as a bucket's key: place / screen / run | options | card | held. */
export function bucketKey({ where = '?', screen = null, paused = false, options = false, card = null } = {}) {
  return [where, screen || '-', !paused ? 'run' : options ? 'options' : card ? 'card' : 'held'].join('/');
}

const moved = (a, b, eps) => { for (let i = 0; i < 16; i++) if (Math.abs(a[i] - b[i]) > eps) return true; return false; };

/** The pose check: check() once a frame with the matrices as the frame is drawn (scene.onBeforeRender), drain() the counts. */
export function createPoseCheck({ eps = 2e-4 } = {}) {
  const last = new Map();
  let c = null;
  const zero = () => { c = { frames: 0, headStale: 0, greyOff: 0, eyeApart: 0, worldMoved: 0, panelMoved: 0 }; };
  zero();
  const changed = (key, m) => {
    const e = m.elements, was = last.get(key);
    const ch = !!was && moved(e, was, eps);
    if (was) was.set(e); else last.set(key, Float64Array.from(e));
    return ch;
  };
  return {
    check({ xrCam, head, grey = null, world = null, roots = [], held = false } = {}) {
      if (!xrCam || !head) return;
      c.frames++;
      if (moved(head.matrixWorld.elements, xrCam.matrixWorld.elements, eps * 5)) c.headStale++;
      if (grey && grey.visible) {
        const g = grey.matrixWorld.elements, h = head.matrixWorld.elements;
        if (Math.hypot(g[12] - h[12], g[13] - h[13], g[14] - h[14]) > 1e-3) c.greyOff++;
      }
      const eyes = xrCam.cameras || [];
      if (eyes.length === 2) { const l = changed('eyeL', eyes[0].matrixWorld), r = changed('eyeR', eyes[1].matrixWorld); if (l !== r) c.eyeApart++; }
      if (world) { const w = changed('world', world.matrixWorld); if (w && held) c.worldMoved++; }
      for (const r of roots) {
        if (!r || !r.o) continue;
        if (!r.open) { last.delete(r.key); continue; }
        if (changed(r.key, r.o.matrixWorld)) c.panelMoved++;
      }
    },
    drain() { const out = c; zero(); return out; },
  };
}

/** A text cut to a label the kit server keeps: plain characters only, at most 32. Pure. */
export const label = (v) => (v == null ? null : String(v).replace(/[^A-Za-z0-9 _/|+-]+/g, ' ').replace(/\s+/g, ' ').trim().slice(0, 32).trim() || null);
/** A failed-start record (core/startError.js) as the frame log's labels. Pure. */
export function startLabels(rec) {
  const r = rec || {}, e = r.error || {}, f = r.facts || {}, rt = r.runtime || {};
  const yn = (x) => (x === true || x === false ? x : null);
  return { kind: label(r.kind), step: label(r.step), name: label(e.name), message: label(e.message), browser: label(f.browser),
    supported: yn(f.supported), layersApi: yn(rt.layersApi), xrContext: yn(rt.xrContext),
    controllers: Array.isArray(rt.controllers) ? rt.controllers.slice(0, 2).map(label) : null, blend: label(rt.blend), gpu: label(f.gpu),
    also: Array.isArray(r.also) ? r.also.slice(0, 4).map(label) : [], afterPressMs: Number.isFinite(r.afterPressMs) ? r.afterPressMs : null };
}

export function createFrameLog({ flags, boot, state, help = () => null, governor = () => null, post = null, now = () => (typeof performance !== 'undefined' ? performance.now() : Date.now()) } = {}) {
  const on = !!(flags && flags.frames && boot);
  const send = post || ((body) => fetch(FRAMELOG.path, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body, keepalive: true, cache: 'no-store' }).then((r) => r.status));
  const pose = createPoseCheck();
  const counts = { sent: 0, refused: 0, failed: 0 };
  let since = 0, seq = 0, t0 = null, lastDraws = null, lastDevices = 0, dead = false, gpu = false, started = false;
  function line() {
    const h = help() || {};
    const draws = Number(h.draws) || 0, devices = Number(h.devices) || 0;
    const st = state();
    const turn = boot.turnState();
    const out = { v: 1, t: flags.label, seq: seq++, upS: Math.round((now() - t0) / 100) / 10, key: bucketKey(st), xr: boot.xrInfo(), gpuTimer: gpu,
      buckets: boot.framesDrain(), pose: pose.drain(), gov: governor(),   // pass 23 (lane PERF): the governor's rung and steps
      help: { draws: lastDraws == null ? draws : draws - lastDraws, devices: devices - lastDevices, lit: Number(h.lit) || 0, hot: h.hot !== false, grey: h.grey !== false },
      room: { speed: Math.round((Number(st.speed) || 0) * 100) / 100, yawDeg: Math.round(turn.yaw * 1800 / Math.PI) / 10, by: turn.by || null, motion: turn.motion || null } };
    lastDraws = draws; lastDevices = devices;
    return out;
  }
  function ship(body) {
    Promise.resolve().then(() => send(body)).then((status) => {
      if (status === 404 || status === 405) { if (++counts.refused >= FRAMELOG.giveUpAfter) dead = true; } else counts.sent++;
    }, () => { counts.failed++; });
  }
  function flush() {
    if (!on || dead || t0 == null) return;
    let body;
    try { body = JSON.stringify(line()); } catch (e) { counts.failed++; return; }
    ship(body);
  }
  return {
    on,
    /** Once a frame from the house's frame (before render): tags the frame and sends a line when one is due. */
    frame(dt, presenting) {
      if (!on || dead) return;
      if (!presenting) { if (started) { flush(); started = false; boot.frameTag(null); } return; }
      if (!started) { started = true; t0 = t0 == null ? now() : t0; since = 0; gpu = boot.gpuTimer(true); boot.framesDrain(); pose.drain(); }
      boot.frameTag(bucketKey(state()));
      since += Math.max(0, Number(dt) || 0);
      if (since >= FRAMELOG.everyS) { since = 0; flush(); }
    },
    /** Lane PCVR: a failed VR start (core/startError.js record), sent as its own line at once. */
    startError(rec) {
      if (!on || dead || !rec || typeof rec !== 'object') return;
      let body;
      try {
        body = JSON.stringify({ v: 1, t: flags.label, seq: seq++, kind: 'start-error', start: startLabels(rec) });
      } catch (e) { counts.failed++; return; }
      ship(body);
    },
    pose,
    stats: () => ({ on, dead, seq, ...counts, gpuTimer: gpu }),
  };
}
