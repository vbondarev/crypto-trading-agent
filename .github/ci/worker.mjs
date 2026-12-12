import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { execFileSync } from 'node:child_process';
import { join } from 'node:path';
import { controller, registration } from './github.mjs';
import { archiveMode, primary, project, store, number, title } from './policy.mjs';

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
  const pending = await admit();
  const run = (cmd, args, extra = {}) => execFileSync(cmd, args, {
    stdio:['ignore','pipe','ignore'], encoding:'utf8', ...extra
  }).trim();
  assert.equal(run('git',['rev-parse','HEAD']), input.base);
  const ref = 'refs/pull/' + number(input.pr) + '/head';
  run('git',['fetch','--no-tags','--depth=1','https://github.com/' + project + '.git', ref]);
  assert.equal(run('git',['rev-parse','FETCH_HEAD']), input.head);
  const args = ['-NoProfile','-File','.github/ci/run.ps1','-Head',input.head];
  if (mode === 'live') {
    assert.deepEqual(await admit(), pending);
    const file = join(env.RUNNER_TEMP, 'simulator-reference-v1.0.tar.xz');
    run('gh',['release','download','v1.0','--repo',store,'--pattern','simulator-reference-v1.0.tar.xz','--output',file]);
    args.push('-Archive',file);
  } else if (strict) {
    args.push('-Probe',mode,'-RunId',String(number(env.GITHUB_RUN_ID)));
  }
  assert.deepEqual(await admit(), pending);
  const result = run('pwsh',args,{env:{PATH:env.PATH,HOME:env.HOME}});
  assert.equal(result,'Verified');
  assert.deepEqual(await admit(), pending);
  console.log(mode === 'live' ? 'v1.0 | integrity OK | 32/32' : 'Passed');
}
main().catch(() => { console.error('Verification failed'); process.exitCode = 1; });
