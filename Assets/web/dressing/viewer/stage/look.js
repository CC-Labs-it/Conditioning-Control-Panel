// Material upgrades: skin, hair, eyes, lashes, mouth and cloth. Works from the material names the manifest gives,
// with name patterns as a fallback, so a new glb from lane MODEL is picked up without code changes.
// Round 2 (beauty pass): soft skin (diffuse lit by a blurred normal, weak specular detail, even fair tone, lip gloss),
// soft hair (gentle roots and strand variation, a depth cue from the distance to the head centre, broad low highlight),
// eyes with a lid shadow, softer whites and a small catchlight, fuller lashes.
// Every number lives in TUNE and can be overridden for look-dev with ?tune=key:value,key:value.
import * as THREE from 'three';

export const TUNE = {
  // skin
  skinSat: 0.58,          // saturation of the skin maps (1 = as painted)
  skinBright: 1.06,      // overall skin brightness
  skinSpec: 0.32,        // specular intensity (default 1 would be 0.04 F0)
  skinRough: 1.18,       // multiplier on the roughness map
  skinSheen: 0.12,
  skinLift: 0.9,         // softens the darkest painted texels (brows) toward a lighter brown
  skinDetail: 0.22,      // normal map strength for the specular (fine pores)
  skinDiffNrm: 0.85,     // normal map strength for the diffuse, read from a blurred mip
  skinDiffBias: 3.5,     // mip bias of that blurred read
  sssWrap: 0.4,          // how far light wraps past the terminator (red channel; green and blue less)
  sssTint: 0.28,         // strength of the warm glow there
  lipSat: 1.05, lipRough: 0.3, lipSpec: 0.75,
  // hair
  hairRoot: 0.9, hairRootA: 0.12, hairRootB: 0.7, hairVar: 0.18,
  hairAO: 0.8, hairAOr0: 0.09, hairAOr1: 0.14, hairSphere: 0.5,   // darker where cards sit near the scalp (metres from head centre)
  hairRough: 0.5, hairSpec: 0.25, hairAniso: 0.5, hairSheen: 0.1, hairLift: 1.0,
  // eyes
  lidShadow: 0.55, scleraTone: 0.88, catchK: 6.0, catchF: 0.3, eyeAO: 0.3, eyeEnv: 0.45, eyeFilm: 0.35, eyeSpec: 0.35,
  lashBoost: 1.35, lashDark: 0.7,
};

export function applyTune(str) {
  if (!str) return;
  for (const pair of str.split(',')) {
    const [k, v] = pair.split(':');
    if (k in TUNE && Number.isFinite(parseFloat(v))) TUNE[k] = parseFloat(v);
  }
}

const STD_KEYS = ['name', 'color', 'map', 'normalMap', 'normalMapType', 'normalScale', 'roughness', 'roughnessMap',
  'metalness', 'metalnessMap', 'aoMap', 'aoMapIntensity', 'emissive', 'emissiveMap', 'emissiveIntensity', 'alphaMap',
  'transparent', 'opacity', 'alphaTest', 'side', 'vertexColors', 'bumpMap', 'bumpScale', 'lightMap',
  'lightMapIntensity', 'envMapIntensity', 'flatShading', 'alphaHash', 'depthWrite', 'depthTest', 'blending'];

function toPhysical(src) {
  if (src.isMeshPhysicalMaterial) return src.clone();
  const m = new THREE.MeshPhysicalMaterial();
  for (const k of STD_KEYS) {
    if (src[k] === undefined) continue;
    if (src[k] && typeof src[k].clone === 'function' && !src[k].isTexture) m[k] = src[k].clone();
    else m[k] = src[k];
  }
  m.userData = { ...src.userData };
  return m;
}

const LUMA = 'vec3( 0.2126, 0.7152, 0.0722 )';

// ---------- skin ----------
function skinPatch(mat, u, isFace) {
  mat.onBeforeCompile = (shader) => {
    Object.assign(shader.uniforms, u);
    let lights = THREE.ShaderChunk.lights_physical_pars_fragment;
    const line187 = 'reflectedLight.directDiffuse += irradiance * diffuseBRDF * ( 1.0 - F );';
    const line186 = 'reflectedLight.directDiffuse += irradiance * BRDF_Lambert( material.diffuseContribution ) * ( 1.0 - F );';
    const has187 = lights.includes(line187);
    const line = has187 ? line187 : line186;
    const brdf = has187 ? 'diffuseBRDF' : 'BRDF_Lambert( material.diffuseContribution )';
    if (!lights.includes(line)) { console.warn('[stage] skin patch point not found'); return; }
    // Diffuse uses the blurred normal; only a soft warm glow wraps past the terminator.
    lights = lights.replace(line, `
      float sNL = dot( skinDiffN, directLight.direction );
      float sPlain = saturate( sNL );
      vec3 sW = skinWrap;
      vec3 sWrapNL = saturate( ( vec3( sNL ) + sW ) / ( 1.0 + sW ) );
      vec3 sBleed = max( sWrapNL - vec3( sPlain ), 0.0 ) * skinTint * pow( 1.0 - sPlain, 1.5 );
      reflectedLight.directDiffuse += ( vec3( sPlain ) + sBleed ) * directLight.color * ${brdf} * ( 1.0 - F );`);
    const head = `uniform vec3 skinWrap;\nuniform vec3 skinTint;\nuniform float skinSat;\nuniform vec3 skinTone;
uniform float skinDiffNrm;\nuniform float skinDiffBias;\nuniform float skinRoughMul;
uniform float lipSat;\nuniform float skinLift;\nuniform float lipRough;\nuniform float lipOn;\nvec3 skinDiffN;\nfloat lipM = 0.0;\n${MAKEUP_HEAD}`;
    let maps = THREE.ShaderChunk.lights_fragment_maps.replace('getIBLIrradiance( geometryNormal )', 'getIBLIrradiance( skinDiffN )');
    shader.fragmentShader = shader.fragmentShader
      .replace('#include <lights_physical_pars_fragment>', head + lights)
      .replace('#include <map_fragment>', `#include <map_fragment>
        {
          vec3 sc = diffuseColor.rgb;
          #ifdef USE_MAP
            // Lips: an ellipse in the face UVs, gated by how red the texel is.
            vec2 lq = ( vMapUv - vec2( 0.5, 0.742 ) ) / vec2( 0.082, 0.042 );
            float lred = smoothstep( 0.015, 0.07, sc.r - sc.g * 1.08 );
            lipM = lipOn * ( 1.0 - smoothstep( 0.7, 1.05, length( lq ) ) ) * lred;
          #endif
          float sl = dot( sc, ${LUMA} );
          vec3 graded = mix( vec3( sl ), sc, skinSat ) * skinTone;
          graded = mix( graded, graded * 0.6 + vec3( 0.09, 0.066, 0.046 ), skinLift * ( 1.0 - smoothstep( 0.03, 0.22, sl ) ) );
          vec3 lips = mix( vec3( sl ), sc, lipSat ) * skinTone;
          diffuseColor.rgb = mix( graded, lips, lipM );
          ${MAKEUP_MAP.replace('MU_PALM', MU_PALM_EXPR)}
        }`)
      .replace('#include <roughnessmap_fragment>', `#include <roughnessmap_fragment>
        roughnessFactor = mix( min( roughnessFactor * skinRoughMul, 1.0 ), lipRough, lipM );
        roughnessFactor = mix( roughnessFactor, muLipRough, muLipM );
        roughnessFactor = mix( roughnessFactor, muNailRough, muNailM );`)
      .replace('#include <normal_fragment_maps>', `#include <normal_fragment_maps>
        #ifdef USE_NORMALMAP_TANGENTSPACE
          vec3 sbN = texture( normalMap, vNormalMapUv, skinDiffBias ).xyz * 2.0 - 1.0;
          sbN.xy *= skinDiffNrm;
          skinDiffN = normalize( tbn * sbN );
        #else
          skinDiffN = normal;
        #endif`)
      .replace('#include <lights_fragment_maps>', maps);
    // More specular on the lips: scale the specular colour after it is set up.
    shader.fragmentShader = shader.fragmentShader.replace('#include <lights_fragment_begin>',
      '#include <lights_fragment_begin>\n        material.specularColor *= mix( 1.0, 2.2, lipM ) * ( 1.0 + muLipSpec * muLipM + muNailSpec * muNailM );\n        material.specularColorBlended *= mix( 1.0, 2.2, lipM ) * ( 1.0 + muLipSpec * muLipM + muNailSpec * muNailM );');
  };
  mat.customProgramCacheKey = () => 'skin-v6' + (isFace ? 'f' : 'b');
}

