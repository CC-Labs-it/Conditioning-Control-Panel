// Pass 30 (lane LIVE): a level for a video nobody has played (stream/livelevel.js, the sync lane's live route) and the
// videos sent from the PC first in the house picker. Run: node --test dome/cut/tests/live-level.test.mjs
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { waitForLevel, sentFirst, sentKey, creepShare, waitLine, WAIT_COPY, WAIT_SPAN, LIVE_WAIT } from '../stream/livelevel.js';

const read = (rel) => readFileSync(fileURLToPath(new URL('../' + rel, import.meta.url)), 'utf8');

/** A kit server stand-in: the state route answers from a script of states, the level route starts the build. */
function kit({ states = [], staticOk = false, readyAtOnce = false, levelStatus = 202 } = {}) {
  const asked = [];
  let i = 0;
  const reply = (status, body) => ({ ok: status >= 200 && status < 300, status, json: async () => body });
  const fetchImpl = async (url, init = {}) => {
    asked.push((init.method || 'GET') + ' ' + url);
    if (url.endsWith('/state')) {
      if (readyAtOnce) return reply(200, { state: 'ready', step: 'done', share: 1 });
      const s = i === 0 && !asked.some((a) => a.startsWith('GET /__cut/level/') && a.endsWith('.json')) ? { state: 'none', step: null, share: 0 } : states[Math.min(i++, states.length - 1)];
      return reply(200, s);
    }
    if (url.includes('/levels/')) return reply(staticOk ? 200 : 404, null);
    return reply(levelStatus, levelStatus === 200 ? { format: 'cut-level/2' } : { state: 'building', step: 'wait', share: 0 });
  };
  return { fetchImpl, asked };
}
function clock() { let t = 1000; return { now: () => t, sleep: async (ms) => { t += ms; } }; }
const staticUrl = (id) => 'http://x/dome/cut/levels/' + id + '.json';

test('a video with a level built already, or a level file beside the page, starts at once with no build asked', async () => {
  const c = clock();
  const k = kit({ readyAtOnce: true });
  assert.equal((await waitForLevel({ id: '5', fetchImpl: k.fetchImpl, ...c, staticUrl })).state, 'ready');
  assert.deepEqual(k.asked, ['GET /__cut/level/5/state']);
  const k2 = kit({ staticOk: true });
  assert.equal((await waitForLevel({ id: '6', fetchImpl: k2.fetchImpl, ...c, staticUrl })).state, 'none');
  assert.deepEqual(k2.asked, ['GET /__cut/level/6/state', 'HEAD ' + staticUrl('6')]);
  assert.equal((await waitForLevel({ id: '7', base: null, fetchImpl: k2.fetchImpl, ...c })).state, 'none', 'no kit route here');
  assert.equal((await waitForLevel({ id: 'x', fetchImpl: k2.fetchImpl, ...c })).state, 'none');
});

test('the waiting card follows the real steps, its bar only fills, and the run starts when the level is ready', async () => {
  const c = clock();
  const k = kit({ states: [{ state: 'building', step: 'fetch', share: 0.1 }, { state: 'building', step: 'fetch', share: 0.3 }, { state: 'building', step: 'analyse', share: 0.45 },
    { state: 'building', step: 'analyse', share: 0.45 }, { state: 'building', step: 'level', share: 0.85 }, { state: 'ready', step: 'done', share: 1 }] });
  const seen = [];
  const w = await waitForLevel({ id: '9', fetchImpl: k.fetchImpl, ...c, staticUrl, onState: (s) => seen.push(s) });
  assert.equal(w.state, 'ready');
  assert.ok(k.asked.includes('GET /__cut/level/9.json'), 'the build was asked for');
  const lines = [...new Set(seen.map((s) => s.line))];
  assert.deepEqual(lines, [WAIT_COPY.wait, WAIT_COPY.fetch, WAIT_COPY.analyse, WAIT_COPY.level, WAIT_COPY.ready]);
  for (let i = 1; i < seen.length; i++) assert.ok(seen[i].share >= seen[i - 1].share, 'the bar never goes back');
  assert.equal(seen[seen.length - 1].share, 1);
  // inside a step that reports nothing the bar still creeps, never past the step's end
  const a = seen.filter((s) => s.step === 'analyse');
  assert.ok(a[a.length - 1].share > a[0].share && a[a.length - 1].share <= WAIT_SPAN.analyse[1], JSON.stringify(a));
});

