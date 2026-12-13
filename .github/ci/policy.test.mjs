import { registration } from './github.mjs';
import test from 'node:test';
import assert from 'node:assert/strict';
import { execute } from './controller.mjs';
import { createServer } from 'node:http';
import { run } from './process.mjs';
import { archiveMode, contexts, binding, automatic, controllerSource, failureStage, owner, ownerRule, pair, project, runIdentity, protection,
  title, pending, jobsPassed, issuer, runUrl } from './policy.mjs';

const input = {head:'a'.repeat(40), base:'b'.repeat(40), pr:'7', source:'1415953266', control:'42'};

test('worker services network events while waiting for a child and rejects a failed child', async () => {
  const server = createServer((_, response) => response.end('Verified'));
  await new Promise((resolve, reject) => server.once('error', reject).listen(0, '127.0.0.1', resolve));
  try {
    const url = 'http://127.0.0.1:' + server.address().port;
    const script = 'fetch(process.argv[1], {signal:AbortSignal.timeout(5000)}).then(r=>r.text()).then(console.log)';
    assert.equal(await run(process.execPath, ['-e', script, url]), 'Verified');
    await assert.rejects(run(process.execPath, ['-e', 'console.log("Verified"); process.exitCode = 1']));
  } finally {
    server.close();
  }
});

test('diagnostics only identify a single trusted phase, never child output', () => {
  for (const phase of ['image','source','restore','build','assembly','probe','integrity','strict','ordinary','evidence']) {
    for (const eol of ['\n','\r\n']) assert.equal(failureStage('failed:' + phase + eol), phase);
  }
  for (const output of [undefined, '', 'Verified', 'failed:unknown\n', 'failed:ordinary\nextra\n', 'raw\nfailed:probe\n']) {
    assert.equal(failureStage(output), 'runner');
  }
});
const pr = {
  head:{repo:{id:1415953266},ref:'codex/demo',sha:input.head},
  base:{repo:{id:1415953266,full_name:project},ref:'main',sha:input.base},
  state:'open', number:7, changed_files:1, mergeable:true, mergeable_state:'blocked'
};

test('Only an exact PR pair is admitted', () => {
  pair(pr,input);
  for (const change of [{source:1},{head:input.base},{base:input.head},{pr:8}]) {
    assert.throws(() => pair(pr,{...input,...change}));
  }
  assert.throws(() => pair({...pr,state:'closed'},input));
});

test('Target events identify the PR head while controller sources must all match main', () => {
  const env = {GITHUB_REF:'refs/heads/main',GITHUB_SHA:input.base,GITHUB_WORKFLOW_SHA:input.base};
  controllerSource(input,env,input.base);
  for (const change of [{GITHUB_REF:'refs/heads/work'}, {GITHUB_SHA:input.head},
    {GITHUB_WORKFLOW_SHA:input.head}, {GITHUB_WORKFLOW_SHA:undefined}]) {
    assert.throws(() => controllerSource(input,{...env,...change},input.base));
  }
  assert.throws(() => controllerSource(input,env,input.head));

  const event = 'pull_request_target';
  const run = {status:'in_progress',run_attempt:1,event,head_sha:input.head,head_branch:pr.head.ref,
    head_repository:pr.head.repo,pull_requests:[pr],path:'.github/workflows/controller.yml',display_title:title(input)};
  const check = r => runIdentity(r,input,event,'controller',input.base);
  check(run);
  check({...run,pull_requests:[]});
  for (const change of [{head_sha:input.base}, {head_repository:{id:5}}, {display_title:'other'},
    {run_attempt:2}, {pull_requests:[pr,pr]}, {event:'workflow_dispatch'}]) {
    assert.throws(() => check({...run,...change}));
  }
  for (const change of [{number:8}, {head:{...pr.head,sha:input.base}}, {head:{...pr.head,repo:{id:5}}},
    {base:{...pr.base,sha:input.head}}, {base:{...pr.base,ref:'dev'}}, {base:{...pr.base,repo:{id:5}}}]) {
    assert.throws(() => check({...run,pull_requests:[{...pr,...change}]}));
  }
  const manual = {...run,event:'workflow_dispatch',head_sha:input.base,head_branch:'main',
    actor:{id:owner},triggering_actor:{id:owner}};
  const dispatch = r => runIdentity(r,input,'workflow_dispatch','controller',input.base,owner);
  dispatch(manual);
  assert.throws(() => dispatch({...manual,head_sha:input.head}));
});

