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
test('removed or renamed changelog cannot pass even with an exemption', () => {
  assert.equal(evaluate({body},[edited('CHANGELOG.md','removed')]).ok,false);
  assert.equal(evaluate({body},[{filename:'history.md',previous_filename:'CHANGELOG.md',status:'renamed'}]).ok,false);
});
test('empty file list fails closed', () => assert.equal(evaluate({body},[]).ok,false));
