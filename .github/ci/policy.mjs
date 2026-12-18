import assert from 'node:assert/strict';

export const project = 'vbondarev/crypto-trading-agent';
export const store = project + '-references';
export const owner = 3437698;
export const issuer = 368359774;
export const dispatcher = 368358457;
export const contexts = ['dotnet-tests', 'references/strict'];
export const primary = 'refs/heads/main';
export function failureStage(output) {
  const stages = ['image','source','inventory','restore','build','assembly','probe','integrity','strict','ordinary','evidence'];
  return stages.find(stage => output === 'failed:' + stage + '\n' || output === 'failed:' + stage + '\r\n') ?? 'runner';
}
export const runUrl = id => 'https://github.com/' + project + '/actions/runs/' + id;

export function number(value) {
  assert(/^[1-9]\d*$/.test(String(value)) && Number.isSafeInteger(Number(value)));
  return Number(value);
}

export function sha(value) {
  assert.equal(typeof value, 'string');
  assert.match(value, /^[0-9a-f]{40}$/);
  return value;
}

// Список исключений видит только администратор. Фиксируем версию, проверенную с правами владельца.
export function ownerRule(rule, pin) {
  return rule.enforcement === 'active' && rule.target === 'branch' &&
    pin === number(rule.id) + '@' + new Date(rule.updated_at).toISOString();
}

export function archiveMode(mode, approval, revision, actual) {
  assert.equal(sha(revision), actual);
  if (mode === 'live') assert.equal(approval, 'v1.0@' + revision);
  else assert(['probe', 'error', 'cancel'].includes(mode));
  return mode;
}

export function pair(pr, inputs) {
  assert.equal(pr.state, 'open');
  assert.equal(pr.base.repo.id, 1415953266);
  assert.equal(pr.base.repo.full_name, project);
  assert.equal(pr.base.ref, 'main');
  assert.equal(pr.number, number(inputs.pr));
  assert.equal(pr.head.repo.id, number(inputs.source));
  assert.equal(pr.head.sha, sha(inputs.head));
  assert.equal(pr.base.sha, sha(inputs.base));
}

// Приглашение и авторство коммита не дают оснований для доверия. Только владелец
// подтверждает скрытый список исключений отдельно для каждого репозитория.
export function binding(ref, config) {
  const match = /^codex\/(?:(\d+)\/)?[\w.-]+$/.exec(ref);
  if (!match) return;
  const actor = match[1] ? number(match[1]) : owner;
  if (match[1] && actor === owner) return;
  const seen = new Set();
  const entries = new Map();
  for (const entry of config.split(',')) {
    const [, id, pin, rule, date] = /^(\d+):((\d+)@(.+))$/.exec(entry) ?? [];
    assert.equal(new Date(date).toISOString(), date);
    assert(!entries.has(number(id)) && !seen.has(number(rule)));
    entries.set(number(id), { actor:number(id), rule:number(rule), pin, date });
    seen.add(number(rule));
  }
  return entries.get(actor);
}

function safePath(file) {
  if (file.previous_filename || typeof file.filename !== 'string') return false;
  return /^(README\.md|ROADMAP\.md|docs\/[\w./-]+\.md|src\/Simulator\.Core\/[\w./-]+\.cs)$/.test(file.filename)
    && !file.filename.split('/').some(part => ['', '.', '..'].includes(part));
}

export function automatic(pr, activity, files, grant, started) {
  // GitHub возвращает новые записи первыми. Не ищем подходящего отправителя среди старых записей.
  const [last, previous] = activity;
  const time = Date.parse(last?.timestamp);
  if (!grant || pr.head.repo.id !== 1415953266 || pr.head.repo.full_name !== project ||
      !['branch_creation','push','force_push'].includes(last?.activity_type) ||
      last.actor?.id !== grant.actor || last.ref !== 'refs/heads/' + pr.head.ref ||
      last.after !== pr.head.sha || !(time > Date.parse(grant.date) && time <= Date.parse(started)) ||
      (previous && !(time > Date.parse(previous.timestamp))) ||
      !files.length || files.length !== pr.changed_files || !files.every(safePath)) return false;
  return 'auto ' + number(last.id) + ' ' + grant.actor + ':' + grant.pin;
}