// ---------- makeup and skin tone (lane MAKEUP) ----------
// Uniforms only: every switch is an "on" weight, so with all of them at 0 the colour, roughness and specular above are
// left exactly as they were. Masks come from the maps she already has, nothing new is loaded:
//   skin tone  every skin texel is re-expressed around the chosen albedo: its light/dark ratio to the average skin and
//              part of its own hue shift (flush, lips, creases) are kept, so it reads as skin and not as a tint; the
//              darkest painted texels (brows, lash line) keep their own colour, only darkened with the tone; palms and
//              soles take the tone like the rest of her (their UV boxes are kept for the debug view); the warm light
//              wrap is untouched and already scales with the albedo.
//   nails      body map texels that are light and nearly grey: the finger nail islands are painted that way and nothing
//              else on the body map is (checked on body_base_2k); the toe nails sit on their own small island painted
//              skin pink, so they are a UV box (found by casting rays at her toes).
//   lipstick   the existing lip mask (ellipse in the face UVs gated by redness).
//   blush      two soft ellipses on the cheeks of the face map; eyeshadow two on the upper lids, kept off the brows.
const MAKEUP_HEAD = `
uniform vec3 muTone;\nuniform float muToneOn;\nuniform vec3 muRef;\nuniform vec3 muPalm;
uniform vec3 muNail;\nuniform float muNailOn;\nuniform float muNailRough;\nuniform float muNailSpec;
uniform vec3 muLip;\nuniform float muLipOn;\nuniform float muLipRough;\nuniform float muLipSpec;
uniform vec3 muBlush;\nuniform float muBlushOn;\nuniform vec3 muShadow;\nuniform float muShadowOn;\nuniform float muDebug;
float muNailM = 0.0;\nfloat muLipM = 0.0;
float muEll( vec2 uv, vec2 c, vec2 r, float soft ) { return 1.0 - smoothstep( 1.0 - soft, 1.0, length( ( uv - c ) / r ) ); }
float muBox( vec2 uv, vec4 b, float e ) {
  return smoothstep( b.x - e, b.x + e, uv.x ) * ( 1.0 - smoothstep( b.z - e, b.z + e, uv.x ) )
       * smoothstep( b.y - e, b.y + e, uv.y ) * ( 1.0 - smoothstep( b.w - e, b.w + e, uv.y ) );
}
// a skin colour expressed around the albedo t: its brightness ratio to the reference and 'keep' of its own hue shift
vec3 muToneOf( vec3 c, vec3 t, float keep ) {
  float refL = max( dot( muRef, ${LUMA} ), 1e-3 );
  float L = dot( c, ${LUMA} ) / refL;
  vec3 dev = ( c / max( muRef, vec3( 1e-3 ) ) ) / max( L, 1e-3 );
  return t * L * mix( vec3( 1.0 ), dev, keep );
}
`;
const MAKEUP_MAP = `
{
  vec3 mc = diffuseColor.rgb;
  float msat = ( max( sc.r, max( sc.g, sc.b ) ) - min( sc.r, min( sc.g, sc.b ) ) ) / max( max( sc.r, max( sc.g, sc.b ) ), 1e-3 );
  float mPalm = 0.0, mCheek = 0.0, mLid = 0.0;
  #ifdef USE_MAP
    vec2 muv = fract( vMapUv );
    if ( lipOn > 0.5 ) {
      mCheek = max( muEll( muv, vec2( 0.288, 0.638 ), vec2( 0.092, 0.062 ), 1.0 ), muEll( muv, vec2( 0.712, 0.638 ), vec2( 0.092, 0.062 ), 1.0 ) );
      mLid = max( muEll( muv, vec2( 0.366, 0.533 ), vec2( 0.074, 0.03 ), 0.6 ), muEll( muv, vec2( 0.634, 0.533 ), vec2( 0.074, 0.03 ), 0.6 ) );
    } else {
      // finger nails: light, nearly grey islands; toe nails: their own small island, painted skin pink, so a UV box
      // (avwear-1215) the grey test also caught pale painted skin on the palm and at the base of each thumb, which
      // stayed a light patch on every darker tone: it counts only inside the two strips that hold the finger nails
      mPalm = MU_PALM;
      float nailStrip = max( muBox( muv, vec4( 0.418, 0.385, 0.613, 0.460 ), 0.004 ), muBox( muv, vec4( 0.465, 0.180, 0.668, 0.247 ), 0.004 ) );
      muNailM = max( ( 1.0 - smoothstep( 0.17, 0.24, msat ) ) * smoothstep( 0.15, 0.25, sl ) * nailStrip, muBox( muv, vec4( 0.638, 0.555, 0.712, 0.780 ), 0.003 ) );
    }
  #endif
  // skin tone
  float tS = dot( muTone, ${LUMA} ) / max( dot( muRef, ${LUMA} ), 1e-3 );
  float keep = mix( 0.45, 0.8, clamp( tS, 0.0, 1.0 ) );
  // palms and soles take the chosen tone like the rest of her (avwear-1215, owner: "the palm of the hands dont respect
  // the skin color"): her fair colour mixed in there read as a pale patch with the box's edge on tan to deep tones
  vec3 tAlb = muTone;
  // natural lips lean a little mauve and darker on darker tones instead of turning orange
  vec3 lAlb = tAlb * mix( vec3( 1.0 ), vec3( 0.86, 0.72, 0.8 ), clamp( 1.0 - tS, 0.0, 1.0 ) * lipM );
  vec3 toned = muToneOf( mc, lAlb, mix( keep, 1.0, lipM ) );
  float dark = 1.0 - smoothstep( 0.03, 0.22, sl );
  toned = mix( toned, mc * min( 1.0, 1.15 * tS ), dark * ( 1.0 - lipM ) );
  // bare nails stay paler than the skin, most of the tone reaches them
  toned = mix( toned, mc * mix( vec3( 1.0 ), tAlb / max( muRef, vec3( 1e-3 ) ), 0.7 ), muNailM );
  mc = mix( mc, toned, muToneOn );
  float mL = dot( mc, ${LUMA} );
  float skinL = max( dot( mix( muRef, muTone, muToneOn ), ${LUMA} ), 1e-3 );
  // blush: a hue added at the skin's own brightness, soft
  vec3 bh = muBlush / max( dot( muBlush, ${LUMA} ), 0.05 );
  mc = mix( mc, min( mc * bh, vec3( 1.0 ) ), muBlushOn * mCheek * mCheek * 0.42 * ( 1.0 - lipM ) * ( 1.0 - dark ) );
  // eyeshadow: pigment over the lid, shaded by the lid's own light and dark
  float lidM = muShadowOn * mLid * smoothstep( 0.03, 0.08, sl ) * 0.88;
  mc = mix( mc, muShadow * clamp( mL / skinL * 1.35, 0.45, 1.1 ), lidM );
  // lipstick: the lip texture's shading over the chosen colour
  muLipM = muLipOn * smoothstep( 0.05, 0.6, lipM );
  mc = mix( mc, muLip * clamp( dot( sc, ${LUMA} ) / 0.21, 0.5, 1.2 ) * 0.82, muLipM * 0.92 );
  // nail polish
  muNailM *= muNailOn;
  mc = mix( mc, muNail * clamp( sl / 0.5, 0.75, 1.12 ), muNailM );
  #ifdef USE_MAP
    if ( muDebug > 0.5 ) mc = muDebug > 1.5 ? vec3( muNailM + mPalm * 0.5, mCheek, mLid + muLipM ) : vec3( vMapUv, 0.0 );
  #endif
  diffuseColor.rgb = mc;
}`;
// Palms and soles on the body map (u, v from the top: x0, y0, x1, y1), filled in from a UV debug render.
// Found by casting rays at her skinned hands and feet in the page (palm side toward the thighs, soles from below) and
// trimmed on the map by the palm creases (the thumb and wrist stay out); the body UVs sit in the second tile (u 1..2), so
// the test uses fract(uv).
const PALM_BOXES = [
  [0.342, 0.358, 0.445, 0.445], [0.652, 0.142, 0.738, 0.232],   // palms
  [0.826, 0.352, 0.877, 0.455], [0.815, 0.800, 0.870, 0.897],   // soles
];
const MU_PALM_EXPR = PALM_BOXES.length ? PALM_BOXES.map((b) => `muBox( muv, vec4( ${b.map((x) => x.toFixed(3)).join(', ')} ), 0.01 )`).reduce((a, b) => `max( ${a}, ${b} )`) : '0.0';

