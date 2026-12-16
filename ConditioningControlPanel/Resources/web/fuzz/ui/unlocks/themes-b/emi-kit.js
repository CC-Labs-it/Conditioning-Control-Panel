/* ui/unlocks/themes-b/emi-kit.js - EMI Takeover shared parts: the sprite (body, screen, face, picture slot), the
 * baked faces, the picture pool, bubbles. Used by the run-up swarm (emi-swarm.js) and the ending (emi-takeover.js). */
import { createFace } from '../../../../arcademy/emi/face.js';
import { FACE_CSS } from '../extras/emi-face.js';
import { EMI_BARKS } from '../../../data/content/emi-takeover.js';
import { LITE, frameRect } from '../../perf.js';
import { shopDoor } from '../../shop.js';
import * as T from '../../../sim/takeover.js';
import { santaSvg, SANTA_BOX } from '../extras/emi.js';   // lane DRESS (Christmas round 2): the same Santa hat on her copies

export const art = (name) => `assets/img/emi/${name}.png`;
export const SWAY = ['body-sway1', 'body-sway2', 'body-sway3', 'body-sway4'];
export const IDLE_FACES = ['0_0', '0_0', '^_^', 'o_o', '^_~'];
export const BAKED = ['0_0', '^_^', 'o_o', '-_-', '^_~', '>_<'];
export const PINK = '#FF69B4';
export const rand = (lo, hi) => lo + Math.random() * (hi - lo);
export const any = (list) => list[Math.floor(Math.random() * list.length)];

export const CSS = `
${FACE_CSS}
.et-box{position:absolute;inset:0;pointer-events:none;}
.et-emi{position:absolute;left:0;top:0;pointer-events:none;will-change:transform;}
.et-emi img{position:absolute;display:block;pointer-events:none;-webkit-user-drag:none;user-select:none;}
.et-b{inset:0;width:100%;height:100%;}
.et-s{position:absolute;left:34.46%;top:29.46%;width:41.68%;height:37.63%;overflow:hidden;border-radius:2px;}
.et-s>img{inset:0;width:100%;height:100%;}
.et-f{image-rendering:pixelated;}
.et-p{object-fit:cover;visibility:hidden;}
.et-s[data-pic] .et-p{visibility:visible;}
.et-s[data-pic] .et-f{visibility:hidden;}
.et-s[data-off] .et-f{visibility:hidden;}
.et-credit{position:absolute;left:50%;top:100%;transform:translateX(-50%);font:10px var(--font);color:#fff;text-shadow:0 0 2px #000,0 0 2px #000;white-space:nowrap;}
.et-bub{position:absolute;left:0;top:0;z-index:4;width:max-content;max-width:min(220px,64vw);padding:5px 9px;background:#fff;color:#111;border:1px solid #333;border-radius:9px;font:600 14px/1.2 var(--font);box-shadow:1px 2px 0 rgba(0,0,0,.25);pointer-events:none;}
.row.et-guest{cursor:default;}
.row.et-guest .et-who{font-size:11px;line-height:1;color:var(--ink-soft);}
.row.et-guest .cost{font-size:12px;}
.row.et-guest.et-own .et-who{font-weight:700;color:var(--stamp);}
.et-err{position:absolute;left:50%;top:0;transform:translateX(-50%);width:min(560px,calc(100% - 24px));color:#fff4df;font:14px/1.45 Consolas,"Cascadia Mono",Menlo,"DejaVu Sans Mono","Courier New",monospace;}
.et-err .eh{display:flex;align-items:center;justify-content:space-between;gap:12px;margin-bottom:6px;}
.et-err .eh img{position:static;height:40px;width:auto;}
.et-err .eh b{padding:2px 10px;background:#16110d;color:#ff8a8f;letter-spacing:2px;font-size:18px;}
.et-err .ln{min-height:1.45em;white-space:pre-wrap;}
.et-err .ln span{background:#16110d;padding:1px 6px;box-decoration-break:clone;-webkit-box-decoration-break:clone;}
@media (max-width:520px){.et-err{font-size:12.5px;}.et-err .eh img{height:32px;}}
.et-emi>img.et-santa{left:${SANTA_BOX.left.toFixed(3)}%;top:${SANTA_BOX.top.toFixed(3)}%;width:${SANTA_BOX.width.toFixed(3)}%;height:${SANTA_BOX.height.toFixed(3)}%;image-rendering:pixelated;opacity:0;transition:opacity .45s ease-out;}
.et-emi>img.et-santa[data-on]{opacity:1;}
`;

/* lane DRESS (Christmas round 2, 2026-12-16; owner's survey answer "Hat on the copies too"): EMI's copies in the themed scenes
 * (the swarm, the takeover, the UI takeover's small EMIs) wear the Santa hat exactly when EMI herself does. The hat is the
 * one emi.js draws (santaSvg, the CCP pixel hat) at the same spot on the same 859 x 869 sprite (SANTA_BOX). */
