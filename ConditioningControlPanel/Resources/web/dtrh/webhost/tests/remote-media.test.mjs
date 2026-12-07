// Node tests for VR wave 3 lane E: the Scrolller entries of the web manifest ride the kit server's same-origin
// pass-through (webhost/remoteMedia.js), so hostMedia.js offers them to the tube's WebGL cards with their
// "online" mark intact, and the headset's "via Scrolller" line (engine/xr/credit.js) follows the page's one mark.
// Proven with plain data, a fake xr, a fake THREE and a stub canvas; nothing here can say how the line reads in a
// headset or whether a picture really drew.
import test from 'node:test';
import assert from 'node:assert/strict';
import { routeRemote, passThroughUrl, REMOTE_PATH } from '../remoteMedia.js';
import { createXrCredit, installXrCredit, CREDIT_LAYOUT, CREDIT_FADE_MS, CREDIT_OPACITY } from '../../engine/xr/credit.js';
import * as kit from '../../engine/xr/ui/index.js';

globalThis.window = globalThis.window || {};
const { createHostMediaSource } = await import('../../hostMedia.js');

const CDN_IMG = 'https://images.scrolller.com/abc/def-1280x720.webp';
const CDN_CLIP = 'https://v.scrolller.com/ghi/jkl-640x360.webm';
const manifest = {
  images: [
    { name: 'mine.png', url: 'https://ccp.assets/images/mine.png' },
    { name: 'online100:Sub-1.webp', url: CDN_IMG },
  ],
  videos: [
    { name: 'online100:loop:Sub-2.webm', url: CDN_CLIP },
    { name: 'online100:Sub-3.webm', url: 'https://v.scrolller.com/x/clip.webm' },
  ],
  web: { scrolllerState: { wanted: true } },
};

test('Scrolller urls go onto the same-origin pass-through, the user\'s own files stay as they are', () => {
  const r = routeRemote(manifest);
  assert.equal(r.routed, 3);
  assert.equal(r.images[0].url, 'https://ccp.assets/images/mine.png');
  assert.equal(r.images[1].url, REMOTE_PATH + encodeURIComponent(CDN_IMG));
  assert.equal(decodeURIComponent(r.images[1].url.slice(REMOTE_PATH.length)), CDN_IMG);
  assert.equal(r.images[1].name, 'online100:Sub-1.webp', 'the online mark survives');
  assert.ok(!r.images[1].url.includes('/', REMOTE_PATH.length), 'the whole url is one path segment');
  assert.equal(passThroughUrl('https://a.scrolller.com/x?y=1#z'), '/__remote/https%3A%2F%2Fa.scrolller.com%2Fx%3Fy%3D1%23z');
  // a look-alike host is not Scrolller and is never routed
  const other = routeRemote({ images: [{ name: 'online100:x.webp', url: 'https://notscrolller.com/x.webp' }] });
  assert.equal(other.routed, 0);
  assert.equal(routeRemote(null).routed, 0);
});

test('routed entries reach the WebGL draws of hostMedia, still online, and raise the mark when shown', async () => {
  const media = createHostMediaSource();
  const r = routeRemote(manifest);
  media.setManifest({ images: r.images, videos: r.videos });
  const s = media.stats();
  assert.equal(s.images, 2, 'both pictures are in the pool the tube draws from');
  assert.equal(s.videos, 1, 'the long clip is a video entry');
  assert.equal(media.loopCount(), 1, 'the moving picture has its own door');
  assert.equal(media.hasOnline(), true);
  let online = null;
  for (let i = 0; i < 10 && !online; i++) { const d = media.drawKind('image'); if (d && d.online) online = d; }
  assert.ok(online, 'draw() can hand out the Scrolller picture');
  const got = await online.acquire();
  assert.ok(got.url.startsWith(REMOTE_PATH));
  assert.equal(got.online, true);
  // without the routing the CDN url would stay on the DOM-only road
  const raw = createHostMediaSource();
  raw.setManifest({ images: manifest.images, videos: [] });
  assert.equal(raw.stats().images, 1);
});

test('the page mark tells a listener of every touch, and a hold outlives the 12 s touch', async () => {
  const { sourceCredit } = await import('../../shared/sourceCredit.js');
  sourceCredit.clear();   // the test above showed a Scrolller picture: start from a mark that is down
  let heard = 0;
  const off = sourceCredit.onTouch(() => { heard++; sourceCredit.hold('web-tube'); });
  sourceCredit.touch(1);
  assert.equal(heard, 1);
  await new Promise((r) => setTimeout(r, 10));
  assert.equal(sourceCredit.visible(), true, 'held past the touch');
  sourceCredit.drop('web-tube');
  assert.equal(sourceCredit.visible(), false);
  off();
  sourceCredit.touch(1);
  assert.equal(heard, 1, 'unsubscribed');
  sourceCredit.clear();
});

