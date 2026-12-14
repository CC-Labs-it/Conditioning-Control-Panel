// node dome/cut/tests/choreo-stats.mjs [--difficulty easy] [--out <file.md>] [--levels <dir>]
// Pass 30, lane CHOREO: the numbers for the director, per level, with choreo=off (the pass 29 deal) and choreo=1 (the
// choreographer, sync/choreo.js). Not a test (no .test. in its name): a helper the choreo test also imports.
//   hit40    the share of targets ripening within 40 ms of a hit the analyser measured (kick, snare or hat)
//   barCorr  the correlation of targets a bar with the bar's loudness (the level's curve)
//   back     of the phrases whose motif came before (with two or more targets on the same offsets as the first time),
//            the share whose targets came back to the first time's places (within 4 degrees, mirrored or not) on at
//            least 60 % of those offsets; typeBack the same for the target's type
//   step     the mean distance in degrees from one target to the next (a random spread jumps far)
//   gapOld   targets nearer than 8 degrees to one in the air with them by the deal's own measure (where each appeared)
//   gapSeen  the same where each target is seen at the newcomer's appearing (the choreographer's measure)
//   figures  how often each figure was used (choreo=1)
import { readFileSync, readdirSync, writeFileSync } from 'node:fs';
import { DIFFICULTY } from '../core/contract.js';
import { beatsOf, SPREAD } from '../sync/plan.js';
import { planToDeal, goneOf } from '../sync/deal.js';
import { songShape, FIGURES, seenAt, CHOREO } from '../sync/choreo.js';
import { isLoneCard } from '../core/variants.js';

const near = (list, t) => { let lo = 0, hi = list.length; while (lo < hi) { const m = (lo + hi) >> 1; if (list[m] < t) lo = m + 1; else hi = m; } if (lo > 0 && (lo >= list.length || Math.abs(list[lo - 1] - t) <= Math.abs(list[lo] - t))) lo--; return Math.max(0, Math.min(list.length - 1, lo)); };

