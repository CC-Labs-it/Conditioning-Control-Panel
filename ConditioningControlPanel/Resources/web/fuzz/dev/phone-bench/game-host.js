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
  if (!bench || typeof bench.attach !== 'function') return;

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

  /* What the bench reads from inside the game: the game's own modules (same urls, so the same instances main.js uses). */
  var base = document.baseURI;
  window.__benchGame = {
    perf: function () {
      return Promise.all([import(new URL('ui/perf.js', base).href), import(new URL('ui/edition.js', base).href)]).then(function (m) {
        var p = m[0], e = m[1], ed = e.editionState();
        return { lite: p.LITE, caps: p.CAPS, tablet: p.TABLET, shell: !!p.PHONE_SHELL, budget: Object.assign({}, p.BUDGET || {}), heat: Object.assign({}, p.HEAT), edition: ed.edition, platform: ed.platform, hosted: ed.hosted, phoneCaps: !!e.phoneCaps(window, ed) };
      });
    },
  };
})();
