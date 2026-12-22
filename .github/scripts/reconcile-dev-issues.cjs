// Post-deployment reconciliation: fail closed on missing evidence or permissions.
const assert = require('node:assert/strict');
const MARKER = /^Dev-Completes:[ \t]+#([1-9]\d*)[ \t]*\r?$/gim;
const {verifyDevCloseout} = require('./verify-dev-closeout.cjs');
const {issueRoutingText, issueNumberFromPullRequest, acceptanceChecklistComplete,
  postMergeValidationComplete} = require('./pr-issue-linking.cjs');
const requiredChecks = ['verify', 'test', 'CodeQL required gate', 'PR readiness policy'];

function linkedIssues(body = '') {
  return [...new Set([...issueRoutingText(body).matchAll(MARKER)].map(m => Number(m[1])))];
}
function findProject(projects) {
  const matches = projects.filter(p => ["recruiterreply project", "@moojjoo's recruiterreply project"].includes(p.title.toLowerCase()));
  if (matches.length !== 1) throw new Error('Expected exactly one RecruiterReply GitHub Project; found ' + matches.length);
  return matches[0];
}
function checksPass(checks, headSha, names = requiredChecks) {
  return names.every(name => {
    const matching = checks.filter(check => check.name === name && check.head_sha === headSha);
    return matching.length === 1 && matching[0].app?.id === 15368 &&
      matching[0].status === 'completed' && matching[0].conclusion === 'success';
  });
}
function completionIssue(pr, repository) {
  const body = issueRoutingText(pr.body);
  const ids = linkedIssues(body);
  if (ids.length !== 1 || (body.match(/\bDev-Completes\s*:/gi) || []).length !== 1 ||
      /^\s*(?:[-*]\s+)?Refs\b/im.test(body)) return null;
  const branch = /^codex\/(\d+)(?:-|$)/.exec(pr.head.ref);
  if (branch && Number(branch[1]) !== ids[0]) return null;
  // Count the final marker alongside branch, explicit scope and closing links.
  const routed = issueNumberFromPullRequest({...pr, body: body + '\n/execute ' + ids[0]}, repository);
  return routed === ids[0] ? routed : null;
}

function createAuthenticatedClient(github, token) {
  if (!token) return github;
  const Client = github.constructor;
  if (typeof Client !== 'function') throw new Error('Unable to create the Project write client');
  return new Client({auth: token});
}

