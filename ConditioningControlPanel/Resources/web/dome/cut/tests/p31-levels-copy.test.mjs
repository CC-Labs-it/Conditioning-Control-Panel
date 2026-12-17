// node --test dome/cut/tests/p31-levels-copy.test.mjs   pass 31, lane LEVELS: the words the sync lane gives the options
// menu (sync/screenFit.js FIT_COPY) follow the copy rules: lower case, no exclamation mark, no dash of any kind, and the
// thing named every time (never "it" or "its" in place of the video screen).
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { FIT_COPY } from '../sync/screenFit.js';

const strings = (o, out = []) => { for (const v of Object.values(o)) { if (typeof v === 'string') out.push(v); else if (v && typeof v === 'object') strings(v, out); } return out; };

test('every screen row word is lower case, names the thing, and has no exclamation mark or dash', () => {
  const all = strings(FIT_COPY);
  assert.ok(all.length >= 15);
  for (const s of all) {
    assert.equal(s, s.toLowerCase(), s);
    assert.ok(!/[!‐-―-]/.test(s), 'no dash or exclamation mark: ' + s);
    assert.ok(!/\b(it|its|it's)\b/i.test(s), 'names the thing: ' + s);
  }
});
