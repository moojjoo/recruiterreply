import { test, expect } from '@playwright/test';

// Never retain credentialed pages in screenshots, traces, or videos.
// Playwright only accepts these options at the top level of a file.
test.use({ screenshot: 'off', trace: 'off', video: 'off' });

const baseUrl = process.env.DEV_SMOKE_BASE_URL;
const email = process.env.DEV_SMOKE_EMAIL;
const password = process.env.DEV_SMOKE_PASSWORD;
const oidcToken = process.env.DEV_SMOKE_OIDC_TOKEN;

const cognitoOrigin = 'https://app-auth-dev.recruiterreply.com';
const failureSignals = {
  credentialError: /incorrect username or password|invalid username or password/i,
  throttled: /too many attempts|attempt limit exceeded|too many requests/i,
  challenge: /verification code|authentication code|new password|multi-factor authentication/i,
} as const;

function classifyFailure(url: URL, origin: string, signal?: keyof typeof failureSignals): string {
  if (url.origin === origin) {
    if (url.pathname === '/api/auth/cognito/callback') return 'app-callback-stalled';
    if (url.pathname === '/login' && url.searchParams.has('error')) return 'app-returned-login-error';
    return 'app-returned-without-dashboard';
  }
  if (url.origin !== cognitoOrigin) return 'unexpected-origin';
  if (signal === 'credentialError') return 'cognito-credential-error-shown';
  if (signal === 'throttled') return 'cognito-rate-limit-shown';
  if (signal === 'challenge' || /^\/(?:mfa(?:[_-][a-z]+)?|selectChallenge|verifyCode|resetPassword)(?:\/|$)/i.test(url.pathname)) {
    return 'cognito-challenge-shown';
  }
  return url.pathname === '/login' ? 'cognito-still-on-login' : 'cognito-other-screen';
}

// Never retain credentialed pages in screenshots, traces, or videos.
test.use({ screenshot: 'off', trace: 'off', video: 'off' });

test('Dev sign-in diagnostic reports only a fixed outcome', () => {
  const origin = 'https://dev.recruiterreply.com';
  const login = new URL('/login?state=synthetic-private-value', cognitoOrigin);
  expect(classifyFailure(login, origin, 'credentialError')).toBe('cognito-credential-error-shown');
  expect(classifyFailure(login, origin, 'throttled')).toBe('cognito-rate-limit-shown');
  expect(classifyFailure(login, origin)).toBe('cognito-still-on-login');
  expect(classifyFailure(new URL('/mfa_totp', cognitoOrigin), origin)).toBe('cognito-challenge-shown');
  expect(classifyFailure(new URL('/login?error=synthetic-private-value', origin), origin)).toBe('app-returned-login-error');
  expect(classifyFailure(new URL('/api/auth/cognito/callback?code=synthetic-private-value', origin), origin)).toBe('app-callback-stalled');
  expect(classifyFailure(new URL('https://example.invalid/dashboard'), origin)).toBe('unexpected-origin');
});

test.describe('deployed Dev authenticated smoke', () => {
  test.skip(!baseUrl || !email || !password || !oidcToken, 'Dev smoke credentials are not configured');

  test('authenticates with cookies and exercises the deployed API', async ({ page }) => {
    const origin = new URL(baseUrl!).origin;
    await page.route('**/*', async (route) => {
      const requestUrl = new URL(route.request().url());
      if (requestUrl.origin !== origin) {
        await route.continue();
        return;
      }
      await route.continue({ headers: { ...route.request().headers(), 'x-rr-ci-oidc-token': oidcToken! } });
    });

    const login = await page.goto('/login');
    const loginUrl = new URL(page.url());
    expect(loginUrl.origin === origin && loginUrl.pathname === '/login',
      'Dev browser did not reach the application login route').toBe(true);
    expect(login?.status(), 'Dev application login returned an unexpected HTTP status').toBe(200);
    await page.getByRole('button', { name: 'Continue with email' }).click({ timeout: 10000 });
    await page.waitForURL((url) => url.origin === cognitoOrigin
      && url.pathname === '/login', { timeout: 10000 }).catch(() => {
      throw new Error('Dev browser did not reach the approved app sign-in host');
    });
    await page.getByLabel(/username|email/i).fill(email!);
    await page.getByLabel('Password', { exact: true }).fill(password!);
    await page.getByRole('button', { name: /sign in|login/i }).click();

    try {
      await page.waitForURL((url) => url.origin === origin && /^\/(?:dashboard|home)\/?$/.test(url.pathname),
        { timeout: 10000 });
    } catch {
      let outcome = 'browser-outcome-unavailable';
      try {
        const url = new URL(page.url());
        let signal: keyof typeof failureSignals | undefined;
        if (url.origin === cognitoOrigin) {
          for (const key of ['credentialError', 'throttled', 'challenge'] as const) {
            if (await page.getByText(failureSignals[key]).and(page.locator(':visible')).first().isVisible()) {
              signal = key;
              break;
            }
          }
        }
        outcome = classifyFailure(url, origin, signal);
      } catch {
        // Never report the diagnostic error, which could include page data.
      }
      throw new Error(`Dev application sign-in did not reach the dashboard: ${outcome}`);
    }
    // The OIDC header is only an edge bootstrap credential. Remove it after
    // Cognito completes so the remaining checks prove the BFF cookie works.
    await page.unroute('**/*');
    await page.goto('/dashboard');
    const me = await page.request.get(`${origin}/api/auth/me`);
    expect(me.ok()).toBeTruthy();

    await page.goto('/analyze');
    await page.getByLabel('Recruiter message input').fill('Dev smoke recruiter message');
    await page.getByRole('button', { name: /Analyze Message/ }).click();
    await expect(page.getByRole('heading', { name: /Analysis Results/ })).toBeVisible();
    // The app requests its CSRF cookie just before the first mutation, not at sign-in.
    expect((await page.context().cookies(origin)).some((cookie) => cookie.name === '__Host-rr_csrf'),
      'The first mutation did not establish the CSRF cookie').toBe(true);

    await page.goto('/reply');
    await page.getByLabel('Recruiter message', { exact: true }).fill('Dev smoke recruiter message');
    await page.getByRole('button', { name: /Generate Reply/ }).click();
    await expect(page.getByRole('heading', { name: /Generated Reply/ })).toBeVisible();

    await page.goto('/compare');
    await page.getByPlaceholder('Company name').nth(0).fill('Smoke One');
    await page.getByPlaceholder('150000').nth(0).fill('160000');
    await page.getByPlaceholder('Company name').nth(1).fill('Smoke Two');
    await page.getByPlaceholder('150000').nth(1).fill('150000');
    await page.getByRole('button', { name: 'Compare Offers' }).click();
    await expect(page.getByRole('heading', { name: /Comparison Results/ })).toBeVisible();
  });
});
