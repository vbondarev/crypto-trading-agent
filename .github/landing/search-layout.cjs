const assert = require('node:assert/strict');
const fs = require('node:fs');
const { chromium } = require('playwright-core');
const root = 'src/Simulator.WebApi/wwwroot/';
const widths = [375,464,466,735,737,1280];
const out = process.env.SEARCH_SCREENSHOTS;
const fixture = {
  version:1, localVersion:"local-1", parallelism:3, active:false, ranking:[], debug:true,
  conditions:{symbol:'XRPUSDT',side:'LONG',start:'2026-10-01T00:00:00+03:00',end:'2026-11-01T00:00:00+03:00',
    gain:10,loss:10,sensitivity:20,deposit:1000},
  jobs:Array.from({length:5},(_,i)=>({id:String(i),phase:'Available',count:0,passed:[],rejected:[],history:[],
    proposal:{title:'Гипотеза '+(i+1),idea:'Повторная проверка уровня <img src=x>',basis:'Объём',effect:'Продолжение',
      method:'Контроль',limits:'Подбор'}}))
};
function complete(state,id,profits) {
  const j = state.jobs[id];
  j.phase='Done'; j.count=profits.length+2;
  j.rejected=[1,2].map(n=>({name:'Отклонена '+n,reason:'Риск',loss:12,net:101,monthlyReturn:10.1}));
  j.passed=profits.map((net,k)=>({drop:12,card:{agent:j.id,attempt:id+'-'+k,version:'v'+k,name:'Вариант '+id+'-'+k,
    net,loss:7,monthlyReturn:net/10,fees:3,funding:1,trades:32,slippage:0.01,sensitivity:[],
    configuration:JSON.stringify({options:{takeProfit:0.02,stop:0.01},scale:'H1',window:5})}}));
  j.history=j.passed.slice(0,3).map(({card:c})=>{
    const row={start:'2025-10-01T00:00:00+03:00',end:'2025-11-01T00:00:00+03:00',net:c.net,loss:6,trades:10,monthly:11};
    return {attempt:c.attempt,total:row,months:[row],seasons:[row]};
  });
  state.ranking=state.jobs.flatMap(j=>j.passed.slice(0,3).map(x=>x.card)).sort((a,b)=>b.net-a.net)
    .map((c,k)=>({attempt:c.attempt,agent:c.agent,rank:k+1}));
  state.version++;
}
(async()=>{
  const browser=await chromium.launch(process.env.CHROME ? {executablePath:process.env.CHROME} : {channel:'chrome'});
  try {
    const page=await browser.newPage();
    const errors=[];
    page.on('pageerror',e=>errors.push(String(e)));
    await page.route('**/*',r=>r.abort());
    await page.setContent('<html lang="ru"><body><section id="lab11"></section></body></html>');
    await page.addStyleTag({path:root+'site.css'});
    await page.addScriptTag({path:root+'search.js'});
    const select=async i=>page.locator('[data-idea="'+i+'"]').check();
    const start=page.locator('[data-start]');
    const show=async s=>page.evaluate(state=>window.update(state),s);
    const check=async label=>{
      assert(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth &&
        [...document.querySelectorAll('#lab11 button,#lab11 input')].every(e=>e.getBoundingClientRect().right<=innerWidth+1)),label);
      if(out) await page.locator('#lab11').screenshot({path:out+'/'+label+'.png'});
    };
    for(const width of widths) {
      await page.setViewportSize({width,height:900});
      const s=structuredClone(fixture);
      await page.evaluate(state=>{
        window.calls=[];
        window.update=mountStudySearch(document.querySelector('#lab11'),state,async ids=>window.calls.push(ids));
      },s);
      assert(await start.isDisabled());
      await select(0);
      assert(await start.isEnabled());
      await page.locator('[data-idea="0"]').uncheck();
      assert(await start.isDisabled());
      await select(0);
      assert.deepEqual(await page.evaluate(()=>calls),[]);
      await start.click();
      complete(s,0,[176,147,135,125]);
      await show(s);
      assert(await page.locator('[data-idea="0"]').isDisabled());
      assert(await start.isDisabled());
      await check(width+'-choice');
      await select(1); await select(2);
      await start.click();
      assert.deepEqual(await page.evaluate(()=>calls),[['0'],['1','2']]);
      s.jobs[1].phase=s.jobs[2].phase='Running'; s.active=true; s.version++;
      await show(s);
      await page.locator('[data-agent="0"]').click();
      assert.equal(await page.locator('[data-pick]').count(),4);
      assert.equal(await page.locator('.row.line').count(),2);
      await page.locator('[data-mode="1"]').click();
      await check(width+'-agent');
      s.active=false;
      complete(s,1,[204,119]); complete(s,2,[]);
      await show(s);
      await page.locator('nav [data-page="1"]').click();
      assert.equal(await page.locator('button.ranking').count(),5);
      assert.equal(await page.locator('button.ranking').first().getAttribute('data-open'),'1-0');
      assert.deepEqual(await page.locator('.values b').allTextContents(),['3','12','6','5']);
      await check(width+'-ranking');
      await page.locator('[data-open="0-0"]').click();
      assert(await page.locator('[data-pick="0-0"]').isVisible());
      for(const [options,expected] of [
        [{exit:'signal',signalTakeThreshold:0.03},/Порог сигнала 3%/],
        [{exit:'partial',partialExit:{takes:[{offset:0.01},{offset:0.05}]}},/Уровни 1%, 5%/]
      ]) {
        s.jobs[0].passed[0].card.configuration=JSON.stringify({trend:0,options});
        s.version++;
        await show(s);
        const info=await page.locator('#lab11').innerText();
        assert.match(info,expected);
        assert.match(info,/Структура отключена/);
      }
      await page.locator('[data-agent="2"]').click();
      assert.match(await page.locator('#lab11').innerText(),/Ни один вариант/);
      assert.equal(await page.locator('img').count(),0);
      await check(width+'-empty');
      assert.equal(await page.locator('[data-source],[data-read],[data-compare],[data-retry]').count(),0);
      assert.match(await page.locator('#lab11').innerText(),/Правила симулятора/);
      s.gap='Нет подтверждённой версии истории, риска и издержек';
      s.version++;
      await show(s);
      assert(await page.locator('[data-retry]').isVisible());
      await check(width+'-gap');
      s.unavailable=true;
      s.gap='Не удалось восстановить исходные правила. Архив сохранён.';
      s.version++;
      await show(s);
      assert.equal(await page.locator('[data-retry],[data-dismiss]').count(),0);
      assert.match(await page.locator('#lab11').innerText(),/Архив сохранён/);
      await page.evaluate(()=>studyUnavailable(document.querySelector('#lab11')));
      assert.equal(await page.locator('#lab11 button').count(),0);
      assert.equal(await page.locator('#lab11').innerText(),'Исследование недоступно для этого профиля.');
      await check(width+'-denied');
      assert.deepEqual(errors,[]);
    }
    console.log('Search layout passed',widths);
  } finally {await browser.close();}
})().catch(err=>{console.error(err);process.exitCode=1;});
