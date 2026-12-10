/* ============================================================================
 * engine/xr/depth/cardDepth.js - a power-up card with thickness, in the headset
 * only (VR wave 6; a solid slab since wave 9, lane O).
 *
 * On the flat page a drifting power-up card (engine/powerupDrops.js) is three
 * flat quads, glow, frame and face, billboarded to the camera with a slow
 * roll; in stereo that reads as a sticker. While a headset presents, this
 * adds to the SAME card group a body, turns it through a slow tumble so the
 * edge shows, and sets its glow a real depth behind it. When the session ends
 * the body goes and the glow and the turn go back to exactly the flat values,
 * so the flat page shows the card pixel for pixel as it always did. No new
 * art: the body wears the frame colour, the face and frame keep their own
 * textures.
 *
 * Wave 9: the body is the shared solid slab (engine/xr/cards/slab.js, in the
 * finish the owner picks: glass, gilt or block) behind the card's own frame,
 * with lit sides and a plain back, and the tumble is wide enough for its side
 * to show. With ?off=slabs it is wave 6's thin back plate and small tumble.
 *
 * Loaded only by powerupDrops.js and engine/xr/cards/wallCards.js through
 * dynamic imports that never run on the desktop app (bridge.isHosted).
 * ==========================================================================*/

import { makeSlab, slabsOn } from '../cards/slab.js';

export const CARD_DEPTH = Object.freeze({
  thickness: 0.09,       // world units (the card is 2.4 x 3.05)
  plateShade: 0.45,      // the plate's colour as a part of the frame colour (an edge in shadow, the lit face in front)
  tumbleYawRad: 6 * Math.PI / 180,
  tumblePitchRad: 4 * Math.PI / 180,
  tumbleYawHz: 0.07,     // one slow turn in about 14 s
  tumblePitchHz: 0.053,
  glowBackZ: -0.6,       // the glow, this far behind the face (the flat card keeps it at -0.08)
  flatGlowZ: -0.08,
  // wave 9, a solid slab: the same slow turn, wider, so the slab's side is in view most of the time
  slabYawRad: 16 * Math.PI / 180,
  slabPitchRad: 5 * Math.PI / 180,
  frameGrow: 1.08,       // the power-up's frame quad is this much bigger than its face (powerupDrops.js)
});

/**
 * Add the headset parts to one card. THREE injected; group = the card's group; w, h = its face size;
 * frameColor = the card's frame colour (hex); glow = its glow mesh; slab = false for wave 6's plate whatever the
 * family says (wallCards.js decides once per session and asks for the plate on its own off path).
 * Returns { turn(presenting, euler, t), show(presenting, vis), dispose(), plate }.
 */
export function addCardDepth(THREE, opts) {
  if (opts.slab !== false && slabsOn()) return addSlabDepth(THREE, opts);
  const { group, w, h, frameColor, glow } = opts;
  const geo = new THREE.BoxGeometry(w * 1.08, h * 1.08, CARD_DEPTH.thickness);
  const col = new THREE.Color(frameColor).multiplyScalar(CARD_DEPTH.plateShade);
  const mat = new THREE.MeshBasicMaterial({ color: col, transparent: true, opacity: 0, depthWrite: false });
  const plate = new THREE.Mesh(geo, mat);
  plate.name = 'xr-card-plate';
  plate.position.z = -CARD_DEPTH.thickness / 2;   // its front at the frame's plane, its body behind
  plate.visible = false;
  group.add(plate);

  /** The tumble, added in place to the flat card's turn for this frame (its slow roll); t = seconds. */
  function turn(presenting, euler, t) {
    if (!presenting) return;
    euler.x += CARD_DEPTH.tumblePitchRad * Math.sin(t * CARD_DEPTH.tumblePitchHz * Math.PI * 2 + 1.3);
    euler.y += CARD_DEPTH.tumbleYawRad * Math.sin(t * CARD_DEPTH.tumbleYawHz * Math.PI * 2);
  }

  /** The plate follows the card's own visibility; the glow sits back. Off the headset both are the flat card's. */
  function show(presenting, vis) {
    if (!presenting) {
      plate.visible = false;
      if (glow) glow.position.z = CARD_DEPTH.flatGlowZ;
      return;
    }
    mat.opacity = vis;
    plate.visible = vis > 0.001;
    if (glow) glow.position.z = CARD_DEPTH.glowBackZ;
  }

  function dispose() {
    group.remove(plate);
    geo.dispose();
    mat.dispose();
  }

  return { turn, show, dispose, plate };
}

/** Wave 9: the solid slab behind a power-up card, made while a headset presents and freed when it stops. */
function addSlabDepth(THREE, { group, w, h, frameColor, glow }) {
  let slab = null;
  const make = () => {
    if (!slab) slab = makeSlab(THREE, { group, mode: 'solid', w: w * CARD_DEPTH.frameGrow, h: h * CARD_DEPTH.frameGrow, frameColor });
    return slab;
  };
  make();
  slab.show(0);

  function turn(presenting, euler, t) {
    if (!presenting) return;
    euler.x += CARD_DEPTH.slabPitchRad * Math.sin(t * CARD_DEPTH.tumblePitchHz * Math.PI * 2 + 1.3);
    euler.y += CARD_DEPTH.slabYawRad * Math.sin(t * CARD_DEPTH.tumbleYawHz * Math.PI * 2);
  }

  /** The body follows the card's own visibility; the glow sits back. Off the headset the body is freed. */
  function show(presenting, vis) {
    if (!presenting) {
      if (slab) { slab.dispose(); slab = null; }
      if (glow) glow.position.z = CARD_DEPTH.flatGlowZ;
      return;
    }
    make().show(vis);
    if (glow) glow.position.z = CARD_DEPTH.glowBackZ;
  }

  function dispose() {
    if (slab) { slab.dispose(); slab = null; }
  }

  return { turn, show, dispose, get plate() { return slab ? slab.body : null; }, get slab() { return slab; } };
}
