import { test } from '@playwright/test';
import { verifyIdentityAfterQa } from './identity';

// Runs in its own project after every authenticated journey has finished.
test('verify CI identity after live QA', async ({ page }) => {
  await verifyIdentityAfterQa(page);
});
