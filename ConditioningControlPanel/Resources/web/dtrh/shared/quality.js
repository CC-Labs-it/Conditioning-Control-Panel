/* ============================================================================
 * quality.js — the one shared quality-knob block for the 3D engine.
 *
 * Defaults are the desktop values (exactly what shipped before tiers existed).
 * scene.start() calls setQuality(tier) FIRST, before any geometry/material is
 * built, so every module that imports Q sees the resolved tier. Phones get a
 * lighter scene: no MSAA/bloom, lower DPR, fewer fog particles / wall panels /
 * tube segments — the tunnel look survives, the fill-rate bill doesn't.
 * ==========================================================================*/

export const Q = {
  tier: 'desktop',
  xr: false,             // true only for the headset tier (setQuality('xr')); the tier then reads 'mobile'
  antialias: true,
  maxDpr: 2,             // devicePixelRatio cap
  bloom: true,           // UnrealBloom composer (full-screen mip pyramid)
  tubeSegMult: 2.5,      // tunnel length-segments per depth unit
  tubeRadial: 28,        // tunnel radial segments
  fogAmbientPerDepth: 28,// ambient fog particles per depth unit
  fogPerCard: 9,         // fog particles hugging each feature card
  fogPerTitle: 60,       // fog halo particles per sector title
  fogOctaves: 2,         // simplex-noise octave pairs in the fog vertex shader
  wallRows: 7,           // gallery "TV wall" grid
  wallCols: 7,
  galleryPool: 14,       // gallery images sampled per wall
  swirlCount: 90,        // orbiting particles per feature card
  veinRadial: 18,        // branch-vein tube radial segments
  deeperRadial: 20,      // Deeper flagship tube radial segments
  leanLights: false,     // race: 7 lights -> 3 (ambient + the dresser's hemisphere + EMI's cupLight stay)
  bubbleCap: 160,        // race: live bubble sprites (each visible one is a draw call on the crisp layer)
  bubbleShards: 64,      // race: pop shard sprites
  bubbleViewAhead: 110,  // race: metres ahead beyond which a live sprite is hidden (fog has eaten it by ~80 m)
  leanSpirals: false,    // race: draw spiral pops from the two lightest bundled gifs, prefetched before the run
};

