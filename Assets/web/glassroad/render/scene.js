/* render/scene.js - buildWorld (CONTRACT.md section 6): road, rails, pads and jump lips from the
 * track MeshData, the spiral sky, the teacup kart, floating props for speed reference, particles and
 * speed lines. update(view) moves everything from the interpolated kart and FxState.
 * opts.art (render/art.js) dresses the world in the wave 1 art: textured road, rails, pads and sky,
 * the EMI kart, countdown rings, the finish arch and a seeded scatter (render/dressing.js). Without
 * it, or for any asset that failed, the greybox stand-in stays.
 * B1 (CONTRACT-B1 render/world.js): eight karts (render/karts.js: tints, pose, ghost, name tags), the
 * sprite particles for every kart plus world bursts from bus events (bumps, pickup pops, item boxes,
 * landings), boost ribbons and ground rings (render/wakes.js), ambient motes (render/motes.js), the
 * road sheen and the SCREENFX lane's item visuals (render/items/visuals.js).
 * Polish 3: the full-spectrum palette is driven by the player's speed (pal.drive), the Loom spiral gates
 * (render/spirals3d.js, tracks/<id>.spirals.json) and the media slots with their placeholders
 * (render/media.js, tracks/<id>.media.json). Each is optional: a module or layout that fails to load
 * leaves the race running without it.
 */
import {
  Scene, Group, Mesh, InstancedMesh, Object3D, BufferGeometry, BufferAttribute, Float32BufferAttribute, Color, Vector2,
  SphereGeometry, LatheGeometry, TorusGeometry, CylinderGeometry, RingGeometry, IcosahedronGeometry,
  HemisphereLight, DirectionalLight, Vector3, FogExp2,
} from 'three/webgpu';
import { S } from '../sim/state.js';
import { createMovingHazardView } from './movingHazards.js';
import { clamp, lerp, smoothstep, qrotate, v3cross, v3norm } from '../core/math.js';
import { LOOK, SKIES, FALLBACK_SKY } from './look.js';
import { waterBedPositions } from './waterBed.js';
import { createImmersion } from '../track/immersion.js';
import { createUnderwaterFx } from './underwaterFx.js';
import { Q } from './quality.js';
import { createPalette } from './materials/palette.js';
import { createRoadMaterial } from './materials/road.js';
import { createRailMaterial } from './materials/rails.js';
import { createEdges } from './edges.js';
import { createPadMaterial } from './materials/pads.js';
import { createRampView } from './ramps.js';
import { createSkyMaterial, SKY_PALETTES } from './materials/sky.js';
import { buildCountdown, buildFinish, buildScatter, reelTexture } from './dressing.js';
import { buildTerrace } from './terrace.js';
import { buildColossi } from './colossi.js';
import { buildShowcaseDressing } from './showcaseDressing.js';
import { buildCourt } from './court.js';
import { buildShadows, CATCH_LAYER } from './shadows.js';
import { sampleTrack } from './colossiMath.js';
import { createPropMaterial } from './materials/kart.js';
import { createGlowMaterial } from './materials/glow.js';
import { createParticles } from './particles.js';
import { createSpeedLines, speedFieldVisibility } from './speedlines.js';
import { buildKarts } from './karts.js';
import { createWakes } from './wakes.js';
import { createMotes } from './motes.js';
import { createSkids } from './skids.js';
import { createFinalLap, finalLapMods, createFaceGlance } from './worldFeel.js';
import { kickWobble, moteDensity, bumpCount } from './kartPose.js';
import { setLensCamera } from './lens.js';
import { racerLabels } from '../hud/format.js';
import { tagKind } from './nameTag.js';
import { createMusicRoad } from './musicRoad.js';
import { updateAudioReactiveUniforms, disposeAudioReactiveUniforms } from './audioReactive.js';
import { createPressContacts } from './pressContacts.js';
import { createTrapTicks } from './trapTelegraph.js';
import { createRailBarrier } from './railBarrier.js';
import { createSpiralBeatClock } from './spiralBeat.js';
import { largeMediaLayout } from './worldMediaScale.js';
import { worldScreenLayout, worldScreenSolids, worldScreenExistingSlots } from './worldScreens.js';
import { createWordBubbles } from './wordBubbles.js';
import { createBoostArches } from './boostArches.js';
import { createWordPopFx } from './wordPopFx.js';
import { createRoadWords } from './roadWords.js';
import { createNearDressing } from './nearDressing.js';
import { createThresholdAtmosphere } from './thresholdAtmosphere.js';
import { createCourseAtmosphere } from './courseAtmosphere.js';
import { createAfterimageBackdrop } from './afterimageBackdrop.js';
import { createWordRush } from './wordRush.js';
import { createPhraseGates } from './phraseGates.js';
import { createAirWords } from './airWords.js';
import { createVeils } from './veil.js';
import { createMarquees } from './marquee.js';
import { createCueShift } from './cueShift.js';
import { createCueGantries } from './cueGantry.js';
import { createCueBar } from './cueBar.js';
import { createCueParticles } from './cueParticles.js';
import { createCueWindows } from './cueWindows.js';
import { createCueGiants } from './cueGiants.js';
import { createCueProps } from './cueProps.js';
import { createWaterfall } from './waterfall.js';
import { buildWaterVolume } from './waterVolume.js';
import { waterTable, tableCode } from './waterMath.js';
import { buildStones } from './stones.js';
import { buildMainframe } from './mainframe.js';
import { buildKeepDressing, applyKeepRoad } from './keepDressing.js';
import { createKeepGateView } from './keepGates.js';
import { createKeepChainView } from './keepChains.js';
import { keepSpiralLayout } from './keepSpirals.js';
import { keepMediaLayout } from './keepMedia.js';
import { getKeepLayout } from '../track/keep-layout.js';
import { createKeepDrawbridge } from './keepDrawbridge.js';
import { createKeepBackdrop } from './keepBackdrop.js';
import { buildGoonworks, applyGoonworksRoad, applyGoonworksRails, goonworksMediaLayout, goonworksSpiralLayout } from './goonworks.js';
import { createGoonworksHazardView } from './goonworksHazards.js';
import { getGoonworksLayout } from '../track/goonworks-layout.js';
import { buildBoudoirDressing } from './boudoirDressing.js';
import { boudoirMediaLayout } from './boudoirMedia.js';
import { boudoirSpiralLayout } from './boudoirSpirals.js';
import { createBoudoirPerfumeView } from './boudoirPerfume.js';
import { createBoudoirHazardView } from './boudoirHazards.js';
import { buildBoudoirMirrorRoom } from './boudoirMirrorRoom.js';
import { createBoudoirWaterPalette } from './boudoirWater.js';
import { buildBoudoirForks } from './boudoirForks.js';
import { padMediaSlots } from './padMedia.js';
import { installMatrixWalk } from './matrixWalk.js';

const FWD = new Vector3();
const P4_EVENTS = new Set(['drift-start', 'drift-tier', 'drift-boost', 'trick', 'trick-land']);
// the SCREENFX lane's item visuals; missing or broken, the race runs without them
const itemsMod = await import('./items/visuals.js').catch((e) => { console.warn('[glassroad/world] no item visuals: ' + (e && e.message)); return null; });
// polish 3 layers, loaded the same way: missing or broken, the race runs without them
const spiralsMod = await import('./spirals3d.js').catch((e) => { console.warn('[glassroad/world] no spiral gates: ' + (e && e.message)); return null; });
const routesMod = await import('./routes.js').catch((e) => { console.warn('[glassroad/world] no route marks: ' + (e && e.message)); return null; });
const mediaMod = await import('./media.js').catch((e) => { console.warn('[glassroad/world] no media slots: ' + (e && e.message)); return null; });
// Layouts load with the module so every material exists before the renderer warms.
const SPIRAL_LAYOUTS = new Map();
const LAYOUT_LOADS = new Map();
let MAINFRAME_MEDIA_LAYOUT = null, THRESHOLD_MEDIA_LAYOUT = null;
/** Internal course changes must prepare layouts independently of the original page URL. */
export async function prepareWorldLayouts(trackId) {
  if (!['threshold','mainframe'].includes(trackId)) return;
  if (!LAYOUT_LOADS.has(trackId)) LAYOUT_LOADS.set(trackId, (async () => {
    const [spirals,media] = await Promise.all([
      spiralsMod ? spiralsMod.fetchSpiralLayout(trackId) : null,
      mediaMod ? mediaMod.loadMediaLayout(trackId) : null,
    ]);
    SPIRAL_LAYOUTS.set(trackId,spirals);
    if (trackId === 'mainframe') MAINFRAME_MEDIA_LAYOUT = media;
    else THRESHOLD_MEDIA_LAYOUT = media;
  })());
  await LAYOUT_LOADS.get(trackId);
}
if (globalThis.location) await prepareWorldLayouts('threshold');
if (globalThis.location?.search?.includes('mainframe')) await prepareWorldLayouts('mainframe');

