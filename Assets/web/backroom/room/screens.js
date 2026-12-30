/* ============================================================================
 * backroom/room/screens.js - the room's four wall screens, plus whatever Room
 * Service has switched on (two more packs of wall screens, four and six, and
 * the ceiling projection); scene.js hands them all in as one mesh list.
 *
 * Pictures come from the media feed (CONTRACT 5): the room asks once for a deal
 * under the station id `room` and puts the player's own GIFs on the walls,
 * playing (gif.js, ImageDecoder), or as a still first frame where the page
 * cannot decode them. Anything the feed marks
 * `fallback`, anything that will not load or is not CORS-readable, and a feed
 * that times out all mean the default house art with its captions.
 *
 * The preview's file picker is gone: nothing here reads a local file.
 * Pictures turn every 9 s through a brief silent static handoff; a still room holds them.
 *
 * GIF COST CAP: only pictures on a screen inside the camera frustum advance,
 * each at most MAX_FPS (gif.js) into a texture of at most MAX_EDGE px, with at
 * most MAX_DECODES_PER_FRAME new decodes started per rendered frame. A held
 * room (a station open) renders nothing, so nothing advances. Still (reduced
 * motion, Calm, Motion still) shows the first frame.
 * ==========================================================================*/

import * as T from 'three';
import { labelTexture } from './fixtures.js';
import { animatedSource } from './gif.js';
import { refusedMedia } from './media-limits.js';
import { quality } from '../shared/quality.js';
import { createScreenAnimationBudget, wallMediaPlan, wallMaxEdge } from './screen-animation-budget.js';
import { terminateGifWorkers } from './image-frames.js';
import { screenTransition } from './screen-transition.js';
import { createScreenDeal } from './screen-deal.js';
import { sourceCredit, isScrolllerGif } from '../shared/source-credit.js';
import { createMediaAtlas, MEDIA_ATLAS_ROUTE } from '../../shared/mediaAtlas.js';
import { isSoftwareGpu } from '../../shared/quality.js';

/** The walls hold the room's one "via Scrolller" mark while their gallery carries a Scrolller picture. */
const CREDIT_KEY = 'room-walls';

