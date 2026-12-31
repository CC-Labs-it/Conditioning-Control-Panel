// The control panel: outfit, hair, body and face sliders, camera presets and LIFE's buttons.
import { TINTS } from '../stage/parts.js';

export const HAIR_PRESETS = [
  { id: 'blonde', label: 'Blonde', hex: '#d9c6a0' },
  { id: 'platinum', label: 'Platinum', hex: '#e8dccb' },
  { id: 'strawberry', label: 'Strawberry', hex: '#d98a5f' },
  { id: 'brunette', label: 'Brunette', hex: '#5a3a26' },
  { id: 'pink', label: 'Pink', hex: '#ee8fb8' },
];

export const EYE_PRESETS = [
  { label: 'Blue', hex: '#7fa6c9' }, { label: 'Green', hex: '#7fae84' }, { label: 'Hazel', hex: '#9a7a4e' },
  { label: 'Brown', hex: '#6a4630' }, { label: 'Grey', hex: '#9aa4ad' },
];

const el = (tag, attrs = {}, ...kids) => {
  const e = document.createElement(tag);
  for (const [k, v] of Object.entries(attrs)) {
    if (k === 'class') e.className = v;
    else if (k.startsWith('on')) e.addEventListener(k.slice(2), v);
    else if (k === 'style') e.style.cssText = v;
    else e.setAttribute(k, v);
  }
  for (const k of kids) if (k != null) e.append(k);
  return e;
};

export function prettyMorph(name) {
  let n = name.replace(/^Body_\s*/, '');
  n = n.replace(/SizePos$/, ' +').replace(/SizeNeg$/, ' -').replace(/Pos$/, ' +').replace(/Neg$/, ' -');
  n = n.replace(/([a-z])([A-Z])/g, '$1 $2').trim();
  return n.charAt(0).toUpperCase() + n.slice(1).toLowerCase().replace(/ \+$/, ' +');
}

