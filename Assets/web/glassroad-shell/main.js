'use strict';

// The first stdin line is {type:'launch', url: WebAssetServer.Url(...)}. Later lines
// are page frames or focus commands. stdout is reserved for protocol frames.
// EOF closes the window.
const path = require('node:path');
const ROOM = 'glassroad-room.cclabs-race.workers.dev';
const MAX_LINE = 64 * 1024;
const RACE_ORIGIN = 'ccp-race://game';
// WPF's media host (RaceShellProtocol.MediaOrigin): the app's library files and its own Scrolller copies, served from
// the asset server's /ccp.assets/ under the run's token. The page never reaches scrolller.com itself.
const MEDIA_HOST = 'ccp.assets';

function raceOrigin(u) { return u.protocol === 'ccp-race:' && u.host === 'game' && !u.username && !u.password; }
function mediaHost(u) { return u.protocol === 'https:' && u.host === MEDIA_HOST && !u.username && !u.password; }
// The asset server url for a path on it, with the run's token (the server's gate) and the player's range.
function serverRequest(net, server, pathname, search, request) {
  const target = new URL(server.origin);
  target.pathname = pathname; target.search = search;
  target.searchParams.set('ccp_t', server.searchParams.get('ccp_t'));
  const headers = new Headers();
  const range = request.headers.get('range');
  if (range) headers.set('range', range);
  return net.fetch(target.href, { method: request.method, headers });
}

function windowOptions(ses) {
  return { width: 1280, height: 800, show: true, webPreferences: { session: ses,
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
      !u.username && !u.password && !u.hash && u.pathname === '/glassroad/index.html' &&
      tokens.length === 1 && /^[A-Fa-f0-9]{32}$/.test(tokens[0]) ? u : null;
  } catch { return null; }
}

function allowedRequest(raw, origin) {
  try {
    const u = new URL(raw);
    if (origin === RACE_ORIGIN && raceOrigin(u)) return true;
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
  if (permission !== 'gamepad' && permission !== 'fullscreen') return false;
  try { const u = new URL(requestingUrl); return origin === RACE_ORIGIN ? raceOrigin(u) : u.origin === origin; } catch { return false; }
}

function isElectronMain(proc) { return !!(proc && proc.versions && proc.versions.electron) && proc.type === 'browser'; }

function start({ app, BrowserWindow, ipcMain, session, net }, io = process) {
  let win = null, origin = null, launched = false, bridgeReady = false, ended = false;
  let pending = [], buffer = '', sequence = 0, held = false;
  const backend = app.commandLine.getSwitchValue('ozone-platform');
  if (backend !== 'x11' && backend !== 'wayland') { app.quit(); return; }
  app.commandLine.appendSwitch('autoplay-policy', 'no-user-gesture-required');
  // A GPU Chromium blocklists (or none: a VM, a remote desktop) falls back to SwiftShader instead of refusing WebGL2, as
  // WebView2 falls back to WARP on Windows. Chromium calls it unsafe for untrusted pages; this window only ever loads
  // the race from its own server (navigation, popups and requests are locked below).
  app.commandLine.appendSwitch('enable-unsafe-swiftshader');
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
  const fromPage = e => win && !win.isDestroyed() && e.sender === win.webContents &&
    e.senderFrame === win.webContents.mainFrame;
  // The page cannot impersonate the shell's safety and window control frames.
  ipcMain.on('ccp:message', (e, message) => {
    if (fromPage(e) && typeof message?.type === 'string' && !message.type.startsWith('shell-')) send(message);
  });
  ipcMain.on('ccp:bridge-ready', e => {
    if (!fromPage(e) || bridgeReady) return;
    bridgeReady = true;
    try { for (const message of pending) win.webContents.send('ccp:host-message', message); }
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
    // Persistent, as WPF's browser_data_glassroad profile: page storage survives between races.
    const ses = session.fromPartition('persist:glassroad-race', { cache: false });
    // Keep Chromium's origin fixed while every request still passes the server's per-run token gate.
    ses.protocol.handle('ccp-race', request => {
      const incoming = new URL(request.url);
      if (!raceOrigin(incoming) || !['GET', 'HEAD'].includes(request.method)) return new Response(null, { status: 403 });
      return serverRequest(net, url, incoming.pathname, incoming.search, request);
    });
    // https://ccp.assets/<rel> is the asset server's /ccp.assets/<rel> (its CORS answer lets the page texture it).
    // Any other https request the filter below let through (the room's signed songs) goes out unchanged.
    ses.protocol.handle('https', request => {
      const incoming = new URL(request.url);
      if (!mediaHost(incoming)) return ses.fetch(request, { bypassCustomProtocolHandlers: true });
      if (!['GET', 'HEAD'].includes(request.method)) return new Response(null, { status: 403 });
      return serverRequest(net, url, '/ccp.assets' + incoming.pathname, incoming.search, request);
    });
    ses.setPermissionRequestHandler((contents, permission, callback, details) =>
      callback(contents === win?.webContents && allowedPermission(permission, origin, details?.requestingUrl || contents.getURL())));
    ses.setPermissionCheckHandler((contents, permission, requestingOrigin) =>
      contents === win?.webContents && allowedPermission(permission, origin, requestingOrigin));
    ses.webRequest.onBeforeRequest({ urls: ['<all_urls>'] }, (details, callback) =>
      callback({ cancel: !allowedRequest(details.url, origin) }));
    win = new BrowserWindow(windowOptions(ses));
    win.removeMenu();
    const web = win.webContents;
    web.setWindowOpenHandler(() => ({ action: 'deny' }));
    for (const event of ['will-navigate', 'will-frame-navigate', 'will-redirect'])
      web.on(event, e => e.preventDefault());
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
    win.on('focus', () => send({ type: 'shell-focus', active: true }));
    win.on('blur', () => { held = false; send({ type: 'shell-focus', active: false }); });
    send({ type: 'shell-focus', active: win.isFocused() });
    win.on('closed', stop);
    web.once('dom-ready', () => send({ type: 'shell-loaded', displayBackend: backend }));
    try { await win.loadURL(RACE_ORIGIN + url.pathname + url.search); } catch { stop(); }
  }

  function line(raw) {
    let message;
    try { message = decode(raw); } catch { stop(); return; }
    if (!message || typeof message !== 'object' || Array.isArray(message)) return;
    if (!launched) {
      const url = message.type === 'launch' && launchUrl(message.url);
      if (!url) { stop(); return; }
      launched = true; origin = RACE_ORIGIN;
      open(url).catch(stop);
    } else if (message.type === 'focus') { if (win && !win.isDestroyed()) { win.show(); win.focus(); } }
    else if (message.type === 'shell-close') stop();
    else if (typeof message.type === 'string') {
      if (bridgeReady && win && !win.isDestroyed()) win.webContents.send('ccp:host-message', message);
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
module.exports = { launchUrl, allowedRequest, allowedPermission, windowOptions, encode, decode, start, isElectronMain };
