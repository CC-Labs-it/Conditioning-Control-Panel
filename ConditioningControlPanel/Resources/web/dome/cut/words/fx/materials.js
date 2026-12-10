/* ============================================================================
 * dome/cut/words/fx/materials.js - what a word is made of (lane WORDFX, round
 * 2, wave 2). Pure: no three.js, no DOM, node tested.
 *
 * Afterimage's rule, "give meaning a physical consequence": a word's material
 * and the way it breaks say what the word means. Its six optical surfaces
 * (chrome, glass, gel, neon, hologram, ember, site/engine/word-surfaces.mjs)
 * and the owner's pink plastic for Good Girl (PLAYBOOK-REVIEW, "heavy pink
 * plastic lettering, pearly reflections, small bubbles") are written fresh
 * here as seven materials for a 3D word, each with its own break:
 *
 *   gel       soft rounded ink in the preset's hot colour      breaks in drips
 *   glass     clear, a bright rim, a dark tinted core           shards
 *   chrome    cold mirror bands                                 rings off
 *   ember     dark crust with glowing seams                     sparks
 *   neon      a hollow tube of light                            flickers out
 *   hologram  a spectrum that turns with the view, scan lines   scatters in bands
 *   plastic   heavy pink, pearly gloss                          pops into bubbles
 *
 * materialFor(text, strong) picks by meaning from a small lexicon (whole
 * words, so the same word always wears the same material); a word the lexicon
 * does not know wears gel, and a trigger it does not know wears plastic.
 * ==========================================================================*/

export const MATERIALS = Object.freeze(['gel', 'glass', 'chrome', 'ember', 'neon', 'hologram', 'plastic']);
/** The shader's number for each material (0 is the plain look of the option `words` = plain). */
export const MAT_ID = Object.freeze({ plain: 0, gel: 1, glass: 2, chrome: 3, ember: 4, neon: 5, hologram: 6, plastic: 7 });
export const DEFAULT_MATERIAL = 'gel';
export const TRIGGER_MATERIAL = 'plastic';

/**
 * The option the owner cycles in the headset: how much of all this is drawn. The brief named it `words`, but the
 * Hypnodrome's presets already register an option `words` (where the words come from, dome/presets/index.js), and a
 * second registration of a name is ignored by the kit's switches, so this one is `wordfx`, shown as "3D words".
 */
export const WORDS_OPTION = Object.freeze({ name: 'wordfx', label: '3D words', choices: Object.freeze(['plain', 'rich', 'lush']), fallback: 'rich' });

/**
 * What each step of the option draws. slices: the copies that give a word its depth; spark: particle amount;
 * atmosphere: 'none' | 'strong' (triggers only) | 'all'; halo: a soft glow behind a trigger; traces: how many cut
 * words may linger at once, and for how long.
 */
export const LEVELS = Object.freeze({
  plain: Object.freeze({ slices: 8, materials: false, spark: 0.35, atmosphere: 'none', halo: false, traces: 1, traceS: 3.0 }),
  rich: Object.freeze({ slices: 12, materials: true, spark: 1, atmosphere: 'strong', halo: true, traces: 2, traceS: 4.5 }),
  lush: Object.freeze({ slices: 16, materials: true, spark: 1.5, atmosphere: 'all', halo: true, traces: 3, traceS: 6.0 }),
});
export function levelOf(name) { return LEVELS[name] || LEVELS[WORDS_OPTION.fallback]; }

/**
 * The lexicon. Each list holds whole lower-case words; a phrase wears the material of its first known word. Chosen
 * by meaning: glass for sinking, sleep and stillness (clear, cool, it falls apart quietly); ember for heat and
 * want; gel for what drips, flows and is tasted; neon for the electric, the spinning and the mind; chrome for
 * obedience, ownership and the fixed; hologram for looking, pictures and dreaming; plastic for the pet names.
 */
export const LEXICON = Object.freeze({
  glass: ['sleep', 'asleep', 'deep', 'deeper', 'sink', 'sinking', 'sinks', 'down', 'drop', 'drops', 'dropping', 'night', 'quiet',
    'empty', 'blank', 'freeze', 'frozen', 'still', 'calm', 'relax', 'relaxed', 'trance', 'clear', 'soft', 'softly', 'heavy', 'fall',
    'falling', 'breathe', 'breath', 'hush', 'mindless', 'peace', 'float', 'floating', 'nothing', 'leave', 'away', 'gone'],
  ember: ['hot', 'heat', 'burn', 'burning', 'fire', 'hard', 'dirty', 'slut', 'sluts', 'slutty', 'fucking', 'fuck', 'choke', 'drilled',
    'filled', 'need', 'needs', 'want', 'wants', 'desire', 'rough', 'close', 'throat', 'please', 'begging', 'beg', 'wild'],
  gel: ['drip', 'dripping', 'drain', 'leak', 'leaking', 'melt', 'melting', 'wet', 'taste', 'lips', 'tongue', 'mouth', 'lick', 'licks',
    'licking', 'flow', 'seep', 'open', 'wide', 'fill', 'sucking', 'suck', 'swallow', 'cock', 'pinkpilled', 'fingers'],
  neon: ['zap', 'electric', 'spin', 'spinning', 'round', 'turn', 'switch', 'brain', 'brains', 'think', 'thoughts', 'thought', 'mind',
    'focus', 'listen', 'now', 'time', 'wake', 'snap', 'buzz', 'trigger', 'click', 'on', 'off', 'brainwashed', 'brainless', 'impossible'],
  chrome: ['obey', 'obedient', 'submit', 'slave', 'puppet', 'ready', 'only', 'way', 'forever', 'always', 'control', 'rock', 'stupid',
    'hold', 'locked', 'lock', 'chain', 'chains', 'owned', 'yes', 'must', 'rules', 'serve', 'kneel', 'knees', 'never', 'completely', 'chair'],
  hologram: ['pictures', 'picture', 'watching', 'watch', 'stare', 'look', 'pretty', 'makeup', 'wonderful', 'feel', 'feeling', 'dream',
    'dreaming', 'hello', 'bubble', 'bimbo', 'pink', 'see', 'eyes', 'mirror', 'beautiful', 'love', 'loves'],
  plastic: ['good', 'girl', 'bambi', 'daddy', "daddy's", 'doll', 'princess', 'pet', 'toy'],
});

