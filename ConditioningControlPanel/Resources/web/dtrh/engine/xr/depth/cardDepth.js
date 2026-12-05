/* ============================================================================
 * engine/xr/depth/cardDepth.js - a power-up card with thickness, in the headset
 * only (VR wave 6).
 *
 * On the flat page a drifting power-up card (engine/powerupDrops.js) is three
 * flat quads, glow, frame and face, billboarded to the camera with a slow
 * roll; in stereo that reads as a sticker. While a headset presents, this
 * adds to the SAME card group a thin back plate in the card's own frame
 * colour (so the card has an edge and a back), turns it through a slow tumble
 * of a few degrees so the edge shows, and sets its glow a real depth behind
 * it. When the session ends the plate hides and the glow and the turn go back
 * to exactly the flat values, so the flat page shows the card pixel for pixel
 * as it always did. No new art: the plate is the frame colour, the face and
 * frame keep their own textures.
 *
 * Loaded only by powerupDrops.js through a dynamic import that never runs on
 * the desktop app (bridge.isHosted).
 * ==========================================================================*/

export const CARD_DEPTH = Object.freeze({
  thickness: 0.09,       // world units (the card is 2.4 x 3.05)
  plateShade: 0.45,      // the plate's colour as a part of the frame colour (an edge in shadow, the lit face in front)
  tumbleYawRad: 6 * Math.PI / 180,
  tumblePitchRad: 4 * Math.PI / 180,
  tumbleYawHz: 0.07,     // one slow turn in about 14 s
  tumblePitchHz: 0.053,
  glowBackZ: -0.6,       // the glow, this far behind the face (the flat card keeps it at -0.08)
  flatGlowZ: -0.08,
});

/**
 * Add the headset parts to one card. THREE injected; group = the card's group; w, h = its face size;
 * frameColor = the card's frame colour (hex); glow = its glow mesh.
 * Returns { turn(presenting, euler, t), show(presenting, vis), dispose(), plate }.
 */
export function addCardDepth(THREE, { group, w, h, frameColor, glow }) {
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
