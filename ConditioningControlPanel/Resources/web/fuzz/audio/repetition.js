/* Short cues share a small voice budget. A delayed download is never a queue of old rewards. */
/* Round ten (owner: "if I spam it i dont see the rapid clicks on time"): the main button's click (ui_click, 0.48 s long)
 * was refused while its last copy still sounded and kept 100 ms apart, so about two clicks a second were heard. A tap
 * cue now starts on every press up to 25 a second, overlaps itself up to TAP_VOICES copies, and past that the oldest copy
 * fades out fast (TAP_STEAL_MS) instead of the new press going silent. Its own voices sit outside the shared four. */
export const TAP_VOICES = 4;
export const TAP_GAP_MS = 40;
export const TAP_STEAL_MS = 15;
/* The Sleigh Bell (sim/season.js BELL) rings on every hand press, 0.6 s long: it follows the click's rule with its own
 * voices, so a fast player hears every note and the oldest note steps aside. */
export const BELL_VOICES = 5;
export const BELL_GAP_MS = 45;
export function cuePolicy(url) {
  const file = String(url).split('/').at(-1).toLowerCase();
  if (/^pop\d*\.mp3$/.test(file)) return { group: 'bubble-pop', gap: 300, scale: .7 };
  if (/^ui_click\./.test(file)) return { group: file, gap: TAP_GAP_MS, scale: .75, voices: TAP_VOICES, steal: true };
  if (/^sleigh_bell\./.test(file)) return { group: file, gap: BELL_GAP_MS, scale: 1, voices: BELL_VOICES, steal: true };
  if (/^(tally_tick|count_tick)\./.test(file)) return { group: file, gap: 100, scale: .75 };
  if (/^wood_\d+\.wav$/.test(file)) return { group: 'pluck', gap: 85, scale: 1 };
  return { group: file, gap: 180, scale: 1 };
}

export function createCueBudget() {
  const requested = new Map(), started = new Map(), playing = new Set(), voices = new Map();
  let epoch = 0;
  return {
    request(url, now) {
      const policy = cuePolicy(url);
      if (now - (requested.get(policy.group) ?? -Infinity) < policy.gap) return null;
      requested.set(policy.group, now);
      return { ...policy, url, at: now, epoch };
    },
    /** stop(): fades this copy out; a stealing cue (the tap click) calls it on its oldest copy past its voice cap. */
    start(ticket, now, stop = null) {
      if (ticket?.steal) {
        if (ticket.epoch !== epoch || now - ticket.at > 250 || now - (started.get(ticket.group) ?? -Infinity) < ticket.gap) return null;
        started.set(ticket.group, now);
        const live = voices.get(ticket.group) || [];
        voices.set(ticket.group, live);
        while (live.length >= ticket.voices) { const old = live.shift(); try { old.stop?.(); } catch { /* already gone */ } }
        const me = { stop };
        live.push(me);
        let released = false;
        const release = () => { if (released) return; released = true; const i = live.indexOf(me); if (i >= 0) live.splice(i, 1); };
        return release;
      }
      if (!ticket || ticket.epoch !== epoch || now - ticket.at > 250 || playing.size >= 4 || playing.has(ticket.url)) return null;
      if (now - (started.get(ticket.group) ?? -Infinity) < ticket.gap) return null;
      started.set(ticket.group, now);
      playing.add(ticket.url);
      let released = false;
      return () => { if (!released) { released = true; if (ticket.epoch === epoch) playing.delete(ticket.url); } };
    },
    reset() { epoch++; requested.clear(); started.clear(); playing.clear(); voices.clear(); },
    get live() { return playing.size; },
    /** How many copies of a stealing cue sound now. */
    voices: (group) => voices.get(group)?.length || 0,
  };
}
