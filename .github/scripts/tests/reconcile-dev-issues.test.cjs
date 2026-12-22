const test = require('node:test');
const assert = require('node:assert/strict');
const reconcile = require('../reconcile-dev-issues.cjs');
const {linkedIssues, findProject, acceptanceChecklistComplete, postMergeValidationComplete, checksPass, completionIssue, createAuthenticatedClient, requiredChecks} = reconcile;

test('Project write client is authenticated separately from the read client', () => {
  class FakeClient { constructor(options) { this.options = options; } }
  const readGithub = {constructor: FakeClient};
  const writeGithub = createAuthenticatedClient(readGithub, 'project-write-token');
  assert.notEqual(writeGithub, readGithub);
  assert.deepEqual(writeGithub.options, {auth: 'project-write-token'});
  assert.equal(createAuthenticatedClient(readGithub, ''), readGithub);
});

const workflow = require('fs').readFileSync(require('path').join(__dirname, '../../workflows/reconcile-dev-acceptance.yml'), 'utf8');
const [beforeWriter, writer] = workflow.split('\n  reconcile:\n');

test('only a matching bot dispatch or owner retry can start the acceptance wait job', () => {
  assert.doesNotMatch(workflow, /workflow_run|pull_request_target|: write/);
  assert.match(beforeWriter, /workflow_dispatch:\s+inputs:/);
  for (const name of ['acceptance_run_id', 'build_run_id', 'deployed_sha']) {
    assert.match(beforeWriter, new RegExp(name + ':\\s+required: true\\s+type: string'));
  }
  assert.match(beforeWriter, /issues:\s+types: \[labeled\]/);
  assert.match(beforeWriter, /github\.repository == 'moojjoo\/recruiterreply' && github\.ref == 'refs\/heads\/main'/);
  assert.match(beforeWriter, /github\.event_name == 'issues' && github\.event\.label\.name == 'dev-acceptance-verified' &&\s+github\.actor == github\.repository_owner/);
  assert.match(beforeWriter, /github\.event_name == 'workflow_dispatch' && github\.actor == 'github-actions\[bot\]' &&\s+inputs\.deployed_sha == github\.sha/);
});

test('polling uses read permissions and only runs for dispatches', () => {
  assert.match(beforeWriter, /wait-for-acceptance:\s+permissions:\s+contents: read\s+actions: read\s+if:/);
  assert.doesNotMatch(beforeWriter, /secrets\.|PROJECTS_WRITE_TOKEN|continue-on-error/);
  assert.match(beforeWriter, /timeout-minutes: 18/);
  assert.match(beforeWriter, /if: github\.event_name == 'workflow_dispatch'\s+uses: actions\/github-script@[0-9a-f]{40}/);
  assert.match(beforeWriter, /await waitForAcceptance\(context\);/);
});

test('both jobs check out the trusted SHA and reserve project credentials for the serialized writer', () => {
  for (const job of [beforeWriter, writer]) {
    assert.match(job, /uses: actions\/checkout@[0-9a-f]{40}[^\n]*\s+with:\s+ref: \$\{\{ github\.sha \}\}\s+persist-credentials: false/);
    assert.ok(job.includes('GH_TOKEN: ${{ github.token }}'));
    assert.ok(job.includes('github-token: ${{ github.token }}'));
  }
  assert.match(writer, /^\s+needs: wait-for-acceptance\s/);
  assert.doesNotMatch(writer, /\bif:|waitForAcceptance|continue-on-error/);
  assert.match(writer, /group: dev-closeout-\$\{\{ github\.sha \}\}\s+cancel-in-progress: false/);
  assert.ok(writer.includes('PROJECTS_WRITE_TOKEN: ${{ secrets.PROJECTS_WRITE_TOKEN }}'));
  assert.match(writer, /createAuthenticatedClient\(github, process\.env\.PROJECTS_WRITE_TOKEN\)/);
  assert.match(writer, /reconcile\(\{github, writeGithub, context, core\}\)/);
});

