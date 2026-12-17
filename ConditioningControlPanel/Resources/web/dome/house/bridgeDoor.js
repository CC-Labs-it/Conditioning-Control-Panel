/* ============================================================================
 * dome/house/bridgeDoor.js - the flat page's lobby for a video the CCP app sent
 * (lane PAGE made the first connect step; lane HSUX, 2026-12-10, made it one
 * button: the owner's "fix the Ux, make it dumb proof"; core/bridge.js has the
 * bridge's rules).
 *
 * Once the PC has sent a Session or a Play pick, the ONE button on the page is
 * the session's own Enter button, renamed by listen.js ("Enter VR: Play,
 * <title>, medium"). Its press does what the moment needs:
 *   - the bridge already answers (a quiet check ran when the pick arrived,
 *     because the browser said the Local Network Access permission is granted):
 *     the press goes straight on to session.js and enters VR;
 *   - the first time, the press opens a card that says what the headset is
 *     about to ask ("press Allow") with one button that does the first fetch
 *     (the browser's prompt needs a press); if that fetch still fails, a second
 *     card says the certificate warning comes next ("press Advanced, then
 *     Proceed") with one button that opens the bridge's accept page; the page
 *     comes back by itself with ?bridgeok=1, connects on its own, and the
 *     Enter button enters VR;
 *   - a real failure (the CCP app closed, another Wi-Fi) gets its own line
 *     with the one thing to do, and the press tries again.
 * A first-time step never shows failure wording. The pick waiting on the Enter
 * button is kept across the trip to the accept page (the intent poll skips an
 * id it saw before, so the page would lose it).
 * Lane LOBBY2 (VR first, owner go 2026-12-10): with no pick at all, the page
 * reads the account's live bridge from the intent poll (the CCP app posts its
 * address to the website while it runs), so the same one Enter press leads
 * through the same one-time cards when needed and lands at the doors, where a
 * Session or a Play picked inside VR uses the bridge. With no CCP app running
 * for the account, one line says to open it on the PC and Drift enters as
 * ever; a real failure with no pick says what is wrong and still lets the
 * press into VR (Drift needs nothing from the PC).
 * The kit (the owner's Wi-Fi page) resolves videos itself: no step there.
 * Hidden inside the headset (the DOM is not drawn there).
 *
 * lobbyView(s) is pure; installBridgeDoor wires it to the DOM (#bridge-door,
 * #bridge-card, built here) and to the Enter button's press (a capture
 * listener on the document that runs before session.js's own).
 *
 * Every line in BRIDGE_COPY is a PROPOSAL waiting on the owner's words.
 * ==========================================================================*/

import { searchWithoutPair, BLOCKED_LINE } from '../core/bridge.js';
import { readIntent } from './remote.js';
import { certStepsOf, currentBrowser, PC_NOTE } from './browser.js';

/** PROPOSAL (lanes HSUX and LOBBY2, waiting on the owner): the flat page's words for the CCP app on the PC. */
export const BRIDGE_COPY = Object.freeze({
  // lane LOBBY2: with no pick the account's live bridge decides (none, found, home, lostHome, deniedHome)
  // lane LINK (2026-12-11): what to do in plain words, the CCP app, its VR page and the same Wi-Fi
  none: 'To watch sessions and play levels in VR, open the CCP app on your PC, go to its VR page, and keep the PC and this headset on the same Wi-Fi. Drift works without the CCP app: press the Enter VR button at the bottom of this page.',
  found: 'The CCP app is open on your PC. Press the Enter VR button at the bottom of this page to connect this headset to the CCP app, with one or two questions the first time.',
  home: 'The headset is connected to the CCP app on your PC. Press the Enter VR button at the bottom of this page, then pick a session or a level inside VR.',
  lostHome: 'The headset cannot find the CCP app on your PC, so check that the headset and the PC are on the same Wi-Fi. Drift works without the CCP app: press the Enter VR button at the bottom of this page.',
  deniedHome: 'The headset browser is not allowed to find devices on your network, so it cannot reach the CCP app on your PC until you allow local network access for this site in the browser settings. Drift works without the CCP app.',
  sent: 'The CCP app on your PC sent a video to this headset. Press the Enter VR button at the bottom of this page.',
  ready: 'The headset is connected to the CCP app on your PC. Press the Enter VR button at the bottom of this page to start the video.',
  trying: 'Looking for the CCP app on your PC, which takes a few seconds.',
  lost: 'The headset cannot find the CCP app on your PC. Check that the CCP app is open on your PC and that the headset and the PC are on the same Wi-Fi, then press the Enter VR button again.',
  denied: 'The headset browser is not allowed to find devices on your network, so it cannot reach the CCP app on your PC. Allow local network access for this site in the browser settings, then press the Enter VR button again.',
  refused: 'The CCP app on your PC was restarted, so the headset needs the video again. On your PC, press Play in VR on the video once more.',
  wrong: 'Something other than the CCP app answered at the address of your PC. On your PC, press Play in VR on the video once more.',
  // preview bug 2 (owner's pick A): the website says the CCP app runs, the certificate is trusted, the PC does not answer
  blocked: BLOCKED_LINE,
  nopair: 'The headset cannot find the CCP app on your PC yet. Keep the CCP app open on your PC on its VR page, with the PC and this headset on the same Wi-Fi, and this page finds it by itself.',
  // {who}: 'the headset', or 'the browser' when the page runs on the PC itself; {steps}: browser.js CERT_STEPS
  ask: Object.freeze({
    title: 'One time only: let {who} find your PC',
    body: 'Next, {who} asks whether this page may find devices on your local network. Press Allow, so {who} can reach the CCP app on your PC.',
    button: 'Find the CCP app on my PC',
  }),
  cert: Object.freeze({
    title: 'One time only: trust your PC',
    body: 'Next, {who} shows a warning about the certificate of your PC, because the CCP app made that certificate itself. {steps}, and this page comes back by itself.',
    button: 'Open the page of the CCP app on my PC',
  }),
});

