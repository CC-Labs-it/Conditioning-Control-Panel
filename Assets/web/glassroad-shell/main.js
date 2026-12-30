'use strict';

// The Linux Electron 3D game shell (Racing Thoughts and every GAME_PAGES game; the folder keeps its glassroad-shell name).
// The first stdin line is {type:'launch', url: WebAssetServer.Url(...), relay?}. Later lines
// are page frames or focus/reload/close commands. stdout is reserved for protocol frames.
// EOF closes the window.
const path = require('node:path');
const ROOM = 'glassroad-room.cclabs-race.workers.dev';
const MAX_LINE = 64 * 1024;
const RACE_ORIGIN = 'ccp-race://game';
// WPF's media host (RaceShellProtocol.MediaOrigin): the app's library files and its own Scrolller copies, served from
// the asset server's /ccp.assets/ under the run's token. The page never reaches scrolller.com itself.
const MEDIA_HOST = 'ccp.assets';
// Server paths https://ccp.assets passes through unchanged (RaceShellProtocol.MediaPaths); any other path is /ccp.assets/<path>.
const MEDIA_PATHS = ['/ccp.race-folder/', '/ccp.race-scrolller/', '/ccp.race-atlas/', '/ccp.media-atlas/', '/ccp.expo/', '/ccp.tc-folder/'];
// The pages this shell runs (GameWindow.GameShellGames on the host), each with its own persistent profile so page storage
// survives between sessions as on the in-process view. Racing Thoughts keeps WPF's browser_data_glassroad-shaped profile.
const GAME_PAGES = new Map([
  ['/glassroad/index.html', 'persist:glassroad-race'],
  ['/dtrh/index.html', 'persist:ccp-dtrh'],
  ['/backroom/index.html', 'persist:ccp-backroom'],
  ['/backroom/stations/breakout/play.html', 'persist:ccp-breakout'],
  ['/piecebypiece/index.html', 'persist:ccp-piecebypiece'],
  ['/prizecounter/index.html', 'persist:ccp-prizecounter'],
  ['/fuzz/index.html', 'persist:ccp-fuzz'],
  ['/dressing/room/index.html', 'persist:ccp-dressing'],
]);
// The Scrolller relay listener's relayed media (ScrolllerRelay.PathPrefix; its token rides in the path).
const RELAY_PATH = '/scrolller-media/';

function raceOrigin(u) { return u.protocol === 'ccp-race:' && u.host === 'game' && !u.username && !u.password; }
function mediaHost(u) { return u.protocol === 'https:' && u.host === MEDIA_HOST && !u.username && !u.password; }
function mediaTarget(pathname) { return MEDIA_PATHS.some(p => pathname.startsWith(p)) ? pathname : '/ccp.assets' + pathname; }
// The asset server url for a path on it, with the run's token (the server's gate) and the player's range.
function serverRequest(net, server, pathname, search, request, forwardOrigin = true) {
  const target = new URL(server.origin);
  target.pathname = pathname; target.search = search;
  target.searchParams.set('ccp_t', server.searchParams.get('ccp_t'));
  const headers = new Headers();
  const range = request.headers.get('range');
  if (range) headers.set('range', range);
  const reqOrigin = forwardOrigin ? request.headers.get('origin') : null;
  if (reqOrigin) headers.set('origin', reqOrigin);
  return net.fetch(target.href, { method: request.method, headers });
}

function displayRect(display) {
  return display && (display.workArea || display.bounds) ? (display.workArea || display.bounds) : null;
}

function isHorizontalDisplay(display) {
  const rect = displayRect(display);
  return !!rect && rect.width >= rect.height;
}

function pickHorizontalDisplay(displays, primary) {
  if (isHorizontalDisplay(primary)) return primary;
  const list = Array.isArray(displays) ? displays.filter(Boolean) : [];
  const horizontal = list.filter(isHorizontalDisplay);
  if (horizontal.length > 0) {
    horizontal.sort((a, b) => {
      const ra = displayRect(a);
      const rb = displayRect(b);
      if (ra.y !== rb.y) return ra.y - rb.y;
      return (rb.x + rb.width) - (ra.x + ra.width);
    });
    return horizontal[0];
  }
  return primary || list[0] || null;
}