const config = owner + ':9@2026-01-01T00:00:00.000Z,88:10@2026-01-01T00:00:00.000Z';
test('only separately attested namespaces are eligible', () => {
  assert.equal(binding('codex/demo',config).actor, owner);
  assert.equal(binding('codex/88/demo',config).actor, 88);
  assert(!binding('codex/77/demo',config));
  assert(!binding('codex/88/demo',config.split(',')[0]));
  assert(!binding('codex/88/demo/sub',config));
  for (const bad of [config+','+config,config.replace('10@','9@'),config.slice(1,8),'']) {
    assert.throws(() => binding('codex/demo',bad));
  }
});

for (const actor of [owner,88]) {
  test('only most recent protected delivery counts for ' + actor, () => {
    const ref = actor === owner ? 'codex/demo' : 'codex/88/demo';
    const candidate = {...pr,head:{...pr.head,ref,repo:{id:1415953266,full_name:project}}};
    const grant = binding(ref,config);
    const last = {id:123,timestamp:'2026-01-02T00:00:00Z',actor:{id:actor},
      activity_type:'branch_creation',ref:'refs/heads/'+ref,after:input.head};
    const check = (events, filename='src/Simulator.Core/Trade.cs',p=candidate,extra={}) =>
      automatic(p,events,[{filename,...extra}],grant,'2026-01-03T00:00:00Z');
    assert(check([last]));
    assert(check([{...last,activity_type:'push'}],'docs/guide.md'));
    assert.notEqual(check([last]), check([{...last,id:456,activity_type:'force_push'}]));
    for (const change of [{actor:{id:1}},{after:input.base},{ref:'refs/heads/main'},
      {activity_type:'branch_deletion'},{timestamp:config.split('@')[1].split(',')[0]},
      {timestamp:'2026-01-04T00:00:00Z'}]) {
      assert(!check([{...last,...change},{...last,timestamp:'2026-01-01T13:00:00Z'}]));
    }
    assert(!check([last,last]));
    assert(!check([]));
    assert(!check([last],'README.md',candidate,{previous_filename:'.github/ci/run.ps1'}));
    assert(!check([last],'README.md',{...candidate,changed_files:2}));
    assert(!check([last],'README.md',{...candidate,head:{...candidate.head,repo:{id:1}}}));
    for (const file of ['.github/workflows/ordinary.yml','tests/X.cs','src/Test.cs','Directory.Build.props',
      'src/Simulator.Core/packages.lock.json','.github/ci/verify.ps1','src/Simulator.Core/../Other.cs']) {
      assert(!check([last],file));
    }
  });
}

test('Owner attestation survives hidden bypass actors but not a changed rule', () => {
  const rule = {id:1234,target:'branch',enforcement:'active',updated_at:'2026-12-09T23:37:50.793+03:00'};
  const pin = '1234@2026-12-09T20:37:50.793Z';
  assert(ownerRule(rule,pin));
  assert(!ownerRule({...rule,updated_at:'2026-12-09T20:37:51Z'},pin));
  assert(!ownerRule({...rule,enforcement:'disabled'},pin));
  assert(!ownerRule(rule,undefined));
});

test('Live archive requires an independently approved revision in the private project', () => {
  const revision = input.head;
  for (const mode of ['probe','cancel','error']) assert.equal(archiveMode(mode,'',revision,revision),mode);
  assert.throws(() => archiveMode('live','',revision,revision));
  assert.throws(() => archiveMode('live','v1.0@'+revision,revision,input.base));
  assert.throws(() => archiveMode('live','v1.0@'+input.base,revision,revision));
  assert.equal(archiveMode('live','v1.0@'+revision,revision,revision),'live');
});

