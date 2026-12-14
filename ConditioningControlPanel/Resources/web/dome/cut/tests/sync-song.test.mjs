// Lane MUSIC (round 2): the level format cut-level/2, the song reader (sync/song.js), the onset cursor, the new
// energy fields, the lag knob (sync/lag.js), the plan on the new rules and the bigger picture.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { PLAY, makeGrid, beatAt, createCut } from '../core/contract.js';
import { checkLevel, LEVEL_FORMAT } from '../sync/level.js';
import { readSong, hitEnv, songEnergyAt, createCrossings, createSongEvents, marksOf, SHAPE, BANDS, DROP, SEEK_S } from '../sync/song.js';
import { autoLagMs, lagFromAddress, createLag, LAG } from '../sync/lag.js';
import { makePlan, planStats, sectionAt, hitsOnBeats } from '../sync/plan.js';
import { createFollower } from '../sync/live.js';
import { pictureSpans, SCREENS, BREATH, FLOOR_EL_DEG, EDGE } from '../sync/heart.js';

const level = JSON.parse(readFileSync(fileURLToPath(new URL('../levels/113466.json', import.meta.url)), 'utf8'));
const song = readSong(level);

test('the test level is a cut-level/3 file (pass 30) that keeps every cut-level/1 and /2 field and adds the song', () => {
  assert.equal(LEVEL_FORMAT, 'cut-level/3');
  assert.equal(level.format, 'cut-level/3');
  const read = checkLevel(level);
  assert.ok(read.ok, read.why);
  for (const k of ['format', 'id', 'duration', 'analysis', 'tuned', 'grid', 'beat', 'curves', 'plan']) assert.ok(k in level, k);
  for (const b of BANDS) {
    const list = level.onsets[b];
    assert.ok(list.length > 50, b + ' ' + list.length);
    for (let i = 0; i < list.length; i++) {
      assert.ok(list[i][0] >= 0 && list[i][0] < level.duration && list[i][1] >= 0 && list[i][1] <= 1);
      if (i) assert.ok(list[i][0] >= list[i - 1][0]);
    }
  }
  // the hits of one band keep Racing Thoughts' refractory time
  for (const [b, gap] of [['kick', 0.16], ['snare', 0.14], ['hat', 0.055]]) {
    const t = level.onsets[b].map((p) => p[0]);
    for (let i = 1; i < t.length; i++) assert.ok(t[i] - t[i - 1] >= gap - 0.016, b + ' hits ' + (t[i] - t[i - 1]) + ' s apart');
  }
  assert.ok(read.ok && song.known);
});

test('its drops land on the bar lines of the drop sections, each with a build ending on it, and its marks are bars and phrases', () => {
  const drops = level.grid.sections.filter((s) => s.kind === 'drop').map((s) => s.t);
  assert.deepEqual(level.drops.map((d) => d.t), drops);
  for (const d of level.drops) assert.ok(d.strength >= 0.4 && d.strength <= 1);
  assert.equal(level.builds.length, level.drops.length);
  for (const b of level.builds) {
    assert.ok(drops.includes(b.end), 'a build ends on a drop');
    assert.ok(b.bars >= DROP.minBuildBars && b.bars <= DROP.maxBuildBars);
  }
  const beats = level.grid.beats;
  assert.deepEqual(level.marks.bars, beats.filter((_, i) => i % 4 === 0));
  for (let i = 1; i < level.marks.phrases.length; i++) {
    const a = level.marks.bars.indexOf(level.marks.phrases[i - 1]), b = level.marks.bars.indexOf(level.marks.phrases[i]);
    assert.equal(b - a, DROP.phraseBars);
  }
  // marksOf finds drops by itself where no section names one: a jump of the bar energy on a phrase line
  const flat = [0.3, 0.3, 0.3, 0.3, 0.3, 0.3, 0.3, 0.3, 0.9, 0.9, 0.9, 0.9, 0.4, 0.4, 0.4, 0.4];
  const g = { beats: Array.from({ length: 64 }, (_, i) => i * 0.5), beatsPerBar: 4, sections: [] };
  const m = marksOf({ grid: g, barEnergy: flat, sections: [] });
  assert.deepEqual(m.drops.map((d) => d.bar), [8]);
  assert.equal(m.builds[0].end, m.drops[0].t);
});

