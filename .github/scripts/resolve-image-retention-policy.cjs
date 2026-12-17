'use strict';

const LIMITS = Object.freeze({dev: 10, test: 5, prod: 4});
const FULL_SHA = /^[a-f0-9]{40}$/;

// Fetch statuses in the same request. Inactive histories often never fill the
// retention target, so a per-deployment lookup can exhaust the REST budget.
const HISTORY = `query RetentionHistory($owner: String!, $repo: String!, $environment: String!, $after: String) {
  repository(owner: $owner, name: $repo) {
    deployments(environments: [$environment], first: 100, after: $after,
                orderBy: {field: CREATED_AT, direction: DESC}) {
      totalCount
      nodes { commitOid latestStatus { state } }
      pageInfo { hasNextPage endCursor }
    }
  }
  rateLimit { remaining resetAt }
}`;

async function resolveImageRetentionPolicy({github, context, core, currentEnvironment, currentSha}) {
  const {owner, repo} = context.repo;
  const policy = {};
  let budget;

  if ((currentEnvironment || currentSha) &&
      (!Object.hasOwn(LIMITS, currentEnvironment) || !FULL_SHA.test(currentSha || ''))) {
    throw new Error('Current deployment must identify dev, test, or prod with a full lowercase commit SHA');
  }

  for (const [environment, limit] of Object.entries(LIMITS)) {
    const shas = [];
    if (environment === currentEnvironment) shas.push(currentSha);

    const cursors = new Set();
    let after = null;
    let expected;
    let scanned = 0;
    do {
      if (budget?.remaining === 0) {
        throw new Error(`GitHub GraphQL budget exhausted. Retry after ${budget.resetAt}`);
      }
      const result = await github.graphql(HISTORY, {owner, repo, environment, after});
      const history = result.repository?.deployments;
      if (result.errors?.length || !Array.isArray(history?.nodes) ||
          !Number.isSafeInteger(history.totalCount) || typeof history.pageInfo?.hasNextPage !== 'boolean') {
        throw new Error(`Incomplete ${environment} deployment history`);
      }
      budget = result.rateLimit;
      expected ??= history.totalCount;
      scanned += history.nodes.length;
      const {hasNextPage, endCursor} = history.pageInfo;
      if (history.totalCount !== expected || scanned > expected || hasNextPage !== (scanned < expected) ||
          (hasNextPage && (!history.nodes.length || !endCursor || cursors.has(endCursor)))) {
        throw new Error(`Inconsistent ${environment} deployment pagination`);
      }
      for (const deployment of history.nodes) {
        if (!deployment || typeof deployment.commitOid !== 'string' || deployment.latestStatus === undefined ||
            (deployment.latestStatus !== null && !deployment.latestStatus.state)) {
          throw new Error(`Incomplete ${environment} deployment status`);
        }
        // A new deployment can have no status yet. Only the latest success counts.
        const {commitOid, latestStatus} = deployment;
        if (latestStatus?.state !== 'SUCCESS' || !FULL_SHA.test(commitOid) || shas.includes(commitOid)) continue;
        shas.push(commitOid);
        if (shas.length === limit) break;
      }
      if (!hasNextPage || shas.length === limit) break;
      cursors.add(endCursor);
      after = endCursor;
    } while (true);

    if (shas.length === 0) {
      throw new Error(`No successful ${environment} deployment with a full SHA was found`);
    }
    policy[environment] = shas;
    core.info(`Retention history ${environment}: ${shas.length}/${limit}, ${cursors.size + 1} pages, ` +
      `GraphQL points remaining: ${budget?.remaining ?? 'unknown'}`);
  }

  return policy;
}

resolveImageRetentionPolicy.LIMITS = LIMITS;
module.exports = resolveImageRetentionPolicy;
