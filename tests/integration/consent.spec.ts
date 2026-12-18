import { execFileSync } from 'node:child_process';
import { expect, test } from '@playwright/test';

test('rejecting optional cookies persists a consent event through the real API', async ({ page, request, baseURL }) => {
  const endpoint = new URL('/api/consent-events', baseURL);
  await page.context().route('**/*', route =>
    new URL(route.request().url()).origin === endpoint.origin ? route.continue() : route.abort());
  await page.goto('/');
  const submitted = page.waitForResponse(response =>
    response.url() === endpoint.href && response.request().method() === 'POST');
  await page.getByRole('button', { name: 'Reject Optional' }).click();
  const response = await submitted;
  expect(response.status()).toBe(204);
  const event = response.request().postDataJSON();
  expect(event).toMatchObject({ action: 'reject', analyticsEnabled: false, policyVersion: 1 });

  // Read the entire fresh table independently. Never interpolate browser data into SQL.
  const row = execFileSync('psql', ['-XAtw', '-d', 'rr_browser', '-c',
    'SELECT event_id, consent_id, action, analytics_enabled, policy_version FROM consent_audit_events'],
    { encoding: 'utf8' });
  expect(row.trim()).toBe([event.eventId, event.consentId, 'reject', 'f', '1'].join('|'));

  // This write-only endpoint reads the persisted event before accepting a retry.
  const retry = await request.post('/api/consent-events', { data: event });
  expect(retry.status()).toBe(204);
  const conflict = await request.post('/api/consent-events', { data: { ...event, action: 'withdraw' } });
  expect(conflict.status()).toBe(409);
});
