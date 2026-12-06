import { PRIZES, prizeFor, prizePay } from '../../../sim/dispenser-rewards.js';
import { dispenserEffects } from './dispenser-effects.js';
import { dispenserState, dispenserStep, dispense, catchPrize } from '../../../sim/arcade.js';
import { catchWindowFor, dropsFor, secondState, dropSecond, stepSecond, catchSecond } from './dispenser-model.js';
import { gameRank } from './game-rank.js';
import { createDispenserArt } from './dispenser-art.js';
import { sfx } from '../basics/fx.js';
import { autopilot } from './autopilot.js';  // prestige hook: Autopilot (idle_6)
import { timedPhone, playLatch, phoneTag, phoneFit, phoneToyCss } from '../phone-toy.js';  // phone cockpit
import { PHONE_SHELL } from '../../perf.js';
import { toyPaceFor, toyWaitMs, finishPace, finishMs, showCapMs } from '../../cockpit-rules.js';   // feedback round 1, item 7; round 2, items A and B

const CSS = `
.prize-machine{position:relative;width:164px;height:260px;color:var(--ink);font:600 12px/1.2 var(--font,system-ui);text-align:center;user-select:none}
.prize-machine canvas{width:164px;height:260px;display:block;pointer-events:none}
.prize-crank,.prize-bubble{position:absolute;border:0;background:transparent;cursor:pointer;padding:0;touch-action:manipulation}
.prize-crank{left:42px;top:139px;width:80px;height:48px}
.prize-bubble{left:59px;top:183px;width:46px;height:46px}
.prize-crank:focus-visible,.prize-bubble:focus-visible{outline:2px solid var(--ink);border-radius:50%}
.prize-crank:disabled,.prize-bubble:disabled{cursor:default}.prize-bubble[hidden]{display:none}
.prize-note{position:absolute;bottom:0;left:0;right:0;min-height:18px;font-variant-numeric:tabular-nums}
.prize-catch{position:absolute;top:236px;height:3px;left:30px;width:104px;background:var(--niche);transform-origin:left;border-radius:3px}
.prize-bubble2{position:absolute;left:114px;top:190px;width:36px;height:36px;padding:0;border:2px solid #fff8;border-radius:50%;cursor:pointer;touch-action:manipulation;
  background:radial-gradient(circle at 35% 30%,var(--pa,#ffb2ce) 0 18%,var(--pc,#ff4975) 55%,#0006 100%);box-shadow:0 2px 4px #0006}
.prize-bubble2[hidden],.prize-catch2[hidden]{display:none}.prize-bubble2:disabled{cursor:default}
.prize-bubble2:focus-visible{outline:2px solid var(--ink)}
.prize-catch2{position:absolute;top:229px;left:114px;width:36px;height:3px;background:var(--niche);transform-origin:left;border-radius:3px}
.prize-crank-word{position:absolute;left:50%;top:50%;transform:translate(-50%,-50%);padding:3px 10px;border:2px solid #2b1e28;border-bottom-width:4px;border-radius:9px;background:#ffcd6e;color:#342234;font:800 17px var(--font,system-ui);pointer-events:none;white-space:nowrap}
body.phone-cockpit .dk[data-phone-state] .prize-machine:not([data-phase=ready]) .prize-crank-word{display:none}
body.phone-cockpit .dk[data-phone-state=prop] .prize-note{visibility:hidden}
`;

/** Phone cockpit: the Prize Dispenser is timed. Ready when the crank turns; the ring fills through the machine's own
 *  cooldown. machine() answers the saved machine (sim/arcade.js), total() the cooldown it was set with. */
export const dispenserPhone = (machine, total) => timedPhone({ aspect: 164 / 260, minW: 90,
  ready: () => machine()?.phase === 'ready',
  progress: () => { const m = machine(); return m?.phase === 'cooldown' ? 1 - m.cooldown / Math.max(1, total()) : 0; } });

