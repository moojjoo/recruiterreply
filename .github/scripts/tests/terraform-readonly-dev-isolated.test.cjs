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

const pilotWorkflow = fs.readFileSync(
  path.resolve(__dirname, '../../workflows/terraform-readonly-dev-pilot.yml'), 'utf8',
);
const pilotRoot = path.resolve(__dirname, '../../../infra/aws/terraform/envs/dev-isolated');
const pilotScript = fs.readFileSync(path.join(pilotRoot, 'review/remote-plan.sh'), 'utf8');

test('pilot review pins main and reuses only the protected isolated read session', () => {
  assert.match(pilotWorkflow, /^on:\n  workflow_dispatch:\n    inputs:\n      expected_sha:/m);
  assert.doesNotMatch(pilotWorkflow, /^  (?:push|pull_request|workflow_call|schedule):/m);
  assert.match(pilotWorkflow, /environment: terraform-readonly-audit/);
  assert.match(pilotWorkflow, /github.ref == 'refs\/heads\/main' && github.sha == inputs.expected_sha/);
  assert.match(pilotWorkflow, /test "\$\(git rev-parse HEAD\)" = "\$EXPECTED_SHA"/);
  assert.match(pilotWorkflow, /permissions:\n  contents: read\n  id-token: write\n\n/);
  assert.match(pilotWorkflow, /persist-credentials: false/);
  assert.match(pilotWorkflow, /terraform_wrapper: false/);
  assert.match(pilotWorkflow, /terraform_version: '1.14.3'/);
  assert.match(pilotWorkflow, /run: bash review\/remote-plan.sh/);
  const actions = pilotWorkflow.match(/uses: .+/g);
  assert.equal(actions.length, 3);
  for (const action of actions) assert.match(action, /@[a-f0-9]{40} # v\d+$/);
  const auth = source => source.split('      - name: Validate audit role before authentication\n')[1]
    .split('\n      - name: ')[0].replace(/role-session-name: .+/, 'role-session-name: SESSION');
  assert.equal(auth(pilotWorkflow), auth(workflow));
  assert.doesNotMatch(pilotWorkflow + pilotScript, /upload-artifact|terraform\s+(?:apply|destroy|import|state)|-auto-approve/);
  assert.match(pilotScript, /--expected-bucket-owner 178522450316/);
  assert.match(pilotScript, /--prefix recruiterreply\/isolated-dev\//);
  assert.match(pilotScript, /-migrate-state=false/);
  assert.match(pilotScript, /workspace_key_prefix=recruiterreply\/isolated-dev\/workspaces/);
  assert.match(pilotScript, /-lock=false -detailed-exitcode/);
  assert.match(pilotScript, /-var-file=pilot.tfvars/);
});

function pilotPlan() {
  const input = {pilot: true, instance_type: 't3.small', vpc_cidr: '10.240.8.0/24', ami_id: 'ami-0a084a1652a5603a3'};
  const resources = {
    'aws_vpc.dev': {cidr_block: input.vpc_cidr},
    'aws_subnet.dev': {cidr_block: '10.240.8.0/26', availability_zone: 'us-east-1a', map_public_ip_on_launch: false},
    'aws_security_group.dev': {ingress: [], egress: []},
    'aws_ebs_volume.dev_data': {size: 20, encrypted: true, type: 'gp3'},
    'aws_instance.dev': {
      ami: input.ami_id, instance_type: input.instance_type, iam_instance_profile: 'recruiterreply-dev-isolated-host',
      associate_public_ip_address: false, disable_api_termination: true,
      metadata_options: [{http_tokens: 'required', http_put_response_hop_limit: 1}],
      credit_specification: [{cpu_credits: 'standard'}],
      root_block_device: [{encrypted: true, volume_size: 10, volume_type: 'gp3'}],
    },
    'aws_volume_attachment.dev_data': {}, 'aws_iam_role.host': {}, 'aws_iam_instance_profile.host': {},
    'aws_iam_role_policy.host': {}, 'aws_iam_policy.lifecycle': {}, 'aws_dynamodb_table.lifecycle': {},
    'aws_s3_bucket.backups': {}, 'aws_s3_bucket_policy.backups': {}, 'aws_s3_bucket_versioning.backups': {},
    'aws_s3_bucket_public_access_block.backups': {}, 'aws_s3_bucket_server_side_encryption_configuration.backups': {},
  };
  const change = (address, after) => ({address, mode: 'managed', change: {actions: ['create'], before: null, after}});
  return {
    complete: true, applyable: true, errored: false, variables: {foundation: {value: input}},
    checks: [{address: {to_display: 'var.foundation'}, status: 'pass', instances: [{status: 'pass'}]}],
    resource_changes: [
      ...Object.entries(resources).map(([name, after]) => change(name + '[0]', after)),
      ...['bootstrap', 'migration', 'runtime', 'edge-signing', 'proxy']
        .map(key => change(`aws_secretsmanager_secret.dev["${key}"]`, {name: 'RAW_MARKER'})),
    ],
  };
}

test('remote pilot filter rejects incomplete, unsafe or substituted plans', () => {
  for (const mutate of [
    p => { p.complete = false; }, p => { p.applyable = false; }, p => { p.errored = true; },
    p => { p.checks = []; }, p => { p.checks[0].instances[0].status = 'unknown'; },
    p => { p.resource_drift = [{}]; }, p => { p.deferred_changes = [{}]; },
    p => { p.output_changes = {value: {}}; }, p => { p.action_invocations = [{}]; },
    p => { p.variables.foundation.value.pilot = false; },
    p => { p.resource_changes.pop(); }, p => { p.resource_changes.push(p.resource_changes[0]); },
    p => { p.resource_changes[0].address = 'aws_route.other[0]'; },
    p => { p.resource_changes[0].change.actions = ['delete', 'create']; },
    p => { p.resource_changes[0].change.actions = ['update']; },
    p => { p.resource_changes[0].previous_address = 'old'; },
    p => { p.resource_changes[0].change.importing = {}; },
    p => { p.resource_changes[0].change.before = {}; },
    p => { p.resource_changes[1].change.after.map_public_ip_on_launch = true; },
    p => { p.resource_changes[2].change.after.egress = [{}]; },
    p => { p.resource_changes[3].change.after.encrypted = false; },
    p => { p.resource_changes[4].change.after.instance_type = 't3.medium'; },
  ]) {
    const plan = pilotPlan();
    mutate(plan);
    const result = spawnSync('jq', ['-ser', '--arg', 'mode', 'remote', '-f', 'review/check-plan.jq'],
      {cwd: pilotRoot, input: JSON.stringify(plan), encoding: 'utf8'});
    assert.notEqual(result.status, 0, String(mutate));
  }
});

test('pilot review requires an empty prefix twice, cleans temporary material and emits only safe evidence', t => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'pilot-review-'));
  t.after(() => fs.rmSync(dir, {recursive: true, force: true}));
  const summary = path.join(dir, 'summary');
  const harness = `
    aws() {
      if [[ -e "$RUNNER_TEMP/initialized" ]]; then echo "$AFTER"; else echo "$BEFORE"; fi
    }
    terraform() {
      echo RAW_MARKER >&2
      case "$1" in
        init) touch "$RUNNER_TEMP/initialized"; return "$INIT" ;;
        plan) echo RAW_MARKER > "$work/plan"; return "$CODE" ;;
        show) echo "$PLAN"; return "$SHOW" ;;
        *) return 1 ;;
      esac
    }
    source review/remote-plan.sh
  `;
  function run(overrides) {
    const env = {
      RUNNER_TEMP: dir, GITHUB_STEP_SUMMARY: summary, GITHUB_SHA: 'a'.repeat(40),
      PLAN: JSON.stringify(pilotPlan()), BEFORE: '0', AFTER: '0', CODE: '2', INIT: '0', SHOW: '0', ...overrides,
    };
    const result = spawnSync('bash', ['-c', harness], {cwd: pilotRoot, env, encoding: 'utf8'});
    assert.doesNotMatch(result.stdout + result.stderr, /RAW_MARKER/);
    assert.equal(fs.readdirSync(dir).some(name => name.startsWith('pilot.')), false);
    return result;
  }
  for (const failure of [{BEFORE: '1'}, {BEFORE: 'None'}, {INIT: '1'}, {CODE: '0'}, {CODE: '1'},
    {SHOW: '1'}, {PLAN: 'RAW_MARKER'}, {PLAN: '{}'}, {AFTER: '1'}]) {
    assert.notEqual(run(failure).status, 0);
    assert.equal(fs.existsSync(summary), false);
    if (failure.BEFORE) assert.equal(fs.existsSync(path.join(dir, 'initialized')), false);
    fs.rmSync(path.join(dir, 'initialized'), {force: true});
  }
  const result = run({});
  assert.equal(result.status, 0, result.stderr);
  const text = fs.readFileSync(summary, 'utf8');
  assert.match(text, /Plan SHA-256: [a-f0-9]{64}/);
  assert.match(text, /21 creates, no updates or deletes/);
  assert.equal(text.match(/: create$/gm).length, 21);
  assert.doesNotMatch(text, /RAW_MARKER/);
});