// ---------- hair ----------
// fringeBelow > 0: this is the blended fringe pass, it draws only what the cut-out core pass left (alpha below it).
function hairPatch(mat, u, fringeBelow = 0) {
  mat.onBeforeCompile = (shader) => {
    Object.assign(shader.uniforms, u);
    shader.vertexShader = shader.vertexShader
      .replace('#include <common>', '#include <common>\nvarying vec3 vHairW;\nuniform float hairPull;\nuniform float hairPullY0;\nuniform float hairPullY1;')
      .replace('#include <project_vertex>', `#include <project_vertex>
  vHairW = ( modelMatrix * vec4( transformed, 1.0 ) ).xyz;
  // Depth pull (lane HAIRCLIP): where she wears a collar, ruffle or strap the hair passes through, its depth is taken
  // as if each point were hairPull metres nearer along its view ray; the picture position is unchanged, so a lock a
  // little behind the cloth is drawn over it whole, and one far behind stays covered. Full below hairPullY0, none
  // from hairPullY1 up (her bind height), so hair never draws over her face. 0 = as built, bit for bit.
  if ( hairPull > 0.0 ) {
    #ifdef USE_SKINNING
      float hBy = ( bindMatrix * vec4( position, 1.0 ) ).y;
    #else
      float hBy = position.y;
    #endif
    float hK = hairPull * ( 1.0 - smoothstep( hairPullY0, hairPullY1, hBy ) );
    if ( hK > 0.0 ) {
      vec4 hP = mvPosition;
      if ( isOrthographic ) hP.z += hK; else hP.xyz *= max( 0.05, 1.0 - hK / length( hP.xyz ) );
      vec4 hC = projectionMatrix * hP;
      gl_Position.z = hC.z / hC.w * gl_Position.w;
    }
  }`);
    let fs = shader.fragmentShader;
    if (fringeBelow > 0) fs = fs.replace('#include <alphatest_fragment>',
      `#include <alphatest_fragment>\n      if ( diffuseColor.a >= ${fringeBelow.toFixed(3)} ) discard;\n      diffuseColor.a = diffuseColor.a / ${fringeBelow.toFixed(3)} * 0.6;`);
    fs = fs
      .replace('#include <map_pars_fragment>', `#include <map_pars_fragment>
uniform float hairRoot;\nuniform float hairVar;\nuniform float hairDebug;\nuniform float hairRootA;\nuniform float hairRootB;
uniform vec3 hairHeadC;\nuniform float hairAO;\nuniform float hairAOr0;\nuniform float hairAOr1;\nvarying vec3 vHairW;\nfloat hAOk = 1.0;`)
      .replace('#include <map_fragment>', `#include <map_fragment>
      #ifdef USE_MAP
        float hStrand = sampledDiffuseColor.a;
        float hRoot = smoothstep( hairRootA, hairRootB, vMapUv.y );
        diffuseColor.rgb *= mix( hairRoot, 1.0, hRoot ) * mix( 1.0 - hairVar, 1.0 + 0.2 * hairVar, hStrand );
        hAOk = mix( hairAO, 1.0, smoothstep( hairAOr0, hairAOr1, length( vHairW - hairHeadC ) ) );
        if ( hairDebug > 1.5 ) diffuseColor.rgb = vec3( hAOk );
        else if ( hairDebug > 0.5 ) diffuseColor.rgb = vec3( vMapUv.y, hStrand, 0.0 );
      #endif`)
      .replace('#include <normal_fragment_maps>', `#include <normal_fragment_maps>
      {
        // Shade the cards like one soft volume: bend each card's normal toward the outward direction from the
        // head centre, so flipped or tilted cards stop reading as dark painted streaks.
        vec3 hOut = normalize( ( viewMatrix * vec4( normalize( vHairW - hairHeadC ), 0.0 ) ).xyz );
        normal = normalize( mix( normal, hOut, hairSphere ) );
      }`)
      .replace('#include <opaque_fragment>', 'outgoingLight *= hAOk;\n      #include <opaque_fragment>');
    fs = fs.replace('uniform float hairAOr1;', 'uniform float hairAOr1;\nuniform float hairSphere;');
    shader.fragmentShader = fs;
  };
  mat.customProgramCacheKey = () => 'hair-v5-' + fringeBelow;
}

