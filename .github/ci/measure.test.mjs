import test from 'node:test';
import assert from 'node:assert/strict';
import { metrics, target } from './measure.mjs';

test('solution measurement requires exact control PR and head or trusted fallback', () => {
  const input = {pr:'12',head:'a'.repeat(40)};
  assert.equal(target('',input),'project');
  assert.equal(target('fallback',input),'solution');
  assert.equal(target('12@'+input.head,input),'solution');
  assert.equal(target('13@'+input.head,input),'project');
  assert.equal(target('12@'+'b'.repeat(40),input),'project');
  assert.throws(() => target('solution',input));
});
test('metrics contain only bounded measurements for the active profile', () => {
  const common = {image:0,source:1,restore:2,build:3,assembly:4,evidence:5};
  const ordinary = {...common,inventory:6,ordinary:7};
  const strict = {...common,integrity:6,strict:7};
  assert.deepEqual(JSON.parse(metrics(ordinary,'ordinary')),ordinary);
  assert.deepEqual(JSON.parse(metrics(strict,'live',8)),{...strict,download:8});
  for (const bad of [common,strict,{...ordinary,extra:1},...[-1,1.5,3600001,'1'].map(build=>({...ordinary,build}))])
    assert.throws(() => metrics(bad,'ordinary'));
  assert.throws(() => metrics(strict,'live'));
});

test('SDK traffic and restore are independent of timing validation',()=>{
  const values={image:50,source:1,restore:2,build:3,assembly:4,evidence:5,inventory:6,ordinary:7,
    pull:20,imagebytes:987654321,restorebytes:54321};
  assert.deepEqual(JSON.parse(metrics(values,'ordinary')),values);
  assert.throws(()=>metrics({...values,imagebytes:-1},'ordinary'));
  assert.throws(()=>metrics({...values,pull:3600001},'ordinary'));
});
