import { test, expect } from '@playwright/test';
import { spawnSync } from 'node:child_process';
import { resolve } from 'node:path';

// Existing Playwright CI discovers this spec after installing frontend dependencies.
// Run the same offline Node harness, rather than duplicating its auth assertions.
test('hosted auth starts do not count as completed login or signup', () => {
  const root = resolve(__dirname, '../..');
  const result = spawnSync(process.execPath, [
    '--test',
    resolve(root, 'frontend/src/components/auth/authFunnel.test.cjs'),
  ], { cwd: root, encoding: 'utf8', timeout: 15_000 });

  expect(result.error, 'Offline auth funnel harness must start and finish').toBeUndefined();
  expect(result.status, result.stdout + result.stderr).toBe(0);
});
