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
