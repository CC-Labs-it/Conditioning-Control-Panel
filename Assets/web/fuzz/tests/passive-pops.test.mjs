/* Passive pops (owner 2026-11-29): faint "+x" from what earns on its own. The number is true (a row's own share of the
 * live per-second pay, banked between pops, so the pops add up to what was paid), the screen is capped, and they exist
 * only where the tap pops do. */
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import * as E from '../sim/economy.js';
import { PASSIVE_POP, passiveRates, createPassiveScheduler, popRng, objectRect } from '../ui/passive-pops.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8').split('\r\n').join('\n');
/** A late plain run with several per-second rows. */
function late() {
  const s = E.createRun();
  for (const id of ['ticker', 'banner', 'glossy', 'overlay', 'takeover', 'wallpaper', 'tunnel']) E.grant(s, id);
  E.recalc(s);
  return s;
}

test('each row pops its own per-second pay: the shares are the rows as recalc adds them, and they make the whole rate', () => {
  const s = late(), own = E.fpsByItem(s);
  const sum = Object.values(own).reduce((a, b) => a + b, 0);
  assert.ok(Math.abs(sum - s.base.fps) < 1e-9, `${sum} = base.fps ${s.base.fps}`);
  assert.ok(!('stray' in own) && !('fpsv' in own), 'a row with no fps of its own never pops');
  const r = E.rates(s), live = passiveRates(s, r.fps, 1.5);
  const total = Object.values(live).reduce((a, b) => a + b, 0);
  assert.ok(Math.abs(total - r.fps * 1.5) < 1e-9 * total, 'the rows share the live rate, pace included');
  assert.ok(live.tunnel > live.ticker, 'never split evenly: a dear row pops more than a cheap one');
  assert.deepEqual(passiveRates(E.createRun(), 0), {}, 'no per-second pay, no pops');
});

test('over a minute the pops from every row add up to what the per-second pay paid', () => {
  const s = late(), sched = createPassiveScheduler({ gap: PASSIVE_POP.gapDesk, rng: popRng(3) });
  const paid0 = s.sources.fps || 0;
  let popped = 0;
  const per = {};
  for (let t = 0; t < 60000; t += PASSIVE_POP.tickMs) {
    E.tick(s, PASSIVE_POP.tickMs);
    sched.accrue(PASSIVE_POP.tickMs, passiveRates(s, E.rates(s).fps, s.pace), s.clock);
    const p = sched.next(s.clock);
    if (p) { popped += p.amount; per[p.id] = (per[p.id] || 0) + p.amount; }
  }
  const banked = Object.keys(E.fpsByItem(s)).reduce((a, id) => a + sched.bank(id), 0);
  const paid = (s.sources.fps || 0) - paid0;
  assert.ok(Math.abs(popped + banked - paid) < 1e-9 * paid, `popped ${popped} + still banked ${banked} = paid ${paid}`);
  assert.ok(popped > paid * 0.6, 'most of it has popped within the minute');
  assert.ok(Object.keys(per).length >= 5, 'several rows took turns');
});

test('the caps: one pop at a time, at most one a second on a desktop and one per 1.5 s on the phone, each row every 5-9 s', () => {
  for (const gap of [PASSIVE_POP.gapDesk, PASSIVE_POP.gapPhone]) {
    const sched = createPassiveScheduler({ gap, rng: popRng(9) });
    const rates = Object.fromEntries(Array.from({ length: 20 }, (_, i) => ['r' + i, 1000]));
    const times = [], byId = {};
    for (let now = 0; now <= 120000; now += PASSIVE_POP.tickMs) {
      sched.accrue(PASSIVE_POP.tickMs, rates, now);
      const p = sched.next(now);
      if (p) { times.push(now); (byId[p.id] ||= []).push(now); }
      assert.equal(sched.next(now), null, 'never two in the same frame');
    }
    for (let i = 1; i < times.length; i++) assert.ok(times[i] - times[i - 1] >= gap, `gap ${times[i] - times[i - 1]} >= ${gap}`);
    assert.ok(times.length <= 120000 / gap + 1, `${times.length} pops in two minutes`);
    for (const ts of Object.values(byId)) for (let i = 1; i < ts.length; i++) assert.ok(ts[i] - ts[i - 1] >= PASSIVE_POP.everyMin, 'a row waits its own interval');
  }
  const few = createPassiveScheduler({ gap: 0, rng: popRng(2) }), seen = [];
  for (let now = 0; now <= 60000; now += 250) { few.accrue(250, { a: 50 }, now); const p = few.next(now); if (p) seen.push(now); }
  for (let i = 1; i < seen.length; i++) assert.ok(seen[i] - seen[i - 1] >= PASSIVE_POP.everyMin - 250 && seen[i] - seen[i - 1] <= PASSIVE_POP.everyMax + 250, `${seen[i] - seen[i - 1]} ms`);
});

