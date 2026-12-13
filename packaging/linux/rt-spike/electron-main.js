// rt-linux-spike/electron-main.js - one URL in a bare Electron window: the "our own Chromium for the game" candidate
// (download on first race). `electron electron-main.js <url>`; SPIKE_WEBGPU=1 adds the Linux WebGPU switches,
// SPIKE_SIZE=1920x1080, SPIKE_INFO=<file> gets the engine facts. Quits when the page title says SPIKE-DONE.
const fs = require('fs');

function displayArea(d) {
  return (d && (d.workArea || d.bounds)) || { x: 0, y: 0, width: 0, height: 0 };
}

function isHorizontalDisplay(d) {
  const a = displayArea(d);
  return a.width > 0 && a.height > 0 && a.width >= a.height;
}

/** Pick horizontal display: prefer primary if horizontal, else top-right horizontal (y asc, x+width desc). */
function pickHorizontalDisplay(displays, primary) {
  const list = Array.isArray(displays) ? displays.filter(Boolean) : [];
  if (primary && isHorizontalDisplay(primary)) return primary;
  const horizontal = list.filter(isHorizontalDisplay).sort((a, b) => {
    const aa = displayArea(a);
    const ab = displayArea(b);
    return aa.y - ab.y || (ab.x + ab.width) - (aa.x + aa.width);
  });
  return horizontal[0] || primary || list[0] || null;
}

function centerBoundsForDisplay(display, width, height) {
  const wa = displayArea(display);
  const w = Math.max(1, Number(width) || 1920);
  const h = Math.max(1, Number(height) || 1080);
  const x = Math.round(wa.x + Math.max(0, (wa.width - w) / 2));
  const y = Math.round(wa.y + Math.max(0, (wa.height - h) / 2));
  return { x, y, width: w, height: h, workArea: wa };
}

function isElectronMain(proc) {
  return !!(proc && proc.versions && proc.versions.electron) && proc.type === 'browser';
}

function hasOzonePlatformArg(argv) {
  return Array.isArray(argv) && argv.some((a) => a === '--ozone-platform' || String(a).startsWith('--ozone-platform='));
}

function shouldForceX11Ozone(argv = process.argv, env = process.env) {
  if (hasOzonePlatformArg(argv)) return false;
  return Boolean((env && env.DISPLAY) || (env && env.SPIKE_WEBGPU === '1'));
}

if (isElectronMain(process)) {
  const { app, BrowserWindow, screen } = require('electron');

  const url = process.argv.find((a) => a.startsWith('http://127.0.0.1'));
  const [w, h] = (process.env.SPIKE_SIZE || '1920x1080').split('x').map(Number);
  // Chromium Wayland + Vulkan/WebGPU can return 0,0,0,0 from Canvas2D.getImageData; force X11 unless overridden.
  if (shouldForceX11Ozone(process.argv, process.env)) {
    app.commandLine.appendSwitch('ozone-platform', 'x11');
  }
  app.commandLine.appendSwitch('ignore-gpu-blocklist');
  app.commandLine.appendSwitch('autoplay-policy', 'no-user-gesture-required');
  if (process.env.SPIKE_SW_RENDER === '1' || process.env.CCP_RACE_SW_RENDER === '1') {
    app.commandLine.appendSwitch('enable-unsafe-swiftshader');
  }
  if (process.env.SPIKE_WEBGPU === '1') {
    app.commandLine.appendSwitch('enable-unsafe-webgpu');
    app.commandLine.appendSwitch('enable-features', 'Vulkan,WebGPU');
  }
  const info = {
    electron: process.versions.electron,
    chrome: process.versions.chrome,
    webgpuSwitches: process.env.SPIKE_WEBGPU === '1',
    session: process.env.XDG_SESSION_TYPE || null,
    renderGone: null,
    timedOut: false,
    targetDisplay: null,
    windowBounds: null,
  };
  let done = false;
  let win = null;
  function finish() {
    if (done) return;
    done = true;
    if (win && !win.isDestroyed()) {
      try { info.windowBounds = win.getBounds(); } catch (e) { /* best effort */ }
    }
    try { if (process.env.SPIKE_INFO) fs.writeFileSync(process.env.SPIKE_INFO, JSON.stringify(info, null, 1)); } catch (e) { /* best effort */ }
    app.quit();
  }
  app.whenReady().then(async () => {
    info.gpuFeatures = app.getGPUFeatureStatus();
    try {
      const g = await app.getGPUInfo('basic');
      info.gpuDevices = g.gpuDevice;
      info.glRenderer = g.auxAttributes && g.auxAttributes.glRenderer;
    } catch (e) {
      info.gpuInfo = String(e);
    }
    const target = pickHorizontalDisplay(screen.getAllDisplays(), screen.getPrimaryDisplay());
    const centered = centerBoundsForDisplay(target, w, h);
    info.targetDisplay = target ? { id: target.id, bounds: target.bounds, workArea: target.workArea } : null;
    win = new BrowserWindow({
      width: centered.width,
      height: centered.height,
      x: centered.x,
      y: centered.y,
      show: true,
      backgroundColor: '#0b0a12',
      title: 'Racing Thoughts spike (Electron)',
      webPreferences: { backgroundThrottling: false, contextIsolation: true, sandbox: true },
    });
    const place = () => {
      if (!win || win.isDestroyed()) return;
      win.setPosition(centered.x, centered.y);
      win.focus();
    };
    place();
    win.once('ready-to-show', () => {
      if (!win || win.isDestroyed()) return;
      win.show();
      place();
    });
    win.once('show', place);
    win.webContents.setAudioMuted(true);   // every test browser starts muted (owner rule)
    win.webContents.on('page-title-updated', (_e, t) => { if (t === 'SPIKE-DONE') setTimeout(finish, 500); });
    win.webContents.on('render-process-gone', (_e, d) => { info.renderGone = d; finish(); });
    setTimeout(() => { info.timedOut = true; finish(); }, Number(process.env.SPIKE_TIMEOUT || 600) * 1000);
    win.loadURL(url);
  });
  app.on('window-all-closed', finish);
}

module.exports = { pickHorizontalDisplay, centerBoundsForDisplay, isHorizontalDisplay, displayArea, hasOzonePlatformArg, shouldForceX11Ozone };
