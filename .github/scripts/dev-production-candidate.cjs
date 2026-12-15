'use strict';

const assert = require('node:assert/strict');
const {assessBuildRun, requiredJourneys} = require('./exact-release-acceptance.cjs');
const shaPattern = /^[a-f0-9]{40}$/;

// collect-dev-production-candidate.cjs resolves the latest Dev deployment and
// status from fresh GitHub API data, without skipping pending/failed ones.
// This module verifies evidence only and never deploys.
function verifyCandidate({expectedSha, repoId, deployment, status, manifest, build, release,
  run, artifact, outcome}) {
  assert.ok(shaPattern.test(expectedSha ?? ''), 'Full approved SHA required');
  assert.ok(Number.isSafeInteger(repoId) && repoId > 0, 'Known repository required');
  assert.equal(deployment?.environment, 'dev', 'Not a Dev deployment');
  assert.equal(deployment.sha, expectedSha, 'Latest Dev SHA changed');
  assert.ok(deployment.url && deployment.url === status?.deployment_url, 'Dev status mismatch');
  assert.equal(status.state, 'success', 'Latest Dev deployment not successful');
  assert.equal(manifest?.environment, 'dev', 'Release is not Dev');
  assert.equal(manifest.sha, expectedSha, 'Release SHA mismatch');
  assert.equal(manifest.status, 'success', 'Release manifest not successful');
  const digest = manifest.backend_digest;
  assert.equal(assessBuildRun(build, release, repoId, manifest, {
    PLAYWRIGHT_ENV: 'dev', DEPLOYED_SHA: expectedSha, BACKEND_DIGEST: digest,
    TEST_REVISION: expectedSha, ACCEPTANCE_REVISION: expectedSha,
  }), 'success', 'Build still pending');

  assert.equal((run?.path || '').split('@')[0], '.github/workflows/playwright-authenticated.yml',
    'Untrusted acceptance workflow');
  assert.equal(run.repository?.id, repoId, 'Wrong acceptance repository');
  assert.equal(run.head_branch, 'main', 'Acceptance not on main');
  assert.equal(run.event, 'workflow_dispatch', 'Unexpected acceptance event');
  assert.equal(run.status, 'completed', 'Acceptance not complete');
  assert.equal(run.conclusion, 'success', 'Acceptance run did not pass');
  // The current outcome has no run-attempt field. Reject reruns rather than
  // equating previous-attempt artifacts with the latest result.
  assert.equal(run.run_attempt, 1, 'Reruns require attempt-bound evidence');
  assert.ok(Number.isSafeInteger(run.id) && run.id > 0, 'Missing acceptance run ID');
  assert.ok(shaPattern.test(run.head_sha ?? ''), 'Missing acceptance revision');
  assert.equal(artifact?.name, 'exact-release-acceptance-dev-' + expectedSha, 'Wrong acceptance artifact');
  assert.equal(artifact.expired, false, 'Acceptance expired');
  assert.equal(artifact.workflow_run?.id, run.id, 'Acceptance artifact run mismatch');
  assert.equal(artifact.workflow_run.head_repository_id, repoId, 'Acceptance artifact repository mismatch');
  assert.equal(artifact.workflow_run.head_branch, 'main', 'Acceptance artifact not on main');
  assert.equal(artifact.workflow_run.head_sha, run.head_sha, 'Acceptance artifact revision mismatch');
  assert.equal(outcome?.schema_version, 2, 'Unsupported acceptance schema');
  assert.equal(outcome.status, 'passed', 'Acceptance outcome did not pass');
  // Skipped or missing journeys can never satisfy promotion eligibility.
  assert.ok(Array.isArray(outcome.journeys) && outcome.journeys.length > 0, 'Acceptance has no journey outcomes');
  for (const journey of outcome.journeys) {
    assert.equal(journey?.status, 'passed', 'Acceptance journey did not pass');
  }
  for (const title of requiredJourneys) {
    assert.ok(outcome.journeys.some(journey => String(journey.journey).endsWith(title)),
      'Required acceptance journey missing');
  }
  assert.equal(outcome.environment, 'dev', 'Outcome is not Dev');
  assert.equal(outcome.deployedSha, expectedSha, 'Accepted release SHA mismatch');
  assert.equal(outcome.testRevision, expectedSha, 'Tested revision mismatch');
  assert.equal(outcome.backendDigest, digest, 'Accepted backend digest mismatch');
  assert.equal(outcome.acceptanceRevision, run.head_sha, 'Outcome harness revision mismatch');
  return {sha: expectedSha, backendDigest: digest, acceptanceRunId: run.id};
}

module.exports = {verifyCandidate};