/** Does a copy of EMI wear the Santa hat? Never off season. With the desk EMI on the page: when her Santa hat is on (the
 *  player's own em_hat pick takes it off her, and so off every copy). With no desk EMI: yes, since in season she wears it
 *  until the player picks a hat. Pure: reads `desk.el.isConnected` and `desk.santaOn`. */
export function copiesWearSanta({ xmas = false, desk = null } = {}) {
  if (!xmas) return false;
  if (desk?.el?.isConnected) return !!desk.santaOn;
  return true;
}
let santaUrl = '';
/** The hat as an image url, built once (in season only: nothing calls this off season). */
export const santaSrc = () => (santaUrl ||= `data:image/svg+xml,${encodeURIComponent(santaSvg())}`);

/* ---- the art: pose pictures kept as blob urls (a pose swap never refetches), faces painted once and reused ---- */

export const poses = new Map();
export const pose = (name) => {
  if (!poses.has(name)) {
    poses.set(name, art(name));
    fetch(art(name)).then((r) => (r.ok ? r.blob() : null)).then((b) => { if (b) poses.set(name, URL.createObjectURL(b)); }).catch(() => {});
  }
  return poses.get(name);
};

/** The face she ends on: (● ◡ ●), drawn as shapes in her own pink so it never depends on a font. */
export function uncannyUrl(doc) {
  const c = doc.createElement('canvas');
  c.width = 152; c.height = 137;
  const g = c.getContext('2d');
  g.strokeStyle = g.fillStyle = PINK;
  g.lineWidth = 7; g.lineCap = 'round';
  for (const x of [50, 102]) { g.beginPath(); g.arc(x, 62, 15, 0, Math.PI * 2); g.fill(); }
  g.beginPath(); g.arc(76, 64, 16, Math.PI * 0.2, Math.PI * 0.8); g.stroke();
  g.beginPath(); g.arc(77, 68, 66, Math.PI - 0.42, Math.PI + 0.42); g.stroke();
  g.beginPath(); g.arc(75, 68, 66, -0.42, 0.42); g.stroke();
  return c.toDataURL('image/png');
}

export const faces = {};
export const sprites = new Set();
let facesAsked = false;
export function bakeFaces(doc) {
  if (facesAsked) return;
  facesAsked = true;
  const canvas = doc.createElement('canvas');
  const painter = createFace(canvas);
  const paint = () => {
    for (const f of BAKED) { painter.draw(f); faces[f] = canvas.toDataURL('image/png'); }
    faces.uncanny ||= uncannyUrl(doc);
    for (const s of sprites) { if (!s.el.isConnected) { sprites.delete(s); continue; } const f = s.face; s.face = ''; s.setFace(f); }
  };
  paint();
  painter.ready.then(paint);   // the bundled face font may land after the first paint
}

/** One EMI: the body picture, her screen with a face on it, and a picture slot over the face. */
export function sprite(doc, size, crisp = false, pictures = null) {
  const el = doc.createElement('div');
  el.className = 'et-emi';
  el.style.width = el.style.height = `${size}px`;
  const body = doc.createElement('img');
  body.className = 'et-b'; body.alt = ''; body.draggable = false;
  if (crisp) body.style.imageRendering = 'pixelated';
  body.src = pose('body-idle');
  const scr = doc.createElement('div');
  scr.className = 'et-s';
  const faceImg = doc.createElement('img');
  faceImg.className = 'et-f'; faceImg.alt = '';
  const picImg = doc.createElement('img');
  picImg.className = 'et-p'; picImg.alt = ''; picImg.referrerPolicy = 'strict-origin'; picImg.decoding = 'async';
  scr.append(faceImg, picImg);
  el.append(body, scr);
  let lease = null, santa = null;
  const s = {
    el, body, scr, face: '', poseName: 'body-idle', pic: null,
    setFace(name) { if (name === s.face || !faces[name]) return; s.face = name; faceImg.src = faces[name]; },
    setPose(name) { if (name === s.poseName) return; s.poseName = name; body.src = pose(name); },
    /** A picture url, a plain colour ('#...'), or null for the face. */
    show(what) {
      if (what === s.pic) return;
      s.pic = what;
      lease?.release(); lease = null;
      delete scr.dataset.pic;
      scr.style.background = '';
      if (!what) { picImg.removeAttribute('src'); return; }
      if (what[0] === '#') { scr.dataset.pic = '1'; scr.style.background = what; picImg.style.display = 'none'; return; }
      picImg.style.display = '';
      lease = pictures?.acquire({ url: what, kind: 'picture' });
      picImg.src = lease?.url || what;
      if (picImg.complete && picImg.naturalWidth) scr.dataset.pic = '1';
    },
    /** The screen switched off: no face, no picture. */
    dark(on) { if (on) { s.show(null); scr.dataset.off = '1'; } else delete scr.dataset.off; },
    /** lane DRESS: the Santa hat on or off (a 450 ms fade). Built on the first `true`, so off season there is none. */
    santa(on) {
      on = !!on;
      if (!santa) {
        if (!on) return;
        santa = doc.createElement('img');
        santa.className = 'et-santa'; santa.alt = ''; santa.draggable = false;
        santa.src = santaSrc();
        santa.toggleAttribute('data-on', true);   // a new copy arrives wearing it, no fade
        el.appendChild(santa);
        return;
      }
      santa.toggleAttribute('data-on', on);
    },
    get santaOn() { return !!santa?.hasAttribute('data-on'); },
    dispose() { s.show(null); sprites.delete(s); },
  };
  picImg.addEventListener('load', () => {
    if (s.pic && picImg.complete && picImg.naturalWidth && picImg.getAttribute('src') === (lease?.url || s.pic)) scr.dataset.pic = '1';
  });
  sprites.add(s);
  s.setFace('0_0');
  return s;
}

