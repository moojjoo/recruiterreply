// Live Google sign-in check for the deployed Dev site (#766).
//
// A person runs this in a visible browser and completes the Dev gate and every Google
// page by hand. The script only clicks RecruiterReply's own buttons and reads the result.
// It prints the release, the outcome, the phase, and a fixed reason code, and nothing else.
// Steps for the owner: docs/GOOGLE_COGNITO_LOGIN.md
//
// Exit codes: 0 pass, 1 fail, 2 not-run.

const DEV_ORIGIN = 'https://dev.recruiterreply.com';
const GITHUB_API = 'https://api.github.com/repos/moojjoo/recruiterreply';
const GOOGLE_HOST = 'accounts.google.com';
const APP_SESSION_COOKIE = '__Host-rr_session';
const EXIT_CODES = { pass: 0, fail: 1, 'not-run': 2 };
const DEFAULT_TIMEOUTS = { person: 10 * 60_000, app: 30_000 };

/** Ends the check with a fixed outcome. Never put page content or a URL in the reason. */
class Stop extends Error {
  constructor(outcome, reason) {
    super(reason);
    this.outcome = outcome;
    this.reason = reason;
  }
}

/** Says where a sign-in ended, or null while it is still in progress. */
function classifySignIn(url, appOrigin) {
  if (url.origin === appOrigin) {
    if (url.pathname === '/dashboard') return { outcome: 'pass', reason: 'app-session-created' };
    if (url.pathname === '/login' && url.searchParams.has('error')) return { outcome: 'fail', reason: 'app-refused-sign-in' };
    return null;
  }
  if (url.hostname === GOOGLE_HOST) {
    // Google can refuse a browser that a script opened. Do not work around that.
    if (/\/rejected$/.test(url.pathname)) return { outcome: 'not-run', reason: 'google-refused-this-browser' };
    if (/\/oauth\/error/.test(url.pathname)) return { outcome: 'fail', reason: 'google-configuration-error' };
    return null;
  }
  return url.pathname === '/error' ? { outcome: 'fail', reason: 'cognito-error-page' } : null;
}

