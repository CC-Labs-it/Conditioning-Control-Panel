/* ============================================================================
 * xrField.js - the bubble field in the headset (VR wave 2).
 *
 * The field (chaosField.js) is DOM in screen px, which an immersive WebXR
 * session cannot show. This module PRESENTS it in the world and feeds the
 * headset's controller rays back into it; it never simulates anything.
 *
 * Reading: chaosField hands its live port through onChaosField(). Every
 * session frame the presenter walks port.live (the very Set the field
 * integrates) and draws each bubble where its b.x / b.y put it, on a patch of
 * a sphere round the rig origin (engine/xr/field/shell.js; it lives in
 * xr.rigLocked, so it rides the fall and the player looks round it). A bubble
 * is one quad and one draw call (engine/xr/field/bubbleMaterial.js): its face
 * is the bubble's own living canvas from bubbleLife.js (uploaded only when
 * that canvas redrew, a few a frame at most) or its own sprite, and the CSS
 * parts (fuse ring, hold ring, halos, glows, label) are drawn by the shader
 * with the CSS colours and proportions (engine/xr/field/looks.js). How a
 * bubble leaves (pop, detonate, drift-off, shatter) is read from the class
 * the field put on its wrap. The Wand's ink, lightning, threads, residue and
 * the rest of fieldFx come through fieldFx.peek(); pop words, bursts, hold
 * rings and ripples through port.listen(); all are drawn calm.
 *
 * Input: the whole shell is ONE ray target (engine/xr/session.js
 * addRayTarget) whose raycast is a single analytic ray-sphere test plus the
 * DOM's own hit rules in px (engine/xr/field/hit.js), so it reports a hit only
 * over a bubble (or anywhere while a hold is captured) and every other ray
 * goes on to the game's own pointer routing untouched. A trigger press on a
 * bubble calls port.press() (the field's pressOn: a treat pops, a live starts
 * its HOLD channel) and returns true so the press never ALSO reaches the
 * page; release over the bubble, or the ray leaving it, calls port.release()
 * (endChannel, exactly as pointerup / pointerleave do). The cursor the field's
 * physics read (The Pull, the Pump, the vibe sweep, the Wand's ink, the
 * thoughts' orbit) is where the active ray meets the shell, in px, both over
 * bubbles and off them (port.setCursorFromRay). While presenting, the unseen
 * DOM field stands aside (port.setDomShown(false)) so no fall-through press
 * can land on a DOM bubble the player cannot see.
 *
 * Lifecycle: autoInstall() is imported by chaosField.js only when the page is
 * not hosted by the desktop app; it waits for xr 'start', draws on 'frame' and
 * on 'end' removes every object and frees every texture.
 * ==========================================================================*/

import { onChaosField } from './chaosField.js';
import { lifeOf } from './bubbleLife.js';
import { motionScale } from '../shared/motion.js';
import { dimLevels } from './fieldFeel.js';
import { SHELL, pxToAngles, anglesToLocal, localToPx, raySphere, pxToMetres, pxForDeg, faceOrigin }
  from '../engine/xr/field/shell.js';
import { topBubbleAt, pressTarget, overBubble } from '../engine/xr/field/hit.js';
import { newLook, bubbleLook, exitKindOf, exitLook, dimAt, LOOK_COLORS, LOOK_GEOM } from '../engine/xr/field/looks.js';
import { makeSharedUniforms, makeBubbleMaterial } from '../engine/xr/field/bubbleMaterial.js';
import { createGlyphAtlas } from '../engine/xr/field/atlas.js';
import { createFxLayer } from '../engine/xr/field/fxLayer.js';
import { createFloatText } from '../engine/xr/field/floatText.js';
import { LEGIBILITY } from '../engine/xr/ui/theme.js';

/** Presenter budget: the most bubble slots, life-canvas uploads a frame, spare textures kept per size. */
export const FIELD_BUDGET = Object.freeze({
  maxSlots: 96,          // live + leaving bubbles drawn at once (the field reaches about 40)
  lifeUploadsPerFrame: 6,
  spareLifeTextures: 6,
  dvdSlots: 8,
  renderOrder: 10,       // bubbles draw over the world and under the HUD panels (20)
});

const INCOG_PLAIN_SPRITE = '/dtrh/assets/bubbles/bubble.png';   // chaosField's Incognito disguise
const DVD_ART = 'https://ccp.art/announce/dvd.png';
const LABEL_MIN_DEG = LEGIBILITY.minTextDeg;

