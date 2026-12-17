import { emiTileSprite } from '../../emi-tile-sprite.js';
import { writeScore } from '../../emi-score.js';
import { santaSrc } from './emi-kit.js';   // lane DRESS (Christmas round 2): the Santa hat on her small copies

export const UI_TAKEOVER_CSS = `
[data-et-ui] > [data-et-original]{display:none!important}
.et-ui-emi,#account-chip .et-ui-emi{display:inline-block;position:relative;width:32px;height:32px;flex:0 0 auto;pointer-events:none}
.et-ui-emi>svg{display:block;width:100%;height:100%}
#shop .et-ui-emi{width:44px;height:44px;max-width:100%}
#goal .et-ui-emi{width:52px;height:52px}
#account-chip .et-ui-emi{width:26px;height:26px}
#account-chip[data-et-ui]{color:#ffd2e5;background:#392c40}
#account-chip[data-et-ui] .et-name{display:inline;color:inherit}
[data-et-digit]{display:inline-block;position:relative;width:.90em;height:.93em;vertical-align:-.14em;color:transparent!important;text-shadow:none!important;-webkit-text-stroke:0 transparent!important;background:url("assets/img/emi/body-idle.png") center/contain no-repeat;image-rendering:pixelated;text-align:center}
[data-et-digit]::after{content:attr(data-et-digit);position:absolute;left:30%;top:27%;width:48%;height:38%;display:grid;place-content:center;font:800 .33em/1 system-ui,sans-serif;letter-spacing:0;color:#ffb3d9}
body.tb-hidecount:not(.tb-peek) [data-et-digit]{background:none;color:inherit!important}body.tb-hidecount:not(.tb-peek) [data-et-digit]::after{display:none}
@media(max-width:560px){#account-chip[data-et-ui] .et-name{display:none}}
`;

/* lane DRESS (Christmas round 2): the Santa hat on the small EMIs and on the counter's EMI digits, at the hat's spot on the
 * 859 x 869 sprite (emi.js SANTA_BOX). A digit draws the sprite contained in a .90em x .93em box, so its hat sits a little
 * lower and shorter. Built only when the swarm says its EMIs wear the hat, which is never off season. */
const SANTA_TILE = () => `<image class="et-ui-santa" href="${santaSrc()}" x="51.12" y="0" width="34.1" height="26.3" preserveAspectRatio="none" style="image-rendering:pixelated"/>`;
const SANTA_DIGIT_CSS = () => `#counter[data-et-santa] [data-et-digit]::before{content:"";position:absolute;left:51.1%;top:1.2%;width:34.1%;height:25.8%;background:url("${santaSrc()}") 0 0/100% 100% no-repeat;image-rendering:pixelated;pointer-events:none}
body.tb-hidecount:not(.tb-peek) #counter[data-et-santa] [data-et-digit]::before{display:none}`;

/** The host controls keep their own buttons, labels, prices and input listeners as the takeover changes their art.
 *  santa(): whether her copies wear the Santa hat now (lane DRESS; the swarm's answer, emi-kit.js copiesWearSanta). */
export function createUiTakeover(ctx, { santa = () => false } = {}) {
  const doc = ctx.button.el.ownerDocument, counter = ctx.parts.counter;
  const targets = new Map(), minis = new Set();
  let santaCss = false;
  const hatOn = (mini, on) => {
    const svg = mini.querySelector('svg'), had = svg?.querySelector('.et-ui-santa');
    if (on && svg && !had) svg.insertAdjacentHTML('beforeend', SANTA_TILE());
    else if (!on) had?.remove();
  };
  const digitHat = (on) => {
    if (on && !santaCss) { santaCss = true; ctx.css(SANTA_DIGIT_CSS()); }
    counter.toggleAttribute('data-et-santa', on);
  };
  let beat = Math.max(0, Math.min(9, Number(ctx.store.get('uiBeat')) || 0));
  let clock = 0, active = false, covered = false;

  function wear(button, original, account = false) {
    if (!button || targets.has(button)) return;
    const mini = doc.createElement('span');
    mini.className = 'et-ui-emi'; mini.setAttribute('aria-hidden', 'true'); mini.dataset.etPet = '';
    mini.innerHTML = emiTileSprite();
    if (santa()) hatOn(mini, true);
    minis.add(mini);
    original?.setAttribute('data-et-original', '');
    button.insertBefore(mini, original || null);
    let name = null;
    if (account) {
      name = doc.createElement('span');
      name.className = 'et-name'; name.textContent = 'EMI';
      button.appendChild(name);
    }
    button.dataset.etUi = '';
    targets.set(button, () => {
      delete button.dataset.etUi;
      original?.removeAttribute('data-et-original');
      mini.remove(); minis.delete(mini); name?.remove();
    });
  }

  function digit(on) {
    if (counter.hasAttribute('data-et-score') === on) return;
    counter.toggleAttribute('data-et-score', on);
    digitHat(on && !!santa());
    const plain = doc.getElementById('count');
    const roll = doc.querySelector('#fz-roll > .d:last-child');
    for (const node of [plain, roll]) if (node) writeScore(node, node.textContent, on);
  }
  function wearItem(el) {
    wear(el, el.querySelector(':scope > .rep-ico, :scope > .ico, :scope > .dk-i'));
  }
  function clear(keepItems = false) {
    for (const [button, undo] of targets) {
      if (keepItems && button.isConnected && button.matches('#shop .row[data-id], #dock-strip .dk-chip')) continue;
      undo(); targets.delete(button);
    }
    if (active) digit(false);
    active = false; covered = false;
  }
  function update(seconds, hive, override = false) {
    if (!hive) { clear(override); return; }
    active = true;
    clock += seconds;
    if (clock >= 2.5) {
      clock %= 2.5;
      if (beat < 9) { beat++; ctx.store.set('uiBeat', beat); }
    }
    if (beat === 0) return;
    for (const [button,undo] of targets) if (!button.isConnected) { undo(); targets.delete(button); }
    const rows = doc.querySelectorAll('#shop .row[data-id]');
    const take = beat >= 9 ? rows.length : Math.max(1,beat-2);
    for (let i=0; i<Math.min(rows.length,take); i++) {
      const row = rows[i];
      if (!row.hasAttribute('data-et-buzz')) wearItem(row);
    }
    if (beat >= 2) {
      const panel = doc.getElementById('ctl-panel-btn');
      if (panel) wear(panel, panel.firstElementChild);
    }
    if (beat >= 3) digit(true);
    if (beat >= 4) {
      const account = doc.getElementById('account-chip');
      if (account) wear(account, account.querySelector('span'), true);
    }
    if (beat >= 5) {
      const folded = [...doc.querySelectorAll('#dock-strip .dk-chip[aria-expanded="false"]')];
      for (const chip of folded.slice(0, beat >= 9 ? folded.length : beat - 4)) {
        if (!chip.hasAttribute('data-et-buzz')) wearItem(chip);
      }
      covered = [...rows, ...folded].every(el => targets.has(el));
    }
  }
  ctx.cleanup(clear);
  /** lane DRESS: the hat on or off on every small EMI and digit already out (her pick changed). */
  function santaChanged(on) {
    for (const mini of minis) hatOn(mini, on);
    if (counter.hasAttribute('data-et-score')) digitHat(on);
  }
  return { update, wearItem, santaChanged, get covered() { return covered; } };
}