/** Where the takeover's main EMI takes over from the desk EMI (ui/unlocks/extras/emi.js), or null when there is none.
 *  Pure: reads `el.isConnected`, `pos {x, y, s}`, `size`, `napping`, `blocking`, `home()` and `hat.textContent`.
 *  She stands where the player sees her at the size she shows; asleep on the counter or standing on a shop row she is
 *  away from her spot for a moment, so the main EMI takes her home spot at her normal size instead. */
export function deskHandoff(desk) {
  if (!desk?.el?.isConnected) return null;
  const s = Number.isFinite(desk.pos?.s) && desk.pos.s > 0 ? desk.pos.s : 1;
  const away = !!(desk.napping || desk.blocking);
  const at = away ? desk.home() : desk.pos;
  return {
    x: Number(at?.x) || 0,
    y: Number(at?.y) || 0,
    size: Math.max(1, Math.round(desk.size * (away ? 1 : s))),
    hat: desk.hat?.textContent || '',
  };
}

export function controlsRect(doc, pad = 10) {
  const r = doc.getElementById('game-controls')?.getBoundingClientRect();
  return r && r.width ? { x: r.left - pad, y: r.top - pad, w: r.width + pad * 2, h: r.height + pad * 2 } : null;
}

/** A display draw uses today's source and its full rotation. Extra EMIs keep their faces when every photo is in use. */
export function emiPicture(ctx, group, previous, occupied) {
  if (ctx.pick('f3') === 'blind' || ctx.pictures.source === 'none') {
    const free = tilesOf(ctx).filter(tile => !occupied.includes(tile));
    const alternatives = free.filter(tile => tile !== previous);
    return any(alternatives.length ? alternatives : free) || null;
  }
  return ctx.pictures.dealStill({
    group, previousUrl: previous && !previous.startsWith('#') ? previous : null,
    exclude: occupied.filter(url => url && !url.startsWith('#')), allowScrolller: true,
  })?.url || null;
}

// A handful of neighbours share each channel. New copies join the existing broadcasts.
export const HIVE_CHANNELS = 3;
export const hiveChannel = index => Math.floor(index / 3) % HIVE_CHANNELS;
export function hivePictures(ctx, previous, channels) {
  const picks = [];
  for (let i = 0; i < channels; i++) {
    const group = 'emi-hive-' + i;
    let url = emiPicture(ctx, group, previous[i], picks);
    if (!url && previous[i]) url = emiPicture(ctx, group, null, picks);
    picks.push(url || picks.find(pic => pic && pic !== previous[i]) || picks[0] || null);
  }
  // The last available still can belong to its old channel. Trade with another channel when both can change.
  for (let i = 0; i < picks.length; i++) {
    if (!picks[i] || picks[i] !== previous[i]) continue;
    const j = picks.findIndex((pic, index) => pic && pic !== picks[i] && previous[index] !== picks[i]);
    if (j >= 0) [picks[i], picks[j]] = [picks[j], picks[i]];
  }
  return picks;
}
/* Her screen's plain colour tiles (no pictures): the run's own palette. EMI is on every route now, so no fixed goon amber;
 * on a goon run p.a is that amber, so the goon tiles are unchanged. */
export const tilesOf = (ctx) => { const p = ctx.palette(); return [...new Set([p.a, p.b, '#fff4df'].filter((c) => /^#/.test(c || '')))]; };

/** A bubble over an EMI. Text only: nothing here is ever spoken. */
export function bubble(ctx, parent, text) {
  const el = parent.ownerDocument.createElement('div');
  el.className = 'et-bub';
  el.textContent = text;
  parent.appendChild(el);
  ctx.anim(el, [{ opacity: 0 }, { opacity: 1 }], { duration: 250, fill: 'both' });
  return { el, w: el.offsetWidth, h: el.offsetHeight, until: 0 };
}
export function placeBubble(b, x, y, size, W) {
  const bx = Math.max(4, Math.min(W - b.w - 4, x + size / 2 - b.w / 2));
  const by = y - b.h - 6 < 4 ? y + size + 6 : y - b.h - 6;
  b.el.style.transform = `translate(${bx.toFixed(1)}px,${by.toFixed(1)}px)`;
}
