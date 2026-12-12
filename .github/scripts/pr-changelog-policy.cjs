'use strict';

const dependencyFile = /^(?:frontend\/(?:package(?:-lock)?\.json|npm-shrinkwrap\.json)|backend\/[A-Za-z0-9_./-]+\.(?:csproj|props|targets|lock\.json)|backend\/\.config\/dotnet-tools\.json)$/;
const workflowFile = /^\.github\/workflows\/[A-Za-z0-9_.-]+\.ya?ml$/;
const actionReference = /^[+-]\s*(?:-\s+)?uses:\s+[A-Za-z0-9_.-]+\/[A-Za-z0-9_./-]+@[A-Za-z0-9_./-]+(?:\s+#.*)?$/;

// GitHub omits patch for oversized diffs, so a missing patch is not exempt.
function onlyActionReferences(file) {
  const changed = String(file.patch || '').split(/\r?\n/).filter(line => /^[+-]/.test(line));
  return workflowFile.test(file.filename) && changed.length > 0 && changed.every(line => actionReference.test(line));
}

function usableDescription(body) {
  let fence = '';
  return String(body || '').replace(/<!--[\s\S]*?(?:-->|$)/g, '').split(/\r?\n/).filter(line => {
    const marker = /^ {0,3}([`~])\1{2,}/.exec(line);
    if (marker) {
      const run = marker[0].trim();
      if (!fence) fence = run;
      else if (run[0] === fence[0] && run.length >= fence.length && !line.slice(marker[0].length).trim()) fence = '';
      return false;
    }
    return !fence;
  });
}

function evaluate(pr, files) {
  if (!Array.isArray(files) || !files.length) return {ok:false, message:'Unable to verify the PR file list.'};
  const edited = file => ['added','modified'].includes(file.status);
  if (files.some(f => f.filename === 'CHANGELOG.md' && edited(f))) return {ok:true, message:'Changelog updated.'};
  if (files.some(f => f.filename === 'CHANGELOG.md' || f.previous_filename === 'CHANGELOG.md')) {
    return {ok:false, message:'Do not remove or rename the root changelog.'};
  }
  const bot = pr.user?.login === 'dependabot[bot]' && pr.user?.type === 'Bot';
  const ecosystem = bot && /^dependabot\/(npm_and_yarn|nuget|github_actions)\//.exec(pr.head?.ref || '')?.[1];
  const dependencyOnly = ecosystem === 'github_actions' ? onlyActionReferences : f => dependencyFile.test(f.filename);
  if (ecosystem && files.every(f => edited(f) && dependencyOnly(f))) {
    return {ok:true, message:'Recognized dependency-only Dependabot PR.'};
  }
  const reasons = usableDescription(pr.body)
    .map(line => /^ {0,3}Changelog:\s*N\/A\s+(?:—|–|-)\s+(.+?)\s*$/i.exec(line)?.[1])
    .filter(Boolean);
  if (reasons.length === 1 && reasons[0].length >= 15 && !/^(?:reason|todo|tbd|n\/a|not applicable|<.*>)[.!]?$/i.test(reasons[0])) {
    return {ok:true, message:'Changelog exemption documented; verify the reason in review.'};
  }
  return {ok:false, message:'Update CHANGELOG.md or add one specific Changelog: N/A — reason line to the PR description.'};
}

module.exports = {evaluate};