function centeredBoundsOnDisplay(display, desiredWidth = 1280, desiredHeight = 800) {
  const rect = displayRect(display);
  if (!rect || rect.width <= 0 || rect.height <= 0) return null;
  const width = Math.max(1, Math.min(desiredWidth, rect.width));
  const height = Math.max(1, Math.min(desiredHeight, rect.height));
  const x = Math.round(rect.x + Math.max(0, (rect.width - width) / 2));
  const y = Math.round(rect.y + Math.max(0, (rect.height - height) / 2));
  return { x, y, width, height };
}

function windowOptions(ses, placement = null) {
  const bounds = placement
    ? { width: placement.width, height: placement.height, x: placement.x, y: placement.y, center: false }
    : { width: 1280, height: 800, center: true };
  return { ...bounds, show: true, webPreferences: { session: ses,
    preload: path.join(__dirname, 'preload.js'), contextIsolation: true, sandbox: true,
    nodeIntegration: false, webviewTag: false, devTools: false } };
}
function decode(raw) {
  if (raw.length > MAX_LINE) throw new Error('frame too large');
  const frame = JSON.parse(raw);
  return frame && typeof frame === 'object' && !Array.isArray(frame) ? frame : null;
}
function encode(frame) {
  const line = JSON.stringify(frame);
  if (line.length > MAX_LINE) throw new Error('frame too large');
  return line + '\n';
}

function launchUrl(raw) {
  if (typeof raw !== 'string') return null;
  try {
    const u = new URL(raw);
    const tokens = u.searchParams.getAll('ccp_t');
    return u.protocol === 'http:' && u.hostname === '127.0.0.1' && u.port &&
      !u.username && !u.password && !u.hash && GAME_PAGES.has(u.pathname) &&
      tokens.length === 1 && /^[A-Fa-f0-9]{32}$/.test(tokens[0]) ? u : null;
  } catch { return null; }
}

// The launch's relay origin: http://127.0.0.1:<port> and nothing more, else none.
function relayOrigin(raw) {
  if (typeof raw !== 'string') return null;
  try {
    const u = new URL(raw);
    return u.protocol === 'http:' && u.hostname === '127.0.0.1' && u.port && !u.username && !u.password &&
      u.pathname === '/' && !u.search && !u.hash && raw === u.origin ? u.origin : null;
  } catch { return null; }
}

function allowedRequest(raw, origin, relay = null) {
  try {
    const u = new URL(raw);
    if (origin === RACE_ORIGIN && raceOrigin(u)) return true;
    if (relay && u.origin === relay && u.protocol === 'http:' && u.pathname.startsWith(RELAY_PATH)) return true;
    if (u.origin === origin && u.protocol === 'http:') return true;
    // The page uses local blob pictures and signed room songs; online races use
    // the room's WebSocket (NET.md sections 1 and 14). Neither is a navigation.
    if (u.protocol === 'blob:') return raw.startsWith('blob:' + origin + '/');
    if (u.protocol === 'data:') return true;
    if (mediaHost(u)) return true;
    return !u.username && !u.password && !u.port && u.hostname === ROOM &&
      (u.protocol === 'wss:' || (u.protocol === 'https:' && u.pathname.startsWith('/song/')));
  } catch { return false; }
}

function allowedPermission(permission, origin, requestingUrl) {
  if (permission === 'pointerLock') {
    if (origin !== RACE_ORIGIN) return false;
  } else if (permission !== 'gamepad' && permission !== 'fullscreen') {
    return false;
  }
  try { const u = new URL(requestingUrl); return origin === RACE_ORIGIN ? raceOrigin(u) : u.origin === origin; } catch { return false; }
}

function isElectronMain(proc) { return !!(proc && proc.versions && proc.versions.electron) && proc.type === 'browser'; }

// The launch page itself again (a reload or a query change); every other navigation is refused.
function samePage(raw, launch) {
  try { const u = new URL(raw); return !!launch && raceOrigin(u) && u.pathname === launch.pathname; } catch { return false; }
}

