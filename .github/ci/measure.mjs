import { execFileSync } from 'node:child_process';
import assert from 'node:assert/strict';

export function target(setting, input) {
  if (!setting) return 'project';
  if (setting === 'fallback') return 'solution';
  assert(/^[1-9]\d*@[a-f0-9]{40}$/.test(setting));
  return setting === input.pr + '@' + input.head ? 'solution' : 'project';
}

export function metrics(values, mode, download) {
  const keys = ['image','source','restore','build','assembly','evidence',
    ...(mode === 'live' ? ['integrity','strict'] : ['inventory','ordinary'])];
  for (const key of ['pull','imagebytes','restorebytes']) if (Object.hasOwn(values,key)) keys.push(key);
  assert.deepEqual(Object.keys(values).sort(), keys.sort());
  const result = mode === 'live' ? {...values, download} : values;
  for (const [k,n] of Object.entries(result)) {
    assert(Number.isSafeInteger(n) && n >= 0 && n <= (k.endsWith('bytes') ? 1e11 : 3600000));
  }
  return JSON.stringify(result);
}

export function networkBytes(before = '') {
  try {
    return execFileSync('awk', ['-v', 'before='+before, '-f', '.github/ci/network.awk',
      '/proc/net/route', '/proc/net/dev'], {
      env:{PATH:process.env.PATH}, encoding:'utf8', stdio:['ignore','pipe','ignore']
    }).trim();
  } catch { return 'unavailable'; }
}