export function createPanel(root, ctx) {
  const { parts, look, morphs, cam, manifest, open } = ctx;
  const panel = el('div', { class: 'panel' + (open ? '' : ' closed') });
  const toggled = () => { const closed = panel.classList.contains('closed'); chev.textContent = closed ? 'show' : 'hide'; cam.setShift(closed ? 0 : 296); };
  const head = el('div', { class: 'panel-head', onclick: () => { panel.classList.toggle('closed'); toggled(); } },
    el('span', { class: 'title' }, el('span', { class: 'dot' }), 'Companion'));
  const chev = el('span', { class: 'chev' }, open ? 'hide' : 'show');
  head.append(chev);
  const body = el('div', { class: 'panel-body' });
  panel.append(head, body);
  root.replaceChildren(panel);
  toggled();

  const section = (title, isOpen = true) => {
    const d = el('details', { class: 'sec' });
    d.open = isOpen;
    d.append(el('summary', {}, title));
    body.append(d);
    return d;
  };

  // Camera
  const camSec = section('View');
  const camRow = el('div', { class: 'row' });
  const camBtns = {};
  for (const [id, label] of [['full', 'Full'], ['portrait', 'Portrait'], ['face', 'Face']]) {
    camBtns[id] = el('button', { class: 'chip', onclick: () => { cam.go(id); markCam(); } }, label);
    camRow.append(camBtns[id]);
  }
  const orbitBtn = el('button', { class: 'chip', onclick: () => { cam.setOrbit(!cam.orbit()); orbitBtn.classList.toggle('on', cam.orbit()); } }, 'Drift');
  orbitBtn.classList.toggle('on', cam.orbit());
  camRow.append(orbitBtn);
  camSec.append(camRow);
  const markCam = () => { for (const [id, b] of Object.entries(camBtns)) b.classList.toggle('on', cam.current() === id); };
  markCam();

  // Outfit
  const outfits = parts.outfits();
  if (outfits.length) {
    const sec = section('Outfit');
    const btns = [];
    // Whole looks from manifest.looks. A look may carry morphs (PinupHeels: 1) and a
    // `lift` in metres: the model root goes up by it so the heels stand on the ground. ?outfit=<look id> picks one.
    const looks = manifest.looks || [];
    const lookMorphs = new Set(looks.flatMap((l) => Object.keys(l.morphs || {})));
    const firstObj = parts.list().find((p) => p.obj)?.obj;
    let modelRoot = firstObj;
    while (modelRoot && modelRoot.parent && !modelRoot.parent.isScene) modelRoot = modelRoot.parent;
    const baseY = modelRoot ? modelRoot.position.y : 0;
    const lookBtns = [];
    const base = new Set(parts.baseLayer ? parts.baseLayer() : []);
    // The current look: every one of its pieces worn and no other piece beyond the base layer.
    const currentLook = () => looks.find((l) => {
      const ids = new Set(l.parts);
      return l.parts.every((id) => parts.isWorn(id)) && outfits.every((p) => ids.has(p.id) || base.has(p.id) || !parts.isWorn(p.id));
    }) || null;
    // Morphs and lift follow the shoes: on while the look's piece that names the morph is worn, off otherwise.
    const settle = () => {
      const l = currentLook();
      for (const n of lookMorphs) if (morphs.hasMorph?.(n) !== false) morphs.setMorph(n, 0);
      let lift = 0;
      for (const p of outfits) {
        if (!parts.isWorn(p.id)) continue;
        if (p.morph) morphs.setMorph(p.morph, (l?.morphs || {})[p.morph] ?? 1);
        if (typeof p.lift === 'number') lift = Math.max(lift, p.lift);
      }
      if (modelRoot) modelRoot.position.y = baseY + lift;
      for (const [lk, b] of lookBtns) b.classList.toggle('on', l === lk);
    };
    if (looks.length) {
      const lrow = el('div', { class: 'row' });
      for (const l of looks) {
        const b = el('button', { class: 'chip', onclick: () => { parts.wearSet(l.parts); refresh(); } }, l.label || l.id);
        lookBtns.push([l, b]);
        lrow.append(b);
      }
      sec.append(lrow);
    }
    // A worn piece covered by another (the bra under the top) shows as on but dimmed.
    const refresh = () => { for (const [p, b] of btns) { b.classList.toggle('on', parts.isWorn(p.id)); b.classList.toggle('covered', parts.isWorn(p.id) && !parts.isShown(p.id)); } settle(); };
    const row = el('div', { class: 'row' });
    row.append(el('button', { class: 'chip', onclick: () => { parts.wearSet(outfits.map((p) => p.id)); refresh(); } }, 'All'));
    row.append(el('button', { class: 'chip', onclick: () => { parts.wearSet([]); refresh(); } }, 'None'));
    sec.append(row);
    const row2 = el('div', { class: 'row' });
    for (const p of outfits) {
      const b = el('button', { class: 'chip', onclick: () => { parts.wear(p.id, !parts.isWorn(p.id)); refresh(); } }, p.label || p.id);
      btns.push([p, b]);
      row2.append(b);
    }
    sec.append(row2);
    // Colour for the pieces the manifest marks tint:true (the underwear): one row of swatches for all of them.
    const tintable = parts.tintable ? parts.tintable() : [];
    if (tintable.length) {
      sec.append(el('div', { class: 'note' }, tintable.map((p) => p.label || p.id).join(' and ') + ' colour'));
      const trow = el('div', { class: 'row', style: 'align-items:center' });
      const tsw = [];
      const markT = (hex) => { for (const [t, s] of tsw) s.classList.toggle('on', t.hex === hex); };
      const setAll = (hex) => { for (const p of tintable) parts.setTint(p.id, hex); markT(hex); };
      trow.append(el('button', { class: 'chip', onclick: () => setAll(null) }, 'As made'));
      for (const t of TINTS) {
        const s = el('button', { class: 'swatch', title: t.label, style: `background:${t.hex}`, onclick: () => setAll(t.hex) });
        tsw.push([t, s]);
        trow.append(s);
      }
      sec.append(trow);
    }
    refresh();
  }

  // Hair
  {
    const sec = section('Hair');
    const hairs = parts.hairList();
    if (hairs.length > 1) {
      const row = el('div', { class: 'row' });
      for (const h of hairs) row.append(el('button', { class: 'chip', onclick: () => parts.setHair(h.id) }, h.label || h.id));
      sec.append(row);
    }
    const row = el('div', { class: 'row', style: 'align-items:center' });
    const sw = [];
    const pick = el('input', { type: 'color', value: look.hairColor() || HAIR_PRESETS[0].hex, title: 'Any colour' });
    const mark = () => { for (const [p, s] of sw) s.classList.toggle('on', p.hex.toLowerCase() === (look.hairColor() || '').toLowerCase()); };
    for (const p of HAIR_PRESETS) {
      const s = el('button', { class: 'swatch', title: p.label, style: `background:${p.hex}`, onclick: () => { look.setHairColor(p.hex); pick.value = p.hex; mark(); } });
      sw.push([p, s]);
      row.append(s);
    }
    pick.addEventListener('input', () => { look.setHairColor(pick.value); mark(); });
    row.append(pick);
    sec.append(row);
    mark();
    if (look.eyeMats.length) {
      sec.append(el('div', { class: 'note' }, 'Eyes'));
      const erow = el('div', { class: 'row', style: 'align-items:center' });
      erow.append(el('button', { class: 'chip', onclick: () => look.resetEyes() }, 'As made'));
      for (const p of EYE_PRESETS) erow.append(el('button', { class: 'swatch', title: p.label, style: `background:${p.hex}`, onclick: () => look.setEyeColor(p.hex) }));
      sec.append(erow);
    }
  }

  const sliders = (sec, list) => {
    for (const name of list) {
      if (!morphs.hasMorph(name)) continue;
      const input = el('input', { type: 'range', min: '0', max: '1', step: '0.01', value: String(morphs.getMorph(name)) });
      input.addEventListener('input', () => morphs.setMorph(name, parseFloat(input.value)));
      input.addEventListener('dblclick', () => { input.value = '0'; morphs.setMorph(name, 0); });
      sec.append(el('div', { class: 'slider' }, el('label', { title: name }, prettyMorph(name)), input));
    }
  };

  const bodyList = manifest.morphs?.body || [];
  if (bodyList.length) {
    const sec = section('Body');
    sliders(sec, bodyList);
    const heels = (manifest.morphs?.other || []).filter((n) => /heel/i.test(n));
    sliders(sec, heels);
  }
  const faceList = manifest.morphs?.face || [];
  if (faceList.length) sliders(section('Face shape', false), faceList);

  // LIFE fills this one when it loads.
  const lifeSec = section('Moods');
  lifeSec.append(el('div', { class: 'note' }, 'Waiting for the life layer.'));
  const motionSec = section('Motion');
  motionSec.append(el('div', { class: 'note' }, 'No body clips loaded.'));

  return {
    markCam,
    setLifeNote(text) { lifeSec.replaceChildren(el('summary', {}, 'Moods'), el('div', { class: 'note' }, text)); },
    setLife(life, onError) {
      // Moods (lane ACT): feelings, emotes, acts (filled again once acting.json is in), lines
      const fillMoods = () => {
      lifeSec.replaceChildren(el('summary', {}, 'Moods'));
      let list;
      try { list = life.list(); } catch (e) { onError(e); return; }
      const groups = normaliseList(list);
      if (!groups.length) { lifeSec.append(el('div', { class: 'note' }, 'The life layer lists nothing yet.')); return; }
      const moodBtns = [];
      const markMood = () => { for (const [id, b] of moodBtns) b.classList.toggle('on', life.emotion === id); };
      for (const g of groups) {
        lifeSec.append(el('div', { class: 'note' }, g.title));
        const row = el('div', { class: 'row' });
        for (const it of g.items) {
          const b = el('button', { class: 'chip', onclick: () => {
            try {
              if (g.kind === 'emotion') { life.setEmotion(it.id); markMood(); }
              else if (g.kind === 'emote') life.playEmote(it.id);
              else if (g.kind === 'act') life.act(it.id);
              else if (g.kind === 'line') life.say(it.clip, it.visemes);
            } catch (e) { onError(e); }
          } }, it.label);
          if (g.kind === 'emotion') moodBtns.push([it.id, b]);
          row.append(b);
        }
        lifeSec.append(row);
      }
      markMood();
      if (groups.some((g) => g.kind === 'line')) {
        lifeSec.append(el('div', { class: 'row' }, el('button', { class: 'chip', onclick: () => { try { life.stopSpeaking(); } catch (e) { onError(e); } } }, 'Hush')));
      }
      };
      fillMoods();
      if (life.actingReady) Promise.resolve(life.actingReady).then(fillMoods).catch(onError);
      // body clips (mocap): one button a clip, grouped; filled once the clip list has loaded
      const fillMotion = () => {
        let clips = [];
        try { clips = (life.list().clips || []).filter((c) => c.group); } catch (e) { onError(e); return; }
        if (!clips.length) return;
        motionSec.replaceChildren(el('summary', {}, 'Motion'));
        let fidgets = true;
        const fb = el('button', { class: 'chip', onclick: () => { fidgets = !fidgets; try { life.setFidgets?.(fidgets); } catch (e) { onError(e); } fb.textContent = fidgets ? 'Fidgets on' : 'Fidgets off'; } }, 'Fidgets on');
        motionSec.append(el('div', { class: 'row' }, fb));
        for (const title of ['Idle loops', 'Fidgets', 'Gestures', 'Actions', 'Reactions']) {
          const items = clips.filter((c) => c.group === title);
          if (!items.length) continue;
          motionSec.append(el('div', { class: 'note' }, title));
          const row = el('div', { class: 'row' });
          // a clip lane CLEAN marked bad still plays from here, dimmed, with its note on hover; she never picks it herself
          for (const it of items) {
            const b = el('button', { class: 'chip', onclick: () => { try { life.playClip(it.id); } catch (e) { onError(e); } } }, it.label);
            if (it.quality === 'bad') { b.style.opacity = '0.45'; b.title = 'Marked bad' + (it.note ? ': ' + it.note : ''); }
            else if (it.note) b.title = it.note;
            row.append(b);
          }
          motionSec.append(row);
        }
      };
      if (life.clipsReady && life.playClip) Promise.resolve(life.clipsReady).then(fillMotion).catch(onError);
    },
  };
}

// Accepts { emotions: [...], emotes: [...], lines: [...] } where entries are strings or { id|name, label, clip, visemes }.
function normaliseList(list) {
  if (!list) return [];
  const item = (x) => (typeof x === 'string' ? { id: x, label: x } : {
    id: x.id ?? x.name, label: x.label ?? x.id ?? x.name ?? x.clip, clip: x.clip ?? x.clipUrl ?? x.audio,
    visemes: x.visemes ?? x.visemeTrackUrl ?? x.track,
  });
  const out = [];
  const add = (title, kind, arr) => { if (Array.isArray(arr) && arr.length) out.push({ title, kind, items: arr.map(item) }); };
  const lab = (arr) => (Array.isArray(arr) ? arr.map((x) => (typeof x === 'string' && list.labels && list.labels[x] ? { id: x, label: list.labels[x] } : x)) : arr);
  add('Feeling', 'emotion', lab(list.emotions));
  add('Emotes', 'emote', lab(list.emotes));
  add('Acts', 'act', list.acts);
  add('Lines', 'line', list.lines ?? list.samples ?? list.sampleLines);
  return out;
}
