/* ui/expo/texture-decoder.js - turns the web pack's KTX2 maps into GPU blocks off the page's thread when it can
 * (lane EXPO, 2026-11-30). One worker, one map per message; a host that refuses Workers (the live CSP says
 * worker-src 'none') or WebAssembly inside them gets the same transcode on the page's thread, like room-decoder.js.
 * Nothing here runs for the desktop pack, which carries no KTX2 file. */
import {loadBasis,transcodeKtx2} from './basis-transcode.js';

const startWorker=()=>new Worker(new URL('./basis-worker.js',import.meta.url),{type:'module',name:'Expo textures'});
const localTranscoder={transcode:async(bytes,caps)=>transcodeKtx2(await loadBasis(),bytes,caps)};

/** caps: { astc, etc2, bptc, s3tc } (capsOf). local: { transcode(bytes, caps) } for the page's own thread. */
export function createTextureDecoder({caps={},openWorker=startWorker,local=localTranscoder}={}) {
  let worker=null,closed=false,next=1;
  const waiting=new Map();
  const viaLocal=job=>job.resolve(local.transcode(job.bytes,caps));
  function fallback() {
    if (worker) { worker.onmessage=worker.onerror=worker.onmessageerror=null; worker.terminate(); worker=null; }
    const jobs=[...waiting.values()]; waiting.clear();
    for (const job of jobs) viaLocal(job);
  }
  function open() {
    if (worker||closed) return worker;
    try {
      worker=openWorker();
      worker.onmessage=({data})=>{
        const job=waiting.get(data?.id);
        if (!job) return;
        if (data.fallback) { fallback(); return; }
        waiting.delete(data.id);
        if (data.result) job.resolve(data.result); else job.reject(new Error(data.error||'Expo texture failed'));
      };
      worker.onmessageerror=fallback;
      worker.onerror=event=>{event?.preventDefault?.();fallback();};
    } catch { worker=null; }
    return worker;
  }
  return {
    caps,
    /** Bytes of one .ktx2 file (an ArrayBuffer or Uint8Array; the buffer is handed over) to basis-transcode.js's result. */
    decode(bytes) {
      if (closed) return Promise.reject(new DOMException('Expo closed','AbortError'));
      return new Promise((resolve,reject)=>{
        const id=next++, data=bytes instanceof Uint8Array?bytes:new Uint8Array(bytes);
        const job={bytes:data,resolve,reject};
        const w=open();
        if (!w) { viaLocal(job); return; }
        waiting.set(id,job);
        try { w.postMessage({id,bytes:data,caps}); }
        catch { waiting.delete(id); fallback(); viaLocal(job); }
      });
    },
    dispose() {
      closed=true;
      if (worker) { worker.onmessage=worker.onerror=worker.onmessageerror=null; worker.terminate(); worker=null; }
      const error=new DOMException('Expo closed','AbortError');
      for (const job of waiting.values()) job.reject(error);
      waiting.clear();
    }
  };
}

/** Which compressed formats this renderer takes (sRGB variants included: an sRGB map needs them). */
export function capsOf(extensions) {
  const has=name=>{try{return !!extensions?.has?.(name);}catch{return false;}};
  return {
    astc:has('WEBGL_compressed_texture_astc'),
    etc2:has('WEBGL_compressed_texture_etc'),
    bptc:has('EXT_texture_compression_bptc'),
    s3tc:has('WEBGL_compressed_texture_s3tc')&&has('WEBGL_compressed_texture_s3tc_srgb'),
  };
}