test('checkLevel still reads a cut-level/1 file and turns down a broken cut-level/2 one', () => {
  const v1 = { ...level, format: 'cut-level/1' };
  delete v1.onsets; delete v1.drops; delete v1.builds; delete v1.marks;
  assert.ok(checkLevel(v1).ok);
  assert.ok(!readSong(v1).known);
  assert.ok(checkLevel({ ...level, format: 'cut-level/2' }).ok);   // pass 30: /3 is a superset, a /2 file still reads
  assert.ok(!checkLevel({ ...level, format: 'cut-level/4' }).ok);
  assert.ok(!checkLevel({ ...level, onsets: { kick: [[2, 0.5], [1, 0.5]] } }).ok);
  assert.ok(!checkLevel({ ...level, onsets: { snare: [[1, 1.5]] } }).ok);
  assert.ok(!checkLevel({ ...level, builds: [{ t: 3 }] }).ok);
  assert.ok(!checkLevel({ ...level, drops: [{ t: 9 }, { t: 3 }] }).ok);
  assert.ok(!checkLevel({ ...level, marks: { bars: [2, 1] } }).ok);
});

test('a hit is known ahead: its envelope starts to rise before it and peaks exactly on it, as tall as the hit', () => {
  for (const b of BANDS) {
    const list = song.onsets[b];
    const sh = SHAPE[b];
    let checked = 0;
    for (let i = 5; i < list.t.length - 5 && checked < 40; i += 7) {
      const t = list.t[i], v = list.v[i];
      if (list.t[i + 1] - t < 0.3 || t - list.t[i - 1] < 0.3) continue;     // a lone hit, so no neighbour shares the peak
      checked++;
      assert.ok(Math.abs(hitEnv(list, t, sh) - v) < 1e-6, b + ' on the hit');
      assert.ok(hitEnv(list, t - sh.riseS / 2, sh) > 0 && hitEnv(list, t - sh.riseS / 2, sh) < v, b + ' rising before it');
      assert.ok(hitEnv(list, t + 0.01, sh) < v && hitEnv(list, t + sh.fallS, sh) < v * 0.4, b + ' falling after');
      // sampled finely about the hit, the largest value is ON the hit
      let best = -1, at = 0;
      for (let d = -0.1; d <= 0.1 + 1e-9; d += 0.002) { const e = hitEnv(list, t + d, sh); if (e > best + 1e-9) { best = e; at = d; } }
      assert.ok(Math.abs(at) < 0.0021, b + ' peaks ' + at + ' s off its hit');
    }
    assert.ok(checked > 5, b + ' had lone hits to check');
  }
  // the hat is quicker than the snare, the snare than the kick
  assert.ok(SHAPE.hat.fallS < SHAPE.snare.fallS && SHAPE.snare.fallS < SHAPE.kick.fallS);
});

