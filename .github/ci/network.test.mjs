import test from 'node:test';
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

test('publisher uses the reviewed counter without checking out source', () => {
  const script = readFileSync('.github/ci/network.awk','utf8').trim().replaceAll('\r','');
  const job = readFileSync('.github/workflows/sdk-publish.yml','utf8').replaceAll('\r','');
  assert(!job.includes('actions/checkout'));
  assert.equal(job.split("<<'AWK'\n")[1].split('\n          AWK\n')[0].replace(/^          /gm,''), script);
});

test('measure both directions on the same unique default route or return unavailable', t => {
  const gitAwk = join(process.env.ProgramFiles ?? '', 'Git', 'usr', 'bin', 'awk.exe');
  const awk = process.platform === 'win32' && existsSync(gitAwk) ? gitAwk : 'awk';
  const dir = mkdtempSync(join(tmpdir(),'counter-'));
  t.after(() => rmSync(dir,{recursive:true,force:true}));
  const route=join(dir,'route'), dev=join(dir,'dev');
  const sample=(before='', routes=['eth0'], row='eth0:120 1 0 0 0 0 0 0 210 1 0 0 0 0 0 0')=>{
    writeFileSync(route,routes.map(n=>n+' 00000000 0 0003 0 0 0 00000000\n').join(''));
    writeFileSync(dev,'en1: 500 1 0 0 0 0 0 0 600 1 0 0 0 0 0 0\n '+row+'\n');
    return execFileSync(awk,['-v','before='+before,'-f','.github/ci/network.awk',route,dev],{encoding:'utf8'}).trim();
  };
  assert.equal(sample(),'eth0:120:210');
  assert.equal(sample('eth0:100:200'),'30');
  assert.equal(sample('eth0:120:210'),'0');
  assert.equal(sample('', ['en1']), 'en1:500:600');
  assert.equal(sample('en1:490:590', ['en1']), '20');
  assert.equal(sample('eth0:1:2', ['eth0'], 'eth0: 4294967296 1 0 0 0 0 0 0 91 1 0 0 0 0 0 0'), '4294967384');
  for(const args of [['eth0:121:0'],['eth0:0:211'],['unavailable'],['eth0:1:2',['en1']],
    ['',[]],['',['eth0','en1']],['',['eth0'],'eth0: 12'],['',['absent']]]) {
    assert.equal(sample(...args),'unavailable');
  }
});