/** Track MeshData -> Mesh, or null when the data is empty. */
export function meshFrom(d, material) {
  if (!d || !d.indices || !d.indices.length) return null;
  const g = new BufferGeometry();
  g.setAttribute('position', new BufferAttribute(d.positions, 3));
  g.setAttribute('normal', new BufferAttribute(d.normals, 3));
  g.setAttribute('uv', new BufferAttribute(d.uvs, 2));
  // water (wave 1): the road carries `surface` (0 glass .. 3 stream, 4 pool) and `flow` (m/s along, lateral)
  // per vertex; a mesh without them reads as glass with no current (zero filled so the shader always binds)
  const n = d.positions.length / 3;
  g.setAttribute('surface', new BufferAttribute(d.surface && d.surface.length === n ? d.surface : new Float32Array(n), 1));
  g.setAttribute('flow', new BufferAttribute(d.flow && d.flow.length === n * 2 ? d.flow : new Float32Array(n * 2), 2));
  g.setAttribute('forkWidth', new BufferAttribute(d.forkWidth && d.forkWidth.length === n ? d.forkWidth : new Float32Array(n), 1));
  g.setAttribute('roadEdge', new BufferAttribute(d.roadEdge && d.roadEdge.length === n ? d.roadEdge : new Float32Array(n).fill(1), 1));
  if (d.padDesign) g.setAttribute('padDesign', new BufferAttribute(d.padDesign, 4));
  g.setIndex(new BufferAttribute(d.indices, 1));
  g.computeBoundingSphere();
  return new Mesh(g, material);
}

/** Merge [geometry, hex] pairs into one non-indexed geometry with a `color` attribute. */
function merge(parts) {
  const pos = [], nor = [], col = [], c = new Color();
  for (const [geo, hex] of parts) {
    const g = geo.index ? geo.toNonIndexed() : geo;
    c.set(hex);
    pos.push(...g.attributes.position.array); nor.push(...g.attributes.normal.array);
    for (let i = 0; i < g.attributes.position.count; i++) col.push(c.r, c.g, c.b);
  }
  const out = new BufferGeometry();
  out.setAttribute('position', new Float32BufferAttribute(pos, 3));
  out.setAttribute('normal', new Float32BufferAttribute(nor, 3));
  out.setAttribute('color', new Float32BufferAttribute(col, 3));
  return out;
}

/** Greybox teacup on a saucer with an EMI placeholder bust. Origin = saucer base centre, forward -Z. */
function kartGeometry() {
  const R = LOOK.saucerR, v = (x, y) => new Vector2(x * R, y * R);
  const saucer = new LatheGeometry([v(0, 0), v(0.45, 0), v(1, 0.1), v(0.97, 0.16), v(0.5, 0.12), v(0, 0.12)], 32);
  const cup = new LatheGeometry([v(0, 0.12), v(0.42, 0.12), v(0.7, 0.55), v(0.78, 1.1), v(0.72, 1.1), v(0.64, 0.6), v(0, 0.3)], 32);
  const handle = new TorusGeometry(0.22 * R, 0.06 * R, 8, 16, Math.PI).rotateY(Math.PI / 2).translate(0, 0.7 * R, 0.78 * R);
  const torso = new CylinderGeometry(0.16 * R, 0.3 * R, 0.6 * R, 14).translate(0, 1.1 * R, 0);
  const head = new SphereGeometry(0.28 * R, 18, 12).translate(0, 1.62 * R, 0);
  const eye = (x) => new SphereGeometry(0.05 * R, 8, 6).translate(x * R, 1.68 * R, -0.25 * R);
  return merge([[saucer, LOOK.saucerColour], [cup, LOOK.cupColour], [handle, LOOK.cupColour],
    [torso, LOOK.emiColour], [head, LOOK.emiColour], [eye(-0.1), LOOK.faceColour], [eye(0.1), LOOK.faceColour]]);
}

function props(track) {
  const geo = new IcosahedronGeometry(1, 0), { material } = createPropMaterial(LOOK.propColour);
  const n = LOOK.props, im = new InstancedMesh(geo, material, n), o = new Object3D();
  let seed = 7;
  const rnd = (a) => { seed = (seed * 16807) % 2147483647; return a[0] + (seed / 2147483647) * (a[1] - a[0]); };
  for (let i = 0; i < n; i++) {
    const f = track.frameAt((i + 0.5) / n * track.lengthM), side = i & 1 ? 1 : -1, off = f.w / 2 + rnd(LOOK.propSideM);
    const up = rnd(LOOK.propUpM);
    o.position.set(f.p[0] + f.b[0] * side * off + f.n[0] * up, f.p[1] + f.b[1] * side * off + f.n[1] * up, f.p[2] + f.b[2] * side * off + f.n[2] * up);
    o.rotation.set(rnd([0, 6.28]), rnd([0, 6.28]), 0);
    o.scale.setScalar(rnd(LOOK.propSizeM));
    o.updateMatrix(); im.setMatrixAt(i, o.matrix);
  }
  return im;
}

/**
 * Polish 2 opts: renderer (createRenderer's wrapper: the shadow map and its tier hook), shadowsOn (the
 * Shadows option), photosafe (fx/photosafe.js, the impact glows ask it). Returns { ..., shadows, colossi }.
 */
