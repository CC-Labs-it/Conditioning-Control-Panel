'use strict';
const { test } = require('node:test');
const assert = require('node:assert/strict');
const { EventEmitter } = require('node:events');
const { PassThrough } = require('node:stream');
const { GAME_PAGES, launchUrl, relayOrigin, samePage, allowedRequest, allowedPermission, windowOptions, pickHorizontalDisplay, centeredBoundsOnDisplay, encode, decode, start, isElectronMain } = require('../main.js');

const url = 'http://127.0.0.1:4567/glassroad/index.html?ccp_t=0123456789ABCDEF0123456789ABCDEF&join=room';
const origin = 'http://127.0.0.1:4567';
const stable = 'ccp-race://game';
const turn = () => new Promise(resolve => setImmediate(resolve));

test('launch requires the exact loopback page and one real server token', () => {
  assert.equal(launchUrl(url).origin, origin);
  for (const bad of [url.replace('127.0.0.1', 'localhost'), url.replace('127.0.0.1', '127.0.0.2'),
    url.replace('http:', 'https:'), url.replace(':4567', ''), url.replace('/glassroad/index.html', '/intake/index.html'),
    url.replace('0123456789ABCDEF0123456789ABCDEF', 'x'), url + '&ccp_t=x', url + '#x',
    url.replace('127.0.0.1', 'user@127.0.0.1'), 'file:///glassroad/index.html', null]) assert.equal(launchUrl(bad), null, String(bad));
});

test('requests stay on the asset server except local blobs, signed-song origin and race socket', () => {
  for (const good of [url, origin + '/glassroad/boot.js', 'blob:' + origin + '/id', 'data:image/png;base64,AA==',
    'wss://glassroad-room.cclabs-race.workers.dev/room/1', 'https://glassroad-room.cclabs-race.workers.dev/song/id/chart.json?sig=x'])
    assert.equal(allowedRequest(good, origin), true, good);
  for (const bad of ['https://scrolller.com/a', 'http://127.0.0.1:4568/a', 'file:///tmp/a',
    'https://glassroad-room.cclabs-race.workers.dev.evil.test/song/x', 'https://glassroad-room.cclabs-race.workers.dev/other',
    'wss://other.test/', 'blob:http://other.test/id', 'https://user@glassroad-room.cclabs-race.workers.dev/song/x'])
    assert.equal(allowedRequest(bad, origin), false, bad);
});

test('only the race page gets gamepad, fullscreen and game-origin pointerLock permission', () => {
  for (const permission of ['gamepad', 'fullscreen']) {
    assert.equal(allowedPermission(permission, origin, url), true);
    assert.equal(allowedPermission(permission, origin, 'https://other.test/'), false);
    assert.equal(allowedPermission(permission, origin, ''), false);
  }
  assert.equal(allowedPermission('pointerLock', stable, stable + '/backroom/index.html'), true);
  assert.equal(allowedPermission('pointerLock', origin, url), false);
  assert.equal(allowedPermission('pointerLock', stable, 'https://other.test/'), false);
  assert.equal(allowedPermission('pointerLock', stable, ''), false);
  for (const permission of ['media', 'geolocation', 'notifications', ''])
    assert.equal(allowedPermission(permission, origin, url), false);
});

function fixture({ ready = Promise.resolve(), failLoad = false, autoDom = true, load = Promise.resolve(), initialFocus = false, env = {}, cliSwitches = [], backend = 'x11', getGPUInfo = null, screen = null } = {}) {
  const app = new EventEmitter(); app.commandLine = { getSwitchValue: () => backend, hasSwitch: name => cliSwitches.includes(name), appendSwitch: (...args) => { (app.switches ||= []).push(args); } }; app.whenReady = () => ready; app.quit = () => { app.quits++; }; app.quits = 0;
  if (getGPUInfo) app.getGPUInfo = getGPUInfo;
  const ipcMain = new EventEmitter(), stdin = new PassThrough(), stdout = new PassThrough();
  let output = ''; stdout.on('data', chunk => { output += chunk; });
  const ses = { protocol: { handle: (scheme, cb) => { if (scheme === 'ccp-race') ses.proxy = cb; else ses.handlers[scheme] = cb; } },
    handlers: {}, fetch: (request, options) => ({ passed: request, options }), webRequest: { onBeforeRequest: (_filter, cb) => { ses.request = cb; } },
    setPermissionRequestHandler: cb => { ses.permit = cb; }, setPermissionCheckHandler: cb => { ses.check = cb; } };
  const windows = [];
  class Window extends EventEmitter {
    constructor(options) {
      super(); this.options = options; this.dead = false; this.sent = []; this.muted = []; this.positions = [];
      this.webContents = new EventEmitter(); this.webContents.mainFrame = {};
      this.webContents.setAudioMuted = value => this.muted.push(value);
      this.webContents.setWindowOpenHandler = cb => { this.openHandler = cb; };
      this.webContents.send = (channel, message) => this.sent.push([channel, message]);
      this.webContents.getURL = () => url;
      windows.push(this);
    }
    removeMenu() { this.menuRemoved = true; }
    setPosition(x, y) { this.positions.push([x, y]); }
    setFullScreen(on) { this.fullscreen = on; }
    isFullScreen() { return !!this.fullscreen; }
    show() { this.shown = true; this.hidden = false; }
    showInactive() { this.shownInactive = true; this.hidden = false; }
    hide() { this.hidden = true; }
    blur() { this.blurred = true; }
    focus() { this.focused = true; }
    isFocused() { return initialFocus; }
    isDestroyed() { return this.dead; }
    destroy() { this.dead = true; this.emit('closed'); }
    async loadURL(value) { this.url = value; if (autoDom) this.webContents.emit('dom-ready'); await load; if (failLoad) throw new Error("load failed"); }
  }
  start({ app, BrowserWindow: Window, ipcMain, session: { fromPartition: (name, opts) => { ses.partition = [name, opts]; return ses; } }, net: { fetch: (target, options) => ({ target, options }) }, screen }, { stdin, stdout, env });
  return { app, ipcMain, stdin, stdout, ses, windows, output: () => output.trim().split('\n').filter(Boolean).map(JSON.parse),
    input: m => stdin.write(JSON.stringify(m) + '\n') };
}

