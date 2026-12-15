import { defineConfig, devices } from '@playwright/test';
import os from 'node:os';
import path from 'node:path';

const environment = process.env.PLAYWRIGHT_ENV;
if (environment !== 'dev' && environment !== 'test') {
  throw new Error('PLAYWRIGHT_ENV must be dev or test for authenticated browser validation.');
}

const baseURL = process.env.BASE_URL || `https://${environment}.recruiterreply.com`;
const expectedOrigin = `https://${environment}.recruiterreply.com`;
if (new URL(baseURL).origin !== expectedOrigin || new URL(baseURL).pathname !== '/') {
  throw new Error(`Authenticated validation BASE_URL must be exactly ${expectedOrigin}.`);
}
const authDirectory = process.env.PLAYWRIGHT_AUTH_DIR ||
  path.join(os.tmpdir(), `recruiterreply-playwright-${environment}`);
const storageStates = {
  baseline: path.join(authDirectory, 'storage-state.json'),
  successfulLogout: path.join(authDirectory, 'successful-logout-storage-state.json'),
  failedLogout: path.join(authDirectory, 'failed-logout-storage-state.json'),
} as const;
const storageState = storageStates.baseline;

export default defineConfig({
  testDir: './tests/e2e/authenticated',
  fullyParallel: false,
  forbidOnly: true,
  retries: process.env.CI ? 1 : 0,
  workers: 1,
  // The JSON report feeds per-journey acceptance outcomes. Traces, screenshots
  // and video stay off, so it holds titles and statuses, not page content.
  reporter: process.env.CI
    ? [
        ['line'],
        ['html', { outputFolder: 'playwright-auth-report', open: 'never' }],
        ['json', { outputFile: process.env.PLAYWRIGHT_JSON_OUTPUT_FILE || 'playwright-auth-results.json' }],
      ]
    : 'list',
  use: {
    ...devices['Desktop Chrome'],
    baseURL,
    storageState,
    trace: 'off',
    screenshot: 'off',
    video: 'off',
  },
  projects: [
    {
      name: `${environment}-auth-setup`,
      testMatch: /.*\.setup\.ts/,
      // The setup project creates the file used by dependent projects. An
      // empty state object prevents the top-level file path from being read
      // before the setup test can authenticate.
      use: { ...devices['Desktop Chrome'], baseURL, storageState: { cookies: [], origins: [] } },
    },
    {
      name: `${environment}-authenticated`,
      testMatch: /.*\.spec\.ts/,
      dependencies: [`${environment}-auth-setup`],
    },
    {
      name: `${environment}-identity-after`,
      testMatch: /identity-after\.check\.ts/,
      dependencies: [`${environment}-authenticated`],
    },
  ],
});

export { authDirectory, baseURL, environment, storageState, storageStates };
