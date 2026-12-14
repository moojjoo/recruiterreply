import { expect, test as base, type Page } from '@playwright/test';
import { authResponse, billingPlans, usage } from '../support/fixtures';
import { defaultRoutes, type MockResponse } from '../support/mockApi';

// Runs the local build under the production origin to exercise the real hostname and consent gates.
// Every request is answered here: nothing reaches recruiterreply.com, Google or Stripe.
const origin = 'https://recruiterreply.com';
const eventId = '7f0c1c5e-0f6f-4d0f-9d0c-3f5c8a1b2c3d';
const content = 'Synthetic private recruiter text';

interface Site {
  page: Page;
  routes: Record<string, MockResponse>;
  claims: string[];
  googleRequests: string[];
  open: (path: string, options?: { consent?: boolean | null }) => Promise<void>;
  events: () => Promise<[string, Record<string, unknown>][]>;
}

const test = base.extend<{ site: Site }>({
  site: async ({ page, baseURL }, use) => {
    const routes: Site['routes'] = { ...defaultRoutes };
    const claims: string[] = [];
    const googleRequests: string[] = [];
    let claimed = false;
    await page.route('**/*', async (route) => {
      const request = route.request();
      const url = new URL(request.url());
      if (url.origin !== origin) {
        if (/google/.test(url.hostname)) googleRequests.push(url.href);
        await route.abort();
        return;
      }
      if (!url.pathname.startsWith('/api/')) {
        await route.fulfill({ response: await route.fetch({ url: `${baseURL}${url.pathname}` }) });
        return;
      }
      const key = `${request.method()} ${url.pathname.replace(/^\/api/, '')}`;
      if (key === 'POST /billing/cancellation-event/claim') {
        claims.push(request.postDataJSON().eventId);
        await route.fulfill({ json: { claimed: !claimed } });
        claimed = true;
        return;
      }
      const mock = routes[key];
      await route.fulfill({ status: mock?.status ?? (mock ? 200 : 501), headers: mock?.headers, json: mock?.body ?? {} });
    });

    await use({
      page, routes, claims, googleRequests,
      open: async (path, { consent = true } = {}) => {
        await page.addInitScript(({ token, user, analytics }) => {
          localStorage.setItem('authToken', token);
          localStorage.setItem('userData', JSON.stringify(user));
          if (analytics !== null && !localStorage.getItem('rr-cookie-consent-v1')) {
            localStorage.setItem('rr-cookie-consent-v1', JSON.stringify({ version: 1, analytics, timestamp: '2026-01-01T00:00:00Z' }));
          }
        }, { ...authResponse, analytics: consent });
        await page.goto(origin + path);
      },
      events: () => page.evaluate(() =>
        (window as unknown as { dataLayer: IArguments[] }).dataLayer
          .filter((args) => args[0] === 'event').map((args) => [args[1], args[2]])),
    });
  },
});

const named = (events: [string, Record<string, unknown>][], name: string) =>
  events.filter(([event]) => event === name);

for (const tool of [
  { feature: 'analyze', path: '/analyze', field: 'Recruiter message input', button: /Analyze Message/, api: 'POST /analyze-recruiter-message' },
  { feature: 'generate', path: '/reply', field: 'Recruiter message', button: /Generate Reply/, api: 'POST /generate-reply' },
]) {
  for (const { status, code } of [
    { status: 402, code: 'quota_exceeded' },
    { status: 500, code: 'request_failed' },
    { status: 400, code: null },
    { status: 403, code: null },
  ]) {
    test(`${tool.feature} HTTP ${status} reports ${code ?? 'no product error'}`, async ({ site }) => {
      site.routes[tool.api] = { status, body: { error: `${content} in an API error` } };
      await site.open(tool.path);
      await site.page.getByLabel(tool.field, { exact: true }).fill(content);
      await site.page.getByRole('button', { name: tool.button }).click();
      await expect(site.page.getByRole('alert').first()).toBeVisible();
      const events = await site.events();
      expect(named(events, 'feature_error')).toEqual(code ? [['feature_error', { feature: tool.feature, error_code: code }]] : []);
      expect(JSON.stringify(events)).not.toContain(content);
    });
  }
}

