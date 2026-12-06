/* Pick a media source at startup or while playing. The host handles account consent.
 * Local files stay in the browser for this visit. */

import { brandText } from '../data/brand.js';
import { richText } from './rich-text.js';
import { PICTURE_CARD as C, X_LINES_PICTURES } from '../data/content/terms.js';
import { createLegal, esc } from './legal.js';
import { filesFromDrop, folderPickerWorks } from './folder-files.js';

/** The pause card's one line about the source. */
export function pictureRow(pictures) {
  if (pictures.source === 'scrolller') {
    const meter = pictures.usedPercent;
    return Number.isInteger(meter) ? `Pictures via Scrolller · ${meter}% of today's allowance used` : 'Pictures via Scrolller';
  }
  if (pictures.source === 'online') return C.rowOnline;
  if (pictures.source === 'own') return pictures.ownCount ? (pictures.ownFromFolder ? C.rowFolder : pictures.ownKept ? C.rowKept : C.rowOwn).replace('{n}', pictures.ownCount) : C.rowOwnEmpty;
  return C.rowNone;
}

/* The last pick of own files on this page, across openings of the card: ticking Keep keeps what is already in use. */
let lastPick = null;

/* pickFolder: a host that keeps the player's folder (ui/options.js). It opens the host's own folder window and answers
 * done(kept) once the files are in; the browser's folder input is not used then.
 * keep: the plain web and phone page only (ui/keep-files.js, main.js): the "Keep them on this device" row. */
