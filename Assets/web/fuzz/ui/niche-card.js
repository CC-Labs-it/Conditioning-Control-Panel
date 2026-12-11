/* ui/niche-card.js - the pictures choice beside the theme (owner 2026-12-07): the theme keeps its words and its game, and
 * this card picks where its pictures come from. Keep the theme's own (the default), add up to three of the host's niches,
 * or untick Keep to show only those. Only for a host that names its niches (caps.scrolller.catalog, ui/picture-choice.js);
 * opened from the Niches row in Options. The choice goes through pictures.setChoice, which saves it in the lifetime save
 * and asks the feed again. Same paper window as the pictures card (ui/legal.js). */

import { FORKS } from '../data/items.js';
import { brandText } from '../data/brand.js';
import { NICHE_CARD as C, X_LINES_NICHES } from '../data/content/terms.js';
import { createLegal, esc } from './legal.js';
import { paletteOf } from './palette.js';
import { PICTURE_PICKS } from './picture-choice.js';

/** The run's theme names ('' before Pick a Theme), joined as the player reads them. */
export function themeNames(run) {
  let themes = [];
  try { themes = paletteOf(run).themes || []; } catch { themes = []; }
  return themes.map((t) => brandText(FORKS.f5?.opts?.[t]?.name || '')).filter(Boolean).join(' and ');
}

/** The Options row: the theme, the theme plus picks, or only the picks. Null when the host offers no niches. */
export function nicheRow(pictures, theme) {
  const catalog = pictures?.catalog || [];
  if (!catalog.length || pictures.source !== 'scrolller') return null;
  const choice = pictures.choice;
  const base = theme || C.houseMix;
  const labels = (choice?.niches || []).map((id) => catalog.find((c) => c.id === id)?.label).filter(Boolean);
  const list = !labels.length ? base : choice.keep ? `${base} + ${labels.join(', ')}` : labels.join(', ');
  return C.row.replace('{list}', list);
}

export function openNicheCard({ doc = document, pictures, theme = '', above = true, gentle = () => false, onClose = () => {} }) {
  const legal = createLegal({ doc, gentle, above, xLines: X_LINES_NICHES });
  const catalog = pictures.catalog;
  const start = pictures.choice;
  const picked = new Set(start?.niches || []);
  let keep = start ? start.keep : true;
  const fill = (s) => s.replace('{theme}', theme);
  const chips = catalog.map((n) => `<button type="button" data-niche="${esc(n.id)}" aria-pressed="${picked.has(n.id)}">${esc(n.label)}</button>`).join('');
  const win = legal.show({
    title: C.title,
    head: C.head,
    body: `<p class="intro">${esc(fill(theme ? C.intro : C.introNoTheme))}</p>`
      + `<div class="keep-row niche-keep"><label><input type="checkbox" id="niche-keep"><span><b>${esc(fill(theme ? C.keep : C.keepNoTheme))}</b><small>${esc(C.keepSub)}</small></span></label></div>`
      + `<p class="niche-note">${esc(C.picks)}</p>`
      + `<div class="niche-chips" role="group" aria-label="${esc(C.head)}">${chips}</div>`
      + `<p class="status" id="niche-status" role="status"></p>`
      + `<div class="foot"><button class="plain" id="niche-done" type="button">${esc(C.done)}</button></div>`,
  });
  const box = win.querySelector('#niche-keep');
  const status = win.querySelector('#niche-status');
  let open = true;

  const paint = () => {
    /* Nothing picked: the theme's own is all there is, so Keep stays ticked. */
    if (!picked.size) keep = true;
    box.checked = keep;
    box.disabled = false;
    for (const b of win.querySelectorAll('[data-niche]')) {
      const on = picked.has(b.dataset.niche);
      b.setAttribute('aria-pressed', String(on));
      b.disabled = !on && picked.size >= PICTURE_PICKS;
    }
  };
  win.querySelector('.niche-chips').addEventListener('click', (ev) => {
    const b = ev.target.closest?.('[data-niche]');
    if (!b || b.disabled) return;
    const id = b.dataset.niche;
    if (picked.has(id)) picked.delete(id);
    else picked.add(id);
    status.textContent = picked.size >= PICTURE_PICKS ? C.full : '';
    paint();
  });
  box.addEventListener('change', () => {
    if (!box.checked && !picked.size) { status.textContent = C.keepNeedsPick; box.checked = true; return; }
    status.textContent = '';
    keep = box.checked;
  });
  const close = () => {
    if (!open) return;
    open = false;
    /* Catalog order, so the same picks always read and ask the same way. */
    const niches = catalog.map((c) => c.id).filter((id) => picked.has(id));
    pictures.setChoice(niches.length ? { keep, niches } : null);
    legal.close();
    onClose();
  };
  win.querySelector('#niche-done').addEventListener('click', close);
  paint();
  win.querySelector('#niche-done').focus({ preventScroll: true });
  return {
    close,
    get open() { return open; },
    get above() { return above; },
  };
}
