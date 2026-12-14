import { selection } from './sdk.mjs';
import { target } from './measure.mjs';
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { readFileSync } from 'node:fs';
import { pathToFileURL } from 'node:url';
import { dispatchedRunReader, reason } from './request.mjs';
import { api, installation, current, controller, registration, publicApi, waitFor } from './github.mjs';
import { contexts, runIdentity, protection, jobsPassed, number, runUrl, project, store,
  controllerSource, sha, title, issuer, dispatcher, pending } from './policy.mjs';

export function route(env, input) {
  if (env.GITHUB_EVENT_NAME === 'workflow_dispatch') return 'full';
  if (env.GITHUB_EVENT_NAME !== 'pull_request_target' || env.DOC_RESULT !== 'success' ||
      env.DOC_PAIR !== input.base + ':' + input.head || !['docs','full'].includes(env.DOC_MODE)) return 'failed';
  if (env.DOC_LINKS !== 'true') return env.DOC_MODE === 'full' ? 'broken-mixed' : 'failed';
  return env.DOC_MODE;
}

export async function execute(io, mode = 'full') {
  await io.validate();
  const ids = [];
  for (const context of contexts) ids.push(await io.publish(context, 'pending'));
  await io.blocked(ids);
  const allow = await io.validate();
  if (mode !== 'full' && mode !== 'broken-mixed') {
    const ok = mode === 'docs';
    for (const [index, context] of contexts.entries()) {
      await io.validate();
      await io.latest(context, ids[index]);
      await io.publish(context, ok ? 'success' : 'failure');
    }
    assert(ok, 'Documentation check failed or incomplete');
    return;
  }
  const results = await Promise.allSettled([
    io.test(false), allow ? io.test(true) : Promise.resolve(false)
  ]);
  const passed = results.map(r => r.status === 'fulfilled' && r.value === true);
  for (const [index, result] of results.entries()) {
    if (result.status === 'rejected') console.error(contexts[index] + ': ' + reason(result.reason));
  }
  // A failed dispatch or a lost response must not be interpreted as a completed test.
  for (const [index, context] of contexts.entries()) {
    const admitted = await io.validate();
    if (mode === 'broken-mixed' || (index && !admitted)) passed[index] = false;
    await io.latest(context, ids[index]);
    await io.publish(context, passed[index] ? 'success' : 'failure');
  }
  assert(passed.every(Boolean));
}

async function main() {
  const env = process.env;
  assert.equal(env.GITHUB_RUN_ATTEMPT, '1');
  assert.equal(env.GITHUB_REPOSITORY, project);
  const event = JSON.parse(readFileSync(env.GITHUB_EVENT_PATH));
  const pr = event.pull_request;
  const input = pr ? {pr:String(pr.number),source:String(pr.head.repo.id),head:pr.head.sha,base:pr.base.sha}
    : { ...event.inputs };
  delete input.sdk;
  input.control = env.GITHUB_RUN_ID;
  const checkout = execFileSync('git', ['rev-parse', 'HEAD'], {
    encoding:'utf8', env:{PATH:env.PATH,HOME:env.HOME}
  }).trim();
  controllerSource(input, env, checkout);
  title(input);
  const token = env.GH_TOKEN;
  const url = runUrl(input.control);
  let build;
  try { build = selection(env, input, target(env.CI_BUILD_SCOPE, input)); }
  catch { build = 'invalid'; }
  const mode = route(env, input);
  const evidence = await controller(input, token);
  const validate = async () => {
    const current = await controller(input, token);
    return Boolean(evidence && current === evidence);
  };
  const write = await installation('STATUS');
  const publish = async (context, state) => {
    const description = state === 'success' && mode === 'docs' ? 'Documentation OK | builds and references not applicable' :
      state === 'success' && context === contexts[1] ?
      'v1.0 | integrity OK | 32/32' :
      state === 'pending' && context === contexts[0] ? build :
      state === 'pending' && context === contexts[1] && evidence ? evidence : state;
    const result = await api('repos/' + project + '/statuses/' + input.head, write,
      {state, context, target_url:url, description});
    assert.equal(result.creator.id, issuer);
    return number(result.id);
  };
  const blocked = async ids => {
    const rules = await publicApi('rules/branches/main', token);
    await waitFor(async () => {
      const currentPr = await current(input, token);
      const registered = await registration(input, write, evidence, build);
      try {
        assert.deepEqual(registered, {ids, build});
        protection(rules, currentPr, env.STATUS_ID, env.BOOTSTRAP !== 'true');
        return true;
      } catch { return false; }
    }, Boolean, 10, 2000);
  };
  const latest = async (context, id) => {
    const statuses = await publicApi('commits/' + input.head + '/statuses?per_page=100', write);
    assert.equal(pending(statuses, context, input), id);
  };

  async function test(strict) {
    assert.notEqual(build, 'invalid');
    const name = strict ? 'verify-references' : 'dotnet-tests';
    const file = strict ? 'references' : 'ordinary';
    const expected = strict ? sha(env.PRIVATE_SHA) : input.base;
    const key = strict ? await installation('DISPATCH') : token;
    const root = 'repos/' + (strict ? store : project) + '/actions/';
    const mode = env.ARCHIVE_MODE || 'probe';
    const inputs = strict ? {...input, revision:expected, mode} : input;
    const response = await api(root + 'workflows/' + file + '.yml/dispatches', key, {ref:'main', inputs});
    const id = number(response.workflow_run_id);
    const path = root + 'runs/' + id;
    const run = await waitFor(dispatchedRunReader(path, key), r => r.status === 'completed', 200, 10000);
    assert.equal(run.id, id);
    assert.equal(run.repository.id, strict ? 1493948866 : 1415953266);
    runIdentity(run, input, 'workflow_dispatch', file, expected, strict ? dispatcher : 41898282);
    const required = [[name, 'Verify profile']];
    if (strict) required.push(['report-result','Report verdict']);
    const result = await api(path + '/attempts/1/jobs', key);
    assert.equal(result.total_count, required.length);
    jobsPassed(run, result.jobs, required);
    return !strict || mode === 'live';
  }
  await execute({validate, publish, blocked, latest, test}, mode);
}

if (import.meta.url === pathToFileURL(process.argv[1]).href) {
  main().catch(error => { console.error('CI request incomplete: ' + reason(error)); process.exitCode = 1; });
}
