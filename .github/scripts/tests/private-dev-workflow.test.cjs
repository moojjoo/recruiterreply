'use strict';
const {test} = require('node:test');
const assert = require('node:assert/strict');
const {readFileSync} = require('node:fs');
const {join} = require('node:path');

const root = join(__dirname, '../..');
const build = readFileSync(join(root, 'workflows/build.yml'), 'utf8');
const promote = readFileSync(join(root, 'workflows/promote.yml'), 'utf8');
const dispatcher = readFileSync(join(root, 'workflows/dispatch-lower-acceptance.yml'), 'utf8');
const authenticated = readFileSync(join(root, 'workflows/playwright-authenticated.yml'), 'utf8');
const authenticatedSetup = readFileSync(join(root, '../tests/e2e/authenticated/auth.setup.ts'), 'utf8');

test('Dev deployment remains opt-in and mints only short-lived OIDC smoke credentials', () => {
  assert.match(build, /DEV_AUTHENTICATED_SMOKE_READY == 'true'/);
  assert.ok(promote.includes('DEV_SMOKE_EMAIL: ${{ secrets.DEV_SMOKE_EMAIL && secrets.DEV_SMOKE_PASSWORD && secrets.DEV_SMOKE_EMAIL || secrets.PLAYWRIGHT_USERNAME }}'));
  assert.ok(promote.includes('DEV_SMOKE_PASSWORD: ${{ secrets.DEV_SMOKE_PASSWORD && secrets.DEV_SMOKE_EMAIL && secrets.DEV_SMOKE_PASSWORD || secrets.PLAYWRIGHT_PASSWORD }}'));
  assert.doesNotMatch(build, /DEV_SMOKE_(SESSION_COOKIE|API_TOKEN)/);
  assert.match(promote, /id-token: write/);
  assert.match(promote, /audience=recruiterreply-dev-smoke/);
  const deploy = promote.indexOf('- name: Deploy backend container on EC2');
  const authenticatedSmoke = promote.indexOf('- name: Verify private Dev deployed release identity');
  assert.ok(deploy >= 0 && authenticatedSmoke > deploy, 'machine OIDC health must run after the selected backend is deployed');
  const deployedIdentityStep = promote.slice(authenticatedSmoke, promote.indexOf('\n      - name:', authenticatedSmoke + 1));
  assert.match(deployedIdentityStep, /API_BASE_URL: \$\{\{ inputs\.api_base_url \}\}/);
  assert.match(deployedIdentityStep, /S3_FRONTEND_BUCKET: \$\{\{ vars\.S3_FRONTEND_BUCKET \}\}/);
  assert.match(promote, /DEV_SMOKE_OIDC_TOKEN="\$token" node \.github\/scripts\/private-dev-smoke\.cjs --authenticated/);
  assert.match(dispatcher, /deployed_sha:\$deployed_sha,backend_digest:\$backend_digest,test_revision:\$test_revision/);
  assert.match(promote, /DEV_CLOUDFRONT_DOMAIN: \$\{\{ vars\.DEV_CLOUDFRONT_DOMAIN \}\}/);
});

test('authenticated acceptance is exact-release bound and shares the deployment lease', () => {
  for (const input of ['deployed_sha', 'backend_digest', 'test_revision']) {
    assert.match(authenticated, new RegExp(`\\n      ${input}:`));
  }
  assert.match(authenticated, /ref: \$\{\{ github\.sha \}\}/);
  assert.match(authenticated, /ref: \$\{\{ needs\.preflight\.outputs\.acceptance_revision \}\}/);
  assert.doesNotMatch(authenticated, /ref: \$\{\{ needs\.preflight\.outputs\.test_revision \}\}/);
  assert.doesNotMatch(authenticated, /ref: \$\{\{ inputs\.test_revision \}\}/);
  assert.match(authenticated, /group: recruiterreply-shared-host-promotions/);
  assert.doesNotMatch(authenticated, /\$\{\{ runner\.temp \}\}/);
  assert.match(authenticated, /name: exact-release-acceptance-\$\{\{ inputs\.environment \}\}-\$\{\{ inputs\.deployed_sha \}\}/);
  assert.doesNotMatch(authenticated, /deployment_status:/);
});

