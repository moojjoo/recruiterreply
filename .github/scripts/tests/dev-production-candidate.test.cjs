'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const {verifyCandidate} = require('../dev-production-candidate.cjs');
const sha = 'a'.repeat(40);
const revision = 'b'.repeat(40);
const digest = 'sha256:' + 'c'.repeat(64);
const link = 'https://api.github.test/repos/example/repo/deployments/1';
function fixture() {
  const main = {head_branch: 'main', repository: {id: 42}, status: 'completed',
    conclusion: 'success', run_attempt: 1};
  const source = {head_branch: 'main', head_repository_id: 42};
  return {
    expectedSha: sha, repoId: 42,
    deployment: {environment: 'dev', sha, url: link},
    status: {deployment_url: link, state: 'success'},
    manifest: {environment: 'dev', sha, status: 'success', backend_digest: digest, run_id: 10, run_attempt: 1},
    build: {...main, id: 10, head_sha: sha, event: 'push', path: '.github/workflows/build.yml'},
    release: {name: 'release-manifest-dev-' + sha, expired: false, workflow_run: {...source, id: 10, head_sha: sha}},
    run: {...main, id: 20, head_sha: revision, event: 'workflow_dispatch', path: '.github/workflows/playwright-authenticated.yml'},
    artifact: {name: 'exact-release-acceptance-dev-' + sha, expired: false, workflow_run: {...source, id: 20, head_sha: revision}},
    outcome: {schema_version: 2, status: 'passed', environment: 'dev', deployedSha: sha,
      testRevision: sha, backendDigest: digest, acceptanceRevision: revision,
      journeys: [{journey: 'dev-auth-setup › auth.setup.ts › verify CI identity before live QA', status: 'passed', attempts: 1}, {journey: 'dev-identity-after › identity-after.check.ts › verify CI identity after live QA', status: 'passed', attempts: 1}]},
  };
}

test('accepts only matching immutable Dev evidence', () => {
  assert.deepEqual(verifyCandidate(fixture()), {sha, backendDigest: digest, acceptanceRunId: 20});
});
for (const [label, mutate] of Object.entries({
  'newer Dev SHA': x => {x.deployment.sha = revision;},
  'latest Dev not successful': x => {x.status.state = 'pending';},
  'status from a different deployment': x => {x.status.deployment_url += '2';},
  'failed Dev build smoke': x => {x.build.conclusion = 'failure';},
  'mismatched build attempt': x => {x.build.run_attempt = 2;},
  'no acceptance artifact': x => {delete x.artifact;},
  'expired acceptance': x => {x.artifact.expired = true;},
  'untrusted workflow': x => {x.run.path = '.github/workflows/untrusted.yml';},
  'wrong artifact repository': x => {x.artifact.workflow_run.head_repository_id = 43;},
  'old acceptance attempt': x => {x.run.run_attempt = 2;},
  'failed acceptance workflow': x => {x.run.conclusion = 'failure';},
  'blocked acceptance payload': x => {x.outcome.status = 'blocked';},
  'mismatched digest': x => {x.outcome.backendDigest = 'sha256:' + 'd'.repeat(64);},
  'tested revision differs': x => {x.outcome.testRevision = revision;},
  'wrong deployed environment': x => {x.outcome.environment = 'test';},
  'legacy schema without journeys': x => {x.outcome.schema_version = 1; delete x.outcome.journeys;},
  'missing journeys': x => {delete x.outcome.journeys;},
  'skipped journey': x => {x.outcome.journeys[0].status = 'skipped';},
  'missing identity-after journey': x => {x.outcome.journeys.pop();},
})) {
  test('rejects ' + label, () => {
    const evidence = fixture();
    mutate(evidence);
    assert.throws(() => verifyCandidate(evidence));
  });
}
