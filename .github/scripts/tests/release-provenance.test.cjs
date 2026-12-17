'use strict';

const assert = require('node:assert/strict');
const {existsSync, readFileSync} = require('node:fs');
const {join} = require('node:path');
const test = require('node:test');

const root = join(__dirname, '../..');
const build = readFileSync(join(root, 'workflows/build.yml'), 'utf8');
const promote = readFileSync(join(root, 'workflows/promote.yml'), 'utf8');

test('Dev verifies PRs once per ref and builds only on main pushes or manual dispatch', () => {
  const section = name => build.split(`\n${name}:\n`)[1].split(/\n\S/)[0].trimEnd().split('\n');
  assert.deepEqual(section('on'), [
    '  push:', '    branches: [main]',
    '  pull_request:', '    branches: [main]',
    '  workflow_dispatch:',
  ]);
  assert.deepEqual(section('concurrency'), [
    '  group: build-${{ github.ref }}',
    "  cancel-in-progress: ${{ github.ref != 'refs/heads/main' }}",
  ]);
  const guard = build.split('\n  build:\n')[1].split('\n    runs-on:')[0];
  assert.deepEqual(guard.trim().split('\n').map(line => line.trim()), [
    'needs: verify', 'if: >-', "github.ref == 'refs/heads/main' &&",
    "(github.event_name == 'push' || github.event_name == 'workflow_dispatch')",
  ]);
});

test('Dev build records and attests backend and frontend provenance', () => {
  assert.match(build, /attestations: write/);
  assert.match(build, /actions\/attest-build-provenance@9d57eef8c06cd9d6b433effeeb7a6a77b3ff94ad/);
  assert.match(build, /backend-release-\$\{\{ github\.sha \}\}/);
  assert.match(build, /frontend-build-manifest\.json/);
  assert.match(build, /source_sha/);
});

test('promotion verifies the build manifests before deploying the digest', () => {
  assert.match(promote, /backend-release-\$\{\{ inputs\.sha \}\}/);
  assert.match(promote, /\.repository == \$repository/);
  assert.match(promote, /\.source_sha == \$sha/);
  assert.match(promote, /backend_image=\$ECR_REGISTRY\/\$BACKEND_IMAGE_NAME@\$ECR_RESULT/);
  assert.doesNotMatch(promote, /backend_image=\$ECR_REGISTRY\/\$BACKEND_IMAGE_NAME:\$SHA/);
});

test('build records an aggregate release manifest and promotion verifies it', () => {
  assert.match(build, /name: release-manifest-\$\{\{ github\.sha \}\}/);
  assert.match(build, /schema_version:1/);
  assert.match(promote, /name: release-manifest-\$\{\{ inputs\.sha \}\}/);
  assert.match(promote, /\.build_run_id == \(\$run_id\|tonumber\)/);
  assert.match(promote, /\.status == "built"/);
});

test('all shared-host promotions use one non-canceling lock', () => {
  assert.match(promote, /group: recruiterreply-shared-host-promotions/);
  assert.match(promote, /cancel-in-progress: false/);
  assert.doesNotMatch(readFileSync(join(root, 'workflows/promote-prod.yml'), 'utf8'), /group: promote-prod/);
});

test('promotion idempotency requires the verified environment release manifest', () => {
  assert.match(promote, /name: Detect already deployed release/);
  assert.match(promote, /release-manifest-\$\{process\.env\.ENVIRONMENT\}-\$\{process\.env\.SHA\}/);
  assert.match(promote, /actions\.listArtifactsForRepo/);
  assert.match(promote, /artifact\.expired === false/);
  assert.doesNotMatch(promote, /listDeployments/);
  assert.match(promote, /skipping redeployment/);
});

test('deployed release manifests bind the exact workflow run attempt', () => {
  assert.match(promote, /run_id:\(\$run_id\|tonumber\)/);
  assert.match(promote, /run_attempt:\(\$run_attempt\|tonumber\)/);
  assert.match(promote, /GITHUB_RUN_ATTEMPT/);
});

test('Dev promotion configures the runtime frontend for Cognito auth', () => {
  const buildWorkflow = readFileSync(join(root, 'workflows/build.yml'), 'utf8');
  assert.match(buildWorkflow, /auth_mode: cookie/);
  assert.equal(existsSync(join(root, 'workflows/promote-test.yml')), false, 'Test promotion is retired (#831)');
  assert.match(promote, /__RUNTIME_AUTH_MODE__/);
  assert.match(promote, /AUTH_MODE must be cookie or legacy/);
});
