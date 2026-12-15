'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const {REPOSITORY, REPOSITORY_ID, collectCandidate} = require('../collect-dev-production-candidate.cjs');

const sha = 'a'.repeat(40);
const newer = 'b'.repeat(40);
const digest = 'sha256:' + 'c'.repeat(64);
const at = minute => new Date(Date.UTC(2026, 0, 1, 12, minute)).toISOString();
const acceptanceArtifact = `exact-release-acceptance-dev-${sha}`;
const ACCEPTANCE = '.github/workflows/playwright-authenticated.yml';

// Mirrors real records: the build run creates the Dev deployment (101), then
// the acceptance job's `environment: dev` creates another one (102).
function world() {
  const w = {deployments: [], statuses: {}, jobs: {}, runs: {}, artifacts: {}, documents: {}, calls: []};
  w.addRun = (id, file, minute, extra = {}) => {
    w.runs[id] = {id, path: file, head_sha: sha, head_branch: 'main', event: 'workflow_dispatch',
      repository: {id: REPOSITORY_ID}, status: 'completed', conclusion: 'success', run_attempt: 1,
      created_at: at(minute), run_started_at: at(minute), ...extra};
    w.artifacts[id] = [];
  };
  w.addDeployment = (id, runId, name, minute, state = 'success') => {
    const jobId = id * 10;
    w.deployments.unshift({id, sha: w.runs[runId].head_sha, environment: 'dev', created_at: at(minute),
      url: `https://api.github.test/deployments/${id}`});
    w.jobs[jobId] = {id: jobId, run_id: runId, name, head_sha: w.runs[runId].head_sha,
      status: ['success', 'failure'].includes(state) ? 'completed' : state,
      created_at: at(minute), started_at: at(minute)};
    w.statuses[id] = [{id, state, created_at: at(minute), deployment_url: `https://api.github.test/deployments/${id}`,
      log_url: `https://github.com/${REPOSITORY}/actions/runs/${runId}/job/${jobId}`}];
  };
  w.addArtifact = (id, runId, name, document) => {
    w.artifacts[runId].push({id, name, expired: false, digest: `sha256:${id}`, workflow_run: {id: runId,
      head_branch: 'main', head_repository_id: REPOSITORY_ID, head_sha: w.runs[runId].head_sha}});
    w.documents[id] = document;
  };
  w.addRun(1, '.github/workflows/build.yml', 0);
  w.addDeployment(101, 1, 'deploy-dev / dev-browser-smoke', 5);
  w.addArtifact(11, 1, `release-manifest-dev-${sha}`, {environment: 'dev', sha, status: 'success',
    backend_digest: digest, run_id: 1, run_attempt: 1,
    run_url: `https://github.com/${REPOSITORY}/actions/runs/1`});
  w.addRun(2, ACCEPTANCE, 4);
  w.addDeployment(102, 2, 'test', 8);
  w.addArtifact(21, 2, acceptanceArtifact, {schema_version: 2, status: 'passed', environment: 'dev',
    deployedSha: sha, testRevision: sha, backendDigest: digest, acceptanceRevision: sha,
    journeys: [{journey: 'dev-auth-setup › auth.setup.ts › verify CI identity before live QA', status: 'passed', attempts: 1}, {journey: 'dev-identity-after › identity-after.check.ts › verify CI identity after live QA', status: 'passed', attempts: 1}]});
  return w;
}

function apiFor(w) {
  const runsOf = file => ({workflow_runs: Object.values(w.runs).filter(run => run.path === file)});
  return {
    json: async endpoint => {
      w.calls.push(endpoint);
      const route = endpoint.split('?')[0];
      const id = route.match(/\d+/)?.[0];
      const found = route === '' ? {id: REPOSITORY_ID, full_name: REPOSITORY}
        : route === 'deployments' ? w.deployments
        : /^deployments\/\d+\/statuses$/.test(route) ? w.statuses[id]
        : /^actions\/jobs\/\d+$/.test(route) ? w.jobs[id]
        : /^actions\/runs\/\d+$/.test(route) ? w.runs[id]
        : /^actions\/runs\/\d+\/artifacts$/.test(route)
          ? {total_count: w.artifacts[id].length, artifacts: w.artifacts[id]}
        : route === 'actions/workflows/build.yml/runs' ? runsOf('.github/workflows/build.yml')
        : route === 'actions/workflows/playwright-authenticated.yml/runs' ? runsOf(ACCEPTANCE)
        : undefined;
      assert.ok(found, `Not found: ${endpoint}`);
      return structuredClone(found);
    },
    document: async artifact => {
      w.onDownload?.(artifact.id);
      return structuredClone(w.documents[artifact.id]);
    },
  };
}

