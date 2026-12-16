import { test, expect } from '../support/test';
import type { Page, Locator } from '@playwright/test';

const origin = 'http://127.0.0.1:4187';
const request = {
  id: 'pilot-ticket', status: 'open', message: 'Please refund my last payment',
  createdAt: '2026-01-01T00:00:00Z', resolvedAt: null,
};
const escalation = {
  ...request, userId: 'synthetic-a', customerEmail: 'synthetic@example.invalid',
  outcome: 'escalate', reason: 'human-only-policy', category: 'billing',
  articleId: 'billing', confidence: 1, draftText: 'Synthetic human handoff only.',
  sources: [{ path: 'frontend/src/pages/Terms.tsx', section: 'Billing' }],
  knowledgeVersion: 'synthetic-pilot', reviewVerdict: null,
};
const metrics = {
  tickets: 1, open: 1, escalated: 1, escalationRate: 1, reviewed: 0, correct: 0, incorrect: 0,
  needsReview: 0, draftAccuracy: null, medianHoursToResolve: null, knowledgeVersion: 'synthetic-pilot',
};

test.beforeEach(async ({ authedPage: page, baseURL }) => {
  // Fail closed if invoked under a config other than the dedicated local pilot.
  expect(baseURL).toBe(origin);
  // Seed an explicit synthetic opt-out; the unrelated cookie dialog must not
  // obscure or steal keyboard focus from the support workflow.
  await page.addInitScript(() => localStorage.setItem('rr-cookie-consent-v1',
    JSON.stringify({ version: 1, analytics: false, timestamp: '2026-01-01T00:00:00Z' })));
  await page.context().route('**/*', async route => {
    if (new URL(route.request().url()).origin !== origin) {
      await route.abort('blockedbyclient');
      return;
    }
    await route.continue();
  });
});

async function tabTo(page: Page, target: Locator, maxTabs = 50) {
  for (let i = 0; i < maxTabs; i++) {
    if (await target.evaluate(el => el === document.activeElement)) return;
    await page.keyboard.press('Tab');
  }
  await expect(target).toBeFocused();
}

async function assertReflow(page: Page) {
  const overflows = await page.locator('main').evaluate(el => el.scrollWidth > el.clientWidth + 1);
  expect(overflows, 'support content horizontally overflows its main landmark').toBe(false);
}

