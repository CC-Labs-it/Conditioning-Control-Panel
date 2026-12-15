// Part switching from the manifest: body parts, outfit pieces (with their `hides` lists) and hair.
// Outfit pieces marked `default: true` (the underwear) are a base layer: every outfit set includes them, a worn
// piece that lists them in `hides` covers them, and they show again when that piece comes off.
// Pieces that ./dyes.js lists take a colour (setTint), recoloured like dyed cloth by ./dye.js (lane COLOUR).
import * as THREE from 'three';
import { dyePiece, readyDye, dyeRule } from './dye.js';
import { NET_PIECE, netShows, isHeelNet, makeNetShell } from './footnet.js';

export const TINTS = [
  { label: 'White', hex: '#f2eee9' }, { label: 'Black', hex: '#2a2628' }, { label: 'Blush', hex: '#e9a9b8' },
  { label: 'Red', hex: '#b3263a' }, { label: 'Lilac', hex: '#b6a2d8' }, { label: 'Sky', hex: '#9cc4e4' },
];

export function createParts(manifest, findNode) {
  const parts = (manifest.parts || []).map((p) => ({ ...p, obj: findNode(p.node) }));
  const hair = (manifest.hair || []).map((h) => ({ ...h, obj: findNode(h.node) }));
  const worn = new Set();
  const extraHidden = new Set();
  // Body parts marked default:false (uncensored variants) stay hidden until switched on.
  const enabled = new Set(parts.filter((p) => p.kind !== 'outfit' && p.default !== false).map((p) => p.id));
  const baseLayer = parts.filter((p) => p.kind === 'outfit' && p.default === true).map((p) => p.id);
  let hairId = hair[0]?.id ?? null;
  const tints = new Map();

  for (const p of parts) if (!p.obj) console.warn('[stage] part node missing:', p.id, p.node);

  // The fishnets on her feet (./footnet.js): the net the pink heels carry and a net shell on each skin foot show while
  // the fishnets show, and wear the fishnets' own material (copied when they are first coloured, so read each apply).
  const netMeshes = new Set();
  const netPart = parts.find((p) => p.id === NET_PIECE);
  function netMaterial() {
    let mat = null;
    netPart?.obj?.traverse((o) => { if (!mat && o.isMesh && !o.userData.netShell) mat = Array.isArray(o.material) ? o.material[0] : o.material; });
    return mat;
  }
  function netShell(foot) {
    const mat = netMaterial();
    if (!mat || !foot) return null;
    const shell = makeNetShell(THREE, foot, mat);
    if (shell) { netMeshes.add(shell); syncNet(); }
    return shell;
  }
  function syncNet() {
    const on = netShows(api.isShown);
    const mat = netMaterial();
    for (const m of netMeshes) { m.visible = on; if (mat) m.material = mat; }
  }
  for (const p of parts) {
    if (!p.obj || p.id === NET_PIECE) continue;
    p.obj.traverse((o) => { if (isHeelNet(o)) netMeshes.add(o); });
  }
  for (const h of hair) if (!h.obj) console.warn('[stage] hair node missing:', h.id, h.node);

  // A worn piece hides what it covers only while it shows itself (avfix-1215 fault 4): gloves a bought jumper's sleeves
  // keep out of sight (hideBody) no longer take her hands with them. Worked out from what shows on every change.
  function hiddenNow() {
    let hidden = new Set(extraHidden);
    for (let pass = 0; pass < 4; pass++) {
      const next = new Set(extraHidden);
      for (const p of parts) if (p.kind === 'outfit' && worn.has(p.id) && !hidden.has(p.id)) for (const id of p.hides || []) next.add(id);
      const same = next.size === hidden.size && [...next].every((id) => hidden.has(id));
      hidden = next;
      if (same) break;
    }
    return hidden;
  }
  function apply() {
    const hidden = hiddenNow();
    for (const p of parts) {
      if (!p.obj) continue;
      if (p.kind === 'outfit') p.obj.visible = worn.has(p.id) && !hidden.has(p.id);
      else p.obj.visible = !!p.always || (enabled.has(p.id) && !hidden.has(p.id));
    }
    for (const h of hair) if (h.obj) h.obj.visible = h.id === hairId;
    if (netMeshes.size) syncNet();
  }

  // Tint (lane COLOUR, avwear-1215): the piece is recoloured around its own fabric colour, so folds, lace and gloss stay
  // and black takes white as well as white takes black (./dye.js). Materials are copied per piece the first time, so
  // colouring one piece never colours another; a piece never coloured is left exactly as it was.
  function setTint(id, hex) {
    const p = parts.find((x) => x.id === id);
    if (!p?.obj) return;
    dyePiece(THREE, p.obj, id, hex || null);
    tints.set(id, hex || null);
    if (id === NET_PIECE) syncNet();
  }

  // the room calls this before it builds her shaders (dye.js readyDye)
  function readyColours() { for (const p of parts) if (p.kind === 'outfit' && p.obj && !tints.get(p.id)) readyDye(THREE, p.obj, p.id); syncNet(); }

  const api = {
    readyColours,
    list: () => parts,
    outfits: () => parts.filter((p) => p.kind === 'outfit'),
    tintable: () => parts.filter((p) => p.kind === 'outfit' && p.obj && !!dyeRule(p.id)),
    tint: (id) => tints.get(id) || null,
    setTint,
    hairList: () => hair,
    isWorn: (id) => worn.has(id),
    // Shown on screen: worn and not covered by another worn piece.
    isShown: (id) => !!parts.find((p) => p.id === id)?.obj?.visible,
    wear(id, on = true) { if (on) worn.add(id); else worn.delete(id); apply(); },
    // A set always carries the base layer; `bare` = true leaves it off too.
    wearSet(ids, bare = false) { worn.clear(); for (const id of ids) worn.add(id); if (!bare) for (const id of baseLayer) worn.add(id); apply(); },
    baseLayer: () => baseLayer.slice(),
    // Outfit pieces whose id carries the set name ("pinup" -> outfit_pinup_dress, ...), or all when none match.
    outfitSet(name) {
      const outfits = api.outfits();
      if (!name || name === 'none') return [];
      const hit = outfits.filter((p) => p.id.includes(name) || (p.set && p.set === name));
      return (hit.length ? hit : outfits).map((p) => p.id);
    },
    setHair(id) { hairId = id; apply(); },
    hair: () => hairId,
    hairObject: () => hair.find((h) => h.id === hairId)?.obj || null,
    enableBody(id, on) { if (on) enabled.add(id); else enabled.delete(id); apply(); },
    hideBody(id, hide) { if (hide) extraHidden.add(id); else extraHidden.delete(id); apply(); },
    apply,
    // A net shell over a skin foot (bought open shoes carry one, ../addons/addons.js): shown with the fishnets.
    netShell,
    netMeshes: () => [...netMeshes],
  };
  // her bare feet: one shell on the default skin foot
  const bareFeet = [];
  parts.find((p) => p.id === 'feet')?.obj?.traverse((o) => { if (o.isSkinnedMesh && !o.userData.netShell) bareFeet.push(o); });
  for (const o of bareFeet) netShell(o);
  apply();
  return api;
}
