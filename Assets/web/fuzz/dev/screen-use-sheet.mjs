// dev/screen-use-sheet.mjs - the contact sheet for dev/screen-use.mjs (lane D, handoff-1130/tc-playtest). DEV ONLY.
//   node dev/screen-use-sheet.mjs <folder holding data.json> <out html> [relative path from the html to that folder]
// One section per edition; one row per screen state; the phone sizes side by side (smallest first), each picture with
// its numbers under it. Plain static HTML, no script, no network.
import { readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';

const [dir, out, rel = 'shots'] = process.argv.slice(2);
const data = JSON.parse(readFileSync(join(dir, 'data.json'), 'utf8'));
const SET_ORDER = ['wk-375', 'cr-375', 'cr-360', 'wk-390', 'cr-390', 'cr-412', 'cr-430'];
const esc = (s) => String(s ?? '').replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
const STATE_WORDS = {
  start: 'Start, before the first tap', notice: 'The phone notice', 'first-taps': 'First taps', popup: 'The first card mid-run',
  pictures: 'The first picture screen arrives', 'mid-busy': 'MID, busy (32 rows, tapping)', 'shop-open': 'Shop open (MID)',
  'strip-open': 'A toy opened from the strip (MID)', 'late-hectic': 'LATE, hectic (tapping)', 'late-shop': 'Shop open (LATE)',
  door: 'Small: the locked tile\'s door card', ending: 'The ending', 'ending-later': 'The ending, 16 s later', 'expo-door': 'Full: the Expo door (llama wormhole)',
};
const word = (s) => STATE_WORDS[s] || (s.startsWith('toy-') ? 'New toy: ' + s.slice(4) : s.startsWith('chapter-') ? 'Chapter ' + s.slice(8) + ' begins' : s);

function cell(m) {
  if (!m) return '<td class="none">not reached</td>';
  const a = m.area, t = m.thumb, b = m.bands;
  const main = t.main ? `${t.main.right}/${t.main.left}` : 'none';
  const flag = (v, bad) => (bad ? `<b class="bad">${esc(v)}</b>` : esc(v));
  return `<td><a href="${esc(rel + '/' + m.file)}"><img loading="lazy" src="${esc(rel + '/' + m.file)}" alt="${esc(m.state)}"></a>
<dl>
<dt>open floor</dt><dd>${flag(a.empty + '%', a.empty > 60 || a.empty < 8)}</dd>
<dt>in use now</dt><dd>${a.useNow}%</dd>
<dt>controls</dt><dd>${t.n}, ${flag(t.under44 + ' under 44px', t.under44 > t.n / 2)}</dd>
<dt>too small for spot</dt><dd>${flag(t.underSpot ?? '-', (t.underSpot || 0) > 5)}</dd>
<dt>button reach R/L</dt><dd>${flag(main, main.includes('hard'))}</dd>
<dt>button / play area</dt><dd>${b.btnPctPlay}%</dd>
<dt>top chrome</dt><dd>${b.topChromePct}%</dd>
<dt>text under 12px</dt><dd>${flag(m.text.under12, m.text.under12 > 10)}${m.text.smallest ? ' (min ' + m.text.smallest + ')' : ''}</dd>
<dt>docked / tags</dt><dd>${m.hidden.docked.length} / ${m.hidden.tag.length}${m.hidden.pillsNeedScroll ? ', ' + m.hidden.pillsNeedScroll + ' pills off' : ''}</dd>
${m.sheet ? `<dt>shop sheet</dt><dd>${m.sheet.tilesSeen}/${m.sheet.tiles} tiles seen${m.sheet.offGlass ? ', <b class="bad">off the glass</b>' : ''}</dd>` : ''}
</dl></td>`;
}

let html = `<!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Phone Screen Survey</title>
<style>
:root{--bg:#f6f4ef;--ink:#1d1b22;--mute:#6b6774;--line:#d9d4ca;--bad:#b3261e;--card:#fff}
@media (prefers-color-scheme:dark){:root:not([data-theme="light"]){--bg:#17161b;--ink:#ece9f1;--mute:#9d98a8;--line:#34313b;--bad:#ff8a80;--card:#201f26}}
:root[data-theme="dark"]{--bg:#17161b;--ink:#ece9f1;--mute:#9d98a8;--line:#34313b;--bad:#ff8a80;--card:#201f26}
body{margin:0;background:var(--bg);color:var(--ink);font:14px/1.4 system-ui,sans-serif}
header{padding:16px;max-width:1100px}
h1{font-size:22px;margin:0 0 6px}h2{font-size:18px;margin:24px 16px 8px}
p{margin:4px 0;color:var(--mute)}
.wrap{overflow-x:auto;padding:0 16px 16px}
table{border-collapse:separate;border-spacing:8px 0}
th{position:sticky;left:0;background:var(--bg);text-align:left;vertical-align:top;min-width:130px;max-width:150px;padding:6px 4px;font-weight:600;z-index:1}
thead th{position:static;font-weight:600;color:var(--mute);font-size:12px}
td{vertical-align:top;background:var(--card);border:1px solid var(--line);border-radius:8px;padding:6px;width:200px}
td.none{color:var(--mute);text-align:center;font-size:12px}
img{width:200px;height:auto;display:block;border-radius:4px}
dl{display:grid;grid-template-columns:auto auto;gap:0 6px;margin:6px 0 0;font-size:11.5px}
dt{color:var(--mute)}dd{margin:0;text-align:right;font-variant-numeric:tabular-nums}
.bad{color:var(--bad)}
tr{height:1px}
</style></head><body>
<header><h1>Phone screen survey: how the screen is spent</h1>
<p>Route ${esc(data.route)}, the real game on a stepped clock, real Scrolller pictures, ${esc(data.at.slice(0, 16).replace('T', ' '))} UTC. wk = WebKit (iPhone), cr = Chrome. Sizes in CSS px. Tap a picture for the full size.</p>
<p>Open floor = backdrop showing with nothing standing on it. In use now = controls a finger can reach, text, and pictures. Button reach = the main button's thumb zone for the right / left hand (easy within 65 mm of the thumb's base, stretch within 85, hard beyond). Too small for spot = controls under the size people need at that place on the glass (7 mm centre, 9 sides, 11 top and bottom, 12 corners). Red = worth a look.</p></header>`;

for (const ed of ['small', 'full']) {
  const sets = SET_ORDER.filter((s) => data.sets[`${s}-${ed}`]);
  if (!sets.length) continue;
  const order = [];
  for (const s of sets) for (const m of data.sets[`${s}-${ed}`].shots) if (!order.includes(m.state)) order.push(m.state);
  const ref = data.sets[`wk-390-${ed}`] || data.sets[`${sets[0]}-${ed}`];
  order.sort((a, b) => { const ia = ref.shots.findIndex((m) => m.state === a), ib = ref.shots.findIndex((m) => m.state === b); return (ia < 0 ? 99 : ia) - (ib < 0 ? 99 : ib); });
  html += `<h2>${ed === 'small' ? 'Small edition' : 'Full edition'}</h2><div class="wrap"><table><thead><tr><th></th>${sets.map((s) => `<th>${esc(s)} ${data.sets[`${s}-${ed}`].W}x${data.sets[`${s}-${ed}`].H}<br>${esc(data.sets[`${s}-${ed}`].label)}</th>`).join('')}</tr></thead><tbody>`;
  for (const st of order) {
    const ms = sets.map((s) => data.sets[`${s}-${ed}`].shots.find((m) => m.state === st));
    const note = (ms.find(Boolean) || {}).note || '';
    html += `<tr><th>${esc(word(st))}<p>${esc(note)}</p></th>${ms.map(cell).join('')}</tr>`;
  }
  html += '</tbody></table></div>';
}
html += '</body></html>\n';
writeFileSync(out, html);
console.log('wrote ' + out);