const INDEX = (() => {
  const m = new Map();
  for (const [mat, list] of Object.entries(LEXICON)) for (const w of list) if (!m.has(w)) m.set(w, mat);
  return m;
})();

/** Split a text into lower-case words, apostrophes kept inside a word. */
export function tokens(text) {
  return String(text == null ? '' : text).toLowerCase().replace(/[’]/g, "'").split(/[^a-z0-9']+/).map((s) => s.replace(/^'+|'+$/g, '')).filter(Boolean);
}

/**
 * The material a word wears: { kind, why } where why is 'lexicon:<token>', 'trigger' or 'default'. A phrase that
 * holds a pet name ("good girl") wears plastic whatever comes first, as Afterimage's Good Girl does.
 */
export function materialFor(text, strong = false) {
  const toks = tokens(text);
  if (toks.some((t) => INDEX.get(t) === 'plastic')) { const t = toks.find((x) => INDEX.get(x) === 'plastic'); return { kind: 'plastic', why: 'lexicon:' + t }; }
  for (const t of toks) { const k = INDEX.get(t); if (k) return { kind: k, why: 'lexicon:' + t }; }
  // a possessive or plural the list lacks ("thoughts'", "sinks") falls back to its stem
  for (const t of toks) {
    const stem = t.replace(/'s$/, '').replace(/(ing|ed|s)$/, '');
    const k = INDEX.get(stem);
    if (k) return { kind: k, why: 'lexicon:' + stem };
  }
  return strong ? { kind: TRIGGER_MATERIAL, why: 'trigger' } : { kind: DEFAULT_MATERIAL, why: 'default' };
}

const hex = (h) => { const n = parseInt(String(h || '').replace('#', ''), 16) || 0; return [((n >> 16) & 255) / 255, ((n >> 8) & 255) / 255, (n & 255) / 255]; };
const mixc = (a, b, k) => [a[0] + (b[0] - a[0]) * k, a[1] + (b[1] - a[1]) * k, a[2] + (b[2] - a[2]) * k];

/**
 * The look of each material: depth (as a part of the letter height), the tint it takes from the preset's palette,
 * its break, and the colours of its particles. pal is a palette with the dome's roles (accent, hot, pale, soft,
 * second); colours come back as [r, g, b] in 0..1.
 */
export function lookOf(kind, pal = null) {
  const P = {
    accent: hex(pal && pal.accent || '#ff69b4'), hot: hex(pal && pal.hot || '#ff1493'), pale: hex(pal && pal.pale || '#ffe4f1'),
    soft: hex(pal && pal.soft || '#e8c9ff'), second: hex(pal && pal.second || '#8a5cff'),
  };
  switch (kind) {
    case 'glass': return { kind, depth: 0.34, tint: mixc([0.72, 0.93, 1], P.pale, 0.25), spark: mixc([0.85, 0.97, 1], P.pale, 0.3), brk: 'shards', inside: [0.8, 0.97, 1] };
    case 'chrome': return { kind, depth: 0.42, tint: mixc([0.86, 0.9, 0.97], P.soft, 0.12), spark: [0.92, 0.96, 1], brk: 'ring', inside: [0.55, 0.6, 0.7] };
    case 'ember': return { kind, depth: 0.36, tint: [1, 0.42, 0.12], spark: [1, 0.6, 0.22], brk: 'sparks', inside: [1, 0.55, 0.15] };
    case 'neon': return { kind, depth: 0.22, tint: mixc(P.second, P.accent, 0.35), spark: mixc(P.second, [1, 1, 1], 0.35), brk: 'flicker', inside: mixc(P.second, [0.1, 0.05, 0.15], 0.6) };
    case 'hologram': return { kind, depth: 0.26, tint: mixc(P.soft, [0.6, 0.95, 1], 0.3), spark: mixc(P.soft, [0.7, 1, 0.95], 0.4), brk: 'scan', inside: [0.75, 0.9, 1] };
    case 'plastic': return { kind, depth: 0.44, tint: P.accent, spark: mixc(P.accent, [1, 1, 1], 0.45), brk: 'bubbles', inside: mixc(P.hot, [1, 1, 1], 0.2) };
    case 'plain': return { kind, depth: 0.3, tint: mixc([1, 0.97, 0.98], P.pale, 0.4), spark: mixc([1, 1, 1], P.pale, 0.5), brk: 'plain', inside: mixc(P.accent, [1, 1, 1], 0.5) };
    case 'gel': default: return { kind: 'gel', depth: 0.38, tint: P.hot, spark: mixc(P.hot, [1, 1, 1], 0.3), brk: 'drips', inside: mixc(P.hot, [1, 1, 1], 0.35) };
  }
}
