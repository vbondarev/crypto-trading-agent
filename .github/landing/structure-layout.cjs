// Exercise the actual progress and report renderers with fixed synthetic observations.
const assert=require('node:assert/strict');
const fs=require('node:fs');
const {chromium}=require('playwright-core');
const root='src/Simulator.WebApi/wwwroot/';
const code=fs.readFileSync(root+'research.js','utf8').replaceAll('\r','');
const slice=(from,to)=>code.slice(code.indexOf(from),code.indexOf(to,code.indexOf(from)));
const render=code.match(/^  const escaped = .+$/m)[0]+'\n'+
  'const find=s=>document.querySelector(s);'+slice('  const states =','  const message =')+
  slice('  function drawStructure(','  async function loadEvents(')+
  'function show(run){const current=run;'+slice('    const p = run.conditions;\n    const preparing','    if (!run.sequence')+
  'progress.firstElementChild.firstElementChild.prepend(title)}';
const archive=process.argv[2] && JSON.parse(fs.readFileSync(process.argv[2],'utf8'));
async function hypotheses(page,archive,width,zoom,errors){
    const h=page.locator('.hypotheses');
    // Первая проверка использует архив короткой серии, вторая изолирует четыре состояния представления.
    await h.evaluate(e=>e.scrollIntoView());
    assert.equal(await h.locator('.filters button').count(),4);
    await h.locator('[data-filter="0"]').tap();
    assert.equal(await h.locator('.hyp').count(),0);
    await h.locator('[data-filter="3"]').tap();
    const ids=()=>h.locator('.hyp').evaluateAll(es=>es.map(e=>e.dataset.id));
    const first=await ids(); await h.locator('.pages button').last().click();
    assert.equal(new Set(first.concat(await ids())).size,40);
    await page.evaluate(a=>{
    const s=a.statistics,r=s.report,base=Object.values(r.cards)[0];
    s.index=s.index.slice(0,4); r.count=4;r.sufficient=3;r.counts=[1,1,1,1];
    s.verdict.directions=[]; r.limits=[];r.mode="Сравнительный";r.settings.comparison.effect=0.01;
    s.verdict.explanation='Проверить сначала объём при пробое. Для отскоков мало независимых групп. Остальные направления остаются открытыми.';
    r.cards=r.counts.map((_,i)=>({...base,outcome:i,matched:4,groups:3,allGroups:6,gain:i===3?null:0.02,
    intervals:[{count:70,effect:{low:0.011,high:0.03}}],reasons:['Пример проверки представления'],pairs:[{id:0,baseline:0.4,variant:0.5,left:0.36,right:0.25,control:'База'}]}));
    document.querySelector('.technical').remove();drawStructure(a,true);
    },archive);
    assert.equal(await h.locator('.hyp').count(),4);
    await h.evaluate(e=>e.scrollIntoView());await page.screenshot({path:'evidence/hypotheses-'+width+'-'+zoom+'.png'});
    for(const i of [0,1,2,3,-1]){
    const btn=h.locator('[data-filter="'+i+'"]');await btn.tap();
    assert.equal(await btn.getAttribute('aria-pressed'),'true');
    assert.equal(await h.locator('.hyp').count(),i<0?4:1);
    assert.equal(await h.locator('.hyp[open]').getAttribute('data-id'),String(Math.max(i,0)));
    }
    const item=h.locator('.hyp').nth(1),sum=item.locator('summary').first();
    await sum.focus();await page.keyboard.press('Enter');assert.equal(await h.locator('.hyp[open]').count(),1);
    assert(await item.evaluate(e=>e.open));assert(await sum.evaluate(e=>getComputedStyle(e).outlineStyle!=='none'));
    await sum.tap();assert.equal(await h.locator('.hyp[open]').count(),0);
    await sum.tap();await item.locator('summary').nth(1).tap();await item.locator('summary').nth(2).tap();
    assert.match(await item.innerText(),/O0/);
    await item.evaluate(e=>{e.querySelector('h3').textContent+=' '+('W'.repeat(120));e.querySelector('.pair').append('1'.repeat(180));e.scrollIntoView()});
    assert(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
    assert.deepEqual(errors,[]);
}

const end=Date.UTC(2025,5,30,20);
const labels={window:5,period:14,multiplier:1,percentZones:[0.5,1],atrZones:[0.25,0.5],reversals:[0.5,1,2,3,5]};
const scales=['D1','H4','H1','M15'].map((name,i)=>{
  const interval=[24,4,1,0.25][i]*3600000;
  const samples=Array.from({length:42},(_,j)=>{
    const open=149+Math.sin(j/3+i),close=149+Math.sin((j+1)/3+i);
    const state=i<2?'Рост':'Снижение';
    return {bar:{time:end-(43-j)*interval,closed:end-(42-j)*interval,open,close,high:Math.max(open,close)+.2,low:Math.min(open,close)-.2},
      basic:{state},filtered:{state:i===3?'Смешанное':state}};
  });
  const point={price:147.8,time:samples[12].bar.time,known:samples[14].bar.closed,top:false};
  const zones=['exact','a0','a1','p0','p1'].flatMap((rule,j)=>[false,true].map(top=>{
    const lower=top?150.2:point.price;
    return {rule,top,lower,upper:lower+j*.04,since:point.known,members:[point.time],bounces:2};
  }));
  const coverage=i<2?[]:['basic','atr','r0','r1','r2','r3','r4'].map((rule,j)=>({rule,groups:6+j,completed:17+j,missingPercent:2.5}));
  return {name,interval,samples,zones,coverage,points:[point],legs:coverage.map(c=>({rule:c.rule,direction:-1}))};
});
(async()=>{
  fs.mkdirSync('evidence',{recursive:true});
  const browser=await chromium.launch({channel:'chrome',headless:true});
  try {
    for(const width of [1280,390]) for(const mode of ['ready','running','gap']){
      const page=await browser.newPage({viewport:{width,height:900}});
      const errors=[];
      page.on('pageerror',e=>errors.push(e.message));
      await page.setContent('<style>html{background:#0d1118}body{margin:0;padding:2vw}</style><div id="sol-research-ui" class="app-shell"><main class="app-main"><section class="page" id="sol-progress"><h2 id="sol-progress-title">Ход работы</h2><div id="progress-output"></div></section></main></div>');
      await page.addStyleTag({path:root+'site.css'});
      await page.addScriptTag({content:render.replaceAll('\\r','')});
      const running=mode==='running';
      const run={conditions:{symbol:'SOLUSDT',side:'LONG',start:end-30*86400000,end},sequence:2,
        conclusion:running?null:'Сводка',stage:running?2:3,state:running?'Анализ':'Рынок завершён',active:running,done:running?2:null,total:4,
        action:running?'Разметка движений · H1':'Исследование завершено'};
      const result={structure:{symbol:'SOLUSDT',end,scales,comparisons:[{basicAgreement:false}]},newsGap:mode==='gap',
        conclusion:'На фоне роста BTC дневная структура SOL сохраняет рост. Часовая структура снижается. '+
          (mode==='gap'?'Новостное покрытие неполное. ':'')+'Причинная связь с событиями не установлена.'};
      assert.deepEqual(errors,[]);
      await page.evaluate(({run,result,labels})=>{show(run);if(!run.active)drawStructure({result,labels},false)},{run,result,labels});
      assert.equal(await page.locator('.technical').count(),running?0:1);
      assert(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
      if(running) assert.match(await page.locator('#progress-output').innerText(),/50%/);
      if(mode==='gap') assert.match(await page.locator('#progress-output').innerText(),/Неполное/);
      await page.screenshot({path:'evidence/structure-'+mode+'-'+width+'.png',fullPage:true});
      if(!running){
        for(const button of await page.locator('.scales button').all()){
          await button.click();
          const name=await button.innerText();
          for(const value of ['a0','a1','exact','p0','p1']) await page.locator('select').first().selectOption(value);
          if(['H1','M15'].includes(name)){
            for(const value of ['basic','atr','r0','r1','r2','r3','r4']) await page.locator('.structure-grid select').last().selectOption(value);
          } else assert.match(await page.locator('.metrics').innerText(),/H1 и M15/);
          assert(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
        }
        await page.locator('.plot + details summary').click();
        assert.match(await page.locator('.proof').innerText(),/Подтверждение/);
        if(archive && mode==='gap'){
          await page.evaluate(data=>{
            document.querySelector('.technical').remove();
            document.querySelector('#progress-output').hidden=true;
            drawStructure(data,true);
          },archive);
          const s=archive.result.structure.scales.find(x=>x.name==='M15');
          await page.locator('.scales button',{hasText:'M15'}).click();
          await page.locator('select').first().selectOption('exact');
          if(archive.result.episodes){
            const box=page.locator('.episodes');
            const episodes=archive.result.episodes.scales.M15;
            assert.match(await box.innerText(),new RegExp(' / '+episodes.depths.length+'\\b'));
            await box.locator(':scope > details > summary').first().click();
            await box.getByText('Границы доли',{exact:true}).first().waitFor();
            assert(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
          }
          const price=s.samples.at(-1).bar.close;
          assert.equal(await page.locator('.quote').innerText(),price+' USDT');
          const support=s.zones.filter(z=>!z.top && z.rule==='exact' && z.until==null && z.lower<=price)
            .sort((a,b)=>b.lower-a.lower)[0];
          assert.equal(await page.locator('.bounds b').first().innerText(),String(support.lower));
          await page.locator('.plot + details summary').click();
          const point=s.points.find(p=>p.time===support.members[0] && !p.top);
          const known=new Date(point.known).toLocaleString('ru-RU',{timeZone:'Europe/Moscow',dateStyle:'short',timeStyle:'short'});
          assert.equal(await page.locator('.proof b').last().innerText(),known);
          for(const c of s.coverage){
            await page.locator('.structure-grid select').last().selectOption(c.rule);
            assert.equal(await page.locator('.metrics b').first().innerText(),String(c.completed));
          }
          assert(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
          if(archive.result.episodes){
            const panel=page.locator('.episodes');
            await panel.locator(':scope > details > summary').first().click();
            await panel.getByText('Границы доли',{exact:true}).first().waitFor();
            const methods=panel.locator(':scope > details').filter({hasText:'Сравнение подтверждений'}).first();
            await methods.locator('summary').first().click();
            await methods.locator('details summary').first().click();
            await methods.getByText('Precision / Recall',{exact:true}).first().waitFor();
            assert.match(await methods.innerText(),/0 \/ 0 \/ 24 \/ 0/);
            assert.match(await methods.innerText(),/Без сигнала \/ поздно\s+0 \/ 24/);
            await methods.locator('details summary').nth(2).click();
            assert.match(await methods.innerText(),/не определено \/ 0%/);
            const bounce=panel.locator(':scope > details').filter({hasText:'Отскоки ·'}).first();
            await bounce.locator('summary').first().click();
            await bounce.locator('details summary').first().click();
            assert.match(await bounce.innerText(),/После подтверждения/);
            assert.match(await bounce.innerText(),/Цель [0-9]/);
            assert(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
          }
          if(archive.result.utility){
            const utility=page.locator('.utility');
            assert.match(await utility.innerText(),/Полезность признаков/);
            for(const name of ['Окна','Фильтр ATR','Зоны','Индикаторы','Пороги']){
              await utility.getByRole('button',{name,exact:true}).click();
              assert(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
            }
            assert.equal(await utility.locator('tbody tr').count(),5);
            await utility.screenshot({path:'evidence/utility-'+width+'.png'});
            await utility.locator('.calculation > summary').click();
            await utility.locator('.calculation > details > summary').first().click();
            await utility.locator('.calculation > details > details > summary').first().click();
            assert.match(await utility.innerText(),/Ошибка базы/);
            assert(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
            await utility.locator('.calculation > summary').click();
          }
          await page.screenshot({path:'evidence/structure-archive-'+width+'.png',fullPage:true});
          if(archive.result.episodes){
            // A separate synthetic exclusion leaves the exported observations intact.
            await page.evaluate(data=>{
              const first=data.result.episodes.scales.M15.comparisons.find(c=>c.rule==='exact');
              first.total++;
              first.excluded[0]++;
              first.reasons[0].order=1;
              document.querySelector('.technical').remove();
              drawStructure(data,true);
            },archive);
            await page.locator('.scales button',{hasText:'M15'}).click();
            await page.locator('select').first().selectOption('exact');
            const list=page.locator('.episodes > details').filter({hasText:'Сравнение подтверждений'}).first();
            await list.locator('summary').first().click();
            await list.locator('details summary').first().click();
            assert.match(await list.innerText(),/неизвестен порядок\s+1/);
            assert.match(await list.innerText(),/24 из 25/);
            if(archive.result.utility){
              // AC13. Separate presentation fixture, no synthetic scores in the real report.
              await page.evaluate(data=>{
                const u=data.result.utility;
                u.restriction=null;
                u.rows=u.rows.filter(r=>r.slice.scale==='M15'&&r.family==='Разворот').slice(0,5);
                u.rows.forEach((r,i)=>{
                  r.slice.market='BTCUSDT=0/ETHUSDT=1';
                  r.rank=[1,2,2,3,4][i];
                  r.range=i===1||i===2?[1,2]:null;
                  r.blocks.forEach((b,j)=>b.gain=(j===3?[-1,2,3,0,4]:[3,2,2,1,-1])[i]/100);
                  r.blocks[0].pairs=[{id:u.anchors.find(x=>x.slice.scale==='M15').id,group:1,common:true,
                    forecast:{base:0.4,value:0.75},reference:0,observed:1,context:'test'}];
                });
                document.querySelector('.technical').remove();
                drawStructure(data,true);
              },archive);
              await page.locator('.utility .timeframes button',{hasText:'M15'}).click();
              const utility=page.locator('.utility');
              assert.equal(await utility.locator('tr.keep').count(),2);
              assert.deepEqual(await utility.locator('tbody td:nth-child(2)').allTextContents(),['1','2','2','3','4']);
              assert(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
              await utility.screenshot({path:'evidence/rank-example-'+width+'.png'});
              for(let i=0;i<4;i++) await utility.locator('summary:visible').first().evaluate((el,n)=>{
                let d=el.parentElement;
                for(let j=0;j<n;j++) d=d.querySelector('details');
                d.open=true;
              },i);
              assert.match(await utility.innerText(),/Признак · база/);
              assert.match(await utility.innerText(),/S03-8.1/);
              assert.match(await utility.innerText(),/Старт · O/);
              assert(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
            }
          }
        }
      }
      assert.deepEqual(errors,[]);
      await page.close();
    }
    if(archive?.statistics) for(const width of [390,1280]) for(const zoom of [1,2]){
      const page=await browser.newPage({viewport:{width:width/zoom,height:900/zoom},deviceScaleFactor:zoom,hasTouch:true});
      const errors=[];
      page.on('pageerror',e=>errors.push(e.message));
      await page.setContent('<style>html{background:#0d1118}body{margin:0;padding:2vw}</style><div id="sol-research-ui" class="app-shell"><main class="app-main"><section class="page" id="sol-progress"><h2 id="sol-progress-title">Ход работы</h2><div id="progress-output"></div></section></main></div>');
      await page.addStyleTag({path:root+'site.css'});
      await page.addScriptTag({content:render});
      await page.evaluate(a=>drawStructure(a,true),archive);
      await hypotheses(page,archive,width,zoom,errors);
      await page.close();
    }
  } finally {await browser.close()}
})().catch(error=>{console.error(error);process.exitCode=1});
