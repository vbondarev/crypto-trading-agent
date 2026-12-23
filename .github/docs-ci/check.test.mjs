import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';
import { parse } from 'yaml';
import { changes, checkLinks } from './check.mjs';
import { execute, route } from '../ci/controller.mjs';

const edit = path => ':100644 100644 abc def M\0' + path + '\0';
const remove = path => ':100644 000000 abc 000 D\0' + path + '\0';
const add = path => ':000000 100644 000 def A\0' + path + '\0';

test('AC-1, AC-3: only a complete set of ordinary documents qualifies', () => {
  const docs = ['README.md','ROADMAP.md','AGENTS.md','docs/start.md','docs/development/landing.md',
    '.agents/skills/README.md','.agents/skills/next-stage/SKILL.md'];
  for (const path of docs) {
    assert(changes(edit(path)).only);
    assert(!changes(edit(path) + edit('src/Simulator.Core/ExitMatrix.cs')).only);
  }
  assert(changes(docs.map(edit).join('')).only);
  assert(changes(remove('docs/old.md') + add('docs/new.md')).only);
});

test('AC-4: both paths count, incomplete or ambiguous changes cannot pass', () => {
  for (const path of ['docs/v2/contracts/test.schema.json','.github/workflows/controller.yml',
    '.agents/skills/LICENSE','other/README.md','CHANGELOG.md','docs/x.md.cs','docs.md','Docs/file.md']) {
    assert(!changes(edit(path)).only);
  }
  assert(!changes(remove('code.cs') + add('docs/code.md')).only);
  assert(!changes(remove('README.md') + add('tool.cs')).only);
  assert(!changes(edit('AGENTS.md').replace('100644','120000')).only);
  assert(!changes(add('AGENTS.md').replace('100644','100755')).only);
  assert(!changes('').only);
  for (const raw of [edit('README.md').slice(0,-1),':100644 000000 abc 000 D\0','bad\0name\0']) {
    assert.throws(() => changes(raw));
  }
});

test('AC-2: links, images, references, escapes, anchors, code and incoming links', () => {
  const docs = new Map([
    ['AGENTS.md','[a](docs/a.md#one) ![b](docs/b.png) [c](https://example.org) [x](#here)'],
    ['docs/a.md','[ok](../AGENTS.md) [name](x%20y.md?query) [missing][m]\n\n[m]: gone.md\n\n' +
      '[dir](../docs/) ' + String.fromCharCode(96) + '[code](fake)' + String.fromCharCode(96)],
    ['docs/x y.md','[gone](old.md) [unrelated](other.md)']
  ]);
  const files = new Set([...docs.keys(),'docs']);
  const raw = edit('AGENTS.md') + edit('docs/a.md') + remove('docs/old.md');
  const check = () => checkLinks(files, path => docs.get(path), changes(raw)).map(e => JSON.parse(e));
  assert.deepEqual(check(),[['AGENTS.md','docs/b.png'],['docs/a.md','gone.md'],['docs/x y.md','old.md']]);
  files.add('docs/b.png');
  files.add('docs/gone.md');
  docs.set('docs/gone.md','Restored');
  docs.set('docs/x y.md','[fixed](a.md)');
  assert.deepEqual(check(),[]);
});

test('Only a successful trusted job for this pair can suppress dispatch', async () => {
  const input = {base:'B',head:'H'};
  const env = {GITHUB_EVENT_NAME:'pull_request_target', DOC_RESULT:'success',DOC_MODE:'docs',DOC_LINKS:'true',DOC_PAIR:'B:H'};
  assert.equal(route(env,input),'docs');
  assert.equal(route({...env,GITHUB_EVENT_NAME:'workflow_dispatch'},input),'full');
  for (const patch of [{DOC_LINKS:'false'},{DOC_PAIR:'B:X'},{DOC_RESULT:'failure'},{DOC_RESULT:'skipped'},{DOC_MODE:''}]) {
    assert.equal(route({...env,...patch},input),'failed');
  }
  const states = [];
  const io = {validate:async()=>false, publish:async (context,state)=>states.push([context,state]),
    blocked:async ids=>assert.deepEqual(ids,[1,2]),latest:async()=>{}, test:async()=>assert.fail('dispatch')};
  await execute(io,'docs');
  assert.deepEqual(states.slice(2),[['dotnet-tests','success'],['references/strict','success']]);
  states.length = 0;
  await assert.rejects(execute(io,'failed'));
  assert.deepEqual(states.slice(2),[['dotnet-tests','failure'],['references/strict','failure']]);
});

test('Landing still reports its job but gates all build steps and the release chain', () => {
  const jobs = file => parse(readFileSync(`.github/workflows/${file}.yml`, 'utf8')).jobs;
  const dependencies = job => [job.needs].flat().sort();
  const pr = jobs('landing');
  const release = jobs('landing-release');
  const image = pr['landing-image'];
  assert.ok(image['runs-on']);
  assert.equal(image.if, undefined);
  const integration = pr['research-integration'];
  assert.ok(integration.name);
  assert.deepEqual(dependencies(integration), ['landing-image']);
  assert.equal(integration.if, "needs.landing-image.outputs.mode == 'full'");

  const docs = image.steps.findIndex(step => step.id === 'docs');
  assert.ok(docs >= 0);
  assert.match(image.steps[docs].run, /node\s+\.github\/docs-ci\/check\.mjs/);
  const result = image.steps.at(-1);
  assert.equal(result.if, "always() && steps.docs.outputs.links != 'true'");
  assert.match(result.run, /\bexit\s+1\b/);
  const steps = image.steps.slice(docs + 1, -1);
  assert.ok(steps.length >= 5);
  for (const step of steps) {
    assert.equal(step.if, "steps.docs.outputs.mode == 'full'", step.name);
  }

  assert.deepEqual(dependencies(release.candidate), ['route']);
  assert.equal(release.candidate.if, "needs.route.outputs.mode == 'full'");
  assert.deepEqual(dependencies(release.publish), ['candidate']);
  assert.deepEqual(dependencies(release.anonymous), ['candidate', 'publish']);
});

test('AC-3: a broken link blocks merge only after mixed PR profiles run', async () => {
  const delta = changes(edit('AGENTS.md') + edit('src/Simulator.Core/ExitMatrix.cs'));
  const errors = checkLinks(new Set(['AGENTS.md']), () => '[broken](lost.md)', delta);
  assert.equal(errors.length,1);
  const mode = route({GITHUB_EVENT_NAME:'pull_request_target', DOC_RESULT:'success', DOC_PAIR:'B:H',
    DOC_MODE:delta.only ? 'docs' : 'full', DOC_LINKS:String(errors.length === 0)}, {base:'B',head:'H'});
  const events = [];
  await assert.rejects(execute({
    validate:async()=>true, blocked:async()=>{}, latest:async()=>{},
    publish:async (_,state)=>events.push(state),
    test:async strict=>{events.push(strict ? 'archive' : 'ordinary'); return true;}
  },mode));
  assert.deepEqual(events,['pending','pending','ordinary','archive','failure','failure']);
});
