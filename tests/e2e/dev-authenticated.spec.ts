import type { UsageStatus } from '../../frontend/src/types/index';
import { classifyFailure, devSmokeConfigured, expect, getFromApi, openDevPage, smokeEmail, submitToApi, test } from '../support/devSmoke';

// Runs against the deployed Dev site after every Dev deployment (promote.yml).
// Every user-facing feature needs a test here: see "Dev feature checks" in
// docs/DEVELOPMENT_WORKFLOW.md.

// Never retain credentialed pages in screenshots, traces, or videos.
// Playwright only accepts these options at the top level of a file.
test.use({ screenshot: 'off', trace: 'off', video: 'off' });

test('Dev sign-in diagnostic reports only a fixed outcome', () => {
  const cognitoOrigin = 'https://app-auth-dev.recruiterreply.com';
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
  test.skip(!devSmokeConfigured, 'Dev smoke credentials are not configured');
  // Run in order in one worker, so the suite signs in once.
  test.describe.configure({ mode: 'default', timeout: 60000 });

  test('the Dev gate alone does not sign in to the app', async ({ gateOnlyPage: page }) => {
    await openDevPage(page, '/login');
    expect((await getFromApi(page, '/api/auth/me')).status).toBe(401);
    expect((await getFromApi(page, '/api/swagger/v1/swagger.json')).status).toBe(401);
  });

  // Proves the deployed sign-in configuration only. A person runs the live Google check:
  // see docs/GOOGLE_COGNITO_LOGIN.md.
  test('Google and email sign-in start in Cognito and the legacy Google routes are retired', async ({ gateOnlyPage: page }) => {
    await openDevPage(page, '/login');
    for (const provider of ['Google', null]) {
      const start = await getFromApi(page, `/api/auth/cognito/start${provider ? `?provider=${provider}` : ''}`);
      expect(start.status).toBe(200);
      const authorization = new URL((start.body as { authorizationUrl: string }).authorizationUrl);
      expect(authorization.pathname === '/oauth2/authorize'
        && authorization.searchParams.get('identity_provider') === provider,
        `Dev did not select the ${provider ?? 'email'} sign-in`).toBe(true);
    }
    expect((await getFromApi(page, '/api/auth/google/start')).status).toBe(410);
    expect((await getFromApi(page, '/api/auth/google/callback')).status).toBe(410);
  });

  test('dashboard loads for the signed-in account', async ({ devPage: page }) => {
    await openDevPage(page, '/dashboard');
    await expect(page.getByRole('heading', { name: /^Welcome, / })).toBeVisible();
    await expect(page.getByRole('contentinfo').getByTestId('build-version')).toHaveText(/^Dev build [a-f0-9]{8}$/);
    const me = await getFromApi(page, '/api/auth/me');
    expect(me.status).toBe(200);
    const signedInEmail = (me.body as { email?: string } | null)?.email?.toLowerCase();
    expect(signedInEmail === smokeEmail, 'The app session does not belong to the smoke account').toBe(true);
  });

  test.describe('features that count against the plan limit', () => {
    // Each attempt uses the smoke account's monthly quota, so a retry would only
    // burn more of it (#855).
    test.describe.configure({ retries: 0 });

    test('analyze returns results', async ({ devPage: page }) => {
      await openDevPage(page, '/analyze');
      await page.getByLabel('Recruiter message input').fill('Dev smoke recruiter message');
      await submitToApi(page, /Analyze Message/, '/api/analyze-recruiter-message');
      await expect(page.getByRole('heading', { name: /Analysis Results/ })).toBeVisible();
      // The app requests its CSRF cookie just before the first mutation, not at sign-in.
      expect((await page.context().cookies()).some((cookie) => cookie.name === '__Host-rr_csrf'),
        'The first mutation did not establish the CSRF cookie').toBe(true);
    });

    test('reply returns a draft', async ({ devPage: page }) => {
      await openDevPage(page, '/reply');
      await page.getByLabel('Recruiter message', { exact: true }).fill('Dev smoke recruiter message');
      await submitToApi(page, /Generate Reply/, '/api/generate-reply');
      await expect(page.getByRole('heading', { name: /Generated Reply/ })).toBeVisible();
    });

    test('compare returns a recommendation', async ({ devPage: page }) => {
      await openDevPage(page, '/compare');
      await page.getByPlaceholder('Company name').nth(0).fill('Smoke One');
      await page.getByPlaceholder('150000').nth(0).fill('160000');
      await page.getByPlaceholder('Company name').nth(1).fill('Smoke Two');
      await page.getByPlaceholder('150000').nth(1).fill('150000');
      await submitToApi(page, 'Compare Offers', '/api/compare-offers');
      await expect(page.getByRole('heading', { name: /Comparison Results/ })).toBeVisible();
    });
  });

  test('owner revenue report stays hidden from a regular account', async ({ devPage: page }) => {
    // Only configured owner accounts may read aggregate billing economics (#655).
    // The request uses a relative URL, so open a Dev page first. The edge has no
    // deep-link entry for /owner/revenue (it answers 404), so reach the route
    // through the app's own router, as a signed-in user would.
    await openDevPage(page, '/dashboard');
    // Check the denial body in the browser so fee data never reaches the test log.
    const denied = await page.evaluate(async () => {
      const response = await fetch('/api/billing/economics', { redirect: 'manual', headers: { Accept: 'application/json' } });
      return { status: response.status, exposesFees: /stripeFeesMinor/i.test(await response.text()) };
    });
    expect(denied).toEqual({ status: 404, exposesFees: false });
    await page.evaluate(() => {
      window.history.pushState({}, '', '/owner/revenue');
      window.dispatchEvent(new PopStateEvent('popstate'));
    });
    await expect(page.getByRole('heading', { name: 'Page not found' })).toBeVisible();
  });

  test('support review queue stays hidden from a regular account', async ({ devPage: page }) => {
    // Only configured reviewers may read support tickets and agent drafts (#656). This holds
    // whether or not SupportAgent:Enabled is on, so it never needs changing when Dev turns it on.
    await openDevPage(page, '/dashboard');
    expect((await getFromApi(page, '/api/support/review')).status).toBe(404);
    expect((await getFromApi(page, '/api/support/review/metrics')).status).toBe(404);
  });

  test('API documentation loads', async ({ devPage: page }) => {
    await openDevPage(page, '/api/swagger/index.html');
    await expect(page.getByRole('heading', { name: /RecruiterReply/ }).first()).toBeVisible();
    expect((await getFromApi(page, '/api/swagger/v1/swagger.json')).status).toBe(200);
  });

  // #951, #962: inspect persisted entitlements. Signed replay tests run on disposable users only.
  test('profile shows the persisted plan and its comparison allowance', async ({ devPage: page }) => {
    await openDevPage(page, '/dashboard');
    const response = await getFromApi(page, '/api/billing/usage');
    expect(response.status).toBe(200);
    const { subscriptionTier, subscriptionStatus, subscriptionCurrentPeriodEnd, subscriptionCancelAtPeriodEnd, usage } = response.body as UsageStatus;
    const plans = {
      free: { label: 'Free', comparisons: 1 },
      professional: { label: 'Professional', comparisons: 50 },
      recruiter_pro: { label: 'Recruiter Pro', comparisons: 100 },
    };
    expect(Object.hasOwn(plans, subscriptionTier), 'Expected a recognized plan').toBe(true);
    const plan = plans[subscriptionTier];
    expect(usage.some(item => item.feature === 'compare' && item.limit === plan.comparisons),
      'Comparison allowance does not match the stored plan').toBe(true);

    await openDevPage(page, '/profile');
    await expect(page.getByText('Current Plan', { exact: true })).toBeVisible();
    await expect(page.getByText(plan.label, { exact: true })).toBeVisible();
    await expect(page.getByText(/Free trial — first charge on/))
      .toHaveCount(subscriptionStatus === 'trialing' && subscriptionCurrentPeriodEnd ? 1 : 0);
    await expect(page.getByText(/Cancellation scheduled — your plan remains active until/))
      .toHaveCount(subscriptionCancelAtPeriodEnd && subscriptionCurrentPeriodEnd ? 1 : 0);
  });

  // #712: the profile lists the sign-in methods linked to this one account.
  test('profile lists the signed-in email method', async ({ devPage: page }) => {
    await openDevPage(page, '/profile');
    await expect(page.getByRole('heading', { name: 'Sign-in methods' })).toBeVisible();
    const identities = await getFromApi(page, '/api/auth/identities');
    expect(identities.status).toBe(200);
    const methods = identities.body as { method: string | null; maskedEmail: string; currentSession: boolean }[];
    expect(methods.some((identity) => identity.method === 'email' && identity.currentSession),
      'The smoke session is not listed as a linked email sign-in').toBe(true);
    expect(methods.every((identity) => !identity.maskedEmail.toLowerCase().includes(smokeEmail || '@@')),
      'Linked sign-in emails must be masked').toBe(true);
    await expect(page.getByRole('list', { name: 'Linked sign-in methods' })).toBeVisible();
    // Nothing is pending, so confirming must fail closed without changing the account.
    expect((await getFromApi(page, '/api/auth/cognito/link/pending')).status).toBe(404);
  });
});