/** Preview bug 2: the lost line with a pick, when the website says the CCP app runs (the open-the-app sentence gives way). */
export const LOST_BLOCKED = 'The headset cannot find the CCP app on your PC. ' + BLOCKED_LINE + ' Then press the Enter VR button again.';

/** Lane HSUX: how long the page trusts that this headset accepted a PC's certificate, the pick's trip, the quiet retry. */
export const LOBBY = Object.freeze({
  trustKey: 'vr-bridge:trusted', askedKey: 'vr-bridge:asked', pickKey: 'vr-bridge:pick',
  trustMs: 3 * 24 * 3600 * 1000,   // after this a failed connect goes through the certificate card again (harmless if still trusted)
  pickMs: 10 * 60 * 1000,          // the server keeps an intent 10 minutes
  // lane LINK: the Enter button and the doors wait for the website's first answer about the CCP app (linkWaitMs after the
  // page starts listening, linkCapMs after the load at most), so nobody enters VR before the page knows whether the PC is there
  linkWaitMs: 5000,
  linkCapMs: 15000,
  retryMs: 8000,                   // a quiet check while a pick waits and the PC did not answer (only where the browser allows it)
});

/** Whether a pick needs the CCP app's bridge before VR: a Session or Play on the website (the kit resolves videos itself). */
export const needsBridge = (pick, base) => !!pick && (pick.mode === 'session' || pick.mode === 'play') && base !== 'kit';
/** Lane LOBBY2: whether the Enter press goes by the bridge: a pick that needs it, or no pick on the website while the
 *  account's live bridge is known (the CCP app runs on the PC). */
export const wantsBridge = (pick, base, live) => needsBridge(pick, base) || (!pick && base !== 'kit' && live === 'known');

/** A card's words for a browser (browser.js browserOf): who asks, that browser's certificate buttons, the PC VR note. */
export function cardFor(id, browser = null) {
  const c = BRIDGE_COPY[id];
  const pc = !!(browser && browser.pc);
  const fill = (t) => t.split('{who}').join(pc ? 'the browser' : 'the headset').replace('{steps}', certStepsOf(browser));
  const body = fill(c.body);
  return { id, title: fill(c.title), body: pc ? body + ' ' + PC_NOTE : body, button: c.button };
}

/**
 * What the lobby shows and what the Enter press does. Pure.
 *   s = { base, presenting, pick, bridge (core/bridge.js state), perm (granted | prompt | denied | unknown: the browser has
 *         no Local Network Access permission, so no card for it), asked, trusted, step (null | 'ask' | 'cert'), browser,
 *         live (lane LOBBY2: the account's live bridge on the intent poll: 'unknown' before the first answer, 'none', 'known';
 *         lane LINKDOOR: 'unlinked' when the website answered 401, the link button over the doors says it all),
 *         waiting (lane LINK: true until the website's first answer, at most LOBBY.linkWaitMs after the poll starts) }
 *   -> { line: text | null, card: { id, title, body, button } | null,
 *        gate: 'enter' (session.js enters VR) | 'ask' (the first card) | 'connect' (a fetch on the press)
 *              | 'wait' (a check runs: the press does nothing) | 'hold' (the PC must send again) | 'card' (a card is up) }
 */
