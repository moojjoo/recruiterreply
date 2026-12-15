'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

const workflow = fs.readFileSync(
  path.resolve(__dirname, '../../workflows/terraform-readonly-dev-isolated.yml'),
  'utf8',
);
const root = fs.readFileSync(
  path.resolve(__dirname, '../../../infra/aws/terraform/envs/dev-isolated/main.tf'),
  'utf8',
);
const backend = fs.readFileSync(
  path.resolve(__dirname, '../../../infra/aws/terraform/envs/dev-isolated/versions.tf'),
  'utf8',
);
const readme = fs.readFileSync(
  path.resolve(__dirname, '../../../infra/aws/terraform/envs/dev-isolated/README.md'),
  'utf8',
);

test('isolated Dev plan is manual, pinned, and immutable', () => {
  assert.match(workflow, /^on:\n  workflow_dispatch:/m);
  assert.doesNotMatch(workflow, /^\s+(?:push|pull_request):/m);
  assert.match(workflow, /environment: terraform-readonly-audit/);
  assert.match(workflow, /test "\$GITHUB_REF" = "refs\/heads\/main"/);
  assert.match(workflow, /\[\[ "\$EXPECTED_SHA" =~ \^\[0-9a-f\]\{40\}\$ \]\]/);
  assert.match(workflow, /test "\$GITHUB_SHA" = "\$EXPECTED_SHA"/);
  assert.match(workflow, /test "\$\(git rev-parse HEAD\)" = "\$EXPECTED_SHA"/);
  assert.match(workflow, /actions\/checkout@[0-9a-f]{40} # v7/);
  assert.match(workflow, /hashicorp\/setup-terraform@[0-9a-f]{40} # v4/);
  assert.match(workflow, /aws-actions\/configure-aws-credentials@[0-9a-f]{40} # v6/);
});

test('isolated Dev plan accepts only reviewed candidate inputs', () => {
  assert.match(workflow, /vpc_cidr:/);
  assert.match(workflow, /ami_id:/);
  assert.match(workflow, /instance_type:/);
  assert.match(workflow, /\^ami-\[0-9a-f\]\{17\}\$/);
  assert.match(workflow, /t3\.small\|t3\.medium/);
  assert.match(workflow, /keys == \["foundation"\]/);
});

test('isolated Dev plan is read-only and create-only', () => {
  assert.match(workflow, /terraform init -input=false -lockfile=readonly -migrate-state=false/);
  assert.match(workflow, /terraform plan -input=false -lock=false -detailed-exitcode/);
  assert.match(workflow, /terraform show -json/);
  for (const address of [
    'aws_vpc.dev[0]',
    'aws_subnet.dev[0]',
    'aws_security_group.dev[0]',
    'aws_instance.dev[0]',
    'aws_ebs_volume.dev_data[0]',
    'aws_volume_attachment.dev_data[0]',
  ]) {
    assert.ok(workflow.includes(JSON.stringify(address)), `Missing expected address: ${address}`);
  }
  assert.doesNotMatch(workflow, /terraform\s+apply/);
  assert.doesNotMatch(workflow, /-auto-approve/);
  assert.doesNotMatch(workflow, /terraform\s+(?:import|state\s+(?:mv|rm|push))/);
  assert.doesNotMatch(workflow, /upload-artifact/);
});

test('isolated Dev root remains disconnected and separately stateful', () => {
  assert.match(backend, /key\s+=\s+"recruiterreply\/isolated-dev\/foundation\.tfstate"/);
  assert.match(backend, /allowed_account_ids\s+=\s+\["178522450316"\]/);
  assert.match(root, /ingress\s+=\s+\[\]/);
  assert.match(root, /egress\s+=\s+\[\]/);
  assert.match(root, /disable_api_termination\s+=\s+true/);
  assert.match(root, /prevent_destroy\s+=\s+true/);
  assert.match(readme, /Review only\. Do not apply this root/);
  assert.match(readme, /Never reuse or migrate the existing `envs\/dev` state/);
});

const {spawnSync} = require('node:child_process');
const os = require('node:os');

function runStep(name, env, prelude = '') {
  const script = workflow.split(`- name: ${name}\n`)[1].split('        run: |\n')[1]
    .split('\n      - ')[0].replace(/^          /gm, '');
  return spawnSync('bash', ['-c', prelude + '\n' + script], {encoding: 'utf8', env});
}

test('audit session reads only the isolated prefix and gates init on an empty listing', () => {
  const policy = JSON.parse(workflow.split('inline-session-policy: >-')[1].split('\n      - ')[0]);
  assert.deepEqual(policy.Statement.map(s => [s.Effect, s.Action]), [
    ['Allow', 's3:ListBucket'], ['Allow', 's3:GetObject'],
  ]);
  assert.equal(policy.Statement[0].Condition.StringLike['s3:prefix'], 'recruiterreply/isolated-dev/*');
  assert.ok(policy.Statement[1].Resource.endsWith('/recruiterreply/isolated-dev/foundation.tfstate'));
  assert.match(workflow, /--expected-bucket-owner 178522450316/);
  const validation = workflow.indexOf('Validate audit role');
  assert.ok(validation >= 0 && validation < workflow.indexOf('configure-aws-credentials'));
  for (const count of ['0', '1', 'None']) {
    const result = runStep('Verify bucket owner and unused isolated state prefix',
      {count}, 'aws() { echo "$count"; }');
    assert.equal(result.status === 0, count === '0');
  }
});

test('review accepts canonical private networks only and publishes no raw plan material', t => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'isolated-review-'));
  t.after(() => fs.rmSync(dir, {recursive: true, force: true}));
  const env = {
    RUNNER_TEMP: dir, GITHUB_STEP_SUMMARY: path.join(dir, 'summary'), GITHUB_SHA: 'a'.repeat(40),
    VPC_CIDR: '10.240.8.0/24', AMI_ID: 'ami-00000000000000000', INSTANCE_TYPE: 't3.medium',
  };
  for (const cidr of ['172.32.0.0/24', '10.1.1.2/24', '10.0.0.0/16', '10.0.0.0\n/24']) {
    assert.notEqual(runStep('Validate reviewed foundation inputs', {...env, VPC_CIDR: cidr}).status, 0);
  }
  assert.equal(runStep('Validate reviewed foundation inputs', env).status, 0);

  const changes = ['aws_vpc.dev', 'aws_subnet.dev', 'aws_security_group.dev', 'aws_instance.dev',
    'aws_ebs_volume.dev_data', 'aws_volume_attachment.dev_data'].map(name => ({
    address: name + '[0]', mode: 'managed', change: {actions: ['create'], after: {tag: 'RAW_MARKER'}},
  }));
  const plan = {complete: true, applyable: true, errored: false, resource_changes: changes};
  function review(overrides, code = 2) {
    const result = runStep('Verify exact create-only isolated foundation plan',
      {...env, PLAN: JSON.stringify({...plan, ...overrides}), CODE: String(code)}, `
      terraform() {
        case "$1" in
          plan) echo RAW_MARKER; return "$CODE" ;;
          show) echo "$PLAN" ;;
          *) return 1 ;;
        esac
      }`);
    assert.doesNotMatch(result.stdout + result.stderr, /RAW_MARKER/);
    return result.status;
  }
  for (const code of [0, 1]) assert.notEqual(review({}, code), 0);
  for (const change of [
    {complete: false}, {errored: true}, {applyable: false}, {resource_drift: [{}]},
    {deferred_changes: [{}]}, {checks: [{status: 'unknown'}]}, {output_changes: {x: {}}},
    {resource_changes: changes.slice(1)},
    {resource_changes: [...changes, {address: 'extra', change: {actions: ['no-op']}}]},
    ...[{previous_address: 'old'}, {change: {actions: ['create'], importing: {}}},
      {change: {actions: ['delete', 'create']}}, {address: 'other'}]
      .map(patch => ({resource_changes: [{...changes[0], ...patch}, ...changes.slice(1)]})),
  ]) assert.notEqual(review(change), 0, JSON.stringify(change));
  assert.equal(fs.existsSync(env.GITHUB_STEP_SUMMARY), false);
  assert.equal(review({}), 0);
  const summary = fs.readFileSync(env.GITHUB_STEP_SUMMARY, 'utf8');
  assert.doesNotMatch(summary, /RAW_MARKER/);
  assert.equal(summary.match(/: create$/gm).length, 6);
});
