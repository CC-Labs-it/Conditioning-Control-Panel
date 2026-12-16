/* ui/recap/ask.js - the one optional question on the recap when a run ends (lane S, Christmas update 2026-12-16, item 7,
 * permanent; brief handoff-1216/tc-christmas/BRIEF.md). Players who never join Discord can still say what would bring
 * them back: one small line at the foot of the Next run panel, five tap answers, no text box, never a step to pass.
 *
 * Asked at most once per ended run, and never again on this save after three answers or three ignored times. A question
 * that shows counts as ignored until it is answered, so a closed tab or a reload counts too. The state lives in the save's
 * extras (`extras.endAsk`), beside the other once-per-save notes.
 *
 * The answer goes only to a host that said it counts it (`init.caps.endAnswer === true`, CONTRACT.md section 1 and 3.1),
 * as `end-answer {pick}` with a fixed id: no name, no account, no free text, nothing else about the run. Without that cap
 * (desktop CCP, the standalone, an older website, no host) the question never shows.
 *
 * COPY: DRAFT for the owner. */

/** The fixed answer ids, in the order they show. The website counts each as `tc_end_<pick>` (`[a-z0-9_]{1,32}`). */
export const END_ASK_PICKS = Object.freeze(['more_endings', 'more_toys', 'less_on_screen', 'shorter_run', 'its_good']);

export const END_ASK_COPY = Object.freeze({
  ask: 'One question, if you like. What would make you play again?',
  thanks: 'Thank you, that helps us decide what comes next.',
  picks: Object.freeze({
    more_endings: 'more endings',
    more_toys: 'more toys',
    less_on_screen: 'less on screen',
    shorter_run: 'a shorter run',
    its_good: 'nothing, it is good',
  }),
});

/** Three answers or three ignored times, then never again on this save. */
export const END_ASK_LIMIT = 3;
/** The thank you stays this long before the line folds away. */
export const END_ASK_THANKS_MS = 2200;

const count = (v) => (Number.isInteger(v) && v > 0 ? Math.min(v, 99) : 0);
const runId = (v) => (Number.isInteger(v) && v > 0 ? v : 0);

/** The stored state made safe: { run, got, answered, ignored } (run = the ended run it was last shown for, got = the run
 *  it was last answered in; runs are life.runs, which counts finished runs from 1). */
export function readAsk(raw) {
  const s = raw && typeof raw === 'object' ? raw : {};
  return { run: runId(s.run), got: runId(s.got), answered: count(s.answered), ignored: count(s.ignored) };
}

/** Is the question due on the recap of ended run `runNo`? */
export function askDue(raw, runNo) {
  const s = readAsk(raw);
  if (!runId(runNo) || s.run === runNo) return false;
  return s.answered < END_ASK_LIMIT && s.ignored < END_ASK_LIMIT;
}

/** The state once the question showed for run `runNo`: counted as ignored until an answer takes it back. */
export function askShown(raw, runNo) {
  const s = readAsk(raw);
  if (!runId(runNo) || s.run === runNo) return s;
  return { ...s, run: runNo, ignored: s.ignored + 1 };
}

/** The state after an answer on run `runNo`, or null when this run's question was not shown or is already answered. */
export function askAnswered(raw, runNo) {
  const s = readAsk(raw);
  if (!runId(runNo) || s.run !== runNo || s.got === runNo) return null;
  return { ...s, got: runNo, answered: s.answered + 1, ignored: Math.max(0, s.ignored - 1) };
}

/** The key the website counts a pick under, or null for anything off the list (mirrors cclabs-web lib/tc.ts). */
export const endAnswerKey = (pick) => (END_ASK_PICKS.includes(pick) ? `tc_end_${pick}` : null);

/**
 * The recap's hook (ui/recap/recap.js hooks.endAnswer), or null when the host cannot take the answer.
 * caps: init.caps; hosted: the bridge is live; send(type, fields): bridge.send; extras: the save's extras object;
 * save(): writes the save; runNo(): life.runs.
 */
export function endAnswerHook({ caps, hosted, send, extras, save = () => {}, runNo }) {
  if (!hosted || caps?.endAnswer !== true || !extras || typeof send !== 'function' || typeof runNo !== 'function') return null;
  return {
    due: () => askDue(extras.endAsk, runNo()),
    shown() { extras.endAsk = askShown(extras.endAsk, runNo()); save(); },
    answer(pick) {
      if (!END_ASK_PICKS.includes(pick)) return false;
      const next = askAnswered(extras.endAsk, runNo());
      if (!next) return false;
      extras.endAsk = next;
      save();
      send('end-answer', { pick });
      return true;
    },
  };
}

/**
 * Builds the question into `parent` (the recap's Next run panel), when it is due, and records that it showed.
 * calm(): gentle visuals or reduced motion (the fold becomes a plain fade). Answers the element, or null.
 */
export function mountAsk({ doc, parent, hook, calm = () => false }) {
  if (!parent || !hook?.due?.()) return null;
  const win = doc.defaultView;
  const box = doc.createElement('div');
  box.className = 'rr-ask';
  box.setAttribute('role', 'group');
  box.setAttribute('aria-label', END_ASK_COPY.ask);
  const q = doc.createElement('p');
  q.className = 'rr-askq';
  q.textContent = END_ASK_COPY.ask;
  const row = doc.createElement('div');
  row.className = 'rr-askrow';
  for (const pick of END_ASK_PICKS) {
    const b = doc.createElement('button');
    b.type = 'button';
    b.className = 'rr-askpick';
    b.dataset.pick = pick;
    b.textContent = END_ASK_COPY.picks[pick];
    b.addEventListener('click', (ev) => {
      if (ev?.isTrusted === false || box.dataset.done) return;   // only the player's own press
      if (!hook.answer(pick)) return;
      box.dataset.done = '1';
      thank();
    });
    row.append(b);
  }
  box.append(q, row);
  parent.append(box);
  hook.shown();

  function thank() {
    const t = doc.createElement('p');
    t.className = 'rr-askthanks';
    t.setAttribute('role', 'status');
    t.textContent = END_ASK_COPY.thanks;
    box.replaceChildren(t);
    if (!calm()) t.animate?.([{ opacity: 0 }, { opacity: 1 }], { duration: 320, easing: 'ease-out' });
    win?.setTimeout(fold, END_ASK_THANKS_MS);
  }
  function fold() {
    if (!box.isConnected) return;
    const gone = () => box.remove();
    if (calm() || !box.animate) {
      const a = box.animate?.([{ opacity: 1 }, { opacity: 0 }], { duration: 400, easing: 'ease-in', fill: 'forwards' });
      if (a) a.onfinish = gone; else gone();
      return;
    }
    const h = box.offsetHeight;
    box.style.overflow = 'hidden';
    box.animate([{ opacity: 1, height: h + 'px' }, { opacity: 0, height: '0px', marginTop: '0px', paddingTop: '0px' }], { duration: 420, easing: 'ease-in-out', fill: 'forwards' }).onfinish = gone;
  }
  return box;
}
