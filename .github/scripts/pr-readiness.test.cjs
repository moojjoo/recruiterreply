'use strict';
const assert = require('node:assert/strict');
const {test} = require('node:test');
const {classifyRisk,validateReadiness} = require('./pr-readiness.cjs');

test('docs and styles are low risk',()=>assert.equal(classifyRisk(['README.md','frontend/src/App.css']),'low'));
test('ordinary app and unit test code is medium',()=>assert.equal(classifyRisk(['frontend/src/components/Card.tsx','backend/Features/Report.cs']),'medium'));
test('mixed sensitive changes escalate to high',()=>assert.equal(classifyRisk(['frontend/src/App.tsx','infra/aws/terraform/main.tf']),'high'));
for(const path of ['.github/workflows/execute-pr-automation.yml','frontend/src/auth/Login.tsx','backend/Payments/StripeWebhook.cs','frontend/package-lock.json','backend/Program.cs','backend/Migrations/AddUser.cs','unknown/feature.ts','frontend/src/config.ts']) {
  test('sensitive or unknown path blocked: '+path,()=>assert.equal(classifyRisk([path]),'high'));
}
test('deleted file requires review',()=>assert.equal(classifyRisk([{filename:'frontend/src/App.tsx',status:'removed'}]),'high'));
test('rename from sensitive path requires review',()=>assert.equal(classifyRisk([{filename:'frontend/src/App.tsx',previous_filename:'backend/Payments/Stripe.cs',status:'renamed'}]),'high'));
test('malformed paths fail closed',()=>assert.equal(classifyRisk(['../frontend/src/App.tsx']),'high'));
test('empty change list fails closed',()=>assert.equal(classifyRisk([]),'high'));
const sha='a'.repeat(40);
const checks=['verify','test','codeql required gate','analyze (javascript-typescript)','analyze (csharp)'].map(name=>({name,head_sha:sha,status:'completed',conclusion:'success'}));
const pr={draft:false,head:{sha},labels:[{name:'automation-ready'}],body:'## Implementation evidence\nCommit abc passed verification workflow tests.\n## Acceptance criteria\n- [x] Feature implemented'};
test('medium code with complete checks is eligible',()=>assert.equal(validateReadiness({pr,checks,changedFiles:[{filename:'frontend/src/App.tsx',status:'modified'}]}).eligible,true));
test('high-risk code requires current-SHA owner authorization in addition to labels and checks',()=>{
 const input={pr,checks,changedFiles:[{filename:'infra/aws/terraform/main.tf',status:'modified'}]};
 assert.equal(validateReadiness(input).eligible,false);
 assert.equal(validateReadiness({...input,ownerAuthorization:true}).eligible,true);
});
test('missing required check blocks medium PR',()=>assert.equal(validateReadiness({pr,checks:checks.slice(1),changedFiles:['frontend/src/App.tsx']}).eligible,false));
test('GitHub capitalization of CodeQL checks is accepted',()=>assert.equal(validateReadiness({pr,checks:checks.map(c=>c.name.startsWith('analyze')?{...c,name:c.name.replace(/^analyze/,'Analyze')}:c),changedFiles:['frontend/src/App.tsx']}).eligible,true));
for (const [label, update] of [
  ['wrong SHA', c => ({...c,head_sha:'b'.repeat(40)} )],
  ['failed conclusion', c => ({...c,conclusion:'failure'} )],
  ['skipped check', c => ({...c,conclusion:'skipped'} )]
]) {
  test(`${label} CodeQL check remains blocking`,()=>assert.equal(validateReadiness({pr,checks:checks.map(c=>c.name === 'analyze (javascript-typescript)' ? update(c) : c),changedFiles:['frontend/src/App.tsx']}).eligible,false));
}
test('absent applicable CodeQL check remains blocking',()=>assert.equal(validateReadiness({pr,checks:checks.filter(c=>c.name !== 'analyze (javascript-typescript)'),changedFiles:['frontend/src/App.tsx']}).eligible,false));
test('changed head SHA blocks stale checks',()=>assert.equal(validateReadiness({pr:{...pr,head:{sha:'b'.repeat(40)}},checks,changedFiles:['frontend/src/App.tsx']}).eligible,false));
test('unresolved thread blocks',()=>assert.equal(validateReadiness({pr,checks,threads:[{isResolved:false,isOutdated:false}],changedFiles:['frontend/src/App.tsx']}).eligible,false));