export const TURN_S = 9;
const SCREEN_ASPECT = 2.12 / 1.22;
const VIDEO_URL_RE = /\.(mp4|webm|mov|m4v)(\?|#|$)/i;
/* Owner, 2026-09-16: "the screens do not change the gif/vid only the ceiling does". They did change - every
 * 18 s, which is past the length of a look - and they barely played: ONE decode could start per 83 ms across
 * every screen on the wall, so four pictures on screen at once advanced at three frames a second each. The
 * per-source clock in gif-decode.js is the real cap (one decode in flight, never above MAX_FPS, only inside
 * the frustum, nothing at all while a station holds the room), so this budget is a per-FRAME batch now and
 * not a second global throttle on top of it. The ceiling projector keeps its own faster turn (4.5 s). */
// Full keeps source clocks; Performance starts at most four decodes per 1/6 s.

function material(first, caption, atlasTex, sharedTime, sharedStill, sharedTilePx) {
  if (atlasTex && T.GLSL3) {
    return new T.ShaderMaterial({
      glslVersion: T.GLSL3,
      uniforms: {
        glitch: { value: 0 }, glitchFrame: { value: 0 }, grid: { value: 0 },
        a: { value: first }, b: { value: first }, ratioA: { value: 1.6 }, ratioB: { value: 1.6 }, mixAmount: { value: 0 },
        ax: { value: first }, ay: { value: first }, bx: { value: first }, by: { value: first },
        ratioAx: { value: 1 }, ratioAy: { value: 1 }, ratioBx: { value: 1 }, ratioBy: { value: 1 },
        panelsA: { value: 1 }, panelsB: { value: 1 },
        titleA: { value: caption }, titleB: { value: caption }, showTitles: { value: 1 },
        screen: { value: SCREEN_ASPECT }, cover: { value: 0 },
        useAtlas: { value: 0 }, atlas: { value: atlasTex },
        atlasTime: sharedTime, atlasStill: sharedStill, atlasTilePx: sharedTilePx,
        metaA: { value: new T.Vector4(0, 1, 1, 0) }, metaAx: { value: new T.Vector4(0, 1, 1, 0) }, metaAy: { value: new T.Vector4(0, 1, 1, 0) },
        metaB: { value: new T.Vector4(0, 1, 1, 0) }, metaBx: { value: new T.Vector4(0, 1, 1, 0) }, metaBy: { value: new T.Vector4(0, 1, 1, 0) },
      },
      vertexShader: 'out vec2 v;void main(){v=uv;gl_Position=projectionMatrix*modelViewMatrix*vec4(position,1.);}',
      fragmentShader: `precision highp float;
precision highp sampler2DArray;
out vec4 pc_fragColor;
#define gl_FragColor pc_fragColor
uniform sampler2D a,b,ax,ay,bx,by,titleA,titleB;
uniform sampler2DArray atlas;
uniform float glitch,glitchFrame,grid,showTitles,ratioA,ratioB,ratioAx,ratioAy,ratioBx,ratioBy,panelsA,panelsB,mixAmount,screen,cover;
uniform float useAtlas,atlasTime,atlasStill,atlasTilePx;
uniform vec4 metaA,metaAx,metaAy,metaB,metaBx,metaBy;
in vec2 v;
float noise(vec2 p){return fract(sin(dot(p,vec2(127.1,311.7)))*43758.5453);}
vec2 fitUv(float ratio,vec2 point,float aspect,float fill){
  vec2 uv=point-.5;
  uv.x+=(noise(vec2(floor(point.y*28.),glitchFrame))-.5)*.09*glitch;
  if(fill>.5){if(ratio>aspect)uv.x*=aspect/ratio;else uv.y*=ratio/aspect;}
  else{if(ratio>aspect)uv.y*=ratio/aspect;else uv.x*=aspect/ratio;}
  return uv+.5;
}
vec4 pic2d(sampler2D tex,float ratio,vec2 point,float aspect,float fill){
  vec2 uv=fitUv(ratio,point,aspect,fill);
  if(min(uv.x,uv.y)<0.||max(uv.x,uv.y)>1.)return vec4(.022,.012,.033,1.);
  return texture(tex,uv);
}
vec4 picAtlas(vec4 meta,float ratio,vec2 point,float aspect,float fill){
  vec2 uv=fitUv(ratio,point,aspect,fill);
  if(min(uv.x,uv.y)<0.||max(uv.x,uv.y)>1.)return vec4(.022,.012,.033,1.);
  float cols=max(meta.y,1.);
  float frames=max(meta.z,1.);
  float idx=(atlasStill<.5&&frames>1.5)?mod(floor(atlasTime*meta.w),frames):0.;
  float col=mod(idx,cols);
  float row=floor(idx/cols);
  float insetScale=.5+clamp(cols-1.,0.,1.);
  float halfTexel=min(.25,insetScale*cols/max(atlasTilePx,1.));
  vec2 cellUv=vec2((col+clamp(uv.x,halfTexel,1.-halfTexel))/cols,(row+clamp(uv.y,halfTexel,1.-halfTexel))/cols);
  return texture(atlas,vec3(cellUv,floor(meta.x+.5)));
}
vec4 mosaic2d(sampler2D mainTex,sampler2D leftTex,sampler2D rightTex,float r,float rl,float rr,float panels){
  if(panels<1.5)return pic2d(mainTex,r,v,screen,cover);
  float col=min(panels-1.,floor(v.x*panels));vec2 uv=vec2(fract(v.x*panels),v.y);
  if(uv.x<.006||uv.x>.994)return vec4(.035,.012,.05,1.);
  if(col<.5)return pic2d(leftTex,rl,uv,screen/panels,1.);
  if(col<1.5)return pic2d(mainTex,r,uv,screen/panels,1.);
  return pic2d(rightTex,rr,uv,screen/panels,1.);
}
vec4 mosaicAtlas(vec4 mMain,vec4 mLeft,vec4 mRight,float r,float rl,float rr,float panels){
  if(panels<1.5)return picAtlas(mMain,r,v,screen,cover);
  float col=min(panels-1.,floor(v.x*panels));vec2 uv=vec2(fract(v.x*panels),v.y);
  if(uv.x<.006||uv.x>.994)return vec4(.035,.012,.05,1.);
  if(col<.5)return picAtlas(mLeft,rl,uv,screen/panels,1.);
  if(col<1.5)return picAtlas(mMain,r,uv,screen/panels,1.);
  return picAtlas(mRight,rr,uv,screen/panels,1.);
}
vec4 tiles2d(){
  vec2 uv=fract(v*vec2(3.,2.));float tile=floor(v.x*3.)+3.*floor(v.y*2.);float aspect=screen*2./3.;
  if(uv.x<.004||uv.y<.004)return vec4(.035,.012,.05,1.);
  if(tile<.5)return pic2d(a,ratioA,uv,aspect,1.);
  if(tile<1.5)return pic2d(ax,ratioAx,uv,aspect,1.);
  if(tile<2.5)return pic2d(ay,ratioAy,uv,aspect,1.);
  if(tile<3.5)return pic2d(b,ratioB,uv,aspect,1.);
  if(tile<4.5)return pic2d(bx,ratioBx,uv,aspect,1.);
  return pic2d(by,ratioBy,uv,aspect,1.);
}
vec4 tilesAtlas(){
  vec2 uv=fract(v*vec2(3.,2.));float tile=floor(v.x*3.)+3.*floor(v.y*2.);float aspect=screen*2./3.;
  if(uv.x<.004||uv.y<.004)return vec4(.035,.012,.05,1.);
  if(tile<.5)return picAtlas(metaA,ratioA,uv,aspect,1.);
  if(tile<1.5)return picAtlas(metaAx,ratioAx,uv,aspect,1.);
  if(tile<2.5)return picAtlas(metaAy,ratioAy,uv,aspect,1.);
  if(tile<3.5)return picAtlas(metaB,ratioB,uv,aspect,1.);
  if(tile<4.5)return picAtlas(metaBx,ratioBx,uv,aspect,1.);
  return picAtlas(metaBy,ratioBy,uv,aspect,1.);
}
void main(){
  if(useAtlas>.5){
    gl_FragColor=grid>.5?tilesAtlas():mix(mosaicAtlas(metaA,metaAx,metaAy,ratioA,ratioAx,ratioAy,panelsA),mosaicAtlas(metaB,metaBx,metaBy,ratioB,ratioBx,ratioBy,panelsB),mixAmount);
  }else{
    gl_FragColor=grid>.5?tiles2d():mix(mosaic2d(a,ax,ay,ratioA,ratioAx,ratioAy,panelsA),mosaic2d(b,bx,by,ratioB,ratioBx,ratioBy,panelsB),mixAmount);
  }
  if(showTitles>.5&&v.y>.82){vec2 tv=vec2(v.x,(v.y-.82)/.18);gl_FragColor=mix(texture(titleA,tv),texture(titleB,tv),mixAmount);}
  float grain=noise(floor(v*vec2(280.,160.))+vec2(glitchFrame,glitchFrame*3.));
  float scan=.5+.5*sin(v.y*460.+glitchFrame);
  vec3 snow=mix(vec3(.055,.035,.08),vec3(.34,.27,.39),grain)*(.8+.2*scan);
  gl_FragColor.rgb=mix(gl_FragColor.rgb,snow,glitch*.76);
  #include <colorspace_fragment>
}`,
    });
  }
  return new T.ShaderMaterial({
    uniforms: { glitch: {value:0}, glitchFrame: {value:0}, grid: {value:0}, a: { value: first }, b: { value: first }, ratioA: { value: 1.6 }, ratioB: { value: 1.6 }, mixAmount: { value: 0 },
      ax: {value:first}, ay: {value:first}, bx: {value:first}, by: {value:first},
      ratioAx: {value:1}, ratioAy: {value:1}, ratioBx: {value:1}, ratioBy: {value:1}, panelsA: {value:1}, panelsB: {value:1},
      titleA: { value: caption }, titleB: { value: caption }, showTitles: { value: 1 }, screen: { value: SCREEN_ASPECT }, cover: { value: 0 } },
    vertexShader: 'varying vec2 v;void main(){v=uv;gl_Position=projectionMatrix*modelViewMatrix*vec4(position,1.);}',
    fragmentShader: `uniform sampler2D a,b,ax,ay,bx,by,titleA,titleB;
uniform float glitch,glitchFrame,grid,showTitles,ratioA,ratioB,ratioAx,ratioAy,ratioBx,ratioBy,panelsA,panelsB,mixAmount,screen,cover;varying vec2 v;
float noise(vec2 p){return fract(sin(dot(p,vec2(127.1,311.7)))*43758.5453);}
vec4 pic(sampler2D tex,float ratio,vec2 point,float aspect,float fill){vec2 uv=point-.5;uv.x+=(noise(vec2(floor(point.y*28.),glitchFrame))-.5)*.09*glitch;if(fill>.5){if(ratio>aspect)uv.x*=aspect/ratio;else uv.y*=ratio/aspect;}else{if(ratio>aspect)uv.y*=ratio/aspect;else uv.x*=aspect/ratio;}uv+=.5;
if(min(uv.x,uv.y)<0.||max(uv.x,uv.y)>1.)return vec4(.022,.012,.033,1.);return texture2D(tex,uv);}
vec4 mosaic(sampler2D mainTex,sampler2D leftTex,sampler2D rightTex,float r,float rl,float rr,float panels){
if(panels<1.5)return pic(mainTex,r,v,screen,cover);
float col=min(panels-1.,floor(v.x*panels));vec2 uv=vec2(fract(v.x*panels),v.y);
if(uv.x<.006||uv.x>.994)return vec4(.035,.012,.05,1.);
if(col<.5)return pic(leftTex,rl,uv,screen/panels,1.);
if(col<1.5)return pic(mainTex,r,uv,screen/panels,1.);
return pic(rightTex,rr,uv,screen/panels,1.);}
vec4 tiles(){
vec2 uv=fract(v*vec2(3.,2.));float tile=floor(v.x*3.)+3.*floor(v.y*2.);float aspect=screen*2./3.;
if(uv.x<.004||uv.y<.004)return vec4(.035,.012,.05,1.);
if(tile<.5)return pic(a,ratioA,uv,aspect,1.);
if(tile<1.5)return pic(ax,ratioAx,uv,aspect,1.);
if(tile<2.5)return pic(ay,ratioAy,uv,aspect,1.);
if(tile<3.5)return pic(b,ratioB,uv,aspect,1.);
if(tile<4.5)return pic(bx,ratioBx,uv,aspect,1.);
return pic(by,ratioBy,uv,aspect,1.);}
void main(){gl_FragColor=grid>.5?tiles():mix(mosaic(a,ax,ay,ratioA,ratioAx,ratioAy,panelsA),mosaic(b,bx,by,ratioB,ratioBx,ratioBy,panelsB),mixAmount);
if(showTitles>.5&&v.y>.82){vec2 tv=vec2(v.x,(v.y-.82)/.18);gl_FragColor=mix(texture2D(titleA,tv),texture2D(titleB,tv),mixAmount);}
// A low-contrast interference band, never a full-screen white flash.
float grain=noise(floor(v*vec2(280.,160.))+vec2(glitchFrame,glitchFrame*3.));
float scan=.5+.5*sin(v.y*460.+glitchFrame);
vec3 snow=mix(vec3(.055,.035,.08),vec3(.34,.27,.39),grain)*(.8+.2*scan);
gl_FragColor.rgb=mix(gl_FragColor.rgb,snow,glitch*.76);
#include <colorspace_fragment>
}`,
  });
}

/** CONTRACT 5: media urls are ccp.assets (the player's folders) or this page's own origin, nothing else. */
function allowed(url) {
  if (typeof url !== 'string') return false;
  try { const u = new URL(url, location.href); return (u.protocol === 'https:' && u.host === 'ccp.assets') || u.origin === location.origin; } catch (e) { return false; }
}

function prep(t) {
  const image=t.image, edge=Math.max(image?.width||0,image?.height||0);
  if(edge>512){
    const canvas=document.createElement('canvas');canvas.width=Math.max(1,Math.round(image.width*512/edge));canvas.height=Math.max(1,Math.round(image.height*512/edge));
    canvas.getContext('2d').drawImage(image,0,0,canvas.width,canvas.height);
    t.dispose();t=new T.CanvasTexture(canvas);
  }
  t.colorSpace = T.SRGBColorSpace; t.flipY = false; return t;
}

/**
 * @param {Object} o  { meshes, ads:[{url, caption}], media: () => Promise<media frame>, log }
 */
export async function createScreens(o) {
  const loader = new T.TextureLoader();
  loader.setCrossOrigin('anonymous');
  const still = (texture) => ({ texture, tick: null, animated: false });
  const art = await Promise.all(o.ads.map((ad) => loader.loadAsync(ad.url).then(prep).catch(() => null)));
  const house = [], captions = [];
  art.forEach((t, i) => { if (t) { house.push(still(t)); captions.push(labelTexture(o.ads[i].caption)); } });
  if (!house.length) {
    const c = document.createElement('canvas'); c.width = c.height = 4;
    house.push(still(prep(new T.CanvasTexture(c)))); captions.push(labelTexture(''));
  }
  const { atlas: canAtlas, pictures } = wallMediaPlan(!!(typeof T.DataArrayTexture === 'function' && T.GLSL3
    && (!o.renderer || !o.renderer.capabilities || o.renderer.capabilities.isWebGL2)));
  let swRender = false;
  if (canAtlas && o.renderer?.getContext) {
    try {
      const gl = o.renderer.getContext();
      const dbg = gl?.getExtension?.('WEBGL_debug_renderer_info');
      if (dbg) swRender = isSoftwareGpu(gl.getParameter(dbg.UNMASKED_RENDERER_WEBGL));
    } catch { /* ignore */ }
  }
  const atlas = canAtlas ? createMediaAtlas({
    tier: quality.performance ? 'mid' : 'high',
    swRender,
    atlasRoute: MEDIA_ATLAS_ROUTE,
    minInitialReady: 2,
    turnS: 24,
  }) : null;
  const sharedTime = { value: 0 };
  const sharedStill = { value: 0 };
  const sharedTilePx = { value: atlas ? atlas.tilePx : 256 };
  let atlasActive = false, lastUpdateT = 0, atlasFaceCount = 0;

  let gallery = house, custom = false, epoch = 0, decodes = 0, disposed = false;
  const faces = createScreenDeal(house.length);
  for (const m of o.meshes) { m.material = material(house[0].texture, captions[0], atlas?.texture || null, sharedTime, sharedStill, sharedTilePx); m.material.uniforms.screen.value=m.userData.screenAspect||SCREEN_ASPECT;m.material.uniforms.cover.value=m.userData.screenCover?1:0; }
  const frustum = new T.Frustum(), viewProj = new T.Matrix4();
  const due = new Set();
  let dealing = false, mediaBusyUntil = 0, refreshAt = Infinity, sourceVersion = 0;
  // #1371 landed the budget factory, its import and its note, but never built one and left the
  // call site naming the helper it replaced - so room/screens.js threw ReferenceError every frame
  // and scene.js stopped drawing after it. The factory owns the clock+cursor this used to hold.
  const screenBudget = createScreenAnimationBudget();
  const sourceChanged = () => { sourceVersion++; refreshAt = -Infinity; };
  window.addEventListener('br-media-changed', sourceChanged);
  window.addEventListener('pagehide', terminateGifWorkers);
  const controller = new AbortController();
  const free = src => src.dispose ? src.dispose() : src.texture.dispose();

  /** @param t ambient seconds  @param camera the room camera  @param isStill hold first frames */
  function update(t, camera, isStill) {
    if ((!isStill || refreshAt === -Infinity) && !dealing && t >= refreshAt) { refreshAt = t + 72; void deal(() => t); }
    const dt = lastUpdateT > 0 ? Math.max(0, Math.min(0.25, t - lastUpdateT)) : 0;
    lastUpdateT = t;
    if (atlas && atlasActive) {
      sharedTime.value = t;
      sharedStill.value = isStill ? 1 : 0;
      atlas.update(dt);
    }
    const since = Math.max(0, t - epoch);
    if (camera) frustum.setFromProjectionMatrix(viewProj.multiplyMatrices(camera.projectionMatrix, camera.matrixWorldInverse));
    due.clear();
    // #1451: a screen hidden with its pack holds nothing, so its pictures go to the screens still up.
    const up = o.meshes.map((mesh) => { for (let p = mesh; p; p = p.parent) if (!p.visible) return false; return true; });
    o.meshes.forEach((mesh, i) => { if (!up[i]) faces.release(i); });
    const count = atlasActive ? Math.max(1, atlas.readyCount) : gallery.length;
    if (atlasActive && atlasFaceCount !== count) { atlasFaceCount = count; faces.reset(count); }
    const ratio = (idxOrSrc) => {
      if (atlasActive) return atlas.slotBinding(idxOrSrc).aspect || 1;
      return idxOrSrc.texture.image.width / idxOrSrc.texture.image.height;
    };
    o.meshes.forEach((mesh, i) => {
      if (!up[i]) return;
      const u = mesh.material.uniforms;
      const turn=mesh.userData.screenTurn||TURN_S;
      const state=screenTransition(since,turn,isStill,count,i);
      u.glitch.value=state.glitch;u.glitchFrame.value=state.frame;
      const grid=!!mesh.userData.screenGrid;u.grid.value=grid?1:0;
      const panels = item => custom && !mesh.userData.screenCover && ratio(item) < u.screen.value * .8
        ? Math.min(count, 3, Math.max(2, Math.round(u.screen.value / ratio(item)))) : 1;
      // One face per turn, held by screen-deal.js: the picture swaps where the old mix stepped from a to b
      // (half way through the static), and no two screens up at once share a picture while the deal has
      // another one free. The projector's six tiles are one face.
      const face = faces.hold(i, state.index + state.mix, grid ? 6 : (k) => panels(atlasActive ? k : gallery[k]));
      if (u.useAtlas) u.useAtlas.value = atlasActive ? 1 : 0;
      if (atlasActive) {
        const bind = (j) => atlas.slotBinding(face[Math.min(j, face.length - 1)]);
        const bA = bind(0), bAx = bind(1), bAy = bind(2);
        const bB = grid ? bind(3) : bA, bBx = grid ? bind(4) : bAx, bBy = grid ? bind(5) : bAy;
        u.metaA.value.set(bA.layer, bA.cols, bA.frames, bA.fps);
        u.metaAx.value.set(bAx.layer, bAx.cols, bAx.frames, bAx.fps);
        u.metaAy.value.set(bAy.layer, bAy.cols, bAy.frames, bAy.fps);
        u.metaB.value.set(bB.layer, bB.cols, bB.frames, bB.fps);
        u.metaBx.value.set(bBx.layer, bBx.cols, bBx.frames, bBx.fps);
        u.metaBy.value.set(bBy.layer, bBy.cols, bBy.frames, bBy.fps);
        u.ratioA.value = bA.aspect; u.ratioAx.value = bAx.aspect; u.ratioAy.value = bAy.aspect;
        u.ratioB.value = bB.aspect; u.ratioBx.value = bBx.aspect; u.ratioBy.value = bBy.aspect;
        u.panelsA.value = panels(face[0]); u.panelsB.value = panels(grid ? face[Math.min(3, face.length - 1)] : face[0]);
      } else {
        const at = (j) => gallery[face[Math.min(j, face.length - 1)]];
        const a = at(0), extrasA = [at(1), at(2)];
        const b = grid ? at(3) : a, extrasB = grid ? [at(4), at(5)] : extrasA;
        u.a.value = a.texture; u.b.value = b.texture;
        u.ratioA.value = ratio(a); u.ratioB.value = ratio(b);
        u.panelsA.value=panels(a);u.panelsB.value=panels(b);
        for(const [name,src] of [['ax',extrasA[0]],['ay',extrasA[1]],['bx',extrasB[0]],['by',extrasB[1]]]) {
          u[name].value=src.texture;u['ratio'+name[0].toUpperCase()+name[1]].value=ratio(src);
        }
        const shown = grid ? face.length : Math.min(face.length, u.panelsA.value);
        if (camera && face.some((k, j) => j < shown && gallery[k].tick) && frustum.intersectsObject(mesh))
          for (let j = 0; j < shown; j++) due.add(gallery[face[j]]);
      }
      u.mixAmount.value = 0;
      u.showTitles.value = custom || mesh.userData.screenNoTitles ? 0 : 1;
      u.titleA.value = u.titleB.value = captions[face[0] % captions.length];
    });
    if (!atlasActive) decodes += screenBudget([...due], performance.now(), isStill, quality.performance);
  }

  /** Ask the feed; swap in the player's pictures when at least one loads. Never throws. */
  async function deal(now) {
    if (disposed || dealing) return 0;
    dealing = true; mediaBusyUntil = performance.now() + 750; const version = sourceVersion;
    try {
    let frame = null;
    try { frame = await o.media(); } catch (e) { frame = null; }
    const gifs = frame && Array.isArray(frame.gifs) ? frame.gifs : [];
    const urls = [...new Set(gifs.filter((g) => g && g.src !== 'fallback' && allowed(g.url)).map((g) => g.url))].slice(0, pictures);
    if (atlas && urls.length) {
      const entries = urls.map((url) => ({ url, kind: VIDEO_URL_RE.test(url) ? 'video' : 'image' }));
      const settled = await atlas.setSources(entries);
      if (disposed || version !== sourceVersion) return 0;
      if (settled && settled.ready > 0) {
        const previous = custom && !atlasActive ? gallery : [];
        atlasActive = true; custom = true; epoch = now(); atlasFaceCount = atlas.readyCount; faces.reset(atlasFaceCount);
        mediaBusyUntil = performance.now() + 750;
        try {
          const online = urls.some((u) => gifs.some((g) => g && g.url === u && isScrolllerGif(g)));
          if (online) sourceCredit.hold(CREDIT_KEY); else sourceCredit.drop(CREDIT_KEY);
        } catch (e) { /* the credit never breaks a deal */ }
        previous.forEach(free);
        return settled.ready;
      }
    }
    const maxEdge = wallMaxEdge({ mobile: !!o.mobile, performance: quality.performance });
    const results=new Array(urls.length);let next=0;
    await Promise.all([0,1].map(async()=>{while(next<urls.length&&!disposed){const index=next++,u=urls[index];results[index]=await (async()=>{
      let playing;
      try { playing = await animatedSource(u, { signal: controller.signal, maxEdge }); }
      catch(error) { if (refusedMedia(error)) return null; playing = null; }
      if (playing) return playing;
      if (controller.signal.aborted || VIDEO_URL_RE.test(u)) return null;
      const t = await loader.loadAsync(u).then(prep).catch(() => null);
      return t && t.image && t.image.width > 0 ? still(t) : null;
    })();}}));
    const loaded=results.filter(Boolean);
    if (disposed || version !== sourceVersion) { loaded.forEach(src => src.dispose ? src.dispose() : src.texture.dispose()); return 0; }
    if (!loaded.length) { if (urls.length && o.log) o.log('wall pictures: none readable, house art stays'); return 0; }
    const previous = custom && !atlasActive ? gallery : [];
    atlasActive = false; gallery = loaded; custom = true; epoch = now(); faces.reset(loaded.length);
    mediaBusyUntil = performance.now() + 750;
    try {
      const online = urls.some((u, k) => results[k] && gifs.some((g) => g && g.url === u && isScrolllerGif(g)));
      if (online) sourceCredit.hold(CREDIT_KEY); else sourceCredit.drop(CREDIT_KEY);
    } catch (e) { /* the credit never breaks a deal */ }
    previous.forEach(free);
    return loaded.length;
    } finally { dealing = false; refreshAt = version !== sourceVersion ? -Infinity : now() + 72; }
  }

  return {
    update, deal,
    get mediaBusy() { return !disposed && (dealing || performance.now() < mediaBusyUntil); },
    dispose() {
      disposed = true; dealing = false; mediaBusyUntil = 0;
      controller.abort(); window.removeEventListener('br-media-changed', sourceChanged);
      window.removeEventListener('pagehide', terminateGifWorkers);
      sourceCredit.drop(CREDIT_KEY);
      if (atlas) atlas.dispose();
      for (const src of new Set([...house, ...gallery])) src.dispose ? src.dispose() : src.texture.dispose();
      terminateGifWorkers();
      captions.forEach(t => t.dispose());
      // One transition ShaderMaterial per screen, made here, so it is freed here too.
      for (const mesh of o.meshes) if (mesh.material) mesh.material.dispose();
    },
    get pictures() { return custom ? (atlasActive ? atlas.readyCount : gallery.length) : 0; },
    /** Test seam: how many pictures can play, frames decoded so far, decodes started. */
    get animation() {
      if (atlasActive) {
        let anim = 0;
        for (let i = 0; i < atlas.readyCount; i++) if (atlas.slotBinding(i).frames > 1) anim++;
        return { animated: anim, frames: anim, decodes };
      }
      return { animated: gallery.filter((g) => g.animated).length, frames: gallery.reduce((s, g) => s + (g.frames || 0), 0), decodes };
    },
  };
}