function parseCssRgb(s) {
  const m = /rgba?\(([\d.]+)\s*,\s*([\d.]+)\s*,\s*([\d.]+)/.exec(String(s || ''));
  if (m) return [m[1] / 255, m[2] / 255, m[3] / 255];
  const h = /^#([0-9a-f]{6})$/i.exec(String(s || ''));
  if (h) { const n = parseInt(h[1], 16); return [((n >> 16) & 255) / 255, ((n >> 8) & 255) / 255, (n & 255) / 255]; }
  return [1, 0.41, 0.71];
}

function cssSeconds(body, name, dflt) {
  try {
    const st = body && body.style;
    const v = st && (typeof st.getPropertyValue === 'function' ? st.getPropertyValue(name) : st[name]);
    const n = parseFloat(v);
    return isFinite(n) ? n : dflt;
  } catch (e) { return dflt; }
}

function defaultLoadImage() {
  const cache = new Map();
  return function loadImage(url, onSettle) {
    if (!url) return null;
    let e = cache.get(url);
    if (!e) {
      e = { img: null, ok: null, waiters: [] };
      cache.set(url, e);
      try {
        const img = new Image();
        img.crossOrigin = 'anonymous';   // a response without CORS fails to load instead of tainting WebGL
        img.decoding = 'async';
        img.onload = () => { e.ok = true; for (const f of e.waiters.splice(0)) f(true); };
        img.onerror = () => { e.ok = false; for (const f of e.waiters.splice(0)) f(false); };
        img.src = url;
        e.img = img;
      } catch (err) { e.ok = false; }
    }
    if (onSettle) { if (e.ok == null) e.waiters.push(onSettle); else onSettle(e.ok); }
    return e.ok === false ? null : e.img;
  };
}

function pageCanvas(w, h) {
  const c = document.createElement('canvas');
  c.width = w; c.height = h;
  return c;
}

/** A canvas a page script may read back (a cross-origin sprite drawn into it would make WebGL refuse it). */
function canvasIsClean(canvas) {
  try { const c = canvas.getContext('2d'); if (c && c.getImageData) c.getImageData(0, 0, 1, 1); return true; }
  catch (e) { return false; }
}

/**
 * createXrField({ THREE, xr, port?, win?, createCanvas?, loadImage?, resolveUrl?, lifeOf?, motion?, isClean? })
 * Returns { mount(parent), unmount(), tick(dt), setPort(port), target, stats(), root }.
 */
export function createXrField({ THREE, xr, port = null, win = (typeof window !== 'undefined' ? window : null),
  createCanvas, loadImage = defaultLoadImage(), resolveUrl = (u) => u, lifeOf: lifeLookup = lifeOf,
  motion = motionScale, isClean = canvasIsClean } = {}) {
  const R = SHELL.radiusM;
  const root = new THREE.Group();
  root.name = 'xr-field';
  const geometry = new THREE.PlaneGeometry(1, 1);
  const shared = makeSharedUniforms(THREE);
  const atlas = createGlyphAtlas({ THREE, createCanvas });
  shared.uAtlas.value = atlas.texture;
  const fx = createFxLayer({ THREE, createCanvas, radius: R * 0.995 });
  const words = createFloatText({ THREE, createCanvas, radius: R });
  root.add(fx.mesh, words.group);

  let mounted = false, parent = null, removeTarget = null, offTap = null, disposed = false;
  let t = 0, frameNo = 0, bindSeq = 0;
  let view = { w: 0, h: 0 };
  let dimStart = -1, dimLv = null;
  let heldMix = 0;
  const _dim = { sat: 1, bright: 1 };
  const _a = { az: 0, el: 0 };
  const _px = { x: 0, y: 0 }, _at = { x: 0, y: 0 }, _cur = { x: 0, y: 0 }, _v = { w: 0, h: 0 };
  const _flags = { held: false, inputLocked: false };
  const _pk = {};

  // ---- slots: one pooled mesh + material per drawn bubble ----
  const slots = [];          // every slot ever made (bounded by maxSlots)
  const free = [];
  const active = [];         // slots drawing this frame (live or leaving)
  const byBubble = new Map();
  function makeSlot() {
    const mat = makeBubbleMaterial(THREE, shared);
    const mesh = new THREE.Mesh(geometry, mat);
    mesh.frustumCulled = false;
    mesh.visible = false;
    mesh.name = 'xr-bubble';
    root.add(mesh);
    const s = { mesh, mat, look: newLook(), base: newLook(), b: null, seen: 0, exit: null, exitAge: 0,
      life: null, lifeTex: null, lifeRev: -1, lifeStale: 0, sprite: null, tint: [1, 1, 1], ck: {},
      breathDur: 4, breathDelay: 0, spot: 0, hover: 0, seq: 0, url: '' };
    slots.push(s);
    return s;
  }

  // ---- textures: one per sprite url (shared), one per living canvas (pooled by size) ----
  const spriteTex = new Map();   // url -> { tex, ok }
  const dirtyUrls = new Set();   // urls whose living canvases turned out unreadable to WebGL
  const cleanUrls = new Set();   // urls already proven readable (the probe reads a pixel back, so once per url)
  const lifePool = new Map();    // 'w x h' -> [CanvasTexture]
  let lifeUploads = 0, lifeUploadsTotal = 0, rr = 0;

  function spriteFor(url) {
    if (!url) return null;
    let e = spriteTex.get(url);
    if (e) return e;
    e = { tex: null, ok: null };
    spriteTex.set(url, e);
    const img = loadImage(resolveUrl(url), (ok) => {
      e.ok = !!ok;
      if (ok && e.tex) e.tex.needsUpdate = true;
    });
    if (img) {
      e.tex = new THREE.Texture(img);
      if ('colorSpace' in e.tex && THREE.SRGBColorSpace) e.tex.colorSpace = THREE.SRGBColorSpace;
      if (e.ok === null && img.complete && (img.naturalWidth || img.width)) e.ok = true;
      if (e.ok) e.tex.needsUpdate = true;
    } else e.ok = false;
    return e;
  }
  function takeLifeTex(canvas) {
    const key = `${canvas.width}x${canvas.height}`;
    const list = lifePool.get(key);
    let tex = list && list.length ? list.pop() : null;
    if (!tex) {
      tex = new THREE.CanvasTexture(canvas);
      if ('colorSpace' in tex && THREE.SRGBColorSpace) tex.colorSpace = THREE.SRGBColorSpace;
      tex.generateMipmaps = false;
      if (THREE.LinearFilter != null) tex.minFilter = THREE.LinearFilter;
    } else tex.image = canvas;
    tex.userData.key = key;
    return tex;
  }
  function giveLifeTex(tex) {
    if (!tex) return;
    const key = tex.userData.key;
    let list = lifePool.get(key);
    if (!list) { list = []; lifePool.set(key, list); }
    if (list.length < FIELD_BUDGET.spareLifeTextures) { tex.image = null; list.push(tex); }
    else tex.dispose();
  }

  function setCol(s, name, arr) {
    if (s.ck[name] === arr) return;
    s.ck[name] = arr;
    s.mat.uniforms[name].value.setRGB(arr[0], arr[1], arr[2], THREE.SRGBColorSpace);
  }

  // ---- bind a bubble to a slot ----
  function bind(b) {
    if (active.length >= FIELD_BUDGET.maxSlots) return null;
    const s = free.pop() || (slots.length < FIELD_BUDGET.maxSlots ? makeSlot() : null);
    if (!s) return null;
    s.b = b; s.exit = null; s.exitAge = 0; s.seen = frameNo; s.seq = ++bindSeq;
    s.spot = 0; s.hover = 0; s.lifeRev = -1; s.lifeStale = 0;
    s.tint = parseCssRgb(b.tint || (b.spec && b.spec.tint));
    s.ck.uTint = null;
    setCol(s, 'uTint', s.tint);
    s.breathDur = cssSeconds(b.body, '--breath-dur', 4);
    s.breathDelay = cssSeconds(b.body, '--breath-delay', 0);
    s.url = b.look ? INCOG_PLAIN_SPRITE : ((b.spec && b.spec.sprite) || '');
    s.sprite = s.url ? spriteFor(s.url) : null;
    const u = s.mat.uniforms;
    // the label, from the shared atlas
    const cell = b.spec && b.spec.label && !b.look ? atlas.cellFor(b.spec.label) : null;
    if (cell) u.uLabel.value.set(cell[0], cell[1], cell[2], cell[3]);
    else u.uLabelA.value = 0;
    s.hasLabel = !!cell;
    s.life = null;
    pickFace(s);
    s.mesh.visible = true;
    active.push(s);
    byBubble.set(b, s);
    return s;
  }

  function releaseSlot(s) {
    if (s.lifeTex) { giveLifeTex(s.lifeTex); s.lifeTex = null; }
    s.life = null;
    s.mat.uniforms.uMap.value = null;
    s.mesh.visible = false;
    if (s.b && byBubble.get(s.b) === s) byBubble.delete(s.b);
    s.b = null; s.exit = null;
    free.push(s);
  }

  /** Choose the face: the living canvas when it is drawing and readable, else the sprite, else the CSS gradient. */
  function pickFace(s) {
    const b = s.b, u = s.mat.uniforms;
    const life = b.look ? null : lifeLookup(b.body);
    if (life && !dirtyUrls.has(s.url) && life.rev > 0) {
      if (s.life !== life) {
        if (s.lifeTex) giveLifeTex(s.lifeTex);
        const clean = cleanUrls.has(s.url) || isClean(life.canvas);
        if (clean) cleanUrls.add(s.url);
        if (!clean) { dirtyUrls.add(s.url); s.lifeTex = null; s.life = null; }
        else { s.life = life; s.lifeTex = takeLifeTex(life.canvas); s.lifeRev = -1; }
      }
      if (s.life) {
        u.uMap.value = s.lifeTex; u.uHasMap.value = 1; u.uGrad.value = 0;
        u.uFace.value = LOOK_GEOM.body * (life.halo ? LOOK_GEOM.halo : 1);
        return;
      }
    } else if (s.life && s.life !== life) {
      giveLifeTex(s.lifeTex); s.lifeTex = null; s.life = null;
    }
    const sp = s.sprite;
    u.uFace.value = LOOK_GEOM.body;
    if (sp && sp.ok && sp.tex) { u.uMap.value = sp.tex; u.uHasMap.value = 1; u.uGrad.value = 0; }
    else if (sp && sp.ok === null) { u.uMap.value = null; u.uHasMap.value = 0; u.uGrad.value = 0; }   // still loading: the body is empty, as on the page
    else { u.uMap.value = null; u.uHasMap.value = 0; u.uGrad.value = 1; }   // no sprite (or it failed): chaosField's own gradient
  }

  // ---- the per-frame draw ----
  const env = { t: 0, m: 1, frozen: false, held: false, breathDur: 4, breathDelay: 0, spot: 0, hover: 0 };

  function updateSlot(s, dtMs) {
    const b = s.b, u = s.mat.uniforms, look = s.look;
    if (!s.exit) {
      // the spotlight eases in and out (.cf-spotlight opacity 0.3 s)
      const spotOn = !!(b.spotEl && !(b.spotEl.classList && b.spotEl.classList.contains('cf-spotlight--out')));
      s.spot += ((spotOn ? 1 : 0) - s.spot) * Math.min(1, dtMs / 300);
      const hov = hoverCount(b) ? 1 : 0;
      s.hover += (hov - s.hover) * Math.min(1, dtMs / 200);
      env.breathDur = s.breathDur; env.breathDelay = s.breathDelay; env.spot = s.spot; env.hover = s.hover;
      bubbleLook(b, env, look);
      pickFace(s);
    } else {
      s.exitAge += dtMs;
      Object.assign(look, s.base);
      if (!exitLook(s.exit, s.exitAge, env.m, look)) return false;
    }
    // where it is: the field's px on the shell, facing the rig origin
    pxToAngles(b.x, b.y, view.w, view.h, _a);
    anglesToLocal(_a.az, _a.el, R, s.mesh.position);
    faceOrigin(_a.az, _a.el, s.mesh.rotation);
    const size = Math.max(1, b.size);
    const span = pxToMetres(size * LOOK_GEOM.span, view.w, view.h);
    s.mesh.scale.set(span, span, 1);
    s.mesh.renderOrder = FIELD_BUDGET.renderOrder + (b.channel ? 0.5 : 0) + (s.seq % 100000) * 1e-6;
    // the look, into the uniforms
    u.uSpan.value = LOOK_GEOM.span;
    u.uPx.value = 1 / size;
    u.uOpacity.value = look.opacity;
    u.uBody.value.set(look.bx, look.by);
    u.uSat.value = look.sat; u.uBright.value = look.bright; u.uHue.value = look.hue;
    u.uGlowA.value = look.glowA; u.uGlowW.value = look.glowPx / size;
    setCol(s, 'uGlow2', look.glow2); u.uGlow2A.value = look.glow2A; u.uGlow2W.value = look.glow2Px / size;
    u.uFuse.value = look.fuseFrac; u.uFuseA.value = look.fuseA; setCol(s, 'uFuseCol', look.fuseCol);
    u.uChan.value = look.chan; setCol(s, 'uChanCol', LOOK_COLORS.chan);
    setCol(s, 'uHalo', look.halo); u.uHaloA.value = look.haloA; u.uHaloR.value = look.haloR;
    u.uHaloStops.value.set(look.haloStops[0], look.haloStops[1], look.haloStops[2], look.haloStops[3]);
    setCol(s, 'uRingCol', LOOK_COLORS.shieldRing); u.uRingA.value = look.ringA;
    setCol(s, 'uSpotCol', LOOK_COLORS.spot); u.uSpotA.value = look.spotA; u.uSpotScale.value = look.spotScale;
    if (s.hasLabel) {
      // .cf-bubble-label 1.6rem, never under the legibility floor
      const fontPx = Math.max(LOOK_GEOM.labelPx, pxForDeg(LABEL_MIN_DEG, view.w, view.h));
      u.uLabelSize.value = (atlas.cellPxFor(fontPx) / size) * look.labelScale;
      u.uLabelA.value = look.labelA; setCol(s, 'uLabelCol', look.labelCol);
    } else u.uLabelA.value = 0;
    u.uHover.value = look.hover;
    return true;
  }

  function uploadLives() {
    // a living canvas is uploaded only when it redrew, a few a frame at most, oldest first round the ring
    lifeUploads = 0;
    const n = active.length;
    if (!n) return;
    for (let k = 0; k < n && lifeUploads < FIELD_BUDGET.lifeUploadsPerFrame; k++) {
      const s = active[(rr + k) % n];
      if (s.exit || !s.life || !s.lifeTex) continue;
      if (s.life.rev !== s.lifeRev) {
        s.lifeRev = s.life.rev;
        s.lifeTex.needsUpdate = true;
        lifeUploads++; lifeUploadsTotal++;
      }
    }
    rr = (rr + 1) % Math.max(1, n);
  }

  // ---- logos (Porn DVD, intrusive thoughts): a pooled quad each, drawn once ----
  const dvdSlots = [];
  const dvdBy = new Map();
  function dvdSlotFor(d) {
    let s = dvdBy.get(d);
    if (s) return s;
    s = dvdSlots.find((q) => !q.d);
    if (!s) {
      if (dvdSlots.length >= FIELD_BUDGET.dvdSlots) return null;
      const canvas = (createCanvas || pageCanvas)(512, 256);
      const tex = new THREE.CanvasTexture(canvas);
      if ('colorSpace' in tex && THREE.SRGBColorSpace) tex.colorSpace = THREE.SRGBColorSpace;
      const mat = new THREE.MeshBasicMaterial({ map: tex, transparent: true, depthTest: false, depthWrite: false, toneMapped: false });
      const mesh = new THREE.Mesh(geometry, mat);
      mesh.frustumCulled = false; mesh.renderOrder = FIELD_BUDGET.renderOrder + 0.9;
      root.add(mesh);
      s = { canvas, ctx: canvas.getContext('2d'), tex, mat, mesh, d: null, drawnAs: '' };
      dvdSlots.push(s);
    }
    s.d = d; s.drawnAs = '';
    dvdBy.set(d, s);
    return s;
  }
  function drawDvd(s, d) {
    const art = d.text ? null : spriteFor(DVD_ART);
    const want = d.text ? `t:${d.text}` : (art && art.ok ? 'img' : art && art.ok === null ? 'wait' : 't:📀 PORN DVD');
    if (want === s.drawnAs || want === 'wait') { s.mesh.visible = want !== 'wait'; return; }
    s.drawnAs = want;
    const c = s.ctx;
    c.clearRect(0, 0, 512, 256);
    if (want === 'img') {
      const img = art.tex.image;
      const iw = img.naturalWidth || img.width || 1, ih = img.naturalHeight || img.height || 1;
      const k = Math.min(512 / iw, 256 / ih);
      c.save(); c.shadowColor = 'rgba(255, 105, 180, 0.6)'; c.shadowBlur = 20;   // .cf-dvd drop-shadow
      c.drawImage(img, (512 - iw * k) / 2, (256 - ih * k) / 2, iw * k, ih * k); c.restore();
    } else {
      const text = want.slice(2);
      c.save(); c.font = `900 64px 'Segoe UI', system-ui, sans-serif`; c.textAlign = 'center'; c.textBaseline = 'middle';
      c.shadowColor = 'rgba(255, 105, 180, 0.9)'; c.shadowBlur = 24; c.fillStyle = '#ff8fc8';   // .cf-dvd--text
      let px = 64; while (px > 24 && c.measureText(text).width > 492) { px -= 4; c.font = `900 ${px}px 'Segoe UI', system-ui, sans-serif`; }
      c.fillText(text, 256, 128); c.restore();
    }
    s.tex.needsUpdate = true;
    s.mesh.visible = true;
  }
  function updateDvds() {
    const list = port ? port.dvds : null;
    for (const s of dvdSlots) s.keep = false;
    if (list) {
      for (const d of list) {
        const s = dvdSlotFor(d);
        if (!s) continue;
        s.keep = true;
        drawDvd(s, d);
        pxToAngles(d.x, d.y, view.w, view.h, _a);
        anglesToLocal(_a.az, _a.el, R * 0.998, s.mesh.position);
        faceOrigin(_a.az, _a.el, s.mesh.rotation);
        const wM = pxToMetres(d.w, view.w, view.h);
        s.mesh.scale.set(wM, wM * 0.5, 1);   // the 512 x 256 canvas holds the 190 x 90 box, letterboxed
        s.mat.color.setScalar(_dim.bright);
      }
    }
    for (const s of dvdSlots) {
      if (s.keep || !s.d) continue;
      dvdBy.delete(s.d); s.d = null; s.mesh.visible = false;
    }
  }

  function tick(dt) {
    if (!mounted) return;
    dt = Math.max(0, Math.min(0.1, dt || 0));
    t += dt; frameNo++;
    const dtMs = dt * 1000;
    const m = motion();
    const v = port ? port.view(_v) : view;
    if (v.w !== view.w || v.h !== view.h) { view = { w: v.w, h: v.h }; fx.resize(view.w, view.h); }
    env.t = t; env.m = m;
    env.frozen = !!(port && port.frozen);
    env.held = !!(port && port.held);

    // the field-wide filter: the held field (.cf-layer.cf-held) and a detonation's drain
    heldMix += ((env.held ? 1 : 0) - heldMix) * Math.min(1, dt / 0.3);
    if (dimLv && dimStart >= 0) dimAt((t - dimStart) * 1000, dimLv, _dim); else { _dim.sat = 1; _dim.bright = 1; }
    shared.uField.value.set(_dim.sat * (1 - 0.3 * heldMix), _dim.bright * (1 - 0.15 * heldMix));
    fx.setLight(_dim.bright * (1 - 0.15 * heldMix));

    // live bubbles: bind the new, mark the seen
    if (port) {
      for (const b of port.live) {
        let s = byBubble.get(b);
        if (!s) s = bind(b);
        if (s) s.seen = frameNo;
      }
    }
    // the ones that left the field this frame begin their way out
    for (let i = 0; i < active.length; i++) {
      const s = active[i];
      if (!s.exit && s.seen !== frameNo) {
        s.exit = exitKindOf(s.b);
        s.exitAge = 0;
        Object.assign(s.base, s.look);
        byBubble.delete(s.b);   // its living canvas keeps the last picture uploaded; no more uploads
      }
    }
    // draw every active slot; drop the ones whose exit is over
    for (let i = active.length - 1; i >= 0; i--) {
      const s = active[i];
      if (!updateSlot(s, dtMs)) { active.splice(i, 1); releaseSlot(s); }
    }
    uploadLives();
    atlas.flush();
    updateDvds();
    fx.frame(dt, port && port.fx && typeof port.fx.peek === 'function' ? port.fx.peek(_pk) : null, m);
    words.frame(dt, view, m);
  }

  function clearSlots() {
    for (let i = active.length - 1; i >= 0; i--) releaseSlot(active[i]);
    active.length = 0;
    byBubble.clear();
    for (const s of dvdSlots) { if (s.d) dvdBy.delete(s.d); s.d = null; s.mesh.visible = false; }
    fx.clear(); words.clear();
  }

  // ---- input: the shell as one ray target ----
  const ptrs = new Map();       // pointerId -> { hover, held, inside }
  let activePointer = null;
  const _inv = new THREE.Matrix4();
  const _ray = new THREE.Ray();
  const _lp = new THREE.Vector3();
  const _hitPoint = new THREE.Vector3();
  const _isect = { distance: 0, point: null, object: null, uv: null };
  function ptr(id) {
    let p = ptrs.get(id);
    if (!p) { p = { hover: null, held: null, inside: false }; ptrs.set(id, p); }
    return p;
  }
  function hoverCount(b) {
    for (const p of ptrs.values()) if (p.hover === b) return 1;
    return 0;
  }
  function anyHeld() {
    for (const p of ptrs.values()) if (p.held) return true;
    return false;
  }
  /** A world ray -> where it meets the shell, in field px (into out), or null. */
  // session.js updates the rig's world matrices after the frame listeners and before it casts the rays
  function rayToPx(ray, out) {
    _inv.copy(root.matrixWorld).invert();
    _ray.copy(ray).applyMatrix4(_inv);
    const o = _ray.origin, d = _ray.direction;
    const tt = raySphere(o.x, o.y, o.z, d.x, d.y, d.z, R);
    if (tt < 0) return null;
    _lp.set(o.x + d.x * tt, o.y + d.y * tt, o.z + d.z * tt);
    localToPx(_lp.x, _lp.y, _lp.z, view.w, view.h, out);
    out.t = tt;
    return out;
  }
  function pointToPx(point, out) {
    _inv.copy(root.matrixWorld).invert();
    _lp.copy(point).applyMatrix4(_inv);
    return localToPx(_lp.x, _lp.y, _lp.z, view.w, view.h, out);
  }

  const target = new THREE.Object3D();
  target.name = 'xr-field-target';
  _isect.object = target;
  // One analytic test per ray: a hit only over a bubble (DOM hit rules, plus Silk Touch reach), or anywhere
  // on the shell while a hold is captured (so the hold can see the ray leave its bubble).
  target.raycast = (raycaster, intersects) => {
    if (!mounted || !port || !view.w) return;
    const hit = rayToPx(raycaster.ray, _px);
    if (!hit) return;
    _flags.held = port.held; _flags.inputLocked = port.inputLocked;
    if (!anyHeld() && !pressTarget(port.live, hit.x, hit.y, port.phys, _flags)) return;
    const point = _hitPoint.copy(_lp).applyMatrix4(root.matrixWorld);   // session.js clones it before the next ray
    const distance = raycaster.ray.origin.distanceTo(point);
    if (distance < raycaster.near || distance > raycaster.far) return;
    _isect.distance = distance; _isect.point = point;
    intersects.push(_isect);
  };
  root.add(target);

  function onRay(evt) {
    if (!port || !evt) return false;
    const p = ptr(evt.pointerId);
    const at = evt.point ? pointToPx(evt.point, _at) : null;
    switch (evt.phase) {
      case 'hover': {
        if (!at) return false;
        if (activePointer == null || activePointer === evt.pointerId) { activePointer = evt.pointerId; port.setCursor(at.x, at.y); }
        if (p.held) {
          const over = overBubble(p.held, at.x, at.y);
          if (p.inside && !over) { const b = p.held; p.held = null; p.inside = false; port.release(b); }   // pointerleave
          else if (!p.inside && over) p.inside = true;
        }
        const top = topBubbleAt(port.live, at.x, at.y);
        if (top !== p.hover) { p.hover = top; if (top) port.enter(top); }   // pointerenter (the Brittle shatters)
        return false;
      }
      case 'down': {
        if (!at) return false;
        _flags.held = port.held; _flags.inputLocked = port.inputLocked;
        const hit = pressTarget(port.live, at.x, at.y, port.phys, _flags);
        if (!hit) return false;   // not on a bubble: the press goes on to the game's own routing
        activePointer = evt.pointerId;
        port.setCursor(at.x, at.y);
        port.press(hit.b, at.x, at.y);
        p.held = hit.b; p.inside = hit.direct;
        return true;              // handled: the page never sees this press (no double pop)
      }
      case 'up': {
        const b = p.held;
        p.held = null; p.inside = false;
        if (b && (!at || overBubble(b, at.x, at.y))) port.release(b);   // pointerup on the bubble
        return false;
      }
      case 'leave':
        p.hover = null;
        return false;
      default: return false;
    }
  }

  function onTap(type, d) {
    if (!mounted || !d) return;
    if (type === 'float') words.spawn(d.text, d.x, d.y, d.cls, view);
    else if (type === 'burst') fx.burst(d.x, d.y, d.kind, d.size, d.tint);
    else if (type === 'holdRing') fx.holdRing(d.x, d.y, d.size, d.how, d.t);
    else if (type === 'ripple') fx.ripple(d.x, d.y, d.r, d.lifeMs, d.sonar);
  }
  function onFeelEvt(e) {
    const d = e && e.detail;
    if (d && d.kind === 'detonate') { dimLv = dimLevels(motion()); dimStart = t; }
  }
  function onFieldEvt(e) {
    const d = e && e.detail;
    if (mounted && d && d.kind === 'emotes' && motion() > 0) fx.emotes(d.x, d.y, d.count);
  }

  function attachPort() {
    if (!port || !mounted) return;
    port.setDomShown(false);
    port.setCursorFromRay((xp) => {
      if (!xp || !xp.ray) return null;
      const c = rayToPx(xp.ray, _cur);
      if (c && xp.pointerId != null) activePointer = xp.pointerId;
      return c;
    });
    offTap = port.listen(onTap);
    const v0 = port.view(_v);
    view = { w: v0.w, h: v0.h };
    fx.resize(view.w, view.h);
  }
  function detachPort() {
    if (offTap) { try { offTap(); } catch (e) { /* ignore */ } offTap = null; }
    if (port) {
      for (const p of ptrs.values()) if (p.held) { const b = p.held; p.held = null; try { port.release(b); } catch (e) { /* ignore */ } }
      try { port.setCursorFromRay(null); } catch (e) { /* ignore */ }
      try { port.setDomShown(true); } catch (e) { /* ignore */ }
    }
    ptrs.clear();
    activePointer = null;
  }

  function setPort(next) {
    if (next === port) return;
    if (mounted) { detachPort(); clearSlots(); }
    port = next || null;
    if (mounted) attachPort();
  }

  function mount(into) {
    if (mounted) return;
    mounted = true;
    parent = into || xr.rigLocked;
    parent.add(root);
    root.visible = true;
    removeTarget = xr.addRayTarget({ object3D: target, onRay });
    if (win) { win.addEventListener('dtrh:feel', onFeelEvt); win.addEventListener('dtrh:field', onFieldEvt); }
    attachPort();
  }

  function unmount() {
    if (!mounted) return;
    detachPort();
    clearSlots();
    mounted = false;
    if (removeTarget) { try { removeTarget(); } catch (e) { /* ignore */ } removeTarget = null; }
    if (win) { win.removeEventListener('dtrh:feel', onFeelEvt); win.removeEventListener('dtrh:field', onFieldEvt); }
    if (parent) parent.remove(root);
    parent = null;
    // free every texture and material the presenter made
    for (const s of slots) { s.mat.dispose(); root.remove(s.mesh); }
    slots.length = 0; free.length = 0;
    for (const list of lifePool.values()) for (const tex of list) tex.dispose();
    lifePool.clear();
    for (const e of spriteTex.values()) if (e.tex) e.tex.dispose();
    spriteTex.clear();
    dirtyUrls.clear(); cleanUrls.clear();
    for (const s of dvdSlots) { s.tex.dispose(); s.mat.dispose(); root.remove(s.mesh); }
    dvdSlots.length = 0; dvdBy.clear();
    fx.dispose(); words.dispose(); atlas.dispose(); geometry.dispose();
    disposed = true;
  }

  function stats() {
    let visible = 0;
    for (const s of active) if (s.mesh.visible) visible++;
    let dvd = 0;
    for (const s of dvdSlots) if (s.mesh.visible) dvd++;
    return {
      slots: slots.length, active: active.length, live: byBubble.size, visible,
      drawCalls: visible + dvd + (fx.mesh.visible ? 1 : 0) + words.live,
      lifeUploads, lifeUploadsTotal, fxUploads: fx.uploads, wordUploads: words.uploads,
      spriteTextures: spriteTex.size, spareLifeTextures: [...lifePool.values()].reduce((a, l) => a + l.length, 0),
      lifeTextures: active.filter((s) => s.lifeTex).length,
      disposed,
    };
  }

  return { mount, unmount, tick, setPort, target, onRay, stats, root, get port() { return port; }, get mounted() { return mounted; } };
}

/**
 * Wire an xr session (engine/xr/session.js contract) to the live chaos field: mount on 'start', tick on
 * 'frame', unmount on 'end' (a new presenter each session, so nothing outlives the session).
 */
export function installXrField({ THREE, xr, onField = onChaosField, ...opts } = {}) {
  if (!xr || typeof xr.on !== 'function') return null;
  let port = null;
  let field = null;
  let offFrame = null;
  const offField = onField((p) => { port = p; if (field) field.setPort(p); });
  const onStart = () => {
    if (field) return;
    field = createXrField({ THREE, xr, port, ...opts });
    field.mount(xr.rigLocked);
    offFrame = xr.on('frame', (dt) => { if (field) field.tick(dt); });
  };
  const onEnd = () => {
    if (offFrame) { try { offFrame(); } catch (e) { /* ignore */ } offFrame = null; }
    if (field) { field.unmount(); field = null; }
  };
  const offStart = xr.on('start', onStart);
  const offEnd = xr.on('end', onEnd);
  if (xr.presenting) onStart();
  return {
    field: () => field,
    dispose() {
      onEnd();
      for (const off of [offField, offStart, offEnd]) { try { if (typeof off === 'function') off(); } catch (e) { /* ignore */ } }
    },
  };
}

let installed = null;
/** Loaded by chaosField.js when the page is not hosted: bring in three and the session, then wait for 'start'. */
export async function autoInstall() {
  if (installed) return installed;
  installed = (async () => {
    const [THREE, session] = await Promise.all([import('three'), import('../engine/xr/session.js')]);
    const xr = session && session.xr;
    if (!xr) return null;
    return installXrField({ THREE, xr });
  })().catch(() => null);
  return installed;
}
