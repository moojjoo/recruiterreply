'use strict';

const dependencyFile = /^(?:frontend\/(?:package(?:-lock)?\.json|npm-shrinkwrap\.json)|backend\/[A-Za-z0-9_./-]+\.(?:csproj|props|targets|lock\.json))$/;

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
  const bot = pr.user?.login === 'dependabot[bot]' && pr.user?.type === 'Bot' && /^dependabot\/(?:npm_and_yarn|nuget)\//.test(pr.head?.ref || '');
  if (bot && files.every(f => edited(f) && dependencyFile.test(f.filename))) {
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