test('credentialed acceptance executes only a main-ancestor revision after secretless provenance checks', () => {
  const preflight = authenticated.slice(authenticated.indexOf('  preflight:'), authenticated.indexOf('\n  test:'));
  const credentialed = authenticated.slice(authenticated.indexOf('\n  test:'));
  const browserStep = credentialed.indexOf('- name: Run authenticated browser validation');
  assert.ok(browserStep > 0);
  assert.doesNotMatch(preflight, /environment: \$\{\{ inputs\.environment \}\}/);
  assert.doesNotMatch(preflight, /secrets\./);
  assert.match(preflight, /github\.ref == 'refs\/heads\/main'/);
  assert.match(preflight, /github\.repository == 'moojjoo\/recruiterreply'/);
  assert.match(preflight, /--arg expectedRepository "moojjoo\/recruiterreply"/);
  assert.match(preflight, /--argjson expectedRepositoryId 1273232896/);
  assert.match(preflight, /compare\/\$\{TEST_REVISION\}\.\.\.\$\{GITHUB_SHA\}/);
  assert.match(preflight, /commits\/\$\{GITHUB_SHA\}/);
  assert.match(preflight, /verify-trust/);
  assert.match(preflight, /assess-build-run/);
  assert.match(preflight, /for attempt in \$\(seq 1 31\)/);
  assert.match(preflight, /actions\/runs\/\$\{build_run_id\}\/attempts\/\$\{build_run_attempt\}/);
  assert.match(preflight, /Trusted build run did not complete successfully within the five-minute retry window/);
  assert.match(preflight, /workflow_run\.head_branch == "main"/);
  assert.match(preflight, /workflow_run\.head_sha == \$sha/);
  assert.match(credentialed, /npm ci --ignore-scripts/);
  assert.match(credentialed, /TEST_REVISION remains exact-release evidence, not executable code/);
  assert.doesNotMatch(credentialed.slice(0, browserStep), /secrets\./);
  assert.match(credentialed.slice(browserStep), /PLAYWRIGHT_USERNAME: \$\{\{ secrets\.PLAYWRIGHT_USERNAME \}\}/);
  assert.match(credentialed, /EXPECTED_MANIFEST_HASH/);
  assert.match(credentialed, /test "\$actual_hash" = "\$EXPECTED_MANIFEST_HASH"/);
  // Per-journey outcomes come from the report; skipped work cannot pass.
  assert.match(credentialed, /exact-release-acceptance\.cjs record-report/);
  assert.doesNotMatch(credentialed, /exact-release-acceptance\.cjs record passed/);
  assert.match(credentialed, /rm -rf -- "\$PLAYWRIGHT_AUTH_DIR" "\$RUNNER_TEMP\/playwright-auth-results\.json"/);
});

test('application login waits for an allowlisted credential destination', () => {
  assert.match(authenticatedSetup, /isAllowedCredentialDestination\(url\) \|\|/);
  assert.match(authenticatedSetup, /isAuthenticatedApplicationDestination\(url, applicationOrigin\)/);
  assert.match(authenticatedSetup, /waitForApprovedNavigation/);
  assert.match(authenticatedSetup, /timeout: 30_000, waitUntil: 'commit'/);
  assert.match(authenticatedSetup, /callbacks contain one-time code\/state values/);
  assert.doesNotMatch(authenticatedSetup, /url\.origin !== applicationOrigin \|\|/);
  assert.match(authenticatedSetup, /testInfo\.retry > 0/);
  assert.match(authenticatedSetup, /setup\.setTimeout\(180_000\)/);
});

test('Production promotion retains its independent public smoke path', () => {
  assert.match(promote, /if: inputs\.environment == 'prod'/);
  assert.match(promote, /FRONTEND_URL: \$\{\{ inputs\.frontend_url \}\}/);
  assert.doesNotMatch(promote, /DEV_SMOKE_(SESSION_COOKIE|API_TOKEN)/);
});

test('Dev no-op promotions never dispatch acceptance for an undeployed rebuilt digest', () => {
  const start = dispatcher.indexOf('- name: Dispatch authenticated lower-environment validation');
  assert.ok(start >= 0);
  const dispatch = dispatcher.slice(start);
  const condition = dispatch.match(/\n        if: ([^\n]+)/)?.[1];
  assert.equal(condition, "inputs.environment == 'dev' && inputs.already_deployed == 'false'");
  // Evaluate the actual YAML expression against the GitHub Actions string outputs.
  const evaluate = (environment, alreadyDeployed) => {
    const expression = condition
      .replaceAll('inputs.environment', JSON.stringify(environment))
      .replaceAll('inputs.already_deployed', JSON.stringify(alreadyDeployed));
    return require('node:vm').runInNewContext(expression);
  };
  assert.equal(evaluate('dev', 'false'), true, 'fresh/forced Dev promotion dispatches');
  assert.equal(evaluate('dev', 'true'), false, 'no-op Dev promotion must not dispatch');
  assert.equal(evaluate('dev', ''), false, 'missing decision fails closed');
  assert.equal(evaluate('dev', 'unknown'), false, 'unknown decision fails closed');
  assert.equal(evaluate('prod', 'false'), false);
  assert.equal(evaluate('test', 'false'), false, 'Test is retired (#831)');
  assert.equal(evaluate('test', 'true'), false, 'Test is retired (#831)');
});

