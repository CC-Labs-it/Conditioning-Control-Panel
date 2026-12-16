/* ui/auto-gate.js - the phone cockpit's one spacing gate for things that open by themselves (feedback round 2, item D;
 * rules in ui/cockpit-rules.js createAutoGate). One per page: the cockpit (timed toys), the pile (EMI's quiz and the ad
 * cards) and the Mystery Boxes all ask this one. Off the phone cockpit nothing asks it. */
import { createAutoGate } from './cockpit-rules.js';

export const autoGate = createAutoGate({ now: () => (typeof performance !== 'undefined' ? performance.now() : Date.now()) });