// ---- the headset line ----
class V3 { constructor() { this.x = 0; this.y = 0; this.z = 0; } set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; } }
class Euler { constructor() { this.x = 0; this.y = 0; this.z = 0; this.order = 'XYZ'; } set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; } }
class Object3D {
  constructor() { this.position = new V3(); this.rotation = new Euler(); this.scale = new V3(); this.visible = true; this.userData = {}; this.children = []; this.parent = null; }
  add(o) { o.parent = this; this.children.push(o); }
  remove(o) { this.children = this.children.filter((c) => c !== o); o.parent = null; }
}
const THREE = {
  SRGBColorSpace: 'srgb', LinearMipmapLinearFilter: 1008,
  CanvasTexture: class { constructor(img) { this.image = img; this.uploads = 0; } set needsUpdate(v) { if (v) this.uploads++; } dispose() { this.disposed = true; } },
  MeshBasicMaterial: class { constructor(o) { Object.assign(this, { opacity: 1 }, o); } dispose() { this.disposed = true; } },
  PlaneGeometry: class { constructor(w, h) { this.parameters = { width: w, height: h }; } dispose() { this.disposed = true; } },
  Mesh: class extends Object3D { constructor(g, m) { super(); this.geometry = g; this.material = m; } },
  Group: class extends Object3D {},
};
const texts = [];
function stubCanvas(w, h) {
  const ctx = {
    font: '10px x', fillStyle: '', globalAlpha: 1, letterSpacing: '0px',
    measureText(s) { const px = Number((/(\d+)px/.exec(this.font) || [0, 10])[1]); return { width: String(s).length * px * 0.55 }; },
    fillText(s) { texts.push(s); }, clearRect() {}, save() {}, restore() {},
  };
  return { width: w, height: h, getContext: () => ctx };
}
function fakeXr() {
  const subs = { start: new Set(), end: new Set(), frame: new Set() };
  const targets = [];
  const headLocked = new THREE.Group();
  return {
    presenting: false, headLocked, rigLocked: new THREE.Group(), targets, subs,
    on(ev, fn) { subs[ev].add(fn); return () => subs[ev].delete(fn); },
    emit(ev, arg) { if (ev === 'start') this.presenting = true; if (ev === 'end') this.presenting = false; for (const f of [...subs[ev]]) f(arg); },
    addRayTarget(t) { targets.push(t); return () => {}; },
  };
}

test('the headset line mounts low in headLocked, reads "via Scrolller", and is never a ray target', () => {
  const xr = fakeXr();
  let up = false;
  const inst = installXrCredit({ THREE, kit, xr, credit: { visible: () => up }, createCanvas: stubCanvas });
  assert.equal(xr.headLocked.children.length, 0, 'nothing before the session starts');
  xr.emit('start');
  const mesh = xr.headLocked.children[0];
  assert.ok(mesh, 'mounted on start');
  assert.equal(mesh.name, 'xr-credit');
  assert.ok(texts.includes('via Scrolller'));
  assert.ok(CREDIT_LAYOUT.el <= -30, 'low in the view, under the HUD rows');
  assert.ok(Math.hypot(mesh.position.x, mesh.position.y, mesh.position.z) >= 0.6, 'never nearer than 0.6 m');
  assert.equal(xr.targets.length, 0);
  assert.equal(mesh.visible, false, 'hidden while no Scrolller picture is on screen');
  inst.dispose();
});

