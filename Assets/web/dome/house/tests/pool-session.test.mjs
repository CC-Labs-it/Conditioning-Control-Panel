// Lane POOL-A (round 14): a session on a video with no Deeper show (a level made from the beat of a pool video). The
// CCP app may ask for the Deeper show on such a video: the session plays plain and the line in the room says so.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readIntent, noShowLine, NO_SHOW_LINE, sentLine } from '../remote.js';
import { installListen } from '../listen.js';
import { createHouse } from '../contract.js';
import { memStore, fakeXr } from './fakes.mjs';

function rig({ show = false } = {}) {
  const house = createHouse({ storage: memStore() });
  const xr = fakeXr(); xr.presenting = true;
  const log = [];
  const actions = {
    toDoors: () => log.push('doors'), enterDrift: async () => log.push('drift'),
    openPicker: async (kind, choice) => { log.push('picker:' + kind + ':' + JSON.stringify(choice)); house.go('doors', { picker: kind, ...choice }); return true; },
    playId: (id) => { log.push('play:' + id); return true; }, stop: (why) => log.push('stop:' + why),
    hasShow: (id) => (id === '404' ? null : show),
  };
  const l = installListen({ house, xr, storage: memStore(), actions, line: { say: (t) => log.push('line:' + t) } });
  return { house, log, l };
}
const tick = () => new Promise((r) => setTimeout(r, 0));

test('the line: the video named, no dash, no exclamation mark', () => {
  assert.equal(noShowLine({ title: 'Bambi Bae', track: '113979' }), 'Bambi Bae has no Deeper show, so the video plays without the show');
  assert.ok(noShowLine({ track: '113979' }).includes('113979'), 'no title: the id as the app names a catalogue video');
  assert.ok(!/[–—!]/.test(NO_SHOW_LINE));
});

test('the CCP app asks for the Deeper show on a video with none: it plays, and the line says it plays without the show', async () => {
  const x = rig({ show: false });
  const it = readIntent({ id: '1', mode: 'session', track: '113979', title: 'Bambi Bae', show: 'deeper' });
  x.l.onIntent(it, {});
  await tick();
  assert.deepEqual(x.log, ['line:' + sentLine(it), 'picker:session:{"session":"deeper"}', 'play:113979', 'line:' + noShowLine(it)]);
  assert.equal(x.l.stats().plain, 1);
  assert.equal(x.l.stats().said, noShowLine(it));
});

test('a video with its show, a plain pick, Play and an unknown answer say nothing more', async () => {
  for (const [show, raw] of [[true, { mode: 'session', show: 'deeper' }], [false, { mode: 'session', show: 'plain' }], [false, { mode: 'play', difficulty: 'easy' }]]) {
    const x = rig({ show });
    const it = readIntent({ id: '1', track: '113979', title: 'Bambi Bae', ...raw });
    x.l.onIntent(it, {});
    await tick();
    assert.equal(x.log.filter((l) => l.startsWith('line:')).length, 1, JSON.stringify(raw));
    assert.equal(x.l.stats().plain, 0);
  }
  const y = rig({ show: false });
  y.l.onIntent(readIntent({ id: '1', mode: 'session', track: '404', show: 'deeper' }), {});
  await tick();
  assert.equal(y.l.stats().plain, 0, 'hasShow null (no such level here): nothing claimed');
});
