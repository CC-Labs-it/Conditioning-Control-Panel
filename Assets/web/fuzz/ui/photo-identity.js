// Use the whole thumbnail so copies of the same image under different names
// share an identity. Display-only cross-origin images retain their source key.

/** True when reading this image's pixels back would taint the canvas: an http(s) picture from another origin loaded
 *  without CORS (a Scrolller still drawn as a plain <img>). Such an image keeps its source key and is never drawn into
 *  the sample, so WebKit logs no "canvas has been tainted" line for it (lane FULL, 2026-11-30: one console line per
 *  picture in every phone run). Pure but for the URL parser. */
export function readsTainted(image, pageOrigin) {
  const src = image?.currentSrc || image?.src;
  if (typeof src !== 'string' || !/^https?:/i.test(src) || image.crossOrigin) return false;
  try { return !!pageOrigin && new URL(src).origin !== pageOrigin; } catch { return false; }
}

export function thumbnailKeyReader(doc) {
  const sample = doc.createElement('canvas');
  sample.width = sample.height = 24;
  const pen = sample.getContext('2d', {willReadFrequently:true});
  let origin = '';
  try { origin = doc.defaultView?.location?.origin || ''; } catch { origin = ''; }
  return (image, fallback) => {
    if (!pen || readsTainted(image, origin)) return fallback;
    try {
      pen.clearRect(0,0,24,24);
      pen.drawImage(image,0,0,24,24);
      const pixels = pen.getImageData(0,0,24,24).data;
      const ratio = (image.naturalWidth || image.width) / (image.naturalHeight || image.height);
      return Math.round(ratio * 1000) + ':' + String.fromCharCode(...pixels);
    } catch {
      sample.width = 24;
      return fallback;
    }
  };
}
