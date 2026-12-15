import { test, expect, type Page } from '@playwright/test';
import { createHash } from 'node:crypto';
import { writeFile } from 'node:fs/promises';
import { baseURL } from '../../../playwright.google-live.config';
import { classifyLocation, type Phase, summarizeRun } from './outcome';

/**
 * Attended live Google sign-in acceptance for one exact Dev release (#766).
 *
 * The account owner signs in to the Dev gate and to Google directly in the
 * visible browser. The test never types, reads or stores a credential, and
 * never records URLs with callback parameters, cookies or page contents. It
 * prints only the release SHA and a sanitized outcome for each phase.
 */
const releaseSha = process.env.RR_RELEASE_SHA ?? '';
const expectedEmail = (process.env.GOOGLE_LIVE_EXPECTED_EMAIL ?? '').trim().toLowerCase();
const resultPath = process.env.GOOGLE_LIVE_RESULT_PATH;
const handoffMs = Number(process.env.GOOGLE_LIVE_HANDOFF_MINUTES || 10) * 60_000;
// GOOGLE_LIVE_CHECK=link runs the #712 email + Google linking check instead of the #766 sign-in check.
const linkCheck = process.env.GOOGLE_LIVE_CHECK === 'link';

const appOrigin = new URL(baseURL).origin;
const appAuthHost = 'app-auth-dev.recruiterreply.com';
const googleHost = 'accounts.google.com';
const appSessionCookie = '__Host-rr_session';

const phaseNames = ['dev-gate', 'google-sign-in', 'app-session', 'app-only-logout', 'return-sign-in'];
const phases: Phase[] = [];

async function phase(name: string, action: () => Promise<void>) {
  try {
    await action();
    phases.push({ name, outcome: 'pass' });
  } catch (error) {
    const detail = error instanceof HandoffError ? error.detail : undefined;
    phases.push({ name, outcome: 'fail', detail });
    throw new Error(`Phase "${name}" failed${detail ? ` (${detail})` : ''}.`);
  }
}

class HandoffError extends Error {
  constructor(readonly detail: string) { super(detail); }
}

/** Waits for the person to finish on Google or the gate. Failures name only origin and path. */
async function waitForPerson(page: Page, predicate: (url: URL) => boolean, timeout = handoffMs) {
  try {
    await page.waitForURL(predicate, { timeout, waitUntil: 'commit' });
  } catch {
    throw new HandoffError(classifyLocation(new URL(page.url()), appOrigin));
  }
}

const onApplicationPage = (url: URL) =>
  url.origin === appOrigin && !url.pathname.startsWith('/api/');
const signedInApplicationPage = (url: URL) =>
  onApplicationPage(url) && !/^\/(?:login|register)$/.test(url.pathname);
const returnedToApplication = (url: URL) =>
  onApplicationPage(url) && (signedInApplicationPage(url) || url.searchParams.has('error'));

/** Reads the signed-in profile. The values stay in memory and are never printed. */
async function currentProfile(page: Page): Promise<{ status: number; id: string; email: string }> {
  return page.evaluate(async () => {
    const response = await fetch('/api/auth/me', { credentials: 'include' });
    if (!response.ok) return { status: response.status, id: '', email: '' };
    const body = await response.json() as { id?: string; email?: string };
    return { status: response.status, id: String(body.id ?? ''), email: String(body.email ?? '') };
  });
}

const fingerprint = (value: string) => createHash('sha256').update(value).digest('hex').slice(0, 12);

/** Starts Google from /login and waits for the person to return to RecruiterReply. */
async function signInWithGoogle(page: Page) {
  return signInWith(page, 'Continue with Google');
}