test('only explicit Dev-Completes markers qualify', () => {
  assert.deepEqual(linkedIssues('Refs #12\nCloses #13\nDev-Completes: #14\nDev-Completes: #14\nDev-Completes: #15'), [14, 15]);
});
test('missing completion markers never qualify', () => {
  assert.deepEqual(linkedIssues('Closes #239\nFixes #217'), []);
});
test('acceptance checklist fails closed when any item is unchecked', () => {
  assert.equal(acceptanceChecklistComplete('## Acceptance criteria\n- [x] One'), true);
  assert.equal(acceptanceChecklistComplete('## Acceptance criteria\n- [x] One\n- [ ] Two'), false);
  assert.equal(acceptanceChecklistComplete('Dev-Completes: #320'), false);
});
test('post-merge validation is optional for legacy PRs but fails closed when declared', () => {
  assert.equal(postMergeValidationComplete('## Acceptance criteria\n- [x] Complete'), true);
  assert.equal(postMergeValidationComplete('## Post-merge validation\n'), false);
  assert.equal(postMergeValidationComplete('## Post-merge validation\n- [ ] Canary evidence'), false);
  assert.equal(postMergeValidationComplete('## Post-merge validation\n- [x] Canary evidence'), true);
});
test('project matches either GitHub display title or bare title', () => {
  assert.equal(findProject([{id:'p',title:'recruiterreply project'}]).id, 'p');
  assert.equal(findProject([{id:'q',title:"@moojjoo's recruiterreply project"}]).id, 'q');
});
test('missing or ambiguous project fails closed', () => {
  assert.throws(() => findProject([]), /exactly one/);
  assert.throws(() => findProject([{title:'recruiterreply project'},{title:"@moojjoo's recruiterreply project"}]), /exactly one/);
});
test('all required checks must pass on the exact PR head SHA', () => {
  const sha = 'a'.repeat(40);
  const complete = requiredChecks.map(name => ({name, head_sha: sha, app: {id:15368}, status:'completed', conclusion: 'success'}));
  assert.equal(checksPass(complete, sha), true);
  assert.equal(checksPass(complete.slice(1), sha), false);
  assert.equal(checksPass(complete, 'b'.repeat(40)), false);
});
test('only a single consistent final issue can be reconciled', () => {
  const issue = (body, ref = 'codex/320-test') => completionIssue({body, head:{ref}}, 'o/r');
  assert.equal(issue('Dev-Completes: #320'), 320);
  for (const conflict of ['Refs #321', 'Dev-Completes: #321', '/execute 321', 'Closes #321', 'Refs #320']) {
    assert.equal(issue('Dev-Completes: #320\n' + conflict), null);
  }
  assert.equal(issue('Dev-Completes: #320', 'fix/42-wrong'), null);
  assert.equal(issue('~~~\nDev-Completes: #320\n~~~'), null);
  assert.equal(issue('<!-- Dev-Completes: #320 -->'), null);
});

function harness({body = '## Acceptance criteria\n- [x] Complete\n\nDev-Completes: #320', projectItem = true, approvalLabel = true} = {}) {
  const sha = 'a'.repeat(40), headSha = 'b'.repeat(40);
  let state = 'open';
  const comments = [], updates = [], mutations = [];
  const associated = async () => [{number: 42, merged_at: '2026-12-21T00:00:00Z', base: {ref: 'main'}, merge_commit_sha: sha, head: {sha: headSha, repo:{full_name:'o/r'}, ref:'codex/320-case'}, body}];
  const listChecks = async () => requiredChecks.map(name => ({name, head_sha: headSha, app: {id:15368}, status:'completed', conclusion: 'success'}));
  const listComments = async () => comments;
  const github = {
    rest: {
      repos: {listPullRequestsAssociatedWithCommit: associated},
      git: {getRef: async () => ({data:{object:{sha}}})},
      pulls: {get: async () => ({data: (await associated())[0]})},
      checks: {listForRef: listChecks},
      issues: {
        get: async () => ({data: {node_id: 'I_320', state, labels: approvalLabel ? [{name: 'dev-acceptance-verified'}] : []}}),
        listEvents: async () => [],
        listComments,
        createComment: async ({body: comment}) => comments.push({body: comment, user:{login:'o'}}),
        update: async args => { state = args.state; updates.push(args); }
      }
    },
    paginate: async endpoint => endpoint === associated ? associated() : endpoint === listChecks ? listChecks() : endpoint(),
    graphql: async (query, variables) => {
      if (query.includes('projectsV2(first: 100')) return {user: {projectsV2: {nodes: [{id: 'P_1', number: 2, title: 'RecruiterReply Project', fields: {nodes: [{id: 'F_1', name: 'Status', options: [{id: 'O_1', name: 'Done'}]}]}}]}}};
      if (query.includes('projectItems(first: 100')) return {node: {projectItems: {nodes: projectItem ? [{id: 'PI_1', project: {id: 'P_1'}}] : []}}};
      if (query.includes('updateProjectV2ItemFieldValue')) { mutations.push(variables); return {updateProjectV2ItemFieldValue: {projectV2Item: {id: variables.item}}}; }
      throw new Error('Unexpected GraphQL request');
    }
  };
  const notices = [], warnings = [];
  const core = {notice: value => notices.push(value), warning: value => warnings.push(value)};
  const context = {repo: {owner: 'o', repo: 'r'}, sha, ref: 'refs/heads/main', eventName: 'workflow_dispatch', serverUrl: 'https://github.com', runId: 9};
  const verify = async () => ({sha, buildRunId: 9, deploymentId: 10, acceptanceRunId: 11});
  return {verify, github, core, context, comments, updates, mutations, notices, warnings, state: () => state};
}

