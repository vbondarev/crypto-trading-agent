const {chromium} = require('playwright-core');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const {execFileSync} = require('node:child_process');
execFileSync('pwsh',['-NoProfile','-File','.github/landing/ready.ps1','-Mode','TestCheck']);
process.env.LANDING_PORT = process.env.RESEARCH_PORT;
process.env.POSTGRES_PORT = process.env.RESEARCH_DB_PORT;
process.env.COMPOSE_FILE = 'compose.yaml';
process.env.COMPOSE_ENV_FILES = 'landing.env';
const step = Number(process.argv[2]);
function checkSettings() {
  const {spawnSync} = require('node:child_process');
  const execute = (mode, settings, overrides = {}) => {
    const env={RESEARCH_SETTINGS:'/tmp/check-settings.json',RESEARCH_LOGS:'/tmp/verify-logs',...overrides};
    const [service,assembly] = ({
      import:['importer','Importer'], migrate:['migrate','Migrator'], coordinator:['coordinator','Coordinator']
    })[mode[0]] ?? ['web','WebApi'];
    const args = ['compose','run','--rm','--no-deps','-T','--entrypoint','sh',
      ...Object.entries(env).flatMap(([k,v])=>['-e',k+'='+v]),service,'-ec',
      'cat > /tmp/check-settings.json && exec dotnet Simulator.'+assembly+'.dll'];
    return spawnSync('docker',args,{input:JSON.stringify(settings),encoding:'utf8',timeout:15000});
  };
  const rejects = (field,settings,mode=[],overrides={}) => {
    const result=execute(mode,settings,overrides);
    assert.equal(result.status,1);
    assert(result.stderr.includes(field));
    assert(!(result.stdout + result.stderr).includes('PRIVATE-MARKER'));
    if (field.startsWith('Postgres:') && mode[0] !== 'migrate') {
      assert.equal(result.stdout.match(/ServiceFailed/g)?.length, 1);
    }
  };
  rejects('RESEARCH_SETTINGS',{},[],{RESEARCH_SETTINGS:'/app/wwwroot/PRIVATE-MARKER.json'});
  rejects('Postgres:Port',{Postgres:{Port:'PRIVATE-MARKER'}},['import']);
  rejects('Postgres:Application:SecretFile',{Postgres:{Application:{SecretFile:'/tmp/PRIVATE-MARKER'}}});
  rejects('Postgres:Port',{},['import'],{Postgres__Port:'65536'});
  rejects('Postgres:Port',{},[],{Postgres__Port:'0'});
  rejects('Postgres:Application:SecretFile',{},['import'],{Postgres__Application__SecretFile:'/tmp/PRIVATE-MARKER'});
  rejects('Postgres:Migrations:SecretFile',{Postgres:{Migrations:{SecretFile:''}}},['migrate']);
  rejects('Postgres:Port',{Postgres:{Port:'PRIVATE-MARKER'}},['migrate']);
  const database=JSON.parse(compose('exec','-T','web','cat','/app/appsettings.json')).Postgres;
  assert.deepEqual(database,{Host:'db',Port:5432,Database:'research'});
  rejects('Coordinator:Address',{Coordinator:{Address:'https://example.invalid'}});
  rejects('Codex:McpAddress',{Codex:{McpAddress:'https://example.invalid:8081'}},['coordinator'],{CODEX_SIMULATION:'1'});
  rejects('ResearchWorker:PollMilliseconds',{ResearchWorker:{PollMilliseconds:0}});
  rejects('ResearchWorker:PollMilliseconds',{},[],{ResearchWorker__PollMilliseconds:'PRIVATE-MARKER'});
  for (const command of ['coordinator','migrate','import']) {
    const old=spawnSync('docker',['compose','run','--rm','--no-deps','-T','web',command],
      {encoding:'utf8',timeout:15000});
    assert.equal(old.status,1);
    assert.match(old.stderr,/отдельное приложение/);
    assert.doesNotMatch(old.stdout,/ServiceStarted|Warmup/);
  }
  const malformed=spawnSync('docker',['compose','run','--rm','--no-deps','-T','-e','RESEARCH_LOGS=/tmp/verify-logs','importer'],{input:'null\n',encoding:'utf8',timeout:15000});
  assert.equal(malformed.status,1);
  assert.match(malformed.stderr,/InvalidDataException/);
  assert(!malformed.stderr.includes('appsettings.json'));
  assert.equal(malformed.stdout.match(/ServiceFailed/g)?.length,1);
  rejects('RESEARCH_LOGS',{},['import'],{RESEARCH_LOGS:'/app/appsettings.json'});
  for(const outputTemplate of ['{TraceIdBad} {OriginalTraceIdBad} {ResearchIdBad} {MessageBad}',
    '{{TraceId}} {OriginalTraceId} {ResearchId} {Message}', '{TraceId} {OriginalTraceId} {ResearchId} {Message} {NewLine}']){
    rejects('Serilog:WriteTo:Research',{Serilog:{WriteTo:{Research:{Args:{outputTemplate}}}}},['import']);
  }
  // Пустой импорт не обращается к рабочей базе и не требует настроек координатора.
  const valid=execute(['import'],{RESEARCH_DEBUG:false,Codex:{McpAddress:'invalid'},Kestrel:{Endpoints:{Probe:{Url:'invalid'}}}},
    {Serilog__MinimumLevel:'Debug', RESEARCH_HOME:'/tmp/verify-import'});
  assert.equal(valid.status,0);
  assert.match(valid.stdout,/ Debug importer .* LoggingConfigured /);
}

const origin = 'http://127.0.0.1:' + process.env.RESEARCH_PORT;
const url = origin + '/api/v1/research';
const file = 'evidence/run.json';
const rawFetch=globalThis.fetch;
let cookie;
async function login() {
  assert.equal(process.env.CODEX_SIMULATION,'1');
  const headers={'X-Research-Auth':'1',Origin:origin};
  for(const action of ['begin','poll']) {
    const response=await rawFetch(origin+'/api/v1/auth/'+action,{method:'POST',headers});
    assert.equal(response.status,200);
    if(action==='begin')headers['X-Research-Attempt']=(await response.json()).attempt;
    const part=response.headers.get('set-cookie').split(';')[0];
    headers.Cookie=action==='begin'?part:headers.Cookie+'; '+part;
  }
  cookie=headers.Cookie;
}
async function fetch(address,options={}) {
  if(!address.startsWith(url))return rawFetch(address,options);
  if(!cookie)await login();
  const send=()=>rawFetch(address,{...options,headers:{...options.headers,Cookie:cookie+'; session=PRIVATE-MARKER'}});
  let response=await send();
  if(response.status===401){await login();response=await send()}
  return response;
}
const form = {symbol:'SOLUSDT',side:'LONG',start:'2024-01-01T00:00+03:00',end:'2024-01-01T00:01+03:00',
  margin:'Cross',deposit:50,capital:500,leverage:5,reinvest:50,gain:10,loss:10,sensitivity:20};
