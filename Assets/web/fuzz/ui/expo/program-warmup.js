/* ui/expo/program-warmup.js - takes the shader link wait and the first texture upload out of the frame that first
 * draws a room or turns a corner of it into view (2026-12-01).
 *
 *   Three compiles a room's programs in compileAsync, but where the browser has no KHR_parallel_shader_compile
 *   (iPhone Safari, the beta's report) compileAsync answers at once and the real wait comes later: the first draw
 *   that uses a program asks for its link status and info logs, and that call blocks until the GPU process has
 *   finished the shader. A room that streams in while the visitor walks, or a corner of it that turns into view,
 *   then froze the Expo for a quarter to a full second (measured on the live beta, phone viewport).
 *
 *   primePrograms makes that first use itself, a few frames after the compile was sent, one program at a time and
 *   never past a small budget in one frame, so the wait (if any is left) is spread over frames nobody looks at.
 *   Where the extension exists, a program still compiling is left for a later frame instead of waited on.
 *   pinProgram keeps a used program for the rest of the visit: rooms on a phone come and go under the three-room
 *   ceiling, and Three destroys a program when the last room using it leaves, so walking back through a door
 *   compiled (and froze on) the same shaders again. The renderer's context is dropped when the visit ends.
 *   warmTextures does the same for the textures a room's mount adds (label canvases, displays, dome words): Three
 *   uploads those in the first frame that draws them, which on the beta cost up to 170 ms in a camera turn. */

/** The compiled programs of every mesh under root (hidden ones included). properties: renderer.properties. */
export function programsOf(root, properties) {
  const programs = new Set();
  root?.traverse?.(node => {
    if (!node.isMesh && !node.isPoints && !node.isLine && !node.isSprite) return;
    for (const material of [node.material].flat()) {
      if (!material) continue;
      const program = properties.get(material)?.currentProgram;
      if (program?.program && typeof program.getUniforms === 'function') programs.add(program);
    }
  });
  return programs;
}

/** Holds one extra use of a program so that Three does not destroy it when the rooms using it unload. */
export function programPin() {
  const pinned = new WeakSet();
  return program => { if (!program || pinned.has(program)) return; pinned.add(program); program.usedTimes = (program.usedTimes || 0) + 1; };
}

/** Whether a program has finished compiling, without waiting for it: answers null where the browser cannot tell. */
export function programReadiness(renderer) {
  const gl = renderer.getContext?.();
  let ext = null;
  try { ext = renderer.extensions?.has?.('KHR_parallel_shader_compile') ? renderer.extensions.get('KHR_parallel_shader_compile') : null; } catch { ext = null; }
  if (!gl || !ext) return null;
  return program => { try { return !!gl.getProgramParameter(program.program, ext.COMPLETION_STATUS_KHR); } catch { return true; } };
}

/** First use of each program, spread across frames. nextFrame: () => Promise for the next frame. ready: from
 *  programReadiness, or null. settleFrames: frames to leave the GPU before the first use. budgetMs: work per frame.
 *  backoffFrames: extra frames left after a use that blocked well past the budget.
 *  maxWaitFrames: how long a program that says it is still compiling is left alone before it is used anyway.
 *  keep: (program) => void, called once a program is in use (zones.js pins it for the rest of the visit).
 *  Throws an AbortError when signal aborts. Answers how many programs it used. */
export async function primePrograms(programs, { nextFrame, ready = null, keep = null, signal = null, settleFrames = 2, budgetMs = 4, backoffFrames = 2, maxWaitFrames = 60, now = () => performance.now() } = {}) {
  const queue = [...programs];
  if (!queue.length) return 0;
  const stop = () => { if (signal?.aborted) throw new DOMException('Visit ended', 'AbortError'); };
  for (let i = 0; i < settleFrames; i++) { stop(); await nextFrame(); }
  let used = 0, waited = 0, started = now();
  while (queue.length) {
    stop();
    const program = queue[0];
    if (!program.program) { queue.shift(); continue; }   // released while it waited
    if (ready && waited < maxWaitFrames && !ready(program)) { waited++; await nextFrame(); started = now(); continue; }
    queue.shift(); waited = 0;
    program.getUniforms(); program.getAttributes?.();
    keep?.(program);
    used++;
    if (!queue.length) break;
    const spent = now() - started;
    if (spent >= budgetMs) {
      // A use that blocked means the GPU is still compiling the rest: give it frames before asking again.
      const rest = spent >= budgetMs * 3 ? 1 + backoffFrames : 1;
      for (let i = 0; i < rest; i++) { stop(); await nextFrame(); }
      started = now();
    }
  }
  return used;
}

const TEXTURE_SKIP = new Set(['envMap']);
/** Every texture a mesh under root samples that Three uploads itself: material maps and ShaderMaterial uniforms.
 *  Render targets (PMREM, post buffers) and videos (uploaded every frame anyway) are left out. */
export function texturesOf(root) {
  const textures = new Set();
  const take = value => {
    if (!value?.isTexture || value.isRenderTargetTexture || value.isVideoTexture) return;
    const image = value.image;
    if (!image || (Array.isArray(image) ? !image.length : !(image.width > 0))) return;
    textures.add(value);
  };
  root?.traverse?.(node => {
    if (!node.isMesh && !node.isPoints && !node.isLine && !node.isSprite) return;
    for (const material of [node.material].flat()) {
      if (!material) continue;
      for (const [key, value] of Object.entries(material)) if (!TEXTURE_SKIP.has(key)) take(value);
      for (const uniform of Object.values(material.uniforms || {})) take(uniform?.value);
    }
  });
  return textures;
}

/** Uploads textures ahead of their first draw, a frame's budget at a time. upload: (texture) => void (renderer.initTexture,
 *  a no-op for one already on the GPU). Budget: at most `count` textures, `pixels` texels or `budgetMs` a frame. */
export async function warmTextures(textures, { upload, nextFrame, signal = null, count = 8, pixels = 512 * 1024, budgetMs = 2, now = () => performance.now() } = {}) {
  let started = now(), n = 0, texels = 0, done = 0;
  for (const texture of textures) {
    if (signal?.aborted) throw new DOMException('Visit ended', 'AbortError');
    upload(texture); done++;
    const image = Array.isArray(texture.image) ? texture.image[0] : texture.image;
    texels += (image?.width || 0) * (image?.height || 0) * (Array.isArray(texture.image) ? texture.image.length : 1);
    if (++n >= count || texels >= pixels || now() - started > budgetMs) { await nextFrame(); started = now(); n = 0; texels = 0; }
  }
  return done;
}
