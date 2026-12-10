// Morph access shared by the panel and lane LIFE.
// setMorph(name, value) writes the value on every mesh under the nodes listed in manifest.morphNodes[name];
// when the manifest does not list a name, every mesh in the model that carries it is used.

const targets = new Map(); // morph name -> [{ mesh, index }]
const values = new Map();

export function bindMorphs(model, manifest, findNode) {
  targets.clear();
  values.clear();
  const byName = new Map();
  model.traverse((o) => {
    if (!o.isMesh || !o.morphTargetDictionary) return;
    for (const [name, index] of Object.entries(o.morphTargetDictionary)) {
      if (!byName.has(name)) byName.set(name, []);
      byName.get(name).push({ mesh: o, index });
    }
  });
  const listed = manifest.morphNodes || {};
  for (const [name, all] of byName) {
    const nodes = listed[name];
    let list = all;
    if (Array.isArray(nodes) && nodes.length) {
      const allowed = new Set();
      for (const n of nodes) {
        const obj = findNode(n);
        if (obj) obj.traverse((c) => { if (c.isMesh) allowed.add(c); });
      }
      const picked = all.filter((t) => allowed.has(t.mesh));
      if (picked.length) list = picked;
    }
    targets.set(name, list);
    values.set(name, list[0].mesh.morphTargetInfluences[list[0].index] || 0);
  }
  return [...targets.keys()];
}

export function setMorph(name, value) {
  const list = targets.get(name);
  if (!list) return false;
  const v = Number.isFinite(value) ? value : 0;
  for (const t of list) t.mesh.morphTargetInfluences[t.index] = v;
  values.set(name, v);
  return true;
}

export function getMorph(name) {
  return values.get(name) ?? 0;
}

export function hasMorph(name) {
  return targets.has(name);
}

export function morphNames() {
  return [...targets.keys()];
}