// ---------- eyes ----------
// Iris tint inside the iris disc of the eye texture, softer whites, a shadow from the upper lid (from the world height
// above the eyeball centre), a little darkening toward the corners, and a small catchlight fixed in view space.
function eyePatch(mat, u) {
  mat.onBeforeCompile = (shader) => {
    Object.assign(shader.uniforms, u);
    shader.vertexShader = shader.vertexShader
      .replace('#include <common>', '#include <common>\nvarying vec3 vEyeW;')
      .replace('#include <project_vertex>', '#include <project_vertex>\n  vEyeW = ( modelMatrix * vec4( transformed, 1.0 ) ).xyz;');
    shader.fragmentShader = shader.fragmentShader
      .replace('#include <map_pars_fragment>', `#include <map_pars_fragment>
uniform vec3 irisTint;\nuniform float irisMix;\nuniform float scleraTone;\nuniform vec3 eyeC0;\nuniform vec3 eyeC1;\nuniform float eyeR;
uniform float lidShadow;\nuniform float eyeDebug;\nuniform float eyeAO;\nuniform float catchK;\nuniform float catchF;\nvarying vec3 vEyeW;`)
      .replace('#include <map_fragment>', `#include <map_fragment>
      #ifdef USE_MAP
        float irisD = length( vMapUv - vec2( 0.5 ) );
        float irisDisc = 1.0 - smoothstep( 0.118, 0.14, irisD );
        float irisM = irisDisc * smoothstep( 0.052, 0.07, irisD ) * irisMix;
        float irisL = dot( diffuseColor.rgb, ${LUMA} );
        diffuseColor.rgb = mix( diffuseColor.rgb, irisTint * irisL * 2.6, irisM );
        diffuseColor.rgb *= mix( vec3( scleraTone, scleraTone * 0.985, scleraTone * 0.975 ), vec3( 1.0 ), irisDisc );
      #endif`)
      .replace('#include <opaque_fragment>', `{
        vec3 ec = ( distance( vEyeW, eyeC0 ) < distance( vEyeW, eyeC1 ) ) ? eyeC0 : eyeC1;
        vec3 ed = ( vEyeW - ec ) / eyeR;
        float lid = smoothstep( -0.45, 0.3, ed.y );
        float corner = smoothstep( 0.45, 1.0, abs( ed.x ) );
        outgoingLight *= ( 1.0 - lidShadow * lid ) * ( 1.0 - eyeAO * corner );
        vec3 cV = normalize( vViewPosition );
        vec3 cR = reflect( - cV, normalize( normal ) );
        float cK = pow( max( dot( cR, normalize( vec3( 0.16, 0.2, 0.97 ) ) ), 0.0 ), 900.0 );
        float cF = pow( max( dot( cR, normalize( vec3( -0.05, -0.3, 0.95 ) ) ), 0.0 ), 200.0 );
        outgoingLight += vec3( 1.0, 0.98, 0.96 ) * ( cK * catchK + cF * catchF ) * ( 1.0 - lid * 0.8 );
        if ( eyeDebug > 0.5 ) outgoingLight = eyeDebug > 1.5 ? fract( ed * 2.0 ) : vec3( lid, corner, 0.0 );
      }
      #include <opaque_fragment>`);
  };
  mat.customProgramCacheKey = () => 'eye-v4';
}

// ---------- lashes ----------
function lashPatch(mat, u) {
  mat.onBeforeCompile = (shader) => {
    Object.assign(shader.uniforms, u);
    shader.fragmentShader = shader.fragmentShader
      .replace('#include <map_pars_fragment>', '#include <map_pars_fragment>\nuniform float lashBoost;')
      .replace('#include <alphatest_fragment>', 'diffuseColor.a = min( 1.0, diffuseColor.a * lashBoost );\n#include <alphatest_fragment>');
  };
  mat.customProgramCacheKey = () => 'lash-v1';
}

