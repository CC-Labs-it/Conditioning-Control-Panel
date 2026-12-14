// Part switching from the manifest: body parts, outfit pieces (with their `hides` lists) and hair.
// Outfit pieces marked `default: true` (the underwear) are a base layer: every outfit set includes them, a worn
// piece that lists them in `hides` covers them, and they show again when that piece comes off.
// Pieces marked `tint: true` take a colour (setTint).
import * as THREE from 'three';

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
  }

  // Tint: the material colour becomes the chosen colour times the piece's own colour, so the texture's folds and
  // lace stay. Materials are cloned per piece the first time, so tinting one piece never colours another.
  function setTint(id, hex) {
    const p = parts.find((x) => x.id === id);
    if (!p?.obj) return;
    const c = hex ? new THREE.Color(hex) : null;
    p.obj.traverse((o) => {
      if (!o.isMesh) return;
      const mats = Array.isArray(o.material) ? o.material : [o.material];
      const out = mats.map((m) => {
        if (!m.userData.tintBase) { m = m.clone(); m.userData.tintBase = m.color.clone(); }
        m.color.copy(m.userData.tintBase);
        if (c) {
          // A near-white texture needs the colour as is; a mid-grey one is lifted so the tint reads at its value.
          const l = m.map ? 1.0 : 0.2126 * m.color.r + 0.7152 * m.color.g + 0.0722 * m.color.b;
          m.color.copy(c).multiplyScalar(1 / Math.max(0.25, l));
        }
        return m;
      });
      o.material = Array.isArray(o.material) ? out : out[0];
    });
    tints.set(id, hex || null);
  }

  const api = {
    list: () => parts,
    outfits: () => parts.filter((p) => p.kind === 'outfit'),
    tintable: () => parts.filter((p) => p.kind === 'outfit' && p.tint && p.obj),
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
  };
  apply();
  return api;
}