test('the new energy fields: snare and hat on their hits, the build rising into its drop, the drop 1 on it then falling', () => {
  const out = { snare: 0, hat: 0, kickHit: 0, build: 0, drop: 0 };
  for (const d of level.drops) {
    songEnergyAt(song, d.t - 0.01, out);
    assert.equal(out.drop, 0, 'nothing before the drop');
    assert.ok(out.build > 0.9, 'the build is nearly full just before its drop: ' + out.build);
    songEnergyAt(song, d.t, out);
    assert.ok(Math.abs(out.drop - d.strength) < 1e-6, 'the drop is ON its bar line');
    songEnergyAt(song, d.t + 2 * song.barS, out);
    assert.ok(out.drop > 0 && out.drop < d.strength * 0.5);
    songEnergyAt(song, d.t + DROP.bars * song.barS + 0.01, out);
    assert.equal(out.drop, 0);
  }
  const b = level.builds[0];
  let last = -1;
  for (let u = 0; u < 1; u += 0.05) { songEnergyAt(song, b.t + u * (b.end - b.t), out); assert.ok(out.build >= last); last = out.build; }
  // every field stays 0..1 over the whole track
  for (let t = 0; t < level.duration; t += 0.05) {
    songEnergyAt(song, t, out);
    for (const k of Object.keys(out)) assert.ok(out[k] >= 0 && out[k] <= 1, k + ' ' + out[k] + ' at ' + t);
  }
});

test('the onset cursor emits every hit once as the clock crosses it, and nothing across a seek', () => {
  const times = Float64Array.from([1, 2, 3, 4, 5]);
  const c = createCrossings(times);
  const got = [];
  let prev = 0;
  for (let t = 0.016; t < 6; t += 0.016) { c.step(prev, t, (i) => got.push(i)); prev = t; }
  assert.deepEqual(got, [0, 1, 2, 3, 4]);
  const none = [];
  assert.equal(c.step(0.5, 4.5, (i) => none.push(i)), 0, 'a jump forward is a seek');
  assert.equal(c.step(4.5, 1.5, (i) => none.push(i)), 0, 'a step back is a seek');
  assert.equal(c.step(0.9, 0.9 + SEEK_S, (i) => none.push(i)), 1, 'a long frame is still a frame');
  assert.deepEqual(none, [0]);
});

test('the song events over the whole test level: every onset, every section start and every drop, once, and none over a seek', () => {
  const run = (seekAt = null) => {
    const ev = createSongEvents(song);
    const n = { onset: 0, section: 0, drop: 0, kick: 0, snare: 0, hat: 0 };
    const seen = [];
    let prev = -0.01;
    for (let t = 0; t < level.duration; t += 1 / 72) {
      let now = t;
      if (seekAt != null && t >= seekAt[0] && prev < seekAt[0]) now = seekAt[1];
      if (seekAt != null && t >= seekAt[0]) now = t - seekAt[0] + seekAt[1];
      ev.step(prev, now, level.grid.sections, (name, d) => { n[name]++; if (name === 'onset') { n[d.band]++; seen.push(d.t); } });
      prev = now;
    }
    return { n, seen };
  };
  const { n } = run();
  for (const b of BANDS) assert.equal(n[b], song.onsets[b].t.length, b);
  assert.equal(n.drop, level.drops.length);
  assert.equal(n.section, level.grid.sections.filter((s) => s.t > 0).length);
  // a seek from 30 s to 60 s: nothing between 30 and 60 is emitted
  const s = run([30, 60]);
  assert.ok(s.seen.every((t) => t <= 30.02 || t > 60));
});

test('the contract carries the level and the new fields, and they reach any lane through cut.on', () => {
  const cut = createCut();
  let heard = null;
  cut.on('level', (l) => { heard = l; });
  cut.setLevel(level);
  assert.equal(heard, level);
  for (const k of ['snare', 'hat', 'build', 'drop', 'beatPhase', 'barPhase', 'section']) assert.ok(k in cut.energy, k);
});

