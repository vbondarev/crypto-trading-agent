import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtempSync, writeFileSync, rmSync } from 'node:fs';
import { join } from 'node:path';
import { tmpdir } from 'node:os';
import { main } from './worker.mjs';
import { contexts, dispatcher, issuer, owner, project, runUrl, store, title } from './policy.mjs';

function fixture(t, mode) {
  const root = mkdtempSync(join(tmpdir(), 'ci-worker-'));
  const previous = process.env;
  t.after(() => {
    process.env = previous;
    rmSync(root, {recursive:true, force:true});
  });
  const head = 'a'.repeat(40), base = 'b'.repeat(40), revision = 'c'.repeat(40);
  const inputs = {pr:'7', source:'1415953266', control:'42', head, base, mode, revision};
  const event = join(root, 'event.json');
  writeFileSync(event, JSON.stringify({inputs}));
  const updated = '2026-01-01T00:00:00.000Z';
  process.env = {GITHUB_EVENT_PATH:event, GITHUB_REPOSITORY:store, GITHUB_EVENT_NAME:'workflow_dispatch',
    GITHUB_REF:'refs/heads/main', GITHUB_RUN_ATTEMPT:'1', GITHUB_RUN_ID:'123', GITHUB_SHA:revision,
    GITHUB_ACTOR_ID:String(dispatcher), RUNNER_TEMP:root, OWNER_RULESET:owner+':9@'+updated,
    ARCHIVE_APPROVAL:'v1.0@'+revision, PUBLIC_READ_TOKEN:'job', GH_TOKEN:'unused', GITHUB_TOKEN:'unused'};
  const repo = {id:1415953266, full_name:project};
  const replies = new Map([
    ['actions/runs/42', {id:42, created_at:"2026-01-03T00:00:00Z", repository:repo, event:'pull_request_target', status:'in_progress',
      head_sha:head, head_repository:repo, pull_requests:[], run_attempt:1,
      path:'.github/workflows/controller.yml', display_title:title(inputs)}],
    ['pulls/7', {number:7,state:'open',changed_files:1,head:{repo,ref:'codex/demo',sha:head},base:{ref:'main',repo,sha:base}}],
    ['rules/branches/codex%2Fdemo', ['creation','update','deletion'].map(type => ({type,ruleset_id:9}))],
    ['rulesets/9', {id:9,updated_at:updated,enforcement:'active',target:'branch'}],
    ['activity?per_page=100&direction=desc&ref=refs%2Fheads%2Fcodex%2Fdemo', [{id:15,timestamp:'2026-01-02T00:00:00Z',activity_type:'push',actor:{id:owner},ref:'refs/heads/codex/demo',after:head}]],
    ['pulls/7/files?per_page=100&page=1', [{filename:'docs/demo.md'}]],
    ['commits/'+head+'/statuses?per_page=100', contexts.map((context,id) =>
      ({id:id+1,description:id===0?"project":"auto 15 "+owner+":9@"+updated,context,creator:{id:issuer},state:'pending',target_url:runUrl(42)}))]
  ]);
  const reads = [], children = [];
  const scenario = {reads, children, replies};
  t.mock.method(globalThis, 'fetch', async (url, options) => {
    const path = url.slice(('https://api.github.com/repos/'+project+'/').length);
    reads.push(path);
    assert.equal(url, 'https://api.github.com/repos/'+project+'/'+path);
    assert.equal(options.headers.Authorization, 'Bearer job');
    assert.equal(options.redirect, 'error');
    assert.equal(options.method, 'GET');
    if (reads.length === scenario.denyAt) return new Response(null, {status:401});
    return Response.json(replies.get(path));
  });
  scenario.run = async (command, args, {env}) => {
    children.push(command);
    for (const key of ['PUBLIC_READ_TOKEN','GH_TOKEN','GITHUB_TOKEN']) assert.equal(process.env[key], undefined);
    assert.deepEqual(Object.keys(env).sort(), command === 'gh' ? ['GH_TOKEN','HOME','PATH'] : ['HOME','PATH']);
    if (command === 'gh') {
      assert.equal(env.GH_TOKEN, 'job');
      assert.equal(reads.length, 14);
      writeFileSync(args.at(-1), 'fixture');
    }
    if (command === 'git') return args[1] === 'HEAD' ? base : head;
    return 'Verified';
  };
  return scenario;
}

for (const mode of ['live','probe']) {
  test(mode + ' authenticates all seven reads at every gate and isolates child processes', async t => {
    const s = fixture(t, mode);
    await main(s.run);
    assert.deepEqual(s.reads, Array(mode === 'live' ? 4 : 3).fill([...s.replies.keys()]).flat());
    assert.deepEqual(s.children, ['git','git','git',...(mode === 'live' ? ['gh'] : []),'pwsh']);
  });
  test(mode + ' stops before any request when the read token is missing', async t => {
    const s = fixture(t, mode);
    delete process.env.PUBLIC_READ_TOKEN;
    await assert.rejects(main(s.run));
    assert.deepEqual([s.reads,s.children], [[],[]]);
  });
  test(mode + ' never retries anonymously or downloads after denied access', async t => {
    const s = fixture(t, mode);
    s.denyAt = mode === 'live' ? 14 : 1;
    await assert.rejects(main(s.run));
    assert.equal(s.reads.length, s.denyAt);
    assert(!s.children.includes('gh') && !s.children.includes('pwsh'));
  });
}

for (const phase of ['before download','after testing','different registration']) {
  test('private worker denies changed trust: ' + phase, async t => {
    const s = fixture(t,'live');
    const changed = () => { s.replies.get('rulesets/9').enforcement = 'disabled'; };
    if (phase === 'different registration') {
      [...s.replies.values()].at(-1)[1].description = 'manual';
    }
    await assert.rejects(main(async (...args) => {
      const result = await s.run(...args);
      if (args[0] === (phase === 'before download' ? 'git' : 'pwsh')) changed();
      return result;
    }));
    assert.equal(s.children.includes('gh'), phase === 'after testing');
    assert.equal(s.children.includes('pwsh'), phase === 'after testing');
  });
}

test('a change of build scope during a run invalidates the registration', async t => {
  const s = fixture(t,'live');
  await assert.rejects(main(async (...args) => {
    const result = await s.run(...args);
    if (args[0] === 'git') [...s.replies.values()].at(-1)[0].description = 'solution';
    return result;
  }));
  assert(!s.children.includes('gh'));
});

test('a missing metrics directory does not change a successful probe', async t => {
  const s = fixture(t,'probe');
  process.env.RUNNER_TEMP = join(process.env.RUNNER_TEMP,'missing');
  await main(s.run);
  assert(s.children.includes('pwsh'));
});
