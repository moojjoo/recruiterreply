import { test, expect } from '../support/test';
import { classifyLocation, summarizeRun } from './google-live/outcome';

// Synthetic fixtures for the Google provider path (#766). No request reaches
// Cognito or Google, so none of these counts as a live Google sign-in pass;
// the live check is tests/e2e/google-live and reports its own outcome.
const googleUser = {
  id: 'google-fixture-user',
  email: 'google-fixture@example.test',
  name: 'Google Fixture',
  createdAt: '2026-01-01T00:00:00Z',
};

test.beforeEach(async ({ mockedPage: page }) => {
  await page.route('**/config.js', route => route.fulfill({
    contentType: 'application/javascript',
    body: 'window.__APP_CONFIG__ = { AUTH_MODE: "cookie", API_BASE_URL: "/api" };',
  }));
});

test('a Google callback session reaches the dashboard and logs out of the app only', async ({ mockedPage: page }) => {
  let signedIn = true;
  let logoutRequests = 0;
  await page.route('**/api/auth/me', route => (signedIn
    ? route.fulfill({ json: googleUser })
    : route.fulfill({ status: 401, json: {} })));
  await page.route('**/api/auth/logout', async route => {
    logoutRequests += 1;
    signedIn = false;
    await route.fulfill({ status: 204, body: '' });
  });

  // The BFF callback redirects here after setting only its HttpOnly cookie.
  await page.goto('/dashboard');
  await expect(page.getByText(`Welcome, ${googleUser.name}`).first()).toBeVisible();
  const storage = await page.evaluate(() => [...Object.keys(localStorage), ...Object.keys(sessionStorage)]);
  expect(storage).not.toContain('authToken');

  await page.getByRole('button', { name: 'Logout' }).click();
  await expect(page).toHaveURL('/login');
  expect(logoutRequests).toBe(1);
  await expect(page.getByRole('button', { name: 'Continue with Google' })).toBeVisible();

  await page.goto('/dashboard');
  await expect(page).toHaveURL(/\/login(?:$|[?#])/);
});

test.describe('a callback the BFF rejects', () => {
  test.use({ apiRoutes: { 'GET /auth/me': { status: 401, body: {} } } });

  test('such as a Google email that collides with an existing profile shows a safe message without a session', async ({ mockedPage: page }) => {
    let startRequests = 0;
    await page.route('**/api/auth/cognito/start*', route => {
      startRequests += 1;
      return route.fulfill({ json: { authorizationUrl: 'https://application-cognito.example.test/oauth2/authorize' } });
    });
    await page.route('https://application-cognito.example.test/**', route => route.fulfill({
      contentType: 'text/html', body: '<h1>Synthetic authorization destination</h1>',
    }));

    // AuthController redirects every unsafe callback, including an unlinked
    // email collision, to this fixed code without details.
    await page.goto('/login?error=cognito_auth_failed');
    const message = page.getByRole('status').filter({ hasText: 'Sign-in could not be completed' });
    await expect(message).toBeVisible();
    await expect(message).toContainText('link Google from your profile');
    await expect(page.getByText('Welcome,')).toHaveCount(0);
    expect(await page.evaluate(() => localStorage.getItem('authToken'))).toBeNull();
    expect(startRequests).toBe(0);

    // Trying again is an explicit, fresh start; nothing links automatically.
    await page.getByRole('button', { name: 'Continue with Google' }).click();
    await expect(page).toHaveURL('https://application-cognito.example.test/oauth2/authorize');
    expect(startRequests).toBe(1);
  });
});

test('the live Google check reports only sanitized phase outcomes', () => {
  const appOrigin = 'https://dev.recruiterreply.com';
  expect(classifyLocation(new URL(`${appOrigin}/api/auth/cognito/callback?code=secret&state=secret`), appOrigin))
    .toBe('app-callback-stalled');
  expect(classifyLocation(new URL('https://accounts.google.com/v3/signin/challenge/pwd?TL=secret'), appOrigin))
    .toBe('google-handoff-not-finished');
  expect(classifyLocation(new URL('https://example-gate.auth.us-east-1.amazoncognito.com/login'), appOrigin))
    .toBe('dev-gate-not-finished');

  const summary = summarizeRun({
    releaseSha: 'a'.repeat(40),
    startedAt: '2026-12-14T00:00:00.000Z',
    expected: ['dev-gate', 'google-sign-in', 'app-session'],
    phases: [
      { name: 'dev-gate', outcome: 'pass' },
      { name: 'google-sign-in', outcome: 'fail', detail: 'https://accounts.google.com/?code=secret' },
    ],
  });
  expect(summary.outcome).toBe('fail');
  expect(summary.phases).toEqual([
    { name: 'dev-gate', outcome: 'pass' },
    { name: 'google-sign-in', outcome: 'fail' },
    { name: 'app-session', outcome: 'not-run' },
  ]);
  expect(JSON.stringify(summary)).not.toContain('secret');
  expect(summarizeRun({ releaseSha: 'not-a-sha', startedAt: '', expected: [], phases: [] }).releaseSha).toBe('invalid');
  // #712 linking run labels itself separately.
  expect(summarizeRun({ check: 'dev-email-google-live-link', releaseSha: 'a'.repeat(40), startedAt: '',
    expected: ['email-sign-in'], phases: [{ name: 'email-sign-in', outcome: 'pass' }] }))
    .toMatchObject({ check: 'dev-email-google-live-link', outcome: 'pass' });
});