test('T&C reports the visible shell state on ready, after a request and on external changes', async () => {
  const f = fixture();
  f.input({ type: 'launch', url: url.replace('/glassroad/', '/fuzz/') });
  await turn();
  const w = f.windows[0], e = { sender: w.webContents, senderFrame: w.webContents.mainFrame };
  const last = () => w.sent.at(-1)[1];
  f.input({ type: 'init', caps: {} });
  await turn();
  f.ipcMain.emit('ccp:bridge-ready', e);
  assert.deepEqual(last().caps.window, { fullscreen: false, f11: true });
  f.input({ type: 'shell-fullscreen', on: true });
  await turn();
  assert.deepEqual(last(), { type: 'setting', key: 'window.fullscreen', value: true });
  f.input({ type: 'init', caps: {} });
  await turn();
  assert.equal(last().caps.window.fullscreen, true);
  w.setFullScreen(false);
  w.emit('leave-full-screen');
  assert.deepEqual(last(), { type: 'setting', key: 'window.fullscreen', value: false });
  f.stdin.end();
});

test('unfocused start reports focus before the first Escape', async () => {
  const f = fixture({ initialFocus: false });
  f.input({ type: 'launch', url }); await turn();
  const w = f.windows[0];
  assert.deepEqual(f.output()[0], { type: 'shell-focus', active: false });
  w.emit('focus');
  w.webContents.emit('before-input-event', { preventDefault() {} },
    { key: 'Escape', type: 'keyDown', isAutoRepeat: false });
  assert.deepEqual(f.output().slice(-2), [
    { type: 'shell-focus', active: true },
    { type: 'shell-escape', sequence: 1, displayBackend: 'x11' }]);
});

test('already focused start reports focus without a focus event', async () => {
  const f = fixture({ initialFocus: true });
  f.input({ type: 'launch', url }); await turn();
  f.windows[0].webContents.emit('before-input-event', { preventDefault() {} },
    { key: 'Escape', type: 'keyDown', isAutoRepeat: false });
  assert.deepEqual(f.output(), [
    { type: 'shell-focus', active: true }, { type: 'shell-loaded', displayBackend: 'x11' },
    { type: 'shell-escape', sequence: 1, displayBackend: 'x11' }]);
});