export function openPictureCard({ doc = document, pictures, above = false, gentle = () => false, onChoice = () => {}, onClose = () => {}, pickFolder = null,
  useLibrary = null, keep = null, navigate = (url) => doc.defaultView?.location.assign(url) }) {
  const legal = createLegal({ doc, gentle, above, xLines: X_LINES_PICTURES });
  /* Folders (owner 2026-11-08): desktop browsers only; a phone has no folder picker and no drop. */
  const folders = !!pickFolder || folderPickerWorks(doc);
  const choice = (kind, title, sub) => `<button type="button" data-pick="${kind}"><b>${esc(title)}</b><small>${esc(sub)}</small></button>`;
  const hosted = pictures.hasScrolllerHost;
  const first = hosted ? choice('signin', C.scrolller, C.signinSub) : choice('signin', C.signin, C.signinSiteSub);
  /* Keep (T&C 1.0.1): never beside a host that keeps a folder or hands over its library. */
  const keeping = !!keep?.available && !pickFolder && !useLibrary;
  const keepRow = keeping ? `<div class="keep-row"><label><input type="checkbox" id="pic-keep"><span><b>${esc(C.keep)}</b><small>${esc(C.keepSub)}</small></span></label>`
    + `<p class="keep-acts"><button type="button" id="pic-new" hidden>${esc(C.pickNew)}</button> <button type="button" id="pic-forget" hidden>${esc(C.forget)}</button></p></div>` : '';
  const perks = hosted ? '' : `<div class="perks">${C.perks.map(line => `<p>${esc(line)}</p>`).join('')}</div>`;
  const win = legal.show({
    title: C.title,
    head: C.head,
    body: `<p class="intro">${richText(C.change)}</p>`
      + `<div class="src">${first}${choice('files', C.files, C.filesSub)}${keepRow}${(folders ? `<p class="folder-row"><button type="button" id="pic-folder">${esc(C.folder)}</button> ${esc(C.folderDrop)}</p>` : '')}${choice('none', C.none, C.noneSub)}</div>`
      + perks
      + `<input class="tc-file" id="pic-files" type="file" multiple accept="image/*,video/*,.gif" tabindex="-1" aria-label="${esc(C.filesLabel)}">`
      + (folders ? `<input class="tc-file" id="pic-folder-input" type="file" webkitdirectory multiple tabindex="-1" aria-label="${esc(C.filesLabel)}">` : '')
      + `<p class="status" id="pic-status" role="status"></p>`
      + (above ? `<div class="foot"><button class="link" id="pic-back" type="button">${esc(C.back)}</button></div>` : ''),
  });
  const status = win.querySelector('#pic-status');
  const input = win.querySelector('#pic-files');
  let open = true, cancelRequest = null;
  const close = () => {
    if (!open) return;
    open = false;
    cancelRequest?.();
    legal.close();
    onClose();
  };
  const pick = (kind) => win.querySelector(`[data-pick=${kind}]`);

  const remote = pick('signin');
  remote.addEventListener('click', (ev) => {
    /* Standalone: the same game inside the website, in this tab. Only from the player's own press. */
    if (!hosted) { if (ev.isTrusted) navigate(C.signinUrl); return; }
    remote.disabled = true;
    status.textContent = C.checking;
    cancelRequest = pictures.chooseScrolller((accepted, reason) => {
      if (!open) return;
      if (accepted) { onChoice('scrolller'); close(); }
      else {
        remote.disabled = false;
        status.textContent = C.refused[reason] || C.refusedOther;
      }
    });
  });
  /* ---- Keep them on this device (ui/keep-files.js) ---- */
  const keepBox = win.querySelector('#pic-keep'), newBtn = win.querySelector('#pic-new'), forgetBtn = win.querySelector('#pic-forget');
  const filesSub = pick('files').querySelector('small');
  let kept = [], pickedHere = false;
  const keptNow = () => (keeping && keepBox.checked ? kept.length : 0);
  const paintKeep = () => {
    if (!keeping) return;
    const n = keptNow();
    filesSub.textContent = n ? C.keptSub.replace('{n}', n) : C.filesSub;
    newBtn.hidden = !n;
    forgetBtn.hidden = !n;
  };
  /** Into the store; answers whether something did not fit (the status line then says so). */
  const keepFiles = async (files) => {
    status.textContent = C.keeping;
    const got = await keep.save(files);
    kept = got.files || [];
    pictures.markOwnKept?.(got.kept > 0);
    const short = got.kept < got.total;
    if (open) { status.textContent = short ? C.keptSome.replace('{k}', got.kept).replace('{n}', got.total) : ''; paintKeep(); }
    return short;
  };
  const useKept = () => {
    if (!pictures.replaceOwn(kept)) return false;
    pictures.markOwnKept?.(true);
    lastPick = kept;
    pictures.setSource('own');
    onChoice('own');
    close();
    return true;
  };
  if (keeping) {
    keepBox.checked = keep.on;
    if (keepBox.checked) keep.load().then((files) => { if (open && keepBox.checked) { kept = files; paintKeep(); } });
    keepBox.addEventListener('change', async () => {
      status.textContent = '';
      const on = keepBox.checked;
      await keep.setOn(on);
      if (!on) { kept = []; pictures.markOwnKept?.(false); paintKeep(); return; }
      /* Ticked with files already in use from this visit: those are the ones kept. */
      if (lastPick?.length && pictures.source === 'own' && !pictures.ownFromFolder) await keepFiles(lastPick);
      paintKeep();
    });
    newBtn.addEventListener('click', () => { status.textContent = ''; input.click(); });
    forgetBtn.addEventListener('click', async () => {
      await keep.forget();
      kept = [];
      pictures.markOwnKept?.(false);
      if (open) { status.textContent = C.forgotten; paintKeep(); }
    });
  }

  /* The picker opens inside the press itself; a browser refuses it from anywhere later. A library host (useLibrary,
     ui/options.js) answers with the pictures the app itself uses; with nothing ticked there the picker opens as before.
     Kept files (keep row): the press uses them again, and Pick new ones opens the picker. */
  pick('files').addEventListener('click', () => {
    cancelRequest?.();
    cancelRequest = null;
    remote.disabled = false;
    if (keptNow()) {
      /* The pick of this very card is already in use (some of it did not fit): the press only goes on. */
      if (pickedHere && pictures.source === 'own') { onChoice('own'); close(); return; }
      if (useKept()) return;
    }
    status.textContent = '';
    if (!useLibrary) { input.click(); return; }
    const answered = useLibrary((kept) => {
      if (!open) return;
      if (kept) { onChoice('own'); close(); return; }
      status.textContent = '';
      input.click();
    });
    if (!answered && open) status.textContent = C.reading;
  });
  /** One pick of own files (a list, a folder or a drop) replaces the last. */
  const useFiles = (files) => {
    if (!open) return;
    const n = pictures.replaceOwn(files);
    if (!n) { status.textContent = C.notPictures; return; }
    lastPick = files;
    pictures.setSource('own');
    onChoice('own');
    /* Keep ticked: the card waits while the files go in, and stays to say so when not all of them fit. */
    if (keeping && keepBox.checked) {
      pickedHere = true;
      keepFiles(files).then((short) => { if (!short) close(); });
      return;
    }
    close();
  };
  input.addEventListener('change', () => { const files = [...input.files]; input.value = ''; useFiles(files); });
  if (folders) {
    const dir = win.querySelector('#pic-folder-input');
    win.querySelector('#pic-folder').addEventListener('click', (ev) => {
      cancelRequest?.(); cancelRequest = null; remote.disabled = false; status.textContent = '';
      if (!pickFolder) { dir.click(); return; }
      if (!ev.isTrusted) return;
      status.textContent = C.reading;
      pickFolder((kept, reason) => {
        if (!open) return;
        if (kept) { onChoice('own'); close(); }
        else status.textContent = reason === 'cancelled' ? '' : C.notPictures;
      });
    });
    dir.addEventListener('change', () => { const files = [...dir.files]; dir.value = ''; useFiles(files); });
    /* A drop anywhere on the card: files and folders, any mix, read to the bottom. */
    const veil = win.closest('.tc') || win;
    let depth = 0;
    const hasFiles = (ev) => [...(ev.dataTransfer?.types || [])].includes('Files');
    veil.addEventListener('dragenter', (ev) => { if (!hasFiles(ev)) return; ev.preventDefault(); depth++; win.classList.add('dropping'); });
    veil.addEventListener('dragover', (ev) => { if (!hasFiles(ev)) return; ev.preventDefault(); ev.dataTransfer.dropEffect = 'copy'; });
    veil.addEventListener('dragleave', () => { depth = Math.max(0, depth - 1); if (!depth) win.classList.remove('dropping'); });
    veil.addEventListener('drop', (ev) => {
      if (!hasFiles(ev)) return;
      ev.preventDefault();
      depth = 0; win.classList.remove('dropping');
      status.textContent = C.reading;
      filesFromDrop(ev.dataTransfer).then((files) => { if (open) { status.textContent = ''; useFiles(files); } });
    });
  }
  pick('none').addEventListener('click', () => {
    pictures.setSource('none');
    pictures.clearOwn();
    onChoice('none');
    close();
  });
  win.querySelector('#pic-back')?.addEventListener('click', close);
  pick('files').focus({ preventScroll: true });

  return {
    close,
    wake: () => legal.wakeNote('Choose a picture source to begin.'),
    get open() { return open; },
    get above() { return above; },
  };
}