module.exports = async ({github, writeGithub = github, context, core, verify = verifyDevCloseout}) => {
  const {owner, repo} = context.repo;
  const sha = context.sha;
  if (!process.env.PROJECTS_WRITE_TOKEN) throw new Error('Missing project writer token');
  const evidence = await verify(context);
  const prs = await github.paginate(github.rest.repos.listPullRequestsAssociatedWithCommit,
    {owner, repo, commit_sha: sha, per_page: 100});
  const merged = prs.filter(pr => pr.merged_at && pr.base.ref === 'main' && pr.merge_commit_sha === sha);
  if (merged.length !== 1) {
    core.notice('No unique merged PR for accepted SHA; no issues changed.');
    return;
  }
  const [pr] = merged;
  if (pr.head.repo?.full_name !== owner + '/' + repo || !/^[0-9a-f]{40}$/.test(pr.head.sha)) {
    core.warning('Untrusted PR source. Manual review required.');
    return;
  }
  const issueNumber = completionIssue(pr, owner + '/' + repo);
  if (!issueNumber || (context.eventName === 'issues' && context.payload.issue.number !== issueNumber)) {
    core.notice('No unambiguous matching completion marker; no issues changed.');
    return;
  }
  const runUrl = id => `${context.serverUrl}/${owner}/${repo}/actions/runs/${id}`;
  const body = issueRoutingText(pr.body);
  if ((body.match(/^## Acceptance criteria/igm) || []).length !== 1 ||
      (body.match(/^## Post-merge validation/igm) || []).length > 1 ||
      !acceptanceChecklistComplete(body) || !acceptanceChecklistComplete(pr.body)) {
    core.warning(`#${pr.number}: ambiguous or incomplete acceptance checklist; skipped`);
    return;
  }
  if (!postMergeValidationComplete(body) || !postMergeValidationComplete(pr.body)) {
    core.warning(`#${pr.number}: post-merge validation is missing or incomplete; skipped`);
    return;
  }
  const result = await writeGithub.graphql(`query {
    user(login: "moojjoo") {
      projectsV2(first: 100) {
        nodes { id number title fields(first: 100) { nodes {
          ... on ProjectV2SingleSelectField { id name options { id name } }
        } } }
      }
    }
  }`);
  const target = findProject(result.user?.projectsV2?.nodes || []);
  assert.equal(target.number, 2, 'Unexpected project');
  const field = target.fields.nodes.find(f => f.name === 'Status' && f.options);
  const done = field?.options.find(o => o.name === 'Done');
  if (!field || !done) throw new Error('Project Status/Done field missing');
  const issue_number = issueNumber;
  const {data: issue} = await github.rest.issues.get({owner, repo, issue_number});
  if (issue.pull_request) return;
  const items = await writeGithub.graphql(`query($id: ID!) {
    node(id: $id) { ... on Issue { projectItems(first: 100) {
      nodes { id project { id } }
    } } }
  }`, {id: issue.node_id});
  const item = items.node?.projectItems?.nodes?.find(i => i.project.id === target.id);
  if (!item) {
    core.warning(`#${issue_number}: not in target project; skipped`);
    return;
  }
  if (issue.state !== 'open') {
    core.notice(`#${issue_number}: already closed; no changes`);
    return;
  }
  const marker = `<!-- dev-reconcile:${sha}:issue-${issue_number} -->`;
  const message = `${marker}\nDev acceptance verified. PR #${pr.number}, deployed SHA \`${sha}\`, deployment ${evidence.deploymentId}. Build ${runUrl(evidence.buildRunId)} and acceptance ${runUrl(evidence.acceptanceRunId)}.\nProject status is Done.`;
  // Re-read the release and manual gates after collecting project and check data.
  const latest = await verify(context);
  assert.deepEqual(latest, evidence, 'Dev evidence changed');
  const checks = await github.paginate(github.rest.checks.listForRef,
    {owner, repo, ref: pr.head.sha, per_page: 100, filter: 'latest'});
  if (!checksPass(checks, pr.head.sha)) throw new Error('Missing or conflicting trusted PR checks');
  const events = await github.paginate(github.rest.issues.listEvents, {owner, repo, issue_number, per_page: 100});
  if (events.some(event => event.event === 'reopened' && Date.parse(event.created_at) >= Date.parse(pr.merged_at))) {
    core.warning('Issue reopened after merge. Manual review required.');
    return;
  }
  const comments = await github.paginate(github.rest.issues.listComments, {owner, repo, issue_number, per_page: 100});
  const {data: fresh} = await github.rest.pulls.get({owner, repo, pull_number: pr.number});
  if (fresh.body !== pr.body || fresh.head.sha !== pr.head.sha || fresh.merge_commit_sha !== sha) {
    throw new Error('Pull request changed during verification');
  }
  const {data: current} = await github.rest.issues.get({owner, repo, issue_number});
  if (current.state !== 'open' || current.node_id !== issue.node_id || current.updated_at !== issue.updated_at ||
      (context.eventName === 'issues' && !current.labels.some(label => label.name === 'dev-acceptance-verified'))) {
    throw new Error('Issue or retry authorization changed during verification');
  }
  const {data: main} = await github.rest.git.getRef({owner, repo, ref: 'heads/main'});
  assert.equal(main.object.sha, sha, 'Main changed before closeout');
  await writeGithub.graphql(`mutation($project: ID!, $item: ID!, $field: ID!, $option: String!) {
    updateProjectV2ItemFieldValue(input: {
      projectId: $project, itemId: $item, fieldId: $field,
      value: {singleSelectOptionId: $option}
    }) { projectV2Item { id } }
  }`, {project: target.id, item: item.id, field: field.id, option: done.id});
  // Comment first so a closure failure can be retried without losing the audit trail.
  if (!comments.some(c => c.user?.login === owner && c.body === message)) {
    await writeGithub.rest.issues.createComment({owner, repo, issue_number, body: message});
  }
  await writeGithub.rest.issues.update({owner, repo, issue_number, state: 'closed', state_reason: 'completed'});
  core.notice(`#${issue_number}: closed and marked Done`);
};
module.exports.linkedIssues = linkedIssues;
module.exports.findProject = findProject;
module.exports.acceptanceChecklistComplete = acceptanceChecklistComplete;
module.exports.postMergeValidationComplete = postMergeValidationComplete;
module.exports.checksPass = checksPass;
module.exports.completionIssue = completionIssue;
module.exports.createAuthenticatedClient = createAuthenticatedClient;
module.exports.requiredChecks = requiredChecks;