test('the lag: measured from the sound context, an address knob wins, a slider the owner moved wins over the measure', () => {
  assert.equal(autoLagMs(null), 0);
  assert.equal(autoLagMs({ outputLatency: 0.04, baseLatency: 0.01 }), 50);
  assert.equal(autoLagMs({ baseLatency: 0.0107 }), 11);
  assert.equal(lagFromAddress(new URLSearchParams('lag=120')), 120);
  assert.equal(lagFromAddress(new URLSearchParams('lag=9000')), LAG.max);
  assert.equal(lagFromAddress(new URLSearchParams('lag=auto')), null);
  assert.equal(lagFromAddress(new URLSearchParams('')), null);
  const stub = (saved = null) => {
    const r = { value: null, fns: new Set() };
    return {
      range(name, o) { r.value = saved == null ? o.fallback : saved; r.o = o; return r.value; },
      onRange(name, fn) { r.fns.add(fn); return () => r.fns.delete(fn); },
      move(v) { r.value = v; for (const fn of r.fns) fn(v); }, r,
    };
  };
  const ctx = { outputLatency: 0.06, baseLatency: 0.02 };
  const s1 = stub();
  const a = createLag({ params: new URLSearchParams(''), switches: s1, ctx: () => ctx });
  assert.equal(a.ms, 80); assert.equal(a.source, 'auto'); assert.equal(s1.r.o.fallback, 80);
  ctx.outputLatency = 0.1; a.frame(1.1);
  assert.equal(a.ms, 120, 'auto follows the context');
  s1.move(150);
  assert.equal(a.ms, 150); assert.equal(a.source, 'slider'); assert.ok(Math.abs(a.s - 0.15) < 1e-9);
  const b = createLag({ params: new URLSearchParams(''), switches: stub(200), ctx: () => ctx });
  assert.equal(b.ms, 200, 'a saved slider value is the owner\'s');
  const c = createLag({ params: new URLSearchParams('lag=40'), switches: stub(200), ctx: () => ctx });
  assert.equal(c.ms, 40); assert.equal(c.source, 'address');
});

test('the plan on the new rules: bubbles pop on bar lines (on a kick), cards arrive on snares and phrase lines, calm', () => {
  const beats = level.grid.beats;
  const kicks = hitsOnBeats(beats, level.onsets.kick, 0.04);
  const snares = hitsOnBeats(beats, level.onsets.snare, 0.04);
  const phrases = new Set(level.marks.phrases.map((t) => t.toFixed(4)));
  let barLine = 0, onKick = 0, cards = 0, onSnare = 0;
  for (const b of level.plan) {
    const n = beats.findIndex((x) => Math.abs(x - b.popAt) < 1e-3);
    assert.ok(n >= 0, 'a pop on a beat');
    if (n % 4 === 0 || n % 4 === 2) barLine++;
    if (kicks[n] > 0) onKick++;
    for (const c of b.cards) {
      const m = beats.findIndex((x) => Math.abs(x - c.cutAt) < 1e-3);
      assert.ok(m >= 0, 'a card arrives on a beat');
      cards++;
      if (snares[m] >= 0.35 || phrases.has(beats[m].toFixed(4))) onSnare++;
      assert.ok(c.cutAt - b.popAt >= PLAY.cardFlightS - 1e-6);
    }
  }
  assert.equal(barLine, level.plan.length, 'every pop on the one or the three of a bar');
  assert.ok(onKick / level.plan.length > 0.6, 'pops on a kick: ' + onKick + ' of ' + level.plan.length);
  assert.ok(onSnare / cards > 0.8, 'cards on a snare or a phrase line: ' + onSnare + ' of ' + cards);
  const s = planStats(level.plan);
  assert.equal(s.clashes, 0); assert.equal(s.outside, 0);
  assert.ok(s.peakPerS <= 2.25, 'never frantic: ' + s.peakPerS + ' arrivals a second at most');
  // richer in a drop than in a break
  const per = (kind) => {
    const secs = level.grid.sections; let n = 0, len = 0;
    for (let i = 0; i < secs.length; i++) if (secs[i].kind === kind) len += (secs[i + 1] ? secs[i + 1].t : level.duration) - secs[i].t;
    for (const b of level.plan) if (sectionAt(secs, b.popAt).kind === kind) n += b.cards.length;
    return n / len;
  };
  assert.ok(per('drop') > 2 * per('break'), 'drop ' + per('drop') + ' break ' + per('break'));
  // with no onsets listed, cards fall on the backbeat or a phrase line, and on another free beat only when the
  // backbeats are taken (a dense drop asks three cards a bar)
  const g = makeGrid({ bpm: 120, offset: 0, sections: [{ t: 0, kind: 'drop', energy: 1 }] });
  const plain = makePlan({ grid: g, duration: 40, id: 'b' });
  let back = 0, all = 0;
  for (const b of plain) for (const c of b.cards) { const n = Math.round(c.cutAt / 0.5); all++; if (n % 4 === 1 || n % 4 === 3 || n % 16 === 0) back++; }
  assert.ok(back / all >= 0.75, back + ' of ' + all);
});

