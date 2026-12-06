/* Round seven (owner 2026-11-29 on his iPhone: "We go back to multiple bouncing buttons", and the multi belongs on the
 * tile, not on the card): the phone cockpit draws its cap of Bouncing Button copies again, each paying its share of the
 * rest with its own rally, and nothing that flies wears a badge there (the owned count moves to the power-up tile, the
 * rally shows only as the pop's tag). Off the cockpit everything stays as it was. */
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import * as Ed from '../ui/edition.js';
import * as E from '../sim/economy.js';
import { PHONE_CAPS } from '../data/editions.js';
import { capPlan, markStandIn } from '../ui/phone-caps.js';
import { createLife } from '../sim/save.js';
import { createEngine } from '../ui/engine.js';

const small = Ed.readEdition({ caps: { edition: 'small', platform: 'web' } }, { hostname: 'tc.cclabs.app', hosted: true });
const ui = () => ({ doc: {}, buttonFor: () => ({}), layer: () => ({}) });
const strays = (n) => { const s = E.createRun({ ed: small }); E.grant(s, 'tunnel'); E.grant(s, 'stray'); s.owned.stray = n; E.recalc(s); return s; };
const engineOf = (run) => createEngine({ run, life: createLife(), ui: ui(), registry: {}, prestigeRegistry: {} });
const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');

test('the cockpit draws the phone cap of copies again, not one', () => {
  const basics = src('../ui/unlocks/basics.js');
  assert.doesNotMatch(basics, /Math\.min\(1, caps\.bouncingButtons\)/);
  assert.match(basics, /capPlan\(n, caps \? caps\.bouncingButtons : undefined\)/);
  assert.deepEqual(capPlan(12, PHONE_CAPS.bouncingButtons), { drawn: 12, times: 1 }, 'round ten: twelve owned, twelve drawn');
  assert.deepEqual(capPlan(12, 4), { drawn: 4, times: 3 }, 'the stand-in rule at a lower cap: four drawn, three each');
});

test('four drawn copies standing for twelve pay what twelve pay, each with its own rally, the pop exactly the hit', () => {
  const plan = capPlan(12, 4);   // the stand-in rule, kept for a lower cap
  const rallies = [1.25, 2, 3, 4];   // each drawn copy carries its own
  const twelve = strays(12), four = strays(12);
  const a = engineOf(twelve), b = engineOf(four);
  assert.equal(a.rates().rally, 4, 'the plain shop rally: x4 with twelve copies');
  const a0 = twelve.total, b0 = four.total;
  for (const m of rallies) {
    let ag = 0, ao = {};
    for (let k = 0; k < plan.times; k++) ag += a.wallHit({ x: 0, y: 0, multi: m, out: ao });
    const before = four.total, out = {};
    const pop = b.wallHit({ x: 0, y: 0, times: plan.times, multi: m, out });
    assert.ok(Math.abs(pop - (four.total - before)) <= 1e-12 * pop, `the number on the pop is what that hit paid: ${pop} vs ${four.total - before} (float sum)`);
    assert.ok(Math.abs(pop - ag) < 1e-9 * ag, `x${m}: one drawn hit ${pop} = three copies' hits ${ag}`);
    assert.equal(out.ratio, ao.ratio, 'the tag reads the same ratio a single copy would');
  }
  assert.ok(Math.abs((four.total - b0) - (twelve.total - a0)) < 1e-9 * (twelve.total - a0), 'the shares add up to twelve');
});

test('on the cockpit nothing that flies wears a badge; off it, as before', () => {
  const basics = src('../ui/unlocks/basics.js'), eyes = src('../ui/unlocks/routes/eyes.js');
  assert.match(basics, /markStandIn\(list\[0\]\?\.el, \{ owned: n, drawn: plan\.drawn, first: !onCockpit\(ctx\) \}\)/, 'copies: no owned count on the cockpit');
  assert.match(basics, /badge\.show\(onCockpit\(ctx\) \? 1 : rallyRatio\(rt, rally\)/, 'copies: no rally badge on the cockpit (x1 shows nothing)');
  assert.match(eyes, /first: s\.first && !s\.cockpit/, 'bouncing words: no owned count on the cockpit');
  assert.match(eyes, /cockpit: !!ctx\.world\?\.ownerDocument\?\.body\?\.classList\?\.contains\('phone-cockpit'\)/);
  const el = { dataset: { standsFor: '×12' } };
  markStandIn(el, { owned: 12, drawn: 4, first: false });
  assert.equal(el.dataset.standsFor, undefined, 'a cockpit copy loses the count');
  markStandIn(el, { owned: 12, drawn: 4, first: true });
  assert.equal(el.dataset.standsFor, '×12', 'off the cockpit the first copy still wears it');
});