test('the Dev caller dispatches acceptance with the promotion outputs', () => {
  assert.match(promote, /already_deployed: \$\{\{ steps\.idempotency\.outputs\.already_deployed \}\}/);
  assert.match(promote, /backend_digest: \$\{\{ steps\.image-digest\.outputs\.digest \}\}/);
  for (const [workflow, job, promotion, environment] of [
    [build, 'dispatch-dev-acceptance', 'deploy-dev', 'dev'],
  ]) {
    const start = workflow.indexOf(`\n  ${job}:`);
    assert.ok(start >= 0, job);
    const caller = workflow.slice(start).split(/\n\n/)[0];
    assert.match(caller, /uses: \.\/\.github\/workflows\/dispatch-lower-acceptance\.yml/);
    // A job-level `if` would skip the later jobs that need this one on a no-op.
    assert.doesNotMatch(caller, /\n    if:/);
    assert.ok(caller.includes(`environment: ${environment}`));
    assert.ok(caller.includes(`already_deployed: \${{ needs.${promotion}.outputs.already_deployed }}`));
    assert.ok(caller.includes(`backend_digest: \${{ needs.${promotion}.outputs.backend_digest }}`));
  }
});

test('a failed acceptance dispatch still blocks Dev readiness and issue closeout', () => {
  assert.match(build, /\n  dev-ready-notification:\n    needs: \[deploy-dev, dispatch-dev-acceptance, verify-dev-seo-http\]/);
  assert.doesNotMatch(build, /reconcile-dev-issues\.cjs|PROJECTS_WRITE_TOKEN/);
  // The closeout tests require the dispatch job and step to have succeeded.
  assert.match(build, /"\$DISPATCH" != 'success'/);
});

test('Dev no-op reports not-run without manufacturing acceptance and keeps deliberate revalidation', () => {
  const start = promote.indexOf('- name: Report Dev no-op acceptance status');
  const end = promote.indexOf('\n  dev-browser-smoke:', start);
  assert.ok(start >= 0 && end > start);
  const step = promote.slice(start, end);
  assert.match(step, /if: inputs\.environment == 'dev' && steps\.idempotency\.outputs\.already_deployed == 'true'/);
  assert.match(step, /not run \(idempotent promotion\)/);
  assert.match(step, /not a new acceptance pass/);
  assert.doesNotMatch(step, /record passed|createWorkflowDispatch|curl|upload-artifact/);
  assert.match(authenticated, /workflow_dispatch:/);
  for (const field of ['deployed_sha', 'backend_digest', 'test_revision']) {
    assert.match(authenticated, new RegExp(field + ':\\n[^\\n]*\\n        required: true'));
  }
});

test('Dev browser follows existing reusable promotion without a second permission-bearing call', () => {
  const caller = build.slice(build.indexOf('  deploy-dev:'), build.indexOf('  verify-dev-seo-http:'));
  assert.match(caller, /uses: \.\/\.github\/workflows\/promote\.yml/);
  assert.match(caller, /verify_dev_browser: true/);
  assert.doesNotMatch(build, /authenticated-dev-playwright:|ACTIONS_ID_TOKEN_REQUEST_TOKEN|^\s{10}DEV_SMOKE_PASSWORD:/m);
  assert.match(build, /needs\.deploy-dev\.outputs\.authenticated_browser == 'success'/);
  const browser = promote.slice(promote.indexOf('  dev-browser-smoke:'));
  assert.match(browser, /needs: promote/);
  assert.match(browser, /needs\.promote\.result == 'success'/);
  assert.match(browser, /inputs\.environment == 'dev'/);
  assert.match(browser, /github\.ref == 'refs\/heads\/main'/);
  assert.match(browser, /inputs\.sha == github\.sha/);
  assert.match(browser, /claims\.job_workflow_ref !== "moojjoo\/recruiterreply\/\.github\/workflows\/promote\.yml@refs\/heads\/main"/);
  assert.match(browser, /echo "result=success" >> "\$GITHUB_OUTPUT"/);
  assert.doesNotMatch(browser, /configure-aws-credentials|aws ssm|actions: write|deployments: read/);
});

test('only the guarded Dev smoke step consumes the two explicitly mapped secrets', () => {
  const caller = build.slice(build.indexOf('  deploy-dev:'), build.indexOf('  verify-dev-seo-http:'));
  const mapping = caller.slice(caller.indexOf('    secrets:'), caller.indexOf('    with:'));
  assert.deepEqual([...mapping.matchAll(/^      ([A-Z_]+):/gm)].map(x => x[1]), ['CALLER_DEV_SMOKE_EMAIL', 'CALLER_DEV_SMOKE_PASSWORD']);
  assert.doesNotMatch(caller, /secrets: inherit/);
  const browser = promote.slice(promote.indexOf('  dev-browser-smoke:'));
  assert.doesNotMatch(promote.slice(0, promote.indexOf('  dev-browser-smoke:')), /secrets\.CALLER_DEV_SMOKE_/);
  assert.match(browser, /inputs\.environment == 'dev'/);
  assert.match(browser, /CALLER_DEV_SMOKE_EMAIL: \$\{\{ secrets\.CALLER_DEV_SMOKE_EMAIL \}\}/);
  assert.match(browser, /CALLER_DEV_SMOKE_PASSWORD: \$\{\{ secrets\.CALLER_DEV_SMOKE_PASSWORD \}\}/);
  assert.match(browser, /unset CALLER_DEV_SMOKE_EMAIL CALLER_DEV_SMOKE_PASSWORD/);
  assert.ok(browser.indexOf('No complete credential pair') < browser.indexOf('response=$(curl'));
});
