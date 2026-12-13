import test from 'node:test';
import assert from 'node:assert/strict';
import { dispatchedRunReader, request, reason } from './request.mjs';
import { validateController, registration, controller } from './github.mjs';

const path = 'repos/owner/project/actions/runs/99';
const ok = () => Response.json({ accepted: true });
const fail = (status, headers) => new Response('private response', { status, headers });

test('only two extra GETs across all polls of one dispatched run, even after it was visible', async () => {
  const sequence = [200,404,200,404,200,404];
  const delays = [];
  const poll = dispatchedRunReader(path, 'job', async (url, options) => {
    assert.equal(url, 'https://api.github.com/' + path);
    assert.equal(options.headers.Authorization, 'Bearer job');
    assert.equal(options.method, 'GET');
    assert.equal(options.body, undefined);
    return sequence.shift() === 200 ? ok() : fail(404, {'Retry-After':'2'});
  }, async ms => delays.push(ms));
  for (let i=0; i<3; i++) assert.deepEqual(await poll(), {accepted:true});
  await assert.rejects(poll(), e => reason(e) === 'run/http-404');
  assert.deepEqual(delays, [2000,2000]);
  assert.equal(sequence.length, 0);
});

test('polling a dispatched run respects authorization, quota and long cooldowns', async () => {
  for (const response of [fail(401),fail(403),fail(404,{'retry-after':'90'}),fail(404,{'x-ratelimit-remaining':'0'})]) {
    let calls = 0;
    const poll = dispatchedRunReader(path, 'job', async () => { calls++; return response; }, assert.fail);
    await assert.rejects(poll());
    assert.equal(calls, 1);
  }
});

test('bounded GET retries wait for server hints and recover from a broken socket', async () => {
  const delays = [];
  let calls = 0;
  const result = await request(path, 'test', undefined, async (_, options) => {
    assert.equal(options.method, 'GET');
    assert.equal(options.headers.Authorization, 'Bearer test');
    assert.equal(options.redirect, 'error');
    if (++calls === 1) return fail(503, { 'Retry-After': '3' });
    if (calls === 2) throw new Error('private', { cause: { code: 'UND_ERR_SOCKET' } });
    return ok();
  }, async ms => delays.push(ms));
  assert.deepEqual(result, { accepted: true });
  assert.deepEqual(delays, [3000, 2000]);
});

test('reject permanent, malformed and exhausted reads without leaking raw data', async () => {
  for (const [factory, category, count] of [
    [() => fail(403, {'x-ratelimit-remaining':'0'}), 'quota', 1],
    [() => fail(403), 'http-403', 1],
    [() => fail(404), 'http-404', 1],
    [() => fail(429), 'throttle', 1],
    [() => fail(429, {'retry-after':'90'}), 'throttle', 1],
    [() => fail(503, {'retry-after':'invalid'}), 'http-503', 1],
    [() => fail(502), 'http-502', 3],
    [() => new Response('sensitive'), 'invalid-response', 1],
    [() => { throw new DOMException('private', 'TimeoutError'); }, 'timeout', 3],
  ]) {
    let calls = 0;
    await assert.rejects(request(path, undefined, undefined, async () => {
      calls++;
      return factory();
    }, async () => {}), e => reason(e) === 'run/' + category);
    assert.equal(calls, count);
  }
  assert.equal(reason(new Error('private')), 'unverified');
});

test('a write with a failed or lost response is never repeated', async () => {
  for (const loseResponse of [true, false]) {
    let calls = 0;
    await assert.rejects(request(path, 'key', {state:'pending'}, async (_, options) => {
      calls++;
      assert.equal(options.method, 'POST');
      if (loseResponse) throw new Error('lost', {cause:{code:'ECONNRESET'}});
      return fail(503);
    }, async () => {}));
    assert.equal(calls, 1);
  }
});

test('ordinary reads validate the controller and PR without granting archive access', async t => {
  const base = 'a'.repeat(40), head = 'b'.repeat(40);
  const input = { pr:'7', source:'1415953266', control:'42', head, base };
  const repo = {id:1415953266, full_name:'vbondarev/crypto-trading-agent'};
  const pr = {number:7,state:'open',head:{repo,ref:'other',sha:head},base:{ref:'main',repo,sha:base}};
  const run = {id:42, repository:repo, event:'pull_request_target', status:'in_progress',
    head_sha:head, head_repository:repo, pull_requests:[], run_attempt:1,
    path:'.github/workflows/controller.yml', display_title:'CI 7 1415953266 '+head+' '+base};
  const calls = [];
  t.mock.method(globalThis, 'fetch', async (url, options) => {
    calls.push(options.headers.Authorization);
    if (url.endsWith('actions/runs/42')) return Response.json(run);
    if (url.endsWith('pulls/7')) return Response.json(pr);
    return Response.json([]);
  });
  await validateController(input, 'read');
  await assert.rejects(controller(input));
  assert.equal(await controller(input, 'read'), false);
  assert.deepEqual(calls, Array(4).fill('Bearer read'));
  pr.head.sha = base;
  await assert.rejects(validateController(input, 'read'));
  assert.equal(calls.length, 6);
  await assert.rejects(registration(input, 'read'));
  assert.equal(calls.length, 7);
  pr.head.sha = head;
  run.status = 'completed';
  await assert.rejects(validateController(input, 'read'));
  assert.equal(calls.length, 8);
});