async function runWithEvidence(subject) {
  const oldToken = process.env.PROJECTS_WRITE_TOKEN;
  process.env.PROJECTS_WRITE_TOKEN = 'configured';
  try { await reconcile(subject); } finally {
    if (oldToken === undefined) delete process.env.PROJECTS_WRITE_TOKEN; else process.env.PROJECTS_WRITE_TOKEN = oldToken;
  }
}

test('verified completion closes issue, marks project Done, and is idempotent', async () => {
  const subject = harness();
  await runWithEvidence(subject);
  await runWithEvidence(subject);
  assert.equal(subject.state(), 'closed');
  assert.equal(subject.updates.length, 1);
  assert.equal(subject.mutations.length, 1);
  assert.equal(subject.comments.length, 1);
  assert.match(subject.comments[0].body, /actions\/runs\/9/);
  assert.match(subject.comments[0].body, /deployment 10/);
  assert.match(subject.comments[0].body, /actions\/runs\/11/);
});
test('missing trusted deployment evidence performs no writes', async () => {
  const subject = harness();
  subject.verify = async () => { throw new Error('missing deployment verification'); };
  await assert.rejects(runWithEvidence(subject), /missing deployment verification/);
  assert.equal(subject.state(), 'open');
  assert.equal(subject.updates.length + subject.mutations.length + subject.comments.length, 0);

});
test('Dev completion does not require a manual approval label', async () => {
  const subject = harness({approvalLabel: false});
  await runWithEvidence(subject);
  assert.equal(subject.state(), 'closed');
  assert.equal(subject.updates.length, 1);
  assert.equal(subject.mutations.length, 1);
  assert.equal(subject.comments.length, 1);
});
test('partial PR and missing project item never close an issue', async () => {
  const partial = harness({body: '## Acceptance criteria\n- [x] Complete\n\nRefs #320'});
  await runWithEvidence(partial);
  assert.equal(partial.state(), 'open');
  const absent = harness({projectItem: false});
  await runWithEvidence(absent);
  assert.equal(absent.state(), 'open');
  assert.match(absent.warnings.join(';'), /not in target project/);
});

test('incomplete post-merge validation never closes an issue', async () => {
  const subject = harness({body: '## Acceptance criteria\n- [x] Complete\n\n## Post-merge validation\n- [ ] Canary evidence\n\nDev-Completes: #320'});
  await runWithEvidence(subject);
  assert.equal(subject.state(), 'open');
  assert.equal(subject.updates.length + subject.mutations.length + subject.comments.length, 0);
  assert.match(subject.warnings.join(';'), /post-merge validation/);
});

test('conflicting, untrusted and incomplete checks cannot close an issue', () => {
  const sha = 'd'.repeat(40);
  const checks = requiredChecks.map(name => ({name, head_sha: sha, app:{id:15368}, status:'completed', conclusion:'success'}));
  assert.ok(requiredChecks.includes('PR readiness policy'));
  for (const change of [{app:{id:1}}, {status:'queued'}, {conclusion:'failure'}]) {
    const bad = {...checks[0], ...change};
    assert.equal(checksPass([bad, ...checks.slice(1)], sha), false);
    assert.equal(checksPass([...checks, bad], sha), false);
  }
});