test('one window, locked navigation, IPC, focus and Escape follow the real handlers', async () => {
  const f = fixture();
  f.input({ type: 'launch', url }); f.input({ type: 'init', v: 2 }); await turn();
  assert.equal(f.windows.length, 1);
  const w = f.windows[0], web = w.webContents, event = { sender: web, senderFrame: web.mainFrame };
  assert.equal(w.menuRemoved, true);
  assert.equal(w.options.center, true);
  assert.equal(w.url, stable + new URL(url).pathname + new URL(url).search);
  assert.deepEqual(f.app.switches, [
    ['autoplay-policy', 'no-user-gesture-required'],
    ['ignore-gpu-blocklist'],
    ['disable-gpu-vsync'],
    ['enable-unsafe-webgpu'],
    ['enable-features', 'Vulkan,WebGPU']
  ]);
  assert.deepEqual(f.output(), [{ type: 'shell-focus', active: false }, { type: 'shell-loaded', displayBackend: 'x11' }]);
  f.input({ type: 'focus' }); assert.equal(w.focused, true);
  w.emit('focus'); w.emit('blur');
  assert.equal(w.options.webPreferences.sandbox, true); assert.equal(w.options.webPreferences.nodeIntegration, false);
  assert.equal(w.options.webPreferences.contextIsolation, true); assert.equal(w.options.webPreferences.devTools, false);
  assert.deepEqual(w.openHandler({ url: 'https://other.test' }), { action: 'deny' });
  for (const name of ['will-navigate', 'will-frame-navigate', 'will-redirect', 'will-attach-webview']) {
    let prevented = false; web.emit(name, { preventDefault: () => { prevented = true; } }); assert.equal(prevented, true, name);
  }
  let denied; f.ses.request({ url: 'https://scrolller.com/x' }, result => { denied = result.cancel; }); assert.equal(denied, true);
  let allowed; f.ses.request({ url: stable + '/glassroad/boot.js' }, result => { allowed = !result.cancel; }); assert.equal(allowed, true);
  let permission; f.ses.permit(web, 'gamepad', result => { permission = result; }, { requestingUrl: stable + '/glassroad/index.html' }); assert.equal(permission, true);
  f.ses.permit(web, 'pointerLock', result => { permission = result; }, { requestingUrl: stable + '/backroom/index.html' }); assert.equal(permission, true);
  f.ses.permit(web, 'media', result => { permission = result; }, { requestingUrl: url }); assert.equal(permission, false);
  assert.equal(f.ses.check(web, 'fullscreen', stable), true); assert.equal(f.ses.check({}, 'fullscreen', origin), false);
  assert.equal(f.ses.check(web, 'pointerLock', stable), true); assert.equal(f.ses.check(web, 'pointerLock', 'https://other.test'), false);
  assert.deepEqual(w.sent, []); web.emit('did-finish-load');
  f.ipcMain.emit('ccp:bridge-ready', { ...event, senderFrame: {} }); assert.deepEqual(w.sent, []);
  f.ipcMain.emit('ccp:bridge-ready', event); f.ipcMain.emit('ccp:bridge-ready', event);
  assert.deepEqual(w.sent, [['ccp:host-message', { type: 'init', v: 2 }]]);
  f.input({ type: 'ping', t: 1 }); assert.deepEqual(w.sent.at(-1), ['ccp:host-message', { type: 'ping', t: 1 }]);
  f.ipcMain.emit('ccp:message', event, { type: 'ready' });
  f.ipcMain.emit('ccp:message', { ...event, senderFrame: {} }, { type: 'bad' });
  let blocked = 0; const key = { preventDefault: () => blocked++ };
  web.emit('before-input-event', key, { key: 'Escape', type: 'keyDown', isAutoRepeat: false });
  web.emit('before-input-event', key, { key: 'Escape', type: 'keyDown', isAutoRepeat: true });
  web.emit('before-input-event', key, { key: 'Escape', type: 'keyUp' });
  web.emit('before-input-event', key, { key: 'A', type: 'keyDown' });
  assert.equal(blocked, 3); assert.deepEqual(f.output(), [
    { type: 'shell-focus', active: false }, { type: 'shell-loaded', displayBackend: 'x11' }, { type: 'shell-focus', active: true },
    { type: 'shell-focus', active: false }, { type: 'ready' },
    { type: 'shell-escape', sequence: 1, displayBackend: 'x11' }, { type: 'shell-escape-up' }]);
  web.emit('before-input-event', key, { key: 'Escape', type: 'keyDown', isAutoRepeat: false });
  assert.deepEqual(f.output().at(-1), { type: 'shell-escape', sequence: 2, displayBackend: 'x11' });
  f.input({ type: 'launch', url }); assert.equal(f.windows.length, 1);
  f.input({ type: 'shell-close' }); assert.equal(w.dead, true); assert.equal(f.app.quits, 1);
});

test('page storage persists between races and a hung page is reported, not closed', async () => {
  const f = fixture(); f.input({ type: 'launch', url }); await turn();
  assert.deepEqual(f.ses.partition, ['persist:glassroad-race', { cache: false }]);
  const w = f.windows[0]; w.webContents.emit('unresponsive');
  assert.deepEqual(f.output().at(-1), { type: 'shell-unresponsive' }); assert.equal(w.dead, false);
});

test('page cannot forge shell control frames or suppress real Escape', async () => {
  const f = fixture(); f.input({ type: 'launch', url }); await turn();
  const web = f.windows[0].webContents, event = { sender: web, senderFrame: web.mainFrame };
  const before = f.output();
  for (const message of [{ type: 'shell-escape', sequence: 99 },
    { type: 'shell-loaded', displayBackend: 'wayland' }, { type: 'shell-focus', active: false },
    { type: 'shell-escape-up' }, { type: 'shell-future-control' }])
    f.ipcMain.emit('ccp:message', event, message);
  assert.deepEqual(f.output(), before);
  f.ipcMain.emit('ccp:message', event, { type: 'ready' });
  web.emit('before-input-event', { preventDefault() {} }, { key: 'Escape', type: 'keyDown', isAutoRepeat: false });
  assert.deepEqual(f.output().slice(-2), [{ type: 'ready' },
    { type: 'shell-escape', sequence: 1, displayBackend: 'x11' }]);
});

test('invalid launch, lost host, renderer failure and oversized input stop the shell', async () => {
  let f = fixture(); f.input({ type: 'launch', url: 'https://evil.test/' }); await turn();
  assert.equal(f.windows.length, 0); assert.equal(f.app.quits, 1);
  f = fixture(); f.input({ type: 'launch', url }); await turn(); f.stdin.end(); await turn();
  assert.equal(f.windows[0].dead, true); assert.equal(f.app.quits, 1);
  f = fixture(); f.input({ type: 'launch', url }); await turn(); f.windows[0].webContents.emit('render-process-gone');
  assert.equal(f.windows[0].dead, true);
  f = fixture(); f.input({ type: 'launch', url }); await turn(); f.stdin.write('x'.repeat(64 * 1024 + 1));
  assert.equal(f.windows[0].dead, true);
});


