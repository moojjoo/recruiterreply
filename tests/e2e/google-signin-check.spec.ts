import { test, expect } from '../support/test';
import { testUser } from '../support/fixtures';
import type { Page } from '@playwright/test';

// Deterministic coverage for #766. The real frontend runs against a synthetic Cognito,
// Google, and account API, driven by the same steps as the live Dev check. No request
// reaches Google, so report() must never count any of these runs as a live result.

type Outcome = { outcome: string; phase: string; reason: string };
const { classifySignIn, DEV_ORIGIN, exposesSecret, readDevRelease, report, runCheck } =
  require('../../scripts/dev-google-signin-check.cjs') as {
    classifySignIn: (url: URL, origin: string) => { outcome: string; reason: string } | null;
    DEV_ORIGIN: string;
    exposesSecret: (url: URL, origin: string) => boolean;
    readDevRelease: (request: (url: string) => Promise<unknown>) => Promise<string | null>;
    report: (result: Outcome, context: { origin: string; release: string | null; releaseAfter?: string | null }) =>
      Outcome & { release: string | null };
    runCheck: (page: Page, options: object) => Promise<Outcome>;
  };

const origin = 'http://localhost:4173';
const release = 'a'.repeat(40);
const passed = { outcome: 'pass', phase: 'complete', reason: 'all-phases-passed' };

interface Site {
  /** Where the callback sends the browser. */
  landing?: string;
  /** Account ID for each sign-in, in order. */
  accountIds?: string[];
  googlePath?: string;
  skipGoogle?: boolean;
  startStatus?: number;
  keepSessionOnLogout?: boolean;
}

/** Serves a synthetic provider and a stateful session API around the real frontend. */
async function serveSyntheticSite(page: Page, site: Site = {}) {
  const accountIds = [...(site.accountIds ?? [testUser.id, testUser.id])];
  const seen = { providers: [] as (string | null)[], perimeterLogouts: 0 };
  let account: typeof testUser | null = null;
  const goTo = (url: string) => ({ contentType: 'text/html', body: `<script>location.replace(${JSON.stringify(url)})</script>` });

  await page.context().addCookies([{ name: 'rr_session', value: 'synthetic-perimeter', url: 'https://localhost:4173', secure: true, httpOnly: true }]);
  await page.route('**/config.js', (route) => route.fulfill({
    contentType: 'application/javascript',
    body: 'window.__APP_CONFIG__ = { AUTH_MODE: "cookie", API_BASE_URL: "/api" };',
  }));
  await page.route('**/api/auth/me', (route) => account
    ? route.fulfill({ json: account })
    : route.fulfill({ status: 401, json: {} }));
  await page.route('**/api/auth/cognito/start*', (route) => {
    seen.providers.push(new URL(route.request().url()).searchParams.get('provider'));
    return route.fulfill({ status: site.startStatus ?? 200, json: { authorizationUrl: 'https://cognito.example.test/oauth2/authorize' } });
  });
  await page.route('https://cognito.example.test/**', (route) => route.fulfill(goTo(site.skipGoogle
    ? `${origin}/api/auth/cognito/callback?code=synthetic&state=synthetic`
    : `https://accounts.google.com${site.googlePath ?? '/synthetic'}`)));
  await page.route('https://accounts.google.com/**', (route) => route.fulfill(site.googlePath
    ? { contentType: 'text/html', body: '<h1>Synthetic Google page</h1>' }
    : goTo(`${origin}/api/auth/cognito/callback?code=synthetic&state=synthetic`)));
  await page.route('**/api/auth/cognito/callback*', async (route) => {
    const landing = site.landing ?? '/dashboard';
    if (!landing.includes('error=')) {
      account = { ...testUser, id: accountIds.shift()! };
      await page.context().addCookies([{ name: '__Host-rr_session', value: 'synthetic-session', url: 'https://localhost:4173', secure: true, httpOnly: true, sameSite: 'Lax' }]);
    }
    await route.fulfill(goTo(landing));
  });
  await page.route('**/api/auth/logout', async (route) => {
    if (!site.keepSessionOnLogout) {
      account = null;
      await page.context().clearCookies({ name: '__Host-rr_session' });
    }
    await route.fulfill({ status: 204 });
  });
  page.on('request', (request) => { if (request.url().includes('/_auth/logout')) seen.perimeterLogouts += 1; });
  return seen;
}

const check = (page: Page, options: object = {}) =>
  runCheck(page, { origin, expectedEmail: testUser.email, timeouts: { person: 3000, app: 3000 }, ...options });

test('a new Google user signs in, logs out of the app only, and returns to the same account', async ({ mockedPage: page }) => {
  const seen = await serveSyntheticSite(page);
  const result = await check(page);

  expect(result).toEqual(passed);
  expect(seen.providers).toEqual(['Google', 'Google']);
  expect(seen.perimeterLogouts).toBe(0);
  expect((await page.context().cookies('https://localhost:4173')).map(({ name }) => name)).toContain('rr_session');
  // A complete synthetic run is still not a live pass.
  expect(report(result, { origin, release })).toMatchObject({ outcome: 'not-run', reason: 'not-the-deployed-dev-site' });
});

