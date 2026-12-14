#!/usr/bin/env node
'use strict';

// Read-only: decides whether an approved SHA is the current, accepted Dev
// release. Every call is a GitHub API GET; anything missing or ambiguous rejects.

const assert = require('node:assert/strict');
const {createHash} = require('node:crypto');
const {execFileSync} = require('node:child_process');
const {appendFileSync, mkdtempSync, rmSync, writeFileSync} = require('node:fs');
const {tmpdir} = require('node:os');
const path = require('node:path');
const {verifyCandidate} = require('./dev-production-candidate.cjs');

const REPOSITORY = 'moojjoo/recruiterreply';
const REPOSITORY_ID = 1273232896;
const BUILD = '.github/workflows/build.yml';
const ACCEPTANCE = '.github/workflows/playwright-authenticated.yml';
const ACCEPTANCE_JOB = 'test';
const shaPattern = /^[a-f0-9]{40}$/;
const acceptanceName = /^exact-release-acceptance-(dev|test)-[a-f0-9]{40}$/;

const time = value => {
  const parsed = Date.parse(value);
  assert.ok(Number.isFinite(parsed), 'GitHub returned an invalid timestamp');
  return parsed;
};
const workflowPath = run => (run?.path || '').split('@')[0];
const newestFirst = field => (a, b) => time(b[field]) - time(a[field]) || b.id - a.id;

async function jobBehind(api, deployment, statuses) {
  const jobs = new Set(statuses.map(status => status.log_url || ''));
  const match = [...jobs][0]?.match(/^https:\/\/github\.com\/([^/]+\/[^/]+)\/actions\/runs\/(\d+)\/job\/(\d+)$/);
  assert.ok(jobs.size === 1 && match && match[1] === REPOSITORY,
    `Dev deployment ${deployment.id} cannot be traced to one workflow job`);
  const job = await api.json(`actions/jobs/${match[3]}`);
  const run = await api.json(`actions/runs/${match[2]}`);
  assert.ok(job.id === Number(match[3]) && job.run_id === run.id && run.id === Number(match[2]) &&
    job.head_sha === deployment.sha && run.head_sha === deployment.sha &&
    run.repository?.id === REPOSITORY_ID,
  `Dev deployment ${deployment.id} does not match its workflow job`);
  return {job, run};
}

// The acceptance job declares `environment: dev`, so GitHub records a `dev`
// deployment for it although it deploys nothing. Only that exact job may be
// passed over. Its result is not lost: latestAcceptance judges the same run.
function isAcceptanceRecord(deployment, {job, run}) {
  return workflowPath(run) === ACCEPTANCE && job.name === ACCEPTANCE_JOB &&
    run.event === 'workflow_dispatch' && run.head_branch === 'main' &&
    job.status === 'completed' &&
    // Actions creates the record between queueing and starting its job, so a
    // record made at any other time is not the job's own.
    time(job.created_at) <= time(deployment.created_at) &&
    time(deployment.created_at) <= time(job.started_at);
}

async function latestDeployment(api) {
  const deployments = await api.json('deployments?environment=dev&per_page=100');
  assert.ok(Array.isArray(deployments) && deployments.length, 'No Dev deployment exists');
  const skippedJobs = new Set();
  for (const deployment of [...deployments].sort(newestFirst('created_at'))) {
    const statuses = await api.json(`deployments/${deployment.id}/statuses?per_page=100`);
    assert.ok(Array.isArray(statuses) && statuses.length,
      `Latest Dev deployment ${deployment.id} has no status yet`);
    const source = await jobBehind(api, deployment, statuses);
    if (isAcceptanceRecord(deployment, source)) {
      assert.ok(!skippedJobs.has(source.job.id),
        `Dev deployment ${deployment.id} claims another deployment's job`);
      skippedJobs.add(source.job.id);
      continue;
    }
    const status = [...statuses].sort(newestFirst('created_at'))[0];
    return {deployment, status, build: source.run};
  }
  throw new Error('No Dev deployment found in the latest 100 records');
}