test('preload exposes only the page bridge and forwards host frames', () => {
  const vm = require('node:vm'), fs = require('node:fs'), path = require('node:path');
  const ipc = new EventEmitter(), sent = []; ipc.send = (...args) => sent.push(args);
  let name, bridge; const window = { chrome: {} };
  const source = fs.readFileSync(path.join(__dirname, '../preload.js'), 'utf8');
  vm.runInNewContext(source, { window, require: () => ({ ipcRenderer: ipc, contextBridge: { exposeInMainWorld: (n, b) => { name = n; bridge = b; window[n] = b; }, executeInMainWorld: ({ func }) => func() } }) });
  assert.equal(window.chrome.webview, bridge);
  assert.equal(name, 'ccpRaceBridge');
  let received; const listener = e => { received = e.data; };
  bridge.addEventListener('message', listener); ipc.emit('ccp:host-message', {}, { type: 'init' });
  assert.deepEqual(received, { type: 'init' });
  bridge.removeEventListener('message', listener); ipc.emit('ccp:host-message', {}, { type: 'other' });
  assert.deepEqual(received, { type: 'init' });
  bridge.postMessage({ type: 'ready' });
  assert.deepEqual(sent, [['ccp:bridge-ready'], ['ccp:message', { type: 'ready' }]]);
});


test('host loss before startup, failed load, output failure and a full queue cannot leave a race running', async () => {
  let release; const ready = new Promise(resolve => { release = resolve; });
  let f = fixture({ ready }); f.input({ type: 'launch', url }); f.stdin.end(); await turn(); release(); await turn();
  assert.equal(f.windows.length, 0); assert.equal(f.app.quits, 1);
  f = fixture({ failLoad: true }); f.input({ type: 'launch', url }); await turn();
  assert.equal(f.windows[0].dead, true); assert.equal(f.app.quits, 1);
  f = fixture(); f.input({ type: 'launch', url }); await turn(); f.stdout.emit('error', new Error('pipe lost'));
  assert.equal(f.windows[0].dead, true); assert.equal(f.app.quits, 1);
  f = fixture(); f.input({ type: 'launch', url }); await turn();
  for (let i = 0; i < 257; i++) f.input({ type: 'ping', i });
  assert.equal(f.windows[0].dead, true); assert.equal(f.app.quits, 1);
});

test('init reaches the real bridge before its timeout even when document load is delayed', async () => {
  const vm = require('node:vm'), fs = require('node:fs'), path = require('node:path');
  const { createBridge } = await import('../../glassroad/host/bridge.js');
  let finishLoad; const load = new Promise(resolve => { finishLoad = resolve; });
  const f = fixture({ autoDom: false, load });
  // LinuxRaceHost sends init only after shell-loaded; it does not pre-seed stdin.
  f.stdout.on('data', chunk => {
    if (JSON.parse(String(chunk)).type === 'shell-loaded')
      f.input({ type: 'init', caps: { net: true }, identity: { unifiedId: 'player' } });
  });
  f.input({ type: 'launch', url }); await turn();
  const w = f.windows[0], web = w.webContents, event = { sender: web, senderFrame: web.mainFrame };
  const ipc = new EventEmitter();
  ipc.send = (channel, message) => setImmediate(() => f.ipcMain.emit(channel, event, message));
  web.send = (channel, message) => { w.sent.push([channel, message]); ipc.emit(channel, {}, message); };
  let host, timeout;
  vm.runInNewContext(fs.readFileSync(path.join(__dirname, '../preload.js'), 'utf8'), {
    require: () => ({ ipcRenderer: ipc, contextBridge: { exposeInMainWorld: (_name, bridge) => { host = bridge; }, executeInMainWorld: () => {} } }),
  });
  const win = { chrome: { webview: host }, location: { search: '' },
    setInterval: () => 1, clearInterval() {},
    setTimeout: fn => { timeout = fn; return 1; }, clearTimeout: () => { timeout = null; } };
  const bridge = createBridge({ win });
  await turn();
  // DOM is ready, but a pending image keeps loadURL unresolved past the init deadline.
  web.emit('dom-ready'); await turn();
  assert.deepEqual(f.output(), [{ type: 'shell-focus', active: false }, { type: 'shell-loaded', displayBackend: 'x11' }]);
  if (timeout) timeout();
  const init = await bridge.init;
  assert.equal(init.caps.net, true);
  assert.deepEqual(init.identity, { unifiedId: 'player' });
  let reply; bridge.on('net-reply', message => { reply = message; });
  f.input({ type: 'net-reply', id: '1' });
  assert.equal(reply.id, '1');
  bridge.dispose(); finishLoad(); await turn();
  assert.equal(f.output().filter(frame => frame.type === 'shell-loaded').length, 1);
  f.input({ type: 'shell-close' });
});

test('a failed queued delivery closes the shell', async () => {
  const f = fixture(); f.input({ type: 'launch', url }); f.input({ type: 'init' }); await turn();
  const w = f.windows[0], web = w.webContents;
  web.send = () => { throw new Error('renderer gone'); };
  f.ipcMain.emit('ccp:bridge-ready', { sender: web, senderFrame: web.mainFrame });
  assert.equal(w.dead, true); assert.equal(f.app.quits, 1);
});

test('Core protocol fixtures round trip and window options stay isolated', () => {
  for (const frame of [{ type: 'launch', url }, { type: 'focus' }, { type: 'init', caps: {} },
    { type: 'shell-focus', active: false }, { type: 'shell-loaded', displayBackend: 'x11' }, { type: 'shell-focus', active: true },
    { type: 'shell-escape', sequence: 42, displayBackend: 'x11' }, { type: 'shell-escape-up' }, { type: 'ready' }])
    assert.deepEqual(decode(encode(frame).trimEnd()), frame);
  assert.throws(() => decode('x'.repeat(65537)));
  assert.equal(windowOptions({}).webPreferences.contextIsolation, true);
});

