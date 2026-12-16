/* ui/dev-speed.js - the gate for the phone bench's speedrun lever (2026-11-30, handoff-1129/tc-phone-cockpit/fix9/NOTES.md
 * "Speedrun on the bench"). window.fuzz.speed sets sim/economy.js setDevSpeed (an income multiplier that lives in the
 * module only, never in a run or a save). main.js hands that door out only through here: on a tune host (ui/perf.js
 * tuneHost: localhost, LAN addresses, *.pages.dev, the same hosts that read the heat- numbers), never on the live site
 * or any other host. Pure. */
import { tuneHost } from './perf.js';

/** The setter on a tune host, null anywhere else (and null without a setter). */
export const devSpeedDoor = (hostname, set) => (tuneHost(hostname) && typeof set === 'function' ? set : null);