export function lobbyView({ base = 'site', presenting = false, pick = null, bridge = 'none', perm = 'unknown', asked = false, trusted = false, step = null, browser = null, live = 'unknown', waiting = false } = {}) {
  if (presenting) return { line: null, card: null, gate: 'enter' };
  const v = (line, gate) => ({ line, card: null, gate });
  // lane LINK: the website has not answered yet whether the CCP app runs: the press waits (a few seconds at most)
  if (waiting && base !== 'kit') return v(BRIDGE_COPY.trying, 'wait');
  if (!wantsBridge(pick, base, live)) {
    // a Drift pick, the kit, or no pick with no CCP app running for the account (lane LOBBY2: the one plain line)
    if (pick || base === 'kit') return v(null, 'enter');
    if (bridge === 'on') return v(BRIDGE_COPY.home, 'enter');   // an older CCP app's pairing, still answering
    return v(live === 'unknown' || live === 'unlinked' ? null : BRIDGE_COPY.none, 'enter');
  }
  if (step === 'ask') return { line: null, card: cardFor('ask', browser), gate: 'card' };
  if (step === 'cert') return { line: null, card: cardFor('cert', browser), gate: 'card' };
  if (!pick) {
    // lane LOBBY2: no pick, the CCP app runs on the PC: the one Enter press connects (the one-time cards the first time)
    // and lands at the doors; a real failure says what is wrong and still lets the press into VR, where Drift works
    switch (bridge) {
      case 'on': return v(BRIDGE_COPY.home, 'enter');
      case 'trying': return v(BRIDGE_COPY.trying, 'wait');
      case 'refused': return v(BRIDGE_COPY.trying, 'enter');   // the app restarted: the poll brings its new address
      case 'wrong': return v(BRIDGE_COPY.lostHome, 'enter');
      case 'none': return v(BRIDGE_COPY.none, 'enter');
      default:
        if (perm === 'denied') return v(BRIDGE_COPY.deniedHome, 'enter');
        if (!asked && perm === 'prompt') return v(BRIDGE_COPY.found, 'ask');
        if (bridge === 'unreached' && trusted) return v(BRIDGE_COPY.lostHome + ' ' + BRIDGE_COPY.blocked, 'enter');   // live is known here
        return v(BRIDGE_COPY.found, 'connect');
    }
  }
  switch (bridge) {
    case 'on': return v(BRIDGE_COPY.ready, 'enter');
    case 'trying': return v(BRIDGE_COPY.trying, 'wait');
    case 'refused': return v(BRIDGE_COPY.refused, 'hold');
    case 'wrong': return v(BRIDGE_COPY.wrong, 'hold');
    case 'none': return v(BRIDGE_COPY.nopair, 'hold');
    default:   // paired (not tried yet) or unreached
      if (perm === 'denied') return v(BRIDGE_COPY.denied, 'connect');
      if (!asked && perm === 'prompt') return v(BRIDGE_COPY.sent, 'ask');   // only where the browser has that question
      // preview bug 2: with the website saying the CCP app runs, the line names the Windows network in place of "open the app"
      if (bridge === 'unreached' && trusted && live === 'known') return v(LOST_BLOCKED, 'connect');
      if (bridge === 'unreached' && trusted) return v(BRIDGE_COPY.lost, 'connect');
      return v(BRIDGE_COPY.sent, 'connect');
  }
}

/** This page's own address without the pairing or the return marker: where the PC page sends the player back. */
export function returnUrlOf(loc) {
  if (!loc) return '';
  return loc.origin + loc.pathname + searchWithoutPair(loc.search) + (loc.hash || '');
}

const readJson = (storage, k) => { try { return storage ? JSON.parse(storage.getItem(k) || 'null') : null; } catch (e) { return null; } };
const writeJson = (storage, k, v) => { try { if (storage) storage.setItem(k, v == null ? '' : JSON.stringify(v)); } catch (e) { /* private mode */ } };

// the line at the top of the flat page, clear of the doors and the Enter button (the start error, rare, sits there too)
const CSS = 'position:fixed;left:50%;top:16px;transform:translateX(-50%);z-index:60;box-sizing:border-box;'
  + 'width:min(560px,calc(100vw - 32px));padding:12px 16px;border-radius:8px;text-align:center;'
  + 'color:rgb(255,236,244);background:rgba(10,4,14,.72);border:1px solid rgba(255,255,255,.22);font:15px system-ui,sans-serif';
