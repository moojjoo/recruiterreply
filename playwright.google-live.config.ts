import { defineConfig, devices } from '@playwright/test';

/**
 * Live Google sign-in acceptance for the deployed Dev release (#766).
 *
 * This is an operator-attended check, never a CI job: the account owner
 * completes the Dev gate and Google's own sign-in, consent and any security
 * challenge in the visible browser, and the test resumes once the browser is
 * back on RecruiterReply. See docs/GOOGLE_LIVE_ACCEPTANCE.md.
 */
if (process.env.PLAYWRIGHT_ENV !== 'dev') {
  throw new Error('Live Google acceptance runs against Dev only. Set PLAYWRIGHT_ENV=dev.');
}
if (process.env.CI) {
  throw new Error('Live Google acceptance needs the account owner at the browser and must not run in CI.');
}

const baseURL = 'https://dev.recruiterreply.com';
const channel = process.env.GOOGLE_LIVE_BROWSER_CHANNEL || 'chrome';
if (!['chrome', 'msedge'].includes(channel)) {
  throw new Error('GOOGLE_LIVE_BROWSER_CHANNEL must be chrome or msedge.');
}

export default defineConfig({
  testDir: './tests/e2e/google-live',
  fullyParallel: false,
  forbidOnly: true,
  retries: 0,
  workers: 1,
  // The handoff waits for a person, so the overall budget is generous.
  timeout: 30 * 60_000,
  reporter: 'list',
  use: {
    ...devices['Desktop Chrome'],
    channel,
    headless: false,
    baseURL,
    // Every run starts from a fresh, unsaved browser profile. Nothing that
    // could hold cookies, callback parameters or page contents is recorded.
    storageState: { cookies: [], origins: [] },
    trace: 'off',
    screenshot: 'off',
    video: 'off',
  },
});

export { baseURL };
