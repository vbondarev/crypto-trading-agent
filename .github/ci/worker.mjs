import { downloadSdk, parseBuild } from './sdk.mjs';
import { metrics, networkBytes } from './measure.mjs';
import assert from 'node:assert/strict';
import { chmodSync, mkdtempSync, readFileSync, rmSync } from 'node:fs';
import { run } from './process.mjs';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { controller, registration, publicApi, validateController } from './github.mjs';
import { reason } from './request.mjs';
import { archiveMode, failureStage, primary, project, store, number, title } from './policy.mjs';

let stage = 'identity';

export async function main(runCommand = run) {
  const env = process.env;
  const strict = env.GITHUB_REPOSITORY === store;
  assert.equal(env.GITHUB_REPOSITORY, strict ? store : project);
  assert.equal(env.GITHUB_EVENT_NAME, 'workflow_dispatch');
  assert.equal(env.GITHUB_REF, primary);
  assert.equal(env.GITHUB_RUN_ATTEMPT, '1');
  assert.equal(env.GITHUB_ACTOR_ID, strict ? '368358457' : '41898282');
  const input = JSON.parse(readFileSync(env.GITHUB_EVENT_PATH)).inputs;
  title(input);
  const mode = strict ? archiveMode(input.mode, env.ARCHIVE_APPROVAL, input.revision, env.GITHUB_SHA) : 'ordinary';
  const readToken = env.PUBLIC_READ_TOKEN;
  delete env.PUBLIC_READ_TOKEN;
  delete env.GH_TOKEN;
  delete env.GITHUB_TOKEN;
  stage = 'authorization';
  assert(readToken?.trim());
  const childEnv = {PATH:env.PATH,HOME:env.HOME};
  const admit = async (phase, expected) => {
    const step = name => { stage = phase + '/' + name; };
    const evidence = strict && await controller(input, readToken, step);
    if (strict) assert(evidence);
    else await validateController(input, readToken, step);
    step('statuses');
    const ids = await registration(input, readToken, evidence);
    step('registration-ids');
    if (expected) assert.deepEqual(ids, expected);
    return ids;
  };
  const pending = await admit('admission');
  stage = 'checkout';
  const git = args => runCommand('git', args, {env:childEnv});
  assert.equal(await git(['rev-parse','HEAD']), input.base);
  const ref = 'refs/pull/' + number(input.pr) + '/head';
  await git(['fetch','--no-tags','--depth=1','https://github.com/' + project + '.git', ref]);
  assert.equal(await git(['rev-parse','FETCH_HEAD']), input.head);
  const spec = parseBuild(pending.build);
  const args = ['-NoProfile','-File','.github/ci/run.ps1','-Head',input.head,'-Target',spec.scope];
  if (spec.digest) args.push('-SdkDigest',spec.digest);
  let download;
  if (mode === 'live') {
    await admit('archive-admission', pending);
    stage = 'download';
    // Доступ на узле есть только у исполнителя. В Docker подключаем файл без родительского каталога.
    const dir = mkdtempSync(join(env.RUNNER_TEMP, 'references-'));
    chmodSync(dir, 0o700);
    const file = join(dir, 'simulator-reference-v1.0.tar.xz');
    const start = performance.now();
    await runCommand('gh',['release','download','v1.0','--repo',store,'--pattern','simulator-reference-v1.0.tar.xz','--output',file],
      {env:{...childEnv,GH_TOKEN:readToken}});
    download = Math.round(performance.now() - start);
    chmodSync(file, 0o440);
    args.push('-Archive',file);
  } else if (strict) {
    args.push('-Probe',mode,'-RunId',String(number(env.GITHUB_RUN_ID)));
  }
  await admit('preflight', pending);
  stage = 'runner';
  const before=spec.id ? networkBytes() : 'unavailable';
  const started=performance.now();
  let sdk;
  if (spec.id) {
    stage='sdk';
    const meta=await publicApi('actions/artifacts/'+spec.id,readToken);
    sdk=await downloadSdk(meta,spec,input,readToken,env.RUNNER_TEMP);
    args.push('-SdkFile',sdk.file);
  }
  const transfer=spec.id ? Math.round(performance.now()-started) : 0;
  const bytes=spec.id ? Number(networkBytes(before) || NaN) : 0;
  let temp, file, result, timing;
  try {
    temp = mkdtempSync(join(env.RUNNER_TEMP, 'metrics-'));
    file = join(temp, 'times.json');
    args.push('-Metrics', file);
  } catch { timing = 'unavailable'; }
  try {
    if (sdk) await admit('sdk-admission',pending);
    stage='runner';
    result = await runCommand('pwsh',args,{env:childEnv});
  } catch (error) {
    if (stage === 'runner') stage = failureStage(error.stdout);
    throw error;
  } finally {
    try {
      timing = metrics(JSON.parse(readFileSync(file, 'utf8')), mode, download);
    } catch { timing = 'unavailable'; }
    if (sdk) rmSync(sdk.dir,{recursive:true,force:true});
    try { if (temp) rmSync(temp, {recursive:true, force:true}); } catch { timing = 'unavailable'; }
  }
  stage = 'verdict';
  assert.equal(result,'Verified');
  await admit('final-admission', pending);
  const data = timing === 'unavailable' ? {} : JSON.parse(timing);
  const traffic = Number.isSafeInteger(bytes) && bytes>=0 ? bytes : 'unavailable';
  const delivery = spec.id ? transfer : (spec.digest ? data.pull : 0);
  console.log('SDK transfer_ms='+(delivery ?? 'unavailable')+' artifact_bytes='+traffic+
    ' image_bytes='+(data.imagebytes ?? 'unavailable')+' restore_bytes='+(data.restorebytes ?? 'unavailable'));
  console.log('Build ' + spec.scope + ' ms ' + timing);
  console.log(mode === 'live' ? 'v1.0 | integrity OK | 32/32' : 'Passed');
}
if (import.meta.url === pathToFileURL(process.argv[1]).href) {
  main().catch(error => { console.error('Verification failed: ' + stage + ' / ' + reason(error)); process.exitCode = 1; });
}