test('an email that belongs to another account is refused with a visible, neutral message', async ({ mockedPage: page }) => {
  await serveSyntheticSite(page, { landing: '/login?error=cognito_auth_failed' });

  expect(await check(page)).toEqual({ outcome: 'fail', phase: 'first-sign-in', reason: 'app-refused-sign-in' });
  await expect(page.getByRole('status').filter({ hasText: 'Sign-in could not be completed' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Continue with email' })).toBeEnabled();
  expect(await page.evaluate(() => Object.keys(localStorage))).not.toContain('authToken');
});

const problems: [string, Site, object, Outcome][] = [
  ['the profile is not the intended one', {}, { expectedEmail: 'someone.else@example.com' },
    { outcome: 'fail', phase: 'first-sign-in', reason: 'unexpected-profile' }],
  ['Google is never used', { skipGoogle: true }, {},
    { outcome: 'fail', phase: 'first-sign-in', reason: 'google-was-not-used' }],
  ['the app cannot start sign-in', { startStatus: 503 }, {},
    { outcome: 'fail', phase: 'first-sign-in', reason: 'sign-in-did-not-start' }],
  ['the app puts a token in its own URL', { landing: '/dashboard?token=synthetic' }, {},
    { outcome: 'fail', phase: 'first-sign-in', reason: 'secret-in-app-url' }],
  ['logout leaves the app session active', { keepSessionOnLogout: true }, {},
    { outcome: 'fail', phase: 'app-logout', reason: 'logout-was-not-app-only' }],
  ['a returning user reaches another account', { accountIds: ['first', 'second'] }, {},
    { outcome: 'fail', phase: 'return-sign-in', reason: 'returned-to-a-different-account' }],
  ['Google refuses the browser', { googlePath: '/v3/signin/rejected' }, {},
    { outcome: 'not-run', phase: 'first-sign-in', reason: 'google-refused-this-browser' }],
  ['the person does not finish the Google pages', { googlePath: '/v3/signin/identifier' }, {},
    { outcome: 'not-run', phase: 'first-sign-in', reason: 'google-pages-not-completed' }],
];
for (const [name, site, options, expected] of problems) {
  test(`the check does not pass when ${name}`, async ({ mockedPage: page }) => {
    await serveSyntheticSite(page, site);
    expect(await check(page, options)).toEqual(expected);
  });
}

test('only the deployed Dev site on one known release can pass', () => {
  expect(report(passed, { origin: DEV_ORIGIN, release })).toEqual({ check: 'dev-google-sign-in', release, ...passed });
  expect(report(passed, { origin: DEV_ORIGIN, release: null })).toMatchObject({ outcome: 'not-run', reason: 'release-unknown' });
  expect(report(passed, { origin: DEV_ORIGIN, release, releaseAfter: 'b'.repeat(40) }))
    .toMatchObject({ outcome: 'not-run', reason: 'release-changed-during-check' });
  expect(report(passed, { origin: 'https://test.recruiterreply.com', release })).toMatchObject({ outcome: 'not-run' });
});

test('sign-in URLs are classified without reporting their contents', () => {
  const classify = (url: string) => classifySignIn(new URL(url), DEV_ORIGIN)?.reason ?? null;
  expect(classify('https://accounts.google.com/v3/signin/identifier?state=private')).toBeNull();
  expect(classify('https://accounts.google.com/signin/oauth/error?authError=private')).toBe('google-configuration-error');
  expect(classify('https://cognito.example.test/error?error=private')).toBe('cognito-error-page');
  expect(classify(`${DEV_ORIGIN}/api/auth/cognito/callback?code=private`)).toBeNull();
  expect(exposesSecret(new URL(`${DEV_ORIGIN}/api/auth/cognito/callback?code=private`), DEV_ORIGIN)).toBe(false);
  expect(exposesSecret(new URL(`${DEV_ORIGIN}/dashboard#access_token=private`), DEV_ORIGIN)).toBe(true);
});

test('the tested release is the newest successful Dev deployment with a manifest', async () => {
  const github = async (url: string) => ({
    ok: true,
    json: async () => {
      if (url.includes('/statuses')) return [{ state: url.includes('/deployments/1/') ? 'failure' : 'success' }];
      if (url.includes('/artifacts')) return { artifacts: url.includes(release) ? [{}] : [] };
      return [{ id: 1, sha: 'c'.repeat(40) }, { id: 2, sha: 'b'.repeat(40) }, { id: 3, sha: release }];
    },
  });
  expect(await readDevRelease(github)).toBe(release);
  expect(await readDevRelease(async () => ({ ok: false }))).toBeNull();
});
