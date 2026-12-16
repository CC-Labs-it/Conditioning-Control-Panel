// dev/hectic-perf-switches.js - suspects that dev/hectic-perf.mjs can turn off in the page, one per extra window. DEV ONLY.
// Each `on` is the text of a page function taking `undo(fn)`; it returns a short note (a count) for the report. Nothing
// here edits a game file: a switch hides, pauses or wraps what is already on the page, and its undo puts it back.
//   node dev/hectic-perf.mjs late-mash raf-half,anims-paused,no-filters
const css = (text) => `(undo) => { const s = document.createElement('style'); s.textContent = ${JSON.stringify(text)}; document.head.appendChild(s); undo(() => s.remove()); return 1; }`;
const hide = (selector, how = 'display:none!important') => `(undo) => { const els = [...document.querySelectorAll(${JSON.stringify(selector)})]; const s = document.createElement('style'); s.textContent = ${JSON.stringify(selector + '{' + how + '}')}; document.head.appendChild(s); undo(() => s.remove()); return els.length; }`;
const noHas = (pick) => `(undo) => { const pick = ${pick}; const gone = []; const walk = (rules, sheet) => { for (let i = rules.length - 1; i >= 0; i--) { const r = rules[i]; if (r.cssRules && r.cssRules.length && !r.selectorText) { walk(r.cssRules, r); continue; } if (r.selectorText && r.selectorText.includes(':has(') && pick(r.selectorText)) { gone.push([sheet, i, r.cssText]); sheet.deleteRule(i); } } };
  for (const sh of document.styleSheets) { try { walk(sh.cssRules, sh); } catch (e) {} }
  undo(() => { for (const [sheet, i, text] of gone.reverse()) { try { sheet.insertRule(text, Math.min(i, sheet.cssRules.length)); } catch (e) {} } }); return gone.length + ' rules: ' + gone.map((g) => g[2].split('{')[0].trim()).join(' | ').slice(0, 2400); }`;

