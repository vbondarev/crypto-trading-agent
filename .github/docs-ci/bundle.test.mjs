import {mkdtempSync,cpSync,writeFileSync,readFileSync,rmSync} from 'node:fs';
import {spawnSync} from 'node:child_process';
import {tmpdir} from 'node:os';
import {join,resolve} from 'node:path';
import assert from 'node:assert/strict';

const dir=mkdtempSync(join(tmpdir(),'instruction-test-'));
const path='docs/prompts/historical-research';
function reject(pattern) {
  const result=spawnSync(process.execPath,[resolve('.github/docs-ci/bundle.mjs'),'bundle.json'],{cwd:dir,encoding:'utf8'});
  assert.equal(result.status,1);
  assert.match(result.stderr,pattern);
  console.log('Expected bundle build rejection:',pattern.source);
}
try {
  cpSync(path,join(dir,path),{recursive:true});
  // Сначала обязательный корень отсутствует, затем повреждаем локальную ссылку в этом же корне.
  const source=join(dir,path,'coordinator.md');
  rmSync(source);
  reject(/ENOENT.*coordinator\.md/);
  writeFileSync(source,'[broken](broken-reference.md)\n'+readFileSync(path+'/coordinator.md','utf8'));
  reject(/ENOENT.*broken-reference\.md/);
} finally {
  rmSync(dir,{recursive:true});
}
