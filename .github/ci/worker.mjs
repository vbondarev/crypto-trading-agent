import assert from 'node:assert/strict';
import { chmodSync, mkdtempSync, readFileSync } from 'node:fs';
import { run } from './process.mjs';
import { join } from 'node:path';
import { controller, registration } from './github.mjs';
import { archiveMode, failureStage, primary, project, store, number, title } from './policy.mjs';

let stage = 'identity';

async function main() {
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
  const admit = async () => {
    const allowed = await controller(input);
    if (strict) assert(allowed);
    return registration(input);
  };
  stage = 'admission';
  const pending = await admit();
  stage = 'checkout';
  assert.equal(await run('git',['rev-parse','HEAD']), input.base);
  const ref = 'refs/pull/' + number(input.pr) + '/head';
  await run('git',['fetch','--no-tags','--depth=1','https://github.com/' + project + '.git', ref]);
  assert.equal(await run('git',['rev-parse','FETCH_HEAD']), input.head);
  const args = ['-NoProfile','-File','.github/ci/run.ps1','-Head',input.head];
  if (mode === 'live') {
    stage = 'archive-admission';
    assert.deepEqual(await admit(), pending);
    stage = 'download';
    // Keep host access private to the runner. Docker mounts only the file, never its parent.
    const dir = mkdtempSync(join(env.RUNNER_TEMP, 'references-'));
    chmodSync(dir, 0o700);
    const file = join(dir, 'simulator-reference-v1.0.tar.xz');
    await run('gh',['release','download','v1.0','--repo',store,'--pattern','simulator-reference-v1.0.tar.xz','--output',file]);
    chmodSync(file, 0o440);
    args.push('-Archive',file);
  } else if (strict) {
    args.push('-Probe',mode,'-RunId',String(number(env.GITHUB_RUN_ID)));
  }
  stage = 'preflight';
  assert.deepEqual(await admit(), pending);
  stage = 'runner';
  let result;
  try {
    result = await run('pwsh',args,{env:{PATH:env.PATH,HOME:env.HOME}});
  } catch (error) {
    stage = failureStage(error.stdout);
    throw error;
  }
  stage = 'verdict';
  assert.equal(result,'Verified');
  stage = 'final-admission';
  assert.deepEqual(await admit(), pending);
  console.log(mode === 'live' ? 'v1.0 | integrity OK | 32/32' : 'Passed');
}
main().catch(() => { console.error('Verification failed: ' + stage); process.exitCode = 1; });
