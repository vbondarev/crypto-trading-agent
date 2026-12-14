import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { appendFileSync } from 'node:fs';
import { posix } from 'node:path';
import { pathToFileURL } from 'node:url';
import MarkdownIt from 'markdown-it';

const markdown = new MarkdownIt();
const decoder = new TextDecoder('utf-8', {fatal:true, ignoreBOM:true});
const git = (...args) => decoder.decode(execFileSync('git', args, {maxBuffer:64 * 1024 * 1024}));
const ordinary = mode => mode === '100644';
const document = path => ['README.md','ROADMAP.md','AGENTS.md'].includes(path) ||
  ((path.startsWith('docs/') || path.startsWith('.agents/skills/')) && path.endsWith('.md'));

function records(input) {
  const fields = input.split('\0');
  assert.equal(fields.pop(), '', 'Incomplete Git data');
  return fields;
}

export function changes(raw) {
  const fields = records(raw);
  const changed = new Set();
  const removed = new Set();
  let only = fields.length > 0;
  for (let i = 0; i < fields.length; i += 2) {
    const [,before,after] = /^:(\d{6}) (\d{6}) [\da-f]+ [\da-f]+ [AMDT]$/.exec(fields[i]) ?? [];
    const path = fields[i+1];
    assert(before && path, 'Incomplete change');
    only &&= document(path) && [before,after].every(mode => mode === '000000' || ordinary(mode));
    if (after === '000000') removed.add(path);
    else if (document(path)) changed.add(path);
  }
  return {only,changed,removed};
}

function* links(tokens) {
  for (const token of tokens) {
    if (token.type === 'link_open') yield token.attrGet('href');
    if (token.type === 'image') yield token.attrGet('src');
    if (token.children) yield* links(token.children);
  }
}

export function checkLinks(files, read, {changed,removed}, documents = files) {
  const errors = [];
  const deleted = new Set(removed);
  for (const path of removed) {
    for (let dir = posix.dirname(path); dir !== '.'; dir = posix.dirname(dir)) deleted.add(dir);
  }
  for (const path of documents) {
    if (!changed.has(path) && !(removed.size && path.endsWith('.md'))) continue;
    for (const url of links(markdown.parse(read(path), {}))) {
      const relative = url.split(/[?#]/, 1)[0];
      if (!relative || /^(?:[a-z][\w+.-]*:|\/)/i.test(relative)) continue;
      let target;
      try {
        target = posix.join(posix.dirname(path), decodeURIComponent(relative)).replace(/\/$/, '');
      } catch { /* Invalid escaping in a changed document is a broken link. */ }
      if ((changed.has(path) || deleted.has(target)) && target !== '.' && !files.has(target)) {
        errors.push(JSON.stringify([path,url]));
      }
    }
  }
  return errors;
}

export function verify(base, head) {
  for (const revision of [base,head]) assert.match(revision, /^[a-f0-9]{40}$/);
  const ancestor = git('merge-base', base, head).trim();
  // Compare both sides of moves as deletion + addition, even for identical blobs.
  const delta = changes(git('diff','--raw','--no-renames','-z',ancestor,head,'--'));
  const files = new Set(['.']);
  const blobs = new Map();
  for (const row of records(git('ls-tree','-rtz',head))) {
    const [,mode,oid,path] = /^(\d+) \w+ ([a-f0-9]+)\t(.+)$/s.exec(row);
    if (mode === '040000') files.add(path);
    if (mode === '100644' || mode === '100755') {
      files.add(path);
      blobs.set(path,oid);
    }
  }
  for (const path of delta.changed) assert(blobs.has(path), 'Expected regular document');
  const errors = checkLinks(files, path => git('cat-file','blob',blobs.get(path)), delta, blobs.keys());
  for (const error of errors) console.error('Missing local target ' + error);
  const linksOK = errors.length === 0;
  const mode = delta.only && ancestor === base ? 'docs' : 'full';
  console.log('BASE %s HEAD %s changed documents %d removed paths %d',base,head,delta.changed.size,delta.removed.size);
  console.log(mode === 'docs' ? 'Documentation only. Skip builds and private references.' :
    'Full pipeline required. Documentation checked.');
  return {mode,linksOK};
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const {BASE_SHA,HEAD_SHA,GITHUB_OUTPUT} = process.env;
  const {mode,linksOK} = verify(BASE_SHA,HEAD_SHA);
  if (GITHUB_OUTPUT) appendFileSync(GITHUB_OUTPUT, 'links=' + linksOK + '\nmode=' + mode + '\npair=' + BASE_SHA + ':' + HEAD_SHA + '\n');
  // Mixed PRs must finish their normal build before reporting broken links.
  if (!GITHUB_OUTPUT || !['pull_request','pull_request_target'].includes(process.env.GITHUB_EVENT_NAME)) {
    assert(linksOK, 'Broken documentation links');
  }
}
