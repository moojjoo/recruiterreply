'use strict';
const {test} = require('node:test');
const assert = require('node:assert/strict');
const {evaluate} = require('../pr-changelog-policy.cjs');

const edited = (filename, status = 'modified') => ({filename, status});
const ui = edited('frontend/src/pages/Offers.tsx');
const note = edited('CHANGELOG.md');
const body = 'Changelog: N/A — Reorganizes unit test fixtures without changing behavior.';
const bot = {user:{login:'dependabot[bot]',type:'Bot'},head:{ref:'dependabot/npm_and_yarn/frontend/foo'}};

test('a changelog edit passes', () => assert.equal(evaluate({}, [ui,note]).ok, true));
test('a specific documented exemption passes', () => assert.equal(evaluate({body},[ui]).ok,true));
test('missing, placeholder and multiple exemption lines fail', () => {
  for (const x of ['', 'Changelog: N/A — reason', body+'\n'+body]) assert.equal(evaluate({body:x},[ui]).ok,false);
});
test('quoted and fenced examples cannot act as the exemption', () => {
  for (const x of ['> '+body, '    '+body, '<!-- '+body+' -->', '~~~\n'+body+'\n~~~']) assert.equal(evaluate({body:x},[ui]).ok,false);
});
test('genuine dependency-only bot passes but mixed changes and lookalikes do not', () => {
  const dep = edited('frontend/package-lock.json');
  assert.equal(evaluate(bot,[dep]).ok,true);
  assert.equal(evaluate(bot,[dep,ui]).ok,false);
  assert.equal(evaluate({...bot,user:{login:'dependabot[bot]',type:'User'}},[dep]).ok,false);
  assert.equal(evaluate(bot,[edited('.github/workflows/build.yml')]).ok,false);
});
test('Dependabot dotnet tool manifest updates pass', () => {
  const nuget = {...bot,head:{ref:'dependabot/nuget/backend/dot-config/dotnet-ef-11.0.1'}};
  const tools = edited('backend/.config/dotnet-tools.json');
  assert.equal(evaluate(nuget,[tools]).ok,true);
  assert.equal(evaluate(nuget,[tools,ui]).ok,false);
  assert.equal(evaluate({},[tools]).ok,false);
});
test('Dependabot action updates pass only when every changed line is an action reference', () => {
  const actions = {...bot,head:{ref:'dependabot/github_actions/actions/setup-node-7.2.0'}};
  const workflow = (patch, filename = '.github/workflows/build.yml') => ({...edited(filename),patch});
  const pin = '@@ -1,3 +1,3 @@\n     steps:\n-      - uses: actions/setup-node@949feb2 # v7\n+      - uses: actions/setup-node@8fccf15 # v7\n         with:';
  const named = '@@ -1,2 +1,2 @@\n-        uses: aws-actions/configure-aws-credentials@4566689 # v6\n+        uses: aws-actions/configure-aws-credentials@dc15517 # v6';
  assert.equal(evaluate(actions,[workflow(pin),workflow(named,'.github/workflows/promote.yml')]).ok,true);
  assert.equal(evaluate(actions,[workflow(pin+'\n+      - run: echo changed')]).ok,false);
  assert.equal(evaluate(actions,[workflow(undefined)]).ok,false);
  assert.equal(evaluate(actions,[workflow(pin),ui]).ok,false);
  assert.equal(evaluate(actions,[workflow(pin,'.github/scripts/build.yml')]).ok,false);
  assert.equal(evaluate(bot,[workflow(pin)]).ok,false);
  assert.equal(evaluate({...actions,user:{login:'someone',type:'User'}},[workflow(pin)]).ok,false);
});
test('removed or renamed changelog cannot pass even with an exemption', () => {
  assert.equal(evaluate({body},[edited('CHANGELOG.md','removed')]).ok,false);
  assert.equal(evaluate({body},[{filename:'history.md',previous_filename:'CHANGELOG.md',status:'renamed'}]).ok,false);
});
test('empty file list fails closed', () => assert.equal(evaluate({body},[]).ok,false));
