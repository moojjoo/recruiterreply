'use strict';

const assert = require('node:assert/strict');
const {generateKeyPairSync, sign} = require('node:crypto');
const test = require('node:test');
const {verifyIdentity} = require('../recovery-identity.cjs');

const now = 1800000000;
const main = 'a'.repeat(40);
const writer = 'b'.repeat(40);
const repository = 'moojjoo/recruiterreply';
const caller = repository + '/.github/workflows/isolated-dev-recovery-rehearsal.yml@refs/heads/main';
const requestUrl = 'https://run.actions.githubusercontent.com/idtoken?api-version=2.0';
const issuer = 'https://token.actions.githubusercontent.com';
const environment = 'isolated-dev-recovery-rehearsal';
const env = {
  GITHUB_REPOSITORY: repository, GITHUB_REPOSITORY_ID: '1273232896',
  GITHUB_REPOSITORY_OWNER_ID: '6118065', GITHUB_ACTOR_ID: '6118065',
  GITHUB_REF: 'refs/heads/main', GITHUB_EVENT_NAME: 'workflow_dispatch',
  GITHUB_RUN_ATTEMPT: '1', GITHUB_WORKFLOW_REF: caller, GITHUB_WORKFLOW_SHA: main,
  GITHUB_SHA: main, GITHUB_RUN_ID: '12345', EXPECTED_SHA: main, ENABLED_SHA: main,
  APPROVED_RUN: '12345', WRITER_SHA: writer, IDENTITY_MODE: 'identity',
  ACTIONS_ID_TOKEN_REQUEST_URL: requestUrl, ACTIONS_ID_TOKEN_REQUEST_TOKEN: 'synthetic-request-secret',
};
const claims = {
  iss: issuer, aud: 'sts.amazonaws.com', sub: 'repo:' + repository + ':environment:' + environment,
  repository, repository_id: '1273232896', repository_owner_id: '6118065', actor_id: '6118065',
  ref: 'refs/heads/main', event_name: 'workflow_dispatch', run_id: '12345', run_attempt: '1',
  sha: main, environment, workflow: 'Rehearse isolated Dev recovery with synthetic data',
  workflow_ref: caller, workflow_sha: main, job_workflow_sha: writer,
  job_workflow_ref: repository + '/.github/workflows/isolated-dev-recovery-writer.yml@' + writer,
  iat: now - 10, nbf: now - 10, exp: now + 290,
};

const {publicKey, privateKey} = generateKeyPairSync('rsa', {modulusLength: 2048});
const header = {alg: 'RS256', kid: 'fixture'};
const key = {...publicKey.export({format: 'jwk'}), ...header, use: 'sig'};
const encode = value => Buffer.from(JSON.stringify(value)).toString('base64url');
function jwt(overrides = {}, metadata = {}) {
  const body = encode({...header, ...metadata}) + '.' + encode({...claims, ...overrides});
  return body + '.' + sign('RSA-SHA256', Buffer.from(body), privateKey).toString('base64url');
}

const token = jwt();
const endpoints = [requestUrl + '&audience=sts.amazonaws.com', issuer + '/.well-known/jwks'];
const refusal = {message: 'Recovery identity verification failed.'};
let unexpectedRequests = 0;

// Never delegate to a real transport, even for a URL outside the expected two.
function fixture({value = token, keys = [key], intercept} = {}) {
  const calls = [];
  async function fetchImpl(url, options) {
    const index = calls.length;
    calls.push({url: String(url), options});
    if (String(url) !== endpoints[index]) {
      unexpectedRequests++;
      throw new Error('Unexpected endpoint');
    }
    return intercept?.(index) ?? Response.json(index === 0 ? {value} : {keys});
  }
  return {calls, run: (changes = {}) => verifyIdentity({...env, ...changes}, fetchImpl, now)};
}

test.beforeEach(t => {
  unexpectedRequests = 0;
  t.mock.method(globalThis, 'fetch', async () => { throw new Error('Unexpected global fetch'); });
});
test.afterEach(() => {
  assert.equal(globalThis.fetch.mock.callCount(), 0);
  assert.equal(unexpectedRequests, 0);
});

test('valid identity forces the STS audience, contacts only GitHub and keeps credentials off JWKS', async () => {
  const {calls, run} = fixture();
  await run();
  assert.deepEqual(calls.map(call => call.url), endpoints);
  for (const [i, {options}] of calls.entries()) {
    assert.equal(options.redirect, 'error');
    assert.equal(options.method ?? 'GET', 'GET');
    assert.equal(options.body, undefined);
    const authorization = new Headers(options.headers).get('authorization');
    assert.equal(authorization, i === 0 ? 'Bearer ' + env.ACTIONS_ID_TOKEN_REQUEST_TOKEN : null);
  }
});