async function runArtifacts(api, run) {
  const page = await api.json(`actions/runs/${run.id}/artifacts?per_page=100`);
  assert.ok(Array.isArray(page.artifacts) && page.total_count === page.artifacts.length,
    `Artifact list for run ${run.id} is incomplete`);
  return page.artifacts;
}

function only(artifacts, name) {
  const matches = artifacts.filter(artifact => artifact.name === name);
  assert.ok(matches.length, `Missing artifact ${name}`);
  assert.equal(matches.length, 1, `Ambiguous artifact ${name}`);
  assert.equal(matches[0].expired, false, `Expired artifact ${name}`);
  return matches[0];
}

// Newest attempt first, so a rerun or a later failure outranks an earlier pass.
async function latestAcceptance(api, expectedSha, build) {
  const {workflow_runs: runs} = await api.json(
    'actions/workflows/playwright-authenticated.yml/runs?per_page=100');
  assert.ok(Array.isArray(runs), 'Acceptance run list is missing');
  const recent = runs.filter(run => time(run.created_at) >= time(build.created_at));
  assert.ok(recent.length < 100, 'Too many acceptance runs to identify the latest');
  const name = `exact-release-acceptance-dev-${expectedSha}`;
  for (const run of recent.sort(newestFirst('run_started_at'))) {
    // The API does not expose dispatch inputs, so an unfinished run, or one
    // without an artifact, could be a pending or failed check of this release.
    assert.equal(run.status, 'completed', `Acceptance run ${run.id} is still ${run.status}`);
    const artifacts = (await runArtifacts(api, run)).filter(item => acceptanceName.test(item.name));
    assert.ok(artifacts.length, `Acceptance run ${run.id} recorded no outcome`);
    if (artifacts.every(item => item.name !== name)) continue;
    assert.equal(run.run_attempt, 1,
      `Acceptance run ${run.id} is attempt ${run.run_attempt}; reruns require attempt-bound evidence`);
    assert.equal(run.conclusion, 'success', `Acceptance run ${run.id} concluded ${run.conclusion}`);
    return {run, artifact: only(artifacts, name)};
  }
  throw new Error(`No acceptance run exists for ${expectedSha}`);
}

async function resolveState(api, expectedSha) {
  const {deployment, status, build} = await latestDeployment(api);
  assert.equal(deployment.sha, expectedSha,
    `Latest Dev deployment ${deployment.id} is ${deployment.sha} (${status.state}), not the approved SHA`);
  assert.equal(status.state, 'success', `Latest Dev deployment ${deployment.id} is ${status.state}`);
  assert.equal(workflowPath(build), BUILD,
    `Latest Dev record ${deployment.id} came from ${workflowPath(build)}, not the build workflow`);

  // A newer main build is a newer candidate even before it reaches Dev.
  const builds = await api.json('actions/workflows/build.yml/runs?branch=main&per_page=100');
  const newest = (builds.workflow_runs || [])
    .filter(run => run.event !== 'pull_request').sort(newestFirst('created_at'))[0];
  assert.ok(newest, 'No main build run found');
  assert.equal(newest.id, build.id,
    `Newer main build ${newest.id} (${newest.head_sha}) is ${newest.conclusion || newest.status}`);

  const release = only(await runArtifacts(api, build), `release-manifest-dev-${expectedSha}`);
  const {run, artifact} = await latestAcceptance(api, expectedSha, build);
  return {deployment, status, build, release, run, artifact};
}

const fingerprint = ({deployment, status, build, release, run, artifact}) => ({
  deployment: [deployment.id, deployment.sha], status: [status.id, status.state],
  build: [build.id, build.run_attempt, build.status, build.conclusion],
  release: [release.id, release.digest],
  run: [run.id, run.run_attempt, run.status, run.conclusion],
  artifact: [artifact.id, artifact.digest],
});

