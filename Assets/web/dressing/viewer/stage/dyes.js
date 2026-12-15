// What each piece of hers takes a colour on (lane COLOUR, avwear-1215), read by the dressing room and by the tube bake
// through ./dye.js. Keys are room ids: a built-in part id, or 'w:<wear id>' for a bought piece. A piece not listed
// takes no colour.
//   mode  'all'   every texel of the coloured materials takes the colour (metal kept); the default
//         'main'  only texels near the fabric's main colour do, so a clear second colour stays; tol and soft say how
//                 near (distance in chromaticity plus a little log brightness), pick which colour group is the main
//                 one: 'largest' (default), 'dark', 'light' or 'vivid'
//   only  words of the material names that are coloured (the others are kept); skip  words of those kept
//   keepMetal  false lets metal take the colour too
//   keepBelow  a shoe's sole: metres above the piece's lowest point that keep their colour
//   mask  a painted mask beside the piece's textures (path from build/wear/): its red channel is what takes the colour
//   off   the reason a piece is left out
// Her skin, and the skin a bought piece carries (SKIN_BODY), is never coloured.
export const DYES = {
  // ---- built in
  underwear_bra: {},
  underwear_briefs: {},
  outfit_pinup_dress: {},
  outfit_pinup_stockings: {},
  outfit_pinup_heels: { only: ['heels'] },             // the shoe, sole included; the fishnet over the foot follows the stockings' own row
  outfit_warrior_top: { mode: 'main' },
  outfit_warrior_pants: { mode: 'main' },
  outfit_warrior_boots: { mode: 'main', keepBelow: 0.015 },
  outfit_warrior_gloves: { mode: 'main' },
  outfit_warrior_belt: { mode: 'main' },
  // ---- bought
  'w:zara_top': {},
  'w:zara_bottom': {},
  'w:bikini_top': {},
  'w:bikini_bottom': {},
  'w:underdress': {},
  'w:choker_evie': {},
  'w:earrings_riley': { off: 'gold hoops are metal all through: a colour reads as paint on them' },
  'w:sandals_naomi': { keepBelow: 0.012 },
  'w:flats_eden': { keepBelow: 0.012 },
  'w:shoes_dakota': { mode: 'main', keepBelow: 0.012 },
  'w:boots_kiera': { keepBelow: 0.012 },
  'w:boots_shay': { keepBelow: 0.012 },
  'w:boots_monica': { keepBelow: 0.012 },
  'w:boots_maddy': { keepBelow: 0.02 },
  'w:naomi_top': {},
  'w:naomi_jeans': { only: ['jeans'] },               // the belt keeps its leather
  'w:shay_top': {},
  'w:shay_shorts': { only: ['jeans'] },               // belt and gold buckle kept
  'w:ashley_top': { only: ['jacket'] },               // the jacket; the tank under it keeps its colour
  'w:ashley_skirt': { only: ['skirt'] },
  'w:kiera_jumper': {},
  'w:kiera_skirt': { only: ['skirt'] },
  'w:riley_dress': {},
  'w:monica_dress': {},
  'w:eden_dress': {},
  'w:dakota_dress': {},
  'w:latex_suit': { keepMetal: false },               // one glossy black material, no map
  'w:leather_catsuit': { mask: 'tex/leather_catsuit_dye.png', keepMetal: false },   // the leather by its mask, piping kept; its metal map is the leather's sheen, not metal
  'w:harness_collar': { only: ['leather'] },          // rings and buckles kept
  'w:harness_ruffle': {},
  // ---- winter set (lane WEAR): one baked map each, so the main colour is found in the map and the rest kept
  'w:santa_dress': { mode: 'main', pick: 'vivid', tol: 0.2 },    // the red; white fur, black belt and gold buckle kept
  'w:santa_hat': { mode: 'main', pick: 'vivid', mask: 'tex/santa_hat_dye.png' },   // the red cloth by its painted mask, folds included; fur band and bobble kept
  'w:boots_thigh': { keepBelow: 0.012, keepMetal: false },       // the patent; its map marks patches of the shaft as metal, the ring stays silver by its own grey
  'w:satin_slip': {},
  'w:antlers': { only: ['red'], keepMetal: false },              // the red bow (its file calls it metal); antlers kept
  'w:maid_dress': { mode: 'main', pick: 'dark' },               // the navy dress; white apron, collar and bow kept
  'w:nurse_dress': { mode: 'main', pick: 'light' },              // the white dress; pink piping, buttons and red crosses kept
  'w:stockings_heels': { mode: 'main', keepBelow: 0.01 },        // stockings and shoes in one colour; gold buckle kept
  'w:zip_bustier': {},                                           // black patent; the zip is metal and stays silver
  'w:micro_skirt': {},
  'w:collar_top': {},
  'w:bunny_ears': { mode: 'main', pick: 'dark' },                // band and ears; the white inner ears kept
};