// Proportions from data, manifest.proportions, applied at load on every page that calls createLook (/viewer/, the tube
// bake, the dressing room), so nothing is refit and with no entry nothing changes.
//   "<bone>": f        a uniform scale on that bone (round 4: head 1.07, hand_l and hand_r 0.91). Everything bound to
//                      it follows: face, eyes, lashes and their morphs, hair and its strands, earrings, gloves.
//   "arm": k, "leg": k  the LENGTH of the upper arm and forearm (or thigh and calf) times k, thickness kept: each
//                      segment's child joints move along the bone, and every skin bound to the segment and its twist
//                      bones is squeezed along the bone axis toward its joint by the same k (the inverse bind matrix
//                      gets an axial scale, for her own meshes and for any bought piece bound later, so sleeves,
//                      gloves, jeans and boots follow). Shoulders, clavicles, hips and feet keep their size. With
//                      shorter legs the skeleton root comes down by what the feet rose at rest, so she still stands,
//                      and every clip's pelvis move away from rest is scaled by the same k as it is written (round
//                      4c), so a crouch bends the shorter legs as far as the long ones instead of sinking her.
// The scale and position tracks of the bones touched are taken out of her clips so nothing resets them, and update()
// puts them back if anything else writes them.
const LENGTH_GROUPS = { arm: ['upperarm_l', 'lowerarm_l', 'upperarm_r', 'lowerarm_r'], leg: ['thigh_l', 'calf_l', 'thigh_r', 'calf_r'] };
const propOk = (f) => Number.isFinite(f) && f > 0.5 && f < 1.5 && f !== 1;
function axialScale(a, k) {
  const d = k - 1;
  return new THREE.Matrix4().set(
    1 + d * a.x * a.x, d * a.x * a.y, d * a.x * a.z, 0,
    d * a.y * a.x, 1 + d * a.y * a.y, d * a.y * a.z, 0,
    d * a.z * a.x, d * a.z * a.y, 1 + d * a.z * a.z, 0,
    0, 0, 0, 1);
}
function createProportions(model, manifest) {
  const P = manifest && manifest.proportions;
  if (!P || typeof P !== 'object') return null;
  const bones = new Map();
  model.traverse((o) => { if (o.isBone && !bones.has(o.name)) bones.set(o.name, o); });
  const factors = {};
  const scales = [];
  for (const [name, v] of Object.entries(P)) {
    const b = bones.get(name), f = Number(v);
    if (LENGTH_GROUPS[name] || !b || !propOk(f)) continue;
    scales.push({ bone: b, f, written: null }); factors[name] = f;
  }
  const moves = [];            // { bone, target } local positions held every frame
  const squeeze = new Map();   // bone -> axial scale in that bone's own frame, for its inverse bind matrix
  for (const [group, list] of Object.entries(LENGTH_GROUPS)) {
    const k = Number(P[group]);
    if (!propOk(k)) continue;
    factors[group] = k;
    for (const name of list) {
      const b = bones.get(name);
      const kids = b ? b.children.filter((c) => c.isBone) : [];
      if (!kids.length) continue;
      const main = kids.reduce((a, c) => (c.position.lengthSq() > a.position.lengthSq() ? c : a));
      const axis = main.position.clone().normalize();
      squeeze.set(b, axialScale(axis, k));
      for (const c of kids) {
        moves.push({ bone: c, target: c.position.clone().multiplyScalar(k) });
        if (/twist/i.test(c.name)) squeeze.set(c, axialScale(axis.clone().applyQuaternion(c.quaternion.clone().invert()), k));
      }
    }
  }
  if (!scales.length && !moves.length) return null;
  const touched = new Set([...scales.map((s) => s.bone.name)]);
  const moved = new Set(moves.map((m) => m.bone.name));
  // the feet at rest, before the legs change, to bring the root down by what they rise
  const feet = ['foot_l', 'foot_r'].map((n) => bones.get(n)).filter(Boolean);
  model.updateMatrixWorld(true);
  const feetY0 = feet.map((f) => f.getWorldPosition(new THREE.Vector3()).y);
  for (const m of moves) m.bone.position.copy(m.target);
  const pelvis = bones.get('pelvis');
  // the node above the pelvis (the glTF 'root'): no clip, page or look moves it (looks and shoes lift `model` itself)
  const rootBone = pelvis && pelvis.parent && pelvis.parent !== model ? pelvis.parent : null;
  if (factors.leg && feet.length && rootBone) {
    model.updateMatrixWorld(true);
    let rise = 0;
    feet.forEach((f, i) => { rise += f.getWorldPosition(new THREE.Vector3()).y - feetY0[i]; });
    rise /= feet.length;
    const wp = rootBone.getWorldPosition(new THREE.Vector3());
    wp.y -= rise;
    const target = rootBone.parent ? rootBone.parent.worldToLocal(wp) : wp;
    moves.push({ bone: rootBone, target });
    moved.add(rootBone.name);
    factors.lowered = +rise.toFixed(4);
  }
  // round 4c: a clip's pelvis move was recorded for the long legs, so a crouch dropped her hips by the full amount and
  // the shorter legs went through the floor (13 mm at leg 0.89 in the deepest jump crouch). Every clip writes the pelvis
  // through its binding (fromArray), so the move away from rest is scaled by the leg factor right there, before LIFE,
  // the tube's leg pin or anything else touches the pose: planted feet stay planted, a hop is k as high. toArray hands
  // the clip's own value back, so the mixer's blending and original state stay in clip terms. Direct writes (.copy,
  // .set, the tube's body layer) are left alone.
  if (factors.leg && pelvis && !pelvis.position.__propK) {
    const k = factors.leg, r = pelvis.position.clone(), pos = pelvis.position;
    const from = THREE.Vector3.prototype.fromArray;
    pos.fromArray = function (a, o = 0) {
      from.call(this, a, o);
      this.x = r.x + k * (this.x - r.x); this.y = r.y + k * (this.y - r.y); this.z = r.z + k * (this.z - r.z);
      return this;
    };
    pos.toArray = function (a = [], o = 0) {
      a[o] = r.x + (this.x - r.x) / k; a[o + 1] = r.y + (this.y - r.y) / k; a[o + 2] = r.z + (this.z - r.z) / k;
      return a;
    };
    pos.__propK = k;
    factors.pelvis = k;
  }
  for (const clip of model.animations || []) {
    clip.tracks = clip.tracks.filter((t) => {
      const p = THREE.PropertyBinding.parseTrackName(t.name);
      return !((p.propertyName === 'scale' && touched.has(p.nodeName)) || (p.propertyName === 'position' && moved.has(p.nodeName)));
    });
  }
  const done = new WeakSet();  // inverse bind matrices already squeezed (skeletons can share them)
  function squeezeSkins() {
    if (!squeeze.size) return;
    model.traverse((o) => {
      if (!o.isSkinnedMesh || !o.skeleton) return;
      const sk = o.skeleton;
      for (let i = 0; i < sk.bones.length; i++) {
        const S = squeeze.get(sk.bones[i]), ib = sk.boneInverses[i];
        if (S && ib && !done.has(ib)) { ib.premultiply(S); done.add(ib); }
      }
    });
  }
  function apply() {
    for (const it of scales) {
      if (it.written && it.bone.scale.equals(it.written)) continue;
      it.bone.scale.multiplyScalar(it.f);
      it.written = it.bone.scale.clone();
    }
    for (const m of moves) if (!m.bone.position.equals(m.target)) m.bone.position.copy(m.target);
    squeezeSkins();
  }
  apply();
  model.updateMatrixWorld(true);
  return { apply, factors };
}