// a card: the middle of the page, over everything, with its one button
const CARD = 'position:fixed;left:50%;top:50%;transform:translate(-50%,-50%);z-index:70;box-sizing:border-box;'
  + 'width:min(560px,calc(100vw - 32px));padding:22px 24px;border-radius:10px;text-align:center;'
  + 'color:rgb(255,236,244);background:rgba(10,4,14,.9);border:1px solid rgba(255,255,255,.35);font:16px/1.45 system-ui,sans-serif';
const BTN = 'margin:16px 6px 0;padding:12px 22px;font:600 16px system-ui,sans-serif;color:#fff;background:rgba(20,12,28,.78);'
  + 'border:1px solid rgba(255,255,255,.6);border-radius:8px;cursor:pointer';

/**
 * installBridgeDoor({ bridge, base, xr, doc, loc, nav, storage, pick, now, win, browser })
 *   pick() -> the pick waiting on the Enter button (listen.js pending), or null
 *   -> { offer(raw), live(raw | null, { dead }), press() -> handled, cardPress(), returned(), back(), takePick(), render(),
 *        view(), state(), dispose() }
 *   offer(raw): a pairing from a pick; it connects at once only when the browser already allows it (bridge.mayTryAlone),
 *   else the Enter press leads into the one-time steps. live(raw): the same for the account's live bridge (lane LOBBY2).
 */
