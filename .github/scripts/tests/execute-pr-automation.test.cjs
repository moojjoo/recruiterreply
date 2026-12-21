'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

const workflow = fs.readFileSync(path.join(__dirname, '../../workflows/execute-pr-automation.yml'), 'utf8');
const signal = fs.readFileSync(path.join(__dirname, '../../workflows/pr-automation-signal.yml'), 'utf8');

test('pull request changes reach the trusted workflow without pull_request_target', () => {
  // GitHub rejects pull_request_target runs on this public repository at startup.
  for (const source of [workflow, signal]) assert.doesNotMatch(source, /^  pull_request_target:/m);
  const name = signal.match(/^name: (.+)$/m)[1];
  const watched = JSON.parse(workflow.match(/workflow_run:\s*\n\s*workflows: (\[.*\])/)[1]);
  assert.ok(watched.includes(name));
  assert.match(signal, /^  pull_request:$/m);
  for (const type of ['opened', 'ready_for_review', 'synchronize', 'reopened', 'edited', 'labeled', 'unlabeled', 'converted_to_draft']) {
    assert.match(signal, new RegExp(`types: \\[.*\\b${type}\\b.*\\]`));
  }
});

test('the pull request signal is unprivileged and passes on no PR content', () => {
  assert.match(signal, /^permissions: \{\}$/m);
  assert.equal(signal.match(/permissions:/g).length, 1);
  assert.doesNotMatch(signal, /\$\{\{|uses:|secrets/);
});

test('trusted workflow accepts owner commands and serializes asynchronous reevaluation', () => {
  assert.match(workflow, /issue_comment:\s*\n\s*types: \[created\]/);
  assert.match(workflow, /concurrency:[\s\S]*cancel-in-progress: false/);
  assert.match(workflow, /context\.payload\.comment\?\.user\?\.login !== ownerLogin/);
  const untrustedBranch = workflow.match(/if \(context\.payload\.comment\?\.user\?\.login !== ownerLogin\) \{([\s\S]*?)\} else if/);
  assert.ok(untrustedBranch && !/\bcontinue\b/.test(untrustedBranch[1]));
  assert.match(workflow, /group: execute-pr-automation-.*pull_request\.number.*workflow_run\.pull_requests\[0\]\.number.*event\.issue\.number/);
  assert.match(workflow, /resolveTargetPullRequestNumber\(context\.eventName, context\.payload\)/);
  assert.match(workflow, /throw new Error\(message\)/);
  assert.doesNotMatch(workflow, /workflow_dispatch:/);
  assert.match(workflow, /pull_request_review:[\s\S]*types: \[submitted, dismissed\]/);
  assert.doesNotMatch(workflow, /pull_request_review_thread:/);
});



test('Dependabot eligibility is evaluated before unmanaged PRs are skipped', () => {
  const classify = workflow.indexOf('policy.classifyDependabotUpdate');
  const skip = workflow.indexOf('!labeled && !managed && !trustedDependabotUpdate');
  assert.ok(classify >= 0 && skip > classify);
  assert.doesNotMatch(workflow, /if \(!labeled && !managed\) continue/);
  assert.match(workflow, /if \(!labeled && managed\)[\s\S]*labels: \['execute-dev'\]/);
  assert.match(workflow, /Dependabot eligibility=/);
  assert.match(workflow, /readiness=/);
});

test('high-risk authorization is invalidated on changed heads or revocation', () => {
  assert.match(workflow, /current\.head\.sha !== full\.head\.sha/);
  assert.match(workflow, /disablePullRequestAutoMerge/);
  assert.match(workflow, /ownerAuthorization:authorization\.authorized/);
});

test('high-risk merge is atomically bound to the re-read head SHA', () => {
  const cleanup = workflow.indexOf("risk === 'high' && item.autoMergeRequest");
  const readiness = workflow.indexOf('policy.validateReadiness');
  const reread = workflow.indexOf('current.head.sha !== full.head.sha');
  const expectedShaMerge = workflow.indexOf("sha:current.head.sha");
  const enable = workflow.indexOf('enablePullRequestAutoMerge');
  assert.ok(cleanup >= 0 && readiness > cleanup && reread > readiness && expectedShaMerge > reread && enable > expectedShaMerge);
  assert.match(workflow, /if \(risk === 'high' && !majorDependabotUpdate\)[\s\S]*github\.rest\.pulls\.merge/);
});

test('protected REST merge has the required least-privilege repository permission', () => {
  assert.match(workflow, /permissions:[\s\S]*contents: write/);
  assert.match(workflow, /github\.rest\.pulls\.merge\([\s\S]*sha:current\.head\.sha/);
  assert.doesNotMatch(workflow, /personal access token/i);
});

test('successful protected merges explicitly dispatch the existing Dev build', () => {
  assert.match(workflow, /permissions:[\s\S]*actions: write/);
  assert.match(workflow, /github\.rest\.actions\.createWorkflowDispatch\(\{owner, repo, workflow_id:'build\.yml', ref:'main'\}\)/);
  assert.match(workflow, /Merged; Dev deployment dispatch failed/);
});

test('publishes a stable native readiness check without automation-ready labels', () => {
  assert.match(workflow, /checks: write/);
  assert.match(workflow, /PR readiness policy/);
  assert.match(workflow, /checks\.create/);
  assert.match(workflow, /checks\.update/);
  assert.doesNotMatch(workflow, /automation-ready/);
});

test('closing links opt in through the shared tested helper, with the repository scope (#807)', () => {
  assert.match(workflow, /const managed = executeDevOptIn\(full, `\$\{owner\}\/\$\{repo\}`\)/);
  assert.match(workflow, /issueNumberFromPullRequest\(full, `\$\{owner\}\/\$\{repo\}`\)/);
  assert.doesNotMatch(workflow, /does not opt a PR into execute-dev/);
  const optIn = workflow.indexOf('executeDevOptIn(full');
  const label = workflow.indexOf("labels: ['execute-dev']");
  assert.ok(optIn >= 0 && label > optIn);
});

// Exercise the actual trusted github-script step with offline API responses.
async function evaluate({file = 'README.md', scope = true, fork = false, command, reject = false, count = 1, delayed = false, revoke = false, dispatchError = false, otherPr = false, propagation = {}} = {}) {
  const owner = 'owner', repo = 'repo', sha = 'a'.repeat(40);
  const pr = {
    number: 920, state: 'open', draft: false, labels: [], changed_files: count,
    head: {sha, ref: 'codex/topic', repo: {full_name: fork ? 'fork/repo' : 'owner/repo'}},
    base: {ref: 'main'},
    body: (scope ? '/execute 831\nRefs #831\n' : '') +
      '## Implementation evidence\nCommit passed workflow tests locally.\n## Acceptance criteria\n- [x] Tested'
  };
  const context = {repo: {owner, repo}, eventName: 'workflow_run', payload: {
    workflow_run: {event: 'pull_request', head_sha: sha, pull_requests: fork ? [] : [{number: pr.number}]}
  }};
  const created_at = new Date(Date.now() - 10000).toISOString();
  if (command) {
    context.eventName = 'issue_comment';
    context.payload = {issue: {number: pr.number, pull_request: {}}, comment: {user: {login: owner}, body: command, created_at}};
  }
  const events = [];
  const checks = ['verify','test','CodeQL required gate','Analyze (javascript-typescript)','Analyze (csharp)']
    .map(name => ({name, status: 'completed', conclusion: 'success', head_sha: sha}));
  const comments = [];
  const prior = {name: 'PR readiness policy', app: {id:15368}, external_id: 'readiness:owner/repo:' + (otherPr ? 919 : 920) + ':' + sha,
    head_sha: sha, started_at: new Date(Date.parse(created_at) + (delayed ? 1000 : -1000)).toISOString()};
  let published, polls = 0;
  const github = {
    paginate: method => method(),
    graphql: async query => {
      if (query.includes('enablePullRequestAutoMerge')) return events.push('auto');
      return {repository: {pullRequest: {id: 'PR', reviewThreads: {nodes: []}}}};
    },
    rest: {
      repos: {get: () => ({data: {owner: {login: owner}}})},
      pulls: {
        list: () => [pr], get: () => ({data: {...pr, mergeable:true,
          mergeable_state:polls < (propagation.delay || 0) ? 'blocked' : 'clean',
          ...(published && propagation.pr)}}), listFiles: () => [{filename: file, status: 'modified'}],
        listReviews: () => ({data: []}),
        merge: input => {
          events.push('merge:' + input.sha);
          if (reject) throw new Error('protected');
          return {data: {merged: true}};
        }
      },
      issues: {get: () => ({data: {}}), listComments: () => {
        const latest = [...comments];
        if ((revoke || (published && propagation.revoke)) && comments.length) latest.push({user:{login:owner}, body:'/revoke-execute-dev 831', created_at:new Date().toISOString()});
        return latest;
      }, addLabels() {}, createComment: ({body}) => comments.push({user:{login:'github-actions[bot]'}, body})},
      checks: {
        listForRef: input => {
          if (published && propagation.error) throw new Error('unavailable');
          if (published && input.check_name && input.filter === 'latest') {
            polls++;
            if (propagation.missing) return {data:{total_count:0, check_runs:[]}};
            return {data:{total_count:1, check_runs:[{...published, ...propagation.check}]}};
          }
          return {data: {check_runs: command && input.check_name ? [prior] : checks}};
        },
        update: input => {
          if (published) assert.equal(input.check_run_id, published.id);
          assert.equal(otherPr, false, 'must never reuse another PR check at the same SHA');
          return github.rest.checks.create(input);
        },
        create: input => {
          assert.equal(input.name, 'PR readiness policy');
          assert.equal(input.head_sha, sha);
          events.push(input.conclusion);
          published = {...input, id:42, app:{id:15368}};
          return {data:published};
        }
      },
      actions: {createWorkflowDispatch: input => {
        if (dispatchError) throw new Error('dispatch failed');
        events.push(input.workflow_id);
      }}
    }
  };
  const script = workflow.split('          script: |\n')[1].replace(/^            /gm, '');
  const run = new Function('github', 'context', 'core', 'require', 'setTimeout', 'return (async () => {\n' + script + '\n})();');
  const localRequire = name => require(path.resolve(__dirname, '../../..', name));
  await run(github, context, {notice() {}, warning() {}, error() { events.push('error'); }}, localRequire, resolve => { events.push('wait'); resolve(); });
  return events;
}

test('routine PRs keep automatic merging without an owner command', async () => {
  for (const file of ['README.md', 'frontend/src/App.tsx']) {
    assert.deepEqual(await evaluate({file}), ['success', 'auto']);
  }
});

test('unmanaged, fork and incomplete file lists publish a blocking check', async () => {
  for (const input of [{scope:false}, {fork:true}, {count:2}]) {
    assert.deepEqual(await evaluate(input), ['failure']);
  }
});

test('#920 with green CI needs its own authorization before protected merge', async () => {
  const file = '.github/workflows/isolated-dev-recovery-writer.yml';
  for (const command of [undefined, '/execute-dev 709', '/revoke-execute-dev 831']) {
    assert.deepEqual(await evaluate({file, command}), ['failure']);
  }
  const command = '/execute-dev 831';
  for (const state of [{delayed:true}, {revoke:true}, {otherPr:true}]) {
    assert.deepEqual(await evaluate({file, command, ...state}), ['failure']);
  }
  const merge = 'merge:' + 'a'.repeat(40);
  assert.deepEqual(await evaluate({file, command}), ['success', merge, 'build.yml']);
  assert.deepEqual(await evaluate({file, command, dispatchError:true}), ['success', merge, 'error']);
  assert.deepEqual(await evaluate({file, command, reject:true}), ['success', merge, 'failure']);
});

test('protected merge waits for the scoped trusted check and clean merge state', async () => {
  const request = {file: '.github/workflows/build.yml', command:'/execute-dev 831'};
  assert.deepEqual(await evaluate({...request, propagation:{delay:2}}),
    ['success','wait','wait','merge:' + 'a'.repeat(40),'build.yml']);
  for (const propagation of [
    {missing:true}, {delay:11}, {check:{app:{id:1}}}, {check:{id:77}},
    {check:{external_id:'different'}}, {check:{head_sha:'b'.repeat(40)}},
    {check:{conclusion:'failure'}}, {check:{status:'in_progress'}}
  ]) {
    assert.deepEqual(await evaluate({...request, propagation}), ['success', ...Array(9).fill('wait'), 'failure']);
  }
  for (const propagation of [{pr:{head:{sha:'b'.repeat(40)}}}, {pr:{draft:true}}, {error:true}, {revoke:true}]) {
    assert.deepEqual(await evaluate({...request, propagation}), ['success','failure']);
  }
});