const sleep = n => new Promise(resolve=>setTimeout(resolve,n));
const compose = (...args) => execFileSync('docker',['compose',...args],{encoding:'utf8',maxBuffer:16*1024*1024});
const query = input => execFileSync('docker',['compose','exec','-T','db','psql','-XAtq',
  '-v','ON_ERROR_STOP=1','-U','research_owner','-d','research'],{input,encoding:'utf8'});
// Возобновляем ровно остановленный контейнер. Compose start заново запускает
// мигратор и зависимости даже при проверке обрыва связи только с координатором.
function resume(service) {
  const id=compose('ps','-a','-q',service).trim();
  assert.match(id,/^[a-f0-9]{12,64}$/);
  execFileSync('docker',['start',id]);
  if(service==='coordinator') {
    execFileSync('docker',['exec',id,'bash','-ec',
      'for i in {1..100}; do if (exec 3<>/dev/tcp/localhost/8080; printf "GET /health HTTP/1.0\\r\\n\\r\\n" >&3; head -1 <&3 | grep -q 200) 2>/dev/null; then exit 0; fi; sleep 0.2; done; exit 1']);
  }
}
const logFile = service=>compose('exec','-T',service,'bash','-ec','cat /data/logs/*.log');
function journal(service,run) {
  const before=logFile(service);
  const output=compose('logs','--no-color','--no-log-prefix',service);
  const file=logFile(service);
  const lines=text=>text.split(/\r?\n/).filter(line=>line.includes(' ResearchId='+run.id+' ') ||
    line.includes(' OriginalTraceId='+run.originalTraceId+' '));
  for (const text of [output,file]) {
    assert(!text.includes('PRIVATE-MARKER') && !text.includes('\x1b'));
    assert(!run.session || !text.includes(run.session));
  }
  const rows=lines(output);
  assert(rows.length>0);
  assert.equal(new Set(rows).size,rows.length);
  const saved=lines(file);
  assert.equal(new Set(saved).size,saved.length);
  // Чтение может совпасть с опросом. Читаем файл до и после снимка консоли.
  for (const line of lines(before)) assert(rows.includes(line));
  for (const line of rows) {
    assert(line.includes(' OriginalTraceId='+run.originalTraceId+' '));
    if (!line.includes(' RequestReceived ') || !line.includes(' Method=POST Route=api/v1/research Status='))
      assert(line.includes(' ResearchId='+run.id+' '));
    assert(/ TraceId=[a-f0-9]{32} SpanId=[a-f0-9]{16} /.test(line));
    assert(saved.includes(line));
  }
  return rows;
}
async function recreatePair() {
  assert.equal(process.env.CODEX_SIMULATION,'1');
  assert(/^pair-[a-f0-9-]{36}$/.test(process.env.COMPOSE_PROJECT_NAME) || ['research-ci','research195tests','research207tests','research197-check'].includes(process.env.COMPOSE_PROJECT_NAME));
  const snapshots=['web','coordinator'].map(service=>[service,logFile(service)]);
  compose('up','-d','--force-recreate','--no-build','--pull','never');
  for (let i=0;i<60;i++) {
    if (await fetch(origin+'/health').then(r=>r.ok).catch(()=>false)) break;
    await sleep(500);
  }
  for (const [service,old] of snapshots) {
    const current=logFile(service);
    assert(current.startsWith(old));
    assert(current.slice(old.length).includes(' ServiceStarted '));
  }
}
function scenario(name) {
  compose('exec','-T','coordinator','sh','-c','echo '+name+' > /tmp/scenario');
}
async function submit(key=crypto.randomUUID(),body=form,code=202) {
  const r = await fetch(url,{method:'POST',headers:{'Content-Type':'application/json','Idempotency-Key':key},body:JSON.stringify(body)});
  assert.equal(r.status,code);
  return r.json();
}
const overview = async () => (await fetch(url)).json();
async function wait(predicate) {
  for (let i=0;i<120;i++) {
    const {current}=await overview();
    if (predicate(current)) return current;
    await sleep(250);
  }
  throw Error('Timed out at step '+step);
}
async function stop() {
  const {current}=await overview();
  const cancel = ()=>fetch(url+'/'+current.id+'/cancel',{method:'POST'});
  for(const response of await Promise.all([cancel(),cancel()])) assert(response.ok);
  await wait(r=>r.state==='Отменено' && !r.active);
}
function mcp(run,tool,generation) {
  const body=JSON.stringify({jsonrpc:'2.0',id:1,method:'tools/call',params:{name:tool,arguments:{}}});
  return compose('exec','-T','web','bash','-c',
    `exec 3<>/dev/tcp/localhost/8081; printf 'POST /mcp/${run.id}/${generation}/${run.session} HTTP/1.1\\r\\nHost: web\\r\\nContent-Type: application/json\\r\\nContent-Length: ${body.length}\\r\\nConnection: close\\r\\n\\r\\n${body}' >&3; cat <&3`);
}
async function withBrowser(test) {
  const browser=await chromium.launch({channel:'chrome',headless:true});
  try { await test(browser); } finally { await browser.close(); }
}
async function open(browser,width=1120,height=790,fixture=null,deviceScaleFactor=1) {
  const page=await browser.newPage({deviceScaleFactor,viewport:{width,height},locale:'ru-RU',timezoneId:'Europe/Moscow'});
  const frames=[], errors=[];
  let replay;
  page.on('pageerror',e=>errors.push(e.message));
  page.on('websocket',s=>s.on('framereceived',event=>{
    for(const raw of String(event.payload).split('\x1e').filter(Boolean)) {
      const frame=JSON.parse(raw);
      if(frame.target==='snapshot') frames.push(frame.arguments[0]);
    }
  }));
  if(fixture){
    await page.route('**/api/v1/research',route=>route.fulfill({json:fixture}));
    await page.routeWebSocket('**/updates',socket=>{
      replay=run=>socket.send(JSON.stringify({type:1,target:'snapshot',arguments:[run]})+'\x1e');
    });
  }
  await login();
  await page.context().addCookies(cookie.split('; ').map(part=>{
    const [name,value]=part.split('=');
    return {name,value,url:origin,httpOnly:true,sameSite:'Strict'};
  }));
  await page.goto(origin);
  await page.waitForSelector('.tabs2');
  await page.waitForFunction(()=>document.querySelector('#progress-output').textContent.length>0);
  assert.deepEqual(errors,[]);
  return {page,frames,replay};
}
const submitButton='#sol-setup button[type=submit]';
async function fixtureDatabase(mode, rows=[]) {
  assert.equal(process.env.CODEX_SIMULATION,'1');
  assert(/^pair-[a-f0-9-]{36}$/.test(process.env.COMPOSE_PROJECT_NAME) || ['research-ci','research195tests','research207tests'].includes(process.env.COMPOSE_PROJECT_NAME));
  const path=require('node:path');
  assert(['history','archive','incompatible','obsolete'].includes(mode));
  const project=process.env.COMPOSE_PROJECT_NAME;
  const network=project+'_default';
  const dir=process.env.LANDING_FIXTURE_DIR;
  const secret=process.env.POSTGRES_OWNER_FILE;
  assert(path.isAbsolute(dir) && fs.statSync(path.join(dir,'Simulator.Postgres.Tests.dll')).isFile());
  assert(path.isAbsolute(secret) && path.basename(secret)==='OWNER' &&
    path.basename(path.dirname(secret)).startsWith('landing-test-'));
  assert(![dir,secret].some(value=>value.includes(',')));
  const execute=require('node:util').promisify(require('node:child_process').execFile);
  const docker=args=>execute('docker',args,{timeout:90000});
  const inspect=async service=>{
    const id=compose('ps','-q',service).trim();
    assert(/^[a-f0-9]{12,64}$/.test(id));
    const [container]=JSON.parse((await docker(['inspect',id])).stdout);
    assert.equal(container.Config.Labels['com.docker.compose.project'],project);
    assert.equal(container.Config.Labels['com.docker.compose.service'],service);
    assert(container.State.Running && container.NetworkSettings.Networks[network]);
    return container;
  };
  const web=await inspect('web');
  const db=await inspect('db');
  assert(db.Mounts.some(m=>m.Destination==='/var/lib/postgresql/data' && m.Name===project+'_pgdata'));
  const bindings=db.NetworkSettings.Ports['5432/tcp'];
  assert.equal(bindings?.length,1);
  assert.equal(bindings[0].HostIp,'127.0.0.1');
  assert.equal(bindings[0].HostPort,process.env.RESEARCH_DB_PORT);
  assert.equal(fs.realpathSync(secret),path.resolve(secret));
  const app=path.join(dir,'Simulator.Postgres.Tests.dll');
  assert.equal(fs.realpathSync(app),path.resolve(app));
  try {
    await docker(['stop',web.Id]);
    // The .NET harness accepts only this test cluster's loopback port and
    // ephemeral owner projection. No application settings or database URL.
    const env={COMPOSE_PROJECT_NAME:project,CODEX_SIMULATION:'1',
      RESEARCH_DB_PORT:bindings[0].HostPort,POSTGRES_OWNER_FILE:secret,DOTNET_EnableDiagnostics:'0'};
    for(const key of ['PATH','SystemRoot','TEMP','TMP','TMPDIR','DOTNET_ROOT','HOME']) {
      if(process.env[key]) env[key]=process.env[key];
    }
    const task=execute('dotnet',[app,'--landing-fixture',mode],{cwd:dir,env,timeout:90000});
    await Promise.all([task,require('node:stream/promises').pipeline([JSON.stringify(rows)],task.child.stdin)]);
  } finally {
    await docker(['start',web.Id]);
    await waitForFixtureWeb();
  }
}

