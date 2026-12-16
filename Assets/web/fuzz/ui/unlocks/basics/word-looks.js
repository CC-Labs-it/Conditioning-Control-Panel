import {paintCharged} from './charged-lettering.js';
import {fixOn} from '../../perf.js';
export const EDITOR_PRICE = 12000;
export const wordPalettes = {
  theme: {name:'Mod colors'}, candy:{name:'Candy',a:'#ff89c6',b:'#bca3ff'},
  lagoon:{name:'Lagoon',a:'#60e8e0',b:'#89bfff'}, solar:{name:'Solar',a:'#ffce65',b:'#ff9272'},
  orchid:{name:'Orchid',a:'#d19dff',b:'#fa80dc'}, frost:{name:'Frost',a:'#eefaff',b:'#a2d8ff'},
};
export const wordStyles = {
  bold:'Bold', outline:'Outline', flicker:'Neon flicker', bounce:'Glossy bounce',
  radiate:'Radiating', electric:'Electric',
};
export const wordScales = {small:.8, medium:1, large:1.25, jumbo:1.55};
export const defaultLook = Object.freeze({palette:'theme',style:'bold',size:'medium'});

export function readWordLook(value={}){
  return {
    palette:Object.hasOwn(wordPalettes,value?.palette)?value.palette:defaultLook.palette,
    style:Object.hasOwn(wordStyles,value?.style)?value.style:defaultLook.style,
    size:Object.hasOwn(wordScales,value?.size)?value.size:defaultLook.size,
  };
}

const roundedFace='ShopRound, "Arial Rounded MT Bold", sans-serif';
export function wordFace(g){
  return g.canvas?.ownerDocument?.documentElement?.hasAttribute('data-bubble-type')
    ? roundedFace : '"Segoe UI Black", "Arial Black", "Segoe UI", sans-serif';
}

// Paint the same glyph in the live trail and the shop swatch. The position and
// opacity belong to the trail so each style inherits the same coast and fade.
export function paintWord(g,{text,x,y,size,slot,time,alpha,colors,style,face=wordFace(g)}){
  const main=slot%2?colors.b:colors.a,other=slot%2?colors.a:colors.b;
  const phase=time*.001+slot*.74;
  g.save();
  g.font='900 '+size+'px '+face;
  g.textAlign='center';g.textBaseline='middle';g.lineJoin='round';
  const width=g.measureText(text).width;
  g.globalAlpha=alpha;g.strokeStyle=main;g.fillStyle=main;g.lineWidth=.55;
  if(style==='bold'){
    if(face===roundedFace){g.strokeStyle='#382b40';g.lineWidth=Math.max(1.2,size*.13);}
    g.strokeText(text,x,y);g.fillText(text,x,y);g.restore();return width;
  }
  g.translate(x,y);
  if(style==='electric'){
    paintCharged(g,{text,size,width,main,other,phase,alpha});
  }else if(style==='outline'){
    // An open glass face with a colored bevel and a narrow light running along the lip.
    g.lineWidth=Math.max(1.6,size*.087);g.strokeStyle=other;
    g.globalAlpha=alpha*.55;g.strokeText(text,0,size*.065);
    const glint=g.createLinearGradient(-width*.5,0,width*.5,0);
    const center=.15+.70*(.5+.5*Math.sin(phase*2));
    glint.addColorStop(0,main);glint.addColorStop(center-.1,main);
    glint.addColorStop(center,'#ffffff');glint.addColorStop(center+.1,other);glint.addColorStop(1,other);
    g.globalAlpha=alpha;g.strokeStyle=glint;g.lineWidth=Math.max(.95,size*.055);g.strokeText(text,0,0);
  }else if(style==='bounce'){
    // A wave of lacquered letters compresses on contact, then lifts along the word.
    const shine=g.createLinearGradient(0,-size*.38,0,size*.4);
    shine.addColorStop(0,'#ffffff');shine.addColorStop(.14,main);shine.addColorStop(.41,main);
    shine.addColorStop(.47,'#fcf9ff');shine.addColorStop(.55,main);shine.addColorStop(1,other);
    for(let i=0;i<text.length;i++){
      const letter=text[i];if(letter===' ')continue;
      const center=g.measureText(text.slice(0,i+1)).width-g.measureText(letter).width/2-width/2;
      const hop=Math.max(0,Math.sin(phase*4.1-i*.57));
      const impact=Math.max(0,Math.cos(phase*4.1-i*.57))**7;
      g.save();g.translate(center,-size*.26*hop);g.rotate(-.045*hop);
      g.scale(1+.075*impact,1+.055*hop-.075*impact);
      g.fillStyle=other;g.fillText(letter,0,size*.085);
      g.fillStyle=shine;g.fillText(letter,0,0);g.restore();
    }
  }else if(style==='flicker'){
    const dip=Math.max(0,Math.cos(phase*4.5))**8;
    g.lineWidth=size*.14;g.strokeStyle='#231632';g.strokeText(text,0,0);
    g.globalAlpha=alpha*(.78-.27*dip);g.shadowColor=main;g.shadowBlur=size*.28;
    g.strokeStyle=main;g.lineWidth=Math.max(1.8,size*.09);g.strokeText(text,0,0);
    g.shadowBlur=0;g.fillStyle=other;g.globalAlpha=alpha*.32;g.fillText(text,0,0);
    g.globalAlpha=alpha*(.93-.22*dip);g.strokeStyle='#fff5fc';g.lineWidth=Math.max(.65,size*.036);g.strokeText(text,0,0);
  }else if(style==='radiate'){
    // Two expanding impressions leave the original letterforms crisp.
    for(const offset of [0,.5]){
      const wave=(phase*.78+offset)%1;
      g.save();g.globalAlpha=alpha*.60*(1-wave)**1.4;g.scale(1+.32*wave,1+.93*wave);
      g.lineWidth=.75;g.strokeStyle=offset?other:main;g.strokeText(text,0,0);g.restore();
    }
    for(let i=0;i<8;i++){
      const a=i*Math.PI/4+.18,life=(phase*.78+i*.37)%1;
      const x=Math.cos(a)*(width*.5+size*.14+7*life),y=Math.sin(a)*size*(.45+.38*life);
      g.globalAlpha=alpha*.66*Math.sin(Math.PI*life);g.strokeStyle=i%2?main:other;g.lineWidth=.85;
      g.beginPath();g.moveTo(x,y);g.lineTo(x+Math.cos(a)*size*.17,y+Math.sin(a)*size*.17);g.stroke();
    }
    g.globalAlpha=alpha;g.fillStyle=main;g.fillText(text,0,0);
  }
  g.restore();
  return width;
}