export function controllerSource(input, env, checkout) {
  const base = sha(input.base);
  assert.equal(env.GITHUB_REF, primary);
  assert.equal(env.GITHUB_SHA, base);
  assert.equal(env.GITHUB_WORKFLOW_SHA, base);
  assert.equal(checkout, base);
}

export function runIdentity(run, input, event, file, revision, actor) {
  assert.equal(run.status === 'in_progress' || run.status === 'completed', true);
  assert.equal(run.run_attempt, 1);
  assert.equal(run.event, event);
  if (event === 'pull_request_target') {
    // Запись Actions REST описывает вершину PR независимо от доверенной рабочей копии.
    assert.equal(file, 'controller');
    assert.equal(revision, sha(input.base));
    assert.equal(run.head_sha, sha(input.head));
    assert.equal(run.head_repository.id, number(input.source));
    // У запусков из форков может отсутствовать связь с PR. Контроллер и оба исполнителя
    // также проверяют название запуска и текущее состояние PR через API с авторизацией.
    assert(Array.isArray(run.pull_requests));
    if (run.pull_requests.length) {
      const links = run.pull_requests.filter(p => p.number === number(input.pr));
      assert.equal(links.length, 1);
      const link = links[0];
      assert.equal(link.head.repo.id, number(input.source));
      assert.equal(link.head.sha, input.head);
      assert.equal(link.base.repo.id, 1415953266);
      assert.equal(link.base.ref, 'main');
      assert.equal(link.base.sha, revision);
    }
  } else {
    assert.equal(event, 'workflow_dispatch');
    assert.equal(run.head_sha, sha(revision));
    assert.equal(run.head_branch, 'main');
  }
  assert.equal(run.path, '.github/workflows/' + file + '.yml');
  assert.equal(run.display_title, file === 'controller' ? title(input) : title(input) + ' ' + number(input.control));
  if (actor) {
    assert.equal(run.actor.id, actor);
    assert.equal(run.triggering_actor.id, actor);
  }
}

export function title(input) {
  return ['CI', number(input.pr), number(input.source), sha(input.head), sha(input.base)].join(' ');
}

export function pending(statuses, context, input) {
  const item = statuses.find(s => s.context.toLowerCase() === context);
  assert.equal(item.context, context);
  assert.equal(item.creator.id, issuer);
  assert.equal(item.state, 'pending');
  assert.equal(item.target_url, runUrl(input.control));
  return item.id;
}

export function protection(rules, pr, app, required) {
  assert.equal(pr.mergeable, true);
  const checks = rules.filter(r => r.type === 'required_status_checks');
  if (!required && checks.length === 0) return;
  assert.equal(pr.mergeable_state, 'blocked');
  for (const context of contexts) {
    assert(checks.some(r => r.parameters.strict_required_status_checks_policy &&
      r.parameters.required_status_checks.some(s => s.context === context && s.integration_id === number(app))));
  }
}

export function jobsPassed(run, jobs, expected) {
  assert.equal(run.conclusion, 'success');
  assert.equal(run.status, 'completed');
  assert.equal(run.run_attempt, 1);
  assert.equal(jobs.length, expected.length);
  for (const [name, step] of expected) {
    const job = jobs.find(j => j.name === name);
    assert.equal(job.run_id, run.id);
    assert.equal(job.run_attempt, 1);
    assert.equal(job.head_sha, run.head_sha);
    assert.equal(job.conclusion, 'success');
    assert(job.steps.some(s => s.name === step && s.conclusion === 'success'));
    assert(job.steps.every(s => s.conclusion === 'success'));
  }
}
