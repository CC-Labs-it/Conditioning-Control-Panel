/* Lane HELP's look page: the real Drift with a stand-in house (the contract's own createHouse), and lane HELP mounted
 * on it. The stand-in registers no pausables (the dome's media keeps moving under the grey here; freezing it is lane
 * HOUSE's), so a still from this page shows the look of the pause, not the freeze. Probe handle: window.__helpDev. */
import '../../../main.js';
import { createHouse } from '../../contract.js';
import { mountHelp } from '../index.js';

const wait = (ok, ms = 60000) => new Promise((res, rej) => {
  const t0 = performance.now();
  const tick = () => { if (ok()) return res(); if (performance.now() - t0 > ms) return rej(new Error('help dev: timed out')); setTimeout(tick, 100); };
  tick();
});

(async () => {
  await wait(() => window.__dome && window.__dome.boot);
  const b = window.__dome.boot;
  const params = new URLSearchParams(location.search);
  const house = createHouse({ storage: params.get('fresh') === '1' ? null : localStorage });
  const help = mountHelp({ THREE: b.THREE, kit: b.kit, house, dome: b.dome, xr: b.xr, boot: b, menuWords: params.get('menuwords') || null });
  const where = params.get('where');
  if (where) house.go(where);
  window.__helpDev = { house, help };
})().catch((e) => { window.__helpDevError = String(e && e.message || e); });