/** Only the sign-in callback may carry a one-time code. No app page may carry a token. */
function exposesSecret(url, appOrigin) {
  if (url.origin !== appOrigin || url.pathname === '/api/auth/cognito/callback') return false;
  return /(?:^|[?&#])(?:token|access_token|id_token|refresh_token|code)=/.test(`${url.search}${url.hash}`);
}

async function runCheck(page, { origin, expectedEmail, timeouts = DEFAULT_TIMEOUTS, say = () => {} }) {
  let phase = 'dev-gate';
  let visitedGoogle = false;
  let secretInUrl = false;
  const googleButton = page.getByRole('button', { name: 'Continue with Google' });
  const account = () => page.evaluate(async () => {
    // A redirect means the Dev gate answered instead of the app; its status reads as 0.
    const response = await fetch('/api/auth/me', { redirect: 'manual' });
    return { status: response.status, body: response.ok ? await response.json() : null };
  });

  const signIn = async () => {
    await googleButton.click({ timeout: timeouts.app });
    await page.waitForURL((url) => url.origin !== origin || classifySignIn(url, origin) !== null,
      { timeout: timeouts.app, waitUntil: 'commit' }).catch(() => { throw new Stop('fail', 'sign-in-did-not-start'); });
    say('Complete the Google pages in the browser window. Use only the dedicated test account.');
    await page.waitForURL((url) => classifySignIn(url, origin) !== null,
      { timeout: timeouts.person, waitUntil: 'commit' }).catch(() => {
      throw new URL(page.url()).origin === origin
        ? new Stop('fail', 'app-did-not-finish-sign-in')
        : new Stop('not-run', 'google-pages-not-completed');
    });
    const result = classifySignIn(new URL(page.url()), origin);
    if (result.outcome !== 'pass') throw new Stop(result.outcome, result.reason);
    await page.getByRole('button', { name: 'Logout' }).waitFor({ timeout: timeouts.app })
      .catch(() => { throw new Stop('fail', 'dashboard-not-signed-in'); });

    const me = await account();
    if (me.status !== 200) throw new Stop('fail', 'app-session-rejected');
    if (String(me.body?.email).toLowerCase() !== expectedEmail.trim().toLowerCase()) throw new Stop('fail', 'unexpected-profile');
    const tokenInStorage = await page.evaluate(() => [localStorage, sessionStorage].some((storage) =>
      Object.entries(storage).some(([key, value]) => key === 'authToken' || /eyJ[\w-]+\.[\w-]+\.[\w-]+/.test(value))));
    if (tokenInStorage) throw new Stop('fail', 'token-in-browser-storage');
    if (secretInUrl) throw new Stop('fail', 'secret-in-app-url');
    const cookie = (await page.context().cookies()).find(({ name }) => name === APP_SESSION_COOKIE);
    if (!cookie?.httpOnly || !cookie.secure) throw new Stop('fail', 'session-cookie-not-protected');
    return me.body.id;
  };

  try {
    say('Complete the Dev site sign-in in the browser window.');
    await page.goto(`${origin}/login`);
    await page.waitForURL((url) => url.origin === origin && !url.pathname.startsWith('/_auth/'), { timeout: timeouts.person })
      .catch(() => { throw new Stop('not-run', 'dev-gate-not-completed'); });
    // Start watching only now, because the Dev gate can use Google too.
    page.on('framenavigated', (frame) => {
      if (frame !== page.mainFrame()) return;
      const url = new URL(frame.url());
      if (url.hostname === GOOGLE_HOST) visitedGoogle = true;
      if (exposesSecret(url, origin)) secretInUrl = true;
    });
    await page.goto(`${origin}/login`);
    if ((await account()).status !== 401) throw new Stop('fail', 'browser-was-not-signed-out');

    phase = 'first-sign-in';
    const firstId = await signIn();
    if (!visitedGoogle) throw new Stop('fail', 'google-was-not-used');

    phase = 'app-logout';
    await page.getByRole('button', { name: 'Logout' }).click();
    await page.waitForURL((url) => url.origin === origin && url.pathname === '/login', { timeout: timeouts.app })
      .catch(() => { throw new Stop('fail', 'logout-did-not-finish'); });
    // 401 comes from the app itself, so the Dev gate still lets this browser through.
    if ((await account()).status !== 401) throw new Stop('fail', 'logout-was-not-app-only');

    phase = 'return-sign-in';
    if (await signIn() !== firstId) throw new Stop('fail', 'returned-to-a-different-account');
    return { outcome: 'pass', phase: 'complete', reason: 'all-phases-passed' };
  } catch (error) {
    if (page.isClosed()) return { outcome: 'not-run', phase, reason: 'browser-closed' };
    if (error instanceof Stop) return { outcome: error.outcome, phase, reason: error.reason };
    // The original error can contain a URL or page text, so do not report it.
    return { outcome: phase === 'dev-gate' ? 'not-run' : 'fail', phase, reason: 'unexpected-error' };
  }
}

/** Builds the report. Only the deployed Dev site on a known release can pass or fail. */
function report(result, { origin, release, releaseAfter = release }) {
  let { outcome, phase, reason } = result;
  if (origin !== DEV_ORIGIN) [outcome, reason] = ['not-run', 'not-the-deployed-dev-site'];
  else if (!/^[0-9a-f]{40}$/.test(release ?? '')) [outcome, reason] = ['not-run', 'release-unknown'];
  else if (releaseAfter !== release) [outcome, reason] = ['not-run', 'release-changed-during-check'];
  return { check: 'dev-google-sign-in', release: release ?? null, outcome, phase, reason };
}

/** The newest successful Dev deployment that also published its release manifest. */
async function readDevRelease(request = fetch) {
  const get = async (path) => {
    const response = await request(`${GITHUB_API}${path}`, { headers: { Accept: 'application/vnd.github+json' } });
    if (!response.ok) throw new Error('GitHub did not return the Dev release.');
    return response.json();
  };
  try {
    for (const { id, sha } of await get('/deployments?environment=dev&per_page=10')) {
      const [status] = await get(`/deployments/${id}/statuses?per_page=1`);
      if (status?.state !== 'success') continue;
      const { artifacts } = await get(`/actions/artifacts?name=release-manifest-dev-${sha}&per_page=1`);
      if (artifacts.length > 0) return sha;
    }
  } catch {
    // Reported as release-unknown.
  }
  return null;
}

async function main() {
  const finish = (result, releases) => {
    const summary = report(result, { origin: DEV_ORIGIN, ...releases });
    console.log(JSON.stringify(summary));
    process.exitCode = EXIT_CODES[summary.outcome];
  };
  const release = await readDevRelease();
  const notRun = (reason) => finish({ outcome: 'not-run', phase: 'setup', reason }, { release });

  if (process.env.CI) return notRun('needs-a-person');
  const expectedEmail = process.env.DEV_GOOGLE_TEST_EMAIL;
  if (!expectedEmail) return notRun('test-account-not-named');
  if (!release) return notRun('release-unknown');

  let browser;
  try {
    const channel = process.argv.find((argument) => argument.startsWith('--channel='))?.split('=')[1] || 'chrome';
    browser = await require('@playwright/test').chromium.launch({ headless: false, channel });
  } catch {
    return notRun('browser-unavailable');
  }
  try {
    // A new context every time: no saved session can stand in for a sign-in.
    const page = await (await browser.newContext()).newPage();
    const result = await runCheck(page, { origin: DEV_ORIGIN, expectedEmail, say: (message) => console.error(message) });
    finish(result, { release, releaseAfter: await readDevRelease() });
  } finally {
    await browser.close();
  }
}

if (require.main === module) void main();

module.exports = { DEV_ORIGIN, classifySignIn, exposesSecret, readDevRelease, report, runCheck };