// The headset's wall-picture budgets (VR wave 7, lane K), read by engine/spawner.js and engine/wallPosters.js
// at CREATE time, after setQuality has run, and only when Q.xr is true; the flat page and the app never read
// them. Their module-level budgets are fixed at import, before setQuality, so they stay at the desktop values
// on the headset; these are the mobile values they meant, plus what the headset needs of its own.
export const XR_BUDGET = Object.freeze({
  cards: Object.freeze({
    // live budgets (the mobile tier's)
    maxLive: 8, maxVideos: 2, maxLoops: 2, spawnPerFrame: 1,
    prefetchPool: 5, prefetchInflight: 2, prefetchVideoMax: 1, loopsAhead: 1,
    imgMaxDim: 1024, gifMaxDim: 320, gifMaxFrames: 24, videoTexInterval: 1 / 20, gifUploadsPerFrame: 2,
    // the deck: stills carry the tube, a moving picture is at most one picture card in loopEvery, and a clip
    // or a loop only ever reaches a card once its first frame is decoded (that frame is its poster)
    loopEvery: 4, videoFirstFrame: true, videoWaitMs: 9000,
    // while a headset presents (engine/xr/cards/wallCards.js): size and seat (units are metres in the rig)
    // (bigger than 12 degrees from about 15 m; the flat card is 2.52 wide and passes 2.4 off the spine)
    cardW: 3.2, cardMaxH: 3.0, lat: 2.5, latJitter: 0.2, vert: 0.6,
    // the stream, in the card's own frame: born this far ahead, gone this far behind, this far apart
    spawnAhead: 52, despawnBehind: 6, gapFar: 18, gapNear: 11,
    // closing speed: the fall's own speed up to closeBase, then closeGain of anything faster (4.2 to 5.1
    // units a second over the whole headset range, so 2 s or more above 12 degrees at the default scale)
    closeBase: 4.2, closeGain: 0.015,
    // the turn toward the head (part of the way, from far to near) and the ease-in, seconds
    turnFar: 0.55, turnNear: 0.85, turnFarDist: 20, turnNearDist: 4, fadeIn: 1.2,
    // ahead of a junction chamber a card stops drifting and fades out over this many seconds, then leaves
    fadeOut: 0.8,
  }),
  posters: Object.freeze({
    poolSize: 12, texMaxDim: 256, animMax: 3, animMaxFrames: 10, animUploadsPerTick: 2,
    regionMax: Object.freeze([0, 0, 6, 16, 30]), loopFrames: 8,
    loopShare: 0.25,   // a wall poster is a moving picture this often when stills are at hand
  }),
  // The headset's video uploads (VR wave 8, lane N), read only by engine/xr/video/videoGate.js.
  video: Object.freeze({
    // <video> elements holding a decoder at once across the page (wall cards, their decode-ahead pool, the
    // junction mouths, the wall posters' frame captures). Meta publishes no number for its browser and asks
    // for one video at a time during high quality playback; two moving cards plus one warming is the budget.
    maxDecoders: 3,
    stallMs: 1500,       // a playing clip with no new frame for this long shows its poster again
    rvfcSilentMs: 700,   // requestVideoFrameCallback silent this long while the clip plays: poll its clock instead
    endGuardS: 0.12,     // no upload in a looping clip's last moments (its wrap seek flushes the decoder)
    posterMaxDim: 256,   // the still a card wears until its clip's first frame is in the texture
    canvasMaxDim: 512,   // vtex=canvas: the 2D canvas a frame is copied through
  }),
  // The headset's spectacle caps (VR wave 9, lane C): named ceilings the world-dressing families read at
  // CREATE time and never exceed. Each family scales what it shows by engine/xr/comfort.js spectacle() on top
  // of these; a cap only ever goes down after a device census says it must.
  spectacle: Object.freeze({
    dustMotes: 1500,     // engine/xr/world dust: motes in its one instanced draw
    ribsInSight: 14,     // engine/xr/world ribs: instances alive at once (one every 8 m)
    liveSlabs: 8,        // engine/xr/cards/slab.js: slabs drawn at once (wall, held and doorway cards)
    fxPool: 384,         // engine/xr/field/fxLayer.js: particles in its pool
    panners: 8,          // engine/xr/audio/space.js: HRTF panner nodes at once (equal-power beyond)
  }),
});

// Headset (WebXR, never inside the app): Q.xr is true and the tier resolves to the
// MOBILE block below, because a standalone headset is a phone-class GPU drawing two
// eyes at about 2k x 2k each at 90 Hz, so every `Q.tier === 'mobile'` budget in the
// engine (live cards and videos, poster pool, light count, fog, tube segments) applies
// there too. The one difference is MSAA: the XR projection layer multisamples off the
// context's antialias attribute, so it stays on (the tunnel spike held 90 fps with it).
// Bloom is off in that block anyway, and post-processing cannot draw into a session.
export function setQuality(tier) {
  const xr = tier === 'xr';
  Q.xr = xr;
  Q.tier = (tier === 'mobile' || xr) ? 'mobile' : 'desktop';
  if (Q.tier !== 'mobile') return;
  Object.assign(Q, {
    antialias: false,    // bloom-less additive glow hides edges well enough
    maxDpr: 1.5,
    bloom: false,
    tubeSegMult: 1.4,
    tubeRadial: 20,
    fogAmbientPerDepth: 6,
    fogPerCard: 4,
    fogPerTitle: 24,
    fogOctaves: 1,
    wallRows: 4,
    wallCols: 4,
    galleryPool: 8,
    swirlCount: 36,
    veinRadial: 12,
    deeperRadial: 14,
    leanLights: true,    // 7 lights -> 3: every lit material's fragment loop shrinks with the light count
    bubbleCap: 100,      // the run holds 46-93 live on desktop's 160; the pool is 100 sprite materials smaller
    bubbleShards: 24,    // 2026-09-10 (phone: "fps drop a lot ... too many effects or bubbles"): a pop's sparkle is 24 draw calls, not 32
    bubbleViewAhead: 64, // what the fog has already folded away is not drawn; 64 m is 2.9 s ahead at cruise, still past where a bubble first reads
    leanSpirals: true,   // sp6 + sp7 (0.8 MB together) instead of a 2.2-5.3 MB gif fetched mid-lap
  });
  if (xr) Q.antialias = true;   // the headset keeps MSAA (see the note above setQuality)
}