export function buildWorld(track, feel, { art = null, bus = null, seed = 1, count = 8, renderer = null, shadowsOn = true, photosafe = null, spiralLayout = SPIRAL_LAYOUTS.get(track.id), looks = [], kartPool = null } = {}) {
  const scene = new Scene();
  // one matrix walk per frame over what moved and what shows (render/matrixWalk.js); the picture is unchanged
  installMatrixWalk(scene, renderer?.three || null);
  const isMainframe = track.id === 'mainframe';
  // Fog stays in the warmed shader; its density eases as the kart dives into the coolant reservoir.
  const submerged = track.sections.find(s => s.id === 'submerged');
  const immersion = createImmersion(track);
  if (isMainframe) scene.fog = new FogExp2('#063e49', 0);
  const boudoir = track.id === 'boudoir';
  const keep = track.id === 'keep', goon = track.id === 'goonworks', pal = createPalette(track.id);
  if (goon) scene.background = new Color('#f7d4ee');
  const owned = [], offs = [];
  const add = (m) => { if (m) { scene.add(m); owned.push(m); } return m; };

  let sun = null, hemi = null;
  if (art) {
    // the glTF props and kart are lit (standard / physical materials); everything else is unlit
    const L = isMainframe ? { ...LOOK.artLight, sky: '#d1ffe8', ground: '#142c31' } : goon ? { ...LOOK.artLight, sky: '#fff4fc', ground: '#713257' } : LOOK.artLight;
    hemi = new HemisphereLight(L.sky, L.ground, L.hemi); scene.add(hemi);
    sun = new DirectionalLight(L.sky, L.sun);
    sun.position.set(LOOK.lightDir[0], LOOK.lightDir[1], LOOK.lightDir[2]);
    scene.add(sun);
  }
  const sky = createSkyMaterial(pal, art);
  const skyMesh = add(new Mesh(new SphereGeometry(LOOK.skyRadiusM, 48, 32), sky.material));
  skyMesh.renderOrder = -1; skyMesh.frustumCulled = false; skyMesh.visible = false;
  const afterimageBackdrop = createAfterimageBackdrop({ theme: track.id, phone: Q.name === 'phone', radius: LOOK.skyRadiusM });
  scene.add(afterimageBackdrop.object);
  const keepBackdrop = keep ? createKeepBackdrop(scene, track) : null;
  const keepSky = keepBackdrop?.group.getObjectByName('keep-overcast-sky');
  if (keepSky) keepSky.visible = false;
  const keepDrawbridge = keep ? createKeepDrawbridge(scene, track, art) : null;
  const road = createRoadMaterial(pal, art, track);
  if (keep) applyKeepRoad(road, art);
  if (goon) applyGoonworksRoad(road, art, track);
  const roadMesh = add(meshFrom(track.meshes.road, road.material));
  // Built before warmup: shared static construction gives the glass road depth.
  const showcaseDressing = keep || goon || boudoir ? null : buildShowcaseDressing(track, pal, art);
  if (showcaseDressing) scene.add(showcaseDressing.group);
  const court = isMainframe || goon ? null : buildCourt(track, pal);
  if (court) scene.add(court.group);
  // wave 2: the stepping stones of every field (render/stones.js), in the scene before the warm so their
  // materials link behind the card (Firefox links programs one by one)
  let stones = null;
  try { if (!goon) { stones = buildStones(track, art, pal); scene.add(stones.group); } } catch (e) { console.warn('[glassroad/world] stones failed: ' + (e && e.message)); }
  const rails = createRailMaterial(pal, art);
  if (goon) applyGoonworksRails(rails);
  add(meshFrom(track.meshes.rails, rails.material));
  const boudoirForks = track.forks?.length ? buildBoudoirForks(track, { roadMaterial: road.material, railMaterial: rails.material, phone: Q.name === 'phone' }) : null;
  const movingHazards = createMovingHazardView(scene, track, pal, art, road.material);
  if (boudoirForks) scene.add(boudoirForks.group);
  // EDGES lane: open edges (hazard strip, lip, haze below) and rail end posts, one draw (render/edges.js)
  let edges = null;
  try { edges = createEdges(scene, track, pal, { pulse: rails.uniforms.pulse }); } catch (e) { console.warn('[glassroad/world] edges failed: ' + (e && e.message)); }
  const pad = createPadMaterial(isMainframe ? '#75f8a7' : LOOK.padColour, art && art.tex('boost-chevron-mask'), { artPads: true }), lip = createPadMaterial(LOOK.lipColour);
  const padMesh = add(meshFrom(track.meshes.pads, pad.material));
  // Composite over the transparent road and water, before wakes, with depth occlusion intact.
  if (padMesh) padMesh.renderOrder = .9;
  add(meshFrom(track.meshes.jumps, lip.material));
  // jump ramps (render/ramps.js): palette wedges, accent chevrons and the shared lit lip, built before the warm
  let rampView = null;
  try { rampView = createRampView(track, pal, { chevronMask: art && art.tex('boost-chevron-mask'), lipMaterial: lip.material, accent: pal.accentHex() }); }
  catch (e) { console.warn('[glassroad/world] ramps failed: ' + (e && e.message)); }
  if (rampView) scene.add(rampView.group);
  // the hero colossi lean over the road; the scatter keeps clear of them (WORLD lane)
  const samples = sampleTrack(track, 4);
  const mainframe = isMainframe ? buildMainframe(track, art, { samples, mediaLayout: MAINFRAME_MEDIA_LAYOUT, reactive: road.uniforms.reactive }) : null;
  if (mainframe) scene.add(mainframe.group);
  const boudoirDressing = boudoir ? buildBoudoirDressing(track, art, pal, samples) : null;
  if (boudoirDressing) scene.add(boudoirDressing.group);
  const perfumeView = boudoir ? createBoudoirPerfumeView(scene, track) : null;
  const boudoirHazardView = boudoir ? createBoudoirHazardView(scene, track, art) : null;
  const mirrorRoom = boudoir ? buildBoudoirMirrorRoom(track, art, pal) : null;
  if (mirrorRoom) scene.add(mirrorRoom.group);
  const keepDressing = keep ? buildKeepDressing(track, art, pal, samples, { reactive: road.uniforms.reactive, music: road.uniforms.music }) : null;
  if (keepDressing) scene.add(keepDressing.group);
  const keepGates = keep ? createKeepGateView(scene, track, art, { gates: getKeepLayout(track).gates }) : null;
  const keepChains = keep ? createKeepChainView(scene, track, { chains: getKeepLayout(track).chains }) : null;
  const goonworks = goon ? buildGoonworks(track, art, pal, samples) : null;
  if (goonworks) scene.add(goonworks.group);
  const goonBlushSky = goonworks?.group.getObjectByName('goonworks-blush-atmosphere');
  if (goonBlushSky) goonBlushSky.visible = false;
  const goonworksHazards = goon ? createGoonworksHazardView(scene, track, getGoonworksLayout(track), { merge: true }) : null;
  let colossi = null;
  try { colossi = art && !keep && !isMainframe && !goon && !boudoir ? buildColossi(art, track, pal, { samples }) : null; } catch (e) { console.warn('[glassroad/world] colossi failed: ' + (e && e.message)); }
  if (colossi) add(colossi.object);
  const scatter = (keep || isMainframe || goon || boudoir) ? null : buildScatter(art, track, seed, { pal, avoid: colossi ? colossi.placed : [], samples });
  const pinkAtmosphere = track.id === 'threshold' ? createThresholdAtmosphere(track, { phone: Q.name === 'phone' }) : null;
  if (pinkAtmosphere) scene.add(pinkAtmosphere.object);
  const courseAtmosphere = createCourseAtmosphere(track, { phone: Q.name === 'phone' });
  if (courseAtmosphere) scene.add(courseAtmosphere.object);
  const goonSky = courseAtmosphere?.object.getObjectByName('goonworks-expanding-whole-sky-spiral');
  if (goonSky) goonSky.visible = false;
  if (!keep && !isMainframe && !goon && !boudoir) add(scatter ? scatter.object : props(track));
  if (!keep && !isMainframe && !goon && !boudoir) add(createNearDressing(track, { phone: Q.name === 'phone' }).object);
  let terrace = null, terraceScreen = null;
  try {
    if (!keep && !isMainframe && !goon && !boudoir && art && art.model(Q.name === 'phone' ? 'threshold-slot-row-lod1' : 'threshold-slot-row-lod0')) {
      terraceScreen = reelTexture();
      terrace = buildTerrace(art, track, pal, { phone: Q.name === 'phone', samples, screenMap: terraceScreen,
        avoid: [...(colossi ? colossi.placed : []), ...(scatter && scatter.heroes ? scatter.heroes.bodies : []), ...(scatter ? scatter.placed : [])] });
      scene.add(terrace.object);
    }
  } catch (e) { console.warn('[glassroad/world] terrace failed: ' + (e && e.message)); }
  const countdown = buildCountdown(art, track, pal), finish = buildFinish(art, track, pal);
  if (countdown) {
    add(countdown.object);
    if (bus) {
      offs.push(bus.on('countdown', ({ n = 3 } = {}) => countdown.pulse(n, feel.get('juice.countdownPulses'))));
      offs.push(bus.on('go', () => countdown.go()));
    }
  }
  if (finish) add(finish.object);

  // bot looks from the race seed; online each seat's { outfit, vehicle } (B2: boot calls setLook per seat on the room's start)
  const karts = kartPool?.current || buildKarts(art, count, art && art.model('emi-teacup-kart') ? null : kartGeometry(), { seed, looks });
  if (kartPool) { if (kartPool.current) karts.rebind({art,seed}); kartPool.current = karts; }
  for (const k of karts.list) { if (kartPool) scene.add(k.root); else add(k.root); }
  // the karts' marine drives draw as one fleet (render/swimPropeller.js createPropellerFleet); it travels with the karts
  if (karts.propellers) { if (kartPool) scene.add(karts.propellers.group); else add(karts.propellers.group); }
  const kartObjs = karts.list.map((k) => k.root);
  const kart = kartObjs[0];
  const ring = createGlowMaterial(LOOK.ringColour);
  const ringMesh = new Mesh(new RingGeometry(LOOK.saucerR * 0.9, LOOK.saucerR * 1.1, 48).rotateX(-Math.PI / 2), ring.material);
  ringMesh.position.y = 0.03; kart.add(ringMesh);
  if (kartPool) owned.push(ringMesh);
  const tendril = createGlowMaterial(LOOK.tendrilColour);
  const tendrilMesh = add(new Mesh(new CylinderGeometry(0.15, 0.6, 1, 12, 1, true).translate(0, 0.5, 0), tendril.material));
  // water (wave 1): per-metre surface codes so a wake laid on water goes wider and whiter with one table read
  const water = waterTable((s) => track.frameAt(s).surface, track.lengthM);
  const waterAt = (s) => tableCode(water, s, track.lengthM);
  const particles = createParticles(feel, art), lines = createSpeedLines(feel), wakes = createWakes(feel, count, undefined, { waterAt }), motes = createMotes(pal, seed);
  add(particles.object); add(lines.object); add(motes.object);
  for (const o of wakes.objects) add(o);
  // All fluid meshes and spray materials exist before shader warmup.
  const waterPal = boudoir ? createBoudoirWaterPalette(pal) : pal;
  const waterVolume = buildWaterVolume(track, waterPal, art, { quality: Q.name, scene, renderer, reactive: road.uniforms.reactive });
  add(waterVolume.object);
  const underwaterFx=createUnderwaterFx(track,{quality:Q.name});add(underwaterFx.object);
  road.uniforms.water.coverage.value = 0;
  if (roadMesh && waterVolume.field) {
    const g = roadMesh.geometry, a = g.attributes;
    g.setAttribute('position', new Float32BufferAttribute(waterBedPositions(a.position.array, a.uv.array, waterVolume.field, track), 3));
    g.computeBoundingSphere();
  }
  let waterfall = null;
  try { waterfall = createWaterfall(track, waterPal, { particles, wakes, fluid: waterVolume.field, reactive: road.uniforms.reactive }); if (waterfall.object) add(waterfall.object); } catch (e) { console.warn('[glassroad/world] waterfall failed: ' + (e && e.message)); }
  // polish 4: glowing skid ribbons under a drift (one pooled draw call for every kart)
  const skids = createSkids(feel, count);
  // feel wave 2026-10-26 (lane C rules, render/worldFeel.js): the final-lap wake, rival glances and the motion level
  const finalLap = createFinalLap(feel), glance = createFaceGlance(feel);
  let motionLevel = 'full', racersNow = null, nowS = 0;
  add(skids.object);
  // reactions (REACT lane): bumps, walls, the countdown glance, finishes and the head sprays
  const detachKarts = karts.attach({ bus, particles });
  const railBarrier = createRailBarrier(bus, { colour: () => pal.primaryHex() });
  scene.add(railBarrier.object);
  // the lamp's soft shadows: colossi, karts and props onto the road and pads; blobs on the phone tier
  let shadows = null;
  if (renderer) {
    try {
      shadows = buildShadows(renderer, scene, sun, Q, { enabled: shadowsOn, track, samples, receivers: [roadMesh, padMesh, boudoirForks?.group.getObjectByName('fork-road')].filter(Boolean),
        casters: boudoirDressing ? (boudoirDressing.casters || []) : goonworks ? goonworks.casters : keepDressing ? keepDressing.casters : colossi ? colossi.casters : [], scatterCasters: scatter ? [scatter.object] : [], karts: kartObjs, colossi: colossi ? colossi.placed : [] });
    } catch (e) { console.warn('[glassroad/world] shadows failed: ' + (e && e.message)); }
    if (shadows && renderer.onTier) offs.push(renderer.onTier(() => shadows.retier()));
  }
  // polish 3: the Loom spiral gates across the road and the media slots (placeholders only)
  let spirals = null, media = null;
  // onPass: the player crossed a gate; boot plays that gate's own Loom on screen
  try { spirals = spiralsMod ? spiralsMod.createSpiralGates(scene, track, { layout: spiralLayout === null ? null : goon ? goonworksSpiralLayout(track) : boudoir ? boudoirSpiralLayout(track) : keep ? keepSpiralLayout(track) : spiralLayout, photosafe, feel,
    onPass: (g) => { if (bus) bus.emit('gate-pass', g); } }) : null; } catch (e) { console.warn('[glassroad/world] spiral gates failed: ' + (e && e.message)); }
  let worldScreens = null;
  try {
    const authoredLayout = goon ? goonworksMediaLayout(track) : boudoir ? boudoirMediaLayout(track) : keep ? keepMediaLayout(track) : isMainframe ? MAINFRAME_MEDIA_LAYOUT : THRESHOLD_MEDIA_LAYOUT;
    const solids = worldScreenSolids([mainframe?.group, keepDressing?.group, boudoirDressing?.group, mirrorRoom?.group, goonworks?.group, boudoirForks?.group, colossi?.object]);
    const layout = largeMediaLayout(track, authoredLayout, { samples, solids, tier: Q.name });
    worldScreens = worldScreenLayout(track, { tier: Q.name, samples, solids,
      existingSlots: worldScreenExistingSlots(track, layout, { tier: Q.name, samples }) });
    media = mediaMod ? mediaMod.createMediaSlots(scene, track, { art, feel, samples, layout,
      scrolllerShare: goon ? .6 : .5,
      placeholderPalette: goon ? ['#bd006e', '#fff9ff'] : null, extraSlots: [...worldScreens.slots, ...padMediaSlots(track)], extraSlotsDynamic: false }) : null;
  } catch (e) { console.warn('[glassroad/world] media slots failed: ' + (e && e.message)); }
  // polish 4: the drop shortcut's rail opening and landing pad (track routes); the ring swells on the player's clean landing
  let routes = null;
  try { routes = routesMod ? routesMod.createRoutes(scene, track, { photosafe }) : null; } catch (e) { console.warn('[glassroad/world] route marks failed: ' + (e && e.message)); }
  if (routes && bus) offs.push(bus.on('route-land', (p) => routes.land(p || {})));
  const kartPos = [];
  let itemVis = null;
  const boostArches = createBoostArches(scene, track);
  try { itemVis = itemsMod ? itemsMod.createItemVisuals(scene, art, feel, { photosafe, track, waterVolume, palette: () => pal.primaryHex(), backend: renderer ? renderer.backend : '' }) : null; } catch (e) { console.warn('[glassroad/world] item visuals failed: ' + (e && e.message)); }
  if (itemVis && bus) for (const name of ['item-box', 'item-fire', 'item-flyby', 'disc-bounce', 'tether-hook', 'tether-break', 'snap-burst', 'item-hit'])
    offs.push(bus.on(name, payload => itemVis.event(name, payload)));
  // the music road (handoff-1022/MUSIC-ROAD-BRIEF.md): the road, rails and helix answer the song; the
  // player's own word bubbles ride the road. No song: both rest and the race looks as before
  let musicRoad = null, wordVis = null;
  try { musicRoad = createMusicRoad({ road, rails, track, pal, photosafe, scene, art,
    helixQuietRange: goonworks?.plan.layout.tube }); } catch (e) { console.warn('[glassroad/world] music road failed: ' + (e && e.message)); }
  try { wordVis = createWordBubbles(scene, { feel, photosafe, track, pal }); } catch (e) { console.warn('[glassroad/world] word bubbles failed: ' + (e && e.message)); }
  // pass 4: the ROAD words painted on the track like road markings (render/roadWords.js, in the scene from boot for the warm)
  let roadWords = null;
  try { roadWords = createRoadWords(scene, { track, feel, photosafe, pal, waterVolume }); } catch (e) { console.warn('[glassroad/world] road words failed: ' + (e && e.message)); }
  // a word taken: the pop burst, a ring under the kart and light streaks (render/wordPopFx.js, on `word-pop`)
  let wordFx = null;
  try { wordFx = createWordPopFx(scene, { particles, wakes, kart, bus, feel, photosafe }); } catch (e) { console.warn('[glassroad/world] word pop fx failed: ' + (e && e.message)); }
  // pass 4: the popped word rushes at the camera (render/wordRush.js, a DOM layer under the cards, on `word-pop`)
  let wordRush = null;
  const phraseGates = createPhraseGates(scene, track, { feel, photosafe, bus });
  const airWords = createAirWords(scene, track, { feel, photosafe });
  const veils = createVeils(scene, track, { feel, photosafe });
  let cueMediaSource = () => null;
  const marquees = globalThis.document ? createMarquees(scene, track, { feel, photosafe, source: seed => cueMediaSource(seed) }) : null;
  // The rest of the song cue kit. Canvas-backed pieces need a document; the fog and particles do not.
  const cueShift = createCueShift(scene, { hemi, sun }), cueParticles = createCueParticles(scene);
  const doc = !!globalThis.document;
  const gantries = doc ? createCueGantries(scene, track) : null, cueBar = doc ? createCueBar(scene, track) : null;
  const cueWindows = doc ? createCueWindows(scene, track, { source: seed => cueMediaSource(seed) }) : null;
  const cueGiants = createCueGiants(scene), cueProps = doc ? createCueProps(scene, track, { particles: cueParticles }) : null;
  try { wordRush = globalThis.document ? createWordRush({ bus, feel, track, pal }) : null; } catch (e) { console.warn('[glassroad/world] word rush failed: ' + (e && e.message)); }

  // positional juice from the bus, applied in the next update (bus events flush before world.update)
  const pending = [];
  if (bus) {
    const on = (name, fn) => offs.push(bus.on(name, (p) => pending.push(fn(p || {}))));
    on('land', ({ tier = 0 }) => ['land', 0, tier]);
    for (const name of ['air-word-land', 'air-word-hop']) on(name, p => ['phrase-bounce', 0, name === 'air-word-hop' ? 1 : 0, p]);
    // polish 4 drift and trick moments go to the particle layer with their payloads; the player's arrive bare
    for (const n of P4_EVENTS) on(n, (p) => ['p4', 0, n, p]);
    // Go bursts at the player's own kart (the countdown card is the HUD half of it)
    on('go', () => ['p4', 0, 'go', {}]);
    on('racer-event', ({ racer = -1, name, p = {} }) => (P4_EVENTS.has(name) ? ['p4', racer, name, p]
      : name === 'goonworks-hit' || name === 'goonworks-launch' ? ['machine', racer, name === 'goonworks-launch' ? 1 : 0]
      : [name === 'water-hop' ? 'splash' : name, racer, (p && p.tier) || 0, p]));
    on('bump', (p) => ['bump', p.a, p.dv || 0, p.p, p.b]);
    on('bubble-ram', (p) => ['ram', p.attacker, 0, p.p, p.victim]);
    on('scan-hit', (p) => ['machine', p.racer, p.effect === 'boost' ? 1 : 0]);
    on('industry-hit', (p) => ['machine', p.racer, 0]);
    on('industry-boost', (p) => ['machine', p.racer, 1]);
    on('goonworks-hit', (p) => ['machine', p.racer ?? 0, 0]);
    on('goonworks-launch', (p) => ['machine', p.racer ?? 0, 1]);
    for (const name of ['keep-gate-hit', 'keep-chain-hit']) on(name, () => ['bump', 0, 12]);
    on('moving-trap-hit', p => ['bump', p.racer, 8]);
    for (const name of ['boudoir-press-hit', 'boudoir-sweeper-hit', 'boudoir-mirror-hit']) on(name, p => [name, 0, 12, p]);
    on('bubble-pop', (p) => ['pop', p.racer, 0, p.p]);
    on('item-box', (p) => ['box', p.racer, 0, p.p]);
    on('item-hit', (p) => ['hit', p.victim, p.verdict, p.p, p.kind]);
    // permanence (lane C): a scorch under a wall / trap hit with settling debris; a smaller debris puff on every landed hit
    on('wall', (p) => ['scorch', 0, p.dv || 0, Array.isArray(p.p) ? p.p : null]);
    on('moving-trap-hit', (p) => ['scorch', p.racer ?? 0, 8, null]);
    on('hitter-hit', (p) => ['debris', p.racer ?? 0, 6, null]);
    on('lap', (p) => ['lap', 0, 0, p]);
    on('overtake', (p) => ['glance', 0, 0, p]);
    // water (CONTRACT splash / chute): the ring, drops and lip spray; inert until the sim emits them
    on('splash', (p) => ['splash', 0, 0, p]);
    on('water-hop', (p) => ['splash', 0, 0, p]);
    on('chute', (p) => ['chute', 0, 0, p]);
    // stepping stones (BRIEF-STONES stone / void): a small ring under the player on a stone; the void is camera only
    on('stone', (p) => ['stone', 0, 0, p]);
    on('void', (p) => ['void', 0, 0, p]);
  }
  const posOf = (i) => { const o = kartObjs[i]; return o ? [o.position.x, o.position.y, o.position.z] : null; };
  function juice(e, gentle) {
    const [kind, i, a, p, b] = e, k = karts.list[i], obj = kartObjs[i], few = gentle ? 0.6 : 1;
    if (kind === 'phrase-bounce') {
      const at = p?.p || posOf(i);
      if (!at || !obj) return;
      const colours = [pal.primaryHex(), pal.accentHex(), '#fff3d9'];
      particles.burst(at, Math.round((a ? 56 : 34) * few), { colours, speed: gentle ? 1.7 : a ? 5.2 : 3.4,
        up: a ? 3.6 : .8, g: a ? 1.8 : .8, sizeM: a ? .16 : .12, lifeS: a ? .9 : .6, sparkle: .8, near: true });
      wakes.ring(at, obj.quaternion, a ? 3.3 : 2.2, { gentle, gain: a ? .85 : .65 });
      return;
    }
    if (kind === 'boudoir-press-hit' || kind === 'boudoir-sweeper-hit' || kind === 'boudoir-mirror-hit') {
      boudoirHazardView?.hit(p);
      particles.burst(posOf(i), Math.round(24 * few), { colours: ['#f6cbdc', '#e6b563', '#ffffff'], speed: 5, up: 2, sparkle: .65, near: i === 0 });
      if (k) kickWobble(k.pose, LOOK, gentle, .55);
      return;
    }
    if (kind === 'splash') { if (waterfall) waterfall.splash(p || {}, gentle); return; }
    if (kind === 'chute') { if (waterfall) waterfall.chute(p || {}, gentle); return; }
    if (kind === 'stone') {
      const deck = goonworks?.hit(p) || stones?.hit(p);
      if (deck && k && track.id === 'goonworks') kickWobble(k.pose, LOOK, gentle, .65);
      if (obj && obj.visible) {
        const near = i === 0 || obj.position.distanceTo(kart.position) < Q.kartLodM;
        wakes.ring(posOf(i), obj.quaternion, LOOK.ringMaxM[deck ? 1 : 0], { gentle, gain: LOOK.ringGain * (deck ? .8 : .4) });
        if (deck && near) {
          particles.dust(obj, gentle ? 1 : 2);
          particles.burst(posOf(i), (i ? 14 : 28) * few, { colours: track.id === 'mainframe' ? ['#50eeb2', '#e1fff4', '#45bacb'] : ['#ed3e9d', '#e8d6c0', '#b68ba5'],
            speed: gentle ? 1.4 : 3.8, sizeM: .18, lifeS: .9, sparkle: .3, up: 1.2, g: .5, near: i === 0 });
        }
      }
      return;
    }
    if (kind === 'void') return;
    if (kind === 'lap') { finalLap.lap(p || {}); return; }
    if (kind === 'glance') { glance.overtake(p || {}, nowS); return; }
    if (kind === 'scorch') {
      const r = racersNow && racersNow[i];
      if (r && r.st) skids.scorch(r.st, a >= 10 ? 1 : 0.7);
      const at = p || posOf(i);
      if (at) particles.debris(at, { groundY: at[1] });
      return;
    }
    if (kind === 'debris') { const at = posOf(i); if (at) particles.debris(at, { count: a }); return; }
    if (kind === 'machine') {
      if (!obj || !obj.visible) return;
      particles.burst(posOf(i), Math.round(36 * few), { colours: a ? ['#5cff9d','#c0ffe0','#40dbc5'] : ['#ffd04e','#ef9b30','#fff1b8'],
        speed: a ? 5 : 3, up: 1.8, sizeM: .16, lifeS: .8, sparkle: .7, near: i === 0 });
      wakes.ring(posOf(i), obj.quaternion, a ? 3.2 : 2, { gentle, gain: .65 });
      return;
    }
    if (kind === 'ram') {
      particles.burst(p, Math.round(42*few), { colours: ['#adfff1','#5cd8ff','#ffffff'], speed: 9, up: 3, sparkle: 0.8, near: i===0 || b===0 });
      if(obj) wakes.ring(p,obj.quaternion,3.5,{gentle,gain:0.8});
      return;
    }
    if (kind === 'p4') {
      if (k && obj && obj.visible) {
        particles.event(obj, k.mem, a, p, { mul: i ? LOOK.botSparkMul : 1 });
        if (a === 'trick-land') wakes.ring(posOf(i), obj.quaternion, LOOK.ringMaxM[2], { gentle });
        else if (a === 'go') wakes.ring(posOf(i), obj.quaternion, LOOK.ringMaxM[1], { gentle });
      }
      return;
    }
    // squash and stretch on hops and landings belong to the reaction layer (karts.js stepReact)
    if (kind === 'land' && a >= 1 && k && obj.visible) {
      particles.dust(obj, a);
      wakes.ring(posOf(i), obj.quaternion, LOOK.ringMaxM[Math.min(a, 3) - 1], { gentle });
    } else if (kind === 'bump') {
      // near: the player is in it, so the burst sits right under the camera (half the count and the stars)
      particles.burst(p || posOf(i), Math.round(bumpCount(a, LOOK) * few), { colours: LOOK.bumpColours, speed: LOOK.bumpSpeedMps, sparkle: 0.7, near: i === 0 || b === 0 });
    }
    else if (kind === 'pop') {
      particles.burst(p || posOf(i), Math.round(LOOK.popCount * few), { colours: LOOK.popColours, speed: LOOK.popSpeedMps, sizeM: LOOK.popSizeM, petal: 0.3, sparkle: 0.3, g: 0.15 });
      if (obj && obj.visible) wakes.ring(p || posOf(i), obj.quaternion, LOOK.ringMaxM[0], { gentle, gain: LOOK.ringGain * 0.6 });
    } else if (kind === 'box') particles.burst(p || posOf(i), Math.round(LOOK.boxCount * few), { colours: LOOK.boxColours, speed: 4, sparkle: 0.8, up: 2 });
    else if (kind === 'hit' && k) {
      if (a === 'hit') kickWobble(k.pose, LOOK, gentle, b === 'shatter' ? 0.5 : 1);
      // atlas sprays first (frost, stars, drips, glass pops); the plain burst stays the fallback
      if (particles.hit(p || posOf(i), a === 'hit' ? b : a, { few, near: i === 0 })) { /* sprayed */ }
      else if (a === 'glass' || a === 'golden' || a === 'decoy') {
        particles.burst(p || posOf(i), Math.round(14 * few), { colours: a === 'golden' ? LOOK.boxColours : LOOK.popColours, speed: 3, sparkle: 0.8 });
      }
    }
  }

  let lastT = null, padPhase = 0, eyeSet = false;
  const pressContacts = createPressContacts(track, (name, payload) => bus?.emit(name, payload));
  const trapTicks = createTrapTicks(track, (name, payload) => bus?.emit(name, payload));
  const padBeat = createSpiralBeatClock();
  const fwd = [0, 0, -1], head = [0, 0, -1], eye = [0, -1, 0], eR = [1, 0, 0], eU = [0, 0, -1], q = [0, 0, 0, 1], F = [0, 0, -1], UP = [0, 1, 0];
  /** The spiral eye: tilted from the nadir toward a slow (skyEyeTcS) flat heading, below the horizon ahead. */
  function aimEye(k, dt) {
    q[0] = k[S.quatX]; q[1] = k[S.quatY]; q[2] = k[S.quatZ]; q[3] = k[S.quatW];
    qrotate(fwd, q, F); fwd[1] = 0;
    if (Math.hypot(fwd[0], fwd[2]) < 1e-3) return;
    v3norm(fwd, fwd);
    const a = eyeSet ? Math.min(1, dt / LOOK.skyEyeTcS) : 1;
    eyeSet = true;
    head[0] += (fwd[0] - head[0]) * a; head[2] += (fwd[2] - head[2]) * a; head[1] = 0; v3norm(head, head);
    const tilt = LOOK.skyEyeTiltDeg * Math.PI / 180;
    eye[0] = head[0] * Math.sin(tilt); eye[1] = -Math.cos(tilt); eye[2] = head[2] * Math.sin(tilt);
    v3norm(eR, v3cross(eR, eye, UP)); v3cross(eU, eR, eye);
    sky.uniforms.eye.value.set(eye[0], eye[1], eye[2]);
    sky.uniforms.eyeR.value.set(eR[0], eR[1], eR[2]);
    sky.uniforms.eyeU.value.set(eU[0], eU[1], eU[2]);
  }
  const secs = track.sections;
  const sec = (i) => secs[clamp(i | 0, 0, secs.length - 1)];

  const solo = [{ st: null, meta: null, fxv: null }];
  // tag names match the HUD toasts, minimap and results (hud/format.js racerLabels); rebuilt only
  // when the racer list changes
  let labelsOf = null, labels = [];
  const EMPTY_ARR = [];
  const playerPosArr = [0, 0, 0];
  const defaultPm = { from: 0, to: 0, t: 1 };
  const gw = [0, 0, 0];
  const fromWPool = [], palWPool = [], fromW = [], palW = [];
  const deepIdx = Math.max(0, SKY_PALETTES.indexOf('deep'));
  const gi = (id) => Math.max(0, SKY_PALETTES.indexOf(id));
  const atmosphereView = { paused: false, gentle: false, reducedMotion: false,
    playerPos: null, songS: NaN, audioReactive: null };
  const pauseGentleOpts = { gentle: false, paused: false };
  const contactOpts = { active: false, paused: false, gentle: false };
  const railOpts = { paused: false, gentle: false, reducedMotion: false };
  const driveOpts = { speedMps: 0, gentle: false, paused: false };
  const kartPoseOpts = { glide: false, underwater: 0, paused: false, squash: null, gentle: false,
    topMps: 30, name: '', tagKind: 'bot', still: false, face: null, rollAdd: 0 };
  const kartParticleOpts = { mul: 1, slip: 0 };
  const waterfallKartOpts = { gentle: false, visible: false, paused: false };
  const underwaterOpts = { karts: karts.list, playerS: 0, playerPos: null, paused: false, gentle: false };
  const reactiveOpts = { paused: false, gentle: false, song: null, motion: undefined, finalLap: 0, feel };
  const waterfallOpts = { playerPos: null, gentle: false, paused: false, scroll: 1 };
  const waterVolOpts = { gentle: false, paused: false, scroll: 1, playerPos: null, playerS: 0 };
  const keepBackdropOpts = { gentle: false, paused: false, scroll: 1 };
  const musicRoadOpts = { kartS: 0, gentle: false };
  const pinkAtmOpts = { gentle: false, paused: false, reducedMotion: false };
  const boudoirView = { dt: 0, gentle: false, paused: false, beatSong: null, song: null, songS: NaN, audioReactive: null };
  const boudoirHazardOpts = { gentle: false, paused: false, active: false, dt: 0 };
  const perfumeOpts = { ready: false, gentle: false, paused: false, active: false, dt: 0 };
  const spiralOpts = { camera: null, karts: kartPos, player: 0, gentle: false, paused: false, song: null, songS: NaN, audioReactive: null };
  const mediaOpts = { camera: null, gentle: false, scrollMul: 1, contrastMul: 1, paused: false, song: null, songS: NaN, audioReactive: null };
  const routeOpts = { gentle: false, paused: false, scroll: 1 };
  const boostOpts = { paused: false, gentle: false, motion: 'full' };
  const wordOpts = { paused: false, motion: 'full', gentle: false };
  const roadWordOpts = { gentle: false, paused: false, reactive: null, motion: 'full' };
  const phraseOpts = { paused: false, mode: undefined, song: null, songS: NaN, motion: 'full', gentle: false };
  const airOpts = { paused: false, mode: undefined, gentle: false, kart: null, motion: 'full' };
  const veilPalette = ['', ''];
  const veilOpts = { paused: false, gentle: false, bass: 0, palette: veilPalette };
  const marqueeOpts = { paused: false, gentle: false, songS: NaN, song: null };
  const cueOpts = { songS: NaN, song: null, kart: null, camera: null, dt: 0, paused: false, gentle: false, speed: 0, solo: true };
  const cueShiftOpts = { paused: false, bpm: 0, gentle: false, at: null };
  const cueParticleOpts = { paused: false };
  function update(view) {
    const gentle = !!feel.get('gentle.on');
    const paused = !!view.paused;
    const raceTimeS = view.raceTimeS ?? 0;
    pauseGentleOpts.gentle = gentle; pauseGentleOpts.paused = paused;
    movingHazards.update(raceTimeS, pauseGentleOpts);
    if (keepGates) keepGates.update(raceTimeS);
    if (keepChains) keepChains.update(raceTimeS);
    goonworksHazards?.update(raceTimeS);
    const { kart: k, fx } = view;
    playerPosArr[0] = k[S.posX]; playerPosArr[1] = k[S.posY]; playerPosArr[2] = k[S.posZ];
    contactOpts.active = view.mode === 'race'; contactOpts.paused = paused; contactOpts.gentle = gentle;
    pressContacts.update(raceTimeS, playerPosArr, contactOpts);
    trapTicks.update(raceTimeS, playerPosArr, contactOpts);
    solo[0].st = k;
    const racers = view.karts && view.karts.length ? view.karts : solo;
    racersNow = racers; nowS = view.timeS || 0;
    if (view.motion && view.motion !== motionLevel) { motionLevel = view.motion; for (const x of [finalLap, particles, lines]) x.setMotion(motionLevel); }
    if (labelsOf !== racers || labels.length !== racers.length) {
      labelsOf = racers;
      labels = racerLabels(racers.map((r, i) => (r && r.meta) || { i, name: '', isBot: i > 0 }));
    }
    const dt = lastT === null ? 0 : clamp(view.timeS - lastT, 0, 0.1);
    lastT = view.timeS;
    if (isMainframe && submerged && !paused) {
      const within = immersion(k[S.s], view.camera?.position.y ?? k[S.posY] + 3);
      const target = 0.013 * within;
      scene.fog.density += (target - scene.fog.density) * Math.min(1, dt / 0.5);
    }
    fx.submerged = isMainframe && scene.fog ? scene.fog.density / 0.013 : 0;
    setLensCamera(view.camera);   // the lens rule's view height (render/lens.js) follows the rendering camera
    const viewGentle = gentle || !!view.gentle;
    const reducedMotion = !!view.reducedMotion;
    railOpts.paused = paused; railOpts.gentle = viewGentle; railOpts.reducedMotion = reducedMotion;
    railBarrier.update(dt, railOpts);
    const scroll = gentle ? feel.get('gentle.scrollMul') : 1, contrast = gentle ? feel.get('gentle.contrastMul') : 1;
    // the road and rail patterns stream toward the player at a speed from the kart (spectrum.js flowMps)
    const topMps = feel.get('speed.topMps');
    driveOpts.speedMps = Math.max(0, k[S.speedPct] || 0) * topMps; driveOpts.gentle = gentle; driveOpts.paused = paused;
    pal.drive(driveOpts);

    // karts: pose every racer, hide the unused slots; distance to the player picks rival LOD and tags
    const wobbleRad = (fx.wobble || 0) * (feel.get('kart.wobble.maxDeg') || 0) * Math.PI / 180;
    const stillFlag = motionLevel === 'off' || reducedMotion;
    kartPoseOpts.paused = paused; kartPoseOpts.gentle = gentle; kartPoseOpts.topMps = topMps; kartPoseOpts.still = stillFlag;
    waterfallKartOpts.gentle = gentle; waterfallKartOpts.paused = paused;
    for (let i = 0; i < karts.list.length; i++) {
      const r = racers[i], kk = karts.list[i];
      if (r && r.st && r.meta && r.meta.left) { karts.leave(kk, paused ? 0 : dt); continue; }   // online: a seat that left is removed, its tag fades out
      if (!r || !r.st) { karts.hide(kk); continue; }
      const d0 = i ? Math.hypot(r.st[S.posX] - k[S.posX], r.st[S.posY] - k[S.posY], r.st[S.posZ] - k[S.posZ]) : 0;
      // the HIT CAM's victim (view.focusRacer, render/hitCam.js) counts as near: full pose, face, stun stars
      const d = i && view.focusRacer === i ? Math.min(d0, Q.kartLodM) : d0;
      kartPoseOpts.glide = !!r.glide;
      kartPoseOpts.underwater = r.st[S.respawnPhase] ? 0 : immersion(r.st[S.s], r.st[S.posY] + 0.65);
      kartPoseOpts.squash = i ? null : fx.squash || 0;
      kartPoseOpts.name = r.meta ? labels[i] || r.meta.name : '';
      kartPoseOpts.tagKind = tagKind(r.meta, i);
      kartPoseOpts.face = glance.face(i, nowS);
      kartPoseOpts.rollAdd = i || gentle ? 0 : wobbleRad;
      karts.pose(kk, r.st, r.fxv, dt, d, kartPoseOpts);
      kk.root.updateMatrixWorld();
      const near = i === 0 || d <= Q.kartLodM;
      if (near) {
        kartParticleOpts.mul = i ? LOOK.botSparkMul : 1;
        kartParticleOpts.slip = (r.fxv && r.fxv.slip) || 0;
        particles.kart(kk.root, r.st, kk.mem, dt, kartParticleOpts);
      }
      wakes.kart(i, kk.root, r.st, dt, near);
      if (waterfall) { waterfallKartOpts.visible = near; waterfall.kart(i, r.st, dt, waterfallKartOpts); }
      skids.kart(i, kk.root, r.st, near);
    }
    underwaterOpts.karts = karts.list; underwaterOpts.playerS = k[S.s];
    underwaterOpts.playerPos = kart.position; underwaterOpts.paused = paused; underwaterOpts.gentle = gentle;
    underwaterFx.update(dt, underwaterOpts);
    skids.update(dt, paused);
    const wake = finalLap.step(dt, paused);
    particles.setWake(finalLapMods(wake, feel).particleMul); lines.setWake(wake);
    for (const e of pending) juice(e, gentle);
    pending.length = 0;
    if (stones) stones.update(dt, pauseGentleOpts);

    let pm = fx.paletteMix;
    if (!pm) { defaultPm.from = view.sectionIdx; defaultPm.to = view.sectionIdx; pm = defaultPm; }
    // the from side is a weighted blend when a gate came mid-fade (fx/reactions.js shownWeights)
    let fwLen = 0;
    if (pm.base) {
      for (const key in pm.base) {
        const sObj = sec(+key), w = pm.base[key];
        let fp = fromWPool[fwLen]; if (!fp) { fp = [sObj, w]; fromWPool[fwLen] = fp; } else { fp[0] = sObj; fp[1] = w; }
        let pp = palWPool[fwLen]; if (!pp) { pp = [sObj.palette, w]; palWPool[fwLen] = pp; } else { pp[0] = sObj.palette; pp[1] = w; }
        fromW[fwLen] = fp; palW[fwLen] = pp; fwLen++;
      }
    } else {
      const sObj = sec(pm.from);
      let fp = fromWPool[0]; if (!fp) { fp = [sObj, 1]; fromWPool[0] = fp; } else { fp[0] = sObj; fp[1] = 1; }
      let pp = palWPool[0]; if (!pp) { pp = [sObj.palette, 1]; palWPool[0] = pp; } else { pp[0] = sObj.palette; pp[1] = 1; }
      fromW[0] = fp; palW[0] = pp; fwLen = 1;
    }
    fromW.length = fwLen; palW.length = fwLen;
    const b = sec(pm.to), t = clamp(pm.t, 0, 1);
    pal.set(palW, b.palette, t);
    gw[0] = 0; gw[1] = 0; gw[2] = 0;
    let bandAcc = 0, twistAcc = 0, turnAcc = 0;
    for (let i = 0; i < fwLen; i++) {
      const x = fromW[i][0], w = fromW[i][1];
      gw[gi(x.palette)] += w * (1 - t);
      bandAcc += x.bandSpeed * w;
      const sx = SKIES[x.sky] || SKIES[FALLBACK_SKY];
      twistAcc += sx.twist * w;
      turnAcc += sx.turnRadps * w;
    }
    gw[gi(b.palette)] += t;
    sky.uniforms.galaxy.value.set(gw[0], gw[1], gw[2]);
    motes.update(dt, kart.position, moteDensity(gw[deepIdx], LOOK, gentle), scroll);
    const band = lerp(bandAcc, b.bandSpeed, t) * (fx.bandSpeedMul || 1) * scroll;
    road.uniforms.phase.value = (road.uniforms.phase.value + dt * LOOK.bandScrollMps * band) % LOOK.bandLenM;
    road.uniforms.contrast.value = contrast;
    road.uniforms.sheen.value = gentle ? LOOK.sheenGentle : 1;
    const songAny = view.beatSong || view.song;
    reactiveOpts.paused = paused; reactiveOpts.gentle = viewGentle; reactiveOpts.song = songAny;
    reactiveOpts.motion = view.motion; reactiveOpts.finalLap = wake;
    updateAudioReactiveUniforms(road.uniforms.reactive, view.audioReactive, dt, reactiveOpts);
    // Water and road share one measured music envelope and freeze together on pause.
    if (road.uniforms.water && !paused) road.uniforms.water.t.value += dt * scroll;
    if (waterfall) {
      waterfallOpts.playerPos = kart.position; waterfallOpts.gentle = gentle; waterfallOpts.paused = paused; waterfallOpts.scroll = scroll;
      waterfall.update(dt, waterfallOpts);
    }
    waterVolOpts.gentle = gentle; waterVolOpts.paused = paused; waterVolOpts.scroll = scroll;
    waterVolOpts.playerPos = kart.position; waterVolOpts.playerS = k[S.s];
    waterVolume.update(dt, waterVolOpts);
    if (keepBackdrop) {
      keepBackdropOpts.gentle = gentle; keepBackdropOpts.paused = paused; keepBackdropOpts.scroll = scroll;
      keepBackdrop.update(dt, keepBackdropOpts);
    }
    // the song clock (music.songS) drives the music road; with a song the breath below rides its real beats
    musicRoadOpts.kartS = k[S.s] || 0; musicRoadOpts.gentle = gentle;
    const mf = musicRoad ? musicRoad.update(view.song || null, view.songS, musicRoadOpts) : null;
    // beat breath: a soft swell with no step at the beat (rises over breathRise of the beat, falls to
    // the next); under 10% luminance, so it is not a photosafe transition (owner call, see CONTRACT)
    const ph = mf && mf.on ? mf.beatPhase : view.beat.phase, r = LOOK.beatBreathRise;
    const breath = gentle ? 0 : LOOK.beatBreath * (ph < r ? smoothstep(0, 1, ph / r) : ((1 - ph) / (1 - r)) ** 2);
    road.uniforms.bright.value = (fx.bandBright || 0) + breath;

    const sb = SKIES[b.sky] || SKIES[FALLBACK_SKY];
    sky.uniforms.twist.value = lerp(twistAcc, sb.twist, t);
    sky.uniforms.turn.value = (sky.uniforms.turn.value + dt * lerp(turnAcc, sb.turnRadps, t) * scroll) % (Math.PI * 2);
    sky.uniforms.contrast.value = LOOK.skyContrast * contrast;
    sky.uniforms.rescue.value = fx.rescueGlow || 0;
    skyMesh.position.copy(kart.position);
    aimEye(k, dt);

    padPhase = (padPhase + dt * LOOK.padScrollMps * scroll / LOOK.padStripeM) % 1;
    // pad ring: scale from padRing, brightness from the padGlow envelope (photosafe + Gentle rise)
    const pr = fx.padRing || 0, glow = fx.padGlow || 0;
    pad.uniforms.phase.value = lip.uniforms.phase.value = padPhase;
    if (!paused && pad.uniforms.spiralTurn) pad.uniforms.spiralTurn.value =
      (pad.uniforms.spiralTurn.value + dt * .45 * scroll * padBeat.update(dt, view, gentle)) % (Math.PI * 2);
    pad.uniforms.pulse.value = glow;
    if (rampView) rampView.update(padPhase, glow);
    ringMesh.visible = pr > 0 && glow > 0;
    ringMesh.scale.setScalar(1 + pr * LOOK.ringMaxM);
    ring.uniforms.opacity.value = glow;

    tendrilMesh.visible = (fx.tendril || 0) > 0;
    tendrilMesh.position.copy(kart.position);
    tendrilMesh.scale.set(1, LOOK.tendrilM, 1);
    tendril.uniforms.opacity.value = (fx.tendril || 0) * LOOK.tendrilGain;

    const turn = LOOK.artRingTurnRadps * scroll;
    if (countdown) countdown.update(dt, turn, gentle);
    if (finish) finish.update(dt, turn * 0.5, gentle);
    if (scatter) scatter.update(dt, scroll);
    if (pinkAtmosphere) {
      pinkAtmOpts.gentle = viewGentle; pinkAtmOpts.paused = paused; pinkAtmOpts.reducedMotion = reducedMotion;
      pinkAtmosphere.update(dt, pinkAtmOpts);
    }
    atmosphereView.paused = paused;
    atmosphereView.gentle = viewGentle;
    atmosphereView.reducedMotion = reducedMotion;
    atmosphereView.playerPos = kart.position;
    atmosphereView.songS = view.songS;
    atmosphereView.audioReactive = view.audioReactive;
    courseAtmosphere?.update(dt, atmosphereView);
    atmosphereView.reducedMotion = atmosphereView.reducedMotion || view.motion === 'off';
    afterimageBackdrop.update(dt, atmosphereView);
    if (colossi) colossi.update(dt, scroll);
    if (mainframe) mainframe.update(dt, view, gentle);
    goonworks?.update(dt, view, gentle);
    if (boudoirDressing) {
      boudoirView.dt = dt; boudoirView.gentle = gentle; boudoirView.paused = paused;
      boudoirView.beatSong = view.beatSong; boudoirView.song = view.song; boudoirView.songS = view.songS;
      boudoirView.audioReactive = view.audioReactive;
      boudoirDressing.update(boudoirView);
    }
    if (boudoirHazardView) {
      boudoirHazardOpts.gentle = gentle; boudoirHazardOpts.paused = paused;
      boudoirHazardOpts.active = view.mode === 'race'; boudoirHazardOpts.dt = dt;
      boudoirHazardView.update(raceTimeS, boudoirHazardOpts);
    }
    mirrorRoom?.update(dt, view, gentle);
    if (perfumeView) {
      perfumeOpts.ready = view.perfumeReady; perfumeOpts.gentle = gentle; perfumeOpts.paused = paused;
      perfumeOpts.active = view.mode === 'race'; perfumeOpts.dt = dt;
      perfumeView.update(raceTimeS, perfumeOpts);
    }
    rails.uniforms.flow.value = road.uniforms.phase.value;
    if (shadows && view.camera) { view.camera.layers.enable(CATCH_LAYER); view.camera.getWorldDirection(FWD); shadows.update(view.camera.position, FWD); }

    if (view.camera) {
      kartPos.length = 0;
      for (const o of kartObjs) if (o.visible) kartPos.push(o.position);
      if (spirals) {
        spiralOpts.camera = view.camera; spiralOpts.gentle = gentle; spiralOpts.paused = paused;
        spiralOpts.song = songAny; spiralOpts.songS = view.songS; spiralOpts.audioReactive = view.audioReactive;
        spirals.update(dt, spiralOpts);
      }
      if (media) {
        mediaOpts.camera = view.camera; mediaOpts.gentle = gentle; mediaOpts.scrollMul = scroll;
        mediaOpts.contrastMul = contrast; mediaOpts.paused = paused;
        mediaOpts.song = songAny; mediaOpts.songS = view.songS; mediaOpts.audioReactive = view.audioReactive;
        media.update(dt, mediaOpts);
      }
    }
    if (routes) { routeOpts.gentle = gentle; routeOpts.paused = paused; routeOpts.scroll = scroll; routes.update(dt, routeOpts); }
    if (edges) edges.update(dt, pauseGentleOpts);
    particles.update(dt);
    wakes.update(dt);
    lines.update(dt, k, fx, kart, speedFieldVisibility(k[S.s], goonworks?.plan.layout.tube));
    if (view.mode === 'menu') lines.object.visible = false;
    if (itemVis && view.items) itemVis.update(view.items, dt, racers, view.camera, view);   // visuals read racer .st (CONTRACT-B1 view.karts)
    const effGentle = viewGentle || reducedMotion, effMotion = view.motion || motionLevel;
    boostOpts.paused = paused; boostOpts.gentle = effGentle; boostOpts.motion = effMotion;
    boostArches.update(view.items?.arches, boostOpts);
    if (wordVis) {
      wordOpts.paused = paused; wordOpts.motion = effMotion; wordOpts.gentle = effGentle;
      wordVis.update(view.words || EMPTY_ARR, view.song || null, dt, wordOpts);
    }
    if (wordFx) wordFx.update(dt, view.camera);
    if (roadWords) {
      roadWordOpts.gentle = effGentle; roadWordOpts.paused = paused;
      roadWordOpts.reactive = road.uniforms.reactive; roadWordOpts.motion = effMotion;
      roadWords.update(view.song || null, view.songS, k, mf, roadWordOpts);
    }
    if (wordRush) wordRush.update(dt, paused);
    phraseOpts.paused = paused; phraseOpts.mode = view.mode; phraseOpts.song = view.song;
    phraseOpts.songS = view.songS; phraseOpts.motion = effMotion; phraseOpts.gentle = effGentle;
    phraseGates.update(k, dt, phraseOpts);
    airOpts.paused = paused; airOpts.mode = view.mode; airOpts.gentle = gentle;
    airOpts.kart = kart.position; airOpts.motion = motionLevel;
    airWords.update(view.airWords, dt, airOpts);
    const cueGentle = view.cueGentle ?? gentle;
    veilPalette[0] = pal.primaryHex(); veilPalette[1] = pal.accentHex();
    veilOpts.paused = paused; veilOpts.gentle = cueGentle; veilOpts.bass = view.audioReactive?.bass || 0;
    veils.update(view.songCues, dt, veilOpts);
    if (marquees) {
      marqueeOpts.paused = paused; marqueeOpts.gentle = cueGentle;
      marqueeOpts.songS = view.songS; marqueeOpts.song = view.song;
      marquees.update(view.songCues, dt, marqueeOpts);
    }
    const cues = view.songCues || EMPTY_ARR;
    cueOpts.songS = view.songS; cueOpts.song = view.song; cueOpts.kart = k; cueOpts.camera = view.camera;
    cueOpts.dt = dt; cueOpts.paused = paused; cueOpts.gentle = cueGentle;
    cueOpts.speed = view.cueSpeed || 0; cueOpts.solo = view.cueSolo !== false;
    cueShiftOpts.paused = paused; cueShiftOpts.bpm = view.song?.bpm || 0;
    cueShiftOpts.gentle = cueGentle; cueShiftOpts.at = view.camera?.position;
    cueShift.update(cues, view.songS, cueShiftOpts);
    gantries?.update(cues, cueOpts);
    cueBar?.update(cues, view.songCueList || EMPTY_ARR, cueOpts);
    cueWindows?.update(cues, cueOpts);
    cueGiants.update(cues, cueOpts);
    cueProps?.update(cues, cueOpts);
    if (view.cueFired && view.cueFired.length) {
      for (const row of view.cueFired) {
        // Crossing a veil throws confetti off it; the install bar shatters into shards in the sky.
        if (row.kind === 'VEIL' && row.frame) cueParticles.burst('confetti', [row.frame.p[0] + row.frame.n[0] * 3, row.frame.p[1] + row.frame.n[1] * 3, row.frame.p[2] + row.frame.n[2] * 3],
          { count: 70, dir: row.frame.t, speed: 18, spread: .9, up: 5, size: 1.1, life: 2.4, gentle: cueOpts.gentle });
        if (row.kind === 'BURST' && row.params?.variant === 'shards' && cueBar)
          cueParticles.burst('shards', [cueBar.anchor.x, cueBar.anchor.y, cueBar.anchor.z], { count: 160, dir: [0, .2, 0], speed: 34, spread: 1, up: 8,
            size: 4.5, life: 3.5, gravity: 10, gentle: cueOpts.gentle });
      }
    }
    cueParticleOpts.paused = paused;
    cueParticles.update(dt, cueParticleOpts);
  }

  let disposed = false;
  function dispose() {
    if (disposed) return; disposed = true;
    detachKarts?.();
    railBarrier.dispose();
    rampView?.dispose();
    if (kartPool) { ringMesh.removeFromParent(); for (const k of karts.list) if(k.root.parent===scene)scene.remove(k.root); if (karts.propellers?.group.parent === scene) scene.remove(karts.propellers.group); }
    // r186 Sprite quads are a global singleton shared with retained racer tags and stars.
    // Disposing a departing particle Sprite's geometry destroys their still-bound GPU buffers.
    for (const o of owned) o.traverse((m) => { if (m.geometry && !m.isSprite) m.geometry.dispose(); if (m.material) m.material.dispose(); });
    particles.dispose(); skids.dispose(); lines.dispose(); wakes.dispose(); motes.dispose(); if (!kartPool) karts.dispose();
    if (itemVis) itemVis.dispose();
    boostArches.dispose();
    if (shadows) shadows.dispose();
    if (colossi && colossi.dispose) colossi.dispose();
    pinkAtmosphere?.dispose();
    courseAtmosphere?.dispose();
    afterimageBackdrop.dispose();
    if (spirals) spirals.dispose();
    if (media) media.dispose();
    if (routes) routes.dispose();
    if (edges) edges.dispose();
    if (musicRoad) musicRoad.dispose();
    if (wordVis) wordVis.dispose();
    if (wordFx) wordFx.dispose();
    if (roadWords) roadWords.dispose();
    if (wordRush) wordRush.dispose();
    phraseGates.dispose();
    airWords.dispose();
    veils.dispose();
    marquees?.dispose(); cueMediaSource = () => null;
    for (const x of [cueShift, cueParticles, gantries, cueBar, cueWindows, cueGiants, cueProps]) x?.dispose();
    if (waterfall) waterfall.dispose();
    waterVolume.dispose();
    disposeAudioReactiveUniforms(road.uniforms.reactive);
    underwaterFx.dispose();
    if (showcaseDressing) showcaseDressing.dispose();
    boudoirDressing?.dispose(); boudoirForks?.dispose(); perfumeView?.dispose(); boudoirHazardView?.dispose(); mirrorRoom?.dispose();
    if (keepDressing) keepDressing.dispose();
    if (keepGates) keepGates.dispose();
    if (keepChains) keepChains.dispose();
    movingHazards.dispose();
    if (keepBackdrop) keepBackdrop.dispose();
    if (keepDrawbridge) keepDrawbridge.dispose();
    goonworks?.dispose();
    goonworksHazards?.dispose();
    road.goonworksFinish?.dispose();
    if (court) court.dispose();
    if (mainframe) mainframe.dispose();
    if (stones) stones.dispose();
    if (terrace) terrace.dispose();
    if (terraceScreen) terraceScreen.dispose();
    for (const off of offs) off();
  }
  return { afterimageBackdrop, courseAtmosphere, pinkAtmosphere, veils, marquees, cueShift, cueParticles, gantries, cueBar, cueWindows, cueGiants, cueProps, setItemMediaSource: source => { cueMediaSource = source; itemVis?.setMediaSource(source); }, primaryColour: () => pal.primaryHex(), musicColours: () => [pal.primaryHex(), pal.accentHex()], scene, kart, karts: kartObjs, update, dispose, shadows, colossi, spirals, media, worldScreens, musicRoad, reactive: road.uniforms.reactive, roadWords, wordRush, phraseGates, airWords, terrace, court, stones, mainframe, boudoirDressing, boudoirForks, perfumeView, boudoirHazardView, mirrorRoom, waterVolume, underwaterFx, waterfall, keepDressing, keepGates, keepChains, keepBackdrop, keepDrawbridge, goonworks, goonworksHazards,
    // multiplayer looks (ART5 render/wardrobe.js): re-dress seat i with { outfit, vehicle } ids, undefined = the seat's own pick
    setLook: (i, ids) => karts.setLook(i, ids), looks: () => karts.looks(),
    // a restart also wipes the last race's skid marks and word bubbles
    resetReactions: () => { boostArches.reset(); afterimageBackdrop.reset(); railBarrier.reset(); courseAtmosphere?.reset(); pinkAtmosphere?.reset(); itemVis?.clear(); marquees?.clear(); veils.clear(); for (const x of [cueShift, cueParticles, gantries, cueBar, cueWindows, cueGiants, cueProps]) x?.clear(); phraseGates.clear(); airWords.clear(); if (scene.fog) scene.fog.density = 0; underwaterFx.reset(); waterVolume.reset(); waterfall?.reset(); stones?.reset(); boudoirHazardView?.reset(); goonworks?.reset(); goonworksHazards?.reset(); karts.resetReactions(); skids.clear(); finalLap.reset(); glance.reset(); trapTicks.reset(); if (wordVis) wordVis.clear(); if (wordFx) wordFx.clear(); if (roadWords) roadWords.clear(); if (wordRush) wordRush.clear(); } };
}