test('persistent origin proxies each run to its own authenticated server', async () => {
  const first = fixture(), second = fixture();
  first.input({ type: 'launch', url });
  second.input({ type: 'launch', url: url.replace(':4567', ':7654') });
  await turn();
  assert.equal(new URL(first.windows[0].url).host, new URL(second.windows[0].url).host);
  assert.equal(first.windows[0].url, second.windows[0].url);
  assert.ok(first.windows[0].url.startsWith(stable + '/'));
  for (const [f, port] of [[first, '4567'], [second, '7654']]) {
    const response = f.ses.proxy({ url: stable + '/glassroad/boot.js?x=1', method: 'GET',
      headers: new Headers({ origin: stable, range: 'bytes=0-3' }) });
    const target = new URL(response.target);
    assert.equal(target.port, port);
    assert.equal(target.pathname, '/glassroad/boot.js');
    assert.equal(target.searchParams.get('ccp_t'), '0123456789ABCDEF0123456789ABCDEF');
    assert.equal(response.options.headers.get('origin'), null);
    assert.equal(response.options.headers.get('range'), 'bytes=0-3');
    assert.equal(f.ses.proxy({ url: 'ccp-race://other/x', method: 'GET', headers: new Headers() }).status, 403);
    assert.equal(f.ses.proxy({ url: stable + '/x', method: 'POST', headers: new Headers() }).status, 403);
  }
});

test('the media host serves the app library and its Scrolller copies from the run server, nothing else moves', async () => {
  const f = fixture(); f.input({ type: 'launch', url }); await turn();
  const media = f.ses.handlers.https;
  const response = media({ url: 'https://ccp.assets/.temp/race3d-stills/a%20b.jpg?v=2', method: 'GET', headers: new Headers({ range: 'bytes=0-9' }) });
  const target = new URL(response.target);
  assert.equal(target.origin, origin);
  assert.equal(target.pathname, '/ccp.assets/.temp/race3d-stills/a%20b.jpg');
  assert.equal(target.searchParams.get('v'), '2');
  assert.equal(target.searchParams.get('ccp_t'), '0123456789ABCDEF0123456789ABCDEF');
  assert.equal(response.options.headers.get('range'), 'bytes=0-9');
  assert.equal(media({ url: 'https://ccp.assets/x.jpg', method: 'POST', headers: new Headers() }).status, 403);
  // A signed room song is not the media host: it goes out unchanged, past every custom handler.
  const song = { url: 'https://glassroad-room.cclabs-race.workers.dev/song/id/a.mp3?sig=x', method: 'GET', headers: new Headers() };
  const passed = media(song);
  assert.equal(passed.passed, song); assert.equal(passed.options.bypassCustomProtocolHandlers, true);
  // The request filter admits the media host only as itself; Scrolller and look-alikes stay refused.
  for (const good of ['https://ccp.assets/images/a.png', 'https://ccp.assets/.temp/c.mp4'])
    assert.equal(allowedRequest(good, stable), true, good);
  for (const bad of ['https://ccp.assets:444/a.png', 'http://ccp.assets/a.png', 'https://user@ccp.assets/a.png',
    'https://ccp.assets.evil.test/a.png', 'https://scrolller.com/a.jpg', 'https://images.scrolller.com/a.jpg'])
    assert.equal(allowedRequest(bad, stable), false, bad);
});

test('the shell starts in Electron main even though the default app, not this file, is require.main', () => {
  // `electron main.js` (LinuxRaceHost's launch) loads this file from Electron's default app: the old require.main
  // check never ran start(), so the race window never opened and the host gave up after its page watch.
  assert.equal(isElectronMain({ versions: { node: '22', electron: '45.1.0' }, type: 'browser' }), true);
  assert.equal(isElectronMain({ versions: { node: '22', electron: '45.1.0' }, type: 'renderer' }), false);
  assert.equal(isElectronMain({ versions: { node: '22' } }), false);   // these Node tests: start() is never run by require
  assert.equal(isElectronMain(process), false);
});

test('GPU switches respect software fallback and force-webgl2 env controls, and shell-loaded reports glRenderer', async () => {
  const sw = fixture({ env: { CCP_RACE_SW_RENDER: '1' } });
  assert.deepEqual(sw.app.switches, [
    ['autoplay-policy', 'no-user-gesture-required'],
    ['ignore-gpu-blocklist'],
    ['enable-unsafe-swiftshader']
  ]);

  const gl2 = fixture({ env: { CCP_RACE_FORCE_WEBGL2: '1' } });
  assert.deepEqual(gl2.app.switches, [
    ['autoplay-policy', 'no-user-gesture-required'],
    ['ignore-gpu-blocklist'],
    ['disable-gpu-vsync']
  ]);

  const gl2Switch = fixture({ cliSwitches: ['force-webgl2'] });
  assert.deepEqual(gl2Switch.app.switches, [
    ['autoplay-policy', 'no-user-gesture-required'],
    ['ignore-gpu-blocklist'],
    ['disable-gpu-vsync']
  ]);

  const vsyncOptOut = fixture({ env: { CCP_RACE_FORCE_WEBGL2: '1', CCP_RACE_VSYNC: '1' } });
  assert.deepEqual(vsyncOptOut.app.switches, [
    ['autoplay-policy', 'no-user-gesture-required'],
    ['ignore-gpu-blocklist']
  ]);

  const wayland = fixture({ backend: 'wayland', env: { CCP_RACE_FORCE_WEBGL2: '1' } });
  assert.deepEqual(wayland.app.switches, [
    ['autoplay-policy', 'no-user-gesture-required'],
    ['ignore-gpu-blocklist']
  ]);

  const gpu = fixture({
    getGPUInfo: async () => ({
      auxAttributes: { glRenderer: 'ANGLE (NVIDIA, NVIDIA GeForce RTX 4080, OpenGL 4.6)' },
      gpuDevice: [{ vendorId: 0x10de, deviceId: 0x2704, active: true }]
    })
  });
  gpu.input({ type: 'launch', url }); await turn();
  const loaded = gpu.output().find(m => m.type === 'shell-loaded');
  assert.equal(loaded.glRenderer, 'ANGLE (NVIDIA, NVIDIA GeForce RTX 4080, OpenGL 4.6)');
  assert.deepEqual(loaded.gpuDevice, [{ vendorId: 0x10de, deviceId: 0x2704, active: true }]);
});

