import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { parseArgs } from 'node:util';

const repo = 'moojjoo/recruiterreply';
const versionPattern = /^v(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$/;
const digest = /^sha256:[a-f0-9]{64}$/;
const git = (...args) => execFileSync('git', args, { encoding: 'utf8', maxBuffer: 16_000_000 });
const api = (path, ...args) => JSON.parse(execFileSync('gh', ['api', `repos/${repo}/${path}`, ...args],
  { encoding: 'utf8', maxBuffer: 16_000_000 }));

export function propose(previous, messages, override) {
  if (!previous) {
    assert(!override, 'The first reviewed baseline must be v1.0.0');
    return 'v1.0.0';
  }
  assert(versionPattern.test(previous));
  let [major, minor, patch] = previous.slice(1).split('.').map(BigInt);
  const levels = ['none', 'patch', 'minor', 'major'];
  let level = 0;
  const unknown = [];
  for (const message of messages) {
    const match = /^(\w+)(?:\([^)\n]+\))?(!)?: .+/.exec(message);
    if (match?.[2] || /^BREAKING[ -]CHANGE: /m.test(message)) level = 3;
    else if (match?.[1] === 'feat') level = Math.max(level, 2);
    else if (['fix', 'perf'].includes(match?.[1])) level = Math.max(level, 1);
    else if (!['chore', 'ci', 'build', 'docs', 'test', 'style', 'refactor'].includes(match?.[1]))
      unknown.push(message.split('\n')[0]);
  }
  if (override) {
    assert(levels.indexOf(override) >= level, 'Invalid override or downgrade');
    level = levels.indexOf(override);
  } else assert(!unknown.length, `Review unclassified commits before overriding: ${unknown.join(', ')}`);
  return [null, `v${major}.${minor}.${patch + 1n}`, `v${major}.${minor + 1n}.0`, `v${major + 1n}.0.0`][level];
}

export function verify(build, prod, buildRun, prodRun, sha) {
  assert(/^[a-f0-9]{40}$/.test(sha));
  for (const [run, workflow] of [[buildRun, 'build'], [prodRun, 'promote-prod']]) {
    assert.equal(run.path, `.github/workflows/${workflow}.yml`);
    assert.equal(run.head_branch, 'main');
    assert.equal(run.conclusion, 'success');
    assert(Number.isSafeInteger(run.id) && run.id > 0);
  }
  assert.equal(buildRun.head_sha, sha);
  assert.equal(build.repository, repo);
  assert.equal(build.status, 'built');
  assert.equal(build.schema_version, 1);
  assert.equal(build.source_sha, sha);
  assert.equal(build.build_run_id, buildRun.id);
  assert.equal(prod.environment, 'prod');
  assert.equal(prod.schema_version, 1);
  assert.equal(prod.status, 'success'); // Written only after the promotion smoke checks.
  assert.equal(prod.sha, sha);
  assert.equal(prod.run_id, prodRun.id);
  assert.equal(prod.run_attempt, prodRun.run_attempt);
  assert.equal(prod.run_url, `https://github.com/${repo}/actions/runs/${prodRun.id}`);
  for (const field of ['frontend_digest', 'backend_digest']) {
    assert.match(build[field], digest);
    assert.equal(build[field], prod[field]);
  }
}

export function prepare(candidate, current, version, date) {
  const section = /^## Unreleased\n([\s\S]*?)(?=^## |(?![\s\S]))/m;
  const entries = section.exec(candidate)?.[1].trim();
  const latest = section.exec(current)?.[1].trim();
  assert(entries && latest && latest.endsWith(entries), 'Review missing, edited or reordered changelog entries');
  const remaining = latest.slice(0, -entries.length).trim();
  const header = `## ${version} - ${date}`;
  assert(!current.includes(`## ${version} `), 'Version already recorded');
  const changelog = current.replace(section, () =>
    `## Unreleased\n\n${remaining ? remaining + '\n\n' : ''}${header}\n\n${entries}\n\n`)
    .replace('No public version has been published yet.\n\n', '').trimEnd() + '\n';
  return { entries, changelog };
}

function manifest(id, name) {
  const dir = mkdtempSync(join(tmpdir(), 'rr-release-'));
  try {
    execFileSync('gh', ['run', 'download', id, '-R', repo, '-n', name, '-D', dir]);
    return JSON.parse(readFileSync(join(dir, 'release-manifest.json'), 'utf8'));
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
}

export function draftAllowed(releases, version, sha, approval) {
  const existing = releases.find(r => r.tag_name === version || r.target_commitish === sha);
  if (existing) {
    assert(existing.tag_name === version && existing.target_commitish === sha, 'Conflicting release');
    return false;
  }
  if (!approval) return false;
  assert.equal(approval, `${version}@${sha}`, 'Review the exact version and commit');
  return true;
}

function main() {
  const { values, positionals } = parseArgs({ allowPositionals: true, options: {
    override: { type: 'string' }, draft: { type: 'string' }, output: { type: 'string' },
  } });
  const [sha, buildId, prodId] = positionals;
  assert(positionals.length === 3 && /^[a-f0-9]{40}$/.test(sha) && /^\d+$/.test(buildId) && /^\d+$/.test(prodId));
  const build = manifest(buildId, `release-manifest-${sha}`);
  const prod = manifest(prodId, `release-manifest-prod-${sha}`);
  verify(build, prod, api(`actions/runs/${buildId}`), api(`actions/runs/${prodId}`), sha);
  const releases = api('releases?per_page=100', '--paginate', '--slurp').flat();
  const previous = releases.filter(r => !r.draft && !r.prerelease && versionPattern.test(r.tag_name))
    .sort((a, b) => b.published_at.localeCompare(a.published_at))[0];
  if (previous?.target_commitish === sha) return console.log('Already published', previous.tag_name);
  let messages = [];
  if (previous) {
    const base = git('rev-parse', `refs/tags/${previous.tag_name}^{commit}`).trim();
    assert.equal(base, previous.target_commitish, 'Published tag moved');
    git('merge-base', '--is-ancestor', base, sha);
    messages = git('log', '--first-parent', '--format=%B', '-z', `${base}..${sha}`).split('\0').filter(Boolean);
  }
  const version = propose(previous?.tag_name, messages, values.override);
  if (!version) return console.log('No public changes');
  const { entries, changelog } = prepare(git('show', `${sha}:CHANGELOG.md`),
    readFileSync('CHANGELOG.md', 'utf8'), version, new Date(prod.deployed_at).toISOString().slice(0, 10));
  const marker = `<!-- rr-build ${sha} ${buildId} ${build.frontend_digest} -->`;
  const body = `${marker}\n\n${entries}\n\n[Verified Production deployment](${prod.run_url})`;
  console.log(version, body);
  if (values.output) writeFileSync(values.output, changelog, { flag: 'wx' });
  if (!draftAllowed(releases, version, sha, values.draft)) return;
  assert(!git('ls-remote', '--tags', `https://github.com/${repo}.git`, `refs/tags/${version}`).trim(),
    'Tag already exists');
  const created = api('releases', '-f', `tag_name=${version}`, '-f', `target_commitish=${sha}`,
    '-f', `name=${version}`, '-f', `body=${body}`, '-F', 'draft=true');
  console.log('Review draft', created.html_url);
}

if (import.meta.main) main();
