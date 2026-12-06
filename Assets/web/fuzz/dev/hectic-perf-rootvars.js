// dev/hectic-perf-rootvars.js - a page probe for dev/hectic-perf.mjs (PROBE=dev/hectic-perf-rootvars.js). DEV ONLY.
// Counts every write to the inline style, the attributes and the class list of <html> and <body>, and which of them
// CHANGED a value. A changed custom property, attribute or class there restyles the whole page, so each row of the
// answer is a whole-page style pass somebody asked for. Changes carry the game function that made them.
(() => {
  if (window.__probeRead) return 'already';
  const rows = new Map();
  const t0 = performance.now();
  const caller = () => {
    const st = String(new Error().stack || '').split('\n').slice(3).find((l) => /\/fuzz\/|\/arcademy\//.test(l)) || '';
    const m = /(?:at\s+)?(\S+)?\s*\(?(?:https?:\/\/[^/]+\/)([^):]+):(\d+)/.exec(st);
    return m ? `${m[1] && !/^https?:/.test(m[1]) ? m[1] : '(anon)'} ${m[2]}:${m[3]}` : '?';
  };
  const note = (key, changed) => {
    let r = rows.get(key);
    if (!r) rows.set(key, r = { writes: 0, changes: 0, by: {} });
    r.writes++;
    if (changed) { r.changes++; const c = caller(); r.by[c] = (r.by[c] || 0) + 1; }
  };
  for (const [el, tag] of [[document.documentElement, 'html'], [document.body, 'body']]) {
    const st = el.style;
    const set = st.setProperty.bind(st), rem = st.removeProperty.bind(st);
    st.setProperty = (k, v, p) => { const before = st.getPropertyValue(k); const out = set(k, v, p); note(`${tag} style ${k}`, st.getPropertyValue(k) !== before); return out; };
    st.removeProperty = (k) => { const before = st.getPropertyValue(k); const out = rem(k); note(`${tag} style ${k} (removed)`, before !== ''); return out; };
    const sa = el.setAttribute.bind(el), ra = el.removeAttribute.bind(el), ta = el.toggleAttribute.bind(el);
    el.setAttribute = (k, v) => { const before = el.getAttribute(k); const out = sa(k, v); note(`${tag} [${k}]`, before !== String(v)); return out; };
    el.removeAttribute = (k) => { const had = el.hasAttribute(k); const out = ra(k); note(`${tag} [${k}] (removed)`, had); return out; };
    el.toggleAttribute = (k, f) => { const had = el.hasAttribute(k); const out = ta(k, f); note(`${tag} [${k}] (toggled)`, el.hasAttribute(k) !== had); return out; };
    const cl = el.classList;
    for (const m of ['add', 'remove', 'toggle']) { const f = cl[m].bind(cl); cl[m] = (...a) => { const before = el.className; const out = f(...a); note(`${tag} .${a[0]} (${m})`, el.className !== before); return out; }; }
    // dataset writes go through the attribute, which the setter above does not see: watch them
    new MutationObserver((recs) => { for (const r of recs) note(`${tag} [${r.attributeName}] (observed)`, true); }).observe(el, { attributes: true, attributeFilter: undefined });
  }
  window.__probeRead = () => {
    const secs = (performance.now() - t0) / 1000;
    return [...rows].filter(([, r]) => r.changes > 0).sort((a, b) => b[1].changes - a[1].changes).slice(0, 40)
      .map(([k, r]) => `${(r.changes / secs).toFixed(2)} changes/s (${(r.writes / secs).toFixed(1)} writes/s)  ${k}  <- ${Object.entries(r.by).sort((a, b) => b[1] - a[1]).slice(0, 2).map(([c, n]) => c + ' x' + n).join(', ')}`);
  };
  return 'root writes watched';
})()
