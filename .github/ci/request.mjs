import { setTimeout as sleep } from 'node:timers/promises';

// Данные запросов, текст ответов и сообщения исключений нельзя выводить в Actions.
function operation(path) {
  if (path.includes('/statuses')) return 'statuses';
  if (path.includes('/pulls/')) return 'pr';
  if (path.includes('/rules') || path.includes('/activity')) return 'rules';
  if (path.includes('/dispatches')) return 'dispatch';
  if (path.includes('/jobs')) return 'jobs';
  if (path.includes('/actions/runs/')) return 'run';
  return 'installation';
}

const categories = new Set([
  'transport', 'timeout', 'quota', 'throttle', 'invalid-response',
  'http-401', 'http-403', 'http-404', 'http-408', 'http-500', 'http-502', 'http-503', 'http-504'
]);

class ApiFailure extends Error {
  constructor(path, category) {
    super(operation(path) + '/' + (categories.has(category) ? category : 'http-other'));
  }
}

export function reason(error) {
  return error instanceof ApiFailure ? error.message : 'unverified';
}

function delayFor(response, attempt) {
  const hint = response.headers.get('retry-after');
  const delay = hint === null ? 0 : /^\d+$/.test(hint) ? Number(hint) * 1000 : Date.parse(hint) - Date.now();
  // Если срок ожидания сервера слишком велик или неоднозначен, прекращаем попытки без досрочного повтора.
  if (!Number.isFinite(delay) || delay > 5000) return null;
  return Math.max(delay, 1000 * (2 ** attempt));
}

// Запуск может ненадолго исчезнуть из выдачи даже после успешного опроса.
// Общий лимит ожидания видимости действует при опросах одного запуска, отдельно для каждой операции записи.
export function dispatchedRunReader(path, token, send = fetch, pause = sleep) {
  const visibility = { remaining: 2 };
  return () => perform(path, token, undefined, send, pause, visibility);
}

export function request(path, token, body, send = fetch, pause = sleep) {
  return perform(path, token, body, send, pause);
}

async function perform(path, token, body, send, pause, visibility) {
  const headers = { Accept: 'application/vnd.github+json', 'X-GitHub-Api-Version': '2026-03-10' };
  if (token) headers.Authorization = 'Bearer ' + token;
  const read = body === undefined;
  const options = { headers, method: read ? 'GET' : 'POST', body: JSON.stringify(body), redirect: 'error' };
  for (let attempt = 0; ; attempt++) {
    const canRetry = read && attempt < 2;
    let response;
    const signal = AbortSignal.timeout(20000);
    try {
      response = await send('https://api.github.com/' + path, { ...options, signal });
      if (response.ok) return await response.json();
    } catch (error) {
      if (error instanceof SyntaxError) throw new ApiFailure(path, 'invalid-response');
      const code = error.cause?.code;
      const transient = signal.aborted || error.name === 'TimeoutError' ||
        ['ECONNRESET','EAI_AGAIN','ETIMEDOUT','UND_ERR_SOCKET','UND_ERR_CONNECT_TIMEOUT'].includes(code);
      const failure = new ApiFailure(path, signal.aborted || error.name === 'TimeoutError' ? 'timeout' : 'transport');
      if (!canRetry || !transient) throw failure;
      console.warn('Retrying read: ' + reason(failure));
      await pause(1000 * (2 ** attempt));
      continue;
    }
    await response.body?.cancel().catch(() => {});
    const status = response.status;
    if (response.headers.get('x-ratelimit-remaining') === '0') throw new ApiFailure(path, 'quota');
    const hint = response.headers.has('retry-after');
    const throttled = status === 429 || (status === 403 && hint);
    const failure = new ApiFailure(path, throttled ? 'throttle' : 'http-' + status);
    const delay = delayFor(response, attempt);
    const missingRun = status === 404 && visibility?.remaining > 0;
    if (!canRetry || delay === null || !(missingRun || [408,500,502,503,504].includes(status) || (throttled && hint))) {
      throw failure;
    }
    if (missingRun) visibility.remaining--;
    console.warn('Retrying read: ' + reason(failure));
    await pause(delay);
  }
}
