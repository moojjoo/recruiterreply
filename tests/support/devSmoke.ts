import { test as base, expect, type Browser, type BrowserContext, type Page } from '@playwright/test';

/**
 * Signed-in access to the deployed Dev site for tests/e2e/dev-authenticated.spec.ts.
 *
 * Dev has two separate checks: the private site gate, which CI passes with a
 * short-lived OIDC header on every request, and the application sign-in, which
 * uses the dedicated smoke account. The gate strips the header before the
 * request reaches the app, so it never counts as an application sign-in.
 */
const baseUrl = process.env.DEV_SMOKE_BASE_URL;
const email = process.env.DEV_SMOKE_EMAIL;
const password = process.env.DEV_SMOKE_PASSWORD;
const oidcToken = process.env.DEV_SMOKE_OIDC_TOKEN;

export const devSmokeConfigured = Boolean(baseUrl && email && password && oidcToken);

const cognitoOrigin = 'https://app-auth-dev.recruiterreply.com';
const failureSignals = {
  credentialError: /incorrect username or password|invalid username or password/i,
  throttled: /too many attempts|attempt limit exceeded|too many requests/i,
  challenge: /verification code|authentication code|new password|multi-factor authentication/i,
} as const;

export function classifyFailure(url: URL, origin: string, signal?: keyof typeof failureSignals): string {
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

type SessionState = Awaited<ReturnType<BrowserContext['storageState']>>;

/** A context that passes the Dev gate. It is signed in to the app only when given a session. */
async function newGatedContext(browser: Browser, storageState?: SessionState): Promise<BrowserContext> {
  const origin = new URL(baseUrl!).origin;
  const context = await browser.newContext({ baseURL: origin, storageState });
  await context.route((url) => url.origin === origin, (route) =>
    route.continue({ headers: { ...route.request().headers(), 'x-rr-ci-oidc-token': oidcToken! } }));
  return context;
}

async function signIn(page: Page): Promise<void> {
  const origin = new URL(baseUrl!).origin;
  await openDevPage(page, '/login');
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
}

/** Opens a Dev page and fails if a redirect, such as the gate login, replaced it. */
export async function openDevPage(page: Page, path: string): Promise<void> {
  const response = await page.goto(path);
  const url = new URL(page.url());
  expect(url.origin === new URL(baseUrl!).origin && url.pathname === path,
    `Dev browser was redirected away from ${path}`).toBe(true);
  expect(response?.status(), `Dev returned an unexpected HTTP status for ${path}`).toBe(200);
}

/** Clicks a submit button and requires its API call to succeed. Reports only the status. */
export async function submitToApi(page: Page, button: string | RegExp, apiPath: string): Promise<void> {
  const responsePromise = page.waitForResponse((response) =>
    new URL(response.url()).pathname === apiPath && response.request().method() === 'POST', { timeout: 45000 });
  await page.getByRole('button', { name: button }).click();
  const status = (await responsePromise).status();
  expect(status, status === 402
    ? `${apiPath} refused the request: the smoke account used up its monthly plan limit`
    : `${apiPath} returned an unexpected HTTP status`).toBe(200);
}

/** Calls the API from the page. Redirects are not followed, so a login page never looks like success. */
export async function getFromApi(page: Page, apiPath: string): Promise<{ status: number; body: unknown }> {
  return page.evaluate(async (path) => {
    const response = await fetch(path, { redirect: 'manual', headers: { Accept: 'application/json' } });
    return { status: response.status, body: response.ok ? await response.json() : null };
  }, apiPath);
}

export const smokeEmail = (email ?? '').toLowerCase();

interface TestFixtures {
  /** A page signed in to the deployed Dev app as the smoke account. */
  devPage: Page;
  /** A page that passes the Dev gate but is not signed in to the app. */
  gateOnlyPage: Page;
}

interface WorkerFixtures {
  /** Signs in once per worker. Kept in memory; never written to disk. */
  devSession: SessionState;
}

export const test = base.extend<TestFixtures, WorkerFixtures>({
  devSession: [async ({ browser }, use) => {
    const context = await newGatedContext(browser);
    try {
      await signIn(await context.newPage());
      await use(await context.storageState());
    } finally {
      await context.close();
    }
  }, { scope: 'worker', timeout: 60000 }],

  devPage: async ({ browser, devSession }, use) => {
    const context = await newGatedContext(browser, devSession);
    await use(await context.newPage());
    await context.close();
  },

  gateOnlyPage: async ({ browser }, use) => {
    const context = await newGatedContext(browser);
    await use(await context.newPage());
    await context.close();
  },
});

export { expect };