/** Starts a sign-in method from /login and waits for the person to return to RecruiterReply. */
async function signInWith(page: Page, button: 'Continue with Google' | 'Continue with email') {
  const visitedHosts = new Set<string>();
  const recordHost = (frame: { url(): string }) => {
    try { visitedHosts.add(new URL(frame.url()).hostname); } catch { /* about:blank */ }
  };
  page.on('framenavigated', recordHost);
  try {
    await page.goto('/login');
    await page.getByRole('button', { name: button }).click();
    await waitForPerson(page, (url) => url.origin !== appOrigin || returnedToApplication(url), 60_000);
    await waitForPerson(page, returnedToApplication);
  } finally {
    page.off('framenavigated', recordHost);
  }
  const returned = new URL(page.url());
  if (!signedInApplicationPage(returned)) {
    throw new HandoffError(classifyLocation(returned, appOrigin));
  }
  // A warm Google session can skip the Google page entirely, but the flow
  // must still pass through the application's Cognito domain.
  if (!visitedHosts.has(appAuthHost)) throw new HandoffError('application-cognito-not-visited');
  return { reachedGoogle: button === 'Continue with Google' ? visitedHosts.has(googleHost) : true };
}

test.describe.configure({ mode: 'serial' });

test('Dev Google sign-in, return sign-in and app-only logout', async ({ page, context }) => {
  test.skip(linkCheck, 'GOOGLE_LIVE_CHECK=link runs the linking check only.');
  expect(releaseSha, 'RR_RELEASE_SHA must be the full 40-character deployed Dev release SHA').toMatch(/^[0-9a-f]{40}$/);
  expect(expectedEmail, 'GOOGLE_LIVE_EXPECTED_EMAIL must name the dedicated Google test account').toMatch(/^[^@\s]+@[^@\s]+$/);
  const startedAt = new Date().toISOString();
  let profileFingerprint = '';

  try {
    await phase('dev-gate', async () => {
      await page.goto('/login', { waitUntil: 'commit' });
      if (new URL(page.url()).origin === appOrigin) {
        throw new HandoffError('dev-gate-not-enforced');
      }
      console.log('Handoff: sign in to the Dev gate in the browser window.');
      await waitForPerson(page, onApplicationPage);
    });

    await phase('google-sign-in', async () => {
      console.log('Handoff: complete Google sign-in, consent and any security check in the browser window.');
      const { reachedGoogle } = await signInWithGoogle(page);
      if (!reachedGoogle) throw new HandoffError('google-not-visited');
    });

    await phase('app-session', async () => {
      const profile = await currentProfile(page);
      if (profile.status !== 200 || !profile.id) throw new HandoffError(`auth-me-${profile.status}`);
      if (profile.email.trim().toLowerCase() !== expectedEmail) throw new HandoffError('unexpected-profile');
      profileFingerprint = fingerprint(profile.id);
      const names = (await context.cookies(appOrigin)).map(cookie => cookie.name);
      if (!names.includes(appSessionCookie)) throw new HandoffError('app-session-cookie-missing');
      const storage = await page.evaluate(() => [...Object.keys(localStorage), ...Object.keys(sessionStorage)]);
      if (storage.includes('authToken')) throw new HandoffError('browser-readable-token');
    });

    await phase('app-only-logout', async () => {
      await page.goto('/dashboard');
      await page.getByRole('button', { name: 'Logout' }).click();
      await waitForPerson(page, (url) => url.origin === appOrigin && url.pathname === '/login', 30_000);
      const names = (await context.cookies(appOrigin)).map(cookie => cookie.name);
      if (names.includes(appSessionCookie)) throw new HandoffError('app-session-cookie-retained');
      if ((await currentProfile(page)).status !== 401) throw new HandoffError('app-session-still-active');
      // The Dev gate session is independent: the protected route must now land
      // on the application's own login page, not back on the gate.
      await page.goto('/dashboard');
      await waitForPerson(page, (url) => url.origin === appOrigin && url.pathname === '/login', 30_000);
    });

    await phase('return-sign-in', async () => {
      console.log('Handoff: choose the same Google test account again if Google asks.');
      await signInWithGoogle(page);
      const profile = await currentProfile(page);
      if (profile.status !== 200 || !profile.id) throw new HandoffError(`auth-me-${profile.status}`);
      if (fingerprint(profile.id) !== profileFingerprint) throw new HandoffError('different-profile-on-return');
    });
  } finally {
    const summary = summarizeRun({ releaseSha, startedAt, phases, expected: phaseNames });
    console.log(`GOOGLE_LIVE_RESULT ${JSON.stringify(summary)}`);
    if (resultPath) await writeFile(resultPath, `${JSON.stringify(summary, null, 2)}\n`, { mode: 0o600 });
  }
});