export function mountDispenser(ctx) {
  ctx.css(CSS); phoneToyCss(ctx);
  const effects = dispenserEffects(ctx);
  let s = null, second = null, inPlay = false;
  /* Timed on a phone: ready when the crank turns; the ring fills through the machine's own cooldown. */
  const phone = dispenserPhone(() => s, () => previousCooldown);
  /* One play = a crank, its capsules caught or gone, and the prize show played out. */
  const fp = finishPace(PHONE_SHELL);   // feedback round 2, item A: the phone's machine leaves sooner once its prize is in
  const latch = playLatch({ played: phone.played, show: () => effects.active, settleMs: finishMs(900, fp), showCapMs: showCapMs(fp) });
  const dock = ctx.dock({ title: 'Prize Dispenser', edge: 'left', width: 164, reserveHeight: 270, phone: phone.phone, onMin(hidden) { if(hidden) effects.clear(); } });
  const root = ctx.el('section', '', null, dock); root.dataset.dockSurface = ''; root.className = 'prize-machine'; root.dataset.arcade = 'dispenser';
  const add = (tag, cls, text, host = root) => { const el = ctx.el(tag, '', text, host); el.className = cls; return el; };
  const canvas = add('canvas', 'prize-art'); canvas.width = 328; canvas.height = 520;
  const crank = add('button', 'prize-crank ph-hit'); crank.type = 'button';
  ctx.el('span', '', 'Crank', crank).className = 'prize-crank-word ph-only';   // phone cockpit: the control on the machine (draft word) crank.setAttribute('aria-label', 'Turn crank');
  const bubble = add('button', 'prize-bubble ph-hit'); bubble.type = 'button'; bubble.setAttribute('aria-label', 'Catch prize bubble');
  const meter = add('div', 'prize-catch');
  // Double Drop (rank 2): the second capsule, its own bubble and its own catch bar.
  const bubble2 = add('button', 'prize-bubble2 ph-hit'); bubble2.type = 'button'; bubble2.hidden = true;
  const meter2 = add('div', 'prize-catch2'); meter2.hidden = true;
  const note = add('div', 'prize-note'); note.setAttribute('role', 'status');
  s = dispenserState(ctx.store.get('machine')); ctx.store.set('machine', s);
  second = secondState(ctx.store.get('second')); ctx.store.set('second', second);
  inPlay = s.phase !== 'ready' && s.phase !== 'cooldown';
  // Journey upgrades, read live: rank 1 Wide Catch, rank 2 Double Drop.
  const rank = () => gameRank(ctx.state, 'dispenser');
  const catchMs = () => catchWindowFor(rank());
  let secondShown = false;
  const art = createDispenserArt(ctx, canvas);
  let clock = ctx.state.clock, message = '', last = '';
  const enabled = (id) => ctx.has(id) && ctx.switches.isOn(id);
  const specialty = () => ctx.state.store.journey?.specs?.spec_dispenser;
  const pace = toyPaceFor('dispenser', PHONE_SHELL);   // feedback round 1, item 7 and round 2, item B: the phone's cranks come round less often
  const cooldown = () => toyWaitMs((enabled('dispenser_faster') ? 15000 : enabled('dispenser_fast') ? 22000 : 30000) * (specialty() === 'frequent' ? .8 : 1), pace);
  let previousCooldown = cooldown();
  const auto = autopilot(ctx, { dueMs: toyWaitMs(30000, pace) });  // prestige hook: Autopilot (idle_6), a crank left unturned
  const MEAN = Object.values(PRIZES).reduce((m, p) => m + p.weight * p.multiplier, 0) / Object.values(PRIZES).reduce((m, p) => m + p.weight, 0);
  const refillUpgrade = () => {
    root.title = specialty() === 'jackpot'
      ? 'Red: Flashes 46%, 1x. Cyan: Subliminals 45%, 1x. Purple: Mind Drain 8%, 4x. Gold: Jackpot 1%, 30x.'
      : 'Red: Flashes 45%, 1x. Cyan: Subliminals 45%, 1x. Purple: Mind Drain 8%, 4x. Gold: Jackpot 2%, 10x.';
    const next = cooldown();
    if (next < previousCooldown) s.cooldown *= next / previousCooldown;
    previousCooldown = next;
    draw();
  };
  function draw() {
    root.dataset.phase = s.phase; root.dataset.prize = s.prize;
    bubble.setAttribute('aria-label', `Catch ${prizeFor(s.prize).label} prize`);
    dock.dock?.setReady(s.phase === 'ready' || s.phase === 'catch', s.phase === 'catch' ? 'Catch the prize' : 'Crank ready');
    crank.disabled = !art.ready || ctx.paused || s.phase !== 'ready';
    bubble.hidden = !['drop', 'catch', 'dissolve'].includes(s.phase);
    bubble.disabled = ctx.paused || s.phase !== 'catch';
    bubble.style.opacity = s.phase === 'dissolve' ? String(s.left / 650) : '1';
    if (!phoneTag(dock)) art.draw(s);   // folded to a tag on a phone: nothing to see, the machine still runs
    meter.hidden = s.phase !== 'catch'; meter.style.transform = `scaleX(${Math.max(0, Math.min(1, s.left / catchMs()))})`;
    const show2 = second.phase === 'catch' || second.phase === 'dissolve';
    bubble2.hidden = !show2;
    bubble2.disabled = ctx.paused || second.phase !== 'catch';
    bubble2.style.opacity = second.phase === 'dissolve' ? String(second.left / 650) : '1';
    bubble2.style.setProperty('--pc', prizeFor(second.prize).color); bubble2.style.setProperty('--pa', prizeFor(second.prize).accent);
    bubble2.setAttribute('aria-label', `Catch the second prize, ${prizeFor(second.prize).label}`);
    if (show2 && !secondShown && second.phase === 'catch' && !ctx.reduced) ctx.anim(bubble2, ctx.gentle ? [{ opacity: 0 }, { opacity: 1 }] : [{ transform: 'translateY(-14px) scale(.6)' }, { transform: 'translateY(2px) scale(1.06)', offset: .7 }, { transform: 'none' }], { duration: ctx.gentle ? 500 : 260, easing: 'ease-out' });
    secondShown = show2;
    meter2.hidden = second.phase !== 'catch'; meter2.style.transform = `scaleX(${Math.max(0, Math.min(1, second.left / catchMs()))})`;
    if (second.phase === 'catch' && s.phase !== 'catch') dock.dock?.setReady(true, 'Catch the prize');
    const text = s.phase === 'ready' ? 'Turn the crank' : s.phase === 'drop' ? (dropsFor(rank()) > 1 || second.phase === 'drop' ? 'Here they come' : 'Here it comes') : s.phase === 'catch' ? `Catch ${prizeFor(s.prize).label}` :
      second.phase === 'catch' ? `Catch ${prizeFor(second.prize).label} too` :
      s.phase === 'dissolve' ? 'Gone in a puff.' : `${message || 'Try the next one.'}  ${Math.ceil(s.cooldown / 1000)}s`;
    if (text !== last) { note.textContent = text; last = text; }
  }
  crank.addEventListener('click', () => {
    if (ctx.paused || !art.ready || !dispense(s, cooldown(), ctx.rng)) return;
    auto.reset();
    if (specialty() === 'jackpot' && s.prize === 'gold' && ctx.rng() < .5) s.prize = 'red';
    // Double Drop: a second capsule with its own roll at the same odds, and its own catch.
    if (dropsFor(rank()) > 1 && dropSecond(second, ctx.rng) && specialty() === 'jackpot' && second.prize === 'gold' && ctx.rng() < .5) second.prize = 'red';
    art.start(); inPlay = true;
    if (ctx.has('sound') && ctx.switches.isOn('sound')) ctx.audio.play('assets/arcade/dispenser/dispenser-crank.mp3', { bus: 'sfx', gain: .16 });
    message = '';


    draw();
  });
  bubble.addEventListener('click', () => {
    if (ctx.paused || !catchPrize(s)) return;
    const r = bubble.getBoundingClientRect(), rates = ctx.rates();
    const got = ctx.pay(prizePay(s.prize, rates) * (specialty() === 'jackpot' && s.prize === 'gold' ? 3 : 1), 'dispenser', { x: r.left + r.width / 2, y: r.top });
    art.catch();
    ctx.emit('sticker', { key: 'catch' });   // Sticker Book: Caught It
    if(dock.dock.visible) effects.start(s.prize,r);
    message = `${prizeFor(s.prize).label} +${ctx.fmt(got)} ${ctx.brand.currency}`;
    sfx(ctx, 'pop/Pop.mp3', .13);
    draw();
  });
  bubble2.addEventListener('click', () => {
    if (ctx.paused || !catchSecond(second)) return;
    const r = bubble2.getBoundingClientRect(), rates = ctx.rates();
    const got = ctx.pay(prizePay(second.prize, rates) * (specialty() === 'jackpot' && second.prize === 'gold' ? 3 : 1), 'dispenser', { x: r.left + r.width / 2, y: r.top });
    if (dock.dock.visible) effects.start(second.prize, r);
    message = `${prizeFor(second.prize).label} +${ctx.fmt(got)} ${ctx.brand.currency}`;
    sfx(ctx, 'pop/Pop.mp3', .13);
    draw();
  });
  ctx.frame(() => {

    const now = ctx.state.clock, step = now - clock; dispenserStep(s, step, catchMs()); stepSecond(second, step, catchMs()); clock = now;
    if (auto.step(step, s.phase === 'ready')) {  // prestige hook: Autopilot (idle_6): half the average prize, the machine stays ready
      const r = root.getBoundingClientRect();
      ctx.pay(prizePay('red', ctx.rates()) * MEAN * auto.share * dropsFor(rank()), 'dispenser', { x: r.left + r.width / 2, y: r.top });  // the number flies to the counter
    }
    if (inPlay && (s.phase === 'cooldown' || s.phase === 'ready') && second.phase === 'idle') { inPlay = false; latch.arm(now); }
    latch.step(now);
    effects.draw(); draw();
  });
  phoneFit(ctx, dock, root, 164, { setWidth: false });
  ctx.on('pause', draw); ctx.on('resume', draw); ctx.on('suspend', draw);
  ctx.on('buy', refillUpgrade); ctx.on('switch', refillUpgrade);
  refillUpgrade();
  ctx.cleanup(() => dock.dock?.setReady(false));
  return {};
}