test('accepts the current accepted release and passes over its own acceptance record', async () => {
  const w = world();
  assert.deepEqual(await collectCandidate(apiFor(w), sha), {sha, backendDigest: digest,
    acceptanceRunId: 2, deploymentId: 101, buildRunId: 1});
  assert.equal(w.calls.filter(call => call.startsWith('deployments?')).length, 2, 'must re-read deployments');
});

test('accepts a fresh passing acceptance run after a rerun or failure', async () => {
  const w = world();
  Object.assign(w.runs[2], {run_attempt: 2, conclusion: 'failure'});
  w.addRun(4, ACCEPTANCE, 12);
  w.addDeployment(106, 4, 'test', 13);
  w.addArtifact(41, 4, acceptanceArtifact, w.documents[21]);
  assert.equal((await collectCandidate(apiFor(w), sha)).acceptanceRunId, 4);
});

const newerBuild = (w, state, extra = {}) => {
  w.addRun(3, '.github/workflows/build.yml', 20, {head_sha: newer, ...extra});
  if (state) w.addDeployment(103, 3, 'deploy-dev / promote', 21, state);
};

for (const [label, [reason, mutate]] of Object.entries({
  'absent acceptance': [/No acceptance run exists/, w => {delete w.runs[2]; w.deployments.shift();}],
  'acceptance without an outcome': [/recorded no outcome/, w => {w.artifacts[2] = [];}],
  'expired acceptance': [/Expired artifact exact/, w => {w.artifacts[2][0].expired = true;}],
  'failed acceptance': [/concluded failure/, w => {
    w.runs[2].conclusion = 'failure'; w.statuses[102][0].state = 'failure'; w.documents[21].status = 'failed';}],
  'failed outcome in a green run': [/outcome did not pass/, w => {w.documents[21].status = 'failed';}],
  'acceptance of another digest': [/digest mismatch/, w => {w.documents[21].backendDigest = 'sha256:' + 'd'.repeat(64);}],
  'acceptance of another SHA': [/No acceptance run exists/, w => {
    w.artifacts[2][0].name = `exact-release-acceptance-dev-${newer}`;}],
  'outcome naming another SHA': [/release SHA mismatch/, w => {w.documents[21].deployedSha = newer;}],
  'ambiguous acceptance artifacts': [/Ambiguous artifact/, w => {w.addArtifact(22, 2, acceptanceArtifact, {});}],
  'pending acceptance': [/Latest Dev deployment 102/, w => {
    w.runs[2].status = w.jobs[1020].status = w.statuses[102][0].state = 'in_progress';}],
  'queued acceptance with no deployment record': [/run 4 is still queued/, w => {
    w.addRun(4, ACCEPTANCE, 12, {status: 'queued', conclusion: null});}],
  'later failed acceptance after a pass': [/run 4 concluded failure/, w => {
    w.addRun(4, ACCEPTANCE, 12, {conclusion: 'failure'}); w.addArtifact(41, 4, acceptanceArtifact, {});}],
  'acceptance rerun': [/attempt 2; reruns/, w => {
    w.runs[2].run_attempt = 2; w.runs[2].run_started_at = at(30); w.addArtifact(22, 2, acceptanceArtifact, {});}],
  'build rerun': [/run attempt mismatch/, w => {w.runs[1].run_attempt = 2;}],
  'missing release manifest': [/Missing artifact release-manifest/, w => {w.artifacts[1] = [];}],
  'expired release manifest': [/Expired artifact release/, w => {w.artifacts[1][0].expired = true;}],
  'manifest from another run': [/run URL mismatch/, w => {w.documents[11].run_url += '9';}],
  'failed build run': [/completed without success/, w => {w.runs[1].conclusion = 'failure';}],
  'newer pending deployment': [/103 is b+ \(in_progress\)/, w => newerBuild(w, 'in_progress')],
  'newer failed deployment': [/103 is b+ \(failure\)/, w => newerBuild(w, 'failure')],
  'newer deployment without a status': [/103 has no status/, w => {newerBuild(w, 'success'); w.statuses[103] = [];}],
  'newer failed deployment of the same SHA': [/103 is failure/, w => newerBuild(w, 'failure', {head_sha: sha})],
  'newer build not yet deployed': [/Newer main build 3 .* is queued/, w =>
    newerBuild(w, null, {status: 'queued', conclusion: null})],
  'newer build that failed before deploying': [/Newer main build 3 .* is failure/, w =>
    newerBuild(w, null, {conclusion: 'failure'})],
  'no deployments': [/No Dev deployment/, w => {w.deployments = [];}],
  'record from an unrecognised workflow': [/not the build workflow/, w => {
    w.addRun(5, '.github/workflows/image-retention.yml', 20); w.addDeployment(105, 5, 'retain', 20);}],
})) {
  test(`rejects ${label}`, async () => {
    const w = world();
    mutate(w);
    await assert.rejects(collectCandidate(apiFor(w), sha), reason);
  });
}

