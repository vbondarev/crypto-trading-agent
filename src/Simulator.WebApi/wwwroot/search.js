// Архив и активное исследование используют одну накопительную выдачу.
function mountStudySearch(root, initial, command, observe) {
  let state = initial, page = 0, agent, picked, season = false, busy = false;
  const selected = new Set();
  const text = value => String(value ?? '').replace(/[&<>"']/g, ch =>
    ({'&':'&amp;', '<':'&lt;', '>':'&gt;', '"':'&quot;', "'":'&#39;'}[ch]));
  const number = n => n == null ? '—' : n.toLocaleString('ru-RU', {maximumFractionDigits: 4});
  const pct = n => n == null ? '—' : number(n) + '%';
  const money = n => (n > 0 ? '+' : '') + number(n);
  const date = t => new Date(t).toLocaleString('ru-RU', {timeZone:'Europe/Moscow',dateStyle:'short',timeStyle:'short'});
  const dates = r => date(r.start) + ' — ' + date(r.end);
  const fact = (k,v) => `<div><small>${k}</small>${v}</div>`;
  const facts = list => `<div class="values">${list.map(([k,v,positive])=>fact(k,`<b${positive?' class="ok"':''}>${v}</b>`)).join('')}</div>`;
  const button = (k,id,label,on) => `<button type="button" data-${k}="${text(id)}" aria-pressed="${on}">${text(label)}</button>`;
  const count = job => state.ranking.filter(r => r.agent === job.id).length;
  const status = j => ({
    Waiting:'Ожидание данных', Running:'Выполняется', Queued:'В очереди', Cancelled:'Отменено', Failed:'Проверка прервана',
    Done: j.count ? '✓ Проверена · Финалистов ' + count(j) :
      j.offered ? 'Нет новых проверок' : j.exclusion ? 'Нет подтверждённых настроек' : 'Не найдены подходящие стратегии'
  })[j.phase] || '';
  const label = j => 'Исполнитель ' + (state.jobs.indexOf(j)+1);

  function choose(jobs) {
    const done = jobs.filter(j=>j.phase==='Done').length;
    return `<div class="ey">${done === jobs.length ? 'Все гипотезы обработаны' : 'Ожидает выбора гипотез'}</div>
      <div class="row"><h3>Гипотезы аналитика</h3><span class="blue">Обработано ${done} из ${jobs.length} · Выбрано ещё ${selected.size}</span></div>
      <p class="minor">Один исполнитель на гипотезу · Одновременно до ${state.parallelism} · Предыдущие результаты сохраняются</p>`
      + jobs.map(j => {
        const p = j.proposal, locked = j.phase !== 'Available', active = selected.has(j.id);
        return `<section class="box ${active?'checked':''}"><label class="choice">
          <input type="checkbox" data-idea="${j.id}" ${locked?'disabled checked':active?'checked':''}>
          <span><span class="row"><b>${text(p.title)}</b>${locked?`<span class="ok">${status(j)}</span>`:''}</span>
          <p>${text(p.idea)}</p></span></label>
          ${locked?button('agent',j.id,'Результаты исполнителя '+(jobs.indexOf(j)+1)+' →',false):''}
          <details class="more" data-detail="${j.id}"><summary>Основание и способ проверки</summary>
          <div class="facts">${fact('Основание',text(p.basis))+fact('Ожидаемый эффект',text(p.effect))+
            fact('Проверка',text(p.method))+fact('Ограничение',text(p.limits))}</div></details></section>`;
      }).join('') + `<div class="row"><span class="minor">${done===jobs.length?'Все результаты доступны в рейтинге и по исполнителям.':'Локальный симулятор'}</span>
        <button class="action" data-start ${busy||state.gap||!selected.size?'disabled':''}>Проверить гипотезы</button></div>`;
  }

  function ranking(jobs) {
    const total = jobs.reduce((n,j)=>n+j.count,0), passed = jobs.reduce((n,j)=>n+j.passed.length,0);
    const rows = state.ranking.map(r => {
      const job = jobs.find(j=>j.id===r.agent), {card:c,drop} = job.passed.find(x=>x.card.attempt===r.attempt);
      return `<button class="ranking" data-open="${c.attempt}"><span class="minor">${r.rank}</span>
        <span><b>${text(c.name)}</b><small>${label(job)}</small></span><span class="ok"><i>USDT ↓</i><b>${money(c.net)}</b></span>
        <span><i>В месяц</i>${pct(c.monthlyReturn)}</span><span><i>МПУ</i>${pct(c.loss)}</span>
        <span><i>Снижение</i>${pct(drop)}</span><span class="blue">→</span></button>`;
    }).join('');
    return `<div class="row"><h3>Общий рейтинг финалистов</h3><button data-page="0">${jobs.length<state.jobs.length?'＋ Добавить гипотезы':'К гипотезам'}</button></div>
      <div class="minor">Все запуски исследования · До трёх финалистов от каждого исполнителя</div>`
      + facts([['Исполнителей',jobs.length],['Проверено',total],['Прошли отбор',passed],['Финалистов',state.ranking.length]])
      + (rows?`<div class="box"><div class="ranking head"><span>№</span><span>Стратегия</span><span>Чистыми, USDT ↓</span><span>За месяц</span><span>МПУ</span><span>Снижение</span><span></span></div>${rows}</div>`:
        `<div class="box pad">${state.active?'Проверка продолжается…':total?'Ни одна стратегия не прошла отбор.':'Нет финалистов'}</div>`)
      + `<p class="minor">Чистая прибыль за период подбора учитывает издержки. МПУ — максимальный плавающий убыток. Снижение — относительное падение доходности при изменении настроек.</p><h3 class="sp">Все исполнители</h3>`
      + jobs.map(j=>`<button class="row line" data-agent="${j.id}"><span>${label(j)} · ${text(j.proposal.title)}</span><span class="minor">${status(j)} →</span></button>`).join('');
  }

  function history(h) {
    const rows = season ? h.seasons : h.months, t = h.total;
    const max = rows.reduce((v,r)=>Math.max(v,Math.abs(r.net)),1);
    return `<h3 class="sp">Проверки финалиста</h3><div class="history"><div class="switch">`
      + button('mode',0,'История по месяцам',!season)+button('mode',1,'Аналогичные периоды прошлых лет',season)
      + `</div><div class="minor">${season?'Одинаковые календарные периоды · Настройки зафиксированы':dates(t)+' · Весь доступный период до подбора'}</div>`
      + (season?'':facts([['Чистая прибыль',money(t.net)+' USDT'],['За месяц в среднем',pct(t.monthly)],['Макс. плав. убыток',pct(t.loss)],['Сделок',number(t.trades)]]))
      + `<div class="month minor"><span>Период</span><span></span><span>USDT</span><span>МПУ</span><span>Сделок</span></div>`
      + (rows.length?[...rows].reverse().map(r=>{
        const size = r.net/max*(r.net<0?30:70);
        return `<div class="month"><span>${dates(r)}</span><span class="bar"><em style="left:${Math.min(30,30+size)}%;width:${Math.abs(size)}%;background:var(--${size<0?'neg':'pos'})"></em></span>
          <span class="${size<0?'err':'ok'}">${text(r.gap)||money(r.net)}</span><span>${pct(r.loss)}</span><span>${number(r.trades)}</span></div>`;
      }).join(''):text(t.gap)||'Нет подходящих периодов')
      + '<p class="minor sp">Ретроспективная проверка. Устойчивость на последующих данных не оценивалась.</p></div>';
  }

  function results(jobs) {
    const j = jobs.find(x=>x.id===agent)||jobs[0], list = j.passed;
    const choice = list.find(x=>x.card.attempt===picked)||list[0], c = choice?.card;
    const rank = state.ranking.find(r=>r.attempt===c?.attempt);
    const prior = j.history.find(h=>h.attempt===c?.attempt);
    let html = '<button data-page="1">← Общий рейтинг</button><div class="switch">'
      + jobs.map(item=>button('agent',item.id,label(item),item===j)).join('')
      + `</div><h3>${text(j.proposal.title)}</h3><p class="minor">${text(j.proposal.idea)}</p>
        <div class="line sp">Проверено <b>${j.count}</b> · Прошли <b>${list.length}</b> · Финалистов <b>${count(j)}</b></div>`;
    if (c) {
      const cfg = JSON.parse(c.configuration), opts = cfg.options;
      html += '<div class="switch">'+list.map(x=>button('pick',x.card.attempt,x.card.name,x===choice)).join('')+'</div>'
        + `<section class="box pad"><div class="row"><h3>${text(c.name)}</h3><span class="ok">${rank?'Финалист · №'+rank.rank:'Прошла отбор'}</span></div>`
        + facts([['Чистыми, USDT',money(c.net),c.net>0],['Доходность в месяц',pct(c.monthlyReturn)],['МПУ',pct(c.loss)],['Снижение',pct(choice.drop)]])
        + '<div class="facts line">'+fact('Условие входа',cfg.trend===0?'Структура отключена':text(cfg.scale)+' · Окно '+number(cfg.window)+' · ATR '+(cfg.filter?'вкл.':'выкл.'))
        + fact('Выход и защита',(opts.exit==='partial'?'Уровни '+opts.partialExit.takes.map(t=>pct(t.offset*100)).join(', '):
          opts.exit==='signal'?'Порог сигнала '+pct(opts.signalTakeThreshold*100):'Цель '+pct(opts.takeProfit*100))+' · Стоп '+pct(opts.stop==null?null:opts.stop*100))
        + fact('Исполнение',number(c.trades)+' сделок · '+number(c.fees)+' USDT сборов')+'</div>'
        + `<details data-detail="${c.attempt}"><summary>Условия и расчёт</summary><div class="facts">`
        + fact('Попытка',text(c.attempt))+fact('Версия',text(c.version))+fact('Срез',text(c.evidence))
        + fact('Финансирование, USDT',money(c.funding))+fact('Проскальзывание',pct(c.slippage))
        + fact('Просадка Equity, USDT',number(c.equityDrawdown))+fact('Открытый объём',number(c.openQuantity))
        + fact('Плавающий результат, USDT',money(c.floating))+fact('Условия сравнения',text(j.comparison))
        + '</div>'+c.sensitivity.map(n=>`<p>${text(n.parameter)} = ${number(n.value)} · За месяц ${pct(n.monthlyReturn)} · Снижение ${pct(100*(c.monthlyReturn-n.monthlyReturn)/c.monthlyReturn)}</p>`).join('')
        + `<pre>${text(JSON.stringify({form:state.conditions,settings:cfg},null,2))}</pre></details></section>`;
    } else {
      html += `<div class="box pad">${j.phase==='Done'&&j.count?'Ни один вариант не прошёл отбор.':status(j)}</div>`;
    }
    if (j.exclusion) html += '<p class="minor">'+text(j.exclusion)+'</p>';
    if (j.reason) html += `<p class="minor">${text(j.reason)}</p>`;
    if (j.rejected?.length) html += `<div class="row sp"><h3>Отклонены · ${j.rejected.length}</h3><span class="minor">Отладка</span></div>`
      + j.rejected.map(t=>`<div class="row line"><b>${text(t.name)}</b><span>${money(t.net)} USDT · ${pct(t.monthlyReturn)} · МПУ ${pct(t.loss)} · ${text(t.reason)}</span></div>`).join('');
    return html + (prior ? history(prior) : '');
  }

  let privateRead;
  function sources() {
    const c=state.catalog;
    if(state.gap) return '<div class="box pad"><strong>'+text(state.gap)+'</strong><p>Veles MCP · '+text(c?.retrieved||state.snapshotTime||'время неизвестно')+' · '+text(c?.version||'редакция не подтверждена')+'</p><p>Основание расчёта · '+text(state.evidence||'не закреплено')+'</p><p>Зависимая проверка приостановлена. Отчёт исследования сохранён.</p><button data-retry>Повторить</button> <button data-dismiss>Отменить</button></div>';
    if(!c) return '';
    const options={signals:'Доступные сигналы',templates:'Настройки',conditions:'Шаблоны условий',presets:'Пресеты',preset:'Настройки пресета',bot:'Настройки бота',tests:'Мои бэктесты',test:'Параметры бэктеста',statistics:'Результат после издержек',group:'Группа',archive:'Обезличенный архив',exchanges:'Биржи'};
    return '<details data-detail="veles" class="box pad"><summary>Veles · '+text(c.version)+' · '+text(c.retrieved)+'</summary>'
      +'<p>'+text(c.source)+' · '+text(c.valid?c.fingerprint:'Снимок повреждён')+'</p><p class="minor">Документация · '+text(c.documents)+'</p>'
      +'<h3>Отдельное сопоставление</h3><p>Внешние результаты не участвуют в подборе. Сверяйте рынок, период, единицы, модель исполнения и комиссии.</p>'
      +'<label>Данные <select data-source>'+Object.entries(options).map(([k,v])=>'<option value="'+k+'">'+v+'</option>').join('')+'</select></label> '
      +'<label hidden data-object>ID <input autocomplete="off"></label> <label hidden data-offset>Страница с 0 <input type="number" value="0" min="0"></label> '
      +'<button data-read>Получить</button> <button data-read data-compare>Передать агенту для сопоставления</button><pre data-response aria-live="polite"></pre></details>';
  }
  function clearObservation() {
    privateRead?.abort();
    privateRead=null;
    const output=root.querySelector('[data-response]');
    if(output) output.textContent='';
  }
  function render() {
    clearObservation();
    const jobs = state.jobs.filter(j=>j.phase!=='Available'), f = state.conditions;
    const expanded = [...root.querySelectorAll('details[open]')].map(el=>el.dataset.detail);
    root.innerHTML = `<div class="ey">Личный архив / Исследование</div><div class="row"><h2>${text(f.symbol)} <span class="ok">${text(f.side)}</span></h2>
      <span class="minor">${dates(f)} · МСК · ${number(f.deposit)} USDT</span></div>
      <div class="limits"><span>Доходность в месяц <b>≥ ${pct(f.gain)}</b></span><span>Макс. плавающий убыток <b>≤ ${pct(f.loss)}</b></span><span>Снижение доходности <b>≤ ${pct(f.sensitivity)}</b></span></div>
      <nav aria-label="Разделы исследования">`
      + ['Выбор гипотез','Общий рейтинг','По исполнителям'].map((name,i)=>i&&!jobs.length?`<button disabled>${name}</button>`:button('page',i,name,page===i)).join('')
      + '</nav>'+sources()+`<div aria-live="polite">${!state.jobs.length?text(state.action)||'Нет гипотез':page===0?choose(state.jobs):page===1?ranking(jobs):results(jobs)}</div><p role="alert"></p>`;
    root.querySelectorAll('details').forEach(el=>{el.open=expanded.includes(el.dataset.detail)});
  }
  root.onchange = event => {
    if(event.target.matches('[data-source],[data-object] input,[data-offset] input')) {
      clearObservation();
      const kind=root.querySelector('[data-source]').value;
      root.querySelector('[data-object]').hidden=!['bot','test','statistics','group','preset'].includes(kind);
      root.querySelector('[data-offset]').hidden=!['tests','archive','presets'].includes(kind);
      return;
    }
    const id = event.target.dataset.idea;
    if (!id || busy) return;
    if (event.target.checked) selected.add(id); else selected.delete(id);
    render();
    root.querySelector('[data-idea="'+id+'"]')?.focus({preventScroll:true});
  };
  root.onclick = async event => {
    const b = event.target.closest('button');
    if (!b || b.disabled) return;
    const d = b.dataset;
    if(d.read!==undefined) {
      clearObservation();
      const source=root.querySelector('[data-source]'), kind=source.value, out=root.querySelector('[data-response]');
      const field=root.querySelector('[data-object]'), value=field.querySelector('input').value;
      const offset=root.querySelector('[data-offset]');
      const query={kind,page:offset.hidden?0:Number(offset.querySelector('input').value)};
      if(!field.hidden) query[kind==='group'?'group':'id']=kind==='group'?value:Number(value);
      const request=privateRead=new AbortController();
      out.textContent='Получение данных…';
      try {
        const result=await observe(query,request.signal,d.compare!==undefined);
        if(result.current && !await result.current()) throw Error('Доступ отозван');
        if(!request.signal.aborted && root.isConnected && !document.hidden) {
          out.textContent=result.source+' · '+result.retrieved+'\n'+result.coverage+'\n'+JSON.stringify(result.data,null,2);
          if(result.missing) {
            const names={market:'рынок',period:'период',fees:'издержки',execution:'исполнение',units:'единицы',version:'версия'};
            out.textContent+='\nПробелы по оценке агента · '+(result.missing.map(k=>names[k]).join(', ')||'не указаны');
          }
          if(result.reproduction) out.textContent+='\n'+result.reproduction;
          const clear=()=>{if(privateRead===request) clearObservation()};
          document.addEventListener('visibilitychange',clear,{signal:request.signal});
          window.addEventListener('pagehide',clear,{signal:request.signal});
          const check=async()=>{
            if(request.signal.aborted) return;
            try {
              if(!root.isConnected || !out.closest('details')?.open || !await result.current()) return clear();
              setTimeout(check,1000);
            } catch {clear();}
          };
          if(result.current) setTimeout(check,1000);
          setTimeout(clear,30000);
        }
      } catch(error) {
        if(!request.signal.aborted) out.textContent=error.message||'Нет ответа Veles';
      }
      return;
    }
    if(d.dismiss!==undefined || d.retry!==undefined) {
      try {await command([],d.dismiss!==undefined);}
      catch {root.querySelector('[role=alert]').textContent='Не удалось изменить состояние исследования.';}
      return;
    }
    if (d.start!==undefined) {
      if (busy || !selected.size) return;
      busy=true; b.disabled=true;
      try {
        await command([...selected]);
        selected.clear();
      } catch {
        root.querySelector('[role=alert]').textContent='Не удалось запустить проверку. Проверьте состояние исследования.';
        b.disabled=false;
      } finally {busy=false;}
      return;
    }
    if (d.page!==undefined) page=Number(d.page);
    if (d.agent) {agent=d.agent; page=2; picked=null; season=false;}
    if (d.open) {agent=state.ranking.find(r=>r.attempt===d.open).agent; picked=d.open; page=2; season=false;}
    if (d.pick) picked=d.pick;
    if (d.mode!==undefined) season=d.mode==='1';
    render();
    root.querySelector('button[aria-pressed=true]')?.focus({preventScroll:true});
  };
  render();
  return next=>{
    if (next.version<state.version) return;
    state=next;
    for (const j of state.jobs) if (j.phase!=='Available') selected.delete(j.id);
    render();
  };
}
