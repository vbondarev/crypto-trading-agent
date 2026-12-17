const {chromium} = require('playwright-core');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const {execFileSync} = require('node:child_process');
const step = Number(process.argv[2]);
const origin = 'http://127.0.0.1:' + (process.env.RESEARCH_PORT || '58095');
const url = origin + '/api/v1/research';
const file = 'evidence/run.json';
const form = {symbol:'SOLUSDT',side:'LONG',start:'2024-01-01T00:00+03:00',end:'2024-01-01T00:01+03:00',
  margin:'Cross',deposit:50,capital:500,leverage:5,reinvest:50,gain:10,loss:10,sensitivity:20};
const sleep = n => new Promise(resolve=>setTimeout(resolve,n));
const compose = (...args) => execFileSync('docker',['compose',...args],{encoding:'utf8'});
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
async function open(browser,width=1120,height=790,fixture=null) {
  const page=await browser.newPage({viewport:{width,height},locale:'ru-RU',timezoneId:'Europe/Moscow'});
  const frames=[], errors=[];
  page.on('pageerror',e=>errors.push(e.message));
  page.on('websocket',s=>s.on('framereceived',event=>{
    for(const raw of String(event.payload).split('\x1e').filter(Boolean)) {
      const frame=JSON.parse(raw);
      if(frame.target==='snapshot') frames.push(frame.arguments[0]);
    }
  }));
  if(fixture){
    await page.route('**/api/v1/research',route=>route.fulfill({json:fixture}));
    await page.routeWebSocket('**/updates',()=>{});
  }
  await page.goto(origin);
  await page.waitForSelector('.tabs2');
  await page.waitForFunction(()=>document.querySelector('#progress-output').textContent.length>0);
  assert.deepEqual(errors,[]);
  return {page,frames};
}
const submitButton='#sol-setup button[type=submit]';
async function run() {
  if(step===5){
    assert((await submit('invalid',{},422)).errors.symbol);
    assert.equal((await overview()).current,null);
    for(const path of ['/mcp/a/1/b','/sessions/a/1/b','/bundle.json'])
      assert.equal((await fetch(origin+path)).status,404);
    scenario('hold');
    const sent=await submit('first');
    const saved=await wait(r=>r.contextRead);
    assert.equal(sent.id,saved.id);
    assert.equal(saved.conditions.margin,'Cross');
    assert.equal(saved.conditions.profile,'Veles Полная свеча');
    assert.match(saved.dataVersion,/^\d+-[A-F0-9]{64}$/);
    fs.writeFileSync(file,JSON.stringify(saved));

    for (const ext of ['','-wal']) compose('cp','web:/data/research.db'+ext,'evidence/research.db'+ext);

    const record=JSON.parse(execFileSync('python',['-c',
      "import sqlite3; print(sqlite3.connect('evidence/research.db').execute(\"select record from research where requestKey='first'\").fetchone()[0])"],
      {encoding:'utf8',env:{...process.env,PYTHONIOENCODING:'utf-8'}}));
    assert.deepEqual(record,saved);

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
    await stop();
  }
  if(step===7) await withBrowser(async browser=>{
    scenario('ok');
    const {page,frames}=await open(browser);
    await page.locator('[name=end]').fill('2024-01-01T00:01');
    await page.locator(submitButton).click();
    await page.getByText('Условия и покрытие проверены',{exact:true}).waitFor();
    const frame=frames.find(r=>r?.sequence===1);
    assert(frame && (await overview()).current.version>=frame.version);
    await page.screenshot({path:'evidence/status.png'});
    await wait(r=>r.state==='Проверка пройдена');
  });
  if(step===8) await withBrowser(async browser=>{
    scenario('hold');
    const job=await submit('reconnect');
    await wait(r=>r.contextRead);
    const {page,frames}=await open(browser);
    await page.context().setOffline(true);
    await page.context().setOffline(false);
    await page.reload();
    await page.getByText('Запуск координатора',{exact:true}).waitFor();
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
  if(step===10) await stop();
  if(step===11){
    scenario('hold');
    const job=await submit();
    await wait(r=>r.contextRead);
    scenario('ok');
    compose('stop','-t','2','coordinator');
    await wait(r=>r.state==='Восстановление');
    await submit('blocked-recovery',form,409);
    compose('start','coordinator');
    const resumed=await wait(r=>r.state==='Проверка пройдена');
    assert.equal(resumed.id,job.id);
    assert.equal(resumed.sequence,1);
  }
  if(step===12){
    scenario('limit');
    await submit();
    const waiting=await wait(r=>r.reason==='Ожидание лимита ChatGPT');
    assert.equal(waiting.retryAt,null);
    scenario('login');
    await wait(r=>r.reason==='Требуется вход в ChatGPT');
    scenario('ok');
    assert.equal((await wait(r=>r.state==='Проверка пройдена')).id,waiting.id);
  }
  if(step===13){
    scenario('mismatch');
    await submit();
    assert.equal((await wait(r=>r.state==='Ошибка')).sequence,0);
    scenario('ok');
    await submit();
    const success=await wait(r=>!r.active);
    assert.equal(success.state,'Проверка пройдена');
    assert.equal(success.sequence,1);
    assert.deepEqual((await overview()).archive,[]);
    const stats=compose('exec','-T','web','dotnet','Simulator.WebApi.dll','measure-storage');
    assert.equal(JSON.parse(stats).samples,50);
    console.log(stats);
    fs.writeFileSync('evidence/sqlite.json',stats);
  }
  if(step===14 || step===15) await withBrowser(visual);
  fs.appendFileSync('evidence/report.txt','Step '+step+' OK\n');
}
async function visual(browser) {
  const conditions={...form,start:'2026-03-01T00:00+03:00',end:'2026-07-01T00:00+03:00'};
  const archive=['SOLUSDT','ETHUSDT','BTCUSDT','XRPUSDT'].map((symbol,i)=>({
    id:String(i),conditions:{...conditions,symbol,side:i%2?'SHORT':'LONG'},
    state:i===1?'Ошибка':'Завершено',results:Array([12,0,0,1][i]).fill('Стратегия'),
    stage:-1,reason:'Не удалось восстановить соединение с Codex.',finished:'2026-12-17T14:32+03:00'
  }));
  const current={conditions,stage:2,state:'Анализ',version:99,active:true,done:80,total:100,
    action:'Проверяет пробои уровней и последующее движение цены'};
  const fixture={current,archive};
  if(step===14){
    const {page}=await open(browser,1120,790,fixture);
    const summary=await page.locator('#sol-metrics').innerText();
    await page.locator('#sol-archive-trades-trigger').click();
    await page.locator('#sol-archive-trades-min').fill('99999');
    await page.keyboard.press('Escape');
    assert.equal(await page.locator('#sol-metrics').innerText(),summary);
    await page.locator('.tabs2 button').last().click();
    assert.deepEqual(await page.locator('.history-metrics strong').allTextContents(),['4','3','1']);
    await page.locator('#history button').nth(1).click();
    await page.getByText('Не удалось восстановить соединение с Codex.').waitFor();
    await page.locator('#sol-strategies').screenshot({path:'evidence/history.png'});
    await page.locator('.tabs2 button').first().click();
    assert.equal(await page.locator('#sol-archive-trades-min').inputValue(),'99999');
    await page.locator('#sol-archive-trades-trigger').click();
    await page.locator('#sol-archive-trades-min').fill('');
    await page.keyboard.press('Escape');
    await page.locator('[data-strategy]').first().click();
    await page.locator('.strategy-detail:not([hidden])').first().waitFor();
    await page.screenshot({fullPage:true,path:'evidence/strategies.png'});
    return;
  }
  for(const [name,run] of Object.entries({
    launch:{...current,stage:-1,state:'Запуск координатора',total:null,action:'Сверяет условия исследования с сохранённой формой'},
    analysis:current,
    error:{...current,state:'Ошибка',active:false,total:null,reason:'Не удалось завершить технический анализ',
      action:'Расчёт пробоев не удался после трёх попыток. Результаты предыдущих этапов сохранены.'}
  })){
    const {page}=await open(browser,1120,790,{current:run,archive});
    assert.equal(await page.locator('.pxgrid .pxbox').count(),name==='launch'?0:4);
    assert.equal(await page.locator('.pxbar').count(),name==='analysis'?1:0);
    await page.locator('#sol-progress').screenshot({path:'evidence/'+name+'.png'});
    await page.close();
  }
  for(const width of new Set([320,375,800,1280,1707,764,564,...[395,520,600,720,760,768,439,644,804].flatMap(x=>[x-1,x,x+1])])){
    const {page}=await open(browser,width,width===375?812:width===1280?720:900,fixture);
    const geometry=await page.evaluate(()=>[document.documentElement.scrollWidth,
      ...['#sol-parameters','#sol-progress','#sol-strategies'].map(s=>document.querySelector(s).getBoundingClientRect().toJSON())]);
    assert(geometry[0]<=width,'overflow '+width);
    assert(geometry[1].bottom<=geometry[2].top && geometry[2].bottom<=geometry[3].top);
    if(width===1707) assert(Math.abs(geometry[1].width-1024)<=1);
    fs.appendFileSync('evidence/geometry.jsonl',JSON.stringify([width,...geometry])+'\n');
    await page.screenshot({fullPage:true,path:'evidence/page-'+width+'.png'});
    await page.locator('.tabs2 button').last().click();
    await page.locator('#history button').nth(1).click();
    assert(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
    await page.close();
  }
}
run().catch(error=>{console.error(error);process.exitCode=1;});