async function collectCandidate(api, expectedSha) {
  assert.ok(shaPattern.test(expectedSha ?? ''), 'A full lowercase commit SHA is required');
  const repository = await api.json('');
  assert.ok(repository.id === REPOSITORY_ID && repository.full_name === REPOSITORY,
    'Unexpected repository');

  const state = await resolveState(api, expectedSha);
  const manifest = await api.document(state.release, 'release-manifest.json');
  const outcome = await api.document(state.artifact, 'exact-release-acceptance.json');
  assert.equal(manifest.run_url, `https://github.com/${REPOSITORY}/actions/runs/${state.build.id}`,
    'Release manifest run URL mismatch');
  const result = verifyCandidate({expectedSha, repoId: REPOSITORY_ID, ...state, manifest, outcome});

  let latest;
  try {
    latest = await resolveState(api, expectedSha);
  } catch (error) {
    throw new Error(`Release race during verification: ${error.message}`);
  }
  assert.deepEqual(fingerprint(latest), fingerprint(state),
    'Release race during verification: Dev evidence changed');
  return {...result, deploymentId: state.deployment.id, buildRunId: state.build.id};
}

function githubApi() {
  const get = endpoint => execFileSync('gh', ['api', '--method', 'GET',
    `repos/${REPOSITORY}${endpoint && `/${endpoint}`}`],
  {maxBuffer: 32 * 1024 * 1024, timeout: 60_000, stdio: ['ignore', 'pipe', 'pipe']});
  return {
    json: async endpoint => JSON.parse(get(endpoint)),
    document: async (artifact, file) => {
      assert.ok(artifact.size_in_bytes <= 65_536, `Artifact ${artifact.id} is unexpectedly large`);
      const zip = get(`actions/artifacts/${artifact.id}/zip`);
      assert.equal(`sha256:${createHash('sha256').update(zip).digest('hex')}`, artifact.digest,
        `Artifact ${artifact.id} digest mismatch`);
      const directory = mkdtempSync(path.join(tmpdir(), 'dev-candidate-'));
      try {
        const archive = path.join(directory, 'artifact.zip');
        writeFileSync(archive, zip);
        const unzip = args => execFileSync('unzip', [...args], {encoding: 'utf8', maxBuffer: 65_536});
        assert.equal(unzip(['-Z1', archive]).trim(), file, `Artifact ${artifact.id} has unexpected files`);
        return JSON.parse(unzip(['-p', archive, file]));
      } finally {
        rmSync(directory, {recursive: true, force: true});
      }
    },
  };
}

async function main() {
  const lines = ['### Dev candidate for Production (read-only check)', ''];
  try {
    const result = await collectCandidate(githubApi(), process.env.APPROVED_SHA);
    lines.push('**ELIGIBLE.** Nothing was deployed, and this is not a Production approval.', '',
      `- Commit: \`${result.sha}\``, `- Backend digest: \`${result.backendDigest}\``,
      `- Dev deployment: ${result.deploymentId}`, `- Build run: ${result.buildRunId}`,
      `- Acceptance run: ${result.acceptanceRunId}`);
    if (process.env.GITHUB_OUTPUT) {
      appendFileSync(process.env.GITHUB_OUTPUT,
        `sha=${result.sha}\nbackend_digest=${result.backendDigest}\n`);
    }
  } catch (error) {
    const reason = String(error.message).split('\n')[0].replace(/[`<>]/g, '');
    lines.push('**NOT ELIGIBLE.** Nothing was deployed.', '', `- Reason: ${reason}`);
    process.exitCode = 1;
  }
  const summary = `${lines.join('\n')}\n`;
  process.stdout.write(summary);
  if (process.env.GITHUB_STEP_SUMMARY) appendFileSync(process.env.GITHUB_STEP_SUMMARY, summary);
}

if (require.main === module) main();

module.exports = {REPOSITORY, REPOSITORY_ID, collectCandidate, githubApi};