// A failed deployment must not be able to pass itself off as an acceptance record.
for (const [label, [reason, mutate]] of Object.entries({
  'borrows an acceptance job link': [/104 (is failure|claims)/, w => {
    w.statuses[104][0].log_url = w.statuses[102][0].log_url;}],
  'has no job link': [/104 cannot be traced/, w => {w.statuses[104][0].log_url = '';}],
  'mixes two job links': [/104 cannot be traced/, w => {
    w.statuses[104].push({...w.statuses[102][0], id: 9});}],
  'links outside this repository': [/104 cannot be traced/, w => {
    w.statuses[104][0].log_url = 'https://github.com/other/repo/actions/runs/2/job/1020';}],
  'runs another acceptance job': [/104 is failure/, w => {
    w.runs[1].path = ACCEPTANCE; w.jobs[1040].name = 'deploy';}],
  'runs an acceptance job from a branch': [/104 is failure/, w => {
    w.runs[1].path = ACCEPTANCE; w.jobs[1040].name = 'test'; w.runs[1].head_branch = 'topic';}],
})) {
  test(`does not pass over a failed deployment that ${label}`, async () => {
    const w = world();
    w.addDeployment(104, 1, 'deploy-dev / promote', 9, 'failure');
    mutate(w);
    await assert.rejects(collectCandidate(apiFor(w), sha), reason);
  });
}

for (const [label, change] of Object.entries({
  'a newer deployment starts': w => newerBuild(w, 'in_progress'),
  'a newer build is queued': w => newerBuild(w, null, {status: 'queued', conclusion: null}),
  'the deployment turns failed': w => {w.statuses[101].unshift({...w.statuses[101][0], id: 999,
    state: 'failure', created_at: at(15)});},
  'acceptance is rerun': w => {w.runs[2].run_attempt = 2; w.runs[2].run_started_at = at(30);},
  'the same SHA is redeployed and accepted again': w => {
    newerBuild(w, 'success', {head_sha: sha});
    w.addArtifact(31, 3, `release-manifest-dev-${sha}`, {});
    w.addRun(4, ACCEPTANCE, 25); w.addArtifact(41, 4, acceptanceArtifact, {});},
})) {
  test(`rejects a release race when ${label} during the check`, async () => {
    const w = world();
    w.onDownload = id => {if (id === 21) change(w);};
    await assert.rejects(collectCandidate(apiFor(w), sha), /Release race during verification/);
  });
}

test('rejects anything but a full SHA before calling GitHub', async () => {
  for (const value of [undefined, '', 'main', sha.slice(0, 12), sha.toUpperCase(), `${sha}\n`]) {
    const w = world();
    await assert.rejects(collectCandidate(apiFor(w), value), /full lowercase commit SHA/);
    assert.deepEqual(w.calls, []);
  }
});

test('propagates an API failure as a rejection', async () => {
  const w = world();
  delete w.jobs[1020];
  await assert.rejects(collectCandidate(apiFor(w), sha), /Not found/);
});

test('the check workflow is manual, read-only, secret-free and never deploys', () => {
  const root = path.resolve(__dirname, '../..');
  const workflow = fs.readFileSync(path.join(root, 'workflows/check-dev-production-candidate.yml'), 'utf8');
  assert.match(workflow, /^on:\n  workflow_dispatch:\n/m);
  assert.match(workflow, /^permissions:\n  actions: read\n  contents: read\n  deployments: read\n\n/m);
  assert.doesNotMatch(workflow, /: write|write-all|secrets\.|environment:|uses: \.\/|aws-actions/);
  assert.doesNotMatch(workflow, /group: recruiterreply-shared-host-promotions/);
  const collector = fs.readFileSync(path.join(root, 'scripts/collect-dev-production-candidate.cjs'), 'utf8');
  assert.match(collector, /'--method', 'GET'/);
  assert.doesNotMatch(collector, /'(POST|PUT|PATCH|DELETE)'/);
});

test('the workflows still use the job and artifact names the collector relies on', () => {
  const read = name => fs.readFileSync(path.resolve(__dirname, '../../workflows', name), 'utf8');
  const acceptance = read('playwright-authenticated.yml');
  assert.match(acceptance, /^  test:\n/m);
  assert.equal(acceptance.match(/^    environment:/gm).length, 1, 'only the test job may use an environment');
  assert.match(acceptance, /name: exact-release-acceptance-\$\{\{ inputs\.environment \}\}-\$\{\{ inputs\.deployed_sha \}\}/);
  assert.match(read('promote.yml'), /name: release-manifest-\$\{\{ inputs\.environment \}\}-\$\{\{ inputs\.sha \}\}/);
});
