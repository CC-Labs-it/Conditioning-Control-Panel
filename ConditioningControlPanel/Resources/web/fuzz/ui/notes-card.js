/* ui/notes-card.js - the changelog's cards (owner 2026-12-01, T&C 1.0). The notes card: ruled paper listing every version
 * newest first (the unread ones marked), a footer with the version line and a Close button; Escape closes; on a phone it
 * rises as a bottom sheet. The returning player's card: "What changed since you last played" with the unread lines and
 * two buttons, All notes and Got it, shown once and through the arrival guard. Both go through the game's card queue
 * (ui/cards.js), so the main menu stands down under them. The rules are ui/notes-model.js, the words and the list
 * data/content/changelog.js, the notepad that opens them ui/main-menu.js; main.js holds the save and wires the doors. */

import { GAME_VERSION, CHANGELOG, NOTES_COPY as N } from '../data/content/changelog.js';
import { unread, wantCard, cardEntries, footerLine, editionView } from './notes-model.js';
import { isSmall } from './edition.js';
import { createArrivalGuard } from './arrival-guard.js';

const CSS = `
/* The notes cards: the menu's paper and sticker look (ui/main-menu.js), ruled lines under the text, a pink top band. */
#cards .card.nt-card { max-width: 420px; padding: 14px 18px 16px; border: 0; border-top: 14px solid #ff4fa8; border-radius: 10px; color: #1b1a17;
  background: repeating-linear-gradient(transparent 0 25px, #d3def3 25px 26px) 0 6px, #fffdf7; background-attachment: local;
  box-shadow: 0 0 0 4px #fff, 3px 7px 0 4px rgba(0, 0, 0, .2); font: 500 16px/26px ShopRound, "Arial Rounded MT Bold", "Trebuchet MS", sans-serif; }
#cards .card.nt-card h2 { margin: 0 0 4px; font: 600 22px/26px ShopRound, "Arial Rounded MT Bold", "Trebuchet MS", sans-serif; color: #1b1a17; }
#cards .nt-card .nt-ver { margin: 0 0 6px; }
#cards .nt-card .nt-head { display: flex; align-items: baseline; gap: 8px; margin: 0; font-weight: 700; }
#cards .nt-card .nt-date { font: 700 12px RrMono, "Courier New", monospace; color: #5c5a52; }
#cards .nt-card .nt-new { padding: 1px 7px; border-radius: 4px; background: #ff4fa8; color: #fff; font: 700 11px/18px RrMono, "Courier New", monospace; letter-spacing: .06em; text-transform: uppercase; rotate: -3deg; }
#cards .nt-card ul { margin: 0; padding-left: 20px; }
#cards .nt-card li::marker { color: #ff4fa8; }
#cards .nt-card .nt-group { margin: 2px 0 0; color: #7b5cff; font: 700 12px/26px RrMono, "Courier New", monospace; letter-spacing: .08em; text-transform: uppercase; }
#cards .nt-card .nt-more { margin: 0; color: #5c5a52; font-size: 14px; }
#cards .nt-card .nt-foot { margin: 8px 0 0; color: #5c5a52; font: 700 12px/26px RrMono, "Courier New", monospace; letter-spacing: .03em; }
#cards .nt-card .nt-stale { display: flex; align-items: center; justify-content: space-between; gap: 10px; margin: 0 0 8px; padding: 4px 6px 4px 10px; border-radius: 8px; background: #ffd23f; box-shadow: 0 0 0 3px #fff; font-weight: 700; }
#cards .nt-card button { min-height: 44px; padding: 6px 18px; border: 0; border-radius: 999px; background: #fffdf7; color: #1b1a17; box-shadow: 0 0 0 3px #1b1a17; font: 600 16px ShopRound, "Arial Rounded MT Bold", "Trebuchet MS", sans-serif; cursor: pointer; }
#cards .nt-card button.primary, #cards .nt-card .nt-stale button { background: #1b1a17; color: #fff; }
#cards .nt-card button:focus-visible { outline: 2px solid #d42f86; outline-offset: 3px; }
#cards .nt-card .card-buttons { margin-top: 12px; }
/* A phone: the notes rise as a bottom sheet, the width of the screen, above the home bar. */
#cards .backdrop:has(> .nt-card.nt-sheet) { place-items: end stretch; padding: 0; }
#cards .card.nt-card.nt-sheet { max-width: none; max-height: 82vh; border-radius: 18px 18px 0 0; padding-bottom: calc(16px + env(safe-area-inset-bottom, 0px)); box-shadow: 0 0 0 4px #fff, 0 -4px 0 4px rgba(0, 0, 0, .12); animation: nt-rise .24s cubic-bezier(.2,1.2,.4,1); }
@keyframes nt-rise { from { translate: 0 60%; } to { translate: 0 0; } }
@media (prefers-reduced-motion: reduce) { #cards .card.nt-card.nt-sheet { animation: none; } }
body.gentle #cards .card.nt-card.nt-sheet { animation: none; }
#made-version-text[role=button] { cursor: pointer; }
`;

