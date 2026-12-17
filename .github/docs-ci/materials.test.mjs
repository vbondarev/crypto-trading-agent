import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import test from 'node:test';
import { changes, checkLinks, checkMaterials, verify } from './check.mjs';

const issue = '.github/ISSUE_TEMPLATE/development-task.md';
const pull = '.github/pull_request_template.md';
const copilot = '.github/copilot-instructions.md';
const guide = 'tools/parallel_research/README.md';
const dir = 'tools/parallel_research/examples/';
const manifest = dir + 'shared-context.json';
const examples = ['protocol.md','market.md','scenario.md'].map(name => dir + name);
const paths = [issue, pull, copilot, guide, manifest, ...examples];
const edit = path => ':100644 100644 abc def M\0' + path + '\0';
const remove = path => ':100644 000000 abc 000 D\0' + path + '\0';
const add = path => ':000000 100644 000 def A\0' + path + '\0';

test('#177 AC-1/5: former PR 176, future files, exclusions and modes', () => {
  const former = [issue,'AGENTS.md','docs/development/README.md','docs/development/project.md',
    ...['dev-discovery','dev-pr-review','next-stage'].map(skill => '.agents/skills/' + skill + '/SKILL.md')];
  assert(changes(former.map(edit).join('')).only);
  const allowed = ['README.md','ROADMAP.md','AGENTS.md','LICENSE'];
  for (const depth of ['', 'a/b/']) {
    for (const root of ['docs/', '.agents/skills/', '.github/', 'tools/parallel_research/']) {
      allowed.push(root + depth + 'new.md');
    }
    allowed.push('docs/' + depth + 'new.txt');
  }
  for (const file of allowed) assert(changes(add(file)).only, file);
  assert(changes(allowed.map(edit).join('')).only);
  for (const file of ['LICENSE.md','license','src/a.cs','.github/workflows/x.yml','docs/v.json',
    'tools/parallel_research/a.js','docs/x.html','docs/x.css','tools/parallel_research/x.txt',
    '.github/a.txt','README.txt','other/a.md','docs/a.MD','.github2/a.md','docs/x.ini',manifest]) {
    for (const raw of [edit(file), edit(file)+edit(issue), remove(file)+add(issue), remove(issue)+add(file)]) {
      assert(!changes(raw).only, file);
    }
  }
  for (const mode of ['100755','120000','160000']) {
    assert(!changes(add(issue).replace('100644',mode)).only);
    assert(!changes(remove(issue).replace('100644',mode)).only);
  }
});

test('#177 AC-2: plain text targets and inbound links on moves', () => {
  for (const target of ['LICENSE','docs/data.txt']) {
    const source = '.github/note.md';
    const files = new Set([source,target]);
    const read = path => {
      assert.equal(path,source);
      return '[a](../' + target + ') ![b](../' + target + ')';
    };
    assert.deepEqual(checkLinks(files,read,changes(edit(target)+edit(source))),[]);
    files.delete(target);
    const delta = changes(remove(target)+add('docs/new.txt'));
    assert(delta.only);
    assert.equal(checkLinks(files,read,delta).length,2);
    files.add('docs/new.txt');
    assert.deepEqual(checkLinks(files,()=>'[a](../docs/new.txt)',delta),[]);
  }
});

function fixture() {
  const data = new Map(paths.map(path => [path,readFileSync(path)]));
  const files = new Set([...paths,'docs/historical-research/methodology.md','AGENTS.md','docs/development/README.md',dir.slice(0,-1),
    ...['dev-discovery','dev-delivery','dev-pr-review','simulator-parity'].map(s => '.agents/skills/'+s+'/SKILL.md')]);
  return {data,files,check:()=>checkMaterials(files,path=>data.get(path))};
}

