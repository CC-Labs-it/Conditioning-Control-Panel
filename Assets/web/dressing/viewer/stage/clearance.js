// Room for her arms (lane ARMS, avwear-1215): a piece wide at the hips (a flared skirt, the Santa dress's fur hem) took
// her hanging hands, wrists and sleeve cuffs into it. Each such piece names how far from her centre line, across, her
// wrists stay while her arms hang (metres, read through her pelvis), and how much further a body shape that widens the
// piece takes it (metres at the slider's end). The worn piece that asks for the most wins; a look with none of these
// asks for nothing and poses exactly as before. LIFE turns each hanging arm out by the smallest angle that keeps its
// wrist there (viewer/life/index.js, arm clearance), in the room and in her baked tube clips alike (bake/bake.js).
//
// Every value was measured, not guessed: the worst hand, forearm or cuff point against the skirt's outer surface over
// both standing idles, at no shapes and at the hip and weight sliders' ends (lanes/ARMS.md). Pieces whose hands stay
// clear everywhere are not listed. Ids are look record ids: bought pieces as 'w:<wear id>', built-in pieces plain.

export const ARM_ROOM = {
  'w:santa_dress':  { r: 0.365 },                                                       // the fur hem: 12.7 cm into it before
  'w:maid_dress':   { r: 0.311, grow: { Body_HipsBigger: 0.009, Body_WeightPos: 0.016 } }, // 9.3 cm
  'w:kiera_skirt':  { r: 0.266, grow: { Body_HipsBigger: 0.015, Body_WeightPos: 0.037 } }, // 2.7 cm
  'w:eden_dress':   { r: 0.273, grow: { Body_HipsBigger: 0.009, Body_WeightPos: 0.028 } }, // 0.6 cm
  'w:micro_skirt':  { r: 0.251, grow: { Body_HipsBigger: 0.027, Body_WeightPos: 0.059 } }, // 0.4 cm
  // clear with no shapes (her wrists hang at 0.243 m and more): only a shape's end takes her hands into it
  'w:riley_dress':  { r: 0.24, grow: { Body_HipsBigger: 0.047, Body_WeightPos: 0.074 } },
};

/** The radius her wrists keep for what she wears: worn is a list of look record ids, morph(name) her shape's value. */
export function armRoom(worn, morph = () => 0) {
  let best = 0;
  for (const id of worn || []) {
    const e = ARM_ROOM[id];
    if (!e) continue;
    let r = e.r;
    for (const [n, k] of Object.entries(e.grow || {})) {
      const v = Number(morph(n));
      if (Number.isFinite(v) && v > 0) r += k * Math.min(1, v);
    }
    if (r > best) best = r;
  }
  return +best.toFixed(4);
}