export function createLook(model, manifest, opts = {}) {
  applyTune(opts.tune);
  const proportions = createProportions(model, manifest);
  const T = TUNE;
  const v3 = (x, y, z) => new THREE.Vector3(x, y, z);
  const skinU = {
    skinWrap: { value: v3(T.sssWrap, T.sssWrap * 0.5, T.sssWrap * 0.35) },
    skinTint: { value: v3(T.sssTint, T.sssTint * 0.4, T.sssTint * 0.3) },
    skinSat: { value: T.skinSat }, skinDiffNrm: { value: T.skinDiffNrm }, skinDiffBias: { value: T.skinDiffBias },
    skinRoughMul: { value: T.skinRough }, skinLift: { value: T.skinLift }, lipSat: { value: T.lipSat }, lipRough: { value: T.lipRough },
  };
  // Makeup and skin tone (lane MAKEUP): one set shared by every skin material of this look, so a bought piece that
  // wears her body skin (SKIN_BODY in viewer/addons) follows too. Colours are linear; every *On is 0 or 1.
  const mu = {
    muTone: { value: v3(0.5, 0.4, 0.36) }, muToneOn: { value: 0 }, muRef: { value: v3(0.5, 0.4, 0.36) }, muPalm: { value: v3(0.5, 0.4, 0.36) },
    muNail: { value: v3(1, 1, 1) }, muNailOn: { value: 0 }, muNailRough: { value: 0.14 }, muNailSpec: { value: 1.6 },
    muLip: { value: v3(1, 1, 1) }, muLipOn: { value: 0 }, muLipRough: { value: 0.28 }, muLipSpec: { value: 0.15 },
    muBlush: { value: v3(1, 1, 1) }, muBlushOn: { value: 0 }, muShadow: { value: v3(1, 1, 1) }, muShadowOn: { value: 0 },
    muDebug: { value: 0 },
  };
  const hairU = {
    hairRoot: { value: T.hairRoot }, hairVar: { value: T.hairVar }, hairDebug: { value: 0 },
    hairRootA: { value: T.hairRootA }, hairRootB: { value: T.hairRootB },
    hairHeadC: { value: v3(0, 1.7, 0) }, hairAO: { value: T.hairAO }, hairAOr0: { value: T.hairAOr0 }, hairAOr1: { value: T.hairAOr1 }, hairSphere: { value: T.hairSphere },
    // depth pull over worn cloth (metres; set by addons.js from addons/hairpull.js), and its fade by bind height
    hairPull: { value: 0 }, hairPullY0: { value: 1.54 }, hairPullY1: { value: 1.6 },
  };
  const eyeU = {
    irisTint: { value: new THREE.Color(0.4, 0.6, 0.8) }, irisMix: { value: 0 }, scleraTone: { value: T.scleraTone },
    eyeC0: { value: v3(0.03, 1.69, 0.08) }, eyeC1: { value: v3(-0.03, 1.69, 0.08) }, eyeR: { value: 0.012 },
    lidShadow: { value: T.lidShadow }, eyeDebug: { value: 0 }, eyeAO: { value: T.eyeAO }, catchK: { value: T.catchK }, catchF: { value: T.catchF },
  };
  const lashU = { lashBoost: { value: T.lashBoost } };

  const names = manifest.materials || {};
  const hairMats = [];
  const hairBases = new Map();
  const eyeMats = [];
  const skinMats = [];
  const report = [];
  const seen = new Map(); // source material -> replacement, so shared materials stay shared
  const eyeMeshes = [];

  const is = (mat, key, re) => {
    const n = (mat.name || '');
    const want = names[key];
    if (want && (n === want || n.startsWith(want + '.') || n.startsWith(want + '_'))) return true;
    return re ? re.test(n) : false;
  };
  const kindOf = (mat, mesh) => {
    const n = mat.name || '';
    if (is(mat, 'hair', /hair/i)) return 'hair';
    if (is(mat, 'lashes', /lash/i)) return 'lashes';
    if (/brow(?!n)/i.test(n)) return 'brows';   // not a brown material (the antlers)
    if (/occlu|tear|shadow|meniscus|fluid/i.test(n)) return 'eyeFx';
    if (is(mat, 'eyes', /eye/i) || /cornea|iris/i.test(n)) return 'eyes';
    if (/teeth|tooth|tongue|mouth/i.test(n)) return 'mouth';
    if (is(mat, 'skinFace', /skin.*face|face.*skin/i) || is(mat, 'skinBody', /skin/i)) return 'skin';
    if (mesh && /hair/i.test(mesh.name)) return 'hair';
    return 'cloth';
  };

  const hairPasses = [];

  model.traverse((o) => {
    if (!o.isMesh) return;
    o.castShadow = true;
    o.receiveShadow = true;
    o.frustumCulled = false; // skinned bounds do not follow morphs or poses
    const mats = Array.isArray(o.material) ? o.material : [o.material];
    const out = mats.map((src) => {
      const kind = kindOf(src, o);
      const key = src.uuid;
      if (seen.has(key)) return seen.get(key).mat;
      const mat = upgrade(src, kind);
      seen.set(key, { mat, kind });
      report.push(`${src.name || '(unnamed)'} -> ${kind}${src.map ? ' map' : ''}${src.normalMap ? ' nrm' : ''}${src.transparent ? ' transparent' : ''}${src.alphaTest ? ' alphaTest=' + src.alphaTest : ''}`);
      return mat;
    });
    o.material = Array.isArray(o.material) ? out : out[0];
    const kinds = mats.map((m) => seen.get(m.uuid)?.kind);
    if (kinds.includes('hair') && !Array.isArray(o.material)) hairPasses.push(o);
    if (kinds.includes('eyes')) eyeMeshes.push(o);
    if (kinds.includes('lashes')) o.renderOrder = 3;
    if (kinds.includes('eyeFx')) o.renderOrder = 2;
    if (kinds.every((k) => k === 'eyeFx' || k === 'lashes' || k === 'brows' || k === 'hair' || k === 'eyes')) o.castShadow = false;
  });

  // Hair: alpha-to-coverage cut-out that writes depth, then a blended pass for the fringe the cut left.
  for (const mesh of hairPasses) {
    const core = mesh.material;
    const soft = core.clone();
    const cut = opts.hairCut ?? 0.3;
    core.alphaTest = cut;
    core.transparent = false;
    core.depthWrite = true;
    core.side = THREE.DoubleSide;
    core.alphaToCoverage = true;
    soft.alphaTest = 0.04;
    soft.transparent = true;
    soft.depthWrite = false;
    soft.side = THREE.DoubleSide;
    soft.alphaToCoverage = false;
    hairPatch(core, hairU);
    hairPatch(soft, hairU, cut);
    if (opts.quality === 'low' || opts.hairPasses === 1) continue;
    hairMats.push(soft);
    const second = mesh.clone(false);
    second.material = soft;
    second.name = mesh.name + '__soft';
    second.castShadow = false;
    second.renderOrder = 2;
    second.userData.stageHelper = true;
    mesh.parent.add(second);
    if (mesh.isSkinnedMesh) second.bind(mesh.skeleton, mesh.bindMatrix);
    let vis = mesh.visible;
    Object.defineProperty(mesh, 'visible', { get: () => vis, set: (v) => { vis = v; second.visible = v; }, configurable: true });
  }

  function upgrade(src, kind) {
    let m;
    switch (kind) {
      case 'skin': {
        m = toPhysical(src);
        const isFace = is(src, 'skinFace');
        m.side = THREE.FrontSide; // the glb marks the face double-sided; back faces inside the nostrils drew a dark ring
        m.roughness = src.roughnessMap ? 1.0 : 0.6;
        m.metalness = 0;
        m.metalnessMap = null;
        m.specularIntensity = T.skinSpec;
        m.sheen = T.skinSheen;
        m.sheenColor = new THREE.Color(1.0, 0.9, 0.9);
        m.sheenRoughness = 0.6;
        m.envMapIntensity = 0.8;
        if (m.normalScale) m.normalScale.set(T.skinDetail, T.skinDetail);
        if (opts.dev?.skinNormals === false) m.normalMap = null;
        const u = { ...skinU, ...mu, skinTone: { value: v3(T.skinBright, T.skinBright, T.skinBright) }, lipOn: { value: isFace ? 1 : 0 } };
        m.userData.skinU = u;
        m.userData.isFace = isFace;
        skinMats.push(m);
        if (opts.dev?.skinPlain !== true) skinPatch(m, u, isFace);
        break;
      }
      case 'hair': {
        m = toPhysical(src);
        m.metalness = 0;
        m.roughness = T.hairRough;
        m.roughnessMap = null;
        m.specularIntensity = T.hairSpec;
        m.anisotropy = T.hairAniso;
        m.anisotropyRotation = Math.PI / 2;
        m.sheen = T.hairSheen;
        m.sheenRoughness = 0.5;
        m.sheenColor = new THREE.Color(1.0, 0.92, 0.8);
        m.envMapIntensity = 0.55;
        m.side = THREE.DoubleSide;
        hairMats.push(m);
        if (m.map && !hairBases.has(m.map)) hairBases.set(m.map, meanColor(m.map));
        break;
      }
      case 'eyes': {
        m = toPhysical(src);
        m.metalness = 0;
        // A rough base with a sharp clear coat: a rough glossy base reflected the room as a milky haze over the pupil.
        m.roughness = 0.55;
        m.specularIntensity = T.eyeSpec;
        m.clearcoat = 0.8;
        m.clearcoatRoughness = 0.0;
        m.envMapIntensity = T.eyeEnv;
        m.side = THREE.FrontSide;
        eyePatch(m, eyeU);
        eyeMats.push(m);
        break;
      }
      case 'eyeFx': {
        m = src.clone();
        m.depthWrite = false;
        if (!m.transparent && !m.alphaTest) m.transparent = true;
        // The wet film over the eye reflected the whole room and greyed the whites; keep only a faint sheen.
        m.envMapIntensity = T.eyeFilm;
        break;
      }
      case 'lashes':
      case 'brows': {
        m = src.clone();
        m.side = THREE.DoubleSide;
        m.transparent = true;
        m.alphaTest = 0.02;
        m.alphaToCoverage = false;
        m.depthWrite = false;
        m.roughness = 0.7;
        m.metalness = 0;
        m.color.multiplyScalar(T.lashDark);
        lashPatch(m, lashU);
        break;
      }
      case 'mouth': {
        m = src.clone();
        m.envMapIntensity = 0.5;
        break;
      }
      default: {
        m = src.clone();
        if (m.metalness !== undefined && m.metalness > 0.9 && !m.metalnessMap) m.metalness = 0.85;
        m.envMapIntensity = 1.0;
      }
    }
    m.name = src.name;
    m.userData.stageKind = kind;
    return m;
  }

  // One skin tone: the body maps are scaled so their average colour matches the face map's.
  {
    const face = skinMats.find((m) => m.userData.isFace && m.map);
    const faceMean = face ? meanColor(face.map, true) : null;
    for (const m of skinMats) {
      const tone = m.userData.skinU.skinTone.value;
      tone.set(T.skinBright, T.skinBright, T.skinBright);
      if (!faceMean || m === face || !m.map) continue;
      const mean = meanColor(m.map, true);
      if (!mean) continue;
      const c = (a, b) => Math.min(1.35, Math.max(0.75, a / Math.max(0.01, b)));
      tone.set(T.skinBright * c(faceMean.r, mean.r), T.skinBright * c(faceMean.g, mean.g), T.skinBright * c(faceMean.b, mean.b));
    }
  }

  // The reference skin for the tone: the face map's average as the skin shader grades it (desaturated, brightened);
  // the body maps are already scaled to it above. muPalm is no longer read (avwear-1215: palms take the chosen tone).
  {
    const face = skinMats.find((m) => m.userData.isFace && m.map);
    const fm = face ? meanColor(face.map, true) : null;
    if (fm) {
      const l = 0.2126 * fm.r + 0.7152 * fm.g + 0.0722 * fm.b;
      const g = (c) => (l + (c - l) * T.skinSat) * T.skinBright;
      mu.muRef.value.set(g(fm.r), g(fm.g), g(fm.b));
    }
    mu.muPalm.value.copy(mu.muRef.value).multiply(v3(0.95, 0.86, 0.8));
  }
  const makeup = { skin: null, nails: null, lips: null, blush: null, shadow: null };
  const colorOrNull = (hex) => {
    if (hex == null || hex === '') return null;
    const c = new THREE.Color();
    try { c.set(hex); } catch { return null; }
    return c; // linear working colour
  };
  function setSlot(slot, hex, colU, onU) {
    const c = colorOrNull(hex);
    makeup[slot] = c ? '#' + c.getHexString() : null;
    if (c) colU.value.set(c.r, c.g, c.b);
    onU.value = c ? 1 : 0;
  }
  const setSkinTone = (hex) => setSlot('skin', hex, mu.muTone, mu.muToneOn);
  const setNails = (hex) => setSlot('nails', hex, mu.muNail, mu.muNailOn);
  const setLips = (hex) => setSlot('lips', hex, mu.muLip, mu.muLipOn);
  const setBlush = (hex) => setSlot('blush', hex, mu.muBlush, mu.muBlushOn);
  const setEyeshadow = (hex) => setSlot('shadow', hex, mu.muShadow, mu.muShadowOn);

  // Rig hooks: the hair depth cue follows the head; the lid shadow follows the two eyeball centres.
  let headBone = null; const headLocal = new THREE.Vector3();
  const eyeLocal = [new THREE.Vector3(), new THREE.Vector3()];
  function attachRig(bones, sk = {}) {
    headBone = bones[sk.head || 'head'] || null;
    if (!headBone) return;
    model.updateMatrixWorld(true);
    const s = (manifest.height || 1.82) / 1.82;
    const hp = headBone.getWorldPosition(new THREE.Vector3());
    headLocal.copy(headBone.worldToLocal(hp.clone().add(v3(0, 0.085 * s, 0.005 * s))));
    // Eyeball centres from the skinned eye vertices.
    const pts = [[], []];
    const p = new THREE.Vector3();
    for (const mesh of eyeMeshes) {
      const n = mesh.geometry.attributes.position.count;
      for (let i = 0; i < n; i++) {
        mesh.getVertexPosition(i, p);
        mesh.localToWorld(p);
        pts[p.x >= hp.x ? 0 : 1].push(p.clone());
      }
    }
    let r = 0;
    pts.forEach((arr, k) => {
      if (!arr.length) return;
      const c = arr.reduce((a, b) => a.add(b), new THREE.Vector3()).multiplyScalar(1 / arr.length);
      // The mesh is the visible front cap of the eyeball, so the centroid sits forward: use the bounding box centre
      // in x and y and push z back by the half height.
      const box = new THREE.Box3().setFromPoints(arr);
      const ctr = box.getCenter(new THREE.Vector3());
      const half = (box.max.y - box.min.y) / 2;
      r = Math.max(r, half);
      ctr.z = box.max.z - half;
      void c;
      eyeLocal[k].copy(headBone.worldToLocal(ctr));
    });
    if (r > 0.004) eyeU.eyeR.value = r;
    update();
  }
  const tmp = new THREE.Vector3();
  function update() {
    proportions?.apply();
    if (!headBone) return;
    hairU.hairHeadC.value.copy(headBone.localToWorld(tmp.copy(headLocal)));
    eyeU.eyeC0.value.copy(headBone.localToWorld(tmp.copy(eyeLocal[0])));
    eyeU.eyeC1.value.copy(headBone.localToWorld(tmp.copy(eyeLocal[1])));
  }

  let hairHex = null;
  function setHairColor(hex) {
    hairHex = hex;
    const target = new THREE.Color(hex); // linear working colour
    for (const m of hairMats) {
      if (m.map) {
        const base = hairBases.get(m.map) || null;
        const luma = base ? Math.max(0.03, 0.2126 * base.r + 0.7152 * base.g + 0.0722 * base.b) : 0.5;
        m.color.setRGB(target.r / luma, target.g / luma, target.b / luma).multiplyScalar(T.hairLift);
        if (base) {
          const avg = (base.r + base.g + base.b) / 3 || 1;
          m.color.r *= avg / Math.max(0.02, base.r);
          m.color.g *= avg / Math.max(0.02, base.g);
          m.color.b *= avg / Math.max(0.02, base.b);
        }
      } else {
        m.color.copy(target);
      }
      const l = 0.2126 * target.r + 0.7152 * target.g + 0.0722 * target.b;
      m.sheenColor.setRGB(1.0, 0.94, 0.85).multiplyScalar(0.3 + 0.7 * l);
    }
  }

  function setEyeColor(hex) { eyeU.irisTint.value.set(hex); eyeU.irisMix.value = 1; }
  function resetEyes() { eyeU.irisMix.value = 0; }

  return {
    report, setHairColor, hairColor: () => hairHex, setEyeColor, resetEyes, attachRig, update,
    // lane MAKEUP: hex '#rrggbb' or null (= as made); makeup() gives the current five as hex or null
    setSkinTone, setNails, setLips, setBlush, setEyeshadow, makeup: () => ({ ...makeup }), makeupUniforms: mu,
    proportions: proportions ? proportions.factors : null,
    skinUniforms: skinU, hairUniforms: hairU, eyeUniforms: eyeU, irisUniforms: eyeU, hairMats, eyeMats, skinMats,
  };
}

// Average colour of a texture (linear), read from a small copy of its image.
function meanColor(tex, opaqueOnly = false) {
  try {
    const img = tex.image;
    if (!img || !img.width) return null;
    const c = document.createElement('canvas');
    c.width = c.height = 32;
    const g = c.getContext('2d', { willReadFrequently: true });
    g.drawImage(img, 0, 0, 32, 32);
    const d = g.getImageData(0, 0, 32, 32).data;
    let r = 0, gg = 0, b = 0, w = 0;
    for (let i = 0; i < d.length; i += 4) {
      const a = opaqueOnly ? 1 : d[i + 3] / 255;
      if (a < 0.4) continue;
      r += srgbToLin(d[i] / 255) * a; gg += srgbToLin(d[i + 1] / 255) * a; b += srgbToLin(d[i + 2] / 255) * a; w += a;
    }
    if (!w) return null;
    return new THREE.Color(r / w, gg / w, b / w);
  } catch (e) {
    console.warn('[stage] texture average failed', e);
    return null;
  }
}
const srgbToLin = (c) => (c <= 0.04045 ? c / 12.92 : Math.pow((c + 0.055) / 1.055, 2.4));
