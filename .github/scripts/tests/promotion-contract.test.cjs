'use strict';

const assert = require('node:assert/strict');
const {readFileSync} = require('node:fs');
const {join} = require('node:path');
const test = require('node:test');
const {
  documentedDispatches,
  unsupportedDispatchInputs,
  workflowDispatchInputs,
} = require('../promotion-contract.cjs');

const root = join(__dirname, '../..');
const skill = readFileSync(join(root, '../.agents/skills/promote-build/SKILL.md'), 'utf8');
const workflows = {
  'promote-prod.yml': readFileSync(join(root, 'workflows/promote-prod.yml'), 'utf8'),
};

test('promotion instructions use only declared workflow_dispatch inputs', () => {
  assert.deepEqual(unsupportedDispatchInputs(skill, workflows), []);
  assert.deepEqual(documentedDispatches(skill), [
    {workflow: 'promote-prod.yml', inputs: ['expected_sha']},
  ]);
});

test('promotion instructions preserve environment provenance and separate approval', () => {
  assert.match(skill, /Production resolves from `dev`/);
  assert.doesNotMatch(skill, /promote-test\.yml/);
  assert.match(skill, /exact-release Dev acceptance/);
  assert.match(skill, /different SHA is a release race/);
  assert.match(skill, /fails before promotion\s+if it differs from `expected_sha`/);
  assert.match(skill, /production is a separate, deliberate action/);
  assert.match(skill, /confirm the new successful `prod`\s+deployment records the expected Dev SHA/);
  assert.match(skill, /database_authorization/);
  assert.match(skill, /never infer database approval/);
});

test('promotion wrappers fail closed on invalid or stale expected SHAs before reuse', () => {
  for (const [name, workflow] of Object.entries(workflows)) {
    assert.match(workflow, /expected_sha:\n\s+description:/, name);
    assert.match(workflow, /expected_sha:\n(?:.|\n)*?required: true/, name);
  }
  const testWorkflow = workflows['promote-test.yml'];
  assert.match(testWorkflow, /EXPECTED_SHA: \$\{\{ inputs\.expected_sha \}\}/);
  assert.match(testWorkflow, /\^\[a-f0-9\]\{40\}\$/);
  assert.match(testWorkflow, /if \(deployment\.sha !== expectedSha\)/);
  assert.match(testWorkflow, /core\.setFailed\(`Release race:/);
  assert.ok(
    testWorkflow.indexOf('deployment.sha !== expectedSha') < testWorkflow.indexOf("core.setOutput('sha'"),
    'promote-test.yml must enforce the expected SHA before exposing it to the reusable promotion',
  );
});

test('Production promotes straight from exact-release Dev acceptance, never from Test', () => {
  const production = workflows['promote-prod.yml'];
  const resolve = production.slice(production.indexOf('  resolve-source:'), production.indexOf('  promote:'));
  assert.doesNotMatch(production, /environment = 'test'|environment: test\b/);
  assert.doesNotMatch(resolve, /listDeployments|'test'/);
  assert.match(resolve, /github\.ref != 'refs\/heads\/main'/);
  assert.match(resolve, /ref: \$\{\{ github\.sha \}\}/);
  assert.match(resolve, /APPROVED_SHA: \$\{\{ inputs\.expected_sha \}\}/);
  assert.match(resolve, /run: node \.github\/scripts\/collect-dev-production-candidate\.cjs/);
  assert.match(resolve, /sha: \$\{\{ steps\.release\.outputs\.sha \}\}/);
  assert.match(resolve, /backend_digest: \$\{\{ steps\.release\.outputs\.backend_digest \}\}/);
  assert.match(production,
    /expected_backend_digest: \$\{\{ needs\.resolve-source\.outputs\.backend_digest \}\}/);
  const promote = readFileSync(join(root, 'workflows/promote.yml'), 'utf8');
  assert.match(promote, /EXPECTED_BACKEND_DIGEST: \$\{\{ inputs\.expected_backend_digest \}\}/);
  assert.match(promote, /"\$DIGEST" != "\$EXPECTED_BACKEND_DIGEST"/);
});

test('Production promotes straight from exact-release Dev acceptance, never from Test', () => {
  const production = workflows['promote-prod.yml'];
  const resolve = production.slice(production.indexOf('  resolve-source:'), production.indexOf('  promote:'));
  assert.doesNotMatch(production, /environment = 'test'|environment: test\b/);
  assert.doesNotMatch(resolve, /listDeployments|'test'/);
  assert.match(resolve, /github\.ref != 'refs\/heads\/main'/);
  assert.match(resolve, /ref: \$\{\{ github\.sha \}\}/);
  assert.match(resolve, /APPROVED_SHA: \$\{\{ inputs\.expected_sha \}\}/);
  assert.match(resolve, /run: node \.github\/scripts\/collect-dev-production-candidate\.cjs/);
  assert.match(resolve, /sha: \$\{\{ steps\.release\.outputs\.sha \}\}/);
  assert.match(resolve, /backend_digest: \$\{\{ steps\.release\.outputs\.backend_digest \}\}/);
  assert.match(production,
    /expected_backend_digest: \$\{\{ needs\.resolve-source\.outputs\.backend_digest \}\}/);
  const promote = readFileSync(join(root, 'workflows/promote.yml'), 'utf8');
  assert.match(promote, /EXPECTED_BACKEND_DIGEST: \$\{\{ inputs\.expected_backend_digest \}\}/);
  assert.match(promote, /"\$DIGEST" != "\$EXPECTED_BACKEND_DIGEST"/);
});

test('Production migration authorization is explicit and SHA-bound', () => {
  const production = workflows['promote-prod.yml'];
  assert.match(production, /database_authorization:/);
  assert.match(production, /migration_authorization: \$\{\{ inputs\.database_authorization \}\}/);
});

test('workflow input parser handles no inputs and declared inputs', () => {
  assert.deepEqual(workflowDispatchInputs('on:\n  workflow_dispatch:\npermissions:\n'), []);
  assert.deepEqual(workflowDispatchInputs(`on:
  workflow_dispatch:
    inputs:
      sha:
        required: true
      environment-name:
        required: false
permissions:
`), ['sha', 'environment-name']);
});

test('contract validator rejects unsupported inputs and missing workflows', () => {
  const markdown = [
    '`gh workflow run declared.yml --ref main -f sha=abc`',
    '`gh workflow run no-inputs.yml --ref main -f sha=abc`',
    '`gh workflow run missing.yml --ref main`',
  ].join('\n');
  const fixtureWorkflows = {
    'declared.yml': 'on:\n  workflow_dispatch:\n    inputs:\n      sha:\n        required: true\n',
    'no-inputs.yml': 'on:\n  workflow_dispatch:\n',
  };

  assert.deepEqual(unsupportedDispatchInputs(markdown, fixtureWorkflows), [
    'no-inputs.yml: unsupported documented input sha',
    'missing.yml: documented workflow is missing',
  ]);
});

test('contract validator rejects an omitted required input', () => {
  assert.deepEqual(unsupportedDispatchInputs(
    '`gh workflow run guarded.yml --ref main`',
    {'guarded.yml': 'on:\n  workflow_dispatch:\n    inputs:\n      expected_sha:\n        required: true\n'},
  ), ['guarded.yml: required input expected_sha is undocumented']);
});

test('contract validator rejects a documented workflow without manual dispatch', () => {
  assert.deepEqual(unsupportedDispatchInputs(
    '`gh workflow run push-only.yml --ref main`',
    {'push-only.yml': 'on:\n  push:\n    branches: [main]\n'},
  ), ['push-only.yml: workflow_dispatch is missing']);
});
