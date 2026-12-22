'use strict';

const assert = require('node:assert/strict');
const {readFileSync} = require('node:fs');
const {join} = require('node:path');
const test = require('node:test');

const root = join(__dirname, '../..');
const rollback = readFileSync(join(root, 'workflows/rollback-prod.yml'), 'utf8');
const promote = readFileSync(join(root, 'workflows/promote.yml'), 'utf8');

test('rollback requires an explicit SHA confirmation', () => {
  assert.match(rollback, /target_sha:\n\s+description:/);
  assert.match(rollback, /confirmation:\n\s+description:/);
  assert.match(rollback, /confirmation !== `ROLLBACK:\$\{targetSha\}`/);
  assert.match(rollback, /has no successful Production deployment/);
  assert.match(rollback, /is already the latest successful Production release/);
  assert.match(rollback, /listDeploymentStatuses[\s\S]*per_page: 100/);
  assert.match(rollback, /statuses\.some\(status => status\.state === 'success'\)/);
});

test('rollback reuses the guarded application deployment path without database work', () => {
  assert.match(rollback, /skip_database_migration: true/);
  assert.match(rollback, /force_redeploy: true/);
  assert.match(promote, /skip_database_migration:/);
  assert.match(promote, /force_redeploy:/);
  assert.match(promote, /FORCE_REDEPLOY/);
  assert.match(promote, /inputs\.skip_database_migration != true/);
});

test('rollback keeps the shared-host serialization and production environment', () => {
  assert.match(promote, /group: recruiterreply-shared-host-promotions/);
  assert.match(rollback, /environment: prod/);
  assert.match(rollback, /uses: \.\/\.github\/workflows\/promote\.yml/);
});

test('rollback records the actual target SHA as the Production deployment identity', () => {
  assert.match(rollback, /deployments: write/);
  assert.match(rollback, /record-target-deployment:/);
  assert.match(rollback, /Record rollback target deployment identity/);
  assert.match(rollback, /ref: targetSha/);
  assert.match(rollback, /createDeploymentStatus/);
});

test('rollback callers grant deployment-write only to reusable deployment jobs', () => {
  assert.doesNotMatch(promote, /deployments: write/);
  assert.match(rollback, /record-target-deployment:[\s\S]*?deployments: write/);
});

const {verifyRecovery} = require('../verify-prod-recovery.cjs');

