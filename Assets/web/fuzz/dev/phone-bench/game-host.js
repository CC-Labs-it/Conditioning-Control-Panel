/* dev/phone-bench/game-host.js - the game side of the phone bench (2026-11-29). DEV ONLY. A classic script that the
 * staged game copy (fuzz/<bench>.html, written by the stage script) loads in its head, before main.js.
 *
 * Framed by the bench page on the same origin, it hands the game a host through the transport bridge.js already reads
 * (window.chrome.webview, as the CCP app and the capture rigs do), so the bench answers init, the picture requests and
 * the settings the way the website host does (CONTRACT.md 3.2). Opened on its own, or framed by anything that is not the
 * bench, it does nothing at all and the copy is the bare page: the small edition, as every unhosted page off localhost.
 * It never changes what the game does for a player: the game files are untouched and the live site has no copy page. */
(function () {
  'use strict';
  var bench = null;
  try { bench = window.parent !== window && window.parent.__tcBench; } catch (e) { bench = null; }
  var framed = !!bench && typeof bench.attach === 'function';
  /* The crash probe (2026-11-29, handoff-1129/tc-phone-cockpit/CRASH-BRIEF.md): installed before main.js so it sees
   * every ResizeObserver and every zoom write the game makes. A headless proof sets window.__tcProbeForce first. */
  if (framed || window.__tcProbeForce) { try { window.__tcProbe = installProbe(window); } catch (e) { console.error('[bench probe]', e); } }
  if (!framed) return;

  var listeners = [];
  /* Frames arrive as objects of the bench's window: copied into this window first, then handed over a tick later, the
   * way a real transport delivers them. */
  function deliver(frame) {
    var copy;
    try { copy = JSON.parse(JSON.stringify(frame)); } catch (e) { return; }
    Promise.resolve().then(function () {
      for (var i = 0; i < listeners.length; i++) { try { listeners[i]({ data: copy }); } catch (e) { console.error('[bench host]', e); } }
    });
  }
  var link = bench.attach(window, deliver);
  var webview = {
    postMessage: function (frame) {
      var f = frame;
      if (typeof f === 'string') { try { f = JSON.parse(f); } catch (e) { return; } }
      try { link.fromGame(JSON.parse(JSON.stringify(f))); } catch (e) { /* the bench went away */ }
    },
    addEventListener: function (type, fn) { if (type === 'message' && listeners.indexOf(fn) < 0) listeners.push(fn); },
    removeEventListener: function (type, fn) { var i = listeners.indexOf(fn); if (i >= 0) listeners.splice(i, 1); },
  };
  if (!window.chrome) window.chrome = {};
  window.chrome.webview = webview;

  /* The Scrolller source from the start (the rig shim's rule): set the moment main.js publishes window.fuzz. */
  var fz;
  Object.defineProperty(window, 'fuzz', {
    configurable: true, enumerable: true,
    get: function () { return fz; },
    set: function (v) {
      fz = v;
      try { if (v && v.engine && v.engine.pictures && v.engine.pictures.source !== 'scrolller') v.engine.pictures.setSource('scrolller'); } catch (e) { console.error('[bench host] source', e); }
      link.fuzzUp && link.fuzzUp();
    },
  });
  /* The picture card opens on every visit: its Scrolller choice is pressed for the player, once. */
  /* The card can ignore a press while it is still arriving, so the choice is pressed every half second for as long as
   * an enabled Scrolller button is on the page, up to two minutes. Once pressed the button disables itself (checking)
   * and the card closes; nothing else on the page carries data-pick="signin". */
  var poll = 0;
  function press() {
    var b = document.querySelector('[data-pick="signin"]');
    if (b && !b.disabled && b.isConnected) b.click();
  }
  document.addEventListener('DOMContentLoaded', function () {
    poll = setInterval(press, 500);
    setTimeout(function () { clearInterval(poll); }, 120000);
  });
  window.__benchStopPress = function () { clearInterval(poll); };

  /* What the bench reads from inside the game: the game's own modules (same urls, so the same instances main.js uses). */  var base = document.baseURI;
  window.__benchGame = {
    /* The speedrun (bench.js speed bar): the game's own economy module, imported in this window so it is the very
       instance main.js uses (a module imported from the bench page would be another copy with its own edition keys). */
    economy: function () { return import(new URL('sim/economy.js', base).href); },
    perf: function () {
      return Promise.all([import(new URL('ui/perf.js', base).href), import(new URL('ui/edition.js', base).href)]).then(function (m) {
        var p = m[0], e = m[1], ed = e.editionState();
        return { lite: p.LITE, caps: p.CAPS, tablet: p.TABLET, shell: !!p.PHONE_SHELL, budget: Object.assign({}, p.BUDGET || {}), heat: Object.assign({}, p.HEAT), edition: ed.edition, platform: ed.platform, hosted: ed.hosted, phoneCaps: !!e.phoneCaps(window, ed) };
      });
    },
  };

  /* ---- the crash probe: what was happening, second by second, when a tab died ----
   * Counts ResizeObserver callbacks (by observed element) and inline zoom writes and changes (by element), the longest
   * frame gap, every change of a cockpit object's data-phone-state, and errors. sample() answers the last second and
   * starts the next one, so it has ONE caller (the bench's measure loop, or a headless proof). */
  function installProbe(w) {
    var d = w.document, perf = w.performance;
    var sec = { ro: 0, roTop: {}, zw: 0, zc: 0, zcTop: {}, gap: 0 };
    var all = { ro: 0, zw: 0, zc: 0, gap: 0, errors: 0 };
    var zMin = Infinity, zMax = 0, lastErr = '', lastEv = '', events = [], lastFrame = 0;
    var bump = function (m, k) { m[k] = (m[k] || 0) + 1; };
    var top = function (m) { var k = Object.keys(m).sort(function (a, b) { return m[b] - m[a]; }); return k.slice(0, 2).map(function (x) { return x + '*' + m[x]; }).join(' '); };
    function nameOf(el) {
      if (!el || el.nodeType !== 1) return '?';
      var own = el.closest && el.closest('[data-fz-owner]');
      var tag = el.id ? '#' + el.id : el.tagName.toLowerCase() + (el.classList && el.classList[0] ? '.' + el.classList[0] : '');
      return (own ? own.getAttribute('data-fz-owner') + ':' : '') + tag;
    }
    var RO = w.ResizeObserver;
    if (RO) {
      var Counted = function (cb) {
        return new RO(function (entries, obs) {
          sec.ro++; all.ro++;
          for (var i = 0; i < entries.length && i < 4; i++) bump(sec.roTop, nameOf(entries[i].target));
          return cb.call(this, entries, obs);
        });
      };
      Counted.prototype = RO.prototype;
      w.ResizeObserver = Counted;
    }
    // the zoom accessor sits on a different prototype per engine (WebKit: CSSStyleProperties); find it on the chain
    var P = d.documentElement && d.documentElement.style ? Object.getPrototypeOf(d.documentElement.style)
      : (w.CSSStyleProperties || w.CSSStyleDeclaration || {}).prototype || null, zd = null;
    while (P && !(zd = Object.getOwnPropertyDescriptor(P, 'zoom'))) P = Object.getPrototypeOf(P);
    if (zd && zd.set && zd.configurable) {
      Object.defineProperty(P, 'zoom', { configurable: true, enumerable: zd.enumerable, get: zd.get,
        set: function (v) { sec.zw++; all.zw++; return zd.set.call(this, v); } });
    }
    var lastZoom = new WeakMap();
    function watch() {
      var mo = new w.MutationObserver(function (recs) {
        for (var i = 0; i < recs.length; i++) {
          var r = recs[i], el = r.target;
          if (r.attributeName === 'data-phone-state') {
            var st = el.getAttribute('data-phone-state');
            lastEv = nameOf(el).split(':')[0] + '>' + st;
            events.push([Math.round(perf.now()), lastEv]); if (events.length > 200) events.shift();
            continue;
          }
          var z = el.style && el.style.zoom;
          if ((lastZoom.get(el) || '') === (z || '')) continue;
          lastZoom.set(el, z || '');
          sec.zc++; all.zc++; bump(sec.zcTop, nameOf(el));
          var n = parseFloat(z); if (n > 0) { if (n < zMin) zMin = n; if (n > zMax) zMax = n; }
        }
      });
      mo.observe(d.documentElement, { subtree: true, attributes: true, attributeFilter: ['style', 'data-phone-state'] });
    }
    if (d.documentElement) watch(); else d.addEventListener('readystatechange', watch, { once: true });
    var tick = function (t) { if (lastFrame) { var g = t - lastFrame; if (g > sec.gap) sec.gap = g; if (g > all.gap) all.gap = g; } lastFrame = t; w.requestAnimationFrame(tick); };
    w.requestAnimationFrame(tick);
    var err = function (m) { all.errors++; lastErr = String(m || '?').slice(0, 120); };
    w.addEventListener('error', function (e) { err(e.message || (e.target && e.target.tagName ? 'load ' + e.target.tagName : 'error')); }, true);
    w.addEventListener('unhandledrejection', function (e) { err('rejection ' + (e.reason && e.reason.message || e.reason)); });
    function sample() {
      var cs = d.getElementsByTagName('canvas'), shown = 0, px = 0, pxAll = 0, big = 0;
      for (var i = 0; i < cs.length; i++) {
        var c = cs[i], a = c.width * c.height; pxAll += a; if (a > big) big = a;
        if (c.hasAttribute('data-seat-off')) continue;
        var b = c.getBoundingClientRect(); if (b.width > 0 && b.height > 0) { shown++; px += a; }
      }
      var anims = 0; try { anims = d.getAnimations().filter(function (a) { return a.playState === 'running'; }).length; } catch (e) { anims = -1; }
      var vids = 0, vs = d.getElementsByTagName('video'); for (var j = 0; j < vs.length; j++) if (!vs[j].paused) vids++;
      var open = ''; try { var st = w.fuzz && w.fuzz.ui && w.fuzz.ui.cockpit && w.fuzz.ui.cockpit.stats; open = st && st.open || ''; } catch (e) { open = '?'; }
      var out = { t: Math.round(perf.now() / 100) / 10, ev: lastEv, open: open, cards: d.querySelectorAll('#cards .backdrop:not([hidden])').length,
        cv: shown + '/' + cs.length, mpx: Math.round(px / 1e4) / 100, mpxAll: Math.round(pxAll / 1e4) / 100, bigMpx: Math.round(big / 1e4) / 100,
        anims: anims, vids: vids, nodes: d.getElementsByTagName('*').length, gap: Math.round(sec.gap), ro: sec.ro, roTop: top(sec.roTop),
        zw: sec.zw, zc: sec.zc, zcTop: top(sec.zcTop), zoom: zMax ? [Math.round(zMin * 1000) / 1000, Math.round(zMax * 1000) / 1000] : null, err: lastErr };
      sec = { ro: 0, roTop: {}, zw: 0, zc: 0, zcTop: {}, gap: 0 };
      return out;
    }
    return { sample: sample, all: all, events: events };
  }
})();