function retry(subject, number = 320) {
  Object.assign(subject.context, {eventName:'issues', payload:{issue:{number}}});
  return subject;
}

test('owner retry must target the current PR and preserve the label', async () => {
  const other = retry(harness(), 99);
  await runWithEvidence(other);
  assert.equal(other.mutations.length, 0);
  const removed = retry(harness({approvalLabel:false}));
  await assert.rejects(runWithEvidence(removed), /retry authorization/);
  assert.equal(removed.mutations.length, 0);
  const current = retry(harness());
  await runWithEvidence(current);
  assert.equal(current.state(), 'closed');
});

test('a failed final write can be retried without duplicating the evidence comment', async () => {
  const subject = harness();
  const close = subject.github.rest.issues.update;
  subject.github.rest.issues.update = async () => { throw new Error('offline'); };
  await assert.rejects(runWithEvidence(subject), /offline/);
  assert.equal(subject.state(), 'open');
  assert.equal(subject.comments.length, 1);
  subject.github.rest.issues.update = close;
  await runWithEvidence(retry(subject));
  assert.equal(subject.state(), 'closed');
  assert.equal(subject.comments.length, 1);
});

test('partial project write failure leaves the issue open for a safe retry', async () => {
  const subject = harness();
  const original = subject.github.graphql;
  subject.github.graphql = async (query, params) => {
    if (query.includes('mutation')) throw new Error('project offline');
    return original(query, params);
  };
  await assert.rejects(runWithEvidence(subject), /project offline/);
  assert.equal(subject.state(), 'open');
  assert.equal(subject.comments.length, 0);
  subject.github.graphql = original;
  await runWithEvidence(retry(subject));
  assert.equal(subject.state(), 'closed');
});

test('superseded evidence, PR edits and changed issue state block writes', async () => {
  for (const scenario of ['release', 'body', 'issue', 'checks', 'main']) {
    const subject = harness();
    const original = subject.verify;
    let calls = 0;
    subject.verify = async () => {
      const result = await original();
      if (++calls === 2) {
        if (scenario === 'release') result.acceptanceRunId++;
        if (scenario === 'body') subject.github.rest.pulls.get = async () => ({data:{body:'changed'}});
        if (scenario === 'issue') subject.github.rest.issues.get = async () => ({data:{state:'closed'}});
        if (scenario === 'main') subject.github.rest.git.getRef = async () => ({data:{object:{sha:'other'}}});
        if (scenario === 'checks') subject.github.rest.checks.listForRef = async () => [];
      }
      return result;
    };
    await assert.rejects(runWithEvidence(subject), /changed|conflicting trusted/);
    assert.equal(subject.mutations.length + subject.comments.length + subject.updates.length, 0);
  }
});

test('do not reclose a manually reopened issue or accept a forged evidence marker', async () => {
  const reopened = harness();
  reopened.github.rest.issues.listEvents = async () => [{event:'reopened', created_at:'2026-12-22T00:00:00Z'}];
  await runWithEvidence(reopened);
  assert.equal(reopened.mutations.length, 0);
  const forged = harness();
  forged.comments.push({user:{login:'other'},body:'<!-- dev-reconcile:' + forged.context.sha + ':issue-320 -->'});
  await runWithEvidence(forged);
  assert.equal(forged.comments.length, 2);
});

test('ambiguous and partial bodies leave the issue untouched', async () => {
  for (const line of [
    'Dev-Completes: #320, #321', 'Dev-Completes: #320\n- Refs #321',
    'Dev-Completes: #320\nRefs o/r#321', 'Dev-Completes: #321',
    'Dev-Completes: #320\n## Post-merge validation\n- [x] Verified\n## Post-merge validation\n- [ ] Pending',
  ]) {
    const subject = harness({body:'## Acceptance criteria\n- [x] Verified\n\n' + line});
    await runWithEvidence(subject);
    assert.equal(subject.mutations.length, 0, line);
  }
});