export function choreoStats(level, plan, difficulty = 'easy') {
  const beats = beatsOf(level.grid, level.duration);
  const per = level.grid.beatsPerBar || 4;
  const beatS = (beats[beats.length - 1] - beats[0]) / (beats.length - 1);
  const D = DIFFICULTY[difficulty];
  const P = plan;
  // hits within 40 ms
  const hits = [];
  for (const k of ['kick', 'snare', 'hat']) for (const h of (level.onsets && level.onsets[k]) || []) hits.push(h[0]);
  hits.sort((a, b) => a - b);
  let on40 = 0;
  for (const e of P) if (hits.length && Math.abs(hits[near(hits, e.popAt)] - e.popAt) <= 0.04) on40++;
  // targets a bar against the bar's loudness
  const bars = new Map();
  for (const e of P) { const b = Math.floor(near(beats, e.popAt) / per); bars.set(b, (bars.get(b) || 0) + 1); }
  const xs = [], ys = [];
  const c = level.curves;
  if (c && Array.isArray(c.level)) {
    const b0 = Math.min(...bars.keys()), b1 = Math.max(...bars.keys());
    for (let b = b0; b <= b1; b++) {
      const t0 = beats[Math.min(beats.length - 1, b * per)], t1 = t0 + per * beatS;
      let s = 0, n = 0;
      for (let i = Math.floor(t0 * c.rate); i < Math.min(c.level.length, Math.ceil(t1 * c.rate)); i++) { s += c.level[i]; n++; }
      xs.push(n ? s / n : 0); ys.push(bars.get(b) || 0);
    }
  }
  const mean = (a) => a.reduce((x, y) => x + y, 0) / Math.max(1, a.length);
  const mx = mean(xs), my = mean(ys);
  let sxy = 0, sxx = 0, syy = 0;
  for (let i = 0; i < xs.length; i++) { sxy += (xs[i] - mx) * (ys[i] - my); sxx += (xs[i] - mx) ** 2; syy += (ys[i] - my) ** 2; }
  const barCorr = sxx > 0 && syy > 0 ? sxy / Math.sqrt(sxx * syy) : 0;
  // motif returns (the same phrases and motifs the choreographer reads, for both plans)
  const S = songShape({ level, grid: level.grid, beats, per, duration: level.duration });
  const starts = S.phrases.map((p) => p.t);
  const byPhrase = S.phrases.map(() => new Map());
  for (const e of P) {
    let p = 0; while (p + 1 < starts.length && starts[p + 1] <= e.popAt + 1e-6) p++;
    byPhrase[p].set(Math.round(((e.popAt - starts[p]) / beatS) * 2), e);
  }
  const firstOf = new Map();
  let returning = 0, back = 0, typeBack = 0;
  for (let p = 0; p < S.phrases.length; p++) {
    const m = S.phrases[p].motif;
    if (!firstOf.has(m)) { firstOf.set(m, p); continue; }
    const f = byPhrase[firstOf.get(m)];
    let pairs = 0, same = 0, sameType = 0;
    for (const [off, e] of byPhrase[p]) {
      const o = f.get(off);
      if (!o) continue;
      pairs++;
      const d = Math.min(Math.hypot(e.az - o.az, e.el - o.el), Math.hypot(e.az + o.az, e.el - o.el));
      if (d <= 4) same++;
      if (e.type === o.type) sameType++;
    }
    if (pairs < 2) continue;
    returning++;
    if (same >= 0.6 * pairs) back++;
    if (sameType >= 0.6 * pairs) typeBack++;
  }
  // mean step and the two gap measures
  let step = 0;
  for (let i = 1; i < P.length; i++) step += Math.hypot(P[i].az - P[i - 1].az, P[i].el - P[i - 1].el);
  const gone = P.map((e) => goneOf(e, beatS, D.approach));
  let gapOld = 0;
  for (let i = 0; i < P.length; i++) for (let j = 0; j < i; j++) if (P[j].at < gone[i] && gone[j] > P[i].at && Math.hypot(P[i].az - P[j].az, P[i].el - P[j].el) < SPREAD.gapDeg - 1e-6) { gapOld++; break; }
  // the choreographer's measure: where each target is seen at a newcomer's appearing and over its first second, the gap
  // kept from targets in the far half of their way
  const card = (e) => (e.type === 'card' && e.cards && e.cards[0] ? e.cards[0].cutAt : e.popAt + 4.3);
  const Q = P.map((e, i) => ({ az: e.az, el: e.el, a: e.at, g: gone[i], cut: card(e), bubble: e.type === 'bubble' }));
  let gapSeen = 0;
  const sa = { az: 0, el: 0, e: 0 }, sb = { az: 0, el: 0, e: 0 };
  for (let i = 0; i < P.length; i++) {
    let bad = false;
    for (const dt of CHOREO.seenAt) {
      const t = P[i].at + dt;
      if (t >= gone[i] || bad) break;
      seenAt(Q[i], t, sa);
      for (let j = 0; j < i && !bad; j++) if (Q[j].a <= t && Q[j].g > t) { seenAt(Q[j], t, sb); if (sb.e <= CHOREO.farShare && Math.hypot(sa.az - sb.az, sa.el - sb.el) < SPREAD.gapDeg - 1e-6) bad = true; }
    }
    if (bad) gapSeen++;
  }
  const figs = {};
  for (const e of P) if (e.fig) figs[e.fig] = (figs[e.fig] || 0) + 1;
  const lone = P.filter(isLoneCard).length;
  return {
    id: String(level.id), targets: P.length, hit40: on40 / Math.max(1, P.length), barCorr, returning, back: returning ? back / returning : null,
    typeBack: returning ? typeBack / returning : null, step: step / Math.max(1, P.length - 1), gapOld, gapSeen,
    cards: lone / Math.max(1, P.length), barred: P.filter((e) => e.variant === 'barred').length / Math.max(1, lone), wild: P.filter((e) => e.variant === 'wild').length / Math.max(1, lone),
    flash: P.filter((e) => e.kind === 'flash').length, figs, motifs: new Set(S.phrases.map((p) => p.motif)).size, phrases: S.phrases.length,
  };
}