test('picked race folder routes directly to /ccp.race-folder/ without /ccp.assets prefix and preserves token/range/403', async () => {
  const f = fixture(); f.input({ type: 'launch', url }); await turn();
  const media = f.ses.handlers.https;
  const response = media({ url: 'https://ccp.assets/ccp.race-folder/3/sub/clip.mp4', method: 'GET', headers: new Headers({ range: 'bytes=10-20' }) });
  const target = new URL(response.target);
  assert.equal(target.origin, origin);
  assert.equal(target.pathname, '/ccp.race-folder/3/sub/clip.mp4');
  assert.equal(target.searchParams.get('ccp_t'), '0123456789ABCDEF0123456789ABCDEF');
  assert.equal(response.options.headers.get('range'), 'bytes=10-20');
  assert.equal(media({ url: 'https://ccp.assets/ccp.race-folder/3/x.jpg', method: 'POST', headers: new Headers() }).status, 403);
  assert.equal(allowedRequest('https://ccp.assets/ccp.race-folder/3/sub/clip.mp4', stable), true);
});

test('pickHorizontalDisplay prefers horizontal primary or top-right horizontal and centers bounds', () => {
  const verticalLeft = { id: 1, workArea: { x: 0, y: 0, width: 1440, height: 2560 } };
  const horizontalBottomRight = { id: 2, workArea: { x: 1440, y: 1440, width: 1920, height: 1080 } };
  const horizontalTopRight = { id: 3, workArea: { x: 1440, y: 0, width: 2560, height: 1400 } };

  const picked = pickHorizontalDisplay([verticalLeft, horizontalBottomRight, horizontalTopRight], verticalLeft);
  assert.equal(picked.id, 3);
  assert.deepEqual(centeredBoundsOnDisplay(picked), { x: 2080, y: 300, width: 1280, height: 800 });

  const horizontalPrimary = { id: 4, workArea: { x: 0, y: 0, width: 2560, height: 1440 } };
  assert.equal(pickHorizontalDisplay([horizontalTopRight, horizontalPrimary], horizontalPrimary).id, 4);
});

test('BrowserWindow launches centered on chosen horizontal display and repositions on ready-to-show and focus', async () => {
  const verticalPrimary = { id: 1, workArea: { x: 0, y: 0, width: 1440, height: 2560 } };
  const horizontalRight = { id: 2, workArea: { x: 1440, y: 0, width: 2560, height: 1400 } };
  const f = fixture({
    screen: {
      getAllDisplays: () => [verticalPrimary, horizontalRight],
      getPrimaryDisplay: () => verticalPrimary
    }
  });
  f.input({ type: 'launch', url }); await turn();
  const w = f.windows[0];
  assert.equal(w.options.x, 2080);
  assert.equal(w.options.y, 300);
  assert.equal(w.options.center, false);
  assert.deepEqual(w.positions, [[2080, 300]]);
  w.emit('ready-to-show');
  f.input({ type: 'focus' }); await turn();
  assert.deepEqual(w.positions, [[2080, 300], [2080, 300], [2080, 300]]);
});

