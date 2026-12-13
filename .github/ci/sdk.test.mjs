import test from 'node:test';
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { tmpdir } from 'node:os';
import { selection, parseBuild, checkArtifact, downloadSdk } from './sdk.mjs';
import { owner } from './policy.mjs';

const input={source:'1415953266',head:'b'.repeat(40),base:'a'.repeat(40),pr:'9',control:'42'};
const env={GITHUB_EVENT_NAME:'workflow_dispatch',GITHUB_ACTOR_ID:String(owner),
  SDK_CONTROL:'9@'+input.head+'@'+input.base,SDK_TRIAL:'artifact',SDK_ID:'123',
  SDK_HASH:'1'.repeat(64),SDK_MANIFEST:'a'.repeat(64),SDK_RESULT:'success',SDK_REGISTRY:'2'.repeat(64)};

test('local remains the default and preserves fallback',()=>{
  assert.equal(selection({},input,'project'),'project');
  assert.equal(selection({...env,SDK_TRIAL:'local'},input,'solution'),'solution');
});

test('both workers resolve identical manifest and immutable artifact from the registration',()=>{
  const text=selection(env,input,'project');
  assert(text.length<140);
  const spec=parseBuild(text);
  assert.deepEqual(spec,{scope:'project',id:123,hash:env.SDK_HASH,digest:env.SDK_MANIFEST});
  const meta={name:'simulator-sdk-42',id:123,expired:false,size_in_bytes:100,digest:'sha256:'+env.SDK_HASH,
    workflow_run:{id:42,repository_id:1415953266,head_sha:input.base,head_branch:'main'}};
  checkArtifact(meta,spec,input);
  for(const delta of [{id:1},{expired:true},{digest:null},{name:'another'}, {workflow_run:{...meta.workflow_run,id:41}},
    {workflow_run:{...meta.workflow_run,head_sha:input.head}}])
    assert.throws(()=>checkArtifact({...meta,...delta},spec,input));
  assert.deepEqual(parseBuild(selection({...env,SDK_TRIAL:'registry'},input,'project')),{scope:'project',digest:env.SDK_REGISTRY});
});

test('an untrusted event, stale binding, failed build or mutable tag cannot select a trial',()=>{
  for(const delta of [{GITHUB_EVENT_NAME:'pull_request_target'},{GITHUB_ACTOR_ID:'1'},{SDK_CONTROL:''},
    {SDK_ID:'0'},{SDK_MANIFEST:'latest'},{SDK_RESULT:'failure'},{SDK_TRIAL:'registry',SDK_REGISTRY:'main'}])
    assert.throws(()=>selection({...env,...delta},input,'project'));
  assert.throws(()=>selection(env,{...input,base:input.head},'project'));
  assert.throws(()=>selection(env,input,'solution'));
  for(const value of ['invalid','registry:latest','artifact:0','unknown']) assert.throws(()=>parseBuild(value));
});

test('transfer does not pass the job token to storage and rejects a substituted ZIP',async t=>{
  const spec=parseBuild(selection(env,input,'project'));
  const meta={name:'simulator-sdk-42',id:123,expired:false,size_in_bytes:3,digest:'sha256:'+env.SDK_HASH,
    workflow_run:{id:42,repository_id:1415953266,head_sha:input.base,head_branch:'main'}};
  const calls=[];
  t.mock.method(globalThis,'fetch',async (url,options)=>{
    calls.push([String(url),options.headers?.Authorization]);
    if (calls.length===1) return new Response(null,{status:302,headers:{Location:'https://storage.example/file'}});
    return new Response('bad');
  });
  assert.notEqual(createHash('sha256').update('bad').digest('hex'),env.SDK_HASH);
  await assert.rejects(downloadSdk(meta,spec,input,'fixture',tmpdir()),{code:'ERR_ASSERTION'});
  assert.deepEqual(calls,[
    ['https://api.github.com/repos/vbondarev/crypto-trading-agent/actions/artifacts/123/zip','Bearer fixture'],
    ['https://storage.example/file',undefined]
  ]);
});
