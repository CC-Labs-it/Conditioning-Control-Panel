import {createFollowingWords} from './following-words.js';
import {createCollectionTrail} from './collection-trail.js';
import {words as trailWords,wordSizes} from './following-words.js';
import {defaultLook,wordPalettes,wordScales,paintWord,stampWord,wordFace} from './word-looks.js';
import {TOUCH_TRAIL,createWordRings,wordRingLayout,tapGate} from './touch-trail.js';

const styles = {
  trail: { spacing: 3, spread: 6, size: 1, life: 650, capacity: 384, starEvery: 5 },
  starburst: { spacing: 2.3, spread: 14, size: 1.65, life: 850, capacity: 700, starEvery: 3 },
  word_comet: { spacing: 1.8, spread: 24, size: 1.35, life: 1000, capacity: 1100, starEvery: 3 },
};
const noise = index => { const n = Math.sin(index * 127.1 + 311.7) * 43758.5453; return n - Math.floor(n); };

// Input and painting use the same active clock. One buffer serves the game and the shop sample.
export function createTrailRenderer(tier, stage=1) {
  const overlay=createFollowingWords();
  const particles=styles[tier]?createDust(tier,overlay.move):createCollectionTrail(tier,stage,overlay.move);
  const rings=createWordRings();
  const bursts=tapGate({gap:TOUCH_TRAIL.particleGap,alive:TOUCH_TRAIL.particleRings,life:TOUCH_TRAIL.particleLife});
  return {
    move:particles.move,
    /* The tap form (touch-trail.js): this trail's own particles on the tap's circle, and, with words on, a word ring.
       button: the main button's box when the tap landed near it, so the words stand clear of its label. */
    tap(x,y,now,{withWords=false,button=null,view=null}={}){
      overlay.leave();
      const laid=bursts.accept(now)?particles.ring(x,y,now):0;
      const ring=withWords?rings.add(x,y,now,{button,label:button,words:trailWords.length,view}):null;
      return laid>0||!!ring;
    },
    leave(){particles.leave();overlay.leave();},
    clear(){particles.clear();overlay.clear();rings.clear();bursts.reset();},
    draw(g,now,palette,withWords=tier==='word_comet',look){
      const strength=withWords?.6:1;
      const count=styles[tier]?particles.draw(g,now,palette,strength):particles.draw(g,now,strength);
      if(withWords)overlay.draw(g,now,palette,look);
      const ringWords=drawWordRings(g,rings,now,palette,look);
      return count || Number(withWords&&overlay.alive(now)) || ringWords;
    }
  };
}
/* The word ring: the trail's own words in the player's look, standing round the tap, wobbling as the ring turns. */
function drawWordRings(g,rings,now,palette,look=defaultLook){
  const live=rings.live(now);if(!live.length)return 0;
  look||=defaultLook;
  const colors=wordPalettes[look.palette]?.a?wordPalettes[look.palette]:palette;
  const scale=wordScales[look.size]||1,face=wordFace(g);
  let drawn=0;
  for(const ring of live){
    for(const w of wordRingLayout(ring,now)){
      if(w.alpha<=.006)continue;
      const index=(ring.first+w.slot)%trailWords.length;
      g.save();g.translate(w.x,w.y);g.rotate(w.tilt);
      // A Bold word is stamped from its sprite (word-looks.js stampWord); the moving looks paint live.
      const text=trailWords[index],size=wordSizes[index]*scale;
      if(!stampWord(g,{text,size,grow:w.grow,slot:w.slot,alpha:w.alpha,colors,style:look.style,face}))
        paintWord(g,{text,x:0,y:0,size:size*w.grow,slot:w.slot,time:now,alpha:w.alpha,colors,style:look.style,face});
      g.restore();drawn++;
    }
  }
  return drawn;
}
const TAU = Math.PI * 2;
function createDust(tier,onEmit) {
  const style = styles[tier], comet = tier === 'word_comet';
  const dust = Array.from({length: style.capacity}, () => ({}));
  let serial = 0, count = 0, last = null, carry = 0;
  function emit(x, y, at) {
    onEmit(x,y,at);
    const i = serial++, star = i % style.starEvery === 0;
    Object.assign(dust[i % dust.length], {
      x: x + (noise(i) - .5) * style.spread, y: y + (noise(i + 2) - .5) * style.spread,
      size: style.size * (star ? 2.5 + noise(i + 4) * 2 : .55 + noise(i + 3) * .95),
      at, star, life: tier === 'trail' && star ? 850 : style.life, index: i,
      vx: (noise(i + 8) - .5) * 18, vy: -4 - noise(i + 9) * 12, angle: noise(i + 5) * Math.PI * 2,
    });
    count = Math.min(count + 1, dust.length);
  }
  function move(x, y, now) {
    if (!last || now - last.at >= 950) {
      carry = 0;
      last = {x,y,at:now}; emit(x,y,now);
      return;
    }
    const dx = x - last.x, dy = y - last.y, distance = Math.hypot(dx,dy);
    if (!distance) return;
    const spacing = Math.max(style.spacing, distance/120);
    for (let along = spacing - carry; along <= distance; along += spacing) {
      const f = along / distance;
      emit(last.x + dx*f, last.y + dy*f, now);
    }
    carry = (carry + distance) % spacing;
    last = {x,y,at:now};

  }
  /* A tap: the trail's own dust laid on the tap's circle, each grain leaving it outward. */
  function ring(cx, cy, at) {
    last = null; carry = 0;
    const n = TOUCH_TRAIL.dust[tier] || 28, r = TOUCH_TRAIL.ringRadius, phase = noise(serial) * TAU;
    for (let k = 0; k < n; k++) {
      const a = phase + k * TAU / n, i = serial++, star = i % style.starEvery === 0;
      const rr = r + (noise(i) - .5) * style.spread * .35, speed = TOUCH_TRAIL.dustSpeed * (.55 + .9 * noise(i + 8));
      Object.assign(dust[i % dust.length], {
        x: cx + Math.cos(a) * rr, y: cy + Math.sin(a) * rr,
        size: style.size * (star ? 2.5 + noise(i + 4) * 2 : .55 + noise(i + 3) * .95),
        at, star, life: tier === 'trail' && star ? 850 : style.life, index: i,
        vx: Math.cos(a) * speed, vy: Math.sin(a) * speed - 6, angle: noise(i + 5) * TAU,
      });
    }
    count = Math.min(count + n, dust.length);
    return n;
  }
  function draw(g, now, palette, strength) {
    let visible = 0;
    for(let n=0;n<count;n++) {
      const p=dust[(serial-count+n)%dust.length],age=now-p.at,t=age/p.life;
      if(t>=1)continue;
      visible++;
      const radius=p.size*(1-t*.65),shade=p.index%10;
      let color=p.index%2 ? palette.b : palette.a;
      if(comet && shade<8) color=shade<4?'#ffd76a':'#64eaff';
      if(tier==='trail' && p.star && p.index%2) color='#fff4c9';
      g.save();g.translate(p.x+p.vx*age/1000,p.y+p.vy*age/1000);g.rotate(p.angle+t*.5);
      g.globalAlpha=(1-t)**1.5*(p.star?1:.8)*(comet?.42:1)*strength;g.fillStyle=color;g.beginPath();
      if(p.star){
        g.shadowColor=color;g.shadowBlur=comet?1:tier==='starburst'?4:0;
        for(let k=0;k<8;k++){const a=k*Math.PI/4,r=k%2?radius*(comet?.12:.22):radius;g.lineTo(Math.cos(a)*r,Math.sin(a)*r);}
        g.closePath();
      }else g.arc(0,0,radius,0,Math.PI*2);
      g.fill();g.restore();
    }
    if(!visible)count=0;
    return visible;
  }
  return {move,ring,draw,leave(){last=null;},clear(){count=0;last=null;}};
}
