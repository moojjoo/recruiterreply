'use strict';

const ISSUE_MARKER = /(?:^|\n)(?:Refs|Dev-Completes):?\s+#(\d+)\b/gim;

// Exclude Markdown examples, quoted lines, and comments from the routing decision.
function issueRoutingText(body) {
  let fence = null;
  return String(body || '').replace(/<!--[\s\S]*?(?:-->|$)/g, '').split(/\r?\n/).map(line => {
    const marker = /^ {0,3}([`~])\1{2,}/.exec(line);
    if (marker) {
      if (!fence) fence = marker[0].trim();
      else if (marker[1] === fence[0] && marker[0].trim().length >= fence.length &&
          !line.slice(marker[0].length).trim()) fence = null;
      return '';
    }
    if (fence || /^(?: {0,3}>| {4}|\t)/.test(line)) return '';
    return line.replace(/`+[^`]*`+/g, '');
  }).join('\n');
}

function issueNumberFromPullRequest(pr) {
  const branch = pr.head?.ref || '';
  const branchMatch = branch.match(/^(?:feature|fix|bugfix|execute)\/(\d+)(?:-|$)/i);
  const body = issueRoutingText(pr.body);
  const ids = new Set(branchMatch ? [branchMatch[1]] : []);
  for (const match of body.matchAll(/(?:^|\s)\/execute[ \t]+(\d+)\b/gi)) ids.add(match[1]);
  for (const line of body.split('\n')) {
    const closing = /^ {0,3}(?:[-*][ \t]+)?(?:closes?|fix(?:es)?|resolves?)[ \t]*:?[ \t]+(.+)$/i.exec(line);
    if (!closing || !closing[1].includes('#')) continue;
    for (const target of closing[1].replace(/[.]$/, '').split(',')) {
      const match = /^(?:(?:closes?|fix(?:es)?|resolves?)[ \t]+)?#(\d+)$/i.exec(target.trim());
      if (!match) return null;
      ids.add(match[1]);
    }
  }
  // GitHub also honors past-tense and mid-sentence closing keywords. Count each
  // same-repository one, and fail closed on any other closing target.
  for (const match of body.matchAll(/\b(?:close[sd]?|fix(?:e[sd])?|resolve[sd]?)\b[ \t]*:?[ \t]+([^\s,;)]+)/gi)) {
    const target = match[1].replace(/[.:!?]+$/, '');
    if (/^#\d+$/.test(target)) ids.add(target.slice(1));
    else if (/#\d|\/(?:issues|pull)\/\d/i.test(target)) return null;
  }
  if (ids.size !== 1) return null;
  const id = Number([...ids][0]);
  return Number.isSafeInteger(id) && id > 0 ? id : null;
}

function linkedIssueNumbers(body = '') {
  return [...new Set([...String(body).matchAll(ISSUE_MARKER)].map(match => Number(match[1])))];
}

function acceptanceChecklistComplete(body = '') {
  const criteria = checklistSection(body, 'Acceptance criteria');
  return /^\s*[-*]\s*\[[xX]\]/m.test(criteria) && !/^\s*[-*]\s*\[ \]/m.test(criteria);
}

function checklistSection(body, heading) {
  const section = String(body).match(new RegExp(`^## ${heading}[^\\n]*\\n([\\s\\S]*)`, 'im'));
  return section?.[1].split(/^## /m, 1)[0] || '';
}

function postMergeValidationComplete(body = '') {
  const text = String(body);
  if (!/^## Post-merge validation[^\n]*\n/im.test(text)) return true;
  const section = checklistSection(text, 'Post-merge validation');
  const items = section.split(/\r?\n/).filter(line => /^\s*[-*]\s*\[[ xX]\]/.test(line));
  if (!items.length) return false;
  return /^\s*[-*]\s*\[[xX]\]/m.test(section) && !/^\s*[-*]\s*\[ \]/m.test(section);
}

function ensureIssueLink(body, issueNumber) {
  const text = String(body || '').trimEnd();
  const linked = linkedIssueNumbers(text);
  if (linked.includes(issueNumber)) return text;

  const relation = acceptanceChecklistComplete(text) && postMergeValidationComplete(text)
    ? `Dev-Completes: #${issueNumber}`
    : `Refs #${issueNumber}`;
  return `${text}\n\n## Issue linking\n${relation}\n`;
}

module.exports = {issueNumberFromPullRequest, linkedIssueNumbers, acceptanceChecklistComplete, postMergeValidationComplete, ensureIssueLink};