test('#177 AC-3: structural mistakes, missing instructions and guide links', () => {
  const {data,files,check} = fixture();
  assert.deepEqual(check(),[]);
  for (const [path,field] of [[issue,'## Проверки'],[pull,'## Проверки'],[issue,'about:'],
    [issue,'<ссылка на процесс>'],[pull,'Approved Implementation Plan:']]) {
    const original = data.get(path);
    data.set(path,Buffer.from(original.toString().replace(field,'<!-- '+field+' -->')));
    assert(check().some(error=>error.includes(path)),field);
    data.set(path,original);
    assert.deepEqual(check(),[]);
  }
  for (const [path,pattern,hidden] of [
    [issue,/^Условия завершения задачи .+$/m,'<!--\n$&\n-->'],
    [pull,/^Approved Implementation Plan:.+$/m,'<!--\n$&\n-->'],
    [issue,/^name:.+$/m,'name: ""'],
    [issue,/^about:.+$/m,"about: ' '"]
  ]) {
    const original = data.get(path);
    data.set(path,Buffer.from(original.toString().replace(pattern,hidden)));
    assert(check().some(error=>error.includes(path)),String(pattern));
    data.set(path,original);
    assert.deepEqual(check(),[]);
  }
  for (const [source,target] of [[copilot,'.agents/skills/dev-delivery/SKILL.md'],[guide,manifest]]) {
    files.delete(target);
    assert(check().some(error=>error.includes(source) && error.includes(target.split('/').at(-1))));
    files.add(target);
    assert.deepEqual(check(),[]);
  }
  for (const path of paths) {
    const original = data.get(path);
    data.delete(path);
    assert(check().some(error=>error.includes(path)));
    data.set(path,original);
  }
});

test('#177 AC-4: SHA-256 is exact, changing the manifest always requires full CI', () => {
  for (const path of examples) {
    const {data,check} = fixture();
    const original = data.get(path);
    const updated = Buffer.concat([original, Buffer.from('\r\n')]);
    data.set(path,updated);
    assert(changes(edit(path)).only);
    assert(check().some(error=>error.includes('SHA-256') && error.includes(path.slice(dir.length))));
    const hash = bytes => createHash('sha256').update(bytes).digest('hex');
    data.set(manifest, Buffer.from(data.get(manifest).toString().replace(hash(original),hash(updated))));
    assert(!changes(edit(path)+edit(manifest)).only);
    assert.deepEqual(check(),[]);
    data.set(path,original);
    assert(!changes(edit(manifest)).only);
    assert(check().some(error=>error.includes('SHA-256')));
    data.set(manifest,Buffer.from('{'));
    assert(check().some(error=>error.includes('invalid JSON')));
  }
});

test('#177 AC-1/6: read committed bytes and reject an outdated base', t => {
  const original = process.cwd();
  const root = mkdtempSync(join(tmpdir(),'docs-ci-'));
  t.after(() => {
    process.chdir(original);
    rmSync(root,{recursive:true,force:true});
  });
  const {files,data} = fixture();
  process.chdir(root);
  const git = (...args) => execFileSync('git',['-c','core.autocrlf=false','-c','user.name=CI',
    '-c','user.email=ci@example.org','-c','commit.gpgsign=false',...args],{encoding:'utf8'}).trim();
  git('init','-q');
  for (const path of files) {
    if (path === dir.slice(0,-1)) continue;
    mkdirSync(dirname(path),{recursive:true});
    writeFileSync(path,data.get(path) ?? '');
  }
  const commit = () => {
    git('add','.');
    git('commit','-qm','snapshot');
    return git('rev-parse','HEAD');
  };
  const base = commit();
  writeFileSync('LICENSE','[text](not-a-link)');
  const head = commit();
  writeFileSync('docs/more.txt','more');
  const later = commit();
  writeFileSync(manifest,'invalid working copy');
  assert.deepEqual(verify(base,head),{mode:'docs',linksOK:true});
  assert.deepEqual(verify(later,head),{mode:'full',linksOK:true});
  assert.deepEqual(verify(head,head),{mode:'full',linksOK:true});
});