test('a row that cannot show (folded, docked, under a sheet, off screen) keeps its bank for its next pop', () => {
  const sched = createPassiveScheduler({ gap: 0, rng: popRng(4) });
  let now = 0, hidden = true, got = null;
  for (; now <= 30000 && !got; now += 250) { sched.accrue(250, { a: 10 }, now); got = sched.next(now, () => !hidden); if (now === 20000) hidden = false; }
  assert.ok(got, 'it pops once it shows');
  assert.ok(Math.abs(got.amount - 10 * (now / 1000)) < 1e-9, `everything since the start: ${got.amount}`);
});

test('the switch and the look: mounted only by Floating Numbers, the tap pop element, faint, small, short, never tappable', () => {
  const look = src('../ui/unlocks/basics/look.js'), app = src('../ui/app.js'), css = src('../styles.css');
  assert.match(look, /float: \{\n    mount\(ctx\) \{[\s\S]*?mountPassivePops\(ctx\);[\s\S]*?return \{\};/);
  for (const f of ['ui/unlocks/basics.js', 'ui/context.js', 'ui/app.js', 'ui/engine.js']) assert.doesNotMatch(src('../' + f), /mountPassivePops/, f);
  assert.match(app, /const o = look\?\.opacity \?\? 1, rise = look\?\.rise \?\? 30;/, 'a tap pop is as it was');
  assert.match(app, /duration: look\?\.ms \?\? 750/);
  assert.match(css, /\.fl \{[^}]*pointer-events: none;/);
  assert.ok(PASSIVE_POP.opacity > 0.25 && PASSIVE_POP.opacity < 0.4, 'about a third');
  assert.ok(PASSIVE_POP.scale < 1 && PASSIVE_POP.rise < 30 && PASSIVE_POP.ms <= 750);
  const mod = src('../ui/passive-pops.js');
  assert.doesNotMatch(mod, /iterations|requestAnimationFrame|ctx\.frame\(/, 'one-shot, no per-frame work');
  assert.match(mod, /if \(ctx\.paused \|\| doc\.hidden \|\| covered\(doc\)\) return;/);
});

test('an object: its open dock window or its largest own element, never a chip, a folded or docked window, or a page-wide effect', () => {
  const rect = (x, y, w, h) => ({ left: x, top: y, width: w, height: h, right: x + w, bottom: y + h });
  const mk = (r, { cls = [], dock = null, phoneState } = {}) => ({ classList: { contains: (c) => cls.includes(c) }, style: {}, dataset: {},
    closest: (q) => (q === '.dk' ? dock : q === '.dk-chip' ? (cls.includes('dk-chip') ? {} : null) : null), getAttribute: () => null, getBoundingClientRect: () => r, _r: r });
  const view = { w: 400, h: 800 };
  const doc = (els) => ({ querySelectorAll: () => els });
  const chip = mk(rect(0, 700, 60, 40), { cls: ['dk-chip'] });
  const page = mk(rect(0, 0, 400, 800));
  const small = mk(rect(10, 10, 40, 20)), big = mk(rect(100, 100, 120, 60));
  assert.equal(objectRect(doc([chip, page]), 'x', view), null);
  assert.equal(objectRect(doc([small, big, chip]), 'x', view).width, 120);
  const folded = { classList: { contains: () => false }, getAttribute: () => null, dataset: { phoneState: 'tag' } };
  assert.equal(objectRect(doc([mk(rect(50, 50, 100, 80), { dock: folded })]), 'x', view), null, 'folded to its tag');
});
