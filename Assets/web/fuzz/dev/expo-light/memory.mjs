/* dev/expo-light/memory.mjs - the memory table of an Expo pack: what each room, and the worst two and three rooms held
 * at once, cost on a GPU and beside it on the CPU (lane EXPO, 2026-11-30). Pure: build.mjs hands in sizes it read.
 *
 *   before: the desktop pack, WebP maps decoded to RGBA with mips on the GPU, and the decoded ImageBitmap kept on the
 *           CPU while the room is resident (ui/expo/zones.js closes it only on unload).
 *   after:  the web pack, KTX2 maps transcoded for the target; the transcoded mip chain is kept on the CPU too (the
 *           shared CompressedTexture holds it), so the CPU column equals the GPU one.
 *   Every room also pays its probe cube and PMREM environment, about 2.3 MB (192 px faces), the same in both packs. */
import { gpuBytes, chainBytes } from './pack-files.mjs';

export const PROBE_BYTES = 2.3e6;
const MB = (n) => Math.round(n / 1e6);

function costOf(info, target) {
  if (info.codec === 'webp') return { gpu: chainBytes(info.width, info.height, 0), cpu: info.width * info.height * 4 };
  const gpu = gpuBytes(info, target);
  return { gpu, cpu: gpu };
}

/** { gpu, cpu } of a set of rooms held together: shared maps once, every room's own light map and probe. */
export function setCost(ids, pack, target) {
  const uris = new Set(ids.flatMap((id) => pack.rooms[id]));
  let gpu = 0, cpu = 0;
  for (const u of uris) { const c = costOf(pack.maps[u], target); gpu += c.gpu; cpu += c.cpu; }
  for (const id of ids) { const c = costOf(pack.lights[id], target); gpu += c.gpu + PROBE_BYTES; cpu += c.cpu; }
  return { gpu, cpu };
}

function worst(ids, size, pack, target) {
  let best = { gpu: -1 }, set = null;
  const pick = (start, chosen) => {
    if (chosen.length === size) {
      const c = setCost(chosen, pack, target);
      if (c.gpu > best.gpu) { best = c; set = [...chosen]; }
      return;
    }
    for (let i = start; i < ids.length; i++) { chosen.push(ids[i]); pick(i + 1, chosen); chosen.pop(); }
  };
  pick(0, []);
  return set ? { rooms: set, gpuMB: MB(best.gpu), withCpuMB: MB(best.gpu + best.cpu) } : { rooms: [], gpuMB: 0, withCpuMB: 0 };
}

/** zones: zones.json rows. before / after: { rooms: {id: [uri]}, maps: {uri: info}, lights: {id: info} }, where info is
 *  { width, height, codec: 'webp'|'etc1s'|'uastc', alpha, levels }. Answers { rooms: {id: {...MB}}, summary }. */
export function memoryTable({ zones, before, after }) {
  const ids = zones.map((z) => z.id);
  const rooms = {};
  for (const id of ids) {
    const was = setCost([id], before, 'rgba'), apple = setCost([id], after, 'apple'), bc = setCost([id], after, 'bc');
    rooms[id] = { rgbaMB: MB(was.gpu), rgbaWithCpuMB: MB(was.gpu + was.cpu), appleMB: MB(apple.gpu), appleWithCpuMB: MB(apple.gpu + apple.cpu), bcMB: MB(bc.gpu) };
  }
  const summary = {
    pairApple: worst(ids, 2, after, 'apple'), tripleApple: worst(ids, 3, after, 'apple'),
    pairBc: worst(ids, 2, after, 'bc'),
    pairBefore: worst(ids, 2, before, 'rgba'), tripleBefore: worst(ids, 3, before, 'rgba'),
  };
  summary.lines = [
    `worst two rooms, iPhone: ${summary.pairApple.rooms.join(' + ')} ${summary.pairApple.gpuMB} MB GPU, ${summary.pairApple.withCpuMB} MB with the CPU copy (desktop pack: ${summary.pairBefore.rooms.join(' + ')} ${summary.pairBefore.gpuMB} / ${summary.pairBefore.withCpuMB} MB)`,
    `worst three rooms, iPhone: ${summary.tripleApple.rooms.join(' + ')} ${summary.tripleApple.gpuMB} MB GPU, ${summary.tripleApple.withCpuMB} MB with the CPU copy (desktop pack: ${summary.tripleBefore.gpuMB} / ${summary.tripleBefore.withCpuMB} MB)`,
    `worst two rooms, desktop browser (BC7/BC1): ${summary.pairBc.rooms.join(' + ')} ${summary.pairBc.gpuMB} MB GPU`,
  ];
  return { rooms, summary };
}
