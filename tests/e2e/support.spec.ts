import { test, expect } from '../support/test';

// Support intake (#656). Routes answer 404 while SupportAgent:Enabled is off.
const ticket = {
  id: 't-1',
  status: 'open',
  message: 'How do I disconnect Gmail?',
  createdAt: '2026-12-15T12:00:00Z',
  resolvedAt: null,
};

const reviewItem = {
  ...ticket,
  userId: 'user-2',
  customerEmail: 'customer@example.com',
  outcome: 'draft',
  reason: 'ranked-retrieval',
  category: 'privacy',
  articleId: 'gmail',
  confidence: 1,
  draftText: 'Gmail access is separate from Google sign-in.',
  sources: [{ path: 'frontend/src/pages/PrivacyPolicy.tsx', section: '3. Google and Gmail Access' }],
  knowledgeVersion: 'test',
  reviewVerdict: null,
};

const metrics = {
  tickets: 1, open: 1, escalated: 0, escalationRate: 0, reviewed: 0, correct: 0, incorrect: 0,
  needsReview: 0, draftAccuracy: null, medianHoursToResolve: null, knowledgeVersion: 'test',
};

test.describe('support intake disabled', () => {
  test('support page shows Not Found while the feature is off', async ({ authedPage: page }) => {
    await page.goto('/support');
    await expect(page.getByRole('heading', { name: 'Page not found' })).toBeVisible();
  });
});

test.describe('support intake enabled', () => {
  test.use({
    apiRoutes: {
      'GET /support/tickets': { body: [ticket] },
      'POST /support/tickets': { status: 201, body: { ...ticket, id: 't-2', message: 'Another question' } },
    },
  });

  test('customer sends a request and sees history without any automated answer', async ({ authedPage: page }) => {
    await page.goto('/support');
    await expect(page.getByRole('heading', { name: 'Contact support' })).toBeVisible();
    await expect(page.getByText('How do I disconnect Gmail?')).toBeVisible();

    await page.getByRole('button', { name: 'Send request' }).click();
    await expect(page.getByText('Describe what you need help with.')).toBeVisible();

    const field = page.getByLabel('How can we help?');
    await field.fill('Another question');
    const sent = page.waitForRequest((r) => r.method() === 'POST' && r.url().endsWith('/api/support/tickets'));
    await page.getByRole('button', { name: 'Send request' }).click();
    expect((await sent).postDataJSON()).toEqual({ message: 'Another question' });
    await expect(page.getByRole('status').filter({ hasText: 'We received your request' })).toBeVisible();
    await expect(field).toHaveValue('');
    await expect(page.getByText('Gmail access is separate')).toHaveCount(0);
  });
});

test.describe('support review', () => {
  test('non-reviewers get Not Found', async ({ authedPage: page }) => {
    await page.goto('/owner/support');
    await expect(page.getByRole('heading', { name: 'Page not found' })).toBeVisible();
  });
});

test.describe('support review for a reviewer', () => {
  test.use({
    apiRoutes: {
      'GET /support/review': { body: [reviewItem] },
      'GET /support/review/metrics': { body: metrics },
      'POST /support/review/t-1': { body: { ...reviewItem, reviewVerdict: 'correct' } },
    },
  });

  test('reviewer sees the draft with sources and records a verdict', async ({ authedPage: page }) => {
    await page.goto('/owner/support');
    await expect(page.getByRole('heading', { name: 'Support review' })).toBeVisible();
    await expect(page.getByText('customer@example.com', { exact: false })).toBeVisible();
    await expect(page.getByText('Gmail access is separate from Google sign-in.')).toBeVisible();
    await expect(page.getByText('3. Google and Gmail Access')).toBeVisible();

    const saved = page.waitForRequest((r) => r.method() === 'POST' && r.url().endsWith('/api/support/review/t-1'));
    await page.getByRole('button', { name: 'Draft correct' }).click();
    expect((await saved).postDataJSON()).toEqual({ verdict: 'correct', resolve: false });
    await expect(page.getByRole('status').filter({ hasText: 'Review saved.' })).toBeVisible();
  });
});
