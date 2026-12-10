import assert from 'node:assert/strict';
import { chromium, expect } from '@playwright/test';

const browser = await chromium.launch();
try {
  const page = await browser.newPage({viewport: {width: 320, height: 700}});
  const origin = 'http://127.0.0.1:4182';
  const outside = [];
  await page.route('**/*', async (route) => {
    const url = new URL(route.request().url());
    if (url.origin !== origin || /^\/api(?:\/|$)/.test(url.pathname)) {
      outside.push(url.origin === origin ? 'API' : 'external');
      await route.abort();
    } else {
      await route.continue();
    }
  });
  await page.goto(origin + '/career-agent-preview');
  await page.getByRole('heading', {name: 'Career Agent: review an application'}).waitFor();
  const review = page.getByRole('button', {name: 'Mark sample reviewed'});
  assert.equal(await review.isDisabled(), true);
  await page.getByText('Complete the prior role’s end month.', {exact: false}).waitFor();
  const job = page.getByLabel('Job and employer');
  const contact = page.getByRole('checkbox', {name: /sample contact is current/i});
  await page.keyboard.press('Tab');
  await expect(job).toBeFocused();
  await page.keyboard.press('Tab');
  await expect(contact).toBeFocused();
  assert.equal(await contact.evaluate((input) => input.matches(':focus-visible')), true);
  const target = await contact.boundingBox();
  assert.ok(target && target.width >= 24 && target.height >= 24);
  await page.keyboard.press('Space');
  await expect(contact).toBeChecked();
  await page.getByLabel(/prior role end month/i).fill('2024-06');
  await page.getByText('Acknowledge the gap.', {exact: false}).waitFor();
  await page.getByRole('checkbox', {name: /I reviewed the gap/i}).check();
  const evidence = page.getByLabel(/evidence for the sample claim/i);
  await evidence.focus();
  await page.keyboard.press('End');
  await expect(evidence).toHaveValue('removed');
  await page.getByText('The unverified claim is excluded.').waitFor();
  await page.keyboard.press('Tab');
  await expect(review).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('status')).toHaveText('Sample packet reviewed. Nothing was submitted.');
  await expect(review).toBeFocused();
  await expect(review).toHaveAttribute('aria-disabled', 'true');
  await page.keyboard.press('Tab');
  await expect(page.getByRole('button', {name: 'Reset sample'})).toBeFocused();
  await page.getByLabel(/prior role end month/i).fill('2024-07');
  assert.equal(await review.isDisabled(), true);
  assert.equal(await page.getByText('Sample packet reviewed. Nothing was submitted.').count(), 0);
  await page.getByLabel('Job and employer').selectOption('support');
  await page.getByText(/position at Example Grove/).waitFor();
  assert.equal(await page.getByRole('checkbox', {name: /sample contact is current/i}).isChecked(), false);
  assert.equal(await review.isDisabled(), true);
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true);
  assert.deepEqual(outside, []);
  console.log('PASS 320px reflow, keyboard review and focus retention, reset and approval invalidation; zero API or external requests.');
} finally {
  await browser.close();
}
