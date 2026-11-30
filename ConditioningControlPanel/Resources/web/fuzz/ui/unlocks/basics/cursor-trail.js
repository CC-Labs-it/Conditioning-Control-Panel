import {readWordLook,defaultLook} from './word-looks.js';
import {trailCollection} from '../../../data/trail-collection.js';
import {createTrailRenderer} from './trail-renderer.js';
import {gateOpen} from '../../shop-gates.js';
import {touchWanted} from './touch-trail.js';
import {frameRect,viewSize} from '../../perf.js';

/* fix1 (2026-11-30, owner on the phone beta: "pressing the button makes the bouncing buttons skip a frame"): the trail's
 * canvas covers the screen, and it left the page the frame after its last particle, so every press of a steady tapping
 * put a full-screen layer back (a new backing store to allocate and upload) and took it away again a second later. It now stays
 * on the page, cleared and not drawn, for this long after its last particle, so a run of presses keeps one layer. */
export const TRAIL_LINGER_MS = 4000;

export function mountCursorTrail(ctx) {
  const doc=ctx.layer('fx').ownerDocument, win=doc.defaultView;
  let canvas=null, g=null;
  let look=defaultLook;
  let renderer,renderKey='',dirty=false,width=0,height=0,density=0,calm=false,lastLive=0;
  function clear(){
    if(!canvas)return;
    renderer?.clear();dirty=false;g.clearRect(0,0,width,height);canvas.dataset.particles='0';
  }
  function selectTier(){
    const enabled=id=>ctx.has(id)&&ctx.switches.isOn(id);
    // A retained Look can own its upgrade before the usual prerequisites on a new run.
    const baseOn=!ctx.has('trail')||enabled('trail');
    const starsOn=!ctx.has('starburst')||enabled('starburst');
    let tier=null;
    if(baseOn){
      if(starsOn&&enabled('word_comet'))tier='word_comet';
      else if(enabled('starburst'))tier='starburst';
      else if(enabled('trail'))tier='trail';
    }
    const preferred=ctx.state.store.cursorKit?.trail;
    if(preferred==='none')tier=null;
    else if(baseOn && preferred && enabled(preferred) && (preferred!=='word_comet'||starsOn))tier=preferred;
    const prefs=ctx.state.store.cursorKit;
    look=prefs?.wordEditor===true?readWordLook(prefs.wordLook):defaultLook;
    const family=trailCollection.find(item=>item.id===preferred);
    const rank=Math.min(3,Math.floor(prefs?.stages?.[preferred]||0));
    const custom=family&&rank>0&&enabled('trail');
    const effect=custom?family.id:tier;
    const stage=custom?Math.max(1,Math.min(rank,prefs.stage||1)):1;
    const owner=custom?'trail':tier;
    if(owner!==ctx.item.id){
      if(renderer){
        clear();renderer=null;canvas.hidden=true;delete canvas.dataset.cursorTrail;
        canvas.width=canvas.height=1;width=height=density=0;
      }
      return;
    }
    const nextKey=effect+':'+stage;
    if(renderer&&renderKey===nextKey)return;
    if(renderer)clear();
    renderKey=nextKey;
    canvas??=ctx.el('canvas','position:fixed;inset:0;width:100%;height:100%;pointer-events:none;',null,'fx');
    /* The phone's live budget (ui/live-budget.js) seats two painting canvases and takes turns among the rest, so in a
       busy late game a short trail would wait out other owners' turns hidden. It costs nothing at rest (hidden, no draw,
       from the frame after its last particle) and paints only about a second after a touch, under the tap caps in
       touch-trail.js, so it sits free. */
    canvas.setAttribute('data-seat-free','');
    g=canvas.getContext('2d');renderer=createTrailRenderer(effect,stage);
    canvas.hidden=false;canvas.dataset.cursorTrail=effect;canvas.dataset.trailStage=String(stage);canvas.dataset.particles='0';
  }
  /* Following words belong to Word Comet (owner 2026-11-08); a save that bought the word editor keeps them. */
  const wordsOn=()=>gateOpen(ctx.state,'words')&&(ctx.state.store.cursorKit?.words??(ctx.has('word_comet')&&ctx.switches.isOn('word_comet')));
  /* A sheet, a card or the pause card covers the page: a finger there is working a menu, not playing. */
  const covered=e=>!!(doc.querySelector('[data-phone-sheet]')||e.target?.closest?.('#phone-sheet,#cards,.backdrop,#pause,dialog,[role=dialog]'));
  function move(e){
    if(!renderer||ctx.paused||ctx.gentle||ctx.reduced||doc.hidden)return;
    if(e.pointerType==='touch'&&covered(e))return;
    renderer.move(e.clientX,e.clientY,ctx.state.clock);dirty=true;
  }
  /* Under a finger (touch-trail.js): a tap plays the trail round the tap's circle; a mouse or pen keeps the trail. */
  function down(e){
    if(!renderer||!touchWanted({pointerType:e.pointerType,paused:ctx.paused||ctx.state.ended,calm:ctx.gentle||ctx.reduced,hidden:doc.hidden,covered:covered(e)}))return;
    const near=ctx.button?.el?frameRect(ctx.button.el):null;   // fix1: this frame's rect, no reflow inside the press
    const button=near&&near.width?{left:near.left,top:near.top,width:near.width,height:near.height}:null;
    const vs=viewSize();   // hectic-run round: the viewport read once (ui/perf.js), never a layout read inside the press
    if(renderer.tap(e.clientX,e.clientY,ctx.state.clock,{withWords:wordsOn(),button,view:{width:vs.w,height:vs.h}})){dirty=true;if(canvas.hidden)canvas.hidden=false;}
  }
  const lift=e=>{if(e.pointerType==='touch')renderer?.leave();};
  const leave=()=>renderer?.leave();
  selectTier();
  // Cursor feedback stays at full strength. One steady family keeps each purchase's solo without ambient dimming.
  ctx.stage.register('trail',s=>{if(canvas)canvas.style.opacity=s>=.999?'':s.toFixed(3);});
  ctx.on('buy',selectTier);ctx.on('switch',selectTier);ctx.on('cursor-style',selectTier);
  win.addEventListener('pointermove',move,{passive:true});
  win.addEventListener('pointerdown',down,{capture:true,passive:true});
  win.addEventListener('pointerup',lift,{passive:true});win.addEventListener('pointercancel',lift,{passive:true});
  doc.addEventListener('pointerleave',leave);win.addEventListener('blur',leave);
  ctx.frame(()=>{
    if(!renderer)return;
    if(ctx.gentle||ctx.reduced){if(!calm)clear();calm=true;return;}
    calm=false;
    if(!dirty){if(!canvas.hidden&&win.performance.now()-lastLive>=TRAIL_LINGER_MS)canvas.hidden=true;return;}
    const dpr=Math.min(2,win.devicePixelRatio||1),vs=viewSize();   // no innerWidth read (a layout read) in the frame
    if(width!==vs.w||height!==vs.h||dpr!==density){
      width=vs.w;height=vs.h;density=dpr;
      canvas.width=Math.ceil(width*dpr);canvas.height=Math.ceil(height*dpr);g.setTransform(dpr,0,0,dpr,0,0);
    }
    g.clearRect(0,0,width,height);
    const p=ctx.palette();
    const colors=p.themes.length===1?{a:p.a,b:p.spiral[1]}:p;
    const words=wordsOn();
    const visible=renderer.draw(g,ctx.state.clock,colors,words,look);
    canvas.dataset.particles=String(visible);dirty=visible>0;
    // No particles: off the page once TRAIL_LINGER_MS have passed without one (a full-screen layer is not free on a phone,
    // and neither is making it again on every press).
    if(visible){lastLive=win.performance.now();if(canvas.hidden)canvas.hidden=false;}
  });
  ctx.on('pause',leave);ctx.on('suspend',clear);ctx.on('ending',clear);
  ctx.cleanup(()=>{win.removeEventListener('pointermove',move);win.removeEventListener('pointerdown',down,true);win.removeEventListener('pointerup',lift);win.removeEventListener('pointercancel',lift);doc.removeEventListener('pointerleave',leave);win.removeEventListener('blur',leave);clear();});
  return {};
}
