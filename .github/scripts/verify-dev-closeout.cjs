'use strict';

const assert = require('node:assert/strict');
const {collectCandidate, githubApi, REPOSITORY, REPOSITORY_ID} = require('./collect-dev-production-candidate.cjs');

function successful(items, name) {
  const matches = items.filter(item => item.name === name);
  assert.equal(matches.length, 1, 'Missing or ambiguous ' + name);
  assert.ok(matches[0].status === 'completed' && matches[0].conclusion === 'success',
    'Unsuccessful or skipped ' + name);
  return matches[0];
}

// Both the completion event and the owner retry must prove the same current release.
// Never substitute the workflow_run head as a checkout ref or trust dispatch inputs.
async function verifyDevCloseout(context, api = githubApi(), collect = collectCandidate) {
  const {owner, repo} = context.repo;
  const {payload, sha} = context;
  assert.ok(owner + '/' + repo === REPOSITORY && payload.repository?.id === REPOSITORY_ID &&
    context.ref === 'refs/heads/main' && /^[a-f0-9]{40}$/.test(sha), 'Untrusted closeout context');
  if (context.eventName === 'issues') {
    assert.ok(context.actor === owner && payload.action === 'labeled' &&
      payload.label?.name === 'dev-acceptance-verified' && Number.isSafeInteger(payload.issue?.number),
    'Expected owner acceptance retry');
  } else {
    const run = payload.workflow_run;
    assert.ok(context.eventName === 'workflow_run' && payload.action === 'completed' &&
      run?.head_repository?.id === REPOSITORY_ID && run.head_branch === 'main' &&
      run.head_sha === sha && run.event === 'workflow_dispatch' && run.run_attempt === 1 &&
      run.status === 'completed' && run.conclusion === 'success', 'Invalid acceptance event');
  }

  const evidence = await collect(api, sha);
  const {buildRunId, acceptanceRunId} = evidence;
  if (context.eventName === 'workflow_run') {
    assert.equal(acceptanceRunId, payload.workflow_run.id, 'Superseded acceptance event');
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

module.exports = {verifyDevCloseout};