const pc = (v) => (v == null ? '-' : Math.round(v * 100) + ' %');
export function table(rows, withFigs) {
  const head = '| level | targets | hit40 | barCorr | phrases/motifs | returning | back | typeBack | step deg | gapOld | gapSeen | cards | barred | wild | flash |' + (withFigs ? ' figures |' : '');
  const out = [head, head.replace(/[^|]+/g, '---')];
  for (const r of rows) {
    const figs = withFigs ? ' ' + FIGURES.filter((f) => r.figs[f]).map((f) => f + ' ' + r.figs[f]).join(', ') + ' |' : '';
    out.push(`| ${r.id} | ${r.targets} | ${pc(r.hit40)} | ${r.barCorr.toFixed(2)} | ${r.phrases}/${r.motifs} | ${r.returning} | ${pc(r.back)} | ${pc(r.typeBack)} | ${r.step.toFixed(1)} | ${r.gapOld} | ${r.gapSeen} | ${pc(r.cards)} | ${pc(r.barred)} | ${pc(r.wild)} | ${r.flash} |` + figs);
  }
  return out.join('\n');
}

if (import.meta.url === new URL(process.argv[1], 'file://').href || process.argv[1].endsWith('choreo-stats.mjs')) {
  const arg = (k, d) => { const i = process.argv.indexOf('--' + k); return i > 0 ? process.argv[i + 1] : d; };
  const difficulty = arg('difficulty', 'easy');
  const dir = new URL(arg('levels', '../levels/'), import.meta.url);
  const files = readdirSync(dir).filter((f) => /^\d+\.json$/.test(f));
  const off = [], on = [];
  const sum = { off: {}, on: {} };
  for (const f of files) {
    const l = JSON.parse(readFileSync(new URL(f, dir), 'utf8'));
    for (const [name, list, knob] of [['off', off, 'off'], ['on', on, '1']]) {
      const plan = planToDeal({ level: l, mode: 'play', difficulty, id: String(l.id), choreo: knob }).plan;
      const r = choreoStats(l, plan, difficulty);
      list.push(r);
      for (const [k, v] of Object.entries(r)) if (typeof v === 'number') sum[name][k] = (sum[name][k] || 0) + v;
      if (name === 'on') for (const [k, v] of Object.entries(r.figs)) sum.on['fig:' + k] = (sum.on['fig:' + k] || 0) + v;
    }
  }
  const avg = (s, k) => s[k] / files.length;
  const foot = (s) => `mean over ${files.length}: hit40 ${pc(avg(s, 'hit40'))}, barCorr ${avg(s, 'barCorr').toFixed(2)}, back ${pc(s.back / files.length)}, typeBack ${pc(s.typeBack / files.length)}, step ${avg(s, 'step').toFixed(1)} deg, gapOld ${s.gapOld} and gapSeen ${s.gapSeen} targets of ${s.targets}, cards ${pc(avg(s, 'cards'))}, barred ${pc(avg(s, 'barred'))}, wild ${pc(avg(s, 'wild'))}`;
  const figLine = FIGURES.filter((f) => sum.on['fig:' + f]).map((f) => f + ' ' + sum.on['fig:' + f]).join(', ');
  const md = [`# Deep Cut pass 30, lane CHOREO: the numbers, difficulty ${difficulty}`, '', '## choreo=off (the pass 29 deal)', '', table(off, false), '', foot(sum.off), '',
    '## choreo=1 (the choreographer)', '', table(on, true), '', foot(sum.on), '', 'figures used in all: ' + figLine, ''].join('\n');
  const outF = arg('out', null);
  if (outF) writeFileSync(outF, md.replace(/\n/g, '\r\n'));
  console.log(foot(sum.off));
  console.log(foot(sum.on));
  console.log('figures ' + figLine);
}