function css(doc) {
  if (doc.getElementById('notes-card-css')) return;
  const st = doc.createElement('style'); st.id = 'notes-card-css'; st.textContent = CSS; doc.head.appendChild(st);
}

const realDate = (d) => (typeof d === 'string' && /^\d{4}-\d{2}-\d{2}$/.test(d) ? d : '');

/** One version's block (an editionView entry): its number, its date when it has a real one, the new mark, the everyone
 *  lines, then the full-only lines under their small heading (the small edition never has any). */
function versionBlock(doc, e, fresh) {
  const sec = doc.createElement('section');
  sec.className = 'nt-ver' + (fresh ? ' unread' : '');
  const head = doc.createElement('p'); head.className = 'nt-head';
  const v = doc.createElement('span'); v.textContent = e.v; head.appendChild(v);
  const date = realDate(e.date);
  if (date) { const d = doc.createElement('span'); d.className = 'nt-date'; d.textContent = date; head.appendChild(d); }
  if (fresh) { const n = doc.createElement('span'); n.className = 'nt-new'; n.textContent = N.fresh; head.appendChild(n); }
  sec.appendChild(head);
  const lines = (list, cls) => {
    const ul = doc.createElement('ul'); ul.className = cls;
    for (const line of list) { const li = doc.createElement('li'); li.textContent = line; ul.appendChild(li); }
    sec.appendChild(ul);
  };
  if (e.all?.length) lines(e.all, 'nt-all');
  if (e.full?.length) {
    const h = doc.createElement('p'); h.className = 'nt-group'; h.textContent = N.fullOnly; sec.appendChild(h);
    lines(e.full, 'nt-full');
  }
  return sec;
}

/** Escape closes the open card and nothing else: taken before the page's own Escape (pause) sees it. */
function escapeCloses(doc, close) {
  const onKey = (e) => { if (e.key !== 'Escape') return; e.preventDefault(); e.stopImmediatePropagation(); close(); };
  doc.addEventListener('keydown', onKey, true);
  return () => doc.removeEventListener('keydown', onKey, true);
}

/**
 * The notes desk: the two cards and the state behind the notepad's dot. life: the life save (notesRead lives there).
 * save(): writes the save (main.js, menu or run). cards: ui/cards.js. caps: init.caps (the footer's host version).
 * phone(): the bottom sheet. guard: the game's arrival guard when it has one (ui/app.js), else one is made per card.
 * onChange(): the dot may have changed (main.js repaints the notepad). reload(): the stale row's Reload.
 */