test('compare failure reports one bounded error', async ({ site }) => {
  site.routes['POST /compare-offers'] = { status: 502, body: {} };
  await site.open('/compare');
  for (const [index, pay] of ['160000', '150000'].entries()) {
    await site.page.getByPlaceholder('Company name').nth(index).fill(content);
    await site.page.getByPlaceholder('150000').nth(index).fill(pay);
  }
  await site.page.getByRole('button', { name: 'Compare Offers' }).click();
  await expect(site.page.getByRole('alert').first()).toBeVisible();
  const events = await site.events();
  expect(named(events, 'feature_error')).toEqual([['feature_error', { feature: 'compare', error_code: 'request_failed' }]]);
  expect(JSON.stringify(events)).not.toContain(content);
});

test('a verified cancellation is counted once across reloads without its ID', async ({ site }) => {
  site.routes['GET /billing/usage'] = { body: { ...usage, subscriptionStatus: 'canceled', subscriptionCancellationEventId: eventId } };
  await site.open('/profile');
  await expect.poll(async () => named(await site.events(), 'subscription_cancelled')).toEqual([['subscription_cancelled', {}]]);
  expect(JSON.stringify(await site.events())).not.toContain(eventId);

  // The stored event ID is still returned here, as it would be to a second open tab.
  await site.page.reload();
  await expect.poll(() => site.claims).toEqual([eventId, eventId]);
  await expect(site.page.getByRole('heading', { name: 'Billing' })).toBeVisible();
  expect(named(await site.events(), 'subscription_cancelled')).toEqual([]);
});

test('scheduling a cancellation or returning from checkout reports no cancellation or purchase', async ({ site }) => {
  site.routes['GET /billing/usage'] = { body: {
    ...usage, subscriptionTier: 'professional', subscriptionStatus: 'active',
    subscriptionCurrentPeriodEnd: '2027-01-01T00:00:00Z', subscriptionCancelAtPeriodEnd: true,
  } };
  await site.open('/profile?checkout=success');
  await expect(site.page.getByText(/Cancellation scheduled/)).toBeVisible();
  await site.page.goto(`${origin}/dashboard?checkout=success`);
  await expect(site.page.getByRole('heading', { name: /^Welcome, / })).toBeVisible();
  const events = await site.events();
  expect(named(events, 'subscription_cancelled')).toEqual([]);
  expect(named(events, 'purchase')).toEqual([]);
  expect(named(events, 'page_view').map(([, params]) => params.page_path)).toEqual(['/dashboard']);
  expect(site.claims).toEqual([]);
});

for (const consent of [false, null]) {
  test(`consent ${consent === null ? 'not given' : 'rejected'}: no events, no claim and no Google request`, async ({ site }) => {
    site.routes['GET /billing/usage'] = { body: { ...usage, subscriptionStatus: 'canceled', subscriptionCancellationEventId: eventId } };
    site.routes['POST /analyze-recruiter-message'] = { status: 500, body: {} };
    await site.open('/profile', { consent });
    await expect(site.page.getByText('Current Plan')).toBeVisible();
    await site.page.goto(`${origin}/analyze`);
    await site.page.getByLabel('Recruiter message input').fill(content);
    await site.page.getByRole('button', { name: /Analyze Message/ }).click();
    await expect(site.page.getByRole('alert').first()).toBeVisible();
    expect(await site.events()).toEqual([]);
    expect(site.claims).toEqual([]);
    expect(site.googleRequests).toEqual([]);
  });
}

test('withdrawing consent stops later events', async ({ site }) => {
  await site.open('/pricing');
  await expect.poll(async () => named(await site.events(), 'page_view')).toHaveLength(1);
  expect(site.googleRequests.length).toBeGreaterThan(0);
  await site.page.getByRole('button', { name: 'Cookie Settings' }).click();
  const reloaded = site.page.waitForEvent('load');
  await site.page.getByRole('button', { name: 'Reject Optional' }).click();
  await reloaded;
  site.googleRequests.length = 0;
  await site.page.goto(`${origin}/`);
  expect(await site.events()).toEqual([]);
  expect(site.googleRequests).toEqual([]);
});

test('one pricing visit is counted once', async ({ site }) => {
  site.routes['GET /billing/plans'] = { body: billingPlans };
  await site.open('/pricing');
  await expect(site.page.getByRole('heading', { name: 'Simple, Transparent Pricing' })).toBeVisible();
  expect(named(await site.events(), 'pricing_viewed')).toHaveLength(1);
});
