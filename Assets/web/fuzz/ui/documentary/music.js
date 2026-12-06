import { createMuseumMusic } from '../../audio/museum-music.js';
import { readMedia } from '../media-base.js';
export { MUSEUM_TRACKS } from '../../audio/museum-music.js';

export function createDocumentaryMusic(ctx, tunnel, options = {}) {
  return createMuseumMusic(ctx, {
    source: 'documentary-music', label: 'Museum music', level: .44, speechLevel: .14,
    remoteRoot: readMedia(ctx.caps).lofi,   // CCP 7.4.3: a track the host keeps off disk
    document: tunnel.captions?.ownerDocument, ready: tunnel.ready, retryMissing: true,
    playWhenHidden: () => tunnel.state.docked,
    bindVisit: (dispose, sync) => [tunnel.on('dispose', dispose), tunnel.on('arrive', sync)],
    ...options,
  });
}