test('A check with the same name or another app cannot open the gate', () => {
  const checks = contexts.map(context => ({context,integration_id:123}));
  const rule = {type:'required_status_checks',parameters:{
    strict_required_status_checks_policy:true, required_status_checks:checks}};
  protection([rule],pr,123,true);
  assert.throws(() => protection([],pr,123,true));
  assert.throws(() => protection([rule],pr,321,true));
  assert.throws(() => protection([rule],{...pr,mergeable_state:'clean'},123,true));
  for (const context of contexts) {
    const row = {context,state:'pending',creator:{id:issuer},target_url:runUrl(42),id:12};
    assert.equal(pending([row],context,input),12);
    for (const change of [{creator:{id:5}},{target_url:runUrl(41)},{state:'success'}]) {
      assert.throws(() => pending([{...row,...change},row],context,input));
    }
  }
});

test('Only the first attempt of the exact workflow and matching jobs count', () => {
  const run = {id:123,status:'completed',conclusion:'success',run_attempt:1,event:'workflow_dispatch',
    path:'.github/workflows/ordinary.yml',head_sha:input.base,head_branch:'main',
    display_title:title(input) + ' 42',actor:{id:1},triggering_actor:{id:1}};
  const check = r => runIdentity(r,input,'workflow_dispatch','ordinary',input.base,1);
  check(run);
  for (const change of [{run_attempt:2},{display_title:title(input)+' 41'},{triggering_actor:{id:2}},
     {head_branch:'dev'},{path:'other.yml'},{head_sha:input.head}]) {
    assert.throws(() => check({...run,...change}));
  }
  const job = {name:'dotnet-tests',steps:[{name:'Verify profile',conclusion:'success'}],
    conclusion:'success',run_id:123,run_attempt:1,head_sha:input.base};
  const required = [[job.name,'Verify profile']];
  jobsPassed(run,[job],required);
  for (const jobs of [[],[job,job],[{...job,steps:[]}],[{...job,run_id:124}],[{...job,run_attempt:2}]]) {
    assert.throws(() => jobsPassed(run,jobs,required));
  }
  for (const conclusion of ['skipped','neutral','timed_out','cancelled','failure']) {
    assert.throws(() => jobsPassed(run,[{...job,conclusion}],required));
    assert.throws(() => jobsPassed(run,[{...job,steps:[{name:'Verify profile',conclusion}]}],required));
  }
});

function mock() {
  const events = [];
  return {events,validate:async()=>true,
    publish:async (name,state)=>{events.push(name+' '+state);return events.length;},
    blocked:async ids=>{assert.deepEqual(ids,[1,2]);events.push('blocked');},
    test:async strict=>{events.push(strict?'archive':'ordinary');return true;},
    latest:async()=>{}};
}
test('Both pending statuses must precede dispatch', async () => {
  const io = mock();
  await execute(io);
  assert.deepEqual(io.events,['dotnet-tests pending','references/strict pending','blocked',
    'ordinary','archive','dotnet-tests success','references/strict success']);
  const fail = async()=>{throw Error('offline');};
  for (const field of ['publish','blocked','latest','test']) {
    const broken = mock();
    await assert.rejects(execute({...broken,[field]:fail}));
    assert(!broken.events.some(e=>e.endsWith('success')));
    if (['publish','blocked'].includes(field)) assert(!broken.events.includes('ordinary'));
  }
});
test('Without owner admission only ordinary tests run', async () => {
  const io = mock();
  await assert.rejects(execute({...io,validate:async()=>false}));
  assert(!io.events.includes('archive'));
  assert(io.events.includes('dotnet-tests success'));
  assert(io.events.includes('references/strict failure'));
});

for (const build of ['project','solution']) {
  test('controller registration round trip for ' + build, async t => {
    const ids = [101,102];
    const statuses = contexts.map((context,i) => ({
      context, id:ids[i], state:'pending', creator:{id:issuer},
      target_url:runUrl(input.control), description:i ? 'manual' : build
    }));
    t.mock.method(globalThis,'fetch',async () => Response.json(statuses));
    assert.deepEqual(await registration(input,'token','manual',build), {ids,build});
    statuses[0].description = build === 'project' ? 'solution' : 'project';
    await assert.rejects(registration(input,'token','manual',build));
  });
}
