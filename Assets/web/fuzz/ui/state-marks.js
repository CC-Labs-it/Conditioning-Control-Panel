/* ui/state-marks.js - state attributes that stand in for page-wide :has() rules (phone beta perf round, 2026-11-30,
 * handoff-1130/tc-beta-perf PLAN.md lane 0).
 *
 * A :has() rule hung on body, #world, #stage or #counter makes the engine test it again, and restyle from that anchor
 * down, every time any element under the anchor arrives or leaves: a tap float, a spark, a counter digit. The module
 * that makes the thing now says so with an attribute on the anchor instead (body[data-expo~="root"], #world[data-route-line]
 * and the rest, the fixed names in the plan), and the rule reads the attribute. tests/page-has.test.mjs pins it.
 *
 * mark(el, name, token) puts one hold on an attribute and answers the release (call it once; a second call does
 * nothing). Holds are counted, so two things that need the same mark never clear each other: the attribute is there
 * while any hold is, and its value is the set of tokens held ('' for a plain flag). Written only when it changes. */

const holds = new WeakMap();   // element -> Map(attribute name -> Map(token -> count))

function paint(el, name, tokens) {
  if (!tokens.size) { if (el.hasAttribute(name)) el.removeAttribute(name); return; }
  const value = [...tokens.keys()].filter(Boolean).sort().join(' ');
  if (el.getAttribute(name) !== value) el.setAttribute(name, value);
}

export function mark(el, name, token = '') {
  if (!el || typeof el.setAttribute !== 'function') return () => {};
  let byName = holds.get(el);
  if (!byName) holds.set(el, byName = new Map());
  let tokens = byName.get(name);
  if (!tokens) byName.set(name, tokens = new Map());
  tokens.set(token, (tokens.get(token) || 0) + 1);
  paint(el, name, tokens);
  let held = true;
  return () => {
    if (!held) return;
    held = false;
    const n = (tokens.get(token) || 0) - 1;
    if (n > 0) tokens.set(token, n); else tokens.delete(token);
    paint(el, name, tokens);
  };
}

/** Holds `name` on `anchor` for as long as `node` is on the page through its own remove(): every way the callers take
 *  such a node away goes through remove() (their own code and an unlock's teardown, ui/engine.js dropScope). */
export function markWhileAttached(node, anchor, name, token = '') {
  const release = mark(anchor, name, token);
  if (!node) return release;
  const remove = node.remove;
  node.remove = function removeAndRelease() { remove.call(this); release(); };
  return release;
}