test('only recovery loads a trusted verifier with read-only permissions and fresh validation', () => {
  const validation = rollback.split('  validate-target:')[1].split('\n  rollback:')[0];
  assert.match(validation, /permissions:\n      actions: read\n      contents: read\n      deployments: read/);
  assert.doesNotMatch(validation, /: write|id-token:/);
  assert.match(validation, /if: inputs.failed_run_id != '' && github.repository == 'moojjoo\/recruiterreply' && github.ref == 'refs\/heads\/main'/);
  assert.match(validation, /ref: \$\{\{ github.sha \}\}\n          persist-credentials: false/);
  assert.match(validation, /if \(failedRunId\)[\s\S]*?await verifyRecovery\([\s\S]*?setOutput\('target_sha', targetSha\);\n +return;/);
  assert.equal(rollback.match(/if: inputs.failed_run_id == '' \|\| github.run_attempt == '1'/g)?.length, 2);
  assert.match(rollback, /sha: \$\{\{ needs.validate-target.outputs.target_sha \}\}/);
  assert.match(rollback, /needs: \[validate-target, rollback\]/);
});

function recoveryFixture() {
  const repository = 'moojjoo/recruiterreply';
  const sha = 'a'.repeat(40);
  const targetSha = 'b'.repeat(40);
  const time = seconds => new Date(Date.UTC(2026, 11, 21, 12, 0, seconds)).toISOString();
  const log = (run, job) => 'https://github.com/' + repository + '/actions/runs/' + run + '/job/' + job;
  const workflow = {id: 3, path: '.github/workflows/promote-prod.yml', state: 'active'};
  const promotion = (id, head, result) => ({
    id, path: workflow.path, workflow_id: workflow.id, repository: {full_name: repository},
    head_repository: {full_name: repository}, head_branch: 'main', head_sha: head,
    status: 'completed', conclusion: result, event: 'workflow_dispatch', run_attempt: 1,
    created_at: time(id === 20 ? 10 : 0),
    referenced_workflows: [{path: repository + '/.github/workflows/promote.yml@' + head,
      ref: 'refs/heads/main', sha: head}],
  });
  const run = promotion(20, sha, 'failure');
  const prior = promotion(10, targetSha, 'success');
  const viaActions = {performed_via_github_app: {slug: 'github-actions'}};
  const failed = {...viaActions, id: 22, environment: 'prod', ref: 'main', sha, url: 'deployment22', created_at: time(11)};
  const previous = {...viaActions, id: 12, environment: 'prod', ref: 'main', sha: targetSha, url: 'deployment12', created_at: time(1)};
  const failure = {environment: 'prod', state: 'failure', deployment_url: failed.url, log_url: log(20, 21)};
  const success = {environment: 'prod', state: 'success', deployment_url: previous.url,
    log_url: log(10, 11), created_at: time(5)};
  const sync = {number: 24, name: 'Upload frontend to S3', status: 'completed',
    conclusion: 'success', started_at: time(15), completed_at: time(16)};
  const fail = {number: 30, name: 'Deploy backend container on EC2', status: 'completed', conclusion: 'failure'};
  const upload = {number: 36, name: 'Upload immutable release manifest', conclusion: 'skipped'};
  const job = {id: 21, name: 'promote / promote', run_id: run.id, run_attempt: 1, head_sha: sha,
    started_at: time(12), completed_at: time(20), status: 'completed', conclusion: 'failure',
    steps: [sync, fail, upload]};
  const priorJob = {name: 'promote / promote', run_id: prior.id, html_url: log(10, 11),
    run_attempt: 1, head_sha: targetSha, status: 'completed', conclusion: 'success'};
  const artifact = {name: 'release-manifest-prod-' + targetSha, expired: false,
    workflow_run: {id: prior.id, head_sha: targetSha}};
  const main = {object: {sha}};
  const latest = {workflow_runs: [run]};
  const history = [failed, previous];
  const actions = {
    getWorkflow: async () => ({data: workflow}),
    getWorkflowRun: async ({run_id}) => ({data: run_id === 20 ? run : prior}),
    listJobsForWorkflowRun: async ({run_id}) => run_id === 20 ? [job] : [priorJob],
    listWorkflowRunArtifacts: async () => [artifact],
    listWorkflowRuns: async () => ({data: latest}),
  };
  const repos = {
    listDeployments: async () => ({data: history}),
    listDeploymentStatuses: async ({deployment_id}) => ({data: [deployment_id === 22 ? failure : success]}),
  };
  const github = {rest: {actions, repos, git: {getRef: async () => ({data: main})}},
    paginate: (fn, options) => fn(options)};
  const context = {repo: {owner: 'moojjoo', repo: 'recruiterreply'}, ref: 'refs/heads/main', sha,
    eventName: 'workflow_dispatch'};
  const input = {github, context, targetSha, failedRunId: '20', confirmation: 'RECOVER:20:' + targetSha,
    now: Date.parse(time(25))};
  return {input, context, workflow, run, job, sync, fail, upload, failed, previous, failure, success,
    prior, priorJob, artifact, latest, main, history, actions, repos};
}

test('partial deployment can recover the immediately preceding verified Production SHA', async () => {
  const fixture = recoveryFixture();
  await verifyRecovery(fixture.input);
  fixture.priorJob.html_url = fixture.success.log_url.replace('/job/11', '/job/9');
  fixture.actions.listJobsForWorkflowRun = async ({run_id}) => run_id === 20 ? [fixture.job] : [
    fixture.priorJob, {...fixture.priorJob, name: 'search-engine-discovery', html_url: fixture.success.log_url}
  ];
  fixture.sync.conclusion = 'failure';
  fixture.fail.conclusion = 'skipped';
  await verifyRecovery(fixture.input);
});

const invalidEvidence = {
  'ordinary confirmation': f => { f.input.confirmation = 'ROLLBACK:' + f.input.targetSha; },
  'confirmation for another run': f => { f.input.confirmation = 'RECOVER:19:' + f.input.targetSha; },
  'malformed run ID': f => { f.input.failedRunId = '020'; },
  'unsafe run ID': f => { f.input.failedRunId = '9007199254740992'; },
  'short SHA': f => { f.input.targetSha = 'abcd'; },
  'non-main caller': f => { f.context.ref = 'refs/tags/main'; },
  'other caller repository': f => { f.context.repo.owner = 'other'; },
  'wrong trigger': f => { f.context.eventName = 'pull_request'; },
  'wrong source workflow': f => { f.run.path = '.github/workflows/build.yml'; },
  'wrong workflow ID': f => { f.run.workflow_id++; },
  'workflow disabled': f => { f.workflow.state = 'disabled_manually'; },
  'untrusted head': f => { f.run.head_repository.full_name = 'fork/recruiterreply'; },
  'other source repo': f => { f.run.repository.full_name = 'fork/recruiterreply'; },
  'promotion on other branch': f => { f.run.head_branch = 'other'; },
  'non-dispatch run': f => { f.run.event = 'push'; },
  'different promotion commit': f => { f.run.head_sha = f.input.targetSha; },
  'wrong reusable workflow': f => { f.run.referenced_workflows[0].ref = 'refs/heads/dev'; },
  'failed rerun': f => { f.run.run_attempt = 2; },
  'superseded job attempt': f => { f.job.run_attempt = 2; },
  'mismatched job revision': f => { f.job.head_sha = f.input.targetSha; },
  'job from another run': f => { f.job.run_id++; },
  'successful promotion': f => { f.run.conclusion = 'success'; },
  'canceled promotion': f => { f.run.conclusion = 'cancelled'; },
  'failure outside promotion': f => { f.job.conclusion = 'success'; },
  'earlier failure': f => { f.fail.number = 2; },
  'skipped frontend upload': f => { f.sync.conclusion = 'skipped'; },
  'unstarted frontend upload': f => { delete f.sync.started_at; },
  'ambiguous sync step': f => { f.job.steps.push(f.sync); },
  'missing manifest step': f => { f.job.steps.pop(); },
  'release manifest uploaded': f => { f.upload.conclusion = 'success'; },
  'stale failure': f => { f.input.now += 86400000; },
  'failure in future': f => { f.input.now -= 60000; },
  'no prior success': f => { f.history.pop(); },
  'different target': f => { f.previous.sha = 'd'.repeat(40); },
  'newer deployment': f => { f.history.unshift({...f.failed, id: 23}); },
  'previous success during failure': f => { f.success.created_at = f.job.started_at; },
  'deployment outside Actions': f => { delete f.failed.performed_via_github_app; },
  'prior deployment outside Actions': f => { delete f.previous.performed_via_github_app; },
  'previous job on another SHA': f => { f.priorJob.head_sha = f.context.sha; },
  'previous job rerun': f => { f.priorJob.run_attempt = 2; },
  'failure on Dev': f => { f.failed.environment = 'dev'; },
  'unrelated deployment job': f => { f.failure.log_url += '0'; },
  'unrelated deployment status': f => { f.failure.deployment_url = f.previous.url; },
  'success on latest deployment': f => { f.failure.state = 'success'; },
  'superseded previous success': f => { f.success.state = 'inactive'; },
  'previous status from another repo': f => { f.success.log_url = 'https://other.test/job/11'; },
  'non-promotion prior job': f => { f.priorJob.name = 'other'; },
  'older release never completed': f => { f.prior.conclusion = 'failure'; },
  'expired prior release': f => { f.artifact.expired = true; },
  'missing prior release': f => { f.actions.listWorkflowRunArtifacts = async () => []; },
  'wrong release manifest': f => { f.artifact.workflow_run.head_sha = f.context.sha; },
  'main changed': f => { f.main.object.sha = 'c'.repeat(40); },
  'newer promotion started': f => { f.latest.workflow_runs = [{...f.run, id: 21}]; },
  'failed API read': f => { f.repos.listDeployments = async () => { throw new Error('offline'); }; },
  'deployment race': f => {
    let calls = 0;
    f.repos.listDeployments = async () => ({data: ++calls === 1 ? f.history : []});
  },
};
for (const [name, change] of Object.entries(invalidEvidence)) {
  test('recovery refuses ' + name, async () => {
    const fixture = recoveryFixture();
    change(fixture);
    await assert.rejects(verifyRecovery(fixture.input));
  });
}
