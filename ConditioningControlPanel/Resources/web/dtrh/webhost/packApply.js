/* ============================================================================
 * webhost/packApply.js - puts the chosen niche pack's words and pictures in force.
 *
 * Lane P of wave 10 owns this file. webhost/host.js calls the three functions
 * below and their names and arguments are fixed (BRIEF-WAVE10.md):
 *
 *   installPacks({ record, post })  once, when the page says ready and before
 *                                   init goes out; also the place to listen for
 *                                   a later choice (packs.js onPack)
 *   packInit(init)                  the init message on its way out: return it,
 *                                   or a changed copy
 *   packRunConfig(runConfig)        a dealt run config on its way out: return
 *                                   it, or a changed copy (thoughtTexts lives here)
 *
 * This base copy does nothing, so the game plays exactly as before.
 * ==========================================================================*/

export function installPacks(_ctx) {}

export function packInit(init) { return init; }

export function packRunConfig(runConfig) { return runConfig; }
