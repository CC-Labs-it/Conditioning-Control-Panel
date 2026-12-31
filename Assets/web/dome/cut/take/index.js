/* ============================================================================
 * dome/cut/take/index.js - lane TAKE of the cut game (round 5): the owner
 * records a level by pressing buttons while the video plays, saves it to the
 * PC, and plays it at once.
 *
 *   mount({ THREE, renderer, scene, world, field, xr, dome, media, cut, boot, shell, params })
 *     -> { api, frame(dt), dispose() }
 *
 * The lane does nothing unless cut.recording is true (the address knob
 * record=1, read by main.js). Then, while the video plays (the stream lane's
 * 'play' phase; the play and words lanes deal nothing):
 *   - every press is a tap: the clock's time (cut.time()), the hand, the
 *     button, and where that hand aimed (az, el in degrees about straight
 *     ahead, where its ray meets a sphere of RECORD.aimR round the seated eye,
 *     record.js aimOf), emitted as 'tap' (the contract's round 5). The
 *     director's pick of buttons (take/level.js BUTTONS): the RIGHT trigger a
 *     bubble, the LEFT trigger a big picture card, a face button (A, B, X, Y)
 *     a word; on the flat page a left click a bubble, a right click a card,
 *     the space bar a word, aimed at the pointer;
 *   - each tap answers at once: a small mark of light where it aimed, in a
 *     colour per kind (a white core in a coloured ring), fading in
 *     RECORD.markS (one instanced draw for all of them), one of CCP's own pops (Resources/sounds/bubbles/Pop, Pop2, Pop3,
 *     as play/sound.js plays them, at a rate per kind, into cut.audio.sfx), a
 *     short haptic pulse on the hand that pressed;
 *   - a small card at the foot of the video counts the taps per kind.
 * When the video ends, or both grips are held for RECORD.stopHoldS (the video
 * is paused then), the take is sent to the PC: POST /__cut/take (serve-cut.mjs
 * writes it under takes/<id>/ and makes the hand level). A card in front then
 * offers two presses: "play it" (the same video with hand=1, the take as the
 * level) and "again" (record another take); takes are numbered and kept. The
 * stream lane shows no result card of its own while recording (round 6).
 * window.__cut.lanes.take (api) is numbers and states only.
 * ==========================================================================*/

import * as kit from '../../../dtrh/engine/xr/ui/index.js';
import { createFlatPointer } from '../stream/pointer.js';
import { kindOf } from './level.js';
import { RECORD, aimOf, faceButton, makeTap, countTaps, buildTake, createGripStop, playItSearch, againSearch, countSpot, overOfLevel } from './record.js';
import { heartDropDeg } from '../haze/bus.js';

export const POP_FILES = Object.freeze(['/__sounds/bubbles/Pop.mp3', '/__sounds/bubbles/Pop2.mp3', '/__sounds/bubbles/Pop3.mp3']);
/** Each kind's answer: its pop's playback rate and gain, its mark's colour (linear, additive) and size in metres. */
export const ANSWER = Object.freeze({
  bubble: Object.freeze({ rate: 1, gain: 0.6, color: [1.0, 0.36, 0.74], size: 0.42 }),
  card: Object.freeze({ rate: 0.8, gain: 0.6, color: [1.0, 0.76, 0.25], size: 0.56 }),
  word: Object.freeze({ rate: 1.35, gain: 0.5, color: [0.36, 0.84, 1.0], size: 0.42 }),
});
export const HAPTIC = Object.freeze({ intensity: 0.45, ms: 30 });
export const COPY = Object.freeze({
  recording: 'recording a level',
  recordingOver: 'recording over the level',   // round 8 (lane OVER): its targets pop themselves, his presses are added
  hintVr: 'right trigger bubble   left trigger card   A B X Y word   both grips stop',
  hintFlat: 'click bubble   right click card   space word',
  saving: 'saving the take',
  saved: (n) => `take ${n} saved`,
  savedOver: (n) => `take ${n} saved over the level`,
  failed: 'the take did not save',
  noVideo: 'no video, nothing to save',
  playIt: 'play it',
  again: 'again',
  retry: 'try again',
});
const MARKS = 10;
const UI = Object.freeze({ count: { el: -26, d: 2.2 }, done: { el: 4, d: 1.5 }, fadeS: 0.3 });

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);