export function installBridgeDoor({ bridge, base = 'site', xr = null, doc = (typeof document !== 'undefined' ? document : null),
  loc = (typeof location !== 'undefined' ? location : null), nav = (url) => { if (loc) loc.assign(url); }, storage = null,
  pick = () => null, now = () => Date.now(), win = (typeof window !== 'undefined' ? window : null), browser = currentBrowser() } = {}) {
  const st = { presses: 0, connects: 0, accepts: 0, offers: 0, repeats: 0, returned: 0, restored: 0, retries: 0, entered: 0, lives: 0, forgot: 0,
    shown: null, card: null, gate: null };
  let step = null, perm = 'unknown';
  let live = 'unknown';   // lane LOBBY2: the account's live bridge on the intent poll: unknown, none, known
  let asked = false;
  // lane LINK: the website's first answer about the CCP app; until it comes (or the wait runs out) the press waits
  let heard = base === 'kit';
  let waitEnd = now() + LOBBY.linkCapMs, waitT = null;
  const waiting = () => !heard && now() < waitEnd;
  const armWait = () => {
    if (!win || typeof win.setTimeout !== 'function') return;
    if (waitT != null) { try { win.clearTimeout(waitT); } catch (e) { /* ignore */ } }
    waitT = heard ? null : win.setTimeout(() => { waitT = null; render(); }, Math.max(0, waitEnd - now()) + 20);
  };
  try { asked = !!(storage && storage.getItem(LOBBY.askedKey) === '1'); } catch (e) { asked = false; }

  const trustedMap = () => { const m = readJson(storage, LOBBY.trustKey); return m && typeof m === 'object' ? m : {}; };
  const trusted = () => { const p = bridge.pair; if (!p) return false; const at = Number(trustedMap()[p.origin]); return at > 0 && now() - at < LOBBY.trustMs; };
  function trust() {
    const p = bridge.pair;
    if (!p) return;
    const m = trustedMap();
    for (const k of Object.keys(m)) if (!(now() - Number(m[k]) < LOBBY.trustMs)) delete m[k];
    m[p.origin] = now();
    writeJson(storage, LOBBY.trustKey, m);
  }
  const setAsked = () => { asked = true; try { if (storage) storage.setItem(LOBBY.askedKey, '1'); } catch (e) { /* private mode */ } };
  const curPick = () => { try { return pick() || null; } catch (e) { return null; } };
  const presenting = () => !!(xr && xr.presenting);
  const view = () => lobbyView({ base, presenting: presenting(), pick: curPick(), bridge: bridge.state, perm, asked, trusted: trusted(), step, browser, live, waiting: waiting() });

  let box = null, line = null, card = null, cardTitle = null, cardBody = null, cardB = null, enterB = null;
  const onEnterClick = (e) => {
    const t = e && e.target;
    const hit = t && (t.id === 'enter-vr' || (typeof t.closest === 'function' && t.closest('#enter-vr')));
    if (!hit) return;
    if (api.press()) { e.stopImmediatePropagation(); e.preventDefault(); }
  };
  if (doc && doc.body) {
    box = doc.getElementById('bridge-door');
    if (!box) { box = doc.createElement('div'); box.id = 'bridge-door'; doc.body.appendChild(box); }
    box.style.cssText = CSS;
    box.hidden = true;
    line = doc.createElement('div'); line.setAttribute('data-part', 'line');
    box.replaceChildren(line);
    card = doc.getElementById('bridge-card');
    if (!card) { card = doc.createElement('div'); card.id = 'bridge-card'; doc.body.appendChild(card); }
    card.style.cssText = CARD;
    card.hidden = true;
    cardTitle = doc.createElement('div'); cardTitle.setAttribute('data-part', 'title'); cardTitle.style.cssText = 'font-weight:700;font-size:19px;margin-bottom:10px';
    cardBody = doc.createElement('div'); cardBody.setAttribute('data-part', 'body');
    cardB = doc.createElement('button'); cardB.type = 'button'; cardB.id = 'bridge-card-go'; cardB.style.cssText = BTN;
    card.replaceChildren(cardTitle, cardBody, cardB);
    cardB.addEventListener('pointerdown', (e) => e.stopPropagation());   // not a game press
    cardB.addEventListener('click', (e) => { e.stopPropagation(); api.cardPress(); });
    if (typeof doc.addEventListener === 'function') doc.addEventListener('click', onEnterClick, true);   // before session.js hears it
  }

  function render() {
    const v = view();
    st.shown = v.line ? bridge.state : null;
    st.card = v.card ? v.card.id : null;
    st.gate = v.gate;
    if (!box) return v;
    box.hidden = !v.line;
    line.textContent = v.line || '';
    card.hidden = !v.card;
    if (v.card) { cardTitle.textContent = v.card.title; cardBody.textContent = v.card.body; cardB.textContent = v.card.button; }
    // one button at a time: the Enter button steps aside while a card is up
    enterB = enterB || doc.getElementById('enter-vr');
    if (enterB && enterB.style) enterB.style.visibility = v.card ? 'hidden' : '';
    return v;
  }

  async function readPerm() {
    let p = 'unknown';
    try { p = typeof bridge.permission === 'function' ? await bridge.permission() : 'unknown'; } catch (e) { p = 'unknown'; }
    if (p !== perm) { perm = p; render(); }
    return perm;
  }

  /** The fetch that follows a press (the browser's Local Network Access prompt needs one). Starts inside the press. */
  function pressedConnect() {
    st.connects++;
    setAsked();
    step = null;
    const running = bridge.connect({ pressed: true });
    render();
    return Promise.resolve(running).then(async (out) => {
      await readPerm();
      if (out === 'on') step = null;
      else if (out === 'unreached' && perm !== 'denied' && !trusted()) step = 'cert';
      render();
      return out;
    });
  }

  let timer = null;
  const quiet = async () => {
    if (presenting() || step || !wantsBridge(curPick(), base, live) || bridge.state !== 'unreached') return;
    if (!(await bridge.mayTryAlone())) return;
    st.retries++;
    await bridge.connect();
  };
  // any answer from the CCP app proves this headset trusts the PC's certificate
  const offs = [bridge.onChange((s) => { if (s === 'on') trust(); render(); })];
  if (bridge.state === 'on') trust();
  if (xr && typeof xr.on === 'function') { offs.push(xr.on('start', () => { step = null; render(); })); offs.push(xr.on('end', () => render())); }
  if (doc && win && typeof win.setInterval === 'function') timer = win.setInterval(() => { quiet(); }, LOBBY.retryMs);
  readPerm();
  render();
  armWait();

  const api = {
    async offer(raw) {
      st.offers++;
      if (!bridge.set(raw, 'intent')) return bridge.state;
      await readPerm();
      if (bridge.state !== 'on' && bridge.state !== 'trying' && (await bridge.mayTryAlone())) await bridge.connect();
      render();
      return bridge.state;
    },
    /**
     * Lane LOBBY2: the account's live bridge from the intent poll (remote.js onBridge), with no send from the PC. A bridge:
     * paired at once, and asked at once where the browser allows it without a press. null: no CCP app runs for this
     * account (it stopped, or panic, Lockdown or sign-out stopped its bridge), so a pairing that came from the live bridge
     * or from storage is let go (a pick's own stays); { dead }: the routes are gone, nothing is let go.
     */
    async live(raw, { dead = null } = {}) {
      st.lives++;
      heard = true;
      if (raw) {
        live = 'known';
        if (!bridge.set(raw, 'live')) { render(); return bridge.state; }
        await readPerm();
        if (bridge.state !== 'on' && bridge.state !== 'trying' && (await bridge.mayTryAlone())) await bridge.connect();
        render();
        return bridge.state;
      }
      // lane LINKDOOR: signed out, the doors carry "Link with the CCP app", so the flat page's line says nothing of the PC
      live = dead === 'signed-out' ? 'unlinked' : 'none';
      if (!dead && bridge.pair && (bridge.from === 'live' || bridge.from === 'storage')) { st.forgot++; bridge.forget(); }
      render();
      return bridge.state;
    },
    /** Lane LINK: the remote started asking the website: the wait ends LOBBY.linkWaitMs from now at the latest. */
    listening() { if (heard) return; waitEnd = Math.min(waitEnd, now() + LOBBY.linkWaitMs); armWait(); render(); },
    /** Lane LINK: the website answered (linked, signed out or no routes): the press and the doors go on. */
    heard() { if (heard) return; heard = true; armWait(); render(); },
    /** Lane LINK: true while the page waits on the website's first answer (the doors refuse presses on the flat page). */
    waiting,
    /** The Enter button's press: true when the lobby took it (session.js must not enter VR), false to let it through. */
    press() {
      const v = view();
      st.presses++;
      switch (v.gate) {
        case 'ask': step = 'ask'; render(); return true;
        case 'connect': pressedConnect(); return true;
        case 'wait': case 'hold': case 'card': st.repeats++; render(); return true;
        default: st.entered++; return false;
      }
    },
    /**
     * Preview bug 25: a door pressed on the flat page, before VR. While the lobby wants a step (the Allow card, the
     * fetch, the certificate card, a wait), the door press does what the Enter VR press would do and the door does not
     * answer (true); once the press would enter VR, the door answers as before (false). Inside VR: always false.
     */
    door() {
      if (presenting() || view().gate === 'enter') return false;
      st.doors = (st.doors || 0) + 1;
      return api.press();
    },
    /** The card's one button. */
    cardPress() {
      if (step === 'ask') { pressedConnect(); return 'connect'; }
      if (step === 'cert') {
        const url = bridge.acceptUrl(returnUrlOf(loc));
        if (!url) { step = null; render(); return null; }
        const p = curPick();
        if (p) writeJson(storage, LOBBY.pickKey, { it: p, at: now() });
        st.accepts++;
        nav(url);
        return 'accept';
      }
      return null;
    },
    /** The page came back from the accept page (?bridgeok=1): this PC's certificate is trusted here now. */
    returned() { st.returned++; step = null; trust(); render(); },
    /** The page came back from the browser's back-forward cache (the player pressed back): look again, quietly. */
    async back() {
      if (step === 'cert') step = null;
      render();
      if (bridge.pair && bridge.state !== 'on' && bridge.state !== 'trying' && (await bridge.mayTryAlone())) await bridge.connect();
      render();
    },
    /** The pick kept across the trip to the accept page (once, while fresh), checked again as an intent; else null. */
    takePick() {
      const j = readJson(storage, LOBBY.pickKey);
      if (!j) return null;
      writeJson(storage, LOBBY.pickKey, null);
      if (!(now() - Number(j.at) < LOBBY.pickMs)) return null;
      const it = readIntent(j.it);
      if (it) st.restored++;
      return it;
    },
    render,
    view,
    /** Preview bug 2: the website says the CCP app runs, the certificate is trusted, and the PC does not answer. */
    blocked: () => live === 'known' && bridge.state === 'unreached' && trusted(),
    state: () => ({ ...st, step, perm, asked, live, waiting: waiting(), browser: browser ? browser.id : null, trusted: trusted(), box: box ? !box.hidden : null, line: line ? line.textContent : null,
      cardShown: card ? !card.hidden : null }),
    dispose() {
      for (const o of offs) { try { o(); } catch (e) { /* ignore */ } }
      if (timer != null && win) { try { win.clearInterval(timer); } catch (e) { /* ignore */ } }
      if (waitT != null && win) { try { win.clearTimeout(waitT); } catch (e) { /* ignore */ } }
      if (doc && typeof doc.removeEventListener === 'function') doc.removeEventListener('click', onEnterClick, true);
      for (const el of [box, card]) if (el && el.parentNode) el.parentNode.removeChild(el);
    },
  };
  return api;
}
