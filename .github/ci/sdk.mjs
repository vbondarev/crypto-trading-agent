import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { createReadStream, createWriteStream } from 'node:fs';
import { mkdtemp, rm, stat } from 'node:fs/promises';
import { join } from 'node:path';
import { pipeline } from 'node:stream/promises';
import { spawn } from 'node:child_process';
import { number, owner, project } from './policy.mjs';

const hex = /^[a-f0-9]{64}$/;
function encode(hash) {
  assert(hex.test(hash));
  return Buffer.from(hash,'hex').toString('base64url');
}

export function selection(env, input, scope) {
  const trial = env.SDK_TRIAL;
  if (!trial || trial === 'local') return scope;
  assert.equal(scope,'project');
  assert.equal(env.GITHUB_EVENT_NAME,'workflow_dispatch');
  assert.equal(number(env.GITHUB_ACTOR_ID),owner);
  assert.equal(input.source,'1415953266');
  assert.equal(env.SDK_CONTROL,input.pr+'@'+input.head+'@'+input.base);
  if (trial === 'registry') {
    assert(hex.test(env.SDK_REGISTRY));
    return 'registry:'+env.SDK_REGISTRY;
  }
  assert.equal(trial,'artifact');
  assert.equal(env.SDK_RESULT,'success');
  return ['artifact',number(env.SDK_ID),encode(env.SDK_HASH),encode(env.SDK_MANIFEST)].join(':');
}

export function parseBuild(build) {
  if (build === 'solution' || build === 'project') return {scope:build};
  if (/^registry:[a-f0-9]{64}$/.test(build)) return {scope:'project',digest:build.slice(9)};
  assert(/^artifact:[1-9]\d*:[\w-]{43}:[\w-]{43}$/.test(build));
  const [,id,sha,manifest] = build.split(':');
  function decode(value) {
    const hash=Buffer.from(value,'base64url').toString('hex');
    assert.equal(encode(hash),value);
    return hash;
  }
  return {scope:'project',id:number(id),hash:decode(sha),digest:decode(manifest)};
}

export function checkArtifact(meta, spec, input) {
  assert.equal(meta.id,spec.id);
  assert.equal(meta.name,'simulator-sdk-'+number(input.control));
  assert.equal(meta.expired,false);
  assert.equal(meta.workflow_run.id,number(input.control));
  assert.equal(meta.workflow_run.repository_id,1415953266);
  assert.equal(meta.workflow_run.head_sha,input.base);
  assert.equal(meta.workflow_run.head_branch,'main');
  assert(meta.size_in_bytes>0 && meta.size_in_bytes<3e9);
  assert(/^sha256:[a-f0-9]{64}$/.test(meta.digest));
}

async function fileHash(path) {
  const h=createHash('sha256');
  for await (const chunk of createReadStream(path)) h.update(chunk);
  return h.digest('hex');
}

// Токен GitHub передаём только в API. Нельзя отправлять учётные данные на подписанный адрес хранилища.
export async function downloadSdk(meta, spec, input, token, temp) {
  checkArtifact(meta,spec,input);
  const api='https://api.github.com/repos/'+project+'/actions/artifacts/'+spec.id+'/zip';
  const redirect=await fetch(api,{headers:{Authorization:'Bearer '+token},redirect:'manual',signal:AbortSignal.timeout(30000)});
  assert.equal(redirect.status,302);
  const url=new URL(redirect.headers.get('location'));
  assert.equal(url.protocol,'https:');
  const dir=await mkdtemp(join(temp,'sdk-'));
  const zip=join(dir,'sdk.zip'), file=join(dir,'sdk.tar');
  try {
    const response=await fetch(url,{redirect:'error',signal:AbortSignal.timeout(300000)});
    assert.equal(response.status,200);
    await pipeline(response.body,createWriteStream(zip,{flags:'wx'}));
    assert.equal((await stat(zip)).size,meta.size_in_bytes);
    assert.equal('sha256:'+await fileHash(zip),meta.digest);
    const child=spawn('unzip',['-p',zip,'sdk.tar'],{env:{PATH:process.env.PATH},stdio:['ignore','pipe','ignore']});
    const done=new Promise((resolve,reject)=>{
      child.once('error',reject);
      child.once('close',code=>code===0?resolve():reject(new Error('SDK archive')));
    });
    await Promise.all([done,pipeline(child.stdout,createWriteStream(file,{flags:'wx'}))]);
    assert.equal(await fileHash(file),spec.hash);
    return {dir,file};
  } catch (error) {
    await rm(dir,{recursive:true,force:true});
    throw error;
  }
}