/** Lists the profile's linked sign-in methods. Only method names leave the page. */
async function linkedMethods(page: Page): Promise<string[]> {
  return page.evaluate(async () => {
    const response = await fetch('/api/auth/identities', { credentials: 'include' });
    if (!response.ok) return [];
    return ((await response.json()) as { method: string | null }[]).map(identity => String(identity.method));
  });
}

async function appOnlyLogout(page: Page) {
  await page.goto('/dashboard');
  await page.getByRole('button', { name: 'Logout' }).click();
  await waitForPerson(page, (url) => url.origin === appOrigin && url.pathname === '/login', 30_000);
  if ((await currentProfile(page)).status !== 401) throw new HandoffError('app-session-still-active');
}

const linkPhaseNames = ['dev-gate', 'email-sign-in', 'link-google', 'confirm-link', 'google-returns-same-profile',
  'email-returns-same-profile'];

test('Dev email account links Google and both open the same profile (#712)', async ({ page }) => {
  test.skip(!linkCheck, 'Set GOOGLE_LIVE_CHECK=link to run the linking check.');
  expect(releaseSha, 'RR_RELEASE_SHA must be the full 40-character deployed Dev release SHA').toMatch(/^[0-9a-f]{40}$/);
  const startedAt = new Date().toISOString();
  let profileFingerprint = '';
  const sameProfile = async () => {
    const profile = await currentProfile(page);
    if (profile.status !== 200 || !profile.id) throw new HandoffError(`auth-me-${profile.status}`);
    if (fingerprint(profile.id) !== profileFingerprint) throw new HandoffError('different-profile');
  };

  try {
    await phase('dev-gate', async () => {
      await page.goto('/login', { waitUntil: 'commit' });
      if (new URL(page.url()).origin === appOrigin) throw new HandoffError('dev-gate-not-enforced');
      console.log('Handoff: sign in to the Dev gate in the browser window.');
      await waitForPerson(page, onApplicationPage);
    });

    await phase('email-sign-in', async () => {
      console.log('Handoff: sign in with the Dev email test account (password or emailed code).');
      await signInWith(page, 'Continue with email');
      const profile = await currentProfile(page);
      if (profile.status !== 200 || !profile.id) throw new HandoffError(`auth-me-${profile.status}`);
      profileFingerprint = fingerprint(profile.id);
      const methods = await linkedMethods(page);
      if (!methods.includes('email')) throw new HandoffError('email-method-not-listed');
      if (methods.includes('google')) throw new HandoffError('google-already-linked');
    });

    await phase('link-google', async () => {
      await page.goto('/profile');
      await page.getByRole('button', { name: 'Link Google account' }).click();
      console.log('Handoff: complete Google sign-in with the dedicated Google test account.');
      await waitForPerson(page, (url) => url.origin !== appOrigin, 60_000);
      await waitForPerson(page, (url) => onApplicationPage(url) && url.pathname === '/profile');
      if (new URL(page.url()).searchParams.get('link') !== 'confirm') throw new HandoffError('link-not-pending');
    });

    await phase('confirm-link', async () => {
      await page.getByRole('button', { name: 'Link Google sign-in' }).click();
      await expect(page.getByRole('region', { name: /Confirm Google sign-in/ })).toBeHidden({ timeout: 30_000 });
      const methods = await linkedMethods(page);
      if (!methods.includes('email') || !methods.includes('google')) throw new HandoffError('methods-not-both-linked');
      await sameProfile();
    });

    await phase('google-returns-same-profile', async () => {
      await appOnlyLogout(page);
      console.log('Handoff: choose the same Google test account if Google asks.');
      await signInWith(page, 'Continue with Google');
      await sameProfile();
    });

    await phase('email-returns-same-profile', async () => {
      await appOnlyLogout(page);
      console.log('Handoff: sign in with the Dev email test account again.');
      await signInWith(page, 'Continue with email');
      await sameProfile();
    });
  } finally {
    const summary = summarizeRun({ check: 'dev-email-google-live-link', releaseSha, startedAt, phases,
      expected: linkPhaseNames });
    console.log(`GOOGLE_LIVE_RESULT ${JSON.stringify(summary)}`);
    if (resultPath) await writeFile(resultPath, `${JSON.stringify(summary, null, 2)}\n`, { mode: 0o600 });
  }
});