test('it eases in over at least 300 ms to 75 %, follows the page mark down, and frees everything on end', () => {
  const xr = fakeXr();
  let up = false;
  const inst = installXrCredit({ THREE, kit, xr, credit: { visible: () => up }, createCanvas: stubCanvas });
  xr.emit('start');
  const mesh = xr.headLocked.children[0];
  for (let i = 0; i < 30; i++) xr.emit('frame', 1 / 90);
  assert.equal(inst.state().opacity, 0, 'never up while the page mark is down');
  up = true;
  xr.emit('frame', 0.1);
  assert.ok(inst.state().opacity > 0 && inst.state().opacity < CREDIT_OPACITY, 'no jump to full strength');
  const steps = Math.ceil(CREDIT_FADE_MS / 1000 * 90);
  let t = 0.1;
  while (inst.state().opacity < CREDIT_OPACITY) { xr.emit('frame', 1 / 90); t += 1 / 90; }
  assert.ok(t >= CREDIT_FADE_MS / 1000 - 1e-6, `reached full in ${t.toFixed(3)} s, at least the 300 ms floor`);
  assert.ok(steps > 0);
  assert.equal(mesh.material.opacity, CREDIT_OPACITY);
  assert.equal(mesh.visible, true);
  up = false;
  for (let i = 0; i < 40; i++) xr.emit('frame', 1 / 90);
  assert.equal(inst.state().opacity, 0);
  assert.equal(mesh.visible, false);
  const { material, geometry } = mesh;
  const texture = material.map;
  xr.emit('end');
  assert.equal(xr.headLocked.children.length, 0);
  assert.ok(texture.disposed && material.disposed && geometry.disposed, 'texture, material and geometry freed');
  assert.equal(xr.subs.frame.size, 0, 'no frame listener left');
  // a second session mounts a fresh line
  xr.emit('start');
  assert.equal(xr.headLocked.children.length, 1);
  inst.dispose();
  assert.equal(xr.headLocked.children.length, 0);
  assert.equal(xr.subs.start.size + xr.subs.end.size + xr.subs.frame.size, 0);
});

test('a session already presenting at install mounts at once; a broken mark source reads as down', () => {
  const xr = fakeXr();
  xr.presenting = true;
  const inst = installXrCredit({ THREE, kit, xr, credit: { visible: () => { throw new Error('x'); } }, createCanvas: stubCanvas });
  assert.equal(xr.headLocked.children.length, 1);
  xr.emit('frame', 1);
  assert.equal(inst.state().opacity, 0);
  inst.dispose();
  const bare = createXrCredit({ THREE, kit, credit: { visible: () => true }, createCanvas: stubCanvas });
  bare.tick(1);
  assert.equal(bare.state().mounted, false);
});

// ---- VR wave 12, lane A: no videos on the website ----
// The website's feed (scripts/dtrh-vr-web-ext/host/index.js toManifest over the campus provider's PICTURE and GIF
// pages) names every moving thing online100:loop:<id> and hands over no plain clip, so the video doors drew null.
const { clipsFromLoops } = await import('../remoteMedia.js');
const relay = (u) => '/api/backroom/m?u=' + encodeURIComponent(u);
const siteFeed = {
  images: [{ name: 'online100:a.jpg', url: CDN_IMG }],
  videos: [
    { name: 'online100:loop:b.mp4', url: 'https://v.scrolller.com/b/b-640x360.mp4' },
    { name: 'online100:loop:c.mp4', url: 'https://v.scrolller.com/c/c-640x360.mp4' },
  ],
};

test('wave 12: on the site shape, before the fix, no video door can draw (the cause)', () => {
  const src = createHostMediaSource();
  src.setManifest(routeRemote(siteFeed, relay));
  assert.equal(src.stats().videos, 0);
  assert.equal(src.loopCount(), 2);
  for (let i = 0; i < 20; i++) {
    assert.equal(src.drawKind('video'), null);
    assert.equal(src.drawDom('video'), null);
  }
});

test('wave 12: clipsFromLoops lists each loop again as a plain clip, so every video door draws one, still online', () => {
  const routed = clipsFromLoops(routeRemote(siteFeed, relay));
  assert.equal(routed.clipsFromLoops, 2);
  assert.equal(routed.videos.length, 4);
  assert.deepEqual(routed.videos.slice(2).map((e) => e.name), ['online100:b.mp4', 'online100:c.mp4']);
  assert.equal(routed.videos[2].url, routed.videos[0].url, 'the same relay url, nothing new fetched');
  const src = createHostMediaSource();
  src.setManifest(routed);
  assert.equal(src.stats().videos, 2);
  assert.equal(src.loopCount(), 2, 'the moving pictures keep their own pool');
  for (let i = 0; i < 20; i++) {
    const k = src.drawKind('video');
    assert.ok(k && k.kind === 'video' && k.online, 'drawKind video: the Private Show and the tube cards');
    const d = src.drawDom('video');
    assert.ok(d && d.kind === 'video' && d.online, 'drawDom video: the WATCH bubble');
  }
});

test('wave 12: a manifest with a plain clip, or with no loops, is handed on untouched', () => {
  const kit = routeRemote(manifest);   // the kit's shape: one loop and one plain clip
  const k = clipsFromLoops(kit);
  assert.equal(k.clipsFromLoops, 0);
  assert.deepEqual(k.videos, kit.videos);
  const none = clipsFromLoops(routeRemote({ images: siteFeed.images, videos: [] }, relay));
  assert.equal(none.clipsFromLoops, 0);
  assert.equal(none.videos.length, 0);
  assert.equal(clipsFromLoops(null).clipsFromLoops, 0);
});