test('the live follower fills the new fields: hits queued per band, a drop after a quiet stretch, once', () => {
  const f = createFollower({ sampleRate: 48000 });
  const bytes = new Uint8Array(1024);
  const binHz = 48000 / 2048;
  let hits = 0, drops = 0, was = 0;
  for (let i = 0; i < 72 * 24; i++) {
    const t = i / 72;
    const quiet = t > 10 && t < 12;
    const beat = (t % 0.5) < 0.03, tick = ((t + 0.25) % 0.5) < 0.02;
    for (let j = 0; j < bytes.length; j++) {
      const hz = j * binHz;
      const base = hz < 150 ? (beat ? 230 : 60) : hz < 1500 ? 110 : hz < 5000 ? (tick ? 210 : 80) : hz < 12000 ? (tick ? 200 : 60) : 0;
      bytes[j] = quiet ? Math.round(base * 0.25) : base;
    }
    f.push(bytes, t, 1 / 72);
    f.takeHits(() => { hits++; });
    if (f.energy.drop > 0.95 && was <= 0.95) drops++;
    was = f.energy.drop;
    for (const k of ['snare', 'hat', 'build', 'drop', 'section']) assert.ok(f.energy[k] >= 0 && f.energy[k] <= 1, k);
  }
  assert.ok(hits > 40, 'hits ' + hits);
  assert.equal(drops, 1, 'one drop, as the sound came back after the quiet');
});

test('the picture dominates the seated view: a portrait video 54 degrees tall (round 10: a tenth under 60), breathing about one per cent', () => {
  const s = pictureSpans(360 / 640, 'far');
  const h = (2 * s.halfEl * 180) / Math.PI;
  assert.ok(Math.abs(h - 42.525) < 0.5, 'tall ' + h);   // pass 28: 5 % bigger than the 40.5 of pass 26   // pass 26 (the owner: "the video player for standup videos is too big"): three quarters of the 54 it was
  assert.ok(SCREENS.near.boxDeg[1] > SCREENS.far.boxDeg[1]);
  // a landscape video is held to a width that still sits inside the seated view
  const w = (2 * pictureSpans(16 / 9, 'far').halfAz * 180) / Math.PI;
  assert.ok(w <= 100 + 1e-6);
  assert.ok(BREATH <= 0.5);
  // the floor never cuts a landscape or square picture: its lower edge stays above the floor's line at its distance;
  // a portrait one (round 6, lowered PORTRAIT_DROP_DEG) keeps at least its solid part above that line, so only the
  // last of its soft rim goes into the floor
  for (const choice of ['far', 'near']) for (const aspect of [360 / 640, 16 / 9, 1]) {
    const p = pictureSpans(aspect, choice);
    const reach = aspect < 1 ? EDGE.in0 : 1;
    const low = (p.el - p.halfEl * reach) * 180 / Math.PI;
    if (aspect >= 1) assert.ok(low >= FLOOR_EL_DEG - 1e-6, choice + ' ' + aspect + ' reaches ' + low);
    assert.ok(Math.tan(-low * Math.PI / 180) * p.r < 1.2, choice + ' ' + aspect + ' above the floor 1.2 m under the eye');
  }
  assert.ok(Math.abs(beatAt(makeGrid({ bpm: 120 }), 0.25).phase - 0.5) < 1e-9);
});
