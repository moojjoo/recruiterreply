import { defineConfig, devices } from '@playwright/test';

// Fixed, local-only target. No deployed Dev/Production base URL, live credentials,
// service worker, or pre-existing server. API requests are mocked in the specs.
const origin = 'http://127.0.0.1:4187';
export default defineConfig({
  testDir: './tests/support-pilot',
  testMatch: 'support-pilot.spec.ts',
  workers: 1,
  retries: 0,
  reporter: 'list',
  use: {
    ...devices['Desktop Chrome'],
    baseURL: origin,
    serviceWorkers: 'block',
    trace: 'off',
  },
  projects: [{ name: 'chromium' }],
  webServer: {
    command: 'npm --prefix frontend run preview -- --host 127.0.0.1 --port 4187 --strictPort',
    url: origin,
    reuseExistingServer: false,
  },
});