function start({ app, BrowserWindow, ipcMain, session, net, screen }, io = process) {
  let win = null, origin = null, launched = false, bridgeReady = false, ended = false, activePlacement = null;
  let launchPage = null, relay = null;
  let videoHidden = false, videoWasFullscreen = false;
  let pending = [], buffer = '', sequence = 0, held = false;
  const backend = app.commandLine.getSwitchValue('ozone-platform');
  if (backend !== 'x11' && backend !== 'wayland') { app.quit(); return; }
  const env = io.env || process.env;
  const swRender = env.CCP_RACE_SW_RENDER === '1' || env.LIBGL_ALWAYS_SOFTWARE === '1';
  const forceWebgl2 = env.CCP_RACE_FORCE_WEBGL2 === '1'
    || (typeof app.commandLine.hasSwitch === 'function' && app.commandLine.hasSwitch('force-webgl2'));
  const wantWebgpu = !swRender && !forceWebgl2;
  app.commandLine.appendSwitch('autoplay-policy', 'no-user-gesture-required');
  app.commandLine.appendSwitch('ignore-gpu-blocklist');
  // Under XWayland + mixed/high-Hz displays, Chromium's GPU SwapBuffers blocks on X11 VSync and caps 3D/WebGPU
  // games at ~43-58 FPS even with 2-3 ms frame times. Disabling GPU VSync (while keeping Chromium's frame-rate
  // limiter intact) restores smooth rAF pacing without tearing on Wayland compositors. CCP_RACE_VSYNC=1 opts out.
  if (!swRender && backend === 'x11' && env.CCP_RACE_VSYNC !== '1') {
    app.commandLine.appendSwitch('disable-gpu-vsync');
  }
  // Software fallback stays gated behind CCP_RACE_SW_RENDER=1 or LIBGL_ALWAYS_SOFTWARE=1 so hardware GPUs
  // keep full WebGPU/Vulkan/ANGLE acceleration while software VMs still fall back cleanly.
  if (swRender) app.commandLine.appendSwitch('enable-unsafe-swiftshader');
  if (wantWebgpu) {
    app.commandLine.appendSwitch('enable-unsafe-webgpu');
    app.commandLine.appendSwitch('enable-features', 'Vulkan,WebGPU');
  }
  const send = message => {
    if (!ended && message && typeof message === 'object' && !Array.isArray(message)) {
      try { io.stdout.write(encode(message)); } catch { stop(); }
    }
  };
  const stop = () => {
    if (ended) return;
    ended = true; pending = [];
    if (win && !win.isDestroyed()) win.destroy();
    app.quit();
  };
  // T&C runs in this window while its Avalonia session stays hidden.
  const tcWindow = () => launchPage?.pathname === '/fuzz/index.html' && win && !win.isDestroyed();
  const reportTcFullscreen = () => {
    if (tcWindow() && bridgeReady) win.webContents.send('ccp:host-message',
      { type: 'setting', key: 'window.fullscreen', value: win.isFullScreen() });
  };
  function deliver(message) {
    if (tcWindow() && message.type === 'init' && message.caps)
      message.caps.window = { fullscreen: win.isFullScreen(), f11: true };
    win.webContents.send('ccp:host-message', message);
  }
  const fromPage = e => win && !win.isDestroyed() && e.sender === win.webContents &&
    e.senderFrame === win.webContents.mainFrame;
  // The page cannot impersonate the shell's safety and window control frames.
  ipcMain.on('ccp:message', (e, message) => {
    if (fromPage(e) && typeof message?.type === 'string' && !message.type.startsWith('shell-')) send(message);
  });
  ipcMain.on('ccp:bridge-ready', e => {
    if (!fromPage(e) || bridgeReady) return;
    bridgeReady = true;
    try { for (const message of pending) deliver(message); }
    catch { stop(); }
    pending = [];
  });
  io.stdin.setEncoding('utf8');
  io.stdin.on('error', stop);
  io.stdout.on('error', stop);
  io.stdin.on('end', stop);
  app.on('window-all-closed', stop);

  async function open(url) {
    await app.whenReady();
    if (ended) return;
    // Persistent per game, as WPF's browser_data_<game> profiles: page storage survives between sessions.
    const ses = session.fromPartition(GAME_PAGES.get(url.pathname), { cache: false });
    // Keep Chromium's origin fixed while every request still passes the server's per-run token gate.
    ses.protocol.handle('ccp-race', request => {
      const incoming = new URL(request.url);
      if (!raceOrigin(incoming) || !['GET', 'HEAD'].includes(request.method)) return new Response(null, { status: 403 });
      // Strip Origin on same-origin ccp-race:// page/module fetches so WebAssetServer serves ES modules without CORS aborts.
      return serverRequest(net, url, incoming.pathname, incoming.search, request, false);
    });
    // https://ccp.assets/<rel> is the asset server's /ccp.assets/<rel>, and https://ccp.assets/ccp.race-folder/<gen>/<rel>
    // maps straight to /ccp.race-folder/<gen>/<rel> on the asset server (its CORS/token gate stays intact).
    // Any other https request the filter below let through (the room's signed songs) goes out unchanged.
    ses.protocol.handle('https', request => {
      const incoming = new URL(request.url);
      if (!mediaHost(incoming)) return ses.fetch(request, { bypassCustomProtocolHandlers: true });
      if (!['GET', 'HEAD', 'OPTIONS'].includes(request.method)) return new Response(null, { status: 403 });
      return serverRequest(net, url, mediaTarget(incoming.pathname), incoming.search, request);
    });
    ses.setPermissionRequestHandler((contents, permission, callback, details) =>
      callback(contents === win?.webContents && allowedPermission(permission, origin, details?.requestingUrl || contents.getURL())));
    ses.setPermissionCheckHandler((contents, permission, requestingOrigin) =>
      contents === win?.webContents && allowedPermission(permission, origin, requestingOrigin));
    ses.webRequest.onBeforeRequest({ urls: ['<all_urls>'] }, (details, callback) =>
      callback({ cancel: !allowedRequest(details.url, origin, relay) }));
    let gpuMeta = null;
    if (typeof app.getGPUInfo === 'function') {
      try {
        const info = await app.getGPUInfo('basic');
        if (ended) return;
        const glRenderer = info && info.auxAttributes && info.auxAttributes.glRenderer ? info.auxAttributes.glRenderer : null;
        const devices = Array.isArray(info && info.gpuDevice)
          ? info.gpuDevice.map(d => ({ vendorId: d.vendorId, deviceId: d.deviceId, active: !!d.active }))
          : null;
        if (glRenderer || (devices && devices.length)) {
          gpuMeta = {};
          if (glRenderer) gpuMeta.glRenderer = glRenderer;
          if (devices && devices.length) gpuMeta.gpuDevice = devices;
        }
      } catch {}
    }
    let placement = null;
    if (screen && typeof screen.getAllDisplays === 'function') {
      try {
        const displays = screen.getAllDisplays();
        const primary = typeof screen.getPrimaryDisplay === 'function' ? screen.getPrimaryDisplay() : null;
        placement = centeredBoundsOnDisplay(pickHorizontalDisplay(displays, primary));
      } catch {}
    }
    activePlacement = placement;
    win = new BrowserWindow(windowOptions(ses, placement));
    if (placement && typeof win.setPosition === 'function') {
      win.setPosition(placement.x, placement.y);
      win.once('ready-to-show', () => {
        if (win && !win.isDestroyed()) win.setPosition(placement.x, placement.y);
      });
    }
    win.removeMenu();
    const web = win.webContents;
    web.setWindowOpenHandler(() => ({ action: 'deny' }));
    // A page reloading itself (T&C's main menu, a new run) stays; anything else is refused, as on the in-process view.
    for (const event of ['will-navigate', 'will-frame-navigate', 'will-redirect'])
      web.on(event, (e, raw) => { if (!samePage(e?.url || raw, launchPage)) e.preventDefault(); });
    // A new document re-runs the preload: host frames wait for its bridge-ready again.
    web.on('did-start-navigation', (e, raw, inPlace, mainFrame) => {
      if ((e?.isMainFrame ?? mainFrame) && !(e?.isSameDocument ?? inPlace)) bridgeReady = false;
    });
    web.on('will-attach-webview', e => e.preventDefault());
    web.on('render-process-gone', stop);
    // A hung page only waits (#1543): the host marks it busy, as WPF does on WebView2's report.
    web.on('unresponsive', () => send({ type: 'shell-unresponsive' }));
    web.on('before-input-event', (e, input) => {
      if (input.key !== 'Escape') return;
      e.preventDefault();
      if (input.type === 'keyDown') {
        if (!input.isAutoRepeat && !held) { held = true; sequence++; send({ type: 'shell-escape', sequence, displayBackend: backend }); }
      } else if (input.type === 'keyUp' && held) { held = false; send({ type: 'shell-escape-up' }); }
    });
    if (tcWindow()) {
      win.on('enter-full-screen', reportTcFullscreen);
      win.on('leave-full-screen', reportTcFullscreen);
    }
    win.on('focus', () => send({ type: 'shell-focus', active: true }));
    win.on('blur', () => { held = false; send({ type: 'shell-focus', active: false }); });
    send({ type: 'shell-focus', active: win.isFocused() });
    win.on('closed', stop);
    web.once('dom-ready', () => send({ type: 'shell-loaded', displayBackend: backend, ...(gpuMeta || {}) }));
    try { await win.loadURL(RACE_ORIGIN + url.pathname + url.search); } catch { stop(); }
  }

  function line(raw) {
    let message;
    try { message = decode(raw); } catch { stop(); return; }
    if (!message || typeof message !== 'object' || Array.isArray(message)) return;
    if (!launched) {
      const url = message.type === 'launch' && launchUrl(message.url);
      if (!url) { stop(); return; }
      launched = true; origin = RACE_ORIGIN; launchPage = url; relay = relayOrigin(message.relay);
      open(url).catch(stop);
    } else if (message.type === 'focus') {
      if (win && !win.isDestroyed()) {
        videoHidden = false;
        if (activePlacement && typeof win.setPosition === 'function') win.setPosition(activePlacement.x, activePlacement.y);
        win.show();
        win.focus();
      }
    }
    else if (message.type === 'shell-close') stop();
    else if (message.type === 'shell-video-cover') {
      if (win && !win.isDestroyed()) {
        if (message.on === true) {
          if (typeof win.isFullScreen === 'function' && win.isFullScreen()) {
            videoWasFullscreen = true;
            win.setFullScreen(false);
          }
          if (message.fullscreen === true && typeof win.hide === 'function') {
            videoHidden = true;
            win.hide();
          } else {
            if (videoHidden) {
              videoHidden = false;
              if (typeof win.showInactive === 'function') win.showInactive();
              else if (typeof win.show === 'function') win.show();
            }
            if (typeof win.blur === 'function') win.blur();
          }
        } else {
          if (videoHidden) {
            videoHidden = false;
            if (typeof win.showInactive === 'function') win.showInactive();
            else if (typeof win.show === 'function') win.show();
          }
          if (videoWasFullscreen) {
            videoWasFullscreen = false;
            if (typeof win.setFullScreen === 'function') win.setFullScreen(true);
          }
        }
      }
    }
    else if (message.type === 'shell-fullscreen') {
      if (win && !win.isDestroyed()) {
        win.setFullScreen(message.on === true);
        reportTcFullscreen();
      }
    }
    else if (message.type === 'shell-reload') {
      if (win && !win.isDestroyed()) { bridgeReady = false; win.loadURL(RACE_ORIGIN + launchPage.pathname + launchPage.search).catch(stop); }
    }
    else if (typeof message.type === 'string') {
      if (bridgeReady && win && !win.isDestroyed()) deliver(message);
      else if (pending.length < 256) pending.push(message);
      else stop();
    }
  }
  io.stdin.on('data', chunk => {
    buffer += chunk;
    let i;
    while (!ended && (i = buffer.indexOf('\n')) !== -1) {
      if (i > MAX_LINE) { stop(); return; }
      const raw = buffer.slice(0, i); buffer = buffer.slice(i + 1); line(raw);
    }
    if (buffer.length > MAX_LINE) stop();
  });
}

// Electron's main process, not require.main: `electron main.js` runs this file from Electron's own default app, so
// require.main is that app there and the shell never started (Linux Racing Thoughts closed after its 45 s watch).
// The Node tests require this module without Electron (no process.versions.electron) and drive start() themselves.
if (isElectronMain(process)) {
  const electron = require('electron');
  electron.protocol.registerSchemesAsPrivileged([{ scheme: 'ccp-race', privileges: { standard: true, secure: true, supportFetchAPI: true, stream: true } }]);
  start(electron);
}
module.exports = { GAME_PAGES, MEDIA_PATHS, launchUrl, relayOrigin, samePage, allowedRequest, allowedPermission, windowOptions, pickHorizontalDisplay, centeredBoundsOnDisplay, encode, decode, start, isElectronMain };
