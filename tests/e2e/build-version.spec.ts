import { expect, test } from '@playwright/test';

const sha = process.env.GITHUB_SHA;
const run = process.env.GITHUB_RUN_ID;
const digest = 'sha256:' + 'a'.repeat(64);

test('footer identifies the deployed build across publication, rollback and missing metadata', async ({ page, baseURL }) => {
  test.skip(!sha || !run, 'Build and test with GITHUB_SHA and GITHUB_RUN_ID set');
  const release = { sha, run, digest, version: 'v1.9.9' };
  let releases = [release, { ...release, sha: 'b'.repeat(40), version: 'v1.10.0' }];
  let manifest = { repository: 'moojjoo/recruiterreply', source_sha: sha, frontend_digest: digest };
  let failed = false;
  // Serve only local build assets and fixture responses under the Production hostname.
  await page.route('**/*', async route => {
    const url = new URL(route.request().url());
    if (url.hostname !== 'recruiterreply.com') return route.abort();
    if (url.pathname === '/config.js') return route.fulfill({
      contentType: 'application/javascript', body: 'window.__APP_CONFIG__ = { API_BASE_URL: "/api" };',
    });
    if (url.pathname === '/frontend-build-manifest.json') return route.fulfill({ json: manifest });
    if (url.pathname === '/api/public-releases') return failed ? route.abort() : route.fulfill({ json: releases });
    if (url.pathname.startsWith('/api/')) return route.fulfill({ status: 401 });
    const response = await page.request.get(new URL(url.pathname, baseURL).href);
    return route.fulfill({ response });
  });
  const footer = page.getByRole('contentinfo');
  const check = async (label: string) => {
    await page.goto('https://recruiterreply.com/');
    await expect(footer.getByTestId('build-version')).toHaveText(label);
    await expect(footer.getByTestId('build-version')).toBeVisible();
  };
  await check('Version v1.9.9');
  await page.getByRole('button', { name: 'Reject Optional' }).click();
  await page.setViewportSize({ width: 320, height: 640 });
  await page.evaluate(() => { document.documentElement.style.fontSize = '200%'; });
  expect(await footer.getByTestId('build-version').evaluate(el => el.scrollWidth <= el.clientWidth)).toBe(true);
  releases = [];
  await check('Production · Unreleased');
  releases = [{ ...release, run: 'stale' }];
  await check('Version unavailable');
  releases = [release];
  manifest = { ...manifest, frontend_digest: 'sha256:' + 'b'.repeat(64) };
  await check('Version unavailable');
  failed = true;
  await check('Version unavailable');
});
