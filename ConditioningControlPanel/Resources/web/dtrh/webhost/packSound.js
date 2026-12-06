/* ============================================================================
 * webhost/packSound.js - the chosen niche pack's voice, word clips and music.
 *
 * Lane S of wave 10 owns this file. webhost/host.js calls the three functions
 * below and their names and arguments are fixed (BRIEF-WAVE10.md):
 *
 *   installPackSound({ record, masterVolume })  once, when the page says ready
 *                                               and before init goes out
 *   packSoundInit(init)                         the init message on its way out:
 *                                               return it, or a changed copy
 *                                               (modId picks the bark voice)
 *   packSoundMessage(o)                         every page -> host message the
 *                                               host does not answer itself
 *                                               (bark, sfx, fire-payload ...)
 *
 * Recorded files only. A word or line with no recorded clip stays silent.
 * This base copy does nothing, so the game sounds exactly as before.
 * ==========================================================================*/

export function installPackSound(_ctx) {}

export function packSoundInit(init) { return init; }

export function packSoundMessage(_o) {}
