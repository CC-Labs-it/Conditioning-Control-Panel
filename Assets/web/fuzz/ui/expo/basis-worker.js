import {loadBasis,transcodeKtx2} from './basis-transcode.js';

// One KTX2 map per message, answered with its id. A realm that refuses WebAssembly answers {fallback:true}
// and the page transcodes on its own thread instead (texture-decoder.js).
let ready=null;
self.onmessage=async ({data})=>{
  ready??=loadBasis().then(m=>m,()=>null);
  const basis=await ready;
  if(!basis){self.postMessage({id:data.id,fallback:true});return;}
  try{
    const result=transcodeKtx2(basis,data.bytes,data.caps);
    self.postMessage({id:data.id,result},result.levels.map(level=>level.data.buffer));
  }catch(error){self.postMessage({id:data.id,error:String(error?.message||error)});}
};
