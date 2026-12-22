'use strict';

const assert = require('node:assert/strict');

const repository = 'moojjoo/recruiterreply';
const workflow = '.github/workflows/promote-prod.yml';
const maxAge = 24 * 60 * 60 * 1000;

function exactlyOne(items, name) {
  const matches = items.filter(item => item.name === name);
  assert.equal(matches.length, 1, 'Missing or ambiguous ' + name);
  return matches[0];
}

function verifyPromotion(run, sha, conclusion, workflowId) {
  assert.ok(run.repository?.full_name === repository && run.head_repository?.full_name === repository,
    'Wrong promotion repository');
  assert.ok(run.workflow_id === workflowId && run.path === workflow && run.event === 'workflow_dispatch' &&
    run.head_branch === 'main' && run.head_sha === sha, 'Untrusted promotion');
  assert.ok(run.status === 'completed' && run.conclusion === conclusion && run.run_attempt === 1,
    'Wrong promotion outcome or attempt');
  assert.ok(run.referenced_workflows?.some(item =>
    item.path === repository + '/.github/workflows/promote.yml@' + sha &&
    item.ref === 'refs/heads/main' && item.sha === sha), 'Wrong reusable promotion workflow');
}

function verifyPartialJob(jobs, run) {
  const job = exactlyOne(jobs, 'promote / promote');
  assert.ok(job.run_id === run.id && job.run_attempt === 1 && job.head_sha === run.head_sha &&
    job.status === 'completed' && job.conclusion === 'failure', 'Deployment job did not fail');
  const sync = exactlyOne(job.steps, 'Upload frontend to S3');
  const manifest = exactlyOne(job.steps, 'Upload immutable release manifest');
  // S3 sync --delete may have changed objects even when the command failed.
  assert.ok(sync.status === 'completed' && ['success', 'failure'].includes(sync.conclusion) &&
    Date.parse(sync.started_at) >= Date.parse(job.started_at) &&
    Date.parse(sync.completed_at) >= Date.parse(sync.started_at) &&
    Date.parse(sync.completed_at) <= Date.parse(job.completed_at), 'No frontend sync attempt');
  assert.ok(manifest.conclusion === 'skipped' && job.steps.some(step =>
    step.status === 'completed' && step.conclusion === 'failure' &&
    step.number >= sync.number && step.number < manifest.number), 'No partial deployment failure');
  return job;
}

