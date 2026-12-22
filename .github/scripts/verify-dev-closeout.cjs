'use strict';

const assert = require('node:assert/strict');
const {setTimeout: delay} = require('node:timers/promises');
const {collectCandidate, githubApi, REPOSITORY, REPOSITORY_ID} = require('./collect-dev-production-candidate.cjs');

function successful(items, name) {
  const matches = items.filter(item => item.name === name);
  assert.equal(matches.length, 1, 'Missing or ambiguous ' + name);
  assert.ok(matches[0].status === 'completed' && matches[0].conclusion === 'success',
    'Unsuccessful or skipped ' + name);
  return matches[0];
}

function validateContext(context) {
  const {owner, repo} = context.repo;
  const {payload, sha} = context;
  assert.ok(owner + '/' + repo === REPOSITORY && payload.repository?.id === REPOSITORY_ID &&
    context.ref === 'refs/heads/main' && /^[a-f0-9]{40}$/.test(sha), 'Untrusted closeout context');
  if (context.eventName === 'issues') {
    assert.ok(context.actor === owner && payload.action === 'labeled' &&
      payload.label?.name === 'dev-acceptance-verified' && Number.isSafeInteger(payload.issue?.number),
    'Expected owner acceptance retry');
    return null;
  }

  const inputs = payload.inputs;
  const validId = id => typeof id === 'string' && /^[1-9][0-9]*$/.test(id) && Number.isSafeInteger(Number(id));
  assert.ok(context.eventName === 'workflow_dispatch' && context.actor === 'github-actions[bot]' &&
    inputs?.deployed_sha === sha && validId(inputs.acceptance_run_id) && validId(inputs.build_run_id) &&
    inputs.acceptance_run_id !== inputs.build_run_id, 'Invalid acceptance dispatch');
  return {acceptanceRunId: Number(inputs.acceptance_run_id), buildRunId: Number(inputs.build_run_id)};
}

// Only the read-only job waits. Cap both the iteration count and elapsed time,
// reserving one minute for the final githubApi request's timeout.
async function waitForAcceptance(context, api = githubApi(), sleep = delay) {
  const dispatch = validateContext(context);
  assert.ok(dispatch, 'Only dispatched closeout can poll');
  const deadline = Date.now() + 14 * 60_000;
  for (let poll = 0; poll < 56 && Date.now() < deadline; poll++) {
    const run = await api.json('actions/runs/' + dispatch.acceptanceRunId);
    assert.ok(run.id === dispatch.acceptanceRunId && run.repository?.id === REPOSITORY_ID &&
      run.head_repository?.id === REPOSITORY_ID && run.head_branch === 'main' &&
      run.head_sha === context.sha && run.path === '.github/workflows/playwright-authenticated.yml' &&
      run.event === 'workflow_dispatch' && run.run_attempt === 1, 'Untrusted acceptance run');
    if (run.status === 'completed') {
      assert.equal(run.conclusion, 'success', 'Acceptance did not pass');
      return;
    }
    assert.ok(!run.conclusion && ['requested', 'waiting', 'pending', 'queued', 'in_progress'].includes(run.status),
      'Unexpected acceptance state');
    if (Date.now() >= deadline) break;
    await sleep(15_000);
  }
  throw new Error('Timed out waiting for authenticated acceptance');
}

// Neither dispatch inputs nor a successful wait substitute for current release evidence.
async function verifyDevCloseout(context, api = githubApi(), collect = collectCandidate) {
  const dispatch = validateContext(context);
  const {sha} = context;
  const evidence = await collect(api, sha);
  const {buildRunId, acceptanceRunId} = evidence;
  if (dispatch) {
    assert.equal(acceptanceRunId, dispatch.acceptanceRunId, 'Superseded acceptance event');
    assert.equal(buildRunId, dispatch.buildRunId, 'Superseded build');
  }
  const build = await api.json('actions/runs/' + buildRunId);
  const acceptance = await api.json('actions/runs/' + acceptanceRunId);
  for (const [run, id] of [[build, buildRunId], [acceptance, acceptanceRunId]]) {
    assert.ok(run.id === id && run.run_attempt === 1 && run.head_repository?.id === REPOSITORY_ID &&
      run.head_sha === sha && run.status === 'completed' && run.conclusion === 'success',
    'Run identity or attempt changed');
  }
  const page = await api.json('actions/runs/' + buildRunId + '/jobs?per_page=100');
  assert.equal(page.jobs.length, page.total_count, 'Incomplete build jobs');
  for (const [name, step] of [
    ['deploy-dev / promote', 'Upload immutable release manifest'],
    ['deploy-dev / dev-browser-smoke', 'Run authenticated Dev smoke suite'],
    ['dispatch-dev-acceptance / dispatch', 'Dispatch authenticated lower-environment validation'],
    ['verify-dev-seo-http'],
  ]) {
    const job = successful(page.jobs, name);
    assert.ok(job.run_id === buildRunId && job.run_attempt === 1 && job.head_sha === sha,
      'Wrong build job identity');
    if (step) successful(job.steps, step);
  }
  assert.equal((await api.json('git/ref/heads/main')).object.sha, sha, 'Main advanced');
  return evidence;
}

module.exports = {verifyDevCloseout, waitForAcceptance};