test('race-atlas and race-scrolller route directly without /ccp.assets prefix and preserve px/token/403', async () => {
  const f = fixture(); f.input({ type: 'launch', url }); await turn();
  const media = f.ses.handlers.https;

  const atlasAsset = media({ url: 'https://ccp.assets/ccp.race-atlas/assets/images/a.gif?px=256', method: 'GET', headers: new Headers() });
  const atlasAssetTarget = new URL(atlasAsset.target);
  assert.equal(atlasAssetTarget.origin, origin);
  assert.equal(atlasAssetTarget.pathname, '/ccp.race-atlas/assets/images/a.gif');
  assert.equal(atlasAssetTarget.searchParams.get('px'), '256');
  assert.equal(atlasAssetTarget.searchParams.get('ccp_t'), '0123456789ABCDEF0123456789ABCDEF');

  const atlasFolder = media({ url: 'https://ccp.assets/ccp.race-atlas/folder/4/sub/clip.mp4?px=512', method: 'HEAD', headers: new Headers() });
  const atlasFolderTarget = new URL(atlasFolder.target);
  assert.equal(atlasFolderTarget.pathname, '/ccp.race-atlas/folder/4/sub/clip.mp4');
  assert.equal(atlasFolderTarget.searchParams.get('px'), '512');
  assert.equal(atlasFolder.options.method, 'HEAD');

  const scrolllerRaw = media({ url: 'https://ccp.assets/ccp.race-scrolller/cached.jpg', method: 'GET', headers: new Headers() });
  assert.equal(new URL(scrolllerRaw.target).pathname, '/ccp.race-scrolller/cached.jpg');

  const scrolllerAtlas = media({ url: 'https://ccp.assets/ccp.race-atlas/scrolller/cached.jpg?px=128', method: 'GET', headers: new Headers() });
  const scrolllerAtlasTarget = new URL(scrolllerAtlas.target);
  assert.equal(scrolllerAtlasTarget.pathname, '/ccp.race-atlas/scrolller/cached.jpg');
  assert.equal(scrolllerAtlasTarget.searchParams.get('px'), '128');

  assert.equal(media({ url: 'https://ccp.assets/ccp.race-atlas/assets/images/a.gif?px=256', method: 'POST', headers: new Headers() }).status, 403);
  assert.equal(media({ url: 'https://ccp.assets/ccp.race-scrolller/cached.jpg', method: 'DELETE', headers: new Headers() }).status, 403);
  assert.equal(allowedRequest('https://ccp.assets/ccp.race-atlas/assets/images/a.gif?px=256', stable), true);
  assert.equal(allowedRequest('https://ccp.assets/ccp.race-scrolller/cached.jpg', stable), true);
});

const token = '0123456789ABCDEF0123456789ABCDEF';
const games = ['glassroad', 'dtrh', 'backroom', 'piecebypiece', 'prizecounter', 'fuzz'];
const pageFor = game => `${origin}/${game}/index.html?ccp_t=${token}`;

test('every heavy 3D game page launches, each in its own persistent profile; other pages never', async () => {
  for (const game of games) assert.equal(launchUrl(pageFor(game)).pathname, `/${game}/index.html`, game);
  assert.equal(launchUrl(`${origin}/dressing/room/index.html?ccp_t=${token}`).pathname, '/dressing/room/index.html');
  assert.equal(launchUrl(`${origin}/backroom/stations/breakout/play.html?desktop=1&ccp_t=${token}`).pathname, '/backroom/stations/breakout/play.html');
  const bf = fixture();
  bf.input({ type: 'launch', url: `${origin}/backroom/stations/breakout/play.html?desktop=1&ccp_t=${token}` });
  await turn();
  assert.deepEqual(bf.ses.partition, ['persist:ccp-breakout', { cache: false }]);
  assert.equal(bf.windows[0].url, `${stable}/backroom/stations/breakout/play.html?desktop=1&ccp_t=${token}`);
  for (const bad of ['intake/index.html', 'dtrh/race.html', 'dtrh/index.html/../loom.html', 'fyp/index.html', 'dressing/bake/index.html'])
    assert.equal(launchUrl(`${origin}/${bad}?ccp_t=${token}`), null, bad);
  const partitions = new Set();
  for (const game of games) {
    const f = fixture(); f.input({ type: 'launch', url: pageFor(game) }); await turn();
    assert.deepEqual(f.ses.partition, [GAME_PAGES.get(`/${game}/index.html`), { cache: false }]);
    assert.equal(f.windows[0].url, `${stable}/${game}/index.html?ccp_t=${token}`);
    partitions.add(f.ses.partition[0]);
  }
  assert.equal(partitions.size, games.length);
  assert.ok(partitions.has('persist:glassroad-race'));
});

test('media-atlas, expo and tc-folder pass through the media host; library paths keep the /ccp.assets prefix', async () => {
  const f = fixture(); f.input({ type: 'launch', url: pageFor('fuzz') }); await turn();
  const media = f.ses.handlers.https;
  const get = u => new URL(media({ url: u, method: 'GET', headers: new Headers() }).target);
  const atlas = get('https://ccp.assets/ccp.media-atlas/assets/images/a.gif?px=256');
  assert.equal(atlas.pathname, '/ccp.media-atlas/assets/images/a.gif');
  assert.equal(atlas.searchParams.get('px'), '256');
  assert.equal(atlas.searchParams.get('ccp_t'), token);
  assert.equal(get('https://ccp.assets/ccp.expo/manifest.json').pathname, '/ccp.expo/manifest.json');
  assert.equal(get('https://ccp.assets/ccp.tc-folder/3/a.png').pathname, '/ccp.tc-folder/3/a.png');
  assert.equal(get('https://ccp.assets/images/ccp.media-atlas/x.png').pathname, '/ccp.assets/images/ccp.media-atlas/x.png');
  assert.equal(media({ url: 'https://ccp.assets/ccp.media-atlas/assets/a.gif', method: 'POST', headers: new Headers() }).status, 403);
});

