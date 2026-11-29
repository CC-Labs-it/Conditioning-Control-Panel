import {DEMOS} from './kit.js';
import {createTrailRenderer} from '../unlocks/basics/trail-renderer.js';
import {trailForm} from '../unlocks/basics/touch-trail.js';

/* The demo shows the form the player will get: a cursor path, or on a screen with only a finger the tap form
   (touch-trail.js), a tap here and there with the trail played round it. */
const fingerOnly=win=>!!win?.matchMedia?.('(pointer: coarse)').matches&&!win.matchMedia('(any-pointer: fine)').matches;
const TAPS=[[.3,.42],[.68,.6],[.5,.36],[.36,.66],[.7,.38]];

// Register after the generated defaults so even the original Stardust card uses the live effect.
export function registerTrailDemos(){
  for(const tier of ['trail','starburst','word_comet']){
    DEMOS[tier]=kit=>{
      kit.page('#19152c');
      const doc=kit.el.ownerDocument,canvas=doc.createElement('canvas');
      canvas.width=kit.W;canvas.height=kit.H;kit.el.appendChild(canvas);
      const g=canvas.getContext('2d'),trail=createTrailRenderer(tier);
      const css=getComputedStyle(document.body);
      const colors={a:css.getPropertyValue('--niche').trim()||'#a58bff',b:css.getPropertyValue('--niche-2').trim()||'#ff4fa8'};
      const touch=trailForm(fingerOnly(doc.defaultView)?'touch':'mouse')==='touch';
      let next=0,tapN=0;
      kit.frame((dt,time)=>{
        const now=time*1000;
        if(touch){
          if(now>=next){const [fx,fy]=TAPS[tapN++%TAPS.length];trail.tap(kit.W*fx,kit.H*fy,now,{withWords:tier==='word_comet',view:{width:kit.W,height:kit.H}});next=now+900;}
          g.clearRect(0,0,kit.W,kit.H);trail.draw(g,now,colors);
          return;
        }
        const x=kit.W*(.5+.38*Math.sin(time*3.4)),y=kit.H*(.5+.26*Math.sin(time*5));
        trail.move(x,y,now);g.clearRect(0,0,kit.W,kit.H);
        trail.draw(g,now,colors);
        g.fillStyle=colors.a;g.beginPath();g.arc(x,y,2.5,0,Math.PI*2);g.fill();
      });
    };
  }
}
