'use strict';

// Adapt the same promotion history resolver used by the Actions preview to gh.
const {execFileSync} = require('node:child_process');
const resolvePolicy = require('../.github/scripts/resolve-image-retention-policy.cjs');

function api(path, args = []) {
  return JSON.parse(execFileSync('gh', ['api', path, ...args], {timeout: 30000, encoding: 'utf8'}));
}

const github = {
  async graphql(query, variables) {
    const args = ['-f', 'query=' + query];
    for (const [name, value] of Object.entries(variables)) {
      if (value !== null) args.push('-f', name + '=' + value);
    }
    const response = api('graphql', args);
    if (response.errors?.length) throw new Error('Incomplete deployment history');
    return response.data;
  },
  async request(route, {owner, repo, job_id}) {
    return {data: api(`repos/${owner}/${repo}/actions/jobs/${job_id}`)};
  },
};

resolvePolicy({
  github,
  context: {repo: {owner: 'moojjoo', repo: 'recruiterreply'}},
  core: {info: message => console.error(message)},
  ec2Preview: true,
}).then(policy => process.stdout.write(JSON.stringify(policy)));
