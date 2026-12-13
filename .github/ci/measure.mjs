import { readFileSync } from 'node:fs';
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
  assert.deepEqual(Object.keys(values).sort(), keys.sort());
  const result = mode === 'live' ? {...values, download} : values;
  for (const n of Object.values(result)) assert(Number.isSafeInteger(n) && n >= 0 && n <= 3600000);
  return JSON.stringify(result);
}

export function networkBytes() {
  try {
    const rows=readFileSync('/proc/net/dev','utf8').split('\n').filter(row=>/^\s*(eth|en)[^:]*:/.test(row));
    assert(rows.length);
    return rows.reduce((sum,row)=>{
      const fields=row.split(':')[1].trim().split(/\s+/);
      return sum+Number(fields[0])+Number(fields[8]);
    },0);
  } catch { return NaN; }
}
