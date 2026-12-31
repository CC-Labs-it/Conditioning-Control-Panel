// How far her long hair may show through what she wears (lane HAIRCLIP, avwear-1215): a depth pull in centimetres per
// worn piece. The hair shader (stage/look.js hairPatch) takes each hair point's depth as if it were this much nearer to
// the camera, below her chin only, so a lock that hangs a little behind a collar, ruffle or strap is drawn over it whole
// and a lock far behind it stays covered. The points never move. Nothing worn from this list = 0 = the hair as built.
// The largest value among the pieces she shows wins. Keys: bought wear ids as in build/wear/index.json, built-in
// outfit ids as in the manifest. harness_collar is left out on purpose: its cape lies over her hair at the back,
// and any pull shows patches of hair through it.
export const HAIR_PULL_CM = {
  santa_dress: 5,
  harness_ruffle: 4,
  collar_top: 2.5,
  kiera_jumper: 2.5,
  nurse_dress: 2.5,
  maid_dress: 2.5,
  ashley_top: 2.5,
  leather_catsuit: 2.5,
  zip_bustier: 2,
  outfit_warrior_top: 2.5,
};

// metres for the pieces shown now (ids without the w: prefix)
export function hairPullFor(ids, table = HAIR_PULL_CM) {
  let cm = 0;
  for (const id of ids || []) { const v = table[id]; if (typeof v === 'number' && v > cm) cm = v; }
  return cm / 100;
}
