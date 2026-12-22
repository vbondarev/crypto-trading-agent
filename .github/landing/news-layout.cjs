// Isolated rendering of the same function used by the report. No login, storage or network.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const {chromium} = require('playwright-core');
const root = 'src/Simulator.WebApi/wwwroot/';
const js = fs.readFileSync(root+'research.js','utf8');
const render = js.slice(js.indexOf('  function drawEvents('),js.indexOf('  function drawMarket('));
const escaped = js.match(/^  const escaped = .+$/m)[0];
const proof = 'A'.repeat(64);
const version = {id:proof,available:1,observed:1,proof:'Архив',item:{source:'sample',url:'https://example.org/evidence',
  title:'Тест <img src=x> '+ 'Я'.repeat(95),author:'Издатель',phase:'Сообщение',published:1}};
const data = {roles:[{id:'sample',purpose:'primary',limitations:'Проверка границы <img src=x>'}],sourceNames:{sample:'Длинное имя '+ 'Б'.repeat(100)},summary:'Неполное покрытие',start:0,end:10,
  coverage:[{source:'sample',status:'Пробел'}],events:[{fact:{time:1,versions:[version],phases:[
    {phase:'Сообщение',time:1,confirmation:{evidence:proof}},
    {phase:'Исполнение',time:2,confirmation:{evidence:null,reason:'Нет прямого доказательства'}}]},
    reaction:{controls:0,comparisons:[]}}]};
(async()=>{
  const browser=await chromium.launch({channel:'chrome',headless:true});
  try {
    for (const width of [320,390,768,1024,1440]) {
      const page=await browser.newPage({viewport:{width,height:840}});
      const errors=[];
      page.on('pageerror',error=>errors.push(error.message));
      await page.route('**/*',route=>route.abort());
      await page.setContent('<main id="market-result"><div class="market-chart"></div></main>');
      await page.addStyleTag({path:root+'site.css'});
      await page.addScriptTag({content:escaped+'\nconst market=document.querySelector("main");\n'+render});
      for (const mode of ['current','reopen','legacy','empty']) {
        const report=structuredClone(data);
        if(mode==='legacy') {
          delete report.sourceNames;
          delete report.roles;
          for(const phase of report.events[0].fact.phases) delete phase.confirmation;
        }
        if(mode==='empty') report.events=[];
        await page.evaluate(value=>{
          market.stopNews?.();
          market.querySelector('.news')?.remove();
          drawEvents(value,[{time:0},{time:10}]);
        },report);
        const current=mode==='current'||mode==='reopen';
        assert.equal(await page.locator('img').count(),0);
        assert.equal(await page.getByText('Требует подтверждения',{exact:true}).count(),current?1:0);
        const link=page.getByRole('link',{name:'Подтверждено первоисточником'});
        assert.equal(await link.count(),current?1:0);
        if(current){
          await page.locator('.news select').selectOption('sample');
          if(mode==='current'){
            await link.focus();
            await page.keyboard.press('Enter');
          }else{
            await link.scrollIntoViewIfNeeded();
            const rect=await link.boundingBox();
            await page.mouse.click(rect.x+rect.width/2,rect.y+rect.height/2);
          }
          assert.equal(await page.evaluate(()=>document.activeElement.id),'news-proof-0');
          assert.match(await page.locator('#news-proof-0').innerText(),new RegExp(proof));
          assert(await page.locator('#news-proof-0 a').isVisible());
        }
        await page.locator('.news > details summary').click();
        const coverage=await page.locator('.news > details').first().innerText();
        assert.equal(coverage.includes('Первоисточник в своей области'),mode!=='legacy');
        assert.equal(coverage.includes('Проверка границы <img src=x>'),mode!=='legacy');
        assert(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth),width+' '+mode);
        assert.deepEqual(errors,[]);
      }
      await page.close();
      console.log('PASS',width);
    }
  } finally { await browser.close(); }
})().catch(error=>{console.error(error);process.exitCode=1});
