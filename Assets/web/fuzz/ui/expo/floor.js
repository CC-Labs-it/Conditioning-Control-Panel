/* ui/expo/floor.js - may this device open the Expo at all (lane EXPO, 2026-11-30; owner floor: an iPhone 12, 2020,
 * about 4 GB, and newer hold every room; an older phone gets a plain card, never a dead tab).
 *
 * A browser does not say how much memory a phone has, so the floor is read from what it does say:
 *   - deviceMemory (Chromium, Android): under 4 GB is below the floor;
 *   - an iPhone or iPad on iOS 16 or older is a 2 to 3 GB model that iOS 17 left behind (every iOS 17+ device is an
 *     iPhone XS / XR or newer); the iOS major is read from "OS 18_7" and, on iOS 26, from "Version/26";
 *   - the tab died inside the Expo twice in a row on this device (a visit that started and never closed while the page
 *     was in front): the next visit shows the card instead of trying a third time.
 * A desktop host (CCP) is never refused: it has its own pack. Cold: no Three, no asset. */

/** APPROVED by the owner 2026-11-30, frozen: never change these words without his word. He asked that the minimum
 *  requirement also stand on the selling page (handoff-1130/tc-phone-beta/BRIEF.md). */
export const FLOOR_COPY = Object.freeze({
  title: 'Not on this phone',
  body: 'The Expo needs more memory than this phone has. It opens on a newer phone, a tablet or a computer.',
  ok: 'OK',
});

export const FLOOR_MIN_GB = 4;
export const FLOOR_MIN_IOS = 17;
export const FLOOR_DEATHS = 2;
/* '.2' (2026-12-01): the first key counted a reload inside the Expo as a death, so a tester who reloaded twice was shut
 * out on a brand new iPhone; the new key forgets those marks. */
const KEY = 'fuzz.expo.visit.2';

/** The iOS major of a user agent, or null when it is not an iPhone, iPad or a touch Mac (iPadOS asks for desktop pages). */
export function iosMajor(ua = '', maxTouchPoints = 0) {
  const apple = /iPhone|iPad|iPod/.test(ua) || (/Macintosh/.test(ua) && maxTouchPoints > 1);
  if (!apple) return null;
  const os = /OS (\d+)[_.]\d/.exec(ua), version = /Version\/(\d+)/.exec(ua);
  const n = Math.max(os ? +os[1] : 0, version ? +version[1] : 0);
  return n > 0 ? n : null;
}

/** Pure: { ok, why } for one reading. why: 'memory' | 'old' | 'died' | null. */
export function expoFloor({ platform = 'web', deviceMemory, userAgent = '', maxTouchPoints = 0, deaths = 0 } = {}) {
  if (platform === 'desktop') return { ok: true, why: null };
  if (deaths >= FLOOR_DEATHS) return { ok: false, why: 'died' };
  if (typeof deviceMemory === 'number' && deviceMemory > 0 && deviceMemory < FLOOR_MIN_GB) return { ok: false, why: 'memory' };
  const ios = iosMajor(userAgent, maxTouchPoints);
  if (ios !== null && ios < FLOOR_MIN_IOS) return { ok: false, why: 'old' };
  return { ok: true, why: null };
}

function readMark(win) {
  try { const m = JSON.parse(win.localStorage.getItem(KEY) || 'null'); return m && typeof m === 'object' ? m : { open: false, deaths: 0 }; }
  catch { return { open: false, deaths: 0 }; }
}
function writeMark(win, mark) { try { win.localStorage.setItem(KEY, JSON.stringify(mark)); } catch { /* no storage: no memory of deaths */ } }

/** This page's reading. ed: the edition reading (ui/edition.js), for its platform. */
export function floorHere(win = globalThis.window, ed = {}) {
  const nav = win?.navigator || {};
  const mark = readMark(win);
  return expoFloor({ platform: ed.platform, deviceMemory: nav.deviceMemory, userAgent: nav.userAgent || '', maxTouchPoints: nav.maxTouchPoints || 0,
    deaths: (mark.deaths || 0) + (mark.open ? 1 : 0) });
}

/** A visit starts: a mark left open by the last one means that tab died inside the Expo. Answers a closer for a clean
 *  end. While the page is hidden the mark is shut (a phone that drops a tab in the background did not die in front). */
export function markVisit(win = globalThis.window) {
  const before = readMark(win);
  let deaths = (before.deaths || 0) + (before.open ? 1 : 0);
  writeMark(win, { open: true, deaths, at: Date.now() });
  const doc = win?.document;
  const onVisibility = () => writeMark(win, { open: doc.visibilityState !== 'hidden', deaths, at: Date.now() });
  doc?.addEventListener?.('visibilitychange', onVisibility);
  // A reload or a navigation away fires pagehide; a tab the phone kills for memory fires nothing. Only the second is a death.
  const onPageHide = () => writeMark(win, { open: false, deaths, at: Date.now() });
  win?.addEventListener?.('pagehide', onPageHide);
  let closed = false;
  return () => {
    if (closed) return; closed = true;
    doc?.removeEventListener?.('visibilitychange', onVisibility);
    win?.removeEventListener?.('pagehide', onPageHide);
    deaths = 0;
    writeMark(win, { open: false, deaths: 0, at: Date.now() });
  };
}