export async function mount({ THREE, renderer, scene, field, xr, cut, boot }) {
  if (!cut || !cut.recording) {
    return { api: { state: () => ({ recording: false }) }, frame() {}, dispose() {} };
  }
  const offs = [];
  const parent = field || scene;
  const S = { state: 'wait', taps: [], counts: { bubble: 0, card: 0, word: 0 }, take: null, why: null, stopBy: null, posted: 0, trackId: null, capS: null,
    grips: { left: false, right: false }, frames: 0, sounds: 0, haptics: 0, marks: 0 };
  const gripStop = createGripStop();
  let counter = null;   // the count card (made below, once the kit's panels are built)
  const flatSession = () => !(xr && xr.presenting);

  // ---------------------------------------------------------------- the answer: marks of light -------------------
  // one instanced quad for every mark: a white core inside a ring of the kind's colour and a soft halo, drawn with
  // plain alpha so it reads on the bright video as well as on the dark room (each instance carries its colour and
  // its fade in aTint)
  const markGeo = new THREE.PlaneGeometry(1, 1);
  const tint = new THREE.InstancedBufferAttribute(new Float32Array(MARKS * 4), 4);
  tint.setUsage(THREE.DynamicDrawUsage);
  markGeo.setAttribute('aTint', tint);
  const markMat = new THREE.ShaderMaterial({
    transparent: true, depthWrite: false, depthTest: false, toneMapped: false,
    vertexShader: `attribute vec4 aTint; varying vec4 vTint; varying vec2 vUv;
      void main() { vTint = aTint; vUv = uv; gl_Position = projectionMatrix * modelViewMatrix * instanceMatrix * vec4(position, 1.0); }`,
    fragmentShader: `varying vec4 vTint; varying vec2 vUv;
      void main() {
        float d = length(vUv - 0.5) * 2.0;
        float core = smoothstep(0.3, 0.05, d);
        float ring = smoothstep(0.13, 0.0, abs(d - 0.66));
        float halo = exp(-d * d * 5.0) * 0.45;
        float a = clamp(core + ring + halo, 0.0, 1.0) * vTint.a * step(d, 1.0);
        vec3 c = mix(vTint.rgb, vec3(1.0), core * 0.75);
        gl_FragColor = vec4(c, a);
      }`,
  });
  const marks = new THREE.InstancedMesh(markGeo, markMat, MARKS);
  marks.name = 'cut-take-marks';
  marks.frustumCulled = false;
  marks.renderOrder = 1015;
  marks.visible = false;
  parent.add(marks);
  const pool = Array.from({ length: MARKS }, () => ({ live: false, age: 0, kind: 'bubble', x: 0, y: 0, z: 0 }));
  let nextMark = 0;
  const dummy = new THREE.Object3D();
  const zero = new THREE.Matrix4().makeScale(0, 0, 0);
  for (let i = 0; i < MARKS; i++) marks.setMatrixAt(i, zero);
  function addMark(kind, p) {
    const m = pool[nextMark]; nextMark = (nextMark + 1) % MARKS;
    m.live = true; m.age = 0; m.kind = kind; m.x = p.x; m.y = p.y; m.z = p.z;
    S.marks++;
  }
  function stepMarks(dt) {
    let any = false;
    for (let i = 0; i < MARKS; i++) {
      const m = pool[i];
      if (!m.live) continue;
      m.age += dt;
      const u = m.age / RECORD.markS;
      if (u >= 1) { m.live = false; marks.setMatrixAt(i, zero); tint.setW(i, 0); continue; }
      any = true;
      const a = ANSWER[m.kind] || ANSWER.bubble;
      // a quick bloom in, then a soft fade out while it swells a little
      const k = u < 0.12 ? u / 0.12 : 1 - (u - 0.12) / 0.88;
      const fade = clamp01(k) * clamp01(k);
      dummy.position.set(m.x, m.y, m.z);
      dummy.lookAt(0, 0, 0);
      const s = a.size * (0.8 + 0.5 * u);
      dummy.scale.set(s, s, s);
      dummy.updateMatrix();
      marks.setMatrixAt(i, dummy.matrix);
      tint.setXYZW(i, a.color[0], a.color[1], a.color[2], fade);
    }
    marks.instanceMatrix.needsUpdate = true;
    tint.needsUpdate = true;
    marks.visible = any;
  }

  // ---------------------------------------------------------------- the answer: CCP's own pops --------------------
  const buffers = [];
  let rawPops = null, decoding = false, bus = null, popNext = 0;
  try { rawPops = Promise.all(POP_FILES.map((u) => fetch(u).then((r) => (r.ok ? r.arrayBuffer() : null)).catch(() => null))); } catch (e) { rawPops = null; }
  function pop(kind, az) {
    const A = cut.audio;
    if (!A || !A.ready || !A.ctx || !A.sfx) return;
    const c = A.ctx;
    if (!bus) { bus = c.createGain(); bus.gain.value = 1; bus.connect(A.sfx); }
    if (!decoding && rawPops) {
      decoding = true;
      rawPops.then((list) => Promise.all(list.map((b) => (b ? new Promise((res) => c.decodeAudioData(b.slice(0), res, () => res(null))) : null))))
        .then((list) => { for (const b of list) if (b) buffers.push(b); });
    }
    if (!buffers.length) return;
    const a = ANSWER[kind] || ANSWER.bubble;
    const src = c.createBufferSource();
    src.buffer = buffers[popNext++ % buffers.length];
    src.playbackRate.value = a.rate;
    const g = c.createGain(); g.gain.value = a.gain;
    let tail = g;
    if (typeof c.createStereoPanner === 'function') { const p = c.createStereoPanner(); p.pan.value = Math.max(-0.7, Math.min(0.7, (az || 0) / 45)); g.connect(p); tail = p; }
    src.connect(g); tail.connect(bus);
    src.start();
    S.sounds++;
  }

  // ---------------------------------------------------------------- a press ---------------------------------------
  const aim = { az: 0, el: 0, point: { x: 0, y: 0, z: 0 } };
  function press(hand, button, o, d) {
    if (S.state !== 'rec' || cut.phase !== 'play') return null;
    const got = o && d ? aimOf(o, d, RECORD.aimR, aim) : null;
    const tap = makeTap(cut.time(), hand, button, got);
    if (!tap) return null;
    S.taps.push(tap);
    const kind = kindOf(tap);
    S.counts[kind]++;
    counter.set();
    cut.emit('tap', { t: tap.t, hand, button, az: tap.az, el: tap.el });
    if (got) addMark(kind, got.point);
    pop(kind, tap.az);
    if ((hand === 'left' || hand === 'right') && xr && typeof xr.haptic === 'function') { try { if (xr.haptic(hand, HAPTIC.intensity, HAPTIC.ms)) S.haptics++; } catch (e) { /* ignore */ } }
    return tap;
  }

  // ---------------------------------------------------------------- the hands (headset) ---------------------------
  const V = () => new THREE.Vector3();
  const inv = new THREE.Matrix4();
  const ctls = [0, 1].map((i) => ({ i, ctl: renderer && renderer.xr ? renderer.xr.getController(i) : null, hand: i === 0 ? 'left' : 'right' }));
  const _o = V(), _f = V(), _a = V(), _b = V();
  function handRay(h, oOut, dOut) {
    const c = h && h.ctl;
    if (!c || !c.parent || !xr || !xr.presenting) return false;
    c.updateMatrixWorld(true);
    parent.updateWorldMatrix(true, false);
    inv.copy(parent.matrixWorld).invert();
    _o.setFromMatrixPosition(c.matrixWorld);
    _f.set(0, 0, -1).transformDirection(c.matrixWorld);
    _a.copy(_o).applyMatrix4(inv);
    _b.copy(_f).add(_o).applyMatrix4(inv).sub(_a);
    oOut.x = _a.x; oOut.y = _a.y; oOut.z = _a.z; dOut.x = _b.x; dOut.y = _b.y; dOut.z = _b.z;
    return true;
  }
  const ro = { x: 0, y: 0, z: 0 }, rd = { x: 0, y: 0, z: -1 };
  const pressHand = (hand, button) => {
    const h = ctls.find((q) => q.hand === hand);
    if (handRay(h, ro, rd)) press(hand, button, ro, rd); else press(hand, button, null, null);
  };
  for (const h of ctls) {
    if (!h.ctl || typeof h.ctl.addEventListener !== 'function') continue;
    const on = (e) => { const s = e && e.data && e.data.handedness; if (s === 'left' || s === 'right') h.hand = s; };
    const sel = () => { if (xr && xr.presenting) pressHand(h.hand, 'trigger'); };
    h.ctl.addEventListener('connected', on);
    h.ctl.addEventListener('selectstart', sel);
    offs.push(() => { h.ctl.removeEventListener('connected', on); h.ctl.removeEventListener('selectstart', sel); });
  }
  if (xr && typeof xr.on === 'function') {
    offs.push(xr.on('button', (e) => {
      if (!e || (e.hand !== 'left' && e.hand !== 'right')) return;
      if (e.name === 'grip') { S.grips[e.hand] = !!e.pressed; return; }
      const b = faceButton(e.hand, e.name);
      if (b && e.pressed) pressHand(e.hand, b);
    }));
    offs.push(xr.on('end', () => { S.grips.left = false; S.grips.right = false; if (counter) counter.set(); }));
    offs.push(xr.on('start', () => { if (counter) counter.set(); }));   // the hint names the headset's buttons or the mouse's
  }

  // ---------------------------------------------------------------- the pointer (flat page) -----------------------
  const canvas = renderer && renderer.domElement;
  const raycaster = new THREE.Raycaster();
  const ndc = new THREE.Vector2();
  const mouse = { x: 0, y: 0, has: false };
  function mouseRay(cx, cy, oOut, dOut) {
    const cam = boot && boot.activeCamera ? boot.activeCamera() : null;
    if (!cam || !canvas || typeof canvas.getBoundingClientRect !== 'function') return false;
    const rect = canvas.getBoundingClientRect();
    ndc.set(((cx - rect.left) / Math.max(1, rect.width)) * 2 - 1, -((cy - rect.top) / Math.max(1, rect.height)) * 2 + 1);
    cam.updateMatrixWorld(true);
    raycaster.setFromCamera(ndc, cam);
    parent.updateWorldMatrix(true, false);
    inv.copy(parent.matrixWorld).invert();
    const r = raycaster.ray.clone().applyMatrix4(inv);
    oOut.x = r.origin.x; oOut.y = r.origin.y; oOut.z = r.origin.z; dOut.x = r.direction.x; dOut.y = r.direction.y; dOut.z = r.direction.z;
    return true;
  }
  const mo = { x: 0, y: 0, z: 0 }, md = { x: 0, y: 0, z: -1 };
  const onDown = (e) => {
    mouse.x = e.clientX; mouse.y = e.clientY; mouse.has = true;
    if (!flatSession() || S.state !== 'rec' || cut.phase !== 'play') return;
    const button = e.button === 0 ? 'click' : e.button === 2 ? 'rightclick' : null;
    if (!button) return;
    if (mouseRay(e.clientX, e.clientY, mo, md)) press('mouse', button, mo, md); else press('mouse', button, null, null);
  };
  const onMove = (e) => { mouse.x = e.clientX; mouse.y = e.clientY; mouse.has = true; };
  const onMenu = (e) => { if (S.state === 'rec') e.preventDefault(); };
  const onKey = (e) => {
    if (e.code !== 'Space' || e.repeat || !flatSession() || S.state !== 'rec') return;
    e.preventDefault();
    if (cut.phase !== 'play') return;
    if (mouse.has && mouseRay(mouse.x, mouse.y, mo, md)) press('mouse', 'space', mo, md);
    else { mo.x = 0; mo.y = 0; mo.z = 0; md.x = 0; md.y = 0; md.z = -1; press('mouse', 'space', mo, md); }
  };
  if (canvas && canvas.addEventListener) {
    canvas.addEventListener('pointerdown', onDown);
    canvas.addEventListener('pointermove', onMove);
    canvas.addEventListener('contextmenu', onMenu);
    offs.push(() => { canvas.removeEventListener('pointerdown', onDown); canvas.removeEventListener('pointermove', onMove); canvas.removeEventListener('contextmenu', onMenu); });
  }
  if (typeof window !== 'undefined') { window.addEventListener('keydown', onKey); offs.push(() => window.removeEventListener('keydown', onKey)); }

  // ---------------------------------------------------------------- the cards -------------------------------------
  const canvasFn = (w, h) => { const c = document.createElement('canvas'); c.width = w; c.height = h; return c; };
  counter = makeCounter();
  const done = makeDone();
  const panels = [counter.panel, done.panel];
  const shown = new Map(panels.map((p) => [p, { want: false, a: 0 }]));
  for (const p of panels) { p.setOpacity(0); parent.add(p.mesh); }
  counter.panel.placeAt({ az: 0, el: UI.count.el, distanceM: UI.count.d });
  done.panel.placeAt({ az: 0, el: UI.done.el, distanceM: UI.done.d });
  done.panel.bindRays(xr);
  const flat = createFlatPointer({ THREE, canvas, camera: () => boot.activeCamera(), xr, panels: () => (shown.get(done.panel).want ? [done.panel] : []) });

  function makeCounter() {
    const { createPanel, paint, textPx, COLORS, drawText, CSS_PX } = kit;
    const W = 1500, PAD = 34;
    const big = textPx('body'), small = textPx('small');
    const H = PAD * 2 + Math.round(small * 1.4) + Math.round(big * 1.6) + Math.round(small * 1.4);
    const panel = createPanel({ THREE, createCanvas: canvasFn, width: W, height: H, background: 'card', name: 'cut-take-count', renderOrder: 1013 });
    const rgb = (c) => `rgb(${Math.round(c[0] * 255)}, ${Math.round(c[1] * 255)}, ${Math.round(c[2] * 255)})`;
    const p = panel.add(paint({ x: 0, y: 0, w: W, h: H, key: '', draw: (c) => {
      const line = S.state === 'saving' ? COPY.saving : S.state === 'saved' ? savedLine() : S.state === 'failed' ? (S.why === 'no video' ? COPY.noVideo : COPY.failed) : cut.overdub ? COPY.recordingOver : COPY.recording;
      let y = PAD + small * 0.7;
      drawText(c, line, W / 2, y, { px: small, weight: 700, color: COLORS.hudText, alpha: 0.85, align: 'center' });
      y += small * 0.7 + big * 0.8;
      const cols = [['bubble', 'bubbles'], ['card', 'cards'], ['word', 'words']];
      cols.forEach(([k, label], i) => {
        const x = W * (i + 0.5) / 3;
        const n = S.counts[k];
        drawText(c, `${n} ${n === 1 ? label.slice(0, -1) : label}`, x, y, { px: big, weight: 800, color: rgb(ANSWER[k].color), align: 'center', glow: rgb(ANSWER[k].color), glowBlur: 10 * CSS_PX });
      });
      y += big * 0.8 + small * 0.75;
      if (S.state === 'rec' || S.state === 'wait') drawText(c, flatSession() ? COPY.hintFlat : COPY.hintVr, W / 2, y, { px: small, weight: 500, color: COLORS.hudText, alpha: 0.6, align: 'center', maxW: W - PAD * 2 });
    } }));
    p.hit = () => null;
    return { panel, set() { p.set({ key: `${S.state}|${S.take}|${S.counts.bubble}|${S.counts.card}|${S.counts.word}|${flatSession()}` }); } };
  }

  function makeDone() {
    const { createPanel, button, paint, textPx, COLORS, drawText, CSS_PX } = kit;
    const W = 1300, PAD = 56;
    const rowH = Math.round(textPx('body') * 1.7);
    const H = PAD + 110 + 70 + 50 + rowH + PAD;
    const panel = createPanel({ THREE, createCanvas: canvasFn, width: W, height: H, background: 'card', name: 'cut-take-done', renderOrder: 1013 });
    const head = panel.add(paint({ x: 0, y: 0, w: W, h: H - rowH - PAD, key: '', draw: (c) => {
      const title = S.state === 'saved' ? savedLine() : S.state === 'saving' ? COPY.saving : S.why === 'no video' ? COPY.noVideo : COPY.failed;
      drawText(c, title, W / 2, PAD + 50, { px: textPx('title'), weight: 800, color: COLORS.hudText, align: 'center', glow: COLORS.countdownGlow, glowBlur: 14 * CSS_PX });
      const n = S.counts;
      const pl = (k, one) => `${k} ${one}${k === 1 ? '' : 's'}`;
      drawText(c, `${pl(n.bubble, 'bubble')}  ·  ${pl(n.card, 'card')}  ·  ${pl(n.word, 'word')}`, W / 2, PAD + 110 + 30, { px: textPx('small'), weight: 600, color: COLORS.hudText, alpha: 0.8, align: 'center', maxW: W - PAD * 2 });
    } }));
    head.hit = () => null;
    const bw = Math.round(textPx('body') * 5);
    const play = panel.add(button({ x: W / 2 - bw - 20, y: H - PAD - rowH, w: bw, h: rowH, label: COPY.playIt, primary: true, onPress: () => go('play') }));
    const again = panel.add(button({ x: W / 2 + 20, y: H - PAD - rowH, w: bw, h: rowH, label: COPY.again, onPress: () => go('again') }));
    return {
      panel, play, again,
      set() {
        head.set({ key: `${S.state}|${S.take}|${S.why}|${S.counts.bubble}|${S.counts.card}|${S.counts.word}` });
        const failed = S.state === 'failed' && S.why !== 'no video';
        play.set({ label: failed ? COPY.retry : COPY.playIt, visible: S.state === 'saved' || failed, enabled: S.state !== 'saving' });
        again.set({ visible: S.state === 'saved' || S.state === 'failed' });
      },
    };
  }

  // ---------------------------------------------------------------- saving ----------------------------------------
  async function save(by) {
    if (S.state !== 'rec') return;
    S.stopBy = by;
    const tr = cut.track;
    if (!tr || tr.id == null) { S.state = 'failed'; S.why = 'no video'; refresh(); return; }
    S.trackId = String(tr.id); S.capS = tr.capS == null ? null : tr.capS;
    // round 8 (lane OVER): the take says which level it was recorded over (a catalogue level under overdub), and the PC
    // merges his presses into that level (analyze/take/take-to-level.mjs with take/over.js)
    S.over = overOfLevel(cut.overdub, cut.level);
    S.body = buildTake({ video: tr.id, length: cut.time(), taps: S.taps, grid: cut.grid, over: S.over });
    await post();
  }
  async function post() {
    S.state = 'saving'; S.why = null; refresh();
    try {
      const r = await fetch('/__cut/take', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(S.body), cache: 'no-store' });
      const j = await r.json().catch(() => null);
      if (!r.ok || !j || !j.ok) throw new Error('save ' + r.status);
      S.take = j.take; S.hand = j.hand || null; S.posted++;
      S.state = 'saved';
    } catch (e) { S.state = 'failed'; S.why = String(e && e.message || e).slice(0, 40); }
    refresh();
  }
  function go(what) {
    if (what === 'play' && S.state === 'failed' && S.body) { post(); return; }
    if (S.trackId == null || typeof location === 'undefined') return;
    const search = what === 'play' ? playItSearch(location.search, S.trackId, S.capS) : againSearch(location.search, S.trackId, S.capS, !!S.over);
    S.went = what;
    location.assign(location.pathname + search);
  }
  function savedLine() { return S.over && S.hand && S.hand.over ? COPY.savedOver(S.take) : COPY.saved(S.take); }
  function refresh() {
    counter.set(); done.set();
    const end = S.state === 'saving' || S.state === 'saved' || S.state === 'failed';
    shown.get(done.panel).want = end;
    shown.get(counter.panel).want = !end && (S.state === 'rec' || cut.phase === 'play' || cut.phase === 'countdown');
  }

  function begin() {
    S.state = 'rec'; S.taps = []; S.counts = { bubble: 0, card: 0, word: 0 }; S.take = null; S.why = null; S.body = null; S.stopBy = null;
    refresh();
  }
  offs.push(cut.on('phase', (p) => {
    if (p === 'play' && S.state === 'wait') begin();
    else if (p === 'done' && S.state === 'rec') save('end');
    else if (p === 'countdown' || p === 'loading' || p === 'pick') { if (S.state !== 'saving') { S.state = 'wait'; refresh(); } }
  }));
  if (cut.phase === 'play') begin(); else refresh();

  // ---------------------------------------------------------------- frame -----------------------------------------
  let dropSeen = 0;
  function frame(dt) {
    const s = Math.max(0, Math.min(0.1, Number(dt) || 0));
    S.frames++;
    // the hold is measured on the frame's own time (a slow frame still counts in full)
    if (S.state === 'rec' && gripStop.step(Math.max(0, Math.min(2, Number(dt) || 0)), S.grips.left, S.grips.right)) {
      try { if (cut.track && cut.track.video) cut.track.video.pause(); } catch (e) { /* ignore */ }
      save('grips');
    }
    // round 6 (lane TUNE): a portrait video and the hud at its foot came down (haze/bus.js); the count card follows
    const drop = heartDropDeg();
    if (Math.abs(drop - dropSeen) > 1e-3) {
      dropSeen = drop;
      const sp = countSpot(UI.count, drop);
      counter.panel.placeAt({ az: 0, el: sp.el, distanceM: sp.d });
    }
    const now = typeof performance !== 'undefined' ? performance.now() : 0;
    for (const p of panels) {
      const st = shown.get(p);
      const to = st.want ? 1 : 0;
      if (st.a !== to) { st.a = clamp01(st.a + (to ? 1 : -1) * s / UI.fadeS); p.setOpacity(st.a * st.a * (3 - 2 * st.a)); }
      if (p.mesh.visible) p.update(now);
    }
    stepMarks(s);
  }

  const api = {
    state() {
      return { recording: true, overdub: !!cut.overdub, over: S.over ? S.over.level : null, state: S.state, taps: S.taps.length, counts: { ...S.counts }, take: S.take, why: S.why, stopBy: S.stopBy, hand: S.hand || null,
        frames: S.frames, held: +gripStop.held.toFixed(2), grips: { ...S.grips }, sounds: S.sounds, loaded: buffers.length, haptics: S.haptics, marks: S.marks,
        panels: Object.fromEntries(panels.map((p) => [p.name, +shown.get(p).a.toFixed(2)])) };
    },
    /** Probes: a press as a hand or the pointer would make it, aimed at (az, el) degrees from the seated eye. */
    press(hand, button, az = 0, el = 0) {
      const a = az * Math.PI / 180, e = el * Math.PI / 180;
      return press(hand, button, { x: 0, y: 0, z: 0 }, { x: Math.cos(e) * Math.sin(a), y: Math.sin(e), z: -Math.cos(e) * Math.cos(a) });
    },
    /** Probes: hold both grips for this frame (as the session's 'button' events would). */
    grips(on) { S.grips.left = !!on; S.grips.right = !!on; },
    /** Probes: stop now and save, as the video's end would. */
    stop() { return save('probe'); },
    /** Probes: the addresses "play it" and "again" would open (no navigation). */
    links() { return S.trackId == null || typeof location === 'undefined' ? null : { play: playItSearch(location.search, S.trackId, S.capS), again: againSearch(location.search, S.trackId, S.capS, !!S.over) }; },
    /** Probes: press "play it" or "again" as the trigger would. */
    go(what) { const b = what === 'again' ? done.again : done.play; if (b && b.visible) b.press(-1); },
    /** Probes: a button's centre on the flat page in CSS pixels, null when it is not shown. */
    where(what) {
      const b = what === 'again' ? done.again : done.play;
      if (!b || !b.visible || !done.panel.mesh.visible) return null;
      const p = done.panel;
      const v = new THREE.Vector3(((b.x + b.w / 2) / p.width - 0.5) * p.widthM, (0.5 - (b.y + b.h / 2) / p.height) * p.heightM, 0);
      p.mesh.updateMatrixWorld(true);
      p.mesh.localToWorld(v);
      const cam = boot.activeCamera(); cam.updateMatrixWorld(true); v.project(cam);
      const r = renderer.domElement.getBoundingClientRect();
      return { x: Math.round(r.left + (v.x + 1) / 2 * r.width), y: Math.round(r.top + (1 - v.y) / 2 * r.height) };
    },
  };

  return {
    api, frame,
    dispose() {
      for (const off of offs) { try { off(); } catch (e) { /* ignore */ } }
      flat.dispose();
      for (const p of panels) p.dispose();
      if (marks.parent) marks.parent.remove(marks);
      markGeo.dispose(); markMat.dispose();
      try { if (bus) bus.disconnect(); } catch (e) { /* ignore */ }
    },
  };
}
