// node --test dome/cut/tests/birth-words.test.mjs   round 10, lane BIRTH: the words lane mounted in node with the video a
// tenth smaller (lane LEVELS): a word's first print, on the video before it lifts off, sits on the smaller picture, drawn
// in toward its middle by the picture's own size; with no picture known it is where it always was.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createCut } from '../core/contract.js';
import { mount } from '../words/index.js';
import { hazeBus, HEART_DEFAULT } from '../haze/bus.js';
import { faceDeg } from '../sync/heart.js';

const DT = 1 / 60, DEG = Math.PI / 180;

async function shownWords(face) {
  if (face) Object.assign(hazeBus.heart, { set: true, el: face.el * DEG, halfAz: face.halfAz * DEG, halfEl: face.halfEl * DEG, r: 5, drop: face.drop * DEG });
  else Object.assign(hazeBus.heart, { ...HEART_DEFAULT, set: false });
  const cut = createCut();
  cut.setGrid({ bpm: 120, offset: 0 });
  const h = await mount({ cut, dome: { preset: { id: 'trance', words: ['RELAX', 'DEEPER', 'OBEY', 'SINK'] } }, params: null });
  h.frame(DT);
  cut.setPhase('play');
  const seen = [];
  for (let i = 0; i < 60 * 60; i++) {
    cut.tick(DT); h.frame(DT);
    const s = h.api.state();
    for (const w of s.live) {
      if (w.phase !== 'show') continue;
      const L = cut.live.words;
      for (let k = 0; k < L.n; k++) {
        if (String(L.list[k].id) !== String(w.id)) continue;
        const p = L.list[k].pos;
        seen.push({ id: w.id, az: Math.atan2(p.x, -p.z) / DEG, el: Math.atan2(p.y, Math.hypot(p.x, p.z)) / DEG });
      }
    }
  }
  h.dispose();
  Object.assign(hazeBus.heart, { ...HEART_DEFAULT, set: false });
  return seen;
}

test('a word printed on the smaller video sits on it, and comes a tenth nearer its middle than on the picture before', async () => {
  const face = faceDeg(9 / 16, 'far');
  const seen = await shownWords(face);
  assert.ok(seen.length > 20, 'words shown on the video: ' + seen.length);
  for (const s of seen) {
    assert.ok(Math.abs(s.az) <= face.halfAz, 'across: ' + JSON.stringify(s));
    assert.ok(s.el >= face.lo && s.el <= face.hi, 'up: ' + JSON.stringify(s));
  }
  const none = await shownWords(null);
  assert.ok(none.length > 20);
  const most = (l) => Math.max(...l.map((s) => Math.abs(s.az)));
  assert.ok(most(seen) < most(none) && most(seen) > most(none) * 0.85, 'drawn in by the picture: ' + most(seen) + ' of ' + most(none));
});
