// 2026-12-01: a stray line comment in ui/expo/dome-effects.js swallowed a closing brace, the module stopped parsing
// and the whole Expo answered "could not open" on the beta, while every test stayed green (none imports that file).
// Every Expo module must at least parse as an ES module.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readdirSync, copyFileSync, mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

test('every ui/expo module parses', () => {
  const dir = fileURLToPath(new URL('../ui/expo/', import.meta.url));
  const tmp = mkdtempSync(join(tmpdir(), 'expo-parse-'));
  const broken = [];
  try {
    for (const name of readdirSync(dir).filter((n) => n.endsWith('.js'))) {
      const copy = join(tmp, name.replace(/\.js$/, '.mjs'));
      copyFileSync(join(dir, name), copy);
      const run = spawnSync(process.execPath, ['--check', copy], { encoding: 'utf8' });
      if (run.status !== 0) broken.push(name + ': ' + (run.stderr.split('\n').find((l) => /Error/.test(l)) || 'does not parse'));
    }
  } finally { rmSync(tmp, { recursive: true, force: true }); }
  assert.deepEqual(broken, []);
});