test('the Scrolller relay origin is allowed only when the launch names it, and only for relayed media', async () => {
  const relay = 'http://127.0.0.1:4600';
  assert.equal(relayOrigin(relay), relay);
  for (const bad of [relay + '/', relay + '/x', 'http://localhost:4600', 'https://127.0.0.1:4600', 'http://127.0.0.1', 'http://u@127.0.0.1:4600', 42, null])
    assert.equal(relayOrigin(bad), null, String(bad));
  const media = relay + '/scrolller-media/~abc/images/a.jpg';
  assert.equal(allowedRequest(media, stable), false);
  assert.equal(allowedRequest(media, stable, relay), true);
  assert.equal(allowedRequest(relay + '/other', stable, relay), false);
  assert.equal(allowedRequest('http://127.0.0.1:4601/scrolller-media/~abc/a.jpg', stable, relay), false);
  const f = fixture(); f.input({ type: 'launch', url: pageFor('piecebypiece'), relay }); await turn();
  let allowed; f.ses.request({ url: media }, r => { allowed = !r.cancel; }); assert.equal(allowed, true);
  const g = fixture(); g.input({ type: 'launch', url: pageFor('piecebypiece'), relay: 'http://127.0.0.1:4600/evil' }); await turn();
  g.ses.request({ url: media }, r => { allowed = !r.cancel; }); assert.equal(allowed, false);
});

test('a page may reload itself; shell-reload loads the launch page again and waits for a fresh bridge', async () => {
  const page = pageFor('fuzz');
  assert.equal(samePage(`${stable}/fuzz/index.html?again=1`, new URL(page)), true);
  for (const bad of [`${stable}/dtrh/index.html`, 'https://other.test/fuzz/index.html', 'http://127.0.0.1:4567/fuzz/index.html'])
    assert.equal(samePage(bad, new URL(page)), false, bad);
  const f = fixture(); f.input({ type: 'launch', url: page }); await turn();
  const w = f.windows[0], web = w.webContents, event = { sender: web, senderFrame: web.mainFrame };
  let prevented = false;
  web.emit('will-navigate', { url: `${stable}/fuzz/index.html`, preventDefault: () => { prevented = true; } }); assert.equal(prevented, false);
  web.emit('will-navigate', { url: `${stable}/backroom/index.html`, preventDefault: () => { prevented = true; } }); assert.equal(prevented, true);
  f.ipcMain.emit('ccp:bridge-ready', event);
  f.input({ type: 'a', n: 1 }); assert.deepEqual(w.sent.at(-1), ['ccp:host-message', { type: 'a', n: 1 }]);
  web.emit('did-start-navigation', { isMainFrame: true, isSameDocument: false });
  f.input({ type: 'b', n: 2 }); assert.deepEqual(w.sent.at(-1), ['ccp:host-message', { type: 'a', n: 1 }]);
  f.ipcMain.emit('ccp:bridge-ready', event); assert.deepEqual(w.sent.at(-1), ['ccp:host-message', { type: 'b', n: 2 }]);
  w.url = null; f.input({ type: 'shell-reload' }); await turn();
  assert.equal(w.url, `${stable}/fuzz/index.html?ccp_t=${token}`);
  f.input({ type: 'c', n: 3 }); assert.deepEqual(w.sent.at(-1), ['ccp:host-message', { type: 'b', n: 2 }]);
});

test('shell-fullscreen toggles window fullscreen and media host forwards Origin/OPTIONS', async () => {
  const f = fixture(); f.input({ type: 'launch', url: pageFor('dtrh') }); await turn();
  const w = f.windows[0];
  f.input({ type: 'shell-fullscreen', on: true });
  assert.equal(w.fullscreen, true);
  f.input({ type: 'shell-fullscreen', on: false });
  assert.equal(w.fullscreen, false);
  f.input({ type: 'shell-fullscreen', on: 'yes' });
  assert.equal(w.fullscreen, false);

  const media = f.ses.handlers.https;
  const opt = media({
    url: 'https://ccp.assets/ccp.media-atlas/assets/images/a.png?px=256',
    method: 'OPTIONS',
    headers: new Headers({ origin: stable }),
  });
  assert.equal(opt.options.method, 'OPTIONS');
  assert.equal(opt.options.headers.get('origin'), stable);
  assert.equal(new URL(opt.target).pathname, '/ccp.media-atlas/assets/images/a.png');
  const atlasGet = media({
    url: 'https://ccp.assets/ccp.media-atlas/assets/images/a.png?px=256',
    method: 'GET',
    headers: new Headers({ origin: stable }),
  });
  assert.equal(atlasGet.options.headers.get('origin'), stable);
  assert.equal(media({ url: 'https://ccp.assets/ccp.expo/manifest.json', method: 'PUT', headers: new Headers() }).status, 403);
});

test('shell-video-cover yields fullscreen/visibility for covering videos and restores cleanly', async () => {
  const f = fixture(); f.input({ type: 'launch', url: `${origin}/dressing/room/index.html?ccp_t=${token}` }); await turn();
  const w = f.windows[0];
  w.setFullScreen(true);

  // Fullscreen video: exits fullscreen and hides shell so video is never occluded.
  f.input({ type: 'shell-video-cover', on: true, fullscreen: true });
  assert.equal(w.fullscreen, false);
  assert.equal(w.hidden, true);

  // Video ends: restores window without stealing focus and restores fullscreen.
  f.input({ type: 'shell-video-cover', on: false, fullscreen: false });
  assert.equal(w.hidden, false);
  assert.equal(w.shownInactive, true);
  assert.equal(w.fullscreen, true);

  // Floating video: exits fullscreen and blurs without hiding the shell window.
  w.blurred = false;
  f.input({ type: 'shell-video-cover', on: true, fullscreen: false });
  assert.equal(w.fullscreen, false);
  assert.equal(w.hidden, false);
  assert.equal(w.blurred, true);

  f.input({ type: 'shell-video-cover', on: false, fullscreen: false });
  assert.equal(w.fullscreen, true);
});