export const SWITCHES = {
  /* ---- the frame loop ---- */
  'raf-half': { what: 'every requestAnimationFrame callback of the game runs on every second frame',
    on: `(undo) => { const orig = window.requestAnimationFrame; let n = 0; window.requestAnimationFrame = function (cb) { return orig.call(window, function wrap(t) { if (cb.name === 'tick' || (++n % 2)) return cb.name === 'tick' ? cb(t) : orig.call(window, wrap); cb(t); }); }; undo(() => { window.requestAnimationFrame = orig; }); return 1; }` },
  'engine-stopped': { what: 'engine.step does nothing (no unlock frame callback, timer or tick runs): the price of all game script per frame',
    on: `(undo) => { const e = window.fuzz.engine; const step = e.step; e.step = () => {}; undo(() => { e.step = step; }); return e.scopes.size; }` },

  /* ---- animations ---- */
  'anims-paused': { what: 'every running CSS or WAAPI animation paused',
    on: `(undo) => { const a = document.getAnimations().filter((x) => x.playState === 'running'); a.forEach((x) => x.pause()); undo(() => a.forEach((x) => { try { x.play(); } catch (e) {} })); return a.length; }` },
  'loops-paused': { what: 'every endless CSS or WAAPI loop paused (one-shot tweens keep running)',
    on: `(undo) => { const a = document.getAnimations().filter((x) => x.playState === 'running' && x.effect && x.effect.getComputedTiming().iterations === Infinity); a.forEach((x) => x.pause()); undo(() => a.forEach((x) => { try { x.play(); } catch (e) {} })); return a.length; }` },
  'no-waapi': { what: 'element.animate() makes an already finished animation (the price of spawning one-shot tweens)',
    on: `(undo) => { const orig = Element.prototype.animate; Element.prototype.animate = function (k, o) { const a = orig.call(this, k, o); try { if (!(o && o.iterations === Infinity)) a.finish(); } catch (e) {} return a; }; undo(() => { Element.prototype.animate = orig; }); return 1; }` },

  /* ---- style ---- */
  'no-has': { what: 'every style rule whose selector uses :has() removed (the page may shift a little: this is a price tag, not a fix)',
    on: `(undo) => { const gone = []; const walk = (rules, sheet) => { for (let i = rules.length - 1; i >= 0; i--) { const r = rules[i]; if (r.cssRules && r.cssRules.length && !r.selectorText) { walk(r.cssRules, r); continue; } if (r.selectorText && r.selectorText.includes(':has(')) { gone.push([sheet, i, r.cssText]); sheet.deleteRule(i); } } };
      for (const sh of document.styleSheets) { try { walk(sh.cssRules, sh); } catch (e) {} }
      undo(() => { for (const [sheet, i, text] of gone.reverse()) { try { sheet.insertRule(text, Math.min(i, sheet.cssRules.length)); } catch (e) {} } }); return gone.length + ' rules: ' + gone.map((g) => g[2].split('{')[0].trim()).join(' | ').slice(0, 2400); }` },
  'no-has-body': { what: 'only the :has() rules anchored on body removed (every DOM change anywhere on the page re-tests those)', on: noHas(`(t) => t.includes('body:has(')`) },
  'no-has-rest': { what: 'only the :has() rules NOT anchored on body removed (#world, #stage, #counter)', on: noHas(`(t) => !t.includes('body:has(')`) },
  'rect-cache': { what: 'getBoundingClientRect answers from a per-frame cache: at most one forced style and layout pass per element per frame (what batching the reads would buy)',
    on: `(undo) => { const P = Element.prototype, orig = P.getBoundingClientRect; let epoch = 0, cache = new WeakMap(); const raf = window.requestAnimationFrame.bind(window); let live = true; const beat = () => { epoch++; if (live) raf(beat); }; raf(beat);
      P.getBoundingClientRect = function () { const c = cache.get(this); if (c && c.e === epoch) return c.r; const r = orig.call(this); cache.set(this, { e: epoch, r }); return r; };
      undo(() => { live = false; P.getBoundingClientRect = orig; }); return 1; }` },
  'rect-stale': { what: 'getBoundingClientRect answers from a cache kept for 250 ms (the price of every geometry read in loops and timers)',
    on: `(undo) => { const P = Element.prototype, orig = P.getBoundingClientRect; const cache = new WeakMap();
      P.getBoundingClientRect = function () { const t = performance.now(); const c = cache.get(this); if (c && t - c.t < 250) return c.r; const r = orig.call(this); cache.set(this, { t, r }); return r; };
      undo(() => { P.getBoundingClientRect = orig; }); return 1; }` },

  /* ---- paint and compositing ---- */
  'no-filters': { what: 'no filter, backdrop-filter, box-shadow or text-shadow anywhere',
    on: css('*,*::before,*::after{filter:none!important;backdrop-filter:none!important;-webkit-backdrop-filter:none!important;box-shadow:none!important;text-shadow:none!important}') },
  'no-backdrop': { what: 'no backdrop-filter anywhere', on: css('*,*::before,*::after{backdrop-filter:none!important;-webkit-backdrop-filter:none!important}') },
  'no-filter': { what: 'no CSS filter anywhere (shadows kept)', on: css('*,*::before,*::after{filter:none!important}') },
  'no-shadows': { what: 'no box-shadow or text-shadow', on: css('*,*::before,*::after{box-shadow:none!important;text-shadow:none!important}') },
  'no-blend': { what: 'no mix-blend-mode and no mask', on: css('*,*::before,*::after{mix-blend-mode:normal!important;mask-image:none!important;-webkit-mask-image:none!important}') },
  'no-will-change': { what: 'will-change removed everywhere', on: css('*,*::before,*::after{will-change:auto!important}') },

  /* ---- surfaces ---- */
  'canvases-hidden': { what: 'every canvas hidden (their painters still run)', on: hide('canvas', 'visibility:hidden!important') },
  'canvas-noop': { what: 'every 2D canvas drawing call is a no-op and every WebGL draw call is skipped (the painters still run their maths)',
    on: `(undo) => { const P = CanvasRenderingContext2D.prototype, names = ['clearRect', 'fillRect', 'strokeRect', 'fillText', 'strokeText', 'drawImage', 'putImageData', 'fill', 'stroke']; const keep = {}; for (const n of names) { keep[n] = P[n]; P[n] = function () {}; }
      const G = [window.WebGLRenderingContext, window.WebGL2RenderingContext].filter(Boolean).map((C) => C.prototype), gk = []; for (const g of G) for (const n of ['drawArrays', 'drawElements', 'clear']) { gk.push([g, n, g[n]]); g[n] = function () {}; }
      undo(() => { for (const n of names) P[n] = keep[n]; for (const [g, n, f] of gk) g[n] = f; }); return document.querySelectorAll('canvas').length; }` },
  'canvas-dpr1': { what: 'window.devicePixelRatio reads 1, so every painter that sizes its canvas on the fly draws a third of the pixels (2x) or less',
    on: `(undo) => { const d = Object.getOwnPropertyDescriptor(window, 'devicePixelRatio'); Object.defineProperty(window, 'devicePixelRatio', { configurable: true, get: () => 1 }); undo(() => { if (d) Object.defineProperty(window, 'devicePixelRatio', d); else delete window.devicePixelRatio; }); return 1; }` },
  'no-canvas-shadow': { what: 'shadowBlur on a 2D canvas stays 0',
    on: `(undo) => { const P = CanvasRenderingContext2D.prototype, d = Object.getOwnPropertyDescriptor(P, 'shadowBlur'); Object.defineProperty(P, 'shadowBlur', { configurable: true, get() { return 0; }, set() {} }); undo(() => Object.defineProperty(P, 'shadowBlur', d)); return 1; }` },
  'no-canvas-text': { what: 'fillText and strokeText on a 2D canvas draw nothing (measureText still runs)',
    on: `(undo) => { const P = CanvasRenderingContext2D.prototype, f = P.fillText, s = P.strokeText; P.fillText = function () {}; P.strokeText = function () {}; undo(() => { P.fillText = f; P.strokeText = s; }); return 1; }` },
  'trail-canvas-small': { what: 'the cursor trail canvas is clipped to a 300 px box round the main button by CSS (its painter still fills the whole backing store: the price of the layer, not of the paint)',
    on: `(undo) => { const c = document.querySelector('canvas[data-cursor-trail]'); if (!c) return 'no trail canvas'; const r = document.getElementById('btn').getBoundingClientRect(); const cx = r.x + r.width / 2, cy = r.y + r.height / 2; const before = c.style.clipPath; c.style.clipPath = 'inset(' + Math.max(0, cy - 150) + 'px ' + Math.max(0, innerWidth - cx - 150) + 'px ' + Math.max(0, innerHeight - cy - 150) + 'px ' + Math.max(0, cx - 150) + 'px)'; undo(() => { c.style.clipPath = before; }); return 1; }` },
  'spiral-hidden': { what: 'the Loom spiral canvases hidden', on: hide('#spiral, .spiral, canvas.fz-spiral, [data-fz-spiral]') },
  'videos-paused': { what: 'every video paused',
    on: `(undo) => { const v = [...document.querySelectorAll('video')].filter((x) => !x.paused); v.forEach((x) => x.pause()); undo(() => v.forEach((x) => x.play().catch(() => {}))); return v.length; }` },
  'pictures-hidden': { what: 'every Scrolller picture and video hidden (visibility)',
    on: `(undo) => { const els = [...document.querySelectorAll('img, video')].filter((i) => /scrolller/.test(i.currentSrc || i.src || '')); els.forEach((i) => { i.style.visibility = 'hidden'; }); undo(() => els.forEach((i) => { i.style.visibility = ''; })); return els.length; }` },

  /* ---- the tap ---- */
  'floats-hidden': { what: 'tap floats (.fl) hidden', on: hide('.fl') },
  'big-boxes-hidden': { what: 'every box as big as the screen or bigger, other than the page frame and the spiral, hidden',
    on: `(undo) => { const els = [...document.querySelectorAll('body *')].filter((el) => (el.offsetWidth || 0) * (el.offsetHeight || 0) >= innerWidth * innerHeight * 0.9 && !el.querySelector('#btn, #counter, #shop, .dk') && !/^(world|stage|app|cards|l-screens|l-side|l-over|ck-ups|ck-strip)$/.test(el.id) && !el.matches('canvas.on')); els.forEach((el) => { el.dataset.hpVis = el.style.visibility; el.style.visibility = 'hidden'; }); undo(() => els.forEach((el) => { el.style.visibility = el.dataset.hpVis || ''; delete el.dataset.hpVis; })); return els.length; }` },

  /* ---- the cockpit ---- */
  'cockpit-objects-hidden': { what: 'every cockpit object (props, tags, opened toys) hidden', on: hide('.dk[data-phone-state]', 'visibility:hidden!important') },
  'shop-hidden': { what: 'the shop and its rows hidden', on: hide('#shop', 'visibility:hidden!important') },
  'stage-hidden': { what: 'the stage (small buys cast) hidden', on: hide('#stage') },
};
