/* ============================================================================
 * engine/xr/voice/domSurfaces.js - the pause card and the skip-video button,
 * read from the page as it stands.
 *
 * Both are built by engine/scene.js buildHud (.sf-pause, .sf-skip), which the
 * headset lanes leave alone, so instead of a seam there the presenter reads
 * them each session frame: whether they are shown, their words, and their real
 * buttons. A press in the headset calls the real button's click(), so the very
 * handler the page runs for a mouse click runs (keep falling, surface, skip
 * video). Nothing here writes to the page.
 * ==========================================================================*/

function text(el) {
  return el ? String(el.textContent || '').trim() : '';
}

/** A small cache of one element found by selector under root, looked up again once it leaves the page. */
export function finder(root, selector) {
  let el = null;
  return () => {
    if (el && el.isConnected !== false) return el;
    el = null;
    try { el = root && root.querySelector ? root.querySelector(selector) : null; } catch (e) { el = null; }
    return el;
  };
}

/**
 * The pause card while it is shown, else null:
 * { title, text, hint, soft, buttons: [{ label, primary, press() }], key }.
 * key changes whenever anything the card shows changes.
 */
export function readPause(el) {
  if (!el || el.hidden) return null;
  const card = el.querySelector ? el.querySelector('.sf-results-card') : null;
  const box = card || el;
  const title = text(box.querySelector && box.querySelector('h2'));
  let body = '', hint = '';
  const ps = box.querySelectorAll ? Array.from(box.querySelectorAll('p')) : [];
  for (const p of ps) {
    const isHint = p.classList && p.classList.contains('sf-pause-hint');
    if (isHint) { if (!p.hidden) hint = text(p); } else if (!body) body = text(p);
  }
  const buttons = (box.querySelectorAll ? Array.from(box.querySelectorAll('button')) : [])
    .filter((b) => !b.hidden)
    .map((b) => ({ label: text(b), primary: !!(b.classList && b.classList.contains('sf-btn-primary')),
      press: () => { try { b.click(); } catch (e) { /* ignore */ } } }));
  const soft = !!(card && card.classList && card.classList.contains('sf-pause-soft'));
  const key = [title, body, hint, soft ? 1 : 0, ...buttons.map((b) => b.label)].join('|');
  return { title, text: body, hint, soft, buttons, key };
}

/** The skip-video button while it is shown, else null: { label, press() }. */
export function readSkip(el) {
  if (!el || el.hidden) return null;
  const b = el.querySelector ? el.querySelector('button') : null;
  if (!b) return null;
  return { label: text(b), press: () => { try { b.click(); } catch (e) { /* ignore */ } } };
}