export function createNotesDesk({ doc = document, win = doc.defaultView, cards, life, hasSave = false, save = () => {}, caps = {},
  phone = () => false, guard = () => null, onChange = () => {}, reload = () => {}, list = CHANGELOG, version = GAME_VERSION,
  small = () => isSmall() } = {}) {
  css(doc);
  let stale = false, notes = null, welcomed = false;

  /* The edition the game already reads (ui/edition.js): the small edition sees only the everyone lines. */
  const toRead = () => unread(life.notesRead, list, { small: !!small() });
  const markRead = () => {
    if (life.notesRead === version) return;
    life.notesRead = version;
    save();
    onChange();
  };

  /** The notes card. overPause: opened from the pause card, so it shows over it. freshIds: the versions to mark new (the
   *  returning card hands over what it showed, already read by then). Opening it marks everything read. */
  function openNotes({ overPause = false, freshIds = null } = {}) {
    if (notes && !notes.closed) return notes;
    const fresh = new Set(freshIds || toRead().map((e) => e.v));
    const node = doc.createElement('div');
    if (stale) {
      const row = doc.createElement('p'); row.className = 'nt-stale';
      const t = doc.createElement('span'); t.textContent = N.stale; row.appendChild(t);
      const b = doc.createElement('button'); b.type = 'button'; b.textContent = N.reload;
      b.addEventListener('click', () => reload());
      row.appendChild(b);
      node.appendChild(row);
    }
    for (const e of editionView(list, { small: !!small() })) node.appendChild(versionBlock(doc, e, fresh.has(e.v)));
    const foot = doc.createElement('p'); foot.className = 'nt-foot'; foot.textContent = footerLine(version, caps);
    node.appendChild(foot);
    let unkey = () => {};
    notes = cards.open({
      title: N.title, node, className: 'nt-card' + (phone() ? ' nt-sheet' : ''), front: true, overPause,
      buttons: [{ label: N.close }],
      onOpen: (dom) => { unkey = escapeCloses(doc, () => notes?.close()); dom.querySelector('.card-buttons button')?.focus?.({ preventScroll: true }); },
      onClose: () => { unkey(); },
    });
    markRead();
    return notes;
  }

  /** The returning player's card, at most once: shown now if want, marked read when it closes (either button or Escape). */
  function openWelcome() {
    if (welcomed) return null;
    const left = toRead();
    if (!left.length) return null;
    welcomed = true;
    const { entries, more } = cardEntries(left);
    const node = doc.createElement('div');
    for (const e of entries) node.appendChild(versionBlock(doc, e, false));
    if (more) { const p = doc.createElement('p'); p.className = 'nt-more'; p.textContent = N.more; node.appendChild(p); }
    let unkey = () => {}, temp = null, handle = null;
    handle = cards.open({
      title: N.backTitle, node, className: 'nt-card nt-back' + (phone() ? ' nt-sheet' : ''), front: true,
      buttons: [{ label: N.all, onPress: () => openNotes({ freshIds: left.map((e) => e.v) }) }, { label: N.gotIt }],
      onOpen: (dom) => {
        unkey = escapeCloses(doc, () => handle?.close());
        /* A tapping burst cannot dismiss it: the card (not its backdrop, so no tap reaches the menu under it) takes no tap
           for a moment after it arrives (ui/arrival-guard.js). */
        let g = guard();
        if (!g) { temp = createArrivalGuard({ doc, win }); g = temp; }
        g.guard(dom.querySelector('.card'));
      },
      onClose: () => { unkey(); temp?.stop(); markRead(); },
    });
    return handle;
  }

  /** On arrival at the main menu: the card waits until ready() (the menu shows, its entrance is done, nothing covers it)
   *  and gives up when alive() goes false (the menu left for a run). Never during a run. */
  function welcomeWhen({ ready, alive }) {
    if (welcomed || !wantCard({ hasSave, lastRead: life.notesRead, current: version, list, small: !!small() })) return () => {};
    let timer = 0;
    const look = () => {
      timer = 0;
      if (welcomed || !alive()) return;
      if (ready()) { openWelcome(); return; }
      timer = win.setTimeout(look, 200);
    };
    timer = win.setTimeout(look, 200);
    return () => { if (timer) win.clearTimeout(timer); timer = 0; };
  }

  /** The pause card's version line (ui/options.js, caps.update) opens the notes card over the pause card: a click, or
   *  Enter or Space while it has the keyboard. */
  function wirePauseLine(el) {
    if (!el || el.dataset?.notes) return;
    if (el.dataset) el.dataset.notes = '1';
    el.setAttribute('role', 'button');
    el.tabIndex = 0;
    const go = (ev) => {
      if (ev.type === 'keydown' && ev.key !== 'Enter' && ev.key !== ' ') return;
      ev.preventDefault?.();
      openNotes({ overPause: true });
    };
    el.addEventListener('click', go);
    el.addEventListener('keydown', go);
  }

  return {
    openNotes, openWelcome, welcomeWhen, markRead, wirePauseLine,
    /** The notepad's dot: notes to read, or (the website) a newer build is live. */
    dot: () => stale || toRead().length > 0,
    get stale() { return stale; },
    setStale(on) { if (stale === !!on) return; stale = !!on; onChange(); },
  };
}
