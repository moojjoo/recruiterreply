import { expect, type Page } from '@playwright/test';
import { readFile, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { authDirectory } from '../../../playwright.auth.config';

// Run-scoped record of the application user seen before live QA. It lives in
// the run's authentication directory, which the workflow always removes.
const identityRecordPath = path.join(authDirectory, 'ci-identity.json');

type ApplicationIdentity = { id: string; email: string };

function expectedEmail() {
  const expected = (process.env.PLAYWRIGHT_EXPECTED_APP_EMAIL || process.env.PLAYWRIGHT_APP_USERNAME || '')
    .trim().toLowerCase();
  if (!expected) {
    throw new Error('PLAYWRIGHT_APP_USERNAME is required to verify the CI identity.');
  }
  return expected;
}

// Observe the application's own current-user bootstrap request, so the check
// follows the deployed API origin rather than assuming one.
export async function currentApplicationIdentity(page: Page): Promise<ApplicationIdentity> {
  const meResponse = page.waitForResponse(response => (
    new URL(response.url()).pathname.endsWith('/api/auth/me') && response.request().method() === 'GET'
  ), { timeout: 30_000 });
  await page.goto('/dashboard');
  const response = await meResponse;
  expect(response.status(), 'Current-user request did not succeed.').toBe(200);
  const body = await response.json() as { id?: unknown; email?: unknown };
  return { id: String(body.id ?? ''), email: String(body.email ?? '') };
}

// Never print the identity itself: the assertion messages are fixed strings.
export function assertExpectedIdentity(actual: ApplicationIdentity) {
  if (!actual.id) throw new Error('Current-user response has no user id.');
  if (actual.email.trim().toLowerCase() !== expectedEmail()) {
    throw new Error('Signed-in application user is not the expected CI identity.');
  }
}

export async function recordIdentityBeforeQa(page: Page) {
  const identity = await currentApplicationIdentity(page);
  assertExpectedIdentity(identity);
  await writeFile(identityRecordPath, JSON.stringify({ id: identity.id }), { mode: 0o600 });
}

export async function verifyIdentityAfterQa(page: Page) {
  const identity = await currentApplicationIdentity(page);
  assertExpectedIdentity(identity);
  const before = JSON.parse(await readFile(identityRecordPath, 'utf8')) as { id?: string };
  if (!before.id || before.id !== identity.id) {
    throw new Error('Application user changed during live QA.');
  }
}
