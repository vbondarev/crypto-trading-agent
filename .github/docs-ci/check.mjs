import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { appendFileSync } from 'node:fs';
import { posix } from 'node:path';
import { pathToFileURL } from 'node:url';
import { createHash } from 'node:crypto';
import MarkdownIt from 'markdown-it';

const markdown = new MarkdownIt();
const templateMarkdown = new MarkdownIt({html:true});
const decoder = new TextDecoder('utf-8', {fatal:true, ignoreBOM:true});
const bytes = (...args) => execFileSync('git', args, {maxBuffer:64 * 1024 * 1024});
const git = (...args) => decoder.decode(bytes(...args));
const ordinary = mode => mode === '100644';
const document = path => ['README.md','ROADMAP.md','AGENTS.md'].includes(path) ||
  path === 'LICENSE' || (path.startsWith('docs/') && path.endsWith('.txt')) ||
  (path.endsWith('.md') && ['docs/', '.agents/skills/', '.github/', 'tools/parallel_research/']
    .some(prefix => path.startsWith(prefix)));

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
    if (!['100644','100755'].includes(after)) removed.add(path);
    else if (document(path) && path.endsWith('.md')) changed.add(path);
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
      } catch { /* Некорректное экранирование в изменённом документе означает повреждённую ссылку. */ }
      if ((changed.has(path) || deleted.has(target)) && target !== '.' && !files.has(target)) {
        errors.push(JSON.stringify([path,url]));
      }
    }
  }
  return errors;
}

const issue = '.github/ISSUE_TEMPLATE/development-task.md';
const pull = '.github/pull_request_template.md';
const instructions = ['.github/copilot-instructions.md', 'tools/parallel_research/README.md'];
const examples = 'tools/parallel_research/examples/';
const manifest = examples + 'shared-context.json';
const groups = {
  '1_protocol': 'protocol.md',
  '2_market': 'market.md',
  '3_technical_and_scenario': 'scenario.md'
};

export function checkMaterials(files, read) {
  const errors = [];
  const content = path => {
    const data = read(path);
    if (data === undefined) errors.push(path + ': missing required file');
    return data;
  };
  function template(path, required) {
    const source = decoder.decode(content(path) ?? Buffer.alloc(0));
    const tokens = templateMarkdown.parse(source, {});
    const headings = tokens.flatMap((token, i) =>
      token.type === 'heading_open' && token.level === 0 && token.tag === 'h2' ? [tokens[i+1].content] : []);
    let index = -1;
    for (const name of required) {
      index = headings.indexOf(name, index + 1);
      if (index < 0) {
        errors.push(path + ': missing or misplaced section ' + name);
        break;
      }
    }
    // Пропускаем комментарии и блоки кода, даже если поле внутри них занимает отдельную строку.
    const lines = tokens.filter(token => token.type === 'inline')
      .flatMap(token => token.children.filter(child => child.type === 'text').map(child => child.content));
    return {source:source.replaceAll('\r\n','\n'), lines};
  }

  const {source, lines} = template(issue, ['Цель','Контекст','Требования и границы','Критерии приёмки','Проверки','Документация']);
  const metadata = /^---\n([\s\S]*?)\n---\n/.exec(source)?.[1] ?? '';
  for (const key of ['name', 'about', 'title', 'labels', 'assignees']) {
    const value = new RegExp('^' + key + ':[ \\t]+(.+)$', 'm').exec(metadata)?.[1].trim();
    if (!value || (['name','about'].includes(key) && /^(?:#.*|"\s*"|'\s*')$/.test(value))) {
      errors.push(issue + ': missing metadata ' + key);
    }
  }
  if (!lines.includes('Условия завершения задачи — <ссылка на процесс>.')) {
    errors.push(issue + ': missing completion link placeholder');
  }
  const pr = template(pull, ['Основание реализации','Реализация','Проверки','Self-review','Ожидаемый результат слияния']);

  for (const field of ['Refs #N','Approved Implementation Plan:', 'Approved Plan Amendments:']) {
    if (!pr.lines.some(line => line.startsWith(field))) errors.push(pull + ': missing ' + field);
  }

  for (const path of instructions) {
    const data = content(path);
    if (data) errors.push(...checkLinks(files, () => decoder.decode(data),
      {changed:new Set([path]), removed:new Set()}, [path]));
  }

  let artifacts;
  try {
    artifacts = JSON.parse(decoder.decode(content(manifest)))?.artifacts_from_manifest_directory;
  } catch {
    errors.push(manifest + ': invalid JSON');
  }
  for (const [group, name] of Object.entries(groups)) {
    const data = content(examples + name);
    const items = artifacts?.[group];
    if (!Array.isArray(items) || items.length !== 1 || items[0]?.path !== name) {
      errors.push(manifest + ': expected ' + group + ' / ' + name);
    } else if (data && createHash('sha256').update(data).digest('hex') !== items[0].sha256) {
      errors.push(manifest + ': SHA-256 mismatch for ' + name);
    }
  }
  return errors;
}

export function verify(base, head) {
  for (const revision of [base,head]) assert.match(revision, /^[a-f0-9]{40}$/);
  const ancestor = git('merge-base', base, head).trim();
  // Обе стороны переноса сравниваем как удаление и добавление даже при совпадении содержимого.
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
  const read = path => blobs.has(path) ? bytes('cat-file','blob',blobs.get(path)) : undefined;
  const errors = checkLinks(files, path => decoder.decode(read(path)), delta, blobs.keys());
  const materials = checkMaterials(files, read);
  for (const error of errors) console.error('Missing local target ' + error);
  for (const error of materials) console.error('Invalid documentation ' + error);
  const linksOK = !errors.length && !materials.length;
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
  // В смешанных PR обычная сборка должна завершиться до сообщения о повреждённых ссылках.
  if (!GITHUB_OUTPUT || !['pull_request','pull_request_target'].includes(process.env.GITHUB_EVENT_NAME)) {
    assert(linksOK, 'Invalid documentation');
  }
}
