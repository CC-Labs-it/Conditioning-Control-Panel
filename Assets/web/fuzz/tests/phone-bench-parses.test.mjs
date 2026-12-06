// The phone bench page has no test that loads it, so a syntax slip in one of its modules kills the whole page silently
// (round five shipped bench.js with a line comment that swallowed the end of a handler: no run list at all). Every
// module under dev/phone-bench is syntax checked here, as an ES module.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readdirSync, readFileSync } from 'node:fs';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import { join } from 'node:path';

const DIR = fileURLToPath(new URL('../dev/phone-bench/', import.meta.url));

test('every phone bench module parses as an ES module', () => {
  const files = readdirSync(DIR).filter((f) => f.endsWith('.js'));
  assert.ok(files.includes('bench.js') && files.includes('zero.js'));
  for (const f of files) {
    const r = spawnSync(process.execPath, ['--check', '--input-type=module'], { input: readFileSync(join(DIR, f)), encoding: 'utf8' });
    assert.equal(r.status, 0, `${f} does not parse: ${r.stderr}`);
  }
});
