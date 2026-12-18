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
      nodes { commitOid latestStatus { state logUrl } }
      pageInfo { hasNextPage endCursor }
    }
  }
  rateLimit { remaining resetAt }
}`;

// Build, smoke and maintenance jobs also publish successful Dev deployments.
// Inspect only the recent successes needed for the EC2 rollback floor.
async function isDevPromotion(github, owner, repo, deployment) {
  const url = new URL(deployment.latestStatus.logUrl);
  const match = url.pathname.match(/^\/([^/]+)\/([^/]+)\/actions\/runs\/(\d+)\/job\/(\d+)$/);
  if (url.origin !== 'https://github.com' || !match || match[1] !== owner || match[2] !== repo) {
    throw new Error('Untraceable Dev deployment job');
  }
  const {data: job} = await github.request('GET /repos/{owner}/{repo}/actions/jobs/{job_id}', {
    owner, repo, job_id: match[4]
  });
  if (String(job.id) !== match[4] || String(job.run_id) !== match[3] ||
      job.head_sha !== deployment.commitOid || job.conclusion !== 'success') {
    throw new Error('Mismatched Dev deployment job');
  }
  return job.name === 'deploy-dev / promote';
}

async function resolveImageRetentionPolicy({github, context, core, currentEnvironment, currentSha, ec2Preview = false}) {
  const {owner, repo} = context.repo;
  const policy = {};
  let budget;

  if ((currentEnvironment || currentSha) &&
      (!Object.hasOwn(LIMITS, currentEnvironment) || !FULL_SHA.test(currentSha || ''))) {
    throw new Error('Current deployment must identify dev, test, or prod with a full lowercase commit SHA');
  }

  for (const [environment, historyLimit] of Object.entries(LIMITS)) {
    const verifyDev = ec2Preview && environment === 'dev';
    const limit = verifyDev ? 3 : historyLimit;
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
        if (verifyDev && !await isDevPromotion(github, owner, repo, deployment)) continue;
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