/* ---- trail word sprites (hectic-run round, 2026-11-30, handoff-1130/tc-beta-perf PLAN.md lane A) ----
 * Tapping fast laid word rings whose every word was set in a font, measured, stroked and filled again on every frame
 * of a canvas as big as the screen (about half of a mashing frame in mid game). A Bold word is the same picture from
 * one frame to the next, so it is drawn once into a small sprite and stamped. The stroke and the fill sit in two cells
 * of one sprite and are stamped one over the other at the word's alpha, as paintWord lays them, so a fading word and
 * the Rounded face's dark rim come out as before. The sprite is drawn at the canvas's own scale and the word's full
 * size; a ring's grow and turn scale and rotate the stamp. The looks that move inside the glyph (Neon flicker, Glossy
 * bounce, Radiating, Electric) and Outline keep their live drawing, and a face whose font is still loading draws live
 * until it is in, so no sprite keeps a stand-in font. Lever `heat-trailSprites=0` on a tune host (ui/perf.js). */
const SPRITES = fixOn('trailSprites');
const SPRITE_CAP = 96;
const sprites = new Map();
const readyFonts = new Set();
function fontReady(doc, font) {
  if (readyFonts.has(font)) return true;
  let ok = false;
  try { ok = doc.fonts?.check ? doc.fonts.check(font) : true; } catch { ok = false; }
  if (ok) readyFonts.add(font);
  return ok;
}
function wordSprite(doc, text, size, face, main, density) {
  const key = text + '|' + size + '|' + face + '|' + main + '|' + density;
  let s = sprites.get(key);
  if (s) return s;
  const font = '900 ' + size + 'px ' + face;
  if (!fontReady(doc, font)) return null;
  const canvas = doc.createElement('canvas'), sg = canvas.getContext('2d');
  if (!sg) return null;
  const rounded = face === roundedFace;
  const rim = rounded ? '#382b40' : main, line = rounded ? Math.max(1.2, size * .13) : .55;
  sg.font = font;
  const width = sg.measureText(text).width, pad = line / 2 + 2;
  const cw = Math.ceil((width + 2 * pad) * density), ch = Math.ceil((size * 1.4 + 2 * pad) * density);
  canvas.width = cw * 2; canvas.height = ch;   // a resize resets the context: set it up after
  sg.setTransform(density, 0, 0, density, 0, 0);
  sg.font = font; sg.textAlign = 'center'; sg.textBaseline = 'middle'; sg.lineJoin = 'round';
  sg.strokeStyle = rim; sg.lineWidth = line; sg.strokeText(text, cw / 2 / density, ch / 2 / density);
  sg.fillStyle = main; sg.fillText(text, cw * 1.5 / density, ch / 2 / density);
  if (sprites.size >= SPRITE_CAP) sprites.clear();
  s = { canvas, cw, ch };
  sprites.set(key, s);
  return s;
}

/** Stamp a Bold trail word from its sprite, centred on (x, y) under the context's current transform, at `grow` times
 *  its size. False when it cannot (another style, no page, the lever off, a font still loading): paint it live then. */
export function stampWord(g, { text, x = 0, y = 0, size, slot, alpha, colors, style, face = wordFace(g), grow = 1 }) {
  if (!SPRITES || style !== 'bold') return false;
  const doc = g.canvas?.ownerDocument;
  if (!doc?.createElement || typeof g.getTransform !== 'function') return false;
  const m = g.getTransform(), density = Math.round(Math.hypot(m.a, m.b) * 4) / 4;
  if (!(density > 0)) return false;
  const s = wordSprite(doc, text, size, face, slot % 2 ? colors.b : colors.a, density);
  if (!s) return false;
  const w = s.cw / density * grow, h = s.ch / density * grow, left = x - w / 2, top = y - h / 2, was = g.globalAlpha;
  g.globalAlpha = alpha;
  g.drawImage(s.canvas, 0, 0, s.cw, s.ch, left, top, w, h);
  g.drawImage(s.canvas, s.cw, 0, s.cw, s.ch, left, top, w, h);
  g.globalAlpha = was;
  return true;
}