test('ordinary Markdown is low risk but policy and agent instructions remain high', () => {
  assert.equal(classifyRisk(['CHANGELOG.md','SETUP_GUIDE.md','docs/USAGE_GUIDE.md']), 'low');
  for (const path of ['AGENTS.md','docs/AGENTS.md','docs/DEVELOPMENT_WORKFLOW.md','docs/RELEASE_PROMOTION.md','SECURITY.md','.github/workflows/execute-pr-automation.yml','backend/Auth/Login.cs','backend/Billing/Invoice.cs','infra/main.tf']) {
    assert.equal(classifyRisk(['README.md',path]), 'high', path);
  }
});
test('routine docs still require current checks, an issue link and a non-draft PR', () => {
  const input = {pr, checks, changedFiles:['CHANGELOG.md']};
  assert.equal(validateReadiness(input).eligible, true);
  assert.equal(validateReadiness({...input, linkedIssuePresent:false}).eligible, false);
  assert.equal(validateReadiness({...input, checks:[]}).eligible, false);
  assert.equal(validateReadiness({...input, pr:{...pr,draft:true}}).eligible, false);
});
test('runbooks and notes for sensitive areas stay high risk', () => {
  for (const path of ['docs/AUTHENTICATION_DESIGN.md','docs/STRIPE_WEBHOOK_SANDBOX_RUNBOOK.md','docs/AWS_DEV_DEPLOY.md',
    'docs/SES_PASSWORD_RECOVERY_TEST_PROD_ROLLOUT.md','docs/PROD_CLOUDFRONT_IAM_READINESS.md','docs/release/evidence.md',
    'docs/features/billing-notes.md','docs/SUBSCRIPTION_UNIT_ECONOMICS.md']) {
    assert.equal(classifyRisk(['README.md', path]), 'high', path);
  }
});
test('ordinary docs remain low risk', () => {
  assert.equal(classifyRisk(['docs/ROADMAP.md','docs/PRODUCT_VISION.md','docs/FRONTEND_ARCHITECTURE.md','docs/features/400-email-forwarding-implementation.md']), 'low');
});
test('ordinary Markdown outside docs/ is low risk (#807)', () => {
  assert.equal(classifyRisk(['frontend/README.md','backend/README.md','journal/2026-06-26.md','IMPROVEMENTS_GUIDE.md']), 'low');
  assert.equal(classifyRisk([{filename:'docs/ROADMAP_2027.md',previous_filename:'docs/ROADMAP.md',status:'renamed'}]), 'low');
});
test('agent, policy, release and unknown docs stay high risk (#807)', () => {
  for (const path of ['.agents/skills/promote-build/SKILL.md','.claude/agents/code-reviewer.md','.factory/notes.md',
    '.github/copilot-instructions.md','.github/prompts/execute.prompt.md','docs/support-agent/README.md','CLAUDE.md',
    'docs/security/pr-auto-merge-policy.md','docs/DEPENDABOT_AUTOMERGE.md','docs/IDENTITY_LINKING.md','docs/CONSENT_AUDIT.md',
    'infra/aws/terraform/README.md','backend/Billing/README.md','docs/release-notes.md','CODE_OF_CONDUCT.md','LICENSE.md',
    'docs/guide.mdx','docs/image.png','../README.md']) {
    assert.equal(classifyRisk(['README.md', path]), 'high', path);
  }
  assert.equal(classifyRisk(['README.md', {filename:'README.md', status:'removed'}]), 'high');
  assert.equal(classifyRisk([{filename:'docs/notes.md',previous_filename:'AGENTS.md',status:'renamed'}]), 'high');
});
test('low-risk docs keep draft, issue-link and current-SHA check gates (#807)', () => {
  const input = {pr, checks, changedFiles:['frontend/README.md']};
  assert.equal(validateReadiness(input).eligible, true);
  assert.equal(validateReadiness({...input, pr:{...pr,draft:true}}).eligible, false);
  assert.equal(validateReadiness({...input, linkedIssuePresent:false}).eligible, false);
  assert.equal(validateReadiness({...input, checks:checks.filter(c => c.name !== 'codeql required gate')}).eligible, false);
});