test('a build that fails, or is not ready LIVE_WAIT.maxS after the pick, lets the run start on the live plan', async () => {
  const c = clock();
  const f = await waitForLevel({ id: '11', fetchImpl: kit({ states: [{ state: 'building', step: 'decode', share: 0.36 }, { state: 'failed', step: 'decode', share: 0.36 }] }).fetchImpl, ...c, staticUrl });
  assert.equal(f.state, 'failed'); assert.equal(f.step, 'decode');
  const c2 = clock();
  const seen = [];
  const l = await waitForLevel({ id: '12', fetchImpl: kit({ states: [{ state: 'building', step: 'analyse', share: 0.5 }] }).fetchImpl, ...c2, staticUrl, onState: (s) => seen.push(s) });
  assert.equal(l.state, 'late');
  assert.ok(l.ms >= LIVE_WAIT.maxS * 1000 && l.ms < LIVE_WAIT.maxS * 1000 + 2 * LIVE_WAIT.pollMs, String(l.ms));
  assert.equal(seen[seen.length - 1].line, WAIT_COPY.late);
  // the player left the card (another pick, back to the doors): the wait stops at once
  let alive = true;
  const c3 = clock();
  const g = await waitForLevel({ id: '13', fetchImpl: kit({ states: [{ state: 'building', step: 'fetch', share: 0.1 }] }).fetchImpl, now: c3.now, staticUrl,
    sleep: async (ms) => { c3.sleep(ms); alive = false; }, alive: () => alive });
  assert.equal(g.state, 'gone');
  // a level already there when the build is asked for
  assert.equal((await waitForLevel({ id: '14', fetchImpl: kit({ levelStatus: 200 }).fetchImpl, ...clock(), staticUrl })).state, 'ready');
});

test('the bar creeps inside a quiet step: rising, never past 90 % of the step, never below what it showed', () => {
  assert.equal(creepShare('analyse', 0.45, 0), 0.45);
  const a = creepShare('analyse', 0.45, 5), b = creepShare('analyse', 0.45, 30), z = creepShare('analyse', 0.45, 1e6);
  assert.ok(a > 0.45 && b > a && z <= WAIT_SPAN.analyse[0] + 0.9 * (WAIT_SPAN.analyse[1] - WAIT_SPAN.analyse[0]) + 1e-9, `${a} ${b} ${z}`);
  assert.equal(creepShare('fetch', 0.1, 0, 0.3), 0.3, 'never back');
  assert.equal(creepShare('nonsense', 0.2, 10), 0.2);
  assert.equal(waitLine('nonsense'), WAIT_COPY.analyse);
  assert.equal(waitLine('frames'), WAIT_COPY.frames);
});

test('the house picker shows the sent videos first, newest first, each once; one that is a level keeps its own card', () => {
  const all = [{ id: '1', title: 'one', duration: 60, track: { show: true } }, { id: '2', title: 'two', duration: 90, track: { show: false } }];
  assert.equal(sentFirst([], all), all);
  const list = sentFirst([{ id: '9', title: 'nine', pageUrl: 'https://hypnotube.com/video/nine-9.html', duration: 200 }, { id: '2' }, { id: '9' }, { id: '../x' }], all);
  assert.deepEqual(list.map((v) => v.id), ['9', '2', '1']);
  assert.equal(list[0].title, 'nine'); assert.equal(list[0].track, null); assert.equal(list[0].sent, true); assert.equal(list[0].pageUrl, 'https://hypnotube.com/video/nine-9.html');
  assert.deepEqual(list[1].track, { show: false }, 'the level keeps its catalogue track');
  assert.equal(sentFirst([{ id: '8' }], [])[0].title, WAIT_COPY.sentTitle, 'a sent video whose title is not known yet');
  assert.notEqual(sentKey([{ id: '8' }]), sentKey([{ id: '8', title: 'x' }]), 'a title learned later redraws the card');
});

test('every line of the waiting card is lowercase, names the thing, and has no dash and no exclamation mark', () => {
  for (const [k, line] of Object.entries(WAIT_COPY)) {
    assert.equal(line, line.toLowerCase(), k);
    assert.ok(!/[!–—]/.test(line) && !/ - /.test(line) && !/\bit\b/.test(line), k + ': ' + line);
  }
});

test('the stream lane waits for the level before it reads the video; the sync lane asks the live route only with no other level', () => {
  const stream = read('stream/index.js');
  assert.ok(/if \(S\.levelId && by !== 'address' && kitHere\(\)\) \{\s+const w = await waitForLevel\(/.test(stream));
  assert.ok(stream.indexOf('await waitForLevel(') < stream.indexOf('const resolveUrl = routes.resolve(target);'));
  assert.ok(/S\.levelId = v\.track \|\| cut\.recording \? null : String\(v\.id\);/.test(stream), 'a catalogue level never waits');
  assert.ok(/S\.all = sentFirst\(S\.sent, allLevels\(/.test(stream));
  const sync = read('sync/index.js');
  assert.ok(/if \(!analysed && !hand\) \{\s+const url = liveLevelUrl\(String\(track\.id\)\);/.test(sync));
  assert.ok(sync.indexOf('if (!analysed && !hand)') < sync.indexOf('let pick = chooseLevel('));
  assert.ok(sync.indexOf('const url = (wantTrack ? trackUrl : handUrl)') < sync.indexOf('if (!analysed && !hand)'), 'after the track level was asked for');
});

test('the sync lane\'s live route: the kit only, digits only', async () => {
  const { liveLevelUrl } = await import('../sync/index.js');
  assert.equal(liveLevelUrl('39326'), '/__cut/level/39326.json');
  for (const bad of ['', 'x', '../1', '1234567890', null]) assert.equal(liveLevelUrl(bad), null, String(bad));
});