async function waitForFixtureWeb() {
  for(let n=0;n<60;n++) {
    if(await fetch(origin+'/health').then(r=>r.ok).catch(()=>false)) return;
    await sleep(500);
  }
  throw Error('Web did not recover');
}

async function archiveFaults() {
  for(const mode of ['incompatible','obsolete','repair']){
    scenario('hold');
    await submit();
    const run=await wait(r=>r.contextRead);
    compose('stop','-t','1','coordinator');
    await wait(r=>r.state==='Восстановление');
    if(mode==='repair'){
      assert.match(run.instructionVersion,/^[0-9A-F]{64}$/);
      compose('exec','-T','web','bash','-c','echo bad > /archive/'+run.instructionVersion);
    } else await fixtureDatabase(mode);
    resume('coordinator');
    if(mode==='repair'){
      await wait(r=>r.state==='Запуск координатора');
      const hash=compose('exec','-T','web','sha256sum','/archive/'+run.instructionVersion);
      assert.equal(hash.slice(0,64).toUpperCase(),run.instructionVersion);
      await stop();
    } else {
      const error=await wait(r=>!r.active);
      assert.match(error.reason,mode==='incompatible'?/Несовместимая версия/:/Комплект инструкций/);
    }
  }
}

async function run() {
  if(step===5){
    checkSettings();
    assert.equal(query(`SELECT has_schema_privilege('research_app','public','CREATE')
      OR has_table_privilege('research_app','"__EFMigrationsHistory"','INSERT')
      OR has_table_privilege('research_app','research_runs','DELETE');`).trim(),'f');
    assert.equal(query(`BEGIN; CREATE TABLE future_probe (id bigint);
      SELECT has_table_privilege('research_owner','future_probe','UPDATE')
      AND NOT has_table_privilege('research_app','future_probe','UPDATE'); ROLLBACK;`).trim(),'t');
    // Вторая вкладка сменила cookie, пока первая ждала подтверждения.
    const headers={'X-Research-Auth':'1',Origin:origin};
    const exchange=action=>rawFetch(origin+'/api/v1/auth/'+action,{method:'POST',headers});
    const begin=async()=>{
      const reply=await exchange('begin');
      headers.Cookie=reply.headers.get('set-cookie').split(';')[0];
      return (await reply.json()).attempt;
    };
    const late=await begin();
    headers['X-Research-Attempt']=late;
    const delayed=(await exchange('poll')).headers.get('set-cookie').split(';')[0];
    const first=await begin(), second=await begin();
    assert(first && second && first!==second);
    headers['X-Research-Attempt']=first;
    for(const action of ['poll','end'])assert.equal((await exchange(action)).status,409);
    headers['X-Research-Attempt']=second;
    const confirmed=await exchange('poll');
    assert.equal(confirmed.status,200);
    const proof=confirmed.headers.get('set-cookie').split(';')[0];
    assert.notEqual(proof.split('=')[0],delayed.split('=')[0]);
    assert.equal((await (await exchange('status')).json()).connected,false);
    headers.Cookie+='; '+proof+'; '+delayed;
    assert.equal((await (await exchange('status')).json()).attempt,second);
    headers['X-Research-Attempt']=first;
    assert.equal((await exchange('end')).status,409);
    assert.equal((await rawFetch(url,{method:'POST',headers})).status,401);
    assert.equal((await (await exchange('status')).json()).connected,true);
    assert.equal((await rawFetch(url)).status,401);
    const invalid=await fetch(url,{method:'POST',headers:{'Content-Type':'application/json',
      'Idempotency-Key':'PRIVATE-MARKER','X-Research-Trace':'PRIVATE-MARKER','Cookie':'session=PRIVATE-MARKER',
      Authorization:'Bearer PRIVATE-MARKER'},body:'{"symbol":"PRIVATE-MARKER"}'});
    assert.equal(invalid.status,422);
    assert.match(invalid.headers.get('X-Research-Trace'),/^[a-f0-9]{32}$/);
    const reason=logFile('web').split('\n').filter(line=>line.includes(' OriginalTraceId='+invalid.headers.get('X-Research-Trace')+' '));
    assert(reason.some(line=>line.includes(' RequestReceived ')));
    assert(reason.some(line=>line.includes(' InvalidConditions ')));
    assert(reason.some(line=>line.includes(' Status=422 ElapsedMs=')));
    assert(reason.every(line=>line.includes(' ResearchId=null ')));
    assert.equal((await fetch(origin+'/data/logs/')).status,404);
    assert((await submit('invalid',{},422)).errors.symbol);
    assert.equal((await overview()).current,null);
    for(const path of ['/mcp/a/1/b','/sessions/a/1/b','/bundle.json','/appsettings.json','/research.json'])
      assert.equal((await fetch(origin+path)).status,404);
    scenario('hold');
    await fixtureDatabase('history');
    for(const symbol of ['BADUSDT','EMPTYUSDT']){
      await submit(crypto.randomUUID(),{...form,symbol});
      const missing=await wait(r=>!r.active);
      assert.equal(missing.state,'Недостаточно данных');
      assert(missing.reason.includes(symbol));
      assert.equal(missing.session,null);
    }
    await submit(crypto.randomUUID(),{...form,symbol:'EARLYUSDT'});
    assert.match((await wait(r=>r.contextRead)).warning,/EARLYUSDT/);
    await stop();
    const sent=await submit('first');
    const saved=await wait(r=>r.contextRead);
    assert.equal(sent.id,saved.id);
    assert.equal(saved.conditions.margin,'Cross');
    assert.equal(saved.conditions.profile,'Veles Полная свеча');
    assert.match(saved.dataVersion,/^\d+-[A-F0-9]{64}$/);
    fs.writeFileSync(file,JSON.stringify(saved));

    const record=JSON.parse(query(`SELECT c.state FROM research_runs r
      JOIN research_changes c ON c.version=r.version AND c.run_id=r.id
      JOIN research_parameters p ON p.run_id=r.id
      WHERE r.active AND p.deposit=50 AND p.capital=500 AND p.leverage=5
        AND p.start_at='2024-01-01T00:00+03:00' AND p.end_at='2024-01-01T00:01+03:00';`));
    assert.equal(saved.session,null);
    const originalCookie=cookie;
    scenario('other-owner');
    await login();
    assert.deepEqual(await overview(),{current:null,archive:[]});
    const forbidden=await fetch(url+'/'+saved.id);
    assert.equal(forbidden.status,404);
    assert.equal(forbidden.headers.get('X-Research-Trace'),null);
    for(const action of ['cancel','received','retry']){
      assert.equal((await fetch(url+'/'+saved.id+'/'+action,{method:'POST'})).status,404);
    }
    scenario('hold');
    const other=await submit('first');
    assert.notEqual(other.id,saved.id);
    assert.equal((await wait(r=>r.contextRead)).id,other.id);
    assert.equal((await submit('first')).id,other.id);
    await submit('busy',form,409);
    assert.equal(query('SELECT count(DISTINCT account_id) FROM research_runs WHERE active;').trim(),'2');
    await stop();
    cookie=originalCookie;
    assert.equal((await overview()).current.id,saved.id);
    assert.deepEqual({...record,session:null},saved);
    // Внутренний идентификатор только из одноразовой синтетической БД для проверки MCP.
    fs.writeFileSync(file,JSON.stringify(record));

  }
  if(step===6){
    const run=JSON.parse(fs.readFileSync(file));
    assert.match(mcp(run,'context',1),/contextHash/);
    for(const tool of ['context','progress']){
      assert.match(mcp(run,tool,2),/404/);
      assert.match(mcp({...run,session:'other'},tool,1),/404/);
    }
    assert.match(mcp(run,'progress',1),/-32602/);
    assert.equal((await overview()).current.sequence,0);
    const sent=journal('web',run);
    assert(sent.some(row=>row.includes(' SignalRSent ')));
    assert(!sent.some(row=>row.includes(' SignalRReceived ')));
    await stop();
  }
  if(step===7) await withBrowser(async browser=>{
    scenario('ok');
    const {page,frames}=await open(browser);
    let lost;
    await page.route('**/api/v1/research',async route=>{
      if (route.request().method()!=='POST' || lost) return route.continue();
      const response=await route.fetch();
      assert.equal(response.status(),202);
      lost=await response.json();
      assert.equal(response.headers()['x-research-trace'],lost.originalTraceId);
      await route.abort('failed');
    });
    await page.locator('[name=end]').fill('2024-01-01T00:01');
    await page.locator(submitButton).click();
    for (let attempt=0;attempt<150 && !frames.some(r=>r?.id===lost?.id && r?.sequence===1);attempt++)
      await sleep(100);
    await page.getByText('Условия и покрытие проверены',{exact:true}).waitFor();
    const frame=frames.find(r=>r?.id===lost?.id && r?.sequence===1);
    assert(frame && (await overview()).current.version>=frame.version);
    await page.screenshot({path:'evidence/status.png'});
    const done=await wait(r=>r.state==='Рынок завершён');
    assert.equal(done.id,lost.id);
    assert.equal(done.originalTraceId,lost.originalTraceId);
    await page.reload();
    await page.waitForFunction(()=>document.querySelector('#progress-output').textContent.length>0);
    await sleep(600);
    const rows=journal('web',done);
    assert.equal(rows.filter(row=>row.includes(' Accepted ')).length,2);
    assert(rows.some(line=>line.includes(' Method=POST Route=api/v1/research Status=202 ElapsedMs=')));
    assert(rows.some(line=>line.includes(' Method=GET Route=api/v1/research Status=200 ElapsedMs=')));
    for (const op of ['Accepted','PrepareHistory','HistoryReady','CoordinatorRequested','McpContext','McpProgress','McpMarket','McpMarketAccepted','NewsStarted','NewsPinned','NewsAccepted','HttpReceived'])
      assert(rows.some(line=>line.includes(' '+op+' ')),op);
    assert(rows.some(line=>line.includes(' SignalRReceived Version='+frame.version+' ')));
    assert(rows.some(line=>line.includes(' SignalRSent Version='+frame.version+' ')));
    assert(new Set(rows.map(line=>line.match(/ TraceId=(\w+)/)[1])).size>1);
    assert(journal('coordinator',done).some(line=>line.includes(' CodexStarted ')));
  });
  if(step===8) await withBrowser(async browser=>{
    scenario('hold');
    const job=await submit('reconnect');
    assert.notEqual(job.originalTraceId,job.id);
    await wait(r=>r.contextRead);
    const {page,frames}=await open(browser);
    await page.context().setOffline(true);
    await page.context().setOffline(false);
    await page.reload();
    await page.locator('#sol-progress').getByText('Запуск координатора',{exact:true}).waitFor();
    assert(await page.locator(submitButton).isDisabled());
    await sleep(500);
    assert(frames.some(r=>r?.id===job.id));
  });
  if(step===9){
    const {current}=await overview();
    assert.equal((await submit('reconnect')).id,current.id);
    await submit('reconnect',{...form,capital:600},409);
    await submit('reconnect',{},409);
    await submit('blocked',form,409);
    assert.equal((await overview()).current.id,current.id);
  }
  if(step===10) {
    const cancelled=(await overview()).current;
    await withBrowser(async browser=>{
      const {page}=await open(browser);
      const response=page.waitForResponse(r=>r.url()===url+'/'+cancelled.id+'/cancel');
      await page.locator('#cancel').click();
      assert.equal((await response).headers()['x-research-trace'],cancelled.originalTraceId);
      await wait(r=>!r.active && r.state==='Отменено');
    });
    const rows=journal('web',cancelled);
    assert(rows.some(line=>line.includes(' RequestReceived ') && line.includes(' Route=api/v1/research/{id}/cancel ')));
    assert(rows.some(line=>line.includes(' Method=POST Route=api/v1/research/{id}/cancel Status=202 ')));
    assert(rows.some(line=>line.includes(' Cancel ')));
    scenario('interrupt-failure');
    await submit();
    await wait(r=>r.contextRead);
    const before=compose('exec','-T','coordinator','cat','/proc/1/stat');
    await stop();
    assert.notEqual(compose('exec','-T','coordinator','cat','/proc/1/stat').split(' ')[21],before.split(' ')[21]);
  }
  if(step===11){
    scenario('hold');
    const job=await submit();
    await wait(r=>r.contextRead);
    scenario('ok');
    compose('stop','-t','2','coordinator');
    await wait(r=>r.state==='Восстановление');
    await submit('blocked-recovery',form,409);
    resume('coordinator');
    const resumed=await wait(r=>r.state==='Рынок завершён');
    assert.equal(resumed.id,job.id);
    assert.equal(resumed.sequence,2);
    assert.equal(resumed.originalTraceId,job.originalTraceId);
    assert(journal('web',resumed).some(line=>line.includes(' CoordinatorUnavailable ')));
    journal('coordinator',resumed);
    scenario('lost');
    const old=await submit();
    assert.notEqual(old.originalTraceId,resumed.originalTraceId);
    const replacement=await wait(r=>r.contextRead && r.generation===2);
    assert.equal(replacement.id,old.id);
    for(const tool of ['context','progress']) assert.match(mcp(replacement,tool,1),/404/);
    await stop();
    await archiveFaults();
  }
  if(step===12){
    scenario('forecast');
    await submit();
    const forecast=await wait(r=>r.retryAt!=null);
    assert(Date.parse(forecast.retryAt)>Date.now());
    await stop();
    scenario('limit');
    await submit();
    const waiting=await wait(r=>r.reason==='Ожидание лимита ChatGPT');
    assert.equal(waiting.retryAt,null);
    scenario('login');
    await wait(r=>r.reason==='Требуется вход в ChatGPT');
    scenario('ok');
    assert.equal((await wait(r=>r.state==='Рынок завершён')).id,waiting.id);
    for (const service of ['web','coordinator']) {
      const rows=journal(service,waiting);
      for (const code of ['Login','Limit'])
        assert(rows.some(line=>line.includes(' Warning ') && line.includes(' CoordinatorStatus='+code)));
      if (service==='web') assert(rows.some(line=>line.includes(' Recovery ')));
    }
  }
  if(step===13){
    scenario('mismatch');
    const failed=await submit();
    assert.equal((await wait(r=>r.state==='Ошибка')).sequence,0);
    for (const service of ['web','coordinator']) {
      const rows=journal(service,failed);
      assert.equal(rows.filter(line=>line.includes(' Error ')).length,1);
      assert(rows.some(line=>line.includes(' Information ')));
    }
    // Повторный запуск Compose выполняет migrate и init на том же томе.
    // Сравниваем сохранённое исследование и справочники до запуска следующего сценария.
    assert.match(failed.id,/^[a-f0-9]{32}$/i);
    const checkpoint=()=>{
      const saved=query(`SELECT row_to_json(r),row_to_json(p),c.state
        FROM research_runs r JOIN research_parameters p ON p.run_id=r.id
        JOIN research_changes c ON c.run_id=r.id AND c.version=r.version
        WHERE r.id='${failed.id}'::uuid;`).trim();
      assert(saved.length>0);
      assert.equal(query('SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId";').trim().split(/\r?\n/).join(','),'20261225190000_Init,20261229191721_StrategyRegistry');
      const directory=['coins','instruments','news_publishers','news_channels','project_sources','news_directory']
        .map(table=>query(`SELECT to_jsonb(t) FROM ${table} t ORDER BY 1;`));
      return require('node:crypto').createHash('sha256').update(JSON.stringify([saved,directory])).digest('hex');
    };
    const beforeRestart=checkpoint();
    await recreatePair();
    assert.equal(checkpoint(),beforeRestart);
    scenario('ok');
    await submit();
    const success=await wait(r=>!r.active);
    assert.equal(success.state,'Рынок завершён');
    assert.equal(success.sequence,2);
    assert.match(success.technicalDigest,/^[A-F0-9]{64}$/);
    const technicalUrl=url+'/'+success.id+'/technical';
    const technical=await (await fetch(technicalUrl)).json();
    assert.equal(technical.result.structure.run,success.id);
    assert.equal(technical.result.structure.revision,success.dataVersion);
    assert.equal(technical.result.conclusion,success.conclusion);
    assert(technical.result.newsGap);
    await recreatePair();
    assert.deepEqual(await (await fetch(technicalUrl)).json(),technical);
    assert.match(success.newsDigest,/^[A-F0-9]{64}$/);
    assert.match(success.newsConclusion,/Нет подтверждённых редакций/);
    const news=await fetch(url+'/'+success.id+'/events');
    assert.equal(news.status,200);
    const eventReport=await news.json();
    assert.equal(eventReport.events.length,0);
    const selectedSources=Object.keys(eventReport.sourceNames);
    assert.equal(eventReport.acquisition.length,Math.max(1,selectedSources.length));
    assert(!selectedSources.includes('source-3') && !selectedSources.includes('source-117'));
    if(selectedSources.length) assert.deepEqual(eventReport.acquisition.map(c=>c.source).sort(),selectedSources.sort());
    assert.equal(eventReport.explanation,success.newsConclusion);
    assert((await overview()).archive.some(r=>r.id===success.id && r.marketDigest && r.state==='Рынок завершён'));
    scenario('failed-after-submit');
    const interrupted=await submit();
    const final=await wait(r=>!r.active);
    assert.equal(final.sequence,2);
    assert.equal(final.state,'Ошибка');
    assert.equal((await fetch(url+'/'+interrupted.id+'/technical')).status,404);
    assert.equal((await fetch(url+'/'+interrupted.id+'/market')).status,404);
    assert.equal((await fetch(url+'/'+interrupted.id+'/events')).status,404);
    assert(!(await overview()).archive.some(r=>r.id===interrupted.id));
    scenario('ok');
  }
  if(step===16) await withBrowser(parallelOwners);
  if(step===14 || step===15) await withBrowser(visual);
  fs.appendFileSync('evidence/report.txt','Step '+step+' OK\n');
}
async function parallelOwners(browser) {
  const event = (name,details={}) => fs.appendFileSync('evidence/parallel.jsonl',
    JSON.stringify({at:new Date().toISOString(),name,...details})+'\n');
  async function connect(owner) {
    scenario(owner==='B'?'other-owner':'hold');
    await login();
    scenario('hold');
    return cookie;
  }
  const observe=async (auth,id)=>{
    const page=await browser.newPage();
    await page.context().addCookies(auth.split('; ').map(value=>{
      const i=value.indexOf('=');
      return {name:value.slice(0,i),value:value.slice(i+1),url:origin,httpOnly:true};
    }));
    const ids=[];
    page.on('websocket',socket=>socket.on('framereceived',frame=>{
      for(const text of String(frame.payload).split('\x1e').filter(Boolean)){
        const message=JSON.parse(text);
        if(message.target==='snapshot')ids.push(message.arguments[0]?.id);
      }
    }));
    await page.goto(origin);
    for(let i=0;i<100 && !ids.includes(id);i++)await sleep(100);
    assert(ids.includes(id));
    return {page,check:()=>assert(ids.every(x=>x===id))};
  };
  const a={...form,symbol:'SLOWUSDT'}, b={...form,symbol:'RETRYUSDT'};
  const web=command=>compose('exec','-T','web','sh','-ec',command);
  const coordinator=(run,mode)=>{
    assert.match(run.id,/^[a-f0-9]{32}$/);
    compose('exec','-T','coordinator','sh','-ec','echo '+mode+' > /tmp/scenario-'+run.id);
  };
  web('touch /tmp/slow-history /tmp/retry-history');
  const first=await connect('A');
  const second=await connect('A');
  const race=(auth,key)=>rawFetch(url,{method:'POST',headers:{
    Cookie:auth,'Idempotency-Key':key,'Content-Type':'application/json'},body:JSON.stringify(a)});
  const responses=await Promise.all([race(first,'race-first'),race(second,'race-second')]);
  assert.deepEqual(responses.map(r=>r.status).sort(),[202,409]);
  const key=responses[0].status===202?'race-first':'race-second';
  const slow=await responses.find(r=>r.status===202).json();
  assert.equal((await submit(key,a)).id,slow.id);
  for(let n=0;n<40 && !web('if test -f /tmp/slow-history-entered; then echo yes; fi').trim();n++)await sleep(250);
  web('test -f /tmp/slow-history-entered');
  event('A загрузка задержана');
  const left=await observe(first,slow.id);
  const rightCookie=await connect('B');
  const fast=await submit(key,b);
  const retry=await wait(r=>r.preparation?.retry);
  const right=await observe(rightCookie,fast.id);
  event('B временный сбой во время загрузки A');
  const repeat=()=>fetch(url+'/'+fast.id+'/retry?version='+retry.version,{method:'POST'});
  cookie=first;
  assert.equal((await repeat()).status,404);
  assert.equal((await fetch(url+'/'+fast.id+'/market')).status,404);
  cookie=rightCookie;
  web('rm /tmp/retry-history');
  assert.equal((await repeat()).status,202);
  assert.equal((await repeat()).status,409);
  const ready=await wait(r=>r.contextRead);
  assert.equal(ready.id,fast.id);
  cookie=first;
  assert.equal((await overview()).current.contextRead,false);
  event('B координатор работает во время загрузки A');
  await left.page.reload();
  web('rm /tmp/slow-history');
  const both=await wait(r=>r.contextRead);
  assert.equal(both.id,slow.id);
  assert.equal(query('SELECT count(distinct coordinator_session_id) FROM research_runs WHERE active AND context_read;').trim(),'2');
  event('A и B одновременно в координаторе');
  left.check(); right.check();
  await Promise.all([left.page.close(),right.page.close()]);
  coordinator(slow,'hold');
  coordinator(fast,'hold');
  compose('restart','-t','2','coordinator','web');
  for(let i=0;i<100;i++){
    if(await rawFetch(origin+'/health').then(r=>r.ok).catch(()=>false))break;
    await sleep(250);
  }
  assert.equal((await rawFetch(url,{headers:{Cookie:first}})).status,401);
  const renewedA=await connect('A');
  assert.equal((await submit(key,a)).id,slow.id);
  assert.equal((await overview()).current.dataVersion,both.dataVersion);
  const renewedB=await connect('B');
  assert.equal((await submit(key,b)).id,fast.id);
  assert.equal((await overview()).current.dataVersion,ready.dataVersion);
  const [one,two]=await Promise.all([observe(renewedA,slow.id),observe(renewedB,fast.id)]);
  event('A и B восстановлены после повторного входа');
  coordinator(fast,'ok');
  compose('stop','-t','1','coordinator');
  cookie=renewedA;
  assert.equal((await fetch(url+'/'+slow.id+'/cancel',{method:'POST'})).status,202);
  await wait(r=>r.cancelling);
  compose('restart','-t','2','web');
  resume('coordinator');
  for(let i=0;i<100;i++){
    if(await rawFetch(origin+'/health').then(r=>r.ok).catch(()=>false))break;
    await sleep(250);
  }
  await connect('A');
  await wait(r=>r.state==='Отменено' && !r.active);
  assert.equal((await submit(key,a)).id,slow.id);
  await connect('B');
  const finished=await wait(r=>!r.active);
  assert.equal(finished.state,'Рынок завершён');
  assert.equal(finished.sequence,2);
  const eventsUrl=url+'/'+fast.id+'/events';
  const eventsReply=await fetch(eventsUrl);
  assert.equal(eventsReply.status,200);
  const pinned=await eventsReply.json();
  assert.equal(pinned.events.length,1);
  assert.equal(pinned.events[0].fact.versions[0].item.title,'Synthetic release');
  assert.equal(pinned.events[0].fact.phases[0].confirmation.evidence,pinned.events[0].fact.versions[0].id);
  assert.deepEqual(await (await fetch(eventsUrl)).json(),pinned);
  cookie=await connect('A');
  assert.equal((await fetch(eventsUrl)).status,404);
  assert(!(await overview()).archive.some(r=>r.id===fast.id));
  cookie=await connect('B');
  assert.deepEqual(await (await fetch(eventsUrl)).json(),pinned);
  assert.equal((await submit(key,b)).id,fast.id);
  assert.equal((await overview()).archive.filter(r=>r.id===fast.id).length,1);
  const authHeaders={Cookie:cookie,'X-Research-Auth':'1',Origin:origin};
  const api=origin+'/api/v1/auth/';
  const identity=await rawFetch(api+'status',{method:'POST',headers:authHeaders});
  authHeaders['X-Research-Attempt']=(await identity.json()).attempt;
  assert.equal((await rawFetch(api+'end',{method:'POST',headers:authHeaders})).status,204);
  for(const headers of [{},{Cookie:cookie}]) {
    for(const suffix of ['', '/'+fast.id, '/'+fast.id+'/market', '/'+fast.id+'/events']) {
      assert.equal((await rawFetch(url+suffix,{headers})).status,401);
    }
    assert.equal((await rawFetch(url+'/'+fast.id+'/cancel',{method:'POST',headers})).status,401);
  }
  await connect('A');
  assert(!(await overview()).archive.some(r=>r.id===fast.id));
  assert.equal((await fetch(url+'/'+fast.id+'/market')).status,404);
  one.check(); two.check();
  event('A отменён, B завершён один раз');

  // Повторяем с общим пропуском, меняя участника, который отменяет запуск.
  for (const [index,cancel] of ['A','B','both'].entries()) {
    const start=String(index+1).padStart(2,'0');
    const end=String(index+2).padStart(2,'0');
    const shared={...a,start:'2024-01-01T00:'+start+'+03:00',end:'2024-01-01T00:'+end+'+03:00'};
    const opened=Date.parse(shared.start);
    const rows=['BTCUSDT','ETHUSDT'].map(symbol=>JSON.stringify({
      symbol,opened,closed:opened+60000,available:opened+60001,open:1,high:2,low:1,close:2,
      volume:0,source:'Bybit linear 1m'
    })).join('\n');
    execFileSync('docker',['compose','run','--rm','--no-deps','-T','importer'],{input:rows+'\n'});
    web('touch /tmp/slow-history; : > /tmp/slow-history-entered');
    const authA=await connect('A');
    const runA=await submit('shared-a-'+index,shared);
    for(let i=0;i<80 && !web('cat /tmp/slow-history-entered').trim();i++)await sleep(150);
    assert.equal(web('cat /tmp/slow-history-entered').trim(),opened+','+(opened+60000));
    const authB=await connect('B');
    const runB=await submit('shared-b-'+index,shared);
    const observers=await Promise.all([observe(authA,runA.id),observe(authB,runB.id)]);
    if(cancel!=='B'){ cookie=authA; await stop(); }
    if(cancel!=='A'){ cookie=authB; await stop(); }
    scenario('ok');
    web('rm /tmp/slow-history');
    if(cancel!=='both'){
      cookie=cancel==='A'?authB:authA;
      const survivor=await wait(r=>!r.active);
      assert.equal(survivor.id,cancel==='A'?runB.id:runA.id);
      assert.equal(survivor.state,'Рынок завершён');
      assert.equal(survivor.sequence,2);
    }
    for(let i=0;i<60 && query('SELECT count(*) FROM candle_leases').trim()!=='0';i++)await sleep(100);
    assert.equal(query('SELECT count(*) FROM candle_leases').trim(),'0');
    assert.equal(web('cat /tmp/slow-history-entered').trim(),opened+','+(opened+60000));
    for(const observer of observers){ observer.check(); await observer.page.close(); }
    event('Общая загрузка и отмена',{cancel,opened});
  }
}
async function visual(browser) {
  const conditions={...form,start:'2026-03-01T00:00+03:00',end:'2026-07-01T00:00+03:00'};
  const archive=['SOLUSDT','ETHUSDT','BTCUSDT','XRPUSDT'].map((symbol,i)=>({
    id:String(i+1).padStart(32,'0'),conditions:{...conditions,symbol,side:i%2?'SHORT':'LONG'},
    state:i===1?'Ошибка':'Завершено',results:Array([12,0,0,1][i]).fill('Стратегия'),
    stage:-1,reason:'Не удалось восстановить соединение с Codex.',finished:'2026-12-17T14:32+03:00'
  }));
  const current={conditions,stage:2,state:'Анализ',version:99,active:true,done:80,total:100,
    action:'Проверяет пробои уровней и последующее движение цены'};
  const fixture={current,archive};
  if(step===14){
    archive[1].results=['Сохранённый частичный результат'];
    const savedMarkets=(await overview()).archive.filter(r=>r.state==='Рынок завершён');
    assert(savedMarkets.length>0);
    await fixtureDatabase('archive',[...archive].reverse());
    const actual=await overview();
    assert.deepEqual(actual.archive.map(r=>r.id),[...archive,...savedMarkets].map(r=>r.id));
    await submit(crypto.randomUUID(),{...form,symbol:'EMPTYUSDT'});
    await wait(r=>!r.active);
    const {page}=await open(browser);
    const privateArchive=page.locator('#personal-strategies');
    await privateArchive.getByText('В личном архиве пока нет результатов поиска стратегий.').waitFor();
    assert.equal(await page.locator('#sol-package-results').isVisible(),false);
    await page.locator('#archive-demo').click();
    const selected=await page.locator('#sol-package-select').inputValue();
    await page.locator('[data-archive-sort=trades]').click();
    const sort=await page.locator('[data-archive-sort=trades]').innerText();
    const summary=await page.locator('#sol-metrics').innerText();
    await page.locator('#sol-archive-trades-trigger').click();
    await page.locator('#sol-archive-trades-min').fill('99999');
    await page.keyboard.press('Escape');
    assert.equal(await page.locator('#sol-metrics').innerText(),summary);
    await page.locator('.tabs2 button').last().click();
    assert.deepEqual(await page.locator('.history-metrics strong').allTextContents(),['4','3','1']);
    await page.locator('#history button').nth(1).click();
    await page.getByText('Не удалось восстановить соединение с Codex.').waitFor();
    assert((await page.locator('#history').innerText()).includes('Сохранённый частичный результат'));
    await page.locator('#sol-strategies').screenshot({path:'evidence/history.png'});
    await page.locator('.tabs2 button').first().click();
    await privateArchive.getByText('В личном архиве пока нет результатов поиска стратегий.').waitFor();
    await page.locator('#archive-demo').click();
    assert.equal(await page.locator('#sol-package-select').inputValue(),selected);
    assert.equal(await page.locator('[data-archive-sort=trades]').innerText(),sort);
    assert.equal(await page.locator('#sol-archive-trades-min').inputValue(),'99999');
    await page.locator('#sol-archive-trades-trigger').click();
    await page.locator('#sol-archive-trades-min').fill('');
    await page.keyboard.press('Escape');
    await page.locator('[data-strategy]').first().click();
    await page.locator('.strategy-detail:not([hidden])').first().waitFor();
    await page.screenshot({fullPage:true,path:'evidence/strategies.png'});
    return;
  }
  // 1280 физических пикселей при двойном масштабе соответствуют 640 пикселям CSS.
  const scaled=await open(browser,640,400,fixture,2);
  assert(await scaled.page.evaluate(()=>devicePixelRatio===2 && document.documentElement.scrollWidth<=innerWidth));
  await scaled.page.screenshot({path:"evidence/double-scale.png",fullPage:true});
  await scaled.page.close();
  // Имитируем задержки, дубли и перестановку снимков в реальном обработчике браузера.
  const routed=await open(browser,1120,790,fixture);
  const visible={...current,version:100,action:'Контроль версии'};
  routed.replay(visible);
  await routed.page.getByText(visible.action,{exact:true}).waitFor();
  routed.replay({...visible,action:'Повтор'});
  routed.replay(current);
  await routed.page.waitForTimeout(200);
  assert.equal(await routed.page.getByText(visible.action,{exact:true}).count(),1);
  await routed.page.close();
  // Ширина формы в пикселях CSS на c51f66e по измерениям в Chrome при масштабе 100%.
  const baseline={"320":273.21875,"375":326,"394":344.25,"395":345.21875,"396":346.1875,"438":386.5,"439":387.46875,"440":388.40625,"519":464.25,"520":465.21875,"521":466.1875,"564":507.46875,"599":541.0625,"600":542,"601":542.96875,"643":583.28125,"644":584.25,"645":585.21875,"719":656.25,"720":657.21875,"721":658.1875,"759":694.65625,"760":695.625,"761":696.5625,"764":699.46875,"767":702.34375,"768":671.28125,"769":672.25,"800":702,"803":704.90625,"804":705.84375,"805":706.8125,"1280":1024,"1707":1024};
  for(const [name,run] of Object.entries({
    launch:{...current,conditions:{...form,end:'2024-02-01T00:00+03:00'},stage:-1,state:'Запуск координатора',total:null,
      preparation:{counts:{SOLUSDT:44640,BTCUSDT:44640,ETHUSDT:44640},required:44640},action:'Сверяет условия исследования с сохранённой формой'},
    analysis:current,
    error:{...current,state:'Ошибка',active:false,total:null,reason:'Не удалось завершить технический анализ',
      action:'Расчёт пробоев не удался после трёх попыток. Результаты предыдущих этапов сохранены.'}
  })){
    const {page}=await open(browser,1120,790,{current:run,archive});
    assert.equal(await page.locator('.pxgrid .pxbox').count(),name==='launch'?3:4);
    assert.equal(await page.locator('.pxbar').count(),name==='error'?0:1);
    if(name==='launch')assert.match(await page.locator('#sol-progress').innerText(),/100%/);
    await page.locator('#sol-progress').screenshot({path:'evidence/'+name+'.png'});
    await page.close();
  }
  for(const width of new Set([320,375,800,1280,1707,764,564,...[395,520,600,720,760,768,439,644,804].flatMap(x=>[x-1,x,x+1])])){
    const {page}=await open(browser,width,width===375?812:width===1280?720:900,fixture);
    const geometry=await page.evaluate(()=>[document.documentElement.scrollWidth,
      ...['#sol-parameters','#sol-progress','#sol-strategies'].map(s=>document.querySelector(s).getBoundingClientRect().toJSON())]);
    assert(Math.abs(geometry[1].width-baseline[width])<=1,'form width '+width);
    assert(geometry[0]<=width,'overflow '+width);
    assert(geometry[1].bottom<=geometry[2].top && geometry[2].bottom<=geometry[3].top);
    if(width===1707) assert(Math.abs(geometry[1].width-1024)<=1);
    fs.appendFileSync('evidence/geometry.jsonl',JSON.stringify([width,...geometry])+'\n');
    await page.screenshot({fullPage:true,path:'evidence/page-'+width+'.png'});
    if([320,375,800,1280,1707].includes(width)){
      for(const target of ['sol-parameters','sol-progress','sol-strategies']){
        await page.locator('header nav a[href="#'+target+'"]').click();
        assert(page.url().endsWith('#'+target));
      }
      for(const name of ['start','end','symbol','deposit','capital','leverage']){
        const input=page.locator('#sol-setup [name='+name+']');
        await input.focus();
        assert.deepEqual(await input.evaluate(el=>[getComputedStyle(el).outlineStyle,
          getComputedStyle(el.closest('.control')).outlineWidth]),['none','2px']);
      }
      for(const name of ['deposit','capital']) await page.locator('#sol-setup [name='+name+']').fill('123456789012.34');
      assert(await page.locator('.date-value').evaluateAll(dates=>dates.length===2 &&
        dates.every(el=>el.scrollWidth<=el.clientWidth && el.textContent.includes('2024'))));
    }
    await page.locator('.tabs2 button').last().click();
    await page.locator('#history button').nth(1).click();
    assert(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
    await page.locator('#history button').first().click();
    assert(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
    await page.close();
  }
}
run().catch(error=>{console.error(error);process.exitCode=1;});