test('operator workflows require dedicated protected callers and pass the offline execution contracts', () => {
  for (const mode of ['provision', 'recover']) {
    const source = fs.readFileSync(
      path.resolve(__dirname, `../../workflows/terraform-isolated-dev-${mode}.yml`), 'utf8',
    );
    assert.match(source, /^on:\n  workflow_call:/m);
    assert.doesNotMatch(source, /^  (?:workflow_dispatch|push|pull_request|schedule):|upload-artifact|secrets: inherit/m);
    assert.ok(source.includes(`environment: terraform-isolated-dev-${mode}`));
    assert.ok(source.includes(`role-to-assume: arn:aws:iam::178522450316:role/recruiterreply-dev-isolated-${mode}\n`));
    assert.ok(source.includes(`isolated_dev.py ${mode} --preflight`));
    assert.ok(source.indexOf('--preflight') < source.indexOf('aws-actions/configure-aws-credentials@'));
    assert.match(source, /github.ref == 'refs\/heads\/main'/);
    assert.match(source, /github.sha == inputs.expected_sha/);
    assert.match(source, /github.run_attempt == 1/);
    assert.match(source, /persist-credentials: false/);
    assert.match(source, /group: terraform-readonly-dev-isolated-pilot/);
    for (const action of source.match(/uses: .+/g)) assert.match(action, /@[a-f0-9]{40} # v\d+$/);
    if (mode === 'recover') assert.doesNotMatch(source, /setup-terraform|review_run_id|issues: read/);
  }
  const result = spawnSync('python3', ['-B', path.join(__dirname, 'test_isolated_dev.py')], {encoding: 'utf8'});
  assert.equal(result.status, 0, result.stderr);
});

test('manual pilot callers pin the reviewed operator workflows and restrict dispatch and permissions', () => {
  const pin = '03f2edf7e952b6adc7ce2a877c459429fa1f6f47';
  for (const [mode, field] of [['provision', 'review_run_id'], ['recover', 'version_id']]) {
    const caller = fs.readFileSync(
      path.resolve(__dirname, `../../workflows/terraform-isolated-dev-request-${mode}.yml`), 'utf8',
    );
    assert.deepEqual(caller.match(/^  [\w-]+:/gm), ['  workflow_dispatch:', `  ${mode}:`]);
    assert.deepEqual(caller.match(/^      [\w-]+:/gm), [
      '      expected_sha:', `      ${field}:`, '      contents:',
      ...(mode === 'provision' ? ['      actions:', '      issues:'] : []),
      '      id-token:', '      expected_sha:', `      ${field}:`,
    ]);
    assert.equal(caller.match(/required: true\n        type: string/g)?.length, 2);
    assert.match(caller, /^permissions: \{\}$/m);
    assert.deepEqual(caller.match(/^      .*: write$/gm), ['      id-token: write']);
    assert.ok(caller.includes(`uses: moojjoo/recruiterreply/.github/workflows/terraform-isolated-dev-${mode}.yml@${pin}\n`));
    assert.doesNotMatch(caller, /secrets:|steps:|runs-on:|environment:|concurrency:/);
    const guard = caller.split('    if: >-\n')[1].split('\n    permissions:')[0].trim();
    assert.deepEqual(guard.split(/\s+&&\s+/), [
      "github.repository == 'moojjoo/recruiterreply'", "github.actor_id == '6118065'",
      "github.ref == 'refs/heads/main'", 'github.sha == inputs.expected_sha', 'github.run_attempt == 1',
    ]);
    for (const key of ['expected_sha', field]) {
      assert.ok(caller.includes(key + ': ${{ inputs.' + key + ' }}\n'));
    }
  }
});

test('synthetic first-write recovery verifies ciphertext after the writer exits', () => {
  const suite = path.resolve(__dirname, '../../../tests/offline/test_isolated_dev_recovery.py');
  const result = spawnSync('python3', ['-I', '-B', suite], {encoding: 'utf8', timeout: 30000});
  assert.equal(result.status, 0, result.stderr);
});

test('reusable synthetic writer requires the reviewed caller and helper before AWS authentication', () => {
  const source = fs.readFileSync(path.resolve(__dirname, '../../workflows/isolated-dev-recovery-writer.yml'), 'utf8');
  assert.deepEqual(source.match(/^  [\w-]+:/gm), ['  workflow_call:', '  synthetic-writer:']);
  assert.deepEqual(source.match(/^      \w+:$/gm), ['      expected_sha:', '      recipient_sha256:']);
  assert.match(source, /^permissions: \{\}$/m);
  assert.match(source, /environment: isolated-dev-recovery-rehearsal/);
  const guard = source.split('    environment:')[0];
  assert.match(guard, /github\.sha == vars\.RR831_REHEARSAL_SHA/);
  assert.doesNotMatch(guard, /RR831_REHEARSAL_(?:RUN_ID|RECIPIENT)/);
  assert.ok(source.includes('APPROVED_RUN: ${{ vars.RR831_REHEARSAL_RUN_ID }}'));
  assert.ok(source.includes('RECIPIENT: ${{ vars.RR831_REHEARSAL_RECIPIENT }}'));
  assert.match(source, /github\.actor_id == '6118065'/);
  assert.match(source, /github\.run_attempt == 1/);
  assert.match(source, /github\.ref == 'refs\/heads\/main'/);
  assert.match(source, /persist-credentials: false/);
  assert.doesNotMatch(source, /upload-artifact|secrets:|terraform (?:apply|plan)|isolated_dev\.py|s3:Delete/);
  const auth = source.indexOf('aws-actions/configure-aws-credentials@');
  assert.ok(source.includes('synthetic_recovery.py preflight'));
  assert.ok(source.indexOf('synthetic_recovery.py preflight') < auth);
  assert.ok(auth < source.indexOf('synthetic_recovery.py write'));
  assert.match(source, /role-to-assume: arn:aws:iam::178522450316:role\/recruiterreply-dev-synthetic-writer\n/);
  const policy = JSON.parse(source.split('inline-session-policy: >-')[1].split('\n      - name:')[0]);
  assert.deepEqual(policy.Statement, [{
    Effect: 'Allow', Action: 's3:PutObject',
    Resource: 'arn:aws:s3:::recruiterreply-terraform-state-178522450316/rr831-recovery/pilot-synthetic/${{ github.run_id }}.age',
    Condition: {StringEquals: {'s3:x-amz-server-side-encryption': 'AES256', 's3:if-none-match': '*'}},
  }]);
  assert.ok(guard.includes("github.event_name == 'workflow_dispatch' &&"));
  assert.ok(guard.includes("github.workflow_ref == 'moojjoo/recruiterreply/.github/workflows/isolated-dev-recovery-rehearsal.yml@refs/heads/main' &&"));
  assert.ok(guard.includes('github.sha == inputs.expected_sha &&'));
  assert.doesNotMatch(source, /secrets:|secrets\.|write-all/);
  const helper = '.github/scripts/synthetic_recovery.py';
  const hash = require('node:crypto').createHash('sha256')
    .update(fs.readFileSync(path.resolve(__dirname, '../../..', helper))).digest('hex');
  const check = source.indexOf(`echo '${hash}  ${helper}' | sha256sum -c -`);
  assert.ok(check > source.indexOf('actions/checkout@') && check < source.indexOf('synthetic_recovery.py preflight'));
});

test('only the manual synthetic rehearsal may call the pinned writer with the two approved inputs', () => {
  const directory = path.resolve(__dirname, '../../workflows');
  const caller = 'isolated-dev-recovery-rehearsal.yml';
  const writer = 'isolated-dev-recovery-writer.yml';
  const pin = 'f9c4e4d0b1cccf585d6473714521bd67bbff658c';
  const callers = fs.readdirSync(directory).filter(file => /\.ya?ml$/.test(file) &&
    fs.readFileSync(path.join(directory, file), 'utf8').includes(writer));
  assert.deepEqual(callers, [caller]);
  const source = fs.readFileSync(path.join(directory, caller), 'utf8');
  assert.deepEqual(source.match(/^  [\w-]+:/gm), ['  workflow_dispatch:', '  synthetic-writer:']);
  assert.match(source, /^permissions: \{\}$/m);
  assert.deepEqual(source.match(/^      \w+:$/gm), ['      expected_sha:', '      recipient_sha256:']);
  assert.equal(source.match(/type: string\n        required: true/g)?.length, 2);
  assert.doesNotMatch(source, /secrets:|steps:|runs-on:|environment:|write-all/);
  const [guard, job] = source.split('    if: >-\n')[1].split('    permissions:\n');
  assert.deepEqual(guard.trim().split(/\s+&&\s+/), [
    "github.repository == 'moojjoo/recruiterreply'", "github.actor_id == '6118065'",
    "github.event_name == 'workflow_dispatch'", "github.ref == 'refs/heads/main'",
    'github.run_attempt == 1', 'github.sha == inputs.expected_sha', 'github.sha == vars.RR831_REHEARSAL_SHA',
  ]);
  assert.deepEqual(job.trim().split('\n').map(line => line.trim()), [
    'contents: read', 'id-token: write', `uses: moojjoo/recruiterreply/.github/workflows/${writer}@${pin}`,
    'with:', 'expected_sha: ${{ inputs.expected_sha }}', 'recipient_sha256: ${{ inputs.recipient_sha256 }}',
  ]);
});

test('synthetic recovery handles failed writes and rejects invalid evidence offline', () => {
  const result = spawnSync('python3', ['-I', '-B', path.join(__dirname, 'test_synthetic_recovery.py')],
    {encoding: 'utf8', timeout: 30000});
  assert.equal(result.status, 0, result.stderr);
});
