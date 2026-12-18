import { defineConfig } from '@playwright/test';

const baseURL = 'http://127.0.0.1:5173';

export default defineConfig({
  testDir: '.',
  forbidOnly: true,
  retries: 0,
  reporter: [['list'], ['json']],
  use: { baseURL, browserName: 'chromium', serviceWorkers: 'block' },
  webServer: {
    command: 'npm --prefix ../../frontend run preview -- --host 127.0.0.1 --port 5173 --strictPort',
    url: baseURL,
    reuseExistingServer: false,
  },
});
