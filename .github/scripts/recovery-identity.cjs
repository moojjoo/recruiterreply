'use strict';

// RR-831 identity rehearsal only. Never exchange this token for credentials.
const { createPublicKey, verify } = require('node:crypto');

const issuer = 'https://token.actions.githubusercontent.com';
const audience = 'sts.amazonaws.com';
const repo = 'moojjoo/recruiterreply';
const workflows = repo + '/.github/workflows/isolated-dev-recovery-';
const main = 'refs/heads/main';
const caller = workflows + 'rehearsal.yml@' + main;
const environment = 'isolated-dev-recovery-rehearsal';
const failure = 'Recovery identity verification failed.';

function check(condition) {
  if (!condition) throw new Error(failure);
}

function matchFields(actual, expected) {
  check(Object.entries(expected).every(([name, value]) => actual[name] === value));
}

function expectedClaims(env) {
  const { GITHUB_SHA: sha, GITHUB_RUN_ID: run, WRITER_SHA: pin } = env;
  check([sha, pin].every(value => typeof value === 'string' && /^[a-f0-9]{40}$/.test(value)));
  check(typeof run === 'string' && /^[1-9][0-9]{0,19}$/.test(run));
  check(['NODE_OPTIONS', 'NODE_DEBUG', 'NODE_DEBUG_NATIVE', 'NODE_TLS_REJECT_UNAUTHORIZED',
    'NODE_EXTRA_CA_CERTS', 'NODE_USE_ENV_PROXY'].every(name => !env[name]));
  matchFields(env, {
    GITHUB_REPOSITORY: repo, GITHUB_REPOSITORY_ID: '1273232896',
    GITHUB_REPOSITORY_OWNER_ID: '6118065', GITHUB_ACTOR_ID: '6118065',
    GITHUB_EVENT_NAME: 'workflow_dispatch', GITHUB_RUN_ATTEMPT: '1',
    GITHUB_REF: main, GITHUB_WORKFLOW_REF: caller, GITHUB_WORKFLOW_SHA: sha,
    EXPECTED_SHA: sha, ENABLED_SHA: sha, APPROVED_RUN: run, IDENTITY_MODE: 'identity',
  });
  return {
    iss: issuer, aud: audience, sub: `repo:${repo}:environment:${environment}`, environment,
    repository: repo, repository_id: '1273232896', repository_owner_id: '6118065',
    actor_id: '6118065', event_name: 'workflow_dispatch', ref: main, sha,
    run_id: run, run_attempt: '1', workflow: 'Rehearse isolated Dev recovery with synthetic data',
    workflow_ref: caller, workflow_sha: sha,
    job_workflow_ref: workflows + 'writer.yml@' + pin, job_workflow_sha: pin,
  };
}

function decode(part) {
  check(/^[A-Za-z0-9_-]+$/.test(part));
  const bytes = Buffer.from(part, 'base64url');
  check(bytes.toString('base64url') === part);
  return bytes;
}

async function verifyIdentity(env, fetchImpl, nowSeconds) {
  try {
    const expected = expectedClaims(env);
    const raw = env.ACTIONS_ID_TOKEN_REQUEST_URL;
    const credential = env.ACTIONS_ID_TOKEN_REQUEST_TOKEN;
    check(typeof credential === 'string' && /^\S+$/.test(credential));
    check(typeof raw === 'string' && !/[\s\\#]/.test(raw));
    const url = new URL(raw);
    check(url.protocol === 'https:' && !url.port && !url.username && !url.password &&
      /^(?:[a-z0-9-]+\.)+actions\.githubusercontent\.com$/.test(url.hostname));
    check(![...url.searchParams.keys()].some(name => name.toLowerCase() === 'audience'));
    url.searchParams.append('audience', audience);

    // One deadline includes both response bodies. Never forward the bearer to JWKS.
    const options = { redirect: 'error', signal: AbortSignal.timeout(15000) };
    const tokenResponse = await fetchImpl(url.href, {
      ...options, headers: { Authorization: 'Bearer ' + credential },
    });
    check(tokenResponse.ok && !tokenResponse.redirected);
    const { value } = await tokenResponse.json();
    check(typeof value === 'string' && value.length <= 32768);
    const parts = value.split('.');
    check(parts.length === 3);
    const [header, payload, signature] = parts;
    const jose = JSON.parse(decode(header));
    check(jose.alg === 'RS256' && typeof jose.kid === 'string' && jose.kid.length > 0 &&
      (jose.typ === undefined || jose.typ === 'JWT') &&
      ['jku', 'jwk', 'x5u', 'crit', 'b64'].every(name => !Object.hasOwn(jose, name)));

    const keyResponse = await fetchImpl(issuer + '/.well-known/jwks', options);
    check(keyResponse.ok && !keyResponse.redirected);
    const { keys } = await keyResponse.json();
    check(Array.isArray(keys));
    const matches = keys.filter(key => key.kid === jose.kid);
    check(matches.length === 1);
    const [jwk] = matches;
    check(jwk.kty === 'RSA' && (jwk.use === undefined || jwk.use === 'sig') &&
      (jwk.key_ops === undefined || (Array.isArray(jwk.key_ops) && jwk.key_ops.includes('verify'))) &&
      (jwk.alg === undefined || jwk.alg === 'RS256'));
    const key = createPublicKey({ key: jwk, format: 'jwk' });
    check(key.asymmetricKeyDetails.modulusLength >= 2048 &&
      verify('RSA-SHA256', Buffer.from(header + '.' + payload), key, decode(signature)));

    const claims = JSON.parse(decode(payload));
    matchFields(claims, expected);
    const { nbf, iat, exp } = claims;
    const now = nowSeconds === undefined ? Math.floor(Date.now() / 1000) : nowSeconds;
    check([nbf, iat, exp, now].every(Number.isSafeInteger) &&
      0 < nbf && nbf <= iat && iat <= now && now < exp && exp - iat <= 900);
  } catch {
    // Even HTTP and JSON parser errors may include credential-bearing data.
    throw new Error(failure);
  }
}

module.exports = { verifyIdentity };

if (require.main === module) {
  verifyIdentity(process.env, fetch).then(
    () => process.stdout.write('Recovery identity verified.\n'),
    () => {
      process.stderr.write(failure + '\n');
      process.exitCode = 1;
    },
  );
}
