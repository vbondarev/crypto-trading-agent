import { parseBuild } from './sdk.mjs';
import assert from 'node:assert/strict';
import { sign } from 'node:crypto';
import { setTimeout as sleep } from 'node:timers/promises';
import { project, store, number, owner, ownerRule, binding, automatic, pair, runIdentity, contexts, pending } from './policy.mjs';
import { request as api, reason } from './request.mjs';

export { api };

export async function installation(kind) {
  const dispatch = kind === 'DISPATCH';
  const id = dispatch ? 192182734 : 192184277;
  const repo = dispatch ? store : project;
  const grant = dispatch ? 'actions' : 'statuses';
  const encode = obj => Buffer.from(JSON.stringify(obj)).toString('base64url');
  const now = Math.floor(Date.now() / 1000);
  const claims = encode({alg:'RS256',typ:'JWT'}) + '.' +
    encode({iat:now - 60, exp:now + 480, iss:number(process.env[kind + '_ID'])});
  const jwt = claims + '.' + sign('RSA-SHA256', Buffer.from(claims), process.env[kind + '_KEY']).toString('base64url');
  const path = 'app/installations/' + id;
  const info = await api(path, jwt);
  assert.equal(info.account.id, owner);
  assert.equal(info.repository_selection, 'selected');
  assert.equal(info.suspended_at, null);
  assert.deepEqual(info.permissions, {metadata:'read', [grant]:'write'});
  const {token} = await api(path + '/access_tokens', jwt, { permissions: { [grant]: 'write' } });
  const access = await api('installation/repositories', token);
  assert.equal(access.total_count, 1);
  assert.equal(access.repositories[0].full_name, repo);
  return token;
}

export async function publicApi(path, token) {
  assert(token?.trim());
  return api('repos/' + project + '/' + path, token);
}

export async function current(input, token) {
  const pr = await publicApi('pulls/' + number(input.pr), token);
  pair(pr, input);
  return pr;
}

export async function trustedPush(pr, token, started) {
  if (pr.head.repo.id !== 1415953266) return false;
  try {
    const grant = binding(pr.head.ref, process.env.OWNER_RULESET);
    if (!grant) return false;
    const ref = encodeURIComponent(pr.head.ref);
    const get = path => publicApi(path, token);
    const rules = await get('rules/branches/' + ref);
    if (!['creation','update','deletion'].every(type =>
      rules.some(r => r.type === type && r.ruleset_id === grant.rule))) return false;
    const rule = await get('rulesets/' + grant.rule);
    if (!ownerRule(rule, grant.pin)) return false;
    const activity = await get('activity?per_page=100&direction=desc&ref=refs%2Fheads%2F' + ref);
    const files = [];
    if (!Number.isInteger(pr.changed_files) || pr.changed_files > 3000) return false;
    for (let page = 1; files.length < pr.changed_files; page++) {
      const batch = await get('pulls/' + pr.number + '/files?per_page=100&page=' + page);
      if (batch.length !== Math.min(100, pr.changed_files - files.length)) return false;
      files.push(...batch);
    }
    if (new Set(files.map(f => f.filename)).size !== files.length) return false;
    return automatic(pr, activity, files, grant, started);
  } catch (error) {
    console.warn('Automatic admission denied: ' + reason(error));
    return false;
  }
}

export async function validateController(input, token, step = () => {}) {
  step('run');
  const run = await publicApi('actions/runs/' + number(input.control), token);
  step('run-identity');
  assert.equal(run.id, number(input.control));
  assert.equal(run.repository.id, 1415953266);
  assert.equal(run.status, 'in_progress');
  assert(['workflow_dispatch','pull_request_target'].includes(run.event));
  const manual = run.event === 'workflow_dispatch';
  runIdentity(run, input, run.event, 'controller', input.base, manual ? owner : undefined);
  step('pr-pair');
  const pr = await current(input, token);
  return { manual, pr, started:run.created_at };
}

export async function controller(input, token, step = () => {}) {
  const { manual, pr, started } = await validateController(input, token, step);
  step('archive-access');
  return manual ? 'manual' : await trustedPush(pr, token, started);
}

export async function registration(input, token, evidence, expectedBuild) {
  const statuses = await publicApi('commits/' + input.head + '/statuses?per_page=100', token);
  const ids = contexts.map(context => pending(statuses, context, input));
  if (evidence) assert.equal(statuses.find(s => s.id === ids[1]).description, evidence);
  const build = statuses.find(s => s.id === ids[0]).description;
  if (expectedBuild !== 'invalid') parseBuild(build);
  if (expectedBuild) assert.equal(build, expectedBuild);
  return {ids, build};
}

export async function waitFor(read, done, attempts, delay = 5000) {
  for (let i = 0; i < attempts; i++) {
    const value = await read();
    if (done(value)) return value;
    if (i + 1 < attempts) await sleep(delay);
  }
  throw new Error('Timeout');
}
