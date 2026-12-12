import { execFile } from 'node:child_process';
import { promisify } from 'node:util';

const execute = promisify(execFile);

// Keep the event loop responsive to closed GitHub sockets while Docker is running.
export async function run(cmd, args, extra = {}) {
  const { stdout } = await execute(cmd, args, { encoding: 'utf8', ...extra });
  return stdout.trim();
}