test.describe('customer accessibility and draft-only isolation', () => {
  test.use({
    apiRoutes: {
      'GET /support/tickets': { body: [request] },
      'POST /support/tickets': { status: 201, body: request },
    },
  });

  test('keyboard submission, invalid state, announcement and narrow viewport', async ({ authedPage: page }) => {
    await page.setViewportSize({ width: 320, height: 900 });
    await page.goto('/support');
    const main = page.getByRole('main');
    await expect(main.getByRole('heading', { name: 'Contact support' })).toBeVisible();
    const field = main.getByRole('textbox', { name: 'How can we help?' });
    const submit = main.getByRole('button', { name: 'Send request' });
    await expect(field).toBeVisible();
    await expect(field).toHaveAttribute('required', '');
    await expect(main.getByText("Don't include passwords", { exact: false })).toBeVisible();
    await tabTo(page, field);
    await page.keyboard.press('Tab');
    await expect(submit).toBeFocused();
    await page.keyboard.press('Enter');
    await expect(field).toHaveAttribute('aria-invalid', 'true');
    await expect(main.getByText('Describe what you need help with.')).toBeVisible();

    await page.keyboard.press('Shift+Tab');
    await expect(field).toBeFocused();
    await page.keyboard.type('Please refund my last payment');
    await page.keyboard.press('Tab');
    const post = page.waitForRequest(r => r.method() === 'POST' && new URL(r.url()).pathname === '/api/support/tickets');
    await page.keyboard.press('Enter');
    expect((await post).postDataJSON()).toEqual({ message: request.message });
    await expect(main.getByRole('status').filter({ hasText: 'We received your request' })).toBeVisible();
    await expect(field).toHaveValue('');
    await expect(main.getByText(request.message)).toBeVisible();
    await expect(main.getByText(escalation.draftText)).toHaveCount(0);
    await assertReflow(page);
  });

  test('field helper and validation are programmatically associated @release-blocker', async ({ authedPage: page }) => {
    await page.goto('/support');
    const field = page.getByRole('textbox', { name: 'How can we help?' });
    // Known source-review gap: TextArea currently renders helper/error without aria-describedby.
    await expect.soft(field).toHaveAccessibleDescription(/Don't include passwords/);
    await page.getByRole('button', { name: 'Send request' }).click();
    await expect(field).toHaveAttribute('aria-invalid', 'true');
    await expect(field).toHaveAccessibleDescription('Describe what you need help with.');
  });
});

test.describe('reviewer accessibility and synthetic operations', () => {
  test.use({
    apiRoutes: {
      'GET /support/review': { body: [escalation] },
      'GET /support/review/metrics': { body: metrics },
      'POST /support/review/pilot-ticket': { body: { ...escalation, reviewVerdict: 'needs-review' } },
    },
  });

  test('handoff, sources, keyboard verdict, queue toggles and metric unknown states', async ({ authedPage: page }) => {
    let current = { ...escalation, reviewVerdict: null as string | null, status: 'open' };
    await page.route('**/api/support/review?*', route => {
      const status = new URL(route.request().url()).searchParams.get('status');
      return route.fulfill({ json: current.status === status ? [current] : [] });
    });
    await page.route('**/api/support/review/pilot-ticket', async route => {
      const payload = route.request().postDataJSON();
      expect(payload).toEqual({ verdict: 'needs-review', resolve: false });
      current = { ...current, reviewVerdict: payload.verdict };
      await route.fulfill({ json: current });
    });
    await page.goto('/owner/support');
    const main = page.getByRole('main');
    await expect(main.getByRole('heading', { name: 'Support review' })).toBeVisible();
    await expect(main.getByText('Needs a person')).toBeVisible();
    await expect(main.getByText('frontend/src/pages/Terms.tsx', { exact: true })).toBeVisible();
    await expect(main.getByText('Synthetic human handoff only.')).toBeVisible();
    await expect(main.getByText('100%', { exact: true })).toBeVisible();
    await expect(main.getByText('Unknown', { exact: true })).toHaveCount(2);
    const toggles = main.getByRole('group', { name: 'Show requests' });
    const open = toggles.getByRole('button', { name: 'Open' });
    const resolved = toggles.getByRole('button', { name: 'Resolved' });
    await expect(open).toHaveAttribute('aria-pressed', 'true');
    await expect(resolved).toHaveAttribute('aria-pressed', 'false');
    const verdict = main.getByRole('group', { name: 'Review this draft' }).getByRole('button', { name: 'Needs more review' });
    await tabTo(page, verdict);
    await page.keyboard.press('Enter');
    await expect(main.getByRole('status')).toContainText('Review saved.');
    await expect(verdict).toHaveAttribute('aria-pressed', 'true');

    // Saving temporarily disables the focused button; find the toggle again using Tab.
    await tabTo(page, resolved);
    await page.keyboard.press('Enter');
    await expect(resolved).toHaveAttribute('aria-pressed', 'true');
    await expect(main.getByText('No resolved requests.')).toBeVisible();
    await page.keyboard.press('Shift+Tab');
    await expect(open).toBeFocused();
    await page.keyboard.press('Enter');
    await expect(main.getByText('Needs a person')).toBeVisible();
    await page.setViewportSize({ width: 320, height: 900 });
    await assertReflow(page);
  });
});

test('disabled and unauthorized pages do not render drafts', async ({ authedPage: page }) => {
  for (const path of ['/support', '/owner/support']) {
    await page.goto(path);
    await expect(page.getByRole('heading', { name: 'Page not found' })).toBeVisible();
    await expect(page.getByText(escalation.draftText)).toHaveCount(0);
  }
});

// Optional axe scan: point at a locally installed, pinned axe.min.js. A skipped
// scan is not an accessibility pass, and no code is downloaded by the test.
for (const [path, heading] of [['/support', 'Contact support'], ['/owner/support', 'Support review']]) {
  test.describe(`axe: ${path}`, () => {
    test.use({ apiRoutes: {
      'GET /support/tickets': { body: [request] },
      'GET /support/review': { body: [escalation] },
      'GET /support/review/metrics': { body: metrics },
    } });
    test('WCAG 2 A/AA, 2.1 A/AA and 2.2 AA checks', async ({ authedPage: page }) => {
      const script = process.env.RR_SUPPORT_AXE_PATH;
      test.skip(!script, 'Set RR_SUPPORT_AXE_PATH to a locally installed axe.min.js; scan required before approval.');
      await page.goto(path);
      await expect(page.getByRole('heading', { name: heading })).toBeVisible();
      await page.addScriptTag({ path: script! });
      const scan = async () => {
        const violations = await page.evaluate(async () => {
          const axe = (window as unknown as { axe: { run: (options: object) => Promise<{ violations: { id: string; impact: string }[] }> } }).axe;
          const result = await axe.run({ runOnly: { type: 'tag', values: ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa'] } });
          return result.violations.map(({ id, impact }) => ({ id, impact }));
        });
        expect(violations).toEqual([]);
      };
      await scan();
      if (path === '/support') {
        await page.getByRole('button', { name: 'Send request' }).click();
        await expect(page.getByRole('textbox', { name: 'How can we help?' })).toHaveAttribute('aria-invalid', 'true');
        await scan();
      }
    });
  });
}