test('missing activation or mismatched runner context fails before any request', async () => {
  const {calls, run} = fixture();
  for (const field of Object.keys(env)) {
    await assert.rejects(run({[field]: undefined}), refusal, field);
    assert.equal(calls.length, 0, field);
  }
  for (const [field, value] of Object.entries({
    GITHUB_REPOSITORY: 'another/recruiterreply', GITHUB_REPOSITORY_ID: '123',
    GITHUB_REPOSITORY_OWNER_ID: '123', GITHUB_ACTOR_ID: '123', GITHUB_REF: 'refs/heads/test',
    GITHUB_EVENT_NAME: 'push', GITHUB_RUN_ATTEMPT: '2', GITHUB_WORKFLOW_REF: caller + '.other',
    GITHUB_WORKFLOW_SHA: writer, EXPECTED_SHA: writer, ENABLED_SHA: writer,
    APPROVED_RUN: '12346', WRITER_SHA: 'main', IDENTITY_MODE: 'write',
    NODE_OPTIONS: '--trace-warnings', NODE_DEBUG: 'http', NODE_DEBUG_NATIVE: 'http',
    NODE_TLS_REJECT_UNAUTHORIZED: '0', NODE_EXTRA_CA_CERTS: '/fixture', NODE_USE_ENV_PROXY: '1',
  })) {
    await assert.rejects(run({[field]: value}), refusal, field);
    assert.equal(calls.length, 0, field);
  }
});

test('untrusted token request URLs cannot receive the runner credential', async () => {
  for (const url of [
    requestUrl.replace('https:', 'http:'), requestUrl.replace('.com/', '.com.invalid/'),
    requestUrl.replace('run.', 'user@run.'), requestUrl.replace('.com/', '.com:8443/'),
    requestUrl + '&audience=other', requestUrl + '&Audience=other',
    requestUrl + '#fragment', 'https://sts.amazonaws.com/',
  ]) {
    const {calls, run} = fixture();
    await assert.rejects(run({ACTIONS_ID_TOKEN_REQUEST_URL: url}), refusal);
    assert.equal(calls.length, 0);
  }
});

test('signature alone cannot authorize missing or altered identity claims', async () => {
  for (const field of Object.keys(claims)) {
    for (const value of [undefined, 'different']) {
      await assert.rejects(fixture({value: jwt({[field]: value})}).run(), refusal, field);
    }
  }
  for (const change of [
    {aud: [claims.aud]}, {actor_id: Number(claims.actor_id)}, {job_workflow_sha: main},
    {job_workflow_ref: claims.job_workflow_ref.replace(writer, 'refs/heads/main')},
    {exp: now}, {iat: now + 1}, {nbf: now + 1}, {nbf: now - 1}, {exp: claims.iat + 901},
  ]) await assert.rejects(fixture({value: jwt(change)}).run(), refusal);
});

test('only a unique RSA signing key permitting verification is accepted', async () => {
  await fixture({keys: [{...key, kid: 'other'}, {...key, key_ops: ['verify']}]}).run();
  for (const keys of [
    [], [key, key], [{...key, use: 'enc'}], [{...key, alg: 'RS512'}],
    [{...key, kty: 'EC'}], [{...key, n: 'broken'}],
    [{...key, key_ops: ['sign']}], [{...key, key_ops: 'verify'}],
  ]) await assert.rejects(fixture({keys}).run(), refusal);
});

test('malformed JWTs, invalid signatures and algorithm substitutions fail closed', async () => {
  const parts = token.split('.');
  parts[1] = encode({...claims, exp: now + 240});
  for (const value of [
    '', 'not.a.token', token + '.extra', parts.join('.'), jwt({}, {alg: 'none'}),
    jwt({}, {alg: 'HS256'}), jwt({}, {kid: 'unknown'}),
    jwt({}, {jku: 'https://example.invalid/keys'}), jwt({}, {jwk: key}),
  ]) await assert.rejects(fixture({value}).run(), refusal);
});

test('both endpoints fail closed on redirects, HTTP errors or malformed responses without logging', async t => {
  const stdout = t.mock.method(process.stdout, 'write', () => true);
  const stderr = t.mock.method(process.stderr, 'write', () => true);
  const result = await fixture().run();
  assert.ok(result === undefined, 'verifier must not return a credential');
  for (const step of [0, 1]) {
    for (const failure of [
      () => Response.redirect('https://example.invalid/'),
      () => ({ok: true, redirected: true, json: async () => step === 0 ? {value: token} : {keys: [key]}}),
      () => new Response(token, {status: 503}),
      () => new Response('{bad json'),
      () => Response.json({unexpected: token}),
      () => { throw new Error(env.ACTIONS_ID_TOKEN_REQUEST_TOKEN + token); },
    ]) {
      const {calls, run} = fixture({intercept: i => i === step ? failure() : undefined});
      await assert.rejects(run(), refusal);
      assert.equal(calls.length, step + 1);
    }
  }
  assert.equal(stdout.mock.callCount(), 0);
  assert.equal(stderr.mock.callCount(), 0);
});
