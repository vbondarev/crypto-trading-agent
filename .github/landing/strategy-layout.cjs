// Синтетический архив #259. Страница и все HTTP-ответы изолированы от сети.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const {chromium} = require('playwright-core');
const path = require('node:path');
const root = 'src/Simulator.WebApi/wwwroot';
const output = process.argv[2] || 'evidence';
fs.mkdirSync(output,{recursive:true});
const form = {market:'Bybit linear USDT perpetual',margin:'Cross',symbol:'XRPUSDT',side:'LONG',
  start:'2026-01-01T00:00:00+03:00',end:'2026-06-30T00:00:00+03:00',capital:500,deposit:50,
  leverage:5,reinvest:0,loss:10,gain:2,sensitivity:5};
const terms = {interval:'H1',dataVersion:'sample',rules:'Полная свеча',engineVersion:'1',feePercent:0.1,slippagePercent:0};
function run(number,day,cards) {
  const finished = '2026-12-'+day+'T15:20:00Z';
  return {number,finished,form,cards:cards.map(c=>({...c,finished})),checked:cards.length,
    rejected:cards.filter(c=>c.decision.rejected).length};
}
function card(versionId,name,action,monthlyReturn,drawdown,trades,parentId=null) {
  const rejected = drawdown>10;
  return {versionId,revision:parentId?2:1,terms,idea:{name,parentId,change:parentId?'Добавлен фильтр объёма':null,
    hypothesis:'Гипотеза',steps:[{action,all:[],parameters:{}}]},
    decision:{rejected,reason:rejected?'Просадка превысила предел 10%.':'Результат соответствует условиям отбора.',
      metrics:{monthlyReturn,drawdown,trades}}};
}
const items = [
  run(42,28,[card('ema','Возврат к EMA','Возврат к EMA 50',2.8,7.4,24),
    card('support','Отскок от поддержки','Подтверждение двумя закрытиями',1.6,13.8,42)]),
  run(37,21,[card('second','Пробой с объёмом','Объём выше медианы за 20 свечей',3.4,6.2,38,'first')]),
  run(31,15,[card('first','Пробой с объёмом','Без фильтра по объёму',1.9,11.6,53)]),
  {...run(25,10,[]),form:{...form,symbol:'BTCUSDT'}},
];
async function test(browser,width,zoom) {
  const viewport={width:width/zoom,height:800/zoom};
  const page=await browser.newPage({viewport,deviceScaleFactor:zoom,locale:'ru-RU',timezoneId:'Europe/Moscow'});
  page.setDefaultTimeout(5000);
  const errors=[];
  page.on('pageerror',e=>errors.push(e.message));
  let source=root, data=items, connected=true, late;
  await page.routeWebSocket('**/updates',()=>{});
  await page.route('**/*',route=>{
    const url=new URL(route.request().url());
    const file=url.pathname.slice(1)||'index.html';
    if(['index.html','research.js','search.js','site.css','demo.js'].includes(file)) return route.fulfill({path:path.join(source,file)});
    if(file==='api/v1/auth/status') return route.fulfill({json:{connected,attempt:'test'}});
    if(file==='api/v1/research') return route.fulfill({json:{current:null,archive:[]}});
    if(file==='api/v1/research/strategies') {
      assert.equal(route.request().headers()['x-research-attempt'],'test');
      if(late) return late(route);
      return route.fulfill({json:data});
    }
    return route.fulfill({status:404});
  });
  const snap=name=>page.screenshot({path:path.join(output,[name,width,zoom].join('-')+'.png'),fullPage:true});
  const geometry=()=>page.locator('#sol-parameters,#sol-progress').evaluateAll(nodes=>nodes.map(n=>{
    const {x,y,width,height}=n.getBoundingClientRect();
    return [x,y,width,height,getComputedStyle(n).font,getComputedStyle(n).color];
  }));
  let before;
  if(process.argv[3]) {
    source=process.argv[3];
    await page.goto('http://localhost/');
    await page.waitForSelector('.tabs2');
    before=await geometry();
    await snap('before');
    source=root;
  }
  await page.goto('http://localhost/');
  const ui=page.locator('#personal-strategies');
  const row=i=>ui.locator('[data-run]').nth(i);
  const press=async locator=>{
    await locator.focus();
    await page.keyboard.press('Enter');
    assert(await ui.evaluate(e=>e.contains(document.activeElement)&&getComputedStyle(document.activeElement).outlineStyle!=='none'));
  };
  const measure=async()=>{
    const overflow=await ui.evaluate(el=>[el,...el.querySelectorAll('button,span,p,h3,h4,b,small,summary')]
      .filter(n=>n.clientWidth && n.scrollWidth>n.clientWidth+1).map(n=>n.outerHTML.slice(0,100)));
    assert.deepEqual(overflow,[]);
    const parts=await ui.locator('.split>div').evaluateAll(ns=>ns.map(n=>n.getBoundingClientRect().toJSON()));
    if(parts.length) assert(parts[0].right<=parts[1].left+1 || parts[0].bottom<=parts[1].top+1);
  };
  await row(0).waitFor();
  if(before) assert.deepEqual(await geometry(),before);
  assert.equal(await ui.locator('[data-run]').count(),4);
  assert.equal(await ui.locator('[data-card]').count(),2);
  assert.match(await row(0).innerText(),/Проверено · 2[\s\S]*Из них отклонено · 1/);
  assert.equal(await page.locator('#sol-package-results').isVisible(),false);
  await measure();
  await snap('after');
  await press(ui.locator('[data-card]').last());
  assert.match(await ui.locator('.detail').innerText(),/13,8%/);
  await press(row(1));
  assert.match(await ui.locator('.detail').innerText(),/3,4%/);
  await press(ui.locator('[data-ref]'));
  assert.match(await ui.locator('h3').innerText(),/31/);
  await press(ui.locator('[data-ref]'));
  assert.match(await ui.locator('h3').innerText(),/37/);
  await press(ui.locator('[data-back]'));
  assert.match(await ui.locator('h3').innerText(),/31/);
  await measure();
  await snap('versions');
  await press(row(3));
  assert.match(await row(3).innerText(),/Проверено · 0/);
  assert.match(await ui.locator('.explanation').innerText(),/Не найдены подходящие стратегии/);
  assert.equal(await ui.locator('[data-card]').count(),0);
  await snap('empty');
  // Дополнительная пара с двумя отказами и выбранной второй карточкой.
  data=structuredClone(items);
  data[2]=run(31,15,[card('other','Отклонённая идея','Другое правило',0.1,14,7),items[2].cards[0]]);
  data[2].form={...form,deposit:75};
  const parent=data[2].cards[1];
  parent.terms={...terms,interval:'H4',dataVersion:'old',feePercent:0.2};
  parent.idea.steps=[{action:'Пробой',all:['Подтверждение закрытием'],parameters:{length:14}}];
  data[1].cards[0].idea.steps=[{action:'Пробой',all:['Фильтр объёма'],parameters:{length:20}}];
  await page.locator('.tabs2 button').first().click();
  await row(2).getByText('Из них отклонено · 2').waitFor();
  await press(row(2));
  assert.match(await row(2).innerText(),/Проверено · 2[\s\S]*Из них отклонено · 2/);
  assert.equal(await ui.locator('[data-card] .rejected').count(),2);
  await press(ui.locator('[data-card]').last());
  const detail=ui.locator('.detail');
  const verifyParent=async()=>{
    assert.equal(await ui.locator('[data-card="1"]').getAttribute('aria-pressed'),'true');
    await detail.locator('summary').click();
    const text=await detail.innerText();
    for(const value of ['Версия 1','H4','Подтверждение закрытием','length = 14','1,9%','11,6%','53',
      'Депозит 75 USDT','Данные old','Комиссия 0,2%','Просадка превысила предел 10%.']) assert(text.includes(value),value);
    await measure();
  };
  await verifyParent();
  await press(ui.locator('[data-ref]'));
  await detail.locator('summary').click();
  const child=await detail.innerText();
  for(const value of ['Версия 2','H1','Фильтр объёма','length = 20','3,4%','6,2%','38',
    'Депозит 50 USDT','Данные sample','Комиссия 0,1%']) assert(child.includes(value),value);
  assert(!child.includes('length = 14'));
  await press(ui.locator('[data-back]'));
  await verifyParent();
  await snap('restored');
  data=structuredClone(items);
  data[0].cards[0].idea.name='<img onerror=alert(1)>'+ 'ДлинноеЗначение'.repeat(10);
  data[0].cards[0].terms.dataVersion='v'.repeat(100);
  await page.locator('.tabs2 button').first().click();
  await ui.locator('summary').click();
  assert.equal(await ui.locator('img').count(),0);
  await measure();
  await snap('long');
  const pending=new Promise(resolve=>{late=resolve});
  await page.locator('.tabs2 button').first().click();
  const old=await pending;
  connected=false;
  await page.evaluate(()=>new BroadcastChannel('research-session').postMessage('changed'));
  await page.waitForSelector('#sol-strategies',{state:'hidden'});
  await old.fulfill({json:items});
  await page.evaluate(()=>new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r))));
  assert.equal(await ui.textContent(),'');
  assert.deepEqual(errors,[]);
  console.log({width,zoom,baseline:!!before,passed:true});
  await page.close();
}
(async()=>{
  const browser=await chromium.launch({channel:'chrome',headless:true});
  try { for(const w of [1280,390]) for(const z of [1,2]) await test(browser,w,z); }
  finally {await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1;});
