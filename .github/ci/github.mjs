import assert from 'node:assert/strict';
import { sign } from 'node:crypto';
import { setTimeout as sleep } from 'node:timers/promises';
import { project, store, number, owner, automatic, pair, runIdentity, contexts, pending } from './policy.mjs';

export async function api(path, token, body) {
  const headers = { Accept: 'application/vnd.github+json', 'X-GitHub-Api-Version': '2026-03-10' };
  if (token) headers.Authorization = 'Bearer ' + token;
  const response = await fetch('https://api.github.com/' + path, {
    headers, method: body ? 'POST' : 'GET', body: JSON.stringify(body), redirect: 'error',
    signal: AbortSignal.timeout(20000)
  });
  if (!response.ok) throw new Error('API ' + response.status);
  return response.json();
}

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

export const publicApi = (path, token) => api('repos/' + project + '/' + path, token);

export async function current(input, token) {
  const pr = await publicApi('pulls/' + number(input.pr), token);
  pair(pr, input);
  return pr;
}

export async function trustedPush(pr, token) {
  if (pr.head.repo.id !== 1415953266 || !/^codex\/[\w.-]+$/.test(pr.head.ref)) return false;
  try {
    const ref = encodeURIComponent(pr.head.ref);
    const get = path => publicApi(path, token);
    const rules = await get('rules/branches/' + ref);
    // Signed-off ruleset must restrict creation and updates, including forced pushes.
    const expected = number(process.env.OWNER_RULESET);
    const restricted = ['creation', 'update'].every(type =>
      rules.some(r => r.type === type && r.ruleset_id === expected));
    if (!restricted) return false;
    const rule = await get('rulesets/' + expected);
    if (rule.enforcement !== 'active' || rule.bypass_actors?.length !== 1 ||
        rule.bypass_actors[0].actor_type !== 'RepositoryRole' || rule.bypass_actors[0].actor_id !== 5 ||
        rule.bypass_actors[0].bypass_mode !== 'always') return false;
    return automatic(pr, await get('activity?per_page=100&ref=refs%2Fheads%2F' + ref),
      await get('pulls/' + pr.number + '/files?per_page=100'), true);
  } catch { return false; }
}

export async function controller(input, token) {
  const run = await publicApi('actions/runs/' + number(input.control), token);
  assert.equal(run.id, number(input.control));
  assert.equal(run.repository.id, 1415953266);
  assert.equal(run.status, 'in_progress');
  assert(['workflow_dispatch','pull_request_target'].includes(run.event));
  const manual = run.event === 'workflow_dispatch';
  runIdentity(run, input, run.event, 'controller', input.base, manual ? owner : undefined);
  const pr = await current(input, token);
  return manual || await trustedPush(pr, token);
}

export async function registration(input, token) {
  const statuses = await publicApi('commits/' + input.head + '/statuses?per_page=100', token);
  return contexts.map(context => pending(statuses, context, input));
}

export async function waitFor(read, done, attempts, delay = 5000) {
  for (let i = 0; i < attempts; i++) {
    const value = await read();
    if (done(value)) return value;
    if (i + 1 < attempts) await sleep(delay);
  }
  throw new Error('Timeout');
}
