import { execFile } from 'node:child_process';
import { promisify } from 'node:util';

const execute = promisify(execFile);

// Пока Docker работает, цикл событий должен реагировать на закрытие соединений GitHub.
export async function run(cmd, args, extra = {}) {
  const { stdout } = await execute(cmd, args, { encoding: 'utf8', ...extra });
  return stdout.trim();
}
