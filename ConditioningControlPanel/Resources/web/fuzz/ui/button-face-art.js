// Fixed artwork for the game button and its shop samples. Player text is assigned through textContent.
export const FACE_HTML = Object.freeze({
  'bi-lips': `<span class="tc-login"><span class="tc-cloud" aria-hidden="true"><i>♥</i></span><b>Sign in with Bambi Cloud</b></span>`,
  'dr-hex': `<span class="tc-download"><span class="tc-dlarrow" aria-hidden="true">⬇</span><span class="tc-dltype"><b>DOWNLOAD NOW</b><small>drone_firmware.exe</small></span><span class="tc-meter" aria-hidden="true"></span></span>`,
  'human-check': `<span class="tc-check"><span class="tc-box" aria-hidden="true"></span><b>Verify you are human</b><span class="tc-seal" aria-hidden="true"><i>↻</i><small>reFUZZ</small></span></span>`,
  'tr-pendulum': `<span class="tc-oracle">
          <span class="tc-theatre" aria-hidden="true"><span class="tc-dial"></span><span class="tc-notch"></span><span class="tc-pend"><span class="tc-chain"></span><span class="tc-ball"><span class="tc-eight">8</span><span class="tc-window"><i></i></span></span></span><span class="tc-pin"></span></span>
          <span class="tc-oracle-lettering"><small>FORTUNE TELLER</small><strong>Will I go<br><em>deeper?</em></strong><span class="tc-readout">Tap on center</span></span>
        </span>`,
  'padlock': `<span class="tc-recover"><span class="tc-key" aria-hidden="true"><i></i></span><span class="tc-mail"><small>KEYHOLDER SUPPORT</small><b>Forgot your key?</b></span></span>`,
  'censorbar': `<span class="tc-spoiler"><span class="tc-bars" aria-hidden="true"></span><small>REDACTED</small><b>Show sensitive content</b></span>`,
  'si-parcel': `<span class="tc-parcel"><span class="tc-pc-top"><span class="tc-pc-icon" aria-hidden="true"></span><span class="tc-pc-copy"><small>ORDER #1104 · TRACKING</small><b>Packed</b></span></span><span class="tc-pc-track" aria-hidden="true"><i class="on"></i><i></i><i></i><i></i><i></i></span><small class="tc-pc-item">1x frilly uniform · size: yours</small></span>`,
  /* EMI: the pixel body plus her screen face (drawn by emi-face.js drawFace into .tc-emi-art); the tag is the press hint. */
  'emi': `<span class="tc-emi"><span class="tc-emi-art"><img class="tc-emi-body" src="assets/img/emi/body-idle.png" alt="" draggable="false"></span><small class="tc-emi-tag">Pet me</small></span>`,
  /* lane UPGRADES (Christmas round 2): the Bauble style, the button as a tree ornament: a red body, a cream band and three
   * gold dots in every theme (ui/button-face-art.css; theme colours made a black ball on dark pages), inked like the clip
   * art. Sold in the Button Shop (ui/button-shop.js, listed in season or for a player who bought it in a season), bought
   * once and kept in every later run (sim/season.js keepSeasonUps). Drawn inside its own box. */
  'bauble': `<span class="tc-bauble"><svg viewBox="0 0 86 100" role="img" aria-label="Tree ornament"><ellipse cx="43" cy="7" rx="6" ry="5.5" fill="none" stroke="#28232b" stroke-width="2.4"/><circle cx="47" cy="64" r="35" fill="#c9c9c9"/><circle class="tc-bb-body" cx="44" cy="61" r="35" stroke="#28232b" stroke-width="3"/><path class="tc-bb-band" d="M9.9 53Q26 47 44 53T78.1 53A35 35 0 0 1 78.1 69Q62 75 44 69T9.9 69A35 35 0 0 1 9.9 53Z" stroke="#28232b" stroke-width="2.2" stroke-linejoin="round"/><g class="tc-bb-dot" stroke="#28232b" stroke-width="1.6"><circle cx="23" cy="61" r="3.4"/><circle cx="44" cy="61" r="3.4"/><circle cx="65" cy="61" r="3.4"/></g><path d="M21 46Q25 34 37 29" fill="none" stroke="#fff" stroke-opacity=".75" stroke-width="4" stroke-linecap="round"/><rect x="31" y="11" width="24" height="14" rx="3" fill="#e7c66b" stroke="#28232b" stroke-width="2.4"/><path d="M37 14V22M43 14V22M49 14V22" stroke="#9c7a2c" stroke-width="1.6" stroke-linecap="round"/></svg></span>`,
  'worn': `<span class="tc-playerbox"><b>Are you still watching?</b><span class="tc-playbtn"><i aria-hidden="true"></i><span>Continue watching</span></span><span class="tc-time" aria-hidden="true"></span></span>`,
});