async function verifyRecovery({github, context, failedRunId, targetSha, confirmation, now = Date.now()}) {
  const repo = context.repo;
  assert.ok(repo.owner + '/' + repo.repo === repository && context.ref === 'refs/heads/main' &&
    context.eventName === 'workflow_dispatch', 'Recovery requires trusted main');
  assert.ok(/^[1-9][0-9]*$/.test(failedRunId) && Number.isSafeInteger(Number(failedRunId)) &&
    /^[a-f0-9]{40}$/.test(targetSha) && targetSha !== context.sha, 'Invalid recovery input');
  assert.equal(confirmation, 'RECOVER:' + failedRunId + ':' + targetSha, 'Recovery confirmation mismatch');

  const {actions, repos, git} = github.rest;
  const {data: definition} = await actions.getWorkflow({...repo, workflow_id: 'promote-prod.yml'});
  assert.ok(definition.path === workflow && definition.state === 'active' &&
    Number.isSafeInteger(definition.id), 'Unknown promotion workflow');
  const run_id = Number(failedRunId);
  const {data: run} = await actions.getWorkflowRun({...repo, run_id});
  assert.equal(run.id, run_id, 'Run mismatch');
  verifyPromotion(run, context.sha, 'failure', definition.id);
  const jobs = await github.paginate(actions.listJobsForWorkflowRun, {...repo, run_id, per_page: 100});
  const job = verifyPartialJob(jobs, run);
  const age = now - Date.parse(job.completed_at);
  assert.ok(age >= 0 && age <= maxAge && Date.parse(job.started_at) >= Date.parse(run.created_at),
    'Failed promotion is stale or undated');

  // Do not search past a newer pending, unsuccessful or unidentifiable deployment.
  const history = async () => {
    const {data: [failed, previous]} = await repos.listDeployments({...repo, environment: 'prod', per_page: 2});
    assert.ok(failed?.sha === context.sha && previous?.sha === targetSha &&
      failed.id > previous.id && Date.parse(failed.created_at) >= Date.parse(run.created_at) &&
      Date.parse(previous.created_at) < Date.parse(run.created_at), 'Production history mismatch');
    async function status(deployment, state) {
      const {data: [latest]} = await repos.listDeploymentStatuses({
        ...repo, deployment_id: deployment.id, per_page: 1
      });
      assert.ok(deployment.environment === 'prod' && deployment.ref === 'main' &&
        deployment.performed_via_github_app?.slug === 'github-actions' &&
        latest?.environment === 'prod' && latest.state === state &&
        deployment.url && latest.deployment_url === deployment.url, 'Unverified Production deployment');
      return latest;
    }
    const failure = await status(failed, 'failure');
    const success = await status(previous, 'success');
    const prefix = 'https://github.com/' + repository + '/actions/runs/';
    assert.ok(Number.isSafeInteger(job.id) && failure.log_url === prefix + run.id + '/job/' + job.id,
      'Failed deployment does not belong to the promotion job');
    assert.ok(Date.parse(success.created_at) < Date.parse(run.created_at) &&
      success.log_url?.startsWith(prefix), 'Missing prior successful promotion');
    const match = /^([1-9][0-9]*)\/job\/[1-9][0-9]*$/.exec(success.log_url.slice(prefix.length));
    assert.ok(match && Number.isSafeInteger(Number(match[1])), 'Unknown prior deployment origin');
    return {failed: failed.id, previous: previous.id, priorRun: Number(match[1]), log: success.log_url};
  };

  const snapshot = await history();
  const prior = {...repo, run_id: snapshot.priorRun};
  const {data: healthy} = await actions.getWorkflowRun(prior);
  assert.equal(healthy.id, prior.run_id, 'Prior run mismatch');
  verifyPromotion(healthy, targetSha, 'success', definition.id);
  const priorJobs = await github.paginate(actions.listJobsForWorkflowRun, {...prior, per_page: 100});
  const priorJob = exactlyOne(priorJobs, 'promote / promote');
  const succeeded = job => job.run_id === healthy.id && job.run_attempt === 1 &&
    job.head_sha === targetSha && job.status === 'completed' && job.conclusion === 'success';
  assert.ok(succeeded(priorJob) &&
    priorJobs.some(item => item.html_url === snapshot.log && succeeded(item) &&
      ['promote / promote', 'search-engine-discovery'].includes(item.name)), 'Invalid prior deployment job');
  const artifacts = await github.paginate(actions.listWorkflowRunArtifacts, {...prior, per_page: 100});
  const manifest = exactlyOne(artifacts, 'release-manifest-prod-' + targetSha);
  assert.ok(manifest.expired === false && manifest.workflow_run?.id === healthy.id &&
    manifest.workflow_run.head_sha === targetSha, 'Missing verified Production release');

  const {data: main} = await git.getRef({...repo, ref: 'heads/main'});
  assert.equal(main.object.sha, context.sha, 'Main advanced');
  const {data: latest} = await actions.listWorkflowRuns({
    ...repo, workflow_id: definition.id, branch: 'main', per_page: 1
  });
  const newest = latest.workflow_runs[0];
  assert.equal(newest?.id, run.id, 'Newer promotion exists');
  verifyPromotion(newest, context.sha, 'failure', definition.id);
  assert.deepEqual(await history(), snapshot, 'Production changed during recovery validation');
}

module.exports = {verifyRecovery};
